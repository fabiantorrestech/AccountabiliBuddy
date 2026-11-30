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
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Engine;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using G = AccountabiliBuddy.Core.Goals;
using GS = AccountabiliBuddy.App.Services.Goals;
using System.Reflection;
using System.Text.Json;

namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>
/// GS3a (ADR 79): goals sync wiring on the PC. Simulated devices, each its own temp database and its own clock; files go through the real
/// sealing (SyncFileCodec) between them. One full SyncCoordinator for the switch, the kept copy and the QR file.
/// </summary>
internal static class GoalSyncWiringChecks
{
    public static readonly List<string> Dirs = [];

    public static async Task RunAsync(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);
        var start = new DateTimeOffset(2026, 11, 16, 9, 0, 0, TimeSpan.FromHours(-8));
        SyncKey key = SyncKey.FromSecret(Enumerable.Range(1, SyncKey.SecretBytes).Select(i => (byte)i).ToArray());

        // ---------------------------------------------------------------- first sync of two devices that both have goals
        var clk = new Clock(start);
        var a = new GoalSyncDevice("A", Guid.Parse("a0000000-0000-0000-0000-00000000000a"), clk, key);
        var b = new GoalSyncDevice("B", Guid.Parse("b0000000-0000-0000-0000-00000000000b"), clk, key);
        Guid learning = Guid.Parse("11111111-0000-0000-0000-0000000000a1");
        await a.Goals.SaveAreaAsync(new G.GoalArea(learning, "Learning secret area", "school", "#2E7D6B", 1, a.Clock.Now));
        G.Goal runA = GoalSyncDevice.Habit(Guid.Parse("22222222-0000-0000-0000-0000000000a1"), GS.GoalDefaults.WorkAreaId, "Run (same name)", a.Clock.Now);
        G.Goal readA = GoalSyncDevice.Habit(Guid.Parse("22222222-0000-0000-0000-0000000000a2"), learning, "Read secret goal", a.Clock.Now) with { Notes = "a private note" };
        await a.Goals.AddGoalAsync(runA);
        await a.Goals.AddGoalAsync(readA);
        await a.Goals.SetDeepWorkWeeklyAsync(600);
        G.Goal runB = GoalSyncDevice.Habit(Guid.Parse("33333333-0000-0000-0000-0000000000b1"), GS.GoalDefaults.WorkAreaId, "Run (same name)", b.Clock.Now);
        await b.Goals.AddGoalAsync(runB);
        G.Goal dwB = b.Store.Lists.DeepWorkRecord!;
        await b.Goals.UpdateGoalAsync(dwB with { Notes = "B's deep work note" });
        var day = DateOnly.FromDateTime(start.DateTime);
        await a.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), readA.Id, day, null, 1, G.GoalEntrySource.Hand, a.Clock.Now));
        await a.Goals.SaveReminderAsync(new G.GoalReminder(Guid.NewGuid(), readA.Id, G.GoalReminderDays.EveryDay, new TimeOnly(20, 0), 1, a.Clock.Now, Reason: "a private reason"));

        G.GoalFieldStamps? runStamps = a.Store.Lists.Goals.First(goal => goal.Id == runA.Id).Stamps;
        Check("gs3a/stamps: a goal made here gets every part stamped by this device (GoalEdits.New)",
            runStamps is not null && G.GoalFieldStamps.Fields.All(field => runStamps.Of(field)?.By == a.Id));

        int eventsA = a.Events;
        clk.Now += TimeSpan.FromMinutes(1);
        bool bChanged = await b.ReceiveAsync(a.File());
        await a.ReceiveAsync(b.File());
        int eventsAfter = a.Events - eventsA;
        await b.ReceiveAsync(a.File());
        Check("gs3a/first-sync: both hold one Work, one Deep work, both same-named goals (two ids), A's area, entry and reminder",
            bChanged && new[] { a, b }.All(device => device.Store.Lists.Areas.Count(area => area.Id == GS.GoalDefaults.WorkAreaId) == 1
                && device.Store.Lists.Goals.Count(goal => goal.IsDeepWork) == 1
                && device.Store.Lists.Goals.Count(goal => goal.IsLive && goal.Name == "Run (same name)") == 2
                && device.Store.Lists.Areas.Any(area => area.Id == learning && area.IsLive)
                && device.Store.Lists.Entries.Any(entry => entry.GoalId == readA.Id && entry.IsLive)
                && device.Store.Lists.Reminders.Any(reminder => reminder.GoalId == readA.Id && reminder.Reason == "a private reason")));
        Check("gs3a/first-sync: the lists are the same on both devices (store JSON), Deep work's note from B, the weekly target from A",
            GoalSyncDevice.Text(a) == GoalSyncDevice.Text(b) && a.Store.Lists.DeepWorkRecord!.Notes == "B's deep work note"
            && b.Goals.DeepWorkSettings.WeeklyMinutes == 600 && b.Goals.DeepWorkSettings.Stamp == a.Goals.DeepWorkSettings.Stamp,
            $"weekly B={b.Goals.DeepWorkSettings.WeeklyMinutes}");
        Check("gs3a/one-event: one applied merge raises the store's change event once", eventsAfter == 1, $"events={eventsAfter}");

        // A third exchange changes nothing: no event, no new stamp, the same files.
        int quiet = a.Events + b.Events;
        string fileA = a.FileText();
        string fileB = b.FileText();
        bool againA = await a.ReceiveAsync(b.File());
        bool againB = await b.ReceiveAsync(a.File());
        Check("gs3a/no-ping-pong: after two exchanges the devices are at a fixed point (no change, no event, the same files)",
            !againA && !againB && a.Events + b.Events == quiet && a.FileText() == fileA && b.FileText() == fileB);

        // ---------------------------------------------------------------- the file's content
        string rawFile = a.FileText();
        Check("gs3a/file: A's file carries the five parts (goal names inside the sealed file only), no waiting change, Deep work's weekly target composed",
            rawFile.Contains("\"goals\"", StringComparison.Ordinal) && rawFile.Contains("\"goalAreas\"", StringComparison.Ordinal)
            && rawFile.Contains("\"goalEntries\"", StringComparison.Ordinal) && rawFile.Contains("\"goalReminders\"", StringComparison.Ordinal)
            && !rawFile.Contains("pendingChange", StringComparison.OrdinalIgnoreCase) && a.File().Goals!.Single(goal => goal.IsDeepWork).SecondTarget?.Amount == 600);
        bool sealedAtRest = true;
        foreach (string docKey in GS.GoalStore.SealedKeys)
        {
            string raw = (await b.Docs.LoadAsync<JsonElement>(docKey)).GetRawText();
            sealedAtRest &= !raw.Contains("secret", StringComparison.OrdinalIgnoreCase) && !raw.Contains("private", StringComparison.OrdinalIgnoreCase)
                && !raw.Contains("Run (same", StringComparison.Ordinal) && !raw.Contains("deep work note", StringComparison.Ordinal);
        }

        Check("gs3a/sealed: after an applied merge the five stored lists hold no goal, area, note or reason text in the clear", sealedAtRest);

        // ---------------------------------------------------------------- field by field and the delete rule
        await a.Goals.UpdateGoalAsync(a.Store.Lists.Goals.First(goal => goal.Id == runB.Id) with { Name = "Run renamed on A" });
        G.Goal renamed = a.Store.Lists.Goals.First(goal => goal.Id == runB.Id);
        Check("gs3a/restamp: an edit made here stamps only the changed part (Name) by this device",
            renamed.Stamps?.Of(G.GoalField.Name)?.By == a.Id && renamed.Stamps?.Of(G.GoalField.Target)?.By == b.Id);
        clk.Now += TimeSpan.FromMinutes(1);
        await b.Goals.PauseGoalAsync(runB.Id);
        await a.ReceiveAsync(b.File());
        await b.ReceiveAsync(a.File());
        Check("gs3a/field: A renames while B pauses the same goal: both edits survive on both devices",
            new[] { a, b }.All(device => device.Store.Lists.Goals.First(goal => goal.Id == runB.Id) is { Name: "Run renamed on A", Pauses.Count: 1 }));

        a.Clock.Now += TimeSpan.FromMinutes(1);
        await a.Goals.DeleteGoalAsync(readA.Id);
        Check("gs3a/delete: deleting a goal leaves its entries and reminders live (hidden while the goal is gone), the goal a tombstone without text",
            a.Store.Lists.Goals.First(goal => goal.Id == readA.Id) is { IsLive: false, Name: "", Notes: null }
            && a.Store.Lists.Entries.Any(entry => entry.GoalId == readA.Id && entry.IsLive) && a.Store.Lists.Reminders.Any(reminder => reminder.GoalId == readA.Id && reminder.IsLive));
        await b.ReceiveAsync(a.File());
        Check("gs3a/delete-travels: the deletion reaches the other device (sync takes tombstones; the backup rule would not)",
            b.Store.Lists.Goals.First(goal => goal.Id == readA.Id).IsLive == false);

        // ---------------------------------------------------------------- Deep work: a raise during a session
        b.Sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        a.Clock.Now += TimeSpan.FromMinutes(1);
        await a.Goals.SetDeepWorkWeeklyAsync(900);
        await b.ReceiveAsync(a.File());
        Check("gs3a/deepwork-raise: a higher weekly target arrives during a session (AB) and applies at once", b.Goals.DeepWorkSettings is { WeeklyMinutes: 900, PendingWeekly: null });
        b.Engine.EndSession();

        // ---------------------------------------------------------------- a lower one waits the receiver's delay from the receiver's clock
        a.Pb = true;
        clk.Now += TimeSpan.FromMinutes(1);
        await a.Goals.SetDeepWorkWeeklyAsync(300);
        G.GoalFieldStamp lowerStamp = a.Goals.DeepWorkSettings.Stamp!;
        b.Wait = TimeSpan.FromMinutes(15);
        clk.Now += TimeSpan.FromMinutes(1);
        DateTimeOffset receipt = clk.Now;
        await b.ReceiveAsync(a.File());
        Check("gs3a/deepwork-lower-waits: a lower weekly target from a PB device waits THIS device's delay (15 min) from its own receipt time; the target stays",
            a.Goals.DeepWorkSettings.WeeklyMinutes == 300 && b.Goals.DeepWorkSettings is { WeeklyMinutes: 900, PendingWeekly: { Amount: 300.0 } pending }
            && pending.AppliesAt == receipt + TimeSpan.FromMinutes(15) && b.Goals.DeepWorkSettings.PendingStamp == lowerStamp,
            $"b={b.Goals.DeepWorkSettings}");
        Check("gs3a/deepwork-lower-waits: the Target tile shows it waiting (Deep work view) and B's file keeps its old value with its old stamp",
            b.Goals.DeepWork?.SecondTarget is { Amount: 900.0, PendingChange.Amount: 300.0 }
            && b.File().Goals!.Single(goal => goal.IsDeepWork) is { SecondTarget.Amount: 900.0 } dwOut && dwOut.Stamps?.Of(G.GoalField.SecondTarget) != lowerStamp);
        int quietLower = a.Events + b.Events;
        string fileLowerA = a.FileText();
        await a.ReceiveAsync(b.File());
        await b.ReceiveAsync(a.File());
        Check("gs3a/no-ping-pong: while B waits, the exchange changes nothing on either side (A keeps 300, B keeps its wait and time)",
            a.Goals.DeepWorkSettings.WeeklyMinutes == 300 && a.FileText() == fileLowerA && a.Events + b.Events == quietLower
            && b.Goals.DeepWorkSettings.PendingWeekly?.AppliesAt == receipt + TimeSpan.FromMinutes(15),
            $"a300={a.Goals.DeepWorkSettings.WeeklyMinutes == 300} file={a.FileText() == fileLowerA} events={a.Events + b.Events - quietLower} at={b.Goals.DeepWorkSettings.PendingWeekly?.AppliesAt}");
        clk.Now += TimeSpan.FromMinutes(14);
        await b.Goals.ApplyPendingIfReadyAsync();
        bool notBefore = b.Goals.DeepWorkSettings.WeeklyMinutes == 900;
        clk.Now += TimeSpan.FromMinutes(2);
        await b.Goals.ApplyPendingIfReadyAsync();
        Check("gs3a/deepwork-lower-waits: not before the receiver's delay ran from its receipt; after it, it lands with the sender's stamp (no echo)",
            notBefore && b.Goals.DeepWorkSettings is { WeeklyMinutes: 300, PendingWeekly: null, PendingStamp: null } && b.Goals.DeepWorkSettings.Stamp == lowerStamp);
        int quietLanded = a.Events;
        await a.ReceiveAsync(b.File());
        Check("gs3a/no-ping-pong: the landed value goes back to A as nothing new", a.Events == quietLanded && a.Goals.DeepWorkSettings.Stamp == lowerStamp);
        a.Pb = false;

        // ---------------------------------------------------------------- held during a session, wait counted from its end
        clk.Now += TimeSpan.FromMinutes(20);
        await a.Goals.SetDeepWorkWeeklyAsync(600); // a raise on A: at once
        await b.ReceiveAsync(a.File());
        a.Pb = true;
        clk.Now += TimeSpan.FromMinutes(1);
        await a.Goals.SetDeepWorkWeeklyAsync(240);
        a.Pb = false;
        b.Sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(60));
        clk.Now += TimeSpan.FromMinutes(1);
        await b.ReceiveAsync(a.File());
        bool held = b.Goals.DeepWorkSettings is { WeeklyMinutes: 600, PendingWeekly.Amount: 240.0, PendingAfterSession: true };
        clk.Now += TimeSpan.FromMinutes(30);
        await b.Goals.ApplyPendingIfReadyAsync();
        bool stillHeld = b.Goals.DeepWorkSettings.WeeklyMinutes == 600;
        b.Engine.EndSession();
        DateTimeOffset ended = clk.Now;
        await b.Goals.ApplyPendingIfReadyAsync();
        bool rebased = b.Goals.DeepWorkSettings is { WeeklyMinutes: 600, PendingAfterSession: false } && b.Goals.DeepWorkSettings.PendingWeekly?.AppliesAt == ended + b.Wait;
        clk.Now += b.Wait - TimeSpan.FromMinutes(1);
        await b.Goals.ApplyPendingIfReadyAsync();
        bool notEarly = b.Goals.DeepWorkSettings.WeeklyMinutes == 600;
        clk.Now += TimeSpan.FromMinutes(2);
        await b.Goals.ApplyPendingIfReadyAsync();
        Check("gs3a/deepwork-session: a lower target arriving during a session (AB) is held, never applied while it runs, and waits the full delay from its end",
            held && stillHeld && rebased && notEarly && b.Goals.DeepWorkSettings.WeeklyMinutes == 240,
            $"held={held} stillHeld={stillHeld} rebased={rebased} notEarly={notEarly} now={b.Goals.DeepWorkSettings}");

        // ---------------------------------------------------------------- ProductaBuddy on the receiver
        clk.Now += TimeSpan.FromMinutes(30);
        await a.Goals.SetDeepWorkWeeklyAsync(500);
        await b.ReceiveAsync(a.File());
        a.Pb = true;
        clk.Now += TimeSpan.FromMinutes(1);
        await a.Goals.SetDeepWorkWeeklyAsync(400);
        b.Pb = true;
        b.Sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        await b.ReceiveAsync(a.File());
        Check("gs3a/deepwork-pb: in ProductaBuddy mode a lower target from another device applies at once, even during a session",
            b.Goals.DeepWorkSettings is { WeeklyMinutes: 400, PendingWeekly: null });
        b.Engine.EndSession();
        clk.Now += TimeSpan.FromMinutes(1);
        await a.Goals.SetDeepWorkWeeklyAsync(350);
        b.WorkLeft = true;
        await b.ReceiveAsync(a.File());
        bool pbHeld = b.Goals.DeepWorkSettings is { WeeklyMinutes: 400, PendingWeekly: { Amount: 350.0, MadeInProductaBuddy: true } };
        b.WorkLeft = false;
        await b.Goals.ApplyPendingIfReadyAsync();
        Check("gs3a/deepwork-pb: the PC's work-hours rule still holds it in PB; it lands once the rule clears", pbHeld && b.Goals.DeepWorkSettings.WeeklyMinutes == 350);
        a.Pb = false;
        b.Pb = false;

        // ---------------------------------------------------------------- Cancel on the receiver stamps its value again
        a.Pb = true;
        clk.Now += TimeSpan.FromMinutes(1);
        await a.Goals.SetDeepWorkWeeklyAsync(120);
        a.Pb = false;
        await b.ReceiveAsync(a.File());
        bool waiting = b.Goals.DeepWorkSettings.PendingWeekly is { Amount: 120.0 };
        await b.Goals.CancelDeepWorkPendingAsync(GS.DeepWorkTargetKind.Weekly);
        G.GoalFieldStamp cancelStamp = b.Goals.DeepWorkSettings.Stamp!;
        await a.ReceiveAsync(b.File());
        Check("gs3a/cancel: Cancel on the receiver keeps its value with a new stamp; the sender takes it back as a raise at once",
            waiting && b.Goals.DeepWorkSettings is { WeeklyMinutes: 350, PendingWeekly: null } && cancelStamp.By == b.Id
            && a.Goals.DeepWorkSettings is { WeeklyMinutes: 350, PendingWeekly: null } && a.Goals.DeepWorkSettings.Stamp == cancelStamp);
        int quietCancel = a.Events + b.Events;
        await b.ReceiveAsync(a.File());
        await a.ReceiveAsync(b.File());
        Check("gs3a/no-ping-pong: after Cancel the two devices settle in one more exchange", a.Events + b.Events == quietCancel, $"events={a.Events + b.Events - quietCancel}");

        // ---------------------------------------------------------------- Track time only travels (a loosening) and its turning off (stricter)
        clk.Now += TimeSpan.FromMinutes(1);
        a.Pb = true;
        await a.Goals.SetTrackTimeOnlyAsync(true);
        a.Pb = false;
        await b.ReceiveAsync(a.File());
        bool ttoWaits = b.Goals.DeepWorkSettings is { TrackTimeOnly: false, PendingTrackTimeOnly: not null };
        clk.Now += b.Wait + TimeSpan.FromMinutes(1);
        await b.Goals.ApplyPendingIfReadyAsync();
        bool ttoLanded = b.Goals.DeepWorkSettings.TrackTimeOnly;
        clk.Now += TimeSpan.FromMinutes(1);
        await a.Goals.SetTrackTimeOnlyAsync(false);
        await a.Goals.SetDeepWorkWeeklyAsync(450);
        await b.ReceiveAsync(a.File());
        Check("gs3a/track-time-only: turning it on elsewhere waits here, then lands; turning it off with a target applies at once",
            ttoWaits && ttoLanded && b.Goals.DeepWorkSettings is { TrackTimeOnly: false, WeeklyMinutes: 450 });

        // ---------------------------------------------------------------- no waiting change travels; the daily target never
        int dailyBefore = b.Daily.Current.DailyMinutes;
        G.Goal pendingGoal = GoalSyncDevice.Habit(Guid.NewGuid(), GS.GoalDefaults.WorkAreaId, "Pending carrier", a.Clock.Now) with
        {
            Kind = G.GoalKind.Amount,
            Target = new G.GoalTarget(G.GoalPeriod.Day, 10, G.GoalUnit.Count, PendingChange: new G.GoalPendingChange(2, a.Clock.Now.AddDays(1))),
        };
        SyncFile crafted = a.File() is var plain ? plain with { Goals = [.. plain.Goals!, G.GoalEdits.New(pendingGoal, a.Id)] } : plain;
        await b.ReceiveAsync(crafted);
        Check("gs3a/pending: an incoming waiting change is ignored (the goal comes in without it); the daily target is untouched",
            b.Store.Lists.Goals.FirstOrDefault(goal => goal.Id == pendingGoal.Id) is { Target.PendingChange: null } && b.Daily.Current.DailyMinutes == dailyBefore);
        clk.Now += TimeSpan.FromMinutes(1);
        await a.Goals.SetDeepWorkWeeklyAsync(60);
        Check("gs3a/pending: this device's own waiting change never goes out (the file carries the value in effect)",
            a.Goals.DeepWorkSettings.PendingWeekly is not null && !a.FileText().Contains("pendingChange", StringComparison.OrdinalIgnoreCase)
            && a.File().Goals!.Single(goal => goal.IsDeepWork).SecondTarget?.Amount == 450);
        await a.Goals.CancelDeepWorkPendingAsync(GS.DeepWorkTargetKind.Weekly);

        // ---------------------------------------------------------------- the tidy rule after an area deleted on one device
        Guid healthArea = Guid.NewGuid();
        clk.Now += TimeSpan.FromMinutes(1);
        await a.Goals.SaveAreaAsync(new G.GoalArea(healthArea, "Health", "favorite", "#E76F51", 3, a.Clock.Now));
        await b.ReceiveAsync(a.File());
        await a.ReceiveAsync(b.File());
        clk.Now += TimeSpan.FromMinutes(1);
        await a.Goals.DeleteAreaAsync(healthArea);
        clk.Now += TimeSpan.FromMinutes(2);
        G.Goal moved = b.Store.Lists.Goals.First(goal => goal.Id == runA.Id);
        await b.Goals.UpdateGoalAsync(moved with { AreaId = healthArea });
        await a.ReceiveAsync(b.File());
        await b.ReceiveAsync(a.File());
        await a.ReceiveAsync(b.File());
        G.Goal tidiedA = a.Store.Lists.Goals.First(goal => goal.Id == runA.Id);
        G.Goal tidiedB = b.Store.Lists.Goals.First(goal => goal.Id == runA.Id);
        Check("gs3a/tidy: a goal moved into an area deleted elsewhere goes to Work on both devices, its Area part stamped by the tidy id, the same lists",
            tidiedA.AreaId == GS.GoalDefaults.WorkAreaId && tidiedB.AreaId == GS.GoalDefaults.WorkAreaId && tidiedA.Stamps?.Of(G.GoalField.Area)?.By == G.GoalAreaTidy.StampId
            && GoalSyncDevice.Text(a) == GoalSyncDevice.Text(b),
            $"A={tidiedA.AreaId} B={tidiedB.AreaId} by={tidiedA.Stamps?.Of(G.GoalField.Area)?.By}");

        // ---------------------------------------------------------------- entry tombstones kept for good; review answers
        Guid entryId = Guid.NewGuid();
        await a.Goals.SaveEntryAsync(new G.GoalEntry(entryId, runA.Id, day, null, 1, G.GoalEntrySource.Hand, a.Clock.Now));
        await a.Goals.DeleteEntryAsync(entryId);
        a.Clock.Now += TimeSpan.FromDays(40);
        await a.Goals.SaveAreaAsync(new G.GoalArea(Guid.NewGuid(), "Later area", "work", "#000000", 9, a.Clock.Now));
        Check("gs3a/entry-tombstones: an entry tombstone is kept for good (40 days later it is still there)",
            a.Store.Lists.Entries.Any(entry => entry.Id == entryId && !entry.IsLive));
        var reviewData = new GS.GoalSourceDataService((_, _) => Task.FromResult<IReadOnlyList<SessionRecord>>([]), () => [], _ => null, _ => false, () => false, a.Store, a.Clock);
        var review = new GS.GoalReviewService(a.Goals, reviewData, a.Clock, () => false);
        var week = new DateOnly(2026, 12, 20);
        await review.DecideAsync(week, runA.Id, G.GoalReviewChoice.KeepGoing);
        G.GoalReviewRecord? record = review.RecordFor(week);
        Check("gs3a/review: a new week's record takes the id from the week; an answer carries its own time",
            record is not null && record.Id == G.GoalReviewIds.For(week) && record.Decisions.Single().DecidedAt == a.Clock.Now);

        // ---------------------------------------------------------------- reminders re-plan once per applied merge
        var reminderSource = new GS.GoalReminderSource(b.Goals, new GS.GoalSourceDataService((_, _) => Task.FromResult<IReadOnlyList<SessionRecord>>([]), () => [], _ => null, _ => false, () => false, b.Store, b.Clock), b.Clock);
        int replans = 0;
        reminderSource.Changed += (_, _) => replans++;
        await a.Goals.SaveReminderAsync(new G.GoalReminder(Guid.NewGuid(), runA.Id, G.GoalReminderDays.EveryDay, new TimeOnly(7, 0), 2, a.Clock.Now));
        int bEvents = b.Events;
        await b.ReceiveAsync(a.File());
        Check("gs3a/one-event: a merge that brings a reminder raises one store change, and the goal reminders re-plan from it",
            b.Events - bEvents == 1 && replans >= 1 && b.Store.Lists.Reminders.Count(reminder => reminder.GoalId == runA.Id && reminder.IsLive) == 1, $"events={b.Events - bEvents} replans={replans}");

        // ---------------------------------------------------------------- a store that isn't ready
        var notMigrated = new GoalSyncDevice("N", Guid.NewGuid(), new Clock(a.Clock.Now), key, migrate: false);
        bool refusedN = !await notMigrated.ReceiveAsync(a.File());
        SyncFile fileN = notMigrated.File();
        var unreadable = new GoalSyncDevice("U", Guid.NewGuid(), new Clock(a.Clock.Now), key, unreadable: true);
        bool refusedU = !await unreadable.ReceiveAsync(a.File());
        SyncFile fileU = unreadable.File();
        Check("gs3a/not-ready: NotMigrated and Unreadable stores refuse a received goals part and their files carry NO goal part (never an empty list)",
            refusedN && refusedU && notMigrated.Store.State == GS.GoalModelState.NotMigrated && unreadable.Store.State == GS.GoalModelState.Unreadable
            && fileN.Goals is null && fileN.GoalAreas is null && fileN.GoalEntries is null && fileN.GoalReminders is null && fileN.GoalReviews is null
            && fileU.Goals is null && fileU.GoalEntries is null && notMigrated.Store.Lists.Goals.Count == 0,
            $"states {notMigrated.Store.State}/{unreadable.Store.State}");

        // ---------------------------------------------------------------- a file without goal parts; a removed device's entries
        int beforeOld = b.Events;
        SyncFile oldApp = a.File() with { Goals = null, GoalAreas = null, GoalEntries = null, GoalReminders = null, GoalReviews = null };
        Check("gs3a/older-file: a file without goal parts (an older app, a QR file) leaves the goals as they are",
            !await b.ReceiveAsync(oldApp) && b.Events == beforeOld);
        var c = new GoalSyncDevice("C", Guid.Parse("c0000000-0000-0000-0000-00000000000c"), clk, key);
        Guid keptEntry = Guid.NewGuid();
        await a.Goals.SaveEntryAsync(new G.GoalEntry(keptEntry, runA.Id, day.AddDays(1), null, 1, G.GoalEntrySource.Hand, clk.Now));
        await b.ReceiveAsync(a.File());
        bool arrived = b.Store.Lists.Entries.Any(entry => entry.Id == keptEntry && entry.IsLive);
        await b.ReceiveAsync(c.File());
        Check("gs3a/removed-device: entries another device brought stay when a file without them arrives (absence never deletes; a removed device's file is refused before this)",
            arrived && b.Store.Lists.Entries.Any(entry => entry.Id == keptEntry && entry.IsLive) && b.Store.Lists.Goals.Any(goal => goal.Id == runA.Id && goal.IsLive));

        // ---------------------------------------------------------------- Beeminder entries from another PC
        Guid beeGoal = runA.Id;
        var bee = new G.GoalEntry(AccountabiliBuddy.App.Services.Beeminder.BeeminderEntries.IdFor(beeGoal, "slug", day), beeGoal, day, null, 42, G.GoalEntrySource.Beeminder, b.Clock.Now);
        GS.GoalLists withBee = b.Store.Lists with { Entries = [.. b.Store.Lists.Entries, bee] };
        Guid pcA = Guid.Parse("a0000000-0000-0000-0000-00000000000a"), pcB = Guid.Parse("b0000000-0000-0000-0000-00000000000b");
        var bm = AccountabiliBuddy.App.Services.Beeminder.BeeminderEntries.Apply(b.Store.Lists, new AccountabiliBuddy.App.Services.Beeminder.BeeminderLink(beeGoal, "slug"), day, new Dictionary<DateOnly, double> { [day] = 42 }, pcA, b.Clock.Now);
        G.GoalEntry fromA = bm.Entries.First(entry => entry.Id == bee.Id);
        GS.GoalLists mixed = bm with { Entries = [.. bm.Entries.Where(entry => entry.Id != bee.Id), fromA, bee with { Id = Guid.NewGuid(), Day = day.AddDays(1) }] };
        G.GoalEntry oldOne = mixed.Entries.First(entry => entry.DeviceId is null && entry.Source == G.GoalEntrySource.Beeminder);
        var pruneB = AccountabiliBuddy.App.Services.Beeminder.BeeminderEntries.Prune(mixed, [], pcB, b.Clock.Now);
        var pruneA = AccountabiliBuddy.App.Services.Beeminder.BeeminderEntries.Prune(mixed, [], pcA, b.Clock.Now);
        Check("gs3afix/beeminder-owner: entries carry the reading PC; a PC without a token removes only its own (and old null-device ones), never another PC's",
            fromA.DeviceId == pcA
            && pruneB.Entries.First(entry => entry.Id == fromA.Id).IsLive && !pruneB.Entries.First(entry => entry.Id == oldOne.Id).IsLive
            && !pruneA.Entries.First(entry => entry.Id == fromA.Id).IsLive && !pruneA.Entries.First(entry => entry.Id == oldOne.Id).IsLive);

        // ---------------------------------------------------------------- backups across devices and platforms
        await BackupChecks(check, a, b, key);

        // ---------------------------------------------------------------- the coordinator: switch, kept copy, QR
        await CoordinatorChecks(check, start);

        // ---------------------------------------------------------------- guards read nothing new
        string src = RepoPaths.Root + "/src/AccountabiliBuddy.App/Services/";
        string[] guardFiles = ["DeepWorkService.cs", "WorkHoursGuard.cs", "UnlockService.cs", "LightsOutService.cs", "PreWorkService.cs", "WorkGateService.cs"];
        bool guardsClean = guardFiles.Select(name => Directory.GetFiles(src, name, SearchOption.AllDirectories).FirstOrDefault())
            .All(path => path is null || !File.ReadAllText(path).Contains("GoalListSync", StringComparison.Ordinal) && !File.ReadAllText(path).Contains("ApplySynced", StringComparison.Ordinal)
                && !File.ReadAllText(path).Contains("Services.Goals", StringComparison.Ordinal));
        string coordinator = File.ReadAllText(Path.Combine(src, "Sync", "SyncCoordinator.cs"));
        Check("gs3a/guards: the guards, the goal unlock and focusDay read nothing of goals sync (grep); the file's goalMinutes is still the goal document",
            guardsClean && coordinator.Contains("GoalMinutes = GoalMinutes?.Invoke()", StringComparison.Ordinal));

        await FixChecks(check, key, start, a);

        // ---------------------------------------------------------------- logs: nothing of the goals' text
        string logs = string.Concat(Dirs.SelectMany(dir => Directory.Exists(dir) ? Directory.GetFiles(dir, "*.log", SearchOption.AllDirectories) : []).Select(File.ReadAllText));
        Check("gs3a/logs: no log under the test folders names a goal, area, note or reason",
            !logs.Contains("secret", StringComparison.OrdinalIgnoreCase) && !logs.Contains("private", StringComparison.OrdinalIgnoreCase) && !logs.Contains("Run (same", StringComparison.Ordinal));

        foreach (GoalSyncDevice device in new[] { a, b, c, notMigrated, unreadable })
        {
            device.Dispose();
        }
    }

    // GS3a review fixes: stamps after the held version (ADR 48), the merge inside the gate, a stale weekly target, backups' Track time only,
    // goals whose tombstone was pruned.
    private static async Task FixChecks(Action<string, bool, string> checkWith, SyncKey key, DateTimeOffset start, GoalSyncDevice other)
    {
        void check(string name, bool ok, string detail = "") => checkWith(name, ok, detail);
        var s = new GoalSyncDevice("S", Guid.Parse("e0000000-0000-0000-0000-00000000000e"), new Clock(start), key);
        G.Goal g = GoalSyncDevice.Habit(Guid.NewGuid(), GS.GoalDefaults.WorkAreaId, "Fix goal", s.Clock.Now);
        await s.Goals.AddGoalAsync(g);
        var day = DateOnly.FromDateTime(start.DateTime);
        DateTimeOffset ahead = start + TimeSpan.FromSeconds(90);
        Guid entryId = Guid.NewGuid(), tombEntryId = Guid.NewGuid(), areaId = Guid.NewGuid(), reminderId = Guid.NewGuid();
        var weekDay = new DateOnly(2026, 12, 27);
        G.GoalEntry heldEntry = new(entryId, g.Id, day, null, 1, G.GoalEntrySource.Hand, ahead);
        await s.Store.ChangeAsync(null, (lists, at) => lists with
        {
            Entries = [.. lists.Entries, heldEntry, heldEntry with { Id = tombEntryId, EditedAt = ahead + TimeSpan.FromSeconds(10) }],
            Areas = [.. lists.Areas, new G.GoalArea(areaId, "Held area", "work", "#000000", 7, ahead)],
            Reminders = [.. lists.Reminders, new G.GoalReminder(reminderId, g.Id, G.GoalReminderDays.EveryDay, new TimeOnly(7, 0), 1, ahead)],
            Reviews = [.. lists.Reviews, new G.GoalReviewRecord(G.GoalReviewIds.For(weekDay), weekDay,
                [new G.GoalReviewDecision(g.Id, G.GoalReviewChoice.KeepGoing) { DecidedAt = ahead }], 1, ahead)],
        });
        s.Clock.Now = start + TimeSpan.FromSeconds(30); // this device's clock is behind the one that made the held versions
        await s.Goals.SaveEntryAsync(heldEntry with { Value = 0, EditedAt = s.Clock.Now });
        await s.Goals.DeleteEntryAsync(tombEntryId);
        await s.Goals.SaveAreaAsync(new G.GoalArea(areaId, "Held area edited", "work", "#000000", 7, s.Clock.Now));
        await s.Goals.SaveReminderAsync(new G.GoalReminder(reminderId, g.Id, G.GoalReminderDays.EveryDay, new TimeOnly(8, 0), 1, s.Clock.Now));
        var reviewData = new GS.GoalSourceDataService((_, _) => Task.FromResult<IReadOnlyList<SessionRecord>>([]), () => [], _ => null, _ => false, () => false, s.Store, s.Clock);
        var review = new GS.GoalReviewService(s.Goals, reviewData, s.Clock, () => false);
        await review.DecideAsync(weekDay, g.Id, G.GoalReviewChoice.Adjust);
        G.GoalEntry savedEntry = s.Store.Lists.Entries.First(entry => entry.Id == entryId);
        G.GoalEntry tomb = s.Store.Lists.Entries.First(entry => entry.Id == tombEntryId);
        G.GoalReviewRecord rec = s.Store.Lists.Reviews.First(r => r.Id == G.GoalReviewIds.For(weekDay));
        check("gs3afix/stamps: a local edit is stamped after the held version it replaces (entry, tombstone, area, reminder, review record and its answer), though this clock is 60 s behind",
            savedEntry.EditedAt > ahead && tomb.Stamp > ahead + TimeSpan.FromSeconds(10) && !tomb.IsLive
            && s.Store.Lists.Areas.First(area => area.Id == areaId).EditedAt > ahead
            && s.Store.Lists.Reminders.First(r => r.Id == reminderId).EditedAt > ahead
            && rec.EditedAt > ahead && rec.Decisions.Single().DecidedAt > ahead && rec.Decisions.Single().Choice == G.GoalReviewChoice.Adjust,
            $"entry {savedEntry.EditedAt - ahead} tomb {tomb.Stamp - ahead} decided {rec.Decisions.Single().DecidedAt - ahead}");
        G.GoalEntry phone = heldEntry; // the phone's tick (T+90) still travels
        GS.GoalLists withPhone = s.Store.Lists with { Entries = s.Store.Lists.Entries.Select(entry => entry.Id == entryId ? phone : entry).ToList() };
        G.GoalSyncLists merged = G.GoalSyncMerge.Merge(GS.GoalStore.ToSync(s.Store.Lists), GS.GoalStore.ToSync(withPhone), s.Clock.Now);
        check("gs3afix/skew: the phone's tick stamped T+90 against this PC's untick at T+30: after the merge the untick (the later decision) wins",
            GS.GoalStore.FromSync(merged).Entries.First(entry => entry.Id == entryId) is { Value: 0 });

        // The merge happens inside the service's gate: a change saved while a received file waits for the gate is not lost.
        var gate = (SemaphoreSlim)typeof(GS.GoalsService).GetField("_deepWorkGate", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(s.Goals)!;
        var sender = new GoalSyncDevice("X", Guid.Parse("e1000000-0000-0000-0000-00000000000f"), s.Clock, key);
        await sender.ReceiveAsync(s.File());
        sender.Clock.Now += TimeSpan.FromMinutes(1);
        await sender.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), g.Id, day.AddDays(-1), null, 1, G.GoalEntrySource.Hand, sender.Clock.Now));
        SyncFile incoming = sender.File();
        await gate.WaitAsync();
        Task<bool> receiving = s.ReceiveAsync(incoming);
        Guid local = Guid.NewGuid();
        await s.Goals.SaveEntryAsync(new G.GoalEntry(local, g.Id, day.AddDays(-2), null, 1, G.GoalEntrySource.Hand, s.Clock.Now));
        await s.Goals.SaveReminderAsync(new G.GoalReminder(Guid.NewGuid(), g.Id, G.GoalReminderDays.EveryDay, new TimeOnly(21, 0), 2, s.Clock.Now));
        gate.Release();
        bool applied = await receiving;
        check("gs3afix/gate: a hand entry and a reminder saved while a received file waits for the gate survive the merge, and the file's entry arrives",
            applied && s.Store.Lists.Entries.Any(entry => entry.Id == local && entry.IsLive) && s.Store.Lists.Entries.Count(entry => entry.Day == day.AddDays(-1) && entry.IsLive) == 1
            && s.Store.Lists.Reminders.Count(r => r.IsLive && r.Time == new TimeOnly(21, 0)) == 1);

        // A stale lower weekly target is ignored (the rule itself), and end to end.
        await s.Goals.SetDeepWorkWeeklyAsync(600);
        s.Clock.Now += TimeSpan.FromMinutes(2);
        await sender.ReceiveAsync(s.File());
        SyncFile old600 = sender.File();
        s.Clock.Now += TimeSpan.FromMinutes(2);
        await s.Goals.SetDeepWorkWeeklyAsync(900);
        await s.ReceiveAsync(old600);
        GS.DeepWorkGoalSettings before = s.Goals.DeepWorkSettings;
        G.GoalFieldStamp own = before.Stamp!;
        MethodInfo received = typeof(GS.GoalsService).GetMethod("Received", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var stale = new G.GoalDeepWorkTargets(600, false, new G.GoalFieldStamp(own.At - TimeSpan.FromMinutes(1), sender.Id));
        var result = (GS.DeepWorkGoalSettings)received.Invoke(s.Goals, [before, stale, own, s.Store.Lists.DeepWorkRecord!])!;
        check("gs3afix/stale-weekly: a received lower weekly target with an older stamp than this PC's raise to 900 is ignored (nothing waits), also end to end",
            result == before && before is { WeeklyMinutes: 900, PendingWeekly: null }, $"{before}");

        // Q656: the backup carries Track time only; a phone-shaped part leaves it alone.
        var pb = new GoalSyncDevice("PB", Guid.Parse("e2000000-0000-0000-0000-0000000000a2"), new Clock(start), key) { Pb = true };
        var access = AccountabiliBuddy.App.Services.Backup.BackupAccess.Goals(pb.Store, pb.Goals, () => false);
        await pb.Goals.SetTrackTimeOnlyAsync(true);
        JsonElement trackExport = access.Export(false)!.Value;
        await pb.Goals.SetDeepWorkWeeklyAsync(700);
        bool offNow = !pb.Goals.DeepWorkSettings.TrackTimeOnly;
        await access.Import(trackExport, false);
        bool restoredOn = pb.Goals.DeepWorkSettings.TrackTimeOnly;
        await access.Import(JsonDocument.Parse("""{"areas":[],"goals":[],"entries":[],"reminders":[],"reviews":[],"includesNotes":false,"deepWork":{}}""").RootElement, false);
        check("gs3afix/trackonly: a PC backup carries trackTimeOnly and a restore keeps it; a phone-shaped part (none) leaves this PC's Track time only on",
            trackExport.GetProperty("deepWork").GetProperty("trackTimeOnly").GetBoolean() && offNow && restoredOn && pb.Goals.DeepWorkSettings.TrackTimeOnly,
            $"export={trackExport.GetProperty("deepWork")} off={offNow} restored={restoredOn}");

        // A goal tombstone old enough to be pruned takes its entries and reminders with it, locally too; a recent one keeps them.
        G.Goal oldGone = GoalSyncDevice.Habit(Guid.NewGuid(), GS.GoalDefaults.WorkAreaId, "Old gone", s.Clock.Now) with { DeletedAt = s.Clock.Now - TimeSpan.FromDays(60) };
        G.Goal newGone = GoalSyncDevice.Habit(Guid.NewGuid(), GS.GoalDefaults.WorkAreaId, "New gone", s.Clock.Now) with { DeletedAt = s.Clock.Now - TimeSpan.FromDays(5) };
        await s.Store.ChangeAsync(null, (lists, at) => lists with
        {
            Goals = [.. lists.Goals, oldGone, newGone],
            Entries = [.. lists.Entries, new G.GoalEntry(Guid.NewGuid(), oldGone.Id, day, null, 1, G.GoalEntrySource.Hand, at), new G.GoalEntry(Guid.NewGuid(), newGone.Id, day, null, 1, G.GoalEntrySource.Hand, at)],
            Reminders = [.. lists.Reminders, new G.GoalReminder(Guid.NewGuid(), oldGone.Id, G.GoalReminderDays.EveryDay, new TimeOnly(6, 0), 3, at)],
        });
        check("gs3afix/pruned-goal: entries and reminders of a goal whose tombstone was pruned are dropped locally; a recent tombstone keeps its entries hidden",
            s.Store.Lists.Goals.All(goal => goal.Id != oldGone.Id) && s.Store.Lists.Entries.All(entry => entry.GoalId != oldGone.Id) && s.Store.Lists.Reminders.All(r => r.GoalId != oldGone.Id)
            && s.Store.Lists.Entries.Any(entry => entry.GoalId == newGone.Id));
        pb.Dispose();
        sender.Dispose();
        s.Dispose();
    }

    private static async Task BackupChecks(Action<string, bool, string> checkWith, GoalSyncDevice a, GoalSyncDevice b, SyncKey key)
    {
        void check(string name, bool ok, string detail = "") => checkWith(name, ok, detail);
        var p = new GoalSyncDevice("P", Guid.Parse("d0000000-0000-0000-0000-00000000000d"), a.Clock, key);
        await p.ReceiveAsync(a.File());
        GoalsAccessPair accessA = new(AccountabiliBuddy.App.Services.Backup.BackupAccess.Goals(a.Store, a.Goals, () => a.Sessions.IsEnforcing));
        JsonElement exported = accessA.Access.Export(false)!.Value;
        G.Goal live = a.Store.Lists.LiveGoals.First(goal => !goal.IsDeepWork);

        // Later edits on A and P, then A restores its backup with Replace: the restored goal is stamped now and wins on P.
        a.Clock.Now += TimeSpan.FromMinutes(5);
        await a.Goals.UpdateGoalAsync(a.Store.Lists.Goals.First(goal => goal.Id == live.Id) with { Name = "Edited after the backup" });
        await p.ReceiveAsync(a.File());
        a.Clock.Now += TimeSpan.FromMinutes(1);
        await p.Goals.UpdateGoalAsync(p.Store.Lists.Goals.First(goal => goal.Id == live.Id) with { Icon = "edited_on_p" });
        a.Clock.Now += TimeSpan.FromMinutes(5);
        string note = await accessA.Access.Import(exported, true);
        G.Goal restored = a.Store.Lists.Goals.First(goal => goal.Id == live.Id);
        await p.ReceiveAsync(a.File());
        check("gs3a/backup: Replace stamps the backup's goals now by this PC; they sync out and win over a later edit on another device",
            restored.Name == live.Name && restored.Stamps?.Of(G.GoalField.Name) is { By: var by, At: var at } && by == a.Id && at == a.Clock.Now
            && p.Store.Lists.Goals.First(goal => goal.Id == live.Id) is { Name: var pName, Icon: var pIcon } && pName == live.Name && pIcon == live.Icon, note);

        // A backup's deletion is never taken.
        G.Goal keeper = a.Store.Lists.LiveGoals.First(goal => !goal.IsDeepWork);
        JsonElement withDeletion = JsonDocument.Parse(exported.GetRawText().Replace("\"id\":\"" + keeper.Id.ToString("D") + "\"", "\"id\":\"" + keeper.Id.ToString("D") + "\",\"deletedAt\":\"2026-11-01T00:00:00+00:00\"")).RootElement;
        await accessA.Access.Import(withDeletion, true);
        check("gs3a/backup: a backup's deletion is never taken (the goal stays live)", a.Store.Lists.Goals.First(goal => goal.Id == keeper.Id).IsLive);

        // Deep work's weekly target from a backup (the phone's shape too) waits when lower; refused in a session.
        a.Clock.Now += TimeSpan.FromMinutes(1);
        await a.Goals.SetDeepWorkWeeklyAsync(800);
        string phoneShaped = """{"areas":[],"goals":[],"entries":[],"reminders":[],"reviews":[],"includesNotes":false,"deepWork":{"weeklyMinutes":200}}""";
        string weeklyNote = await accessA.Access.Import(JsonDocument.Parse(phoneShaped).RootElement, false);
        check("gs3a/backup: a goals backup in the phone's shape restores here; its lower Deep work weekly target waits (never at once)",
            a.Goals.DeepWorkSettings is { WeeklyMinutes: 800, PendingWeekly.Amount: 200.0 } && weeklyNote.Contains("waits", StringComparison.Ordinal), weeklyNote);
        await a.Goals.CancelDeepWorkPendingAsync(GS.DeepWorkTargetKind.Weekly);
        a.Sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        string sessionNote = await accessA.Access.Import(exported, true);
        a.Engine.EndSession();
        check("gs3a/backup: a goals restore during a focus session the user started is refused", sessionNote.Contains("during a focus session", StringComparison.Ordinal), sessionNote);
        check("gs3a/backup: the export carries Deep work's weekly target in the phone's shape (deepWork.weeklyMinutes)",
            accessA.Access.Export(false)!.Value.GetProperty("deepWork").GetProperty("weeklyMinutes").GetInt32() == 800);
        p.Dispose();
    }

    private static async Task CoordinatorChecks(Action<string, bool, string> checkWith, DateTimeOffset start)
    {
        void check(string name, bool ok, string detail = "") => checkWith(name, ok, detail);
        string dir = DataDirGuard.NewFolder("gs3a-pc");
        Dirs.Add(dir);
        var clock = new Clock(start.AddDays(2));
        var db = new LocalDatabase(dir);
        var docs = new SqliteJsonDocumentStore(db, clock);
        var protector = new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector();
        var config = new ConfigurationService(new SqliteProfileStore(db, clock), docs, clock);
        var engine = new SessionEngine(clock);
        var sessions = new SessionController(engine, config, clock);
        var log = new SqliteActivityLog(db, protector);
        var omitted = new OmittedSessionsService(docs);
        var deleted = new DeletedUsageService(docs);
        var privacy = new PrivacySettingsService(docs);
        var sleep = new SleepSettingsService(docs, clock, sessions, () => TimeSpan.FromMinutes(10));
        var dayBar = new DayBarSettingsService(docs);
        var daily = new GoalService(docs);
        daily.LoadBlocking();
        var syncSettings = new SyncSettingsService(docs, protector);
        var received = new ReceivedDevicesService(docs, clock);
        var identity = new SyncIdentityService(docs, protector, received);
        identity.LoadBlocking();
        await identity.CreateGroupAsync();
        var editTimes = new SyncEditTimesService(config, sleep, dayBar, daily, docs, clock);
        editTimes.LoadBlocking();
        var coordinator = new SyncCoordinator(sessions, config, log, omitted, deleted, privacy, sleep, dayBar, daily, docs, syncSettings, identity, received, editTimes);
        coordinator.LoadBlocking();
        var store = new GS.GoalStore(docs, protector, clock);
        GS.GoalsMigration.RunBlocking(db, store, clock, dir);
        var goals = new GS.GoalsService(store, daily, sessions, clock, () => false, () => false, () => TimeSpan.FromMinutes(10));
        store.SelfId = () => identity.DeviceId;
        goals.Self = store.SelfId;
        var goalSync = new GoalListSync(goals, () => identity.DeviceId, clock);
        bool share = true;
        coordinator.ShareTaskLists = () => share;
        coordinator.GoalParts = goalSync.Decorate;
        coordinator.MergeGoals = goalSync.ReceiveAsync;
        MethodInfo build = typeof(SyncCoordinator).GetMethod("BuildOwnFileOnUiThreadAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        MethodInfo accept = typeof(SyncCoordinator).GetMethod("AcceptOnUiThreadAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Task<SyncFile> Build() => (Task<SyncFile>)build.Invoke(coordinator, null)!;
        Task<string?> Accept(byte[] bytes, string method) => (Task<string?>)accept.Invoke(coordinator, [bytes, method, null])!;
        SyncKey key = identity.Key!;

        var phone = new GoalSyncDevice("Phone", Guid.Parse("e0000000-0000-0000-0000-00000000000e"), new Clock(clock.Now), key, kind: SyncDeviceCard.KindPhone);
        G.Goal phoneGoal = GoalSyncDevice.Habit(Guid.Parse("44444444-0000-0000-0000-0000000000e1"), GS.GoalDefaults.WorkAreaId, "Phone secret goal", phone.Clock.Now) with { Notes = "phone private note" };
        await phone.Goals.AddGoalAsync(phoneGoal);
        await phone.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), phoneGoal.Id, DateOnly.FromDateTime(clock.Now.DateTime), null, 1, G.GoalEntrySource.Hand, phone.Clock.Now));

        // Switch off: no part out, none taken in.
        share = false;
        SyncFile offFile = await Build();
        phone.Clock.Now = clock.Now += TimeSpan.FromMinutes(1);
        string? offAnswer = await Accept(SyncFileCodec.Seal(phone.File(), key), SyncDeviceCard.MethodDrive);
        bool offNothing = offFile.Goals is null && offFile.GoalAreas is null && offFile.GoalEntries is null && offFile.GoalReminders is null && offFile.GoalReviews is null
            && store.Lists.Goals.All(goal => goal.Id != phoneGoal.Id) && offAnswer is null;
        check("gs3a/switch: with Sync task lists off the PC's file has none of the five parts and a received one is not applied", offNothing, $"answer={offAnswer}");

        // Back on: merged, nothing lost, one Work and one Deep work.
        share = true;
        phone.Clock.Now = clock.Now += TimeSpan.FromMinutes(1);
        byte[] sealedOn = SyncFileCodec.Seal(phone.File(), key);
        string? onAnswer = await Accept(sealedOn, SyncDeviceCard.MethodDrive);
        SyncFile onFile = await Build();
        check("gs3a/switch: back on, the next file merges (the phone's goal arrives; one Work, one Deep work) and the PC's file carries the parts",
            onAnswer is null && store.Lists.Goals.Any(goal => goal.Id == phoneGoal.Id && goal.Notes == "phone private note")
            && store.Lists.Goals.Count(goal => goal.IsDeepWork) == 1 && store.Lists.Areas.Count(area => area.Id == GS.GoalDefaults.WorkAreaId) == 1
            && onFile.Goals is { Count: > 0 } && onFile.GoalEntries is not null, $"answer={onAnswer}");

        // The kept copy of the received file and the QR file hold no goal part (the stored bytes read back).
        string keptRaw = (await docs.LoadAsync<JsonElement>("sync.received")).GetRawText();
        check("gs3a/kept-copy: the stored copy of a received file holds no goal part, no goal name, note or the history marker",
            !keptRaw.Contains("\"goals\"", StringComparison.Ordinal) && !keptRaw.Contains("goalEntries", StringComparison.Ordinal) && !keptRaw.Contains("goalAreas", StringComparison.Ordinal)
            && !keptRaw.Contains("goalReminders", StringComparison.Ordinal) && !keptRaw.Contains("goalReviews", StringComparison.Ordinal) && !keptRaw.Contains("goalYearsMerged", StringComparison.Ordinal)
            && !keptRaw.Contains("Phone secret", StringComparison.Ordinal) && !keptRaw.Contains("phone private", StringComparison.Ordinal) && keptRaw.Contains(phone.Id.ToString("D"), StringComparison.OrdinalIgnoreCase));
        SyncFile qr = SyncFileBuilder.ForQr(onFile, TimeZoneInfo.Local);
        string qrText = JsonSerializer.Serialize(qr, SyncJson.Options);
        check("gs3a/qr: the PC's QR file carries no goal part and no goal name",
            qr.Goals is null && qr.GoalAreas is null && qr.GoalEntries is null && qr.GoalReminders is null && qr.GoalReviews is null && qr.GoalYearsMerged is null
            && !qrText.Contains("Phone secret", StringComparison.Ordinal) && !qrText.Contains("goalEntries", StringComparison.Ordinal));
        string storedRaw = (await docs.LoadAsync<JsonElement>(GS.GoalStore.ItemsKey)).GetRawText();
        check("gs3a/sealed: the PC's stored goal list after the merge is sealed (no name or note in the clear)",
            !storedRaw.Contains("Phone secret", StringComparison.Ordinal) && !storedRaw.Contains("phone private", StringComparison.Ordinal));

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        phone.Dispose();
    }

    private sealed record GoalsAccessPair(AccountabiliBuddy.App.Services.Backup.GoalsAccess Access);
}

