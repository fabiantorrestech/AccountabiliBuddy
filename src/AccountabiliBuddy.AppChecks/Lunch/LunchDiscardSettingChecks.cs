using AccountabiliBuddy.App.Services.Tasks;
using AccountabiliBuddy.App.Services;
using AccountabiliBuddy.AppChecks.Archive;
using AccountabiliBuddy.AppChecks.Calendar;
using AccountabiliBuddy.AppChecks.Goals;
using AccountabiliBuddy.AppChecks.Labels;
using AccountabiliBuddy.AppChecks.Lunch;
using AccountabiliBuddy.AppChecks.Settings;
using AccountabiliBuddy.AppChecks.Shared;
using AccountabiliBuddy.AppChecks.Shell;
using AccountabiliBuddy.AppChecks.Sync;
using AccountabiliBuddy.AppChecks.Tasks;
using AccountabiliBuddy.AppChecks.TodayPage;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Sync;
using System.Reflection;
using System.Text.Json;

namespace AccountabiliBuddy.AppChecks.Lunch;

/// <summary>
/// LU1a (PC, ADR 88): the per-mode "Allow discarding a lunch" setting through TaskSettingsService (off at once, on waits and is refused during a session,
/// each mode its own copy, an older document reads on, a restore goes through the same rules), and the LunchService carrying the day's allowance and
/// pieces (the first piece fixes the allowance, +5 moves it, a received piece or an older app's edit is taken by LunchDay.Receive). Names start with
/// "lu1a/". Temp database, fakes, no network.
/// </summary>
internal static class LunchDiscardSettingChecks
{
    static readonly DateTimeOffset Start = new(2027, 3, 1, 12, 0, 0, TimeSpan.Zero);
    static readonly TimeSpan Wait = TimeSpan.FromMinutes(10);

    public static async Task RunAsync(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Start);
        w.Clock.Now = Start;
        var settings = new TaskSettingsService(w.Docs, w.Clock, w.Sessions, () => Wait);
        settings.LoadBlocking();
        MethodInfo apply = typeof(TaskSettingsService).GetMethod("ApplyPendingIfReady", BindingFlags.NonPublic | BindingFlags.Instance)!;

        check("lu1a/setting: on by default in both modes", settings.Current.AllowLunchDiscard && settings.Current.PendingAllowLunchDiscard is null, "");
        TaskSettings old = JsonSerializer.Deserialize<TaskSettings>("{\"sessionActions\":3,\"nextStepTakesSlot\":true}", AccountabiliBuddy.Core.Sync.SyncJson.Options)!;
        check("lu1a/setting: a document saved before ADR 88 reads discarding as on", old.AllowLunchDiscard && old.PendingAllowLunchDiscard is null, "");

