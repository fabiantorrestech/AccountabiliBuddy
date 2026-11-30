using AccountabiliBuddy.App.Services.Sync;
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
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.AppChecks.Lunch;

/// <summary>
/// LU1-fix (PC): a lunch running here, or in a received file, gives the Drive and relay a 10 second poll and the folder a 1 minute read
/// (it was 5 minutes and the 15 minute setting); ended, back to idle; the dev log has one line per lunch file written and read (times only);
/// a future-stamped lunch is clamped to now. Names start with "lu1/". Temp database, fakes, no network.
/// </summary>
internal static class LunchPollingAndSyncLogChecks
{
    static readonly Guid PhoneId = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");
    static readonly DateTimeOffset Start = new(2027, 3, 1, 12, 0, 0, TimeSpan.Zero);

    public static async Task RunAsync(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Start);
        w.Clock.Now = Start;
        var lunch = new LunchService(w.Sessions, w.Config, w.Docs, (_, _) => { }, () => { }, new NoIdleDetector());
        var source = new LunchListeningSource(lunch, w.Received, () => w.Config.Current.DayPlan, w.Clock);
        w.DriveService.LunchBusy = source.IsListening;
        w.RelayService.LunchBusy = source.IsListening;
        w.FolderService.LunchBusy = source.IsListening;

        check("lu1/pc: idle with no lunch: Drive 5 min, relay 5 min, folder at its 15 minute setting",
            w.DriveService.PollInterval == TimeSpan.FromMinutes(5) && w.RelayService.PollInterval == TimeSpan.FromMinutes(5)
            && w.FolderService.ReadInterval == TimeSpan.FromMinutes(15), $"{w.DriveService.PollInterval} {w.RelayService.PollInterval} {w.FolderService.ReadInterval}");

        // Lunch in a Rest part of the plan (no work part, no session, no noise): the plan's work window rule says idle; the lunch makes it fast.
        await lunch.StartAsync();
        check("lu1/pc: own lunch running: Drive 10 s, relay 10 s (push down), folder 1 min",
            lunch.IsOnLunch && w.DriveService.PollInterval == TimeSpan.FromSeconds(10) && w.RelayService.PollInterval == TimeSpan.FromSeconds(10)
            && w.FolderService.ReadInterval == TimeSpan.FromMinutes(1), $"{w.DriveService.PollInterval} {w.RelayService.PollInterval} {w.FolderService.ReadInterval}");

        w.Clock.Now = Start.AddMinutes(10);
        await lunch.EndNowAsync();
        check("lu1/pc: lunch ended (and taken today): back to idle",
            w.DriveService.PollInterval == TimeSpan.FromMinutes(5) && w.FolderService.ReadInterval == TimeSpan.FromMinutes(15));

        // A lunch running in another device's file keeps this PC busy even before it is taken here.
        using SyncTroubleshootingWorld v = await SyncTroubleshootingWorld.CreateAsync(Start);
        v.Clock.Now = Start;
        var lunchV = new LunchService(v.Sessions, v.Config, v.Docs, (_, _) => { }, () => { }, new NoIdleDetector());
        var sourceV = new LunchListeningSource(lunchV, v.Received, () => v.Config.Current.DayPlan, v.Clock);
        v.DriveService.LunchBusy = sourceV.IsListening;
        v.FolderService.LunchBusy = sourceV.IsListening;
        (_, SyncFile phone) = v.Phone("Phone", PhoneId, Start);
        SyncLunch remote = new(Start.AddMinutes(-5), Start.AddMinutes(55), Start.AddMinutes(-5));
        string? answer = await v.Coordinator.AcceptSealedAsync(v.Seal(phone with { Lunch = remote }), "folder", v.NameOf(PhoneId));
        check("lu1/pc: a lunch running in a received file: Drive 10 s, folder 1 min", answer is null && v.DriveService.PollInterval == TimeSpan.FromSeconds(10)
            && v.FolderService.ReadInterval == TimeSpan.FromMinutes(1), $"{answer} {v.DriveService.PollInterval} {v.FolderService.ReadInterval}");
        v.Clock.Now = Start.AddMinutes(61);
        check("lu1/pc: that lunch over: idle again", v.DriveService.PollInterval == TimeSpan.FromMinutes(5) && v.FolderService.ReadInterval == TimeSpan.FromMinutes(15));