/// <summary>One simulated device for GS3a: its own temp database, clock, session, goals store and rules, and its goals sync.</summary>
internal sealed class GoalSyncDevice : IDisposable
{
    private readonly SyncKey _key;
    private readonly string _kind;

    public GoalSyncDevice(string name, Guid id, Clock clock, SyncKey key, bool migrate = true, bool unreadable = false, string kind = SyncDeviceCard.KindPc)
    {
        Name = name;
        Id = id;
        Clock = clock;
        _key = key;
        _kind = kind;
        Dir = DataDirGuard.NewFolder($"gs3a-{name}");
        GoalSyncWiringChecks.Dirs.Add(Dir);
        Db = new LocalDatabase(Dir);
        Docs = new SqliteJsonDocumentStore(Db, clock);
        var config = new ConfigurationService(new SqliteProfileStore(Db, clock), Docs, clock);
        Engine = new SessionEngine(clock);
        Sessions = new SessionController(Engine, config, clock);
        Daily = new GoalService(Docs);
        Daily.LoadBlocking();
        var protector = new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector();
        Store = new GS.GoalStore(Docs, protector, clock);
        if (unreadable)
        {
            var first = new GS.GoalStore(Docs, protector, clock);
            GS.GoalsMigration.RunBlocking(Db, first, clock, Dir);
            Docs.SaveAsync(GS.GoalStore.ItemsKey, new { data = Convert.ToBase64String(protector.Protect("{not json")) }).GetAwaiter().GetResult();
        }

        if (migrate || unreadable)
        {
            GS.GoalsMigration.RunBlocking(Db, Store, clock, Dir);
        }

        Goals = new GS.GoalsService(Store, Daily, Sessions, clock, () => Pb, () => WorkLeft, () => Wait);
        Store.SelfId = () => Id;
        Goals.Self = () => Id;
        Sync = new GoalListSync(Goals, () => Id, clock);
        Store.Changed += (_, _) => Events++;
    }