        check("lu1a/setting: AccountabiliBuddy off applies at once", await settings.SetAllowLunchDiscardAsync(false, GuidanceMode.Guarding) && !settings.Current.AllowLunchDiscard, "");
        // ProductaBuddy's copy is made from AccountabiliBuddy's (now off), but discarding starts on there whatever AccountabiliBuddy's value is.
        MethodInfo loadFor = typeof(TaskSettingsService).GetMethod("LoadForAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var companionStart = await (Task<TaskSettings>)loadFor.Invoke(settings, [GuidanceMode.Companion])!;
        check("lu1a/setting: ProductaBuddy's copy starts with discarding on although AccountabiliBuddy's is off",
            companionStart.AllowLunchDiscard && companionStart.PendingAllowLunchDiscard is null && !settings.Current.AllowLunchDiscard, $"{companionStart.AllowLunchDiscard}");
        check("lu1a/setting: ProductaBuddy's copy is its own change and leaves AccountabiliBuddy's alone",
            await settings.SetAllowLunchDiscardAsync(true, GuidanceMode.Companion) && !settings.Current.AllowLunchDiscard && settings.Current.PendingAllowLunchDiscard is null, "");
        check("lu1a/setting: AccountabiliBuddy on waits, stays off until the wait ends",
            await settings.SetAllowLunchDiscardAsync(true, GuidanceMode.Guarding) && !settings.Current.AllowLunchDiscard && settings.Current.PendingAllowLunchDiscard == true
            && settings.Current.PendingAllowLunchDiscardFrom == w.Clock.GetUtcNow() + Wait, $"{settings.Current.PendingAllowLunchDiscard} {settings.Current.PendingAllowLunchDiscardFrom}");
        w.Clock.Now = Start + Wait + TimeSpan.FromSeconds(1);
        apply.Invoke(settings, null);
        check("lu1a/setting: after the wait with no session, on takes effect", settings.Current.AllowLunchDiscard && settings.Current.PendingAllowLunchDiscard is null, "");

        // During a session: looser refused, stricter at once.
        await settings.SetAllowLunchDiscardAsync(false, GuidanceMode.Guarding);
        check("lu1a/setting: a session starts", w.Sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30)), "");
        check("lu1a/setting: during a session, on is refused and nothing waits",
            !await settings.SetAllowLunchDiscardAsync(true, GuidanceMode.Guarding) && !settings.Current.AllowLunchDiscard && settings.Current.PendingAllowLunchDiscard is null, "");
        check("lu1a/setting: during a session, off is at once (stricter)", await settings.SetAllowLunchDiscardAsync(false, GuidanceMode.Guarding), "");

        // A restore of a backup goes through the same rules: an "on" in the backup waits, and a waiting change in it is never taken over.
        w.Sessions.EndSession(earlyEndReason: null);
        var wanted = TaskSettings.Default with { AllowLunchDiscard = true, PendingAllowLunchDiscard = false, PendingAllowLunchDiscardFrom = Start };
        await settings.RestoreAsync(wanted, GuidanceMode.Guarding);
        check("lu1a/setting: a restore with discarding on waits like a change made here, and the backup's own wait is dropped",
            !settings.Current.AllowLunchDiscard && settings.Current.PendingAllowLunchDiscard == true, $"{settings.Current}");

        await LunchServiceChecksAsync(check);
    }

    static async Task LunchServiceChecksAsync(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Start);
        w.Clock.Now = Start;
        var lunch = new LunchService(w.Sessions, w.Config, w.Docs, (_, _) => { }, () => { }, new NoIdleDetector());
        await lunch.StartAsync();
        SyncLunch? first = lunch.Taken;
        check("lu1a/pc: the first piece fixes the day's allowance and carries no counted pieces",
            first is { Allowance: 60, Counted.Count: 0, Discarded: false } && first.End == Start.AddMinutes(60), $"{first}");

        w.Clock.Now = Start.AddMinutes(10);
        await lunch.AdjustAsync(TimeSpan.FromMinutes(5));
        check("lu1a/pc: +5 moves the end and the allowance together", lunch.Taken is { Allowance: 65 } t && t.End == Start.AddMinutes(65), $"{lunch.Taken}");

        // A later piece from another device (a phone that counted the first 20 minutes) is taken whole, with its counted list and allowance.
        Guid phone = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");
        w.Clock.Now = Start.AddMinutes(60);
        var second = new SyncLunch(Start.AddMinutes(50), Start.AddMinutes(90), Start.AddMinutes(50), 60,
            [new LunchPiece(Start, Start.AddMinutes(20))]);
        bool took = lunch.Receive(phone, second);
        check("lu1a/pc: a later piece with its counted list and allowance from another device is taken whole", took && lunch.Taken is not null && lunch.Taken.Equals(second), $"{lunch.Taken}");

        // An older app's +5 on that piece (three fields only) keeps the counted pieces and the allowance.
        Guid olderPhone = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
        w.Clock.Now = Start.AddMinutes(70);
        bool tookOld = lunch.Receive(olderPhone, new SyncLunch(second.Start, second.End.AddMinutes(5), Start.AddMinutes(65)));
        check("lu1a/pc: an older app's +5 on that piece keeps the counted minutes, the allowance grows to cover it",
            tookOld && lunch.Taken is { Allowance: 65, Counted.Count: 1 } kept && kept.End == Start.AddMinutes(95), $"{lunch.Taken}");
    }
}