        // The dev log: a lunch file read and one written, times only, once each.
        string[] lines = [.. v.Log.Lines().Where(line => line.Contains(" lunch start=", StringComparison.Ordinal))];
        check("lu1/pc: the sync log has one 'folder read lunch' line with times only, the edit stamp included",
            lines.Length == 1 && lines[0].Contains("folder read lunch start=2027-03-01T11:55:00Z end=2027-03-01T12:55:00Z edited=2027-03-01T11:55:00Z", StringComparison.Ordinal), string.Join(" | ", lines));
        Guid me = Guid.NewGuid();
        v.Log.Lunch("relay", SyncLogDirection.Send, me, remote);
        v.Log.Lunch("relay", SyncLogDirection.Send, me, remote);
        v.Log.Lunch("relay", SyncLogDirection.Send, me, remote with { End = remote.End.AddMinutes(5) });
        string[] sends = [.. v.Log.Lines().Where(line => line.Contains("relay send lunch", StringComparison.Ordinal))];
        check("lu1/pc: a lunch written is logged once per change, not per pass", sends.Length == 2, string.Join(" | ", sends));

        // Two senders whose files are read in turn (the same method) do not make the lines alternate: one line each.
        Guid other = Guid.NewGuid();
        SyncLunch theirs = remote with { End = remote.End.AddMinutes(10) };
        for (int pass = 0; pass < 4; pass++)
        {
            v.Log.Lunch("drive", SyncLogDirection.Read, me, remote);
            v.Log.Lunch("drive", SyncLogDirection.Read, other, theirs);
        }

        string[] alternating = [.. v.Log.Lines().Where(line => line.Contains("drive read lunch", StringComparison.Ordinal))];
        check("lu1/pc: two senders in turn give one log line each, not one per pass", alternating.Length == 2, string.Join(" | ", alternating));

        // The clamp on receive: a phone clock 5 hours ahead stamps its lunch in the future; here it is held to now, and a later real edit wins.
        using SyncTroubleshootingWorld c = await SyncTroubleshootingWorld.CreateAsync(Start);
        c.Clock.Now = Start;
        var lunchC = new LunchService(c.Sessions, c.Config, c.Docs, (_, _) => { }, () => { }, new NoIdleDetector());
        Guid fastClock = Guid.Parse("cccccccc-0000-0000-0000-00000000000c");
        var fromFast = new SyncLunch(Start, Start.AddMinutes(60), Start.AddHours(5));
        bool taken = lunchC.Receive(fastClock, fromFast);
        check("lu1/pc: a future-stamped lunch is taken with its stamp held to now", taken && lunchC.Taken?.EditedAt == Start, $"{lunchC.Taken?.EditedAt}");
        c.Clock.Now = Start.AddMinutes(1);
        await lunchC.AdjustAsync(TimeSpan.FromMinutes(5));
        check("lu1/pc: a real edit after it wins the stamp", lunchC.Taken?.EditedAt == Start.AddMinutes(1) && lunchC.Taken?.End == Start.AddMinutes(65), $"{lunchC.Taken}");

        // The same file read again later (the clock moved on, so its stamp would now be clamped to a newer "now"): the +5 stays.
        c.Clock.Now = Start.AddMinutes(10);
        bool again = lunchC.Receive(fastClock, fromFast);
        check("lu1/pc: the same fast-clock file received again changes nothing, the +5 stays", !again && lunchC.Taken?.End == Start.AddMinutes(65) && lunchC.Taken?.EditedAt == Start.AddMinutes(1), $"{again} {lunchC.Taken}");
        bool changed = lunchC.Receive(fastClock, fromFast with { End = fromFast.End.AddMinutes(10) });
        check("lu1/pc: a changed record from the same sender is looked at again", changed && lunchC.Taken?.EditedAt == Start.AddMinutes(10), $"{changed} {lunchC.Taken}");

        // A received end far past the longest lunch is bounded in Running.
        check("lu1/pc: a received lunch ending 5 hours after its start stops counting as running at the 120 minute limit",
            LunchListening.Running(new SyncLunch(Start, Start.AddHours(5)), Start.AddMinutes(119)) && !LunchListening.Running(new SyncLunch(Start, Start.AddHours(5)), Start.AddMinutes(121)));
    }
}