    public string Name { get; }

    public Guid Id { get; }

    public Clock Clock { get; }

    public string Dir { get; }

    public LocalDatabase Db { get; }

    public SqliteJsonDocumentStore Docs { get; }

    public SessionEngine Engine { get; }

    public SessionController Sessions { get; }

    public GoalService Daily { get; }

    public GS.GoalStore Store { get; }

    public GS.GoalsService Goals { get; }

    public GoalListSync Sync { get; }

    public bool Pb { get; set; }

    public bool WorkLeft { get; set; }

    public TimeSpan Wait { get; set; } = TimeSpan.FromMinutes(10);

    public int Events { get; private set; }

    public static G.Goal Habit(Guid id, Guid area, string name, DateTimeOffset now)
    {
        return new G.Goal(id, area, name, "directions_run", "#2E7D6B", G.GoalKind.Habit, new G.GoalTarget(G.GoalPeriod.Day, 1, G.GoalUnit.YesNo),
            [new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.Hand)], now, 5, now);
    }

    /// <summary>The store's lists as text (what both devices must agree on).</summary>
    public static string Text(GoalSyncDevice device) => JsonSerializer.Serialize(GS.GoalStore.ToSync(device.Store.Lists), SyncJson.Options);

    /// <summary>This device's file as the others receive it: decorated, then sealed and opened again (the real JSON on the way).</summary>
    public SyncFile File()
    {
        var card = new SyncDeviceCard(Id, Name, _kind, "0.1.133", Clock.Now, [SyncDeviceCard.MethodDrive], false, new Dictionary<Guid, DateTimeOffset>());
        SyncFile built = Sync.Decorate(new SyncFile(SyncFile.CurrentFormatVersion, card, [], [], null, []));
        return SyncFileCodec.Open(SyncFileCodec.Seal(built, _key), _key)!;
    }

    public string FileText()
    {
        SyncFile file = File();
        return JsonSerializer.Serialize(file with { Device = file.Device with { WrittenAt = default } }, SyncJson.Options);
    }

    public Task<bool> ReceiveAsync(SyncFile file) => Sync.ReceiveAsync(file);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Dir, true);
        }
        catch (IOException)
        {
        }
    }
}
