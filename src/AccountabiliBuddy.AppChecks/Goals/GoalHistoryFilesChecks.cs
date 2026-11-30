using AccountabiliBuddy.App.Services.Sync;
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
using G = AccountabiliBuddy.Core.Goals;
using GS = AccountabiliBuddy.App.Services.Goals;
using System.Security.Cryptography;
using System.Text;

namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>
/// GS3b (ADR 79): this PC's derived values (#tag extras, calendar) and the shared goal history files (month and year files) on a fake
/// Drive and a fake relay. Simulated devices: each its own temp database, one shared clock; sealed bytes go through the real codecs.
/// No network: the stores are in-memory fakes with the real limits (the relay's 4 MiB, 64 files, 30-day expiry, no deletes).
/// </summary>
internal static class GoalHistoryFilesChecks
{
    static readonly Guid IdA = Guid.Parse("a0000000-0000-0000-0000-00000000000a");
    static readonly Guid IdB = Guid.Parse("b0000000-0000-0000-0000-00000000000b");
    static readonly Guid IdC = Guid.Parse("c0000000-0000-0000-0000-00000000000c");
    static readonly Guid IdX = Guid.Parse("e0000000-0000-0000-0000-00000000000e");

    static DateTimeOffset Utc(int year, int month, int day, int hour = 12) => new(year, month, day, hour, 0, 0, TimeSpan.Zero);

    public static async Task RunAsync(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);
        SyncKey key = SyncKey.FromSecret(Enumerable.Range(11, SyncKey.SecretBytes).Select(i => (byte)i).ToArray());
        var devices = new List<GoalHistoryDevice>();
        GoalHistoryDevice Make(string name, Guid id, Clock clock) { var d = new GoalHistoryDevice(name, id, clock, key); devices.Add(d); return d; }
        var stray = new List<string>();

        // ================================================================ derived values (tags extras, calendar)
        {
            var clk = new Clock(new DateTimeOffset(2026, 11, 16, 15, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 11, 16, 15, 0, 0))));
            GoalHistoryDevice a = Make("DA", IdA, clk);
            GoalHistoryDevice b = Make("DB", IdB, clk);
            DateOnly today = DateOnly.FromDateTime(clk.Now.LocalDateTime);
            DateTimeOffset At(int hour, int minute = 0) { DateTime local = today.ToDateTime(new TimeOnly(hour, minute)); return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)); }

            Guid tagGoal = Guid.Parse("11111111-0000-0000-0000-0000000000c1");
            Guid calGoal = Guid.Parse("11111111-0000-0000-0000-0000000000c2");
            Guid category = Guid.Parse("22222222-0000-0000-0000-0000000000c1");
            Guid label = Guid.Parse("55555555-0000-0000-0000-0000000000c1");
            G.Goal TimeGoal(Guid id, string name, params G.GoalSourceRule[] rules) => new(id, GS.GoalDefaults.WorkAreaId, name, "timer", "#2E7D6B", G.GoalKind.Time,
                new G.GoalTarget(G.GoalPeriod.Day, 60, G.GoalUnit.Minutes), rules, clk.Now, 5, clk.Now);
            await a.D.Goals.AddGoalAsync(TimeGoal(tagGoal, "Tag goal", new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.FocusTag, Tag: "deep")));
            await a.D.Goals.AddGoalAsync(TimeGoal(calGoal, "Calendar goal", new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.FocusLabel, LabelId: label),
                new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.CalendarCategory, CalendarCategoryId: category)));
            await b.Hear(a);
            await a.Hear(b);

            // A's own session 10:00-10:45 with a #deep task.
            var records = new List<SessionRecord> { new(At(10), SessionMode.Added, null, At(10, 45), null, null) };
            var tasks = new Dictionary<DateTimeOffset, IReadOnlyList<SessionTask>>
            {
                [At(10)] = [new SessionTask(Guid.NewGuid(), "Write", null, [], Labels: ["deep"])],
            };
            var calendar = new Dictionary<Guid, IReadOnlyList<LocalWindow>>();
            var dataA = new GS.GoalSourceDataService((_, _) => Task.FromResult<IReadOnlyList<SessionRecord>>(records.ToList()), () => [],
                start => tasks.GetValueOrDefault(start), _ => false, () => false, a.D.Store, clk) { DeviceId = () => IdA, CalendarWindows = () => calendar };
            var derivedA = new GS.GoalDerivedValuesService(a.D.Store, dataA, clk);
            Check("gs3b/derived: nothing is written before this PC's sessions are read", await derivedA.RunAsync() == 0);
            await dataA.ReloadAsync();
            int first = await derivedA.RunAsync();
            G.GoalEntry? tagEntry = a.D.Store.Lists.Entries.SingleOrDefault(entry => entry.GoalId == tagGoal && entry.Source == G.GoalEntrySource.FocusLocal);
            Check("gs3b/tags: the #tag extra is written once, 45 minutes, marked with this PC, under the deterministic id",
                first == 1 && tagEntry is { Value: 45, IsLive: true } && tagEntry.DeviceId == IdA && tagEntry.Day == today
                && tagEntry.Id == G.GoalDerivedIds.For(tagGoal, G.GoalEntrySource.FocusLocal, IdA, today), $"first={first} entry={tagEntry}");
            Check("gs3b/tags: no entry is written for a goal without a switched-on #tag rule",
                !a.D.Store.Lists.Entries.Any(entry => entry.GoalId == calGoal && entry.Source == G.GoalEntrySource.FocusLocal));

            DateTimeOffset stamp = tagEntry!.EditedAt;
            clk.Now += TimeSpan.FromMinutes(6);
            int again = await derivedA.RunAsync();
            Check("gs3b/no-churn: a run that finds the same values writes nothing and moves no stamp",
                again == 0 && a.D.Store.Lists.Entries.Single(entry => entry.Id == tagEntry.Id).EditedAt == stamp);

            // Counting on A: its own sessions count the tags themselves, its own extra is left out: 45, not 90.
            G.Goal tagOnA = a.D.Store.Lists.Goals.First(goal => goal.Id == tagGoal);
            double minutesA = G.GoalCounting.Day(tagOnA, dataA.Current, today, today).Minutes;
            Check("gs3b/tags-no-double: the PC that wrote the extra counts 45 minutes, not 90 (its own extra is left out)", minutesA == 45, $"minutes={minutesA}");

            // B (no tags in the synced sessions) sees A's session without the label and gets the minutes from A's extra.
            await b.Hear(a);
            var syncedFromA = new List<SyncSession> { new(At(10), At(10, 45), "Work", true, [new SessionTask(Guid.NewGuid(), "Write", null, [])]) };
            var dataB = new GS.GoalSourceDataService((_, _) => Task.FromResult<IReadOnlyList<SessionRecord>>([]), () => [syncedFromA], _ => null, _ => false, () => false,
                b.D.Store, clk) { DeviceId = () => IdB };
            await dataB.ReloadAsync();
            G.Goal tagOnB = b.D.Store.Lists.Goals.First(goal => goal.Id == tagGoal);
            Check("gs3b/tags-other-device: another PC counts A's #tag minutes once, from A's extra (A's synced session carries no tag)",
                G.GoalCounting.Day(tagOnB, dataB.Current, today, today).Minutes == 45);

            // The value changes: updated in place under the same id.
            records[0] = records[0] with { EndedAt = At(11) };
            await dataA.ReloadAsync();
            await derivedA.RunAsync();
            clk.Now += TimeSpan.FromMinutes(6);
            await derivedA.RunAsync();
            List<G.GoalEntry> tagEntries = a.D.Store.Lists.Entries.Where(entry => entry.GoalId == tagGoal && entry.Source == G.GoalEntrySource.FocusLocal).ToList();
            Check("gs3b/tags-update: a changed value updates the same entry in place (one entry, a later stamp)",
                tagEntries.Count == 1 && tagEntries[0].Id == tagEntry.Id && tagEntries[0].Value == 60 && tagEntries[0].EditedAt > stamp);

            // Other devices' entries, hand entries, Beeminder entries: never touched, even inside the cover with no reading.
            Guid foreignId = G.GoalDerivedIds.For(tagGoal, G.GoalEntrySource.FocusLocal, IdB, today.AddDays(-2));
            var foreign = new G.GoalEntry(foreignId, tagGoal, today.AddDays(-2), null, 30, G.GoalEntrySource.FocusLocal, clk.Now, 0, null, IdB);
            var hand = new G.GoalEntry(Guid.NewGuid(), tagGoal, today.AddDays(-3), null, 20, G.GoalEntrySource.Hand, clk.Now);
            var beeminder = new G.GoalEntry(Guid.NewGuid(), tagGoal, today.AddDays(-4), null, 10, G.GoalEntrySource.Beeminder, clk.Now, 0, null, IdB);
            var foreignCalendar = new G.GoalEntry(G.GoalDerivedIds.For(calGoal, G.GoalEntrySource.Calendar, IdB, today.AddDays(-2)), calGoal, today.AddDays(-2), null, 25,
                G.GoalEntrySource.Calendar, clk.Now, 0, null, IdB);
            await a.D.Store.ChangeAsync(null, (lists, _) => lists with { Entries = [.. lists.Entries, foreign, hand, beeminder, foreignCalendar] });
            records.Clear();
            tasks.Clear();
            await dataA.ReloadAsync();
            clk.Now += TimeSpan.FromMinutes(6);
            await derivedA.RunAsync();
            G.GoalEntry ownAfter = a.D.Store.Lists.Entries.Single(entry => entry.Id == tagEntry.Id);
            Check("gs3b/own-ids-only: with no session left, this PC's own value becomes a real 0 and nothing of another device, a hand entry or Beeminder's is touched",
                ownAfter is { Value: 0, IsLive: true }
                && a.D.Store.Lists.Entries.Single(entry => entry.Id == foreignId) == foreign
                && a.D.Store.Lists.Entries.Single(entry => entry.Id == hand.Id) == hand
                && a.D.Store.Lists.Entries.Single(entry => entry.Id == beeminder.Id) == beeminder
                && a.D.Store.Lists.Entries.Single(entry => entry.Id == foreignCalendar.Id) == foreignCalendar);
            Check("gs3b/own-ids-only: the writer itself leaves another device's entry alone inside a cover (Core)",
                G.GoalDerivedWriter.Changes([foreign, foreignCalendar], IdA, [], [new G.GoalDerivedCover(tagGoal, G.GoalEntrySource.FocusLocal, today.AddDays(-5), today),
                    new G.GoalDerivedCover(calGoal, G.GoalEntrySource.Calendar, today.AddDays(-5), today)], clk.Now).Count == 0);

            // Calendar: the minutes beyond the focus windows (10:00-10:45 focus, calendar 10:30-11:30 -> 45 more).
            records.Add(new SessionRecord(At(10), SessionMode.Added, null, At(10, 45), null, null));
            tasks[At(10)] = [new SessionTask(Guid.NewGuid(), "Write", null, [], CategoryId: label)];
            calendar[category] = [new LocalWindow(At(10, 30).LocalDateTime, At(11, 30).LocalDateTime)];
            await dataA.ReloadAsync();
            clk.Now += TimeSpan.FromMinutes(6);
            await derivedA.RunAsync();
            G.GoalEntry? calEntry = a.D.Store.Lists.Entries.SingleOrDefault(entry => entry.GoalId == calGoal && entry.Source == G.GoalEntrySource.Calendar && entry.DeviceId == IdA);
            Check("gs3b/calendar: the calendar extra is the minutes beyond every focus window the PC knows (45), marked with this PC",
                calEntry is { Value: 45, IsLive: true } && calEntry.Id == G.GoalDerivedIds.For(calGoal, G.GoalEntrySource.Calendar, IdA, today),
                $"entry={calEntry} extra={G.GoalDerivedMinutes.CalendarExtra(a.D.Store.Lists.Goals.First(goal => goal.Id == calGoal), dataA.Current, today)} windows={dataA.Current.CalendarWindows?.Count} focus={dataA.Current.Focus.Count}");

            // Never in focus totals / guards (ADR 58).
            G.Goal deepWork = a.D.Store.Lists.DeepWorkRecord!;
            double deepMinutes = G.GoalCounting.Day(deepWork, dataA.Current, today, today).Minutes;
            double focusMinutes = Math.Floor(G.GoalFocusAttribution.FocusWindows(dataA.Current.Focus, [new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.FocusAll)], true)
                .Sum(window => (window.End - window.Start).TotalMinutes));
            Check("gs3b/calendar-not-focus: Deep work and the focus windows stay at the session's 45 minutes; the calendar value reaches no focus total",
                deepMinutes == 45 && focusMinutes == 45, $"deep={deepMinutes} focus={focusMinutes}");
            string servicesDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Documents", "Developer", "repos", "AccountabiliBuddy-tasks-ui", "src", "AccountabiliBuddy.App", "Services"));
            string repoServices = RepoPaths.Root + "/src/AccountabiliBuddy.App/Services";
            if (!Directory.Exists(repoServices)) { repoServices = servicesDir; }
            bool guardsClean = Directory.GetFiles(repoServices, "*.cs", SearchOption.AllDirectories)
                .Where(path => Path.GetFileName(path).Contains("Guard", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path) is "DeepWorkService.cs" or "FocusDayService.cs")
                .All(path =>
                {
                    string text = File.ReadAllText(path);
                    return !text.Contains("GoalEntry", StringComparison.Ordinal) && !text.Contains("GoalDerived", StringComparison.Ordinal) && !text.Contains("GoalCounting", StringComparison.Ordinal);
                });
            Check("gs3b/calendar-not-focus: no guard, Deep work or focus-day service reads a goal entry or a derived value (grep)", guardsClean);
            string beeminderText = File.ReadAllText(Path.Combine(repoServices, "Beeminder", "BeeminderEntries.cs"));
            Check("gs3b/beeminder: Beeminder entries ride the same device marking (written with the PC's id, changed only by a PC with a token)",
                beeminderText.Contains("DeviceId", StringComparison.Ordinal) && G.GoalDerivedWriter.MayChange(beeminder with { DeviceId = IdA }, IdA, true)
                && !G.GoalDerivedWriter.MayChange(beeminder with { DeviceId = IdA }, IdA, false) && !G.GoalDerivedWriter.MayChange(hand, IdA, true));

            // No group yet: nothing is written (no id to mark the values with).
            var lone = new GoalHistoryDevice("DL", Guid.Parse("d0000000-0000-0000-0000-00000000000d"), clk, key, inGroup: false);
            lone.D.Store.SelfId = () => Guid.Empty;
            devices.Add(lone);
            var loneData = new GS.GoalSourceDataService((_, _) => Task.FromResult<IReadOnlyList<SessionRecord>>(records.ToList()), () => [], start => tasks.GetValueOrDefault(start),
                _ => false, () => false, lone.D.Store, clk);
            await loneData.ReloadAsync();
            Check("gs3b/derived: a PC that is not in a group writes nothing", await new GS.GoalDerivedValuesService(lone.D.Store, loneData, clk).RunAsync() == 0);
        }

        // ================================================================ history files on a fake Drive
        GoalHistoryBackend driveBackend;
        GoalHistoryFakeStore drive;
        GoalHistoryDevice dA, dB, dC;
        Guid g1 = Guid.Parse("33333333-0000-0000-0000-0000000000a1");
        Guid g2 = Guid.Parse("33333333-0000-0000-0000-0000000000a2");
        Guid g3 = Guid.Parse("33333333-0000-0000-0000-0000000000a3");
        var may = new Clock(Utc(2026, 5, 10));
        {
            driveBackend = new GoalHistoryBackend(may);
            drive = new GoalHistoryFakeStore(driveBackend, relay: false);
            dA = Make("HA", IdA, may);
            dB = Make("HB", IdB, may);
            await dA.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(g1, GS.GoalDefaults.WorkAreaId, "Run", may.Now));
            await dB.Hear(dA);
            await dA.Hear(dB);
            Guid e1 = Guid.Parse("44444444-0000-0000-0000-0000000000a1");
            Guid e2 = Guid.Parse("44444444-0000-0000-0000-0000000000b2");
            await dA.D.Goals.SaveEntryAsync(new G.GoalEntry(e1, g1, new DateOnly(2026, 5, 10), null, 1, G.GoalEntrySource.Hand, may.Now));
            may.Now = Utc(2026, 5, 11);
            await dB.D.Goals.SaveEntryAsync(new G.GoalEntry(e2, g1, new DateOnly(2026, 5, 11), null, 1, G.GoalEntrySource.Hand, may.Now));

            GoalHistoryRun ra = await dA.History.RunAsync(drive, CancellationToken.None);
            string name = driveBackend.Files.Keys.SingleOrDefault() ?? "";
            byte[] bytes = driveBackend.Files.Values.FirstOrDefault().Bytes ?? [];
            Check("gs3b/history-write: the first run writes the month the device holds entries for, one file, an opaque name, sealed (header ABM1, no text)",
                ra.Written == 1 && driveBackend.Files.Count == 1 && System.Text.RegularExpressions.Regex.IsMatch(name, "^[0-9a-f]{12}\\.abgh$")
                && GoalHistoryNames.IsHistoryFile(bytes) && Encoding.ASCII.GetString(bytes[..4]) == "ABM1" && !Encoding.UTF8.GetString(bytes).Contains("Run", StringComparison.Ordinal)
                && G.GoalHistoryCodec.OpenMonth(bytes, key) is { Year: 2026, Month: 5 } month && month.DeviceId == IdA && month.Entries.Any(entry => entry.Id == e1), $"written={ra.Written}");
            Check("gs3b/history-write: the history rows are not in the regular sync file (the file holds the marker field only, none yet)",
                !dA.D.FileText().Contains("ABM1", StringComparison.Ordinal) && dA.D.File().GoalYearsMerged is null);

            GoalHistoryRun rb = await dB.History.RunAsync(drive, CancellationToken.None);
            await dA.History.RunAsync(drive, CancellationToken.None);
            Check("gs3b/history-read: B reads A's month file and writes its own; A then reads B's: both hold both entries",
                rb.Read == 1 && rb.Written == 1 && driveBackend.Files.Count == 2
                && new[] { dA, dB }.All(device => device.D.Store.Lists.Entries.Any(entry => entry.Id == e1) && device.D.Store.Lists.Entries.Any(entry => entry.Id == e2)));

            // At most daily; content unchanged writes nothing; a new day writes.
            await dA.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), g1, new DateOnly(2026, 5, 11), null, 1, G.GoalEntrySource.Hand, may.Now));
            GoalHistoryRun same = await dA.History.RunAsync(drive, CancellationToken.None);
            may.Now = Utc(2026, 5, 12, 14);
            GoalHistoryRun next = await dA.History.RunAsync(drive, CancellationToken.None);
            GoalHistoryRun quiet = await dA.History.RunAsync(drive, CancellationToken.None);
            Check("gs3b/history-write: at most once a day per file; a day later the changed month is written; unchanged content writes nothing",
                same.Written == 0 && next.Written == 1 && quiet.Written == 0, $"same={same.Written} next={next.Written} quiet={quiet.Written}");
            Check("gs3b/history-write: a month whose content did not change is not rewritten and not read again (nothing new for B, no entry churn)",
                (await dB.History.RunAsync(drive, CancellationToken.None)) is { Read: 1 } && (await dB.History.RunAsync(drive, CancellationToken.None)).Read == 0);

            // ---- a device joining much later: the regular file has only the last 90 days, the history files bring the rest.
            may.Now = Utc(2026, 9, 15);
            dC = Make("HC", IdC, may);
            dC.Known[IdA] = (true, may.Now);
            dC.Known[IdB] = (true, may.Now);
            GoalHistoryRun beforeGoals = await dC.History.RunAsync(drive, CancellationToken.None);
            Check("gs3b/history-order: a PC new to the group that reads history files before any regular file has merged keeps nothing and records nothing as read",
                beforeGoals.Read == 0 && dC.D.Store.Lists.Entries.Count == 0 && dC.State.Value.Transport("drive").Read.Count == 0, $"read={beforeGoals.Read}");
            await dC.Hear(dA);
            await dC.Hear(dB);
            Check("gs3b/history-order: the regular files bring the goal but not the old entries (outside the 90-day window)",
                dC.D.Store.Lists.Goals.Any(goal => goal.Id == g1) && !dC.D.Store.Lists.Entries.Any(entry => entry.Id == e1));
            GoalHistoryRun afterGoals = await dC.History.RunAsync(drive, CancellationToken.None);
            Check("gs3b/history-order: once the goals part has merged, the history files are read (all of them) and the old entries land",
                afterGoals.Read >= 2 && dC.D.Store.Lists.Entries.Any(entry => entry.Id == e1) && dC.D.Store.Lists.Entries.Any(entry => entry.Id == e2), $"read={afterGoals.Read}");

            // ---- Q649: a pruned goal's rows never keep a file unread; a goal that has not arrived yet does.
            Guid pruned = Guid.Parse("33333333-0000-0000-0000-0000000000f1");
            await dC.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(pruned, GS.GoalDefaults.WorkAreaId, "Temporary", may.Now));
            await dC.D.Goals.DeleteGoalAsync(pruned);
            may.Now = Utc(2026, 10, 25);
            await dC.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), g1, new DateOnly(2026, 10, 25), null, 1, G.GoalEntrySource.Hand, may.Now));
            Check("gs3b/q649: the id of a goal whose tombstone went at 30 days is kept (and persisted); a goal still held is not",
                dC.History.PrunedGoals.Contains(pruned) && !dC.History.PrunedGoals.Contains(g1)
                && dC.D.Store.Lists.Goals.All(goal => goal.Id != pruned));
            dC.Known[IdX] = (true, may.Now);
            await WriteMonth(drive, key, IdX, 2026, 6, Utc(2026, 6, 20),
                [new G.GoalEntry(Guid.NewGuid(), pruned, new DateOnly(2026, 6, 20), null, 1, G.GoalEntrySource.Hand, Utc(2026, 6, 20))]);
            Guid unseen = Guid.Parse("33333333-0000-0000-0000-0000000000f2");
            await WriteMonth(drive, key, IdX, 2026, 7, Utc(2026, 7, 20),
                [new G.GoalEntry(Guid.NewGuid(), unseen, new DateOnly(2026, 7, 20), null, 1, G.GoalEntrySource.Hand, Utc(2026, 7, 20))]);
            await dC.History.RunAsync(drive, CancellationToken.None);
            var readSet = dC.State.Value.Transport("drive").Read.Keys.ToHashSet();
            string juneKey = GoalHistoryNames.KeyText(G.GoalHistoryFileKey.ForMonth(IdX, 2026, 6));
            string julyKey = GoalHistoryNames.KeyText(G.GoalHistoryFileKey.ForMonth(IdX, 2026, 7));
            Check("gs3b/q649: a file whose only dropped rows belong to a pruned goal is recorded as read; one with rows of a goal that has not arrived is not",
                readSet.Contains(juneKey) && !readSet.Contains(julyKey));
            await dC.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(unseen, GS.GoalDefaults.WorkAreaId, "Arrives later", may.Now));
            GoalHistoryRun later = await dC.History.RunAsync(drive, CancellationToken.None);
            GoalHistoryRun laterAgain = await dC.History.RunAsync(drive, CancellationToken.None);
            Check("gs3b/q649: once the goal has arrived the unread file is read and its rows land; the next pass downloads nothing again (the pruned goal's file included)",
                dC.State.Value.Transport("drive").Read.ContainsKey(julyKey) && dC.D.Store.Lists.Entries.Any(entry => entry.GoalId == unseen)
                && later.Read >= 1 && laterAgain.Read == 0, $"read={later.Read}/{laterAgain.Read}");

            // ---- a stale device is read in full again.
            may.Now = Utc(2026, 12, 30);
            await dA.History.RunAsync(drive, CancellationToken.None);
            GoalHistoryRun fresh = await dA.History.RunAsync(drive, CancellationToken.None);
            may.Now = Utc(2027, 4, 15);
            GoalHistoryRun stale = await dA.History.RunAsync(drive, CancellationToken.None);
            Check("gs3b/stale: a device not merged for over 90 days has its unchanged month files read in full again; a recent one does not",
                fresh.Read == 0 && stale.Read >= 1, $"fresh={fresh.Read} stale={stale.Read}");
        }

        // ================================================================ the yearly roll-up, merge markers and removal (Drive)
        {
            var clk = new Clock(Utc(2026, 12, 20));
            var backend = new GoalHistoryBackend(clk);
            var store = new GoalHistoryFakeStore(backend, relay: false);
            GoalHistoryDevice r1 = Make("RA", IdA, clk);
            GoalHistoryDevice r2 = Make("RB", IdB, clk);
            await r1.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(g1, GS.GoalDefaults.WorkAreaId, "Run", clk.Now));
            await r2.Hear(r1);
            await r1.Hear(r2);
            await r1.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), g1, new DateOnly(2026, 12, 20), null, 1, G.GoalEntrySource.Hand, clk.Now));
            await r2.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), g1, new DateOnly(2026, 12, 21), null, 2, G.GoalEntrySource.Hand, clk.Now));
            await r1.History.RunAsync(store, CancellationToken.None);
            await r2.History.RunAsync(store, CancellationToken.None);
            clk.Now = Utc(2027, 1, 10);
            await r1.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), g1, new DateOnly(2027, 1, 10), null, 1, G.GoalEntrySource.Hand, clk.Now));
            await r2.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), g1, new DateOnly(2027, 1, 10), null, 3, G.GoalEntrySource.Hand, clk.Now));
            await r1.History.RunAsync(store, CancellationToken.None);
            await r2.History.RunAsync(store, CancellationToken.None);
            clk.Now = Utc(2027, 1, 20);
            GoalHistoryRun january = await r1.History.RunAsync(store, CancellationToken.None);
            Check("gs3b/rollup: nothing is rolled before 1 February of the next year", january.Rolled == 0 && !backend.Files.Keys.Any(n => YearFiles(backend, key).Contains(n)));

            clk.Now = Utc(2027, 2, 2);
            GoalHistoryRun rolled = await r1.History.RunAsync(store, CancellationToken.None);
            // Another active device has not merged the year file yet: nothing is removed.
            await r1.Hear(r2);
            GoalHistoryRun early = await r1.History.RunAsync(store, CancellationToken.None);
            int decemberFiles = backend.Files.Keys.Count(n => MonthFileOf(backend, key, n, 12));
            Check("gs3b/removal: a month file is not removed while another active device has not merged the year file",
                early.Removed == 0 && decemberFiles == 2, $"removed={early.Removed} december={decemberFiles}");
            GoalHistoryRun notRoller = await r2.History.RunAsync(store, CancellationToken.None);
            List<G.GoalHistoryYear> years = OpenYears(backend, key);
            Check("gs3b/rollup: the lowest-id active PC rolls the finished year (both devices' December files) into one year file; the other PC does not",
                rolled.Rolled == 1 && notRoller.Rolled == 0 && years.Count == 1 && years[0].RolledBy == IdA && years[0].Year == 2026
                && years[0].Months.Count(piece => piece.Month == 12) == 2 && years[0].Entries.Count == 2, $"rolled={rolled.Rolled}/{notRoller.Rolled} years={years.Count}");
            Check("gs3b/rollup: the roller merges and marks its own year file (goalYearsMerged in its next regular file); the other PC marked what it read",
                r1.History.Marker is { Count: 1 } marker && marker[0].Year == 2026 && marker[0].RolledBy == IdA
                && r1.D.File().GoalYearsMerged is { Count: 1 } && r2.History.Marker is { Count: 1 });
            Check("gs3b/rollup: the marker is not in the copy of a received file this PC keeps for display (privacy), but is kept per device for the rules",
                SyncCoordinator.KeptCopy(r1.D.File(), null).GoalYearsMerged is null);

            await r1.Hear(r2);
            await r2.Hear(r1);
            r1.Known[IdX] = (false, clk.Now); // a phone on an older app: it sends no goal parts, so it never holds a month file back
            r2.Known[IdX] = (false, clk.Now);
            GoalHistoryRun r1Removes = await r1.History.RunAsync(store, CancellationToken.None);
            GoalHistoryRun r2Removes = await r2.History.RunAsync(store, CancellationToken.None);
            int decemberAfter = backend.Files.Keys.Count(n => MonthFileOf(backend, key, n, 12));
            int januaryAfter = backend.Files.Keys.Count(n => MonthFileOf(backend, key, n, 1));
            Check("gs3b/removal: once every active device merged the year file each deletes its own December file (Drive); the open January files stay",
                r1Removes.Removed == 1 && r2Removes.Removed == 1 && decemberAfter == 0 && januaryAfter == 2 && backend.Files.Keys.Count(n => YearFiles(backend, key).Contains(n)) == 1,
                $"removed={r1Removes.Removed}/{r2Removes.Removed} december={decemberAfter} january={januaryAfter}");
            GoalHistoryRun noRewrite = await r1.History.RunAsync(store, CancellationToken.None);
            Check("gs3b/removal: a removed month file is not written again", noRewrite.Written == 0 && backend.Files.Keys.Count(n => MonthFileOf(backend, key, n, 12)) == 0);

            // A device that joins afterwards gets December from the year file.
            GoalHistoryDevice r3 = Make("RC", IdC, clk);
            r3.Known[IdA] = (true, clk.Now);
            r3.Known[IdB] = (true, clk.Now);
            await r3.Hear(r1);
            await r3.Hear(r2);
            await r3.History.RunAsync(store, CancellationToken.None);
            Check("gs3b/rollup: a device that joins after the removal still gets the finished year from the year file",
                r3.D.Store.Lists.Entries.Count(entry => entry.Day.Year == 2026) == 2);
        }

        // ================================================================ two PCs that both think they roll: no data loss
        {
            var clk = new Clock(Utc(2026, 11, 5));
            var backend = new GoalHistoryBackend(clk);
            var store = new GoalHistoryFakeStore(backend, relay: false);
            GoalHistoryDevice p1 = Make("PA", IdA, clk);
            GoalHistoryDevice p2 = Make("PB", IdB, clk);
            await p1.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(g1, GS.GoalDefaults.WorkAreaId, "Run", clk.Now));
            await p2.Hear(p1);
            await p1.Hear(p2);
            var ids = new List<Guid>();
            async Task Add(GoalHistoryDevice device, int day)
            {
                Guid id = Guid.NewGuid();
                ids.Add(id);
                await device.D.Goals.SaveEntryAsync(new G.GoalEntry(id, g1, new DateOnly(2026, 11, day), null, 1, G.GoalEntrySource.Hand, clk.Now));
            }

            await Add(p1, 5);
            await Add(p2, 6);
            await p1.History.RunAsync(store, CancellationToken.None);
            await p2.History.RunAsync(store, CancellationToken.None);
            // P2 last heard P1 long ago: P2 sees no other active PC and rolls too; both list the same files before either has rolled.
            p2.Known[IdA] = (true, Utc(2026, 11, 5));
            p2.State.Value.LastRegularMerge[IdA] = Utc(2026, 8, 1);
            p2.State.Value.LastMergeFrom[IdA] = Utc(2026, 8, 1);
            clk.Now = Utc(2027, 2, 5);
            p2.Known[IdA] = (true, Utc(2026, 8, 1));
            backend.SnapshotListing = true;
            GoalHistoryRun x1 = await p1.History.RunAsync(store, CancellationToken.None);
            GoalHistoryRun x2 = await p2.History.RunAsync(store, CancellationToken.None);
            backend.SnapshotListing = false;
            List<G.GoalHistoryYear> years = OpenYears(backend, key);
            Check("gs3b/two-rollers: both PCs roll the same year, each into its own file (keyed by the rolling PC): two files, nothing overwritten",
                x1.Rolled == 1 && x2.Rolled == 1 && years.Count == 2 && years.Select(year => year.RolledBy).Distinct().Count() == 2, $"years={years.Count}");
            await p1.Hear(p2);
            await p2.Hear(p1);
            await p1.History.RunAsync(store, CancellationToken.None);
            await p2.History.RunAsync(store, CancellationToken.None);
            Check("gs3b/two-rollers: every entry is in both year files, on both devices, and both year files are marked merged by both",
                years.All(year => ids.All(id => year.Entries.Any(entry => entry.Id == id)))
                && new[] { p1, p2 }.All(device => ids.All(id => device.D.Store.Lists.Entries.Any(entry => entry.Id == id)))
                && p1.History.Marker!.Count == 2 && p2.History.Marker!.Count == 2);
        }

        // ================================================================ the relay: names, 25-day re-upload, expiry, no deletes, limits
        {
            var clk = new Clock(Utc(2026, 11, 20));
            var backend = new GoalHistoryBackend(clk);
            var relay = new GoalHistoryFakeStore(backend, relay: true);
            GoalHistoryDevice y1 = Make("YA", IdA, clk);
            GoalHistoryDevice y2 = Make("YB", IdB, clk);
            await y1.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(g1, GS.GoalDefaults.WorkAreaId, "Run", clk.Now));
            await y2.Hear(y1);
            await y1.Hear(y2);
            await y1.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), g1, new DateOnly(2026, 11, 20), null, 1, G.GoalEntrySource.Hand, clk.Now));
            await y2.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), g1, new DateOnly(2026, 11, 21), null, 1, G.GoalEntrySource.Hand, clk.Now));
            await y1.History.RunAsync(relay, CancellationToken.None);
            await y2.History.RunAsync(relay, CancellationToken.None);
            clk.Now = Utc(2026, 11, 22);
            await y1.History.RunAsync(relay, CancellationToken.None);
            await y2.History.RunAsync(relay, CancellationToken.None);
            await y1.History.RunAsync(relay, CancellationToken.None);
            Check("gs3b/relay: files go under names the relay accepts (12 hex + .absync), sealed, within 4 MiB; both devices read each other's",
                backend.Files.Count == 2 && backend.Files.Keys.All(n => System.Text.RegularExpressions.Regex.IsMatch(n, "^[0-9a-f]{12}\\.absync$"))
                && backend.Files.Values.All(f => f.Bytes.Length < 4 * 1024 * 1024 && GoalHistoryNames.IsHistoryFile(f.Bytes))
                && y1.D.Store.Lists.Entries.Count(entry => entry.IsLive) == 2 && relay.MaxFileBytes == 4 * 1024 * 1024);
            Check("gs3b/relay: the real relay store takes the relay's limits (4 MiB, 64 files, expires, never deletes)",
                RelayGoalHistoryStore.RelayMaxFileBytes == 4 * 1024 * 1024 && RelayGoalHistoryStore.RelayMaxFiles == 64);

            Check("gs3b/relay: the sync reader knows a history file's name without downloading it (and not a sync file's)",
                y1.History.IsHistoryName(backend.Files.Keys.First(), ".absync") && !y1.History.IsHistoryName(SyncFolderService.FileNameFor(key.GroupId, IdA), ".absync")
                && !y1.History.IsHistoryName("0123456789ab.absync", ".absync"));
            // A regular-file reader on the relay skips history files.
            Check("gs3b/relay: a history file's header is recognised, so the regular sync reader leaves it alone (a sync file's is not)",
                GoalHistoryNames.IsHistoryFile(backend.Files.Values.First().Bytes) && !GoalHistoryNames.IsHistoryFile(SyncFileCodec.Seal(y1.D.File(), key)));

            Dictionary<string, int> putsBefore = new(backend.Puts);
            clk.Now = Utc(2026, 12, 6);
            GoalHistoryRun early = await y1.History.RunAsync(relay, CancellationToken.None);
            Check("gs3b/reupload: before 25 days nothing is put again", early.Reuploaded == 0 && backend.Puts.Count == putsBefore.Count && backend.Puts.All(pair => pair.Value == putsBefore[pair.Key]));
            clk.Now = Utc(2026, 12, 18);
            GoalHistoryRun r25 = await y1.History.RunAsync(relay, CancellationToken.None);
            string y1Name = backend.Files.Keys.Single(n => MonthFileOf(backend, key, n, 11, IdA));
            Check("gs3b/reupload: after 25 days each own month file is put again (its relay time moves)",
                r25.Reuploaded == 1 && backend.Files[y1Name].At == clk.Now && backend.Puts[y1Name] == putsBefore[y1Name] + 1, $"reuploaded={r25.Reuploaded}");
            clk.Now = Utc(2027, 1, 12);
            backend.Expire(relay: true);
            Check("gs3b/reupload: 52 days after the first write the re-uploaded file is still on the relay; the other device's (not put again) expired",
                backend.Files.ContainsKey(y1Name) && backend.Files.Count == 1, $"files={backend.Files.Count}");
            clk.Now = Utc(2027, 1, 20);
            GoalHistoryRun again = await y1.History.RunAsync(relay, CancellationToken.None);
            Check("gs3b/reupload: a file that went missing is written again", again.Written + again.Reuploaded >= 1);
            Check("gs3b/relay: this PC never deleted anything on the relay", backend.Deleted.Count == 0);

            // Roll-up and removal on the relay: nothing deleted, the removed month is simply not put again and expires.
            clk.Now = Utc(2027, 2, 3);
            await y2.History.RunAsync(relay, CancellationToken.None);
            await y1.History.RunAsync(relay, CancellationToken.None);
            await y2.History.RunAsync(relay, CancellationToken.None);
            await y1.Hear(y2);
            await y2.Hear(y1);
            await y1.History.RunAsync(relay, CancellationToken.None);
            GoalHistoryRun relayRemove1 = await y1.History.RunAsync(relay, CancellationToken.None);
            GoalHistoryRun relayRemove2 = await y2.History.RunAsync(relay, CancellationToken.None);
            Check("gs3b/relay-removal: removing a rolled-up month on the relay deletes nothing (it is only not put again)",
                backend.Deleted.Count == 0 && y1.State.Value.Transport("relay").Removed.Count >= 1
                && y1.State.Value.Transport("relay").Removed.Count + y2.State.Value.Transport("relay").Removed.Count >= 1,
                $"removed={relayRemove1.Removed}/{relayRemove2.Removed} deleted={backend.Deleted.Count}");
            Dictionary<string, int> beforeLater = new(backend.Puts);
            clk.Now = Utc(2027, 3, 1);
            await y1.History.RunAsync(relay, CancellationToken.None);
            await y2.History.RunAsync(relay, CancellationToken.None);
            string removedName = y1.State.Value.Transport("relay").Removed.Count > 0
                ? GoalHistoryNames.NameFor(key.GroupId, y1.State.Value.Transport("relay").Written[y1.State.Value.Transport("relay").Removed.First()].Key, ".absync")
                : "";
            Check("gs3b/relay-removal: a month that rolled up is not put again after its removal; the year file is (kept alive every 25 days)",
                removedName.Length > 0 && backend.Puts.GetValueOrDefault(removedName) == beforeLater.GetValueOrDefault(removedName)
                && backend.Puts.Where(pair => YearFiles(backend, key).Contains(pair.Key)).Any(pair => pair.Value >= 1));
            string yearName = YearFiles(backend, key).First();
            int getsBefore = backend.Gets.GetValueOrDefault(yearName);
            clk.Now = Utc(2027, 3, 30);
            await y1.History.RunAsync(relay, CancellationToken.None);
            int getsMid = backend.Gets.GetValueOrDefault(yearName);
            await y2.History.RunAsync(relay, CancellationToken.None);
            Check("gs3b/reupload: the year file is put again as it is (same bytes); a reader whose copy has the same tag does not download it again",
                backend.Puts[yearName] >= 2 && backend.Gets.GetValueOrDefault(yearName) - getsMid <= 0, $"puts={backend.Puts[yearName]} gets={backend.Gets.GetValueOrDefault(yearName) - getsMid} before={getsBefore}");
        }

        // ---- size and file-count limits
        {
            var clk = new Clock(Utc(2026, 11, 22));
            var backend = new GoalHistoryBackend(clk);
            GoalHistoryDevice big = Make("ZA", IdA, clk);
            await big.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(g1, GS.GoalDefaults.WorkAreaId, "Run", clk.Now));
            var many = Enumerable.Range(0, 400).Select(i => new G.GoalEntry(Guid.NewGuid(), g1, new DateOnly(2026, 11, 1).AddDays(i % 20), null, i, G.GoalEntrySource.Hand, clk.Now.AddMinutes(i))).ToList();
            await big.D.Store.ChangeAsync(null, (lists, _) => lists with { Entries = [.. lists.Entries, .. many] });
            var tiny = new GoalHistoryFakeStore(backend, relay: true) { MaxBytesOverride = 3000 };
            GoalHistoryRun skipped = await big.History.RunAsync(tiny, CancellationToken.None);
            Check("gs3b/size: a file that would exceed the relay's size limit is skipped (counted, not written) and nothing partial is left",
                skipped.TooBig == 1 && skipped.Written == 0 && backend.Files.Count == 0 && big.State.Value.Transport("relay").Written.Count == 0, $"tooBig={skipped.TooBig}");
            var roomy = new GoalHistoryFakeStore(backend, relay: false);
            GoalHistoryRun fits = await big.History.RunAsync(roomy, CancellationToken.None);
            Check("gs3b/size: the same file goes to Drive (no 4 MiB limit there)", fits.Written == 1 && backend.Files.Count == 1);

            var backend2 = new GoalHistoryBackend(clk);
            for (int i = 0; i < 60; i++) { backend2.Files[$"{i:x12}.absync"] = ([1, 2, 3], clk.Now); }
            var nearlyFull = new GoalHistoryFakeStore(backend2, relay: true);
            GoalHistoryRun full = await big.History.RunAsync(nearlyFull, CancellationToken.None);
            Check("gs3b/limit: the relay's 64-file limit leaves room for the devices' sync files; a new history file is not written into the last 4 places",
                full.GroupFull >= 1 && full.Written == 0 && backend2.Files.Count == 60, $"groupFull={full.GroupFull}");
        }

        // ---- leaving / key change
        {
            var clk = new Clock(Utc(2026, 11, 23));
            var backend = new GoalHistoryBackend(clk);
            var store = new GoalHistoryFakeStore(backend, relay: false);
            GoalHistoryDevice l = Make("LA", IdA, clk);
            await l.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(g1, GS.GoalDefaults.WorkAreaId, "Run", clk.Now));
            await l.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), g1, new DateOnly(2026, 11, 23), null, 1, G.GoalEntrySource.Hand, clk.Now));
            await l.History.RunAsync(store, CancellationToken.None);
            IReadOnlyList<string> own = l.History.OwnNames("drive");
            Check("gs3b/leaving: the names this PC put are kept, so the relay path can delete them when it leaves the group", own.Count == 1 && backend.Files.ContainsKey(own[0]));
            l.Key = SyncKey.FromSecret(Enumerable.Range(77, SyncKey.SecretBytes).Select(i => (byte)i).ToArray());
            await l.History.RunAsync(store, CancellationToken.None);
            Check("gs3b/rekey: a new key starts the state again: the old key's file is deleted on Drive and the months are written again under the new key",
                !backend.Files.ContainsKey(own[0]) && backend.Files.Count == 1 && G.GoalHistoryCodec.OpenMonth(backend.Files.Values.First().Bytes, l.Key!) is not null);
        }

        // ---- the history switch: nothing without the goals travelling
        {
            var clk = new Clock(Utc(2026, 11, 24));
            var backend = new GoalHistoryBackend(clk);
            GoalHistoryDevice off = Make("OA", IdA, clk);
            off.Enabled = false;
            await off.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(g1, GS.GoalDefaults.WorkAreaId, "Run", clk.Now));
            await off.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), g1, new DateOnly(2026, 11, 24), null, 1, G.GoalEntrySource.Hand, clk.Now));
            GoalHistoryRun none = await off.History.RunAsync(new GoalHistoryFakeStore(backend, relay: false), CancellationToken.None);
            Check("gs3b/switch: with the task-list switch off (goals do not travel) no history file is written or read", !none.Ran && backend.Files.Count == 0);
        }

        // ---- logs
        bool logsClean = devices.SelectMany(device => device.Log).All(line => line.StartsWith("goal history ", StringComparison.Ordinal)
            && !line.Contains("Run", StringComparison.Ordinal) && !line.Contains("Tag goal", StringComparison.Ordinal) && !line.Contains(".abgh", StringComparison.Ordinal)
            && !line.Contains(".absync", StringComparison.Ordinal) && !line.Contains(IdA.ToString("D"), StringComparison.Ordinal));
        Check("gs3b/logs: the log lines hold counts only (no goal name, file name or device id)", logsClean && devices.Any(device => device.Log.Count > 0));
        _ = stray;
        foreach (GoalHistoryDevice device in devices)
        {
            device.Dispose();
        }
    }

    static async Task WriteMonth(GoalHistoryFakeStore store, SyncKey key, Guid device, int year, int month, DateTimeOffset writtenAt, IReadOnlyList<G.GoalEntry> entries)
    {
        var file = new G.GoalHistoryMonth(G.GoalHistoryMonth.CurrentFormatVersion, device, year, month, writtenAt, entries);
        await store.PutAsync(GoalHistoryNames.NameFor(key.GroupId, file.Key, store.Extension), G.GoalHistoryCodec.Seal(file, key), CancellationToken.None);
    }

    static List<G.GoalHistoryYear> OpenYears(GoalHistoryBackend backend, SyncKey key)
    {
        return backend.Files.Values.Select(file => G.GoalHistoryCodec.OpenYear(file.Bytes, key)).OfType<G.GoalHistoryYear>().ToList();
    }

    static HashSet<string> YearFiles(GoalHistoryBackend backend, SyncKey key)
    {
        return backend.Files.Where(pair => G.GoalHistoryCodec.OpenYear(pair.Value.Bytes, key) is not null).Select(pair => pair.Key).ToHashSet();
    }

    static bool MonthFileOf(GoalHistoryBackend backend, SyncKey key, string name, int month, Guid? device = null)
    {
        return G.GoalHistoryCodec.OpenMonth(backend.Files[name].Bytes, key) is { } file && file.Month == month && (device is null || file.DeviceId == device);
    }
}

/// <summary>The shared in-memory content of a fake Drive folder or relay group.</summary>
internal sealed class GoalHistoryBackend(Clock clock)
{
    public Dictionary<string, (byte[] Bytes, DateTimeOffset At)> Files { get; } = [];

    public List<string> Deleted { get; } = [];

    public Dictionary<string, int> Puts { get; } = [];

    public Dictionary<string, int> Gets { get; } = [];

    /// <summary>Puts the relay answered 429 to (the group was full).</summary>
    public int Rejected429 { get; set; }

    /// <summary>Requests (list, get, put) by their time: the relay allows 120 a minute.</summary>
    public List<DateTimeOffset> RequestTimes { get; } = [];

    /// <summary>When set, a request over the relay's 120 a minute is answered 429 and counted in <see cref="RateRejected"/>.</summary>
    public bool EnforceRate { get; set; }

    public int RateRejected { get; set; }

    /// <summary>When set (name to device id), a put of a name by another device is refused (403) and counted: a device writes its own files only.</summary>
    public Func<string, Guid?>? OwnerOf { get; set; }

    public int NotOwnFiles { get; set; }

    /// <summary>When set, called for every put (name): true marks a put that breaks a retention rule (counted in <see cref="PutViolations"/>).</summary>
    public Func<string, bool>? PutAudit { get; set; }

    public int PutViolations { get; set; }

    public Clock Clock { get; } = clock;

    /// <summary>When on, a listing is the one taken at the first call after it was turned on (two PCs that list before either has put).</summary>
    public bool SnapshotListing
    {
        get => _snapshotOn;
        set
        {
            _snapshotOn = value;
            _snapshot = value ? Files.ToDictionary(pair => pair.Key, pair => pair.Value) : null;
        }
    }

    private bool _snapshotOn;
    private Dictionary<string, (byte[] Bytes, DateTimeOffset At)>? _snapshot;

    public IEnumerable<KeyValuePair<string, (byte[] Bytes, DateTimeOffset At)>> Listed => _snapshot ?? Files;

    /// <summary>The relay deletes files nobody put for 30 days.</summary>
    public void Expire(bool relay)
    {
        if (!relay)
        {
            return;
        }

        foreach (string name in Files.Where(pair => Clock.Now - pair.Value.At > TimeSpan.FromDays(30)).Select(pair => pair.Key).ToList())
        {
            Files.Remove(name);
        }
    }
}

/// <summary>A fake transport with Drive's or the relay's limits.</summary>
internal sealed class GoalHistoryFakeStore(GoalHistoryBackend backend, bool relay, Guid? owner = null) : IGoalHistoryStore
{
    private readonly HashSet<string> _known = [];

    public long? MaxBytesOverride { get; set; }

    /// <summary>Requests this store made (list, get, put, delete).</summary>
    public int Requests { get; private set; }

    /// <summary>When set, the next list throws (a pass that fails after the key check).</summary>
    public bool FailList { get; set; }

    public int FileCount => backend.Files.Count;

    public void ResetRequests() => Requests = 0;

    /// <summary>Forgets what the last listing gave (a Drive store of a new run knows an id only from a listing).</summary>
    public void ForgetListing() => _known.Clear();

    private void Count()
    {
        Requests++;
        backend.RequestTimes.Add(backend.Clock.Now);
        if (relay && backend.EnforceRate && backend.RequestTimes.Count(t => backend.Clock.Now - t < TimeSpan.FromMinutes(1)) > 120)
        {
            backend.RateRejected++;
            throw new HttpRequestException("429", null, System.Net.HttpStatusCode.TooManyRequests);
        }
    }

    public string Transport => relay ? "relay" : "drive";

    public string Extension => relay ? ".absync" : ".abgh";

    public long MaxFileBytes => MaxBytesOverride ?? (relay ? 4 * 1024 * 1024 : 16 * 1024 * 1024);

    public int? MaxFiles => relay ? 64 : null;

    public int? MaxRequestsPerPass => relay ? 40 : null;

    public bool Expires => relay;

    public bool CanDelete => !relay;

    public Task<IReadOnlyList<GoalHistoryRemoteFile>> ListAsync(CancellationToken cancellationToken)
    {
        Count();
        if (FailList)
        {
            throw new HttpRequestException("500");
        }

        backend.Expire(relay);
        _known.Clear();
        foreach (string listed in backend.Listed.Select(pair => pair.Key))
        {
            _known.Add(listed);
        }

        IReadOnlyList<GoalHistoryRemoteFile> list = backend.Listed
            .Select(pair => new GoalHistoryRemoteFile(pair.Key, pair.Value.At, pair.Value.Bytes.Length, relay ? Convert.ToBase64String(SHA256.HashData(pair.Value.Bytes)) : null))
            .ToList();
        return Task.FromResult(list);
    }

    public Task<byte[]?> GetAsync(string name, CancellationToken cancellationToken)
    {
        Count();
        backend.Gets[name] = backend.Gets.GetValueOrDefault(name) + 1;
        return Task.FromResult<byte[]?>(backend.Files.TryGetValue(name, out var file) ? file.Bytes : null);
    }

    public Task PutAsync(string name, byte[] bytes, CancellationToken cancellationToken)
    {
        Count();
        if (bytes.Length > MaxFileBytes)
        {
            throw new HttpRequestException("413");
        }

        if (owner is Guid me && backend.OwnerOf?.Invoke(name) is Guid writer && writer != me)
        {
            backend.NotOwnFiles++;
            throw new HttpRequestException("403", null, System.Net.HttpStatusCode.Forbidden);
        }

        if (relay && !backend.Files.ContainsKey(name) && backend.Files.Count >= 64)
        {
            backend.Rejected429++;
            throw new HttpRequestException("429", null, System.Net.HttpStatusCode.TooManyRequests);
        }

        if (backend.PutAudit?.Invoke(name) == true)
        {
            backend.PutViolations++;
        }

        _known.Add(name);
        backend.Files[name] = (bytes, backend.Clock.Now);
        backend.Puts[name] = backend.Puts.GetValueOrDefault(name) + 1;
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(string name, CancellationToken cancellationToken)
    {
        if (!CanDelete)
        {
            return Task.FromResult(false);
        }

        Count();
        if (_known.Contains(name))
        {
            // Like Drive's store: a file is deleted by the id the last listing (or this store's own put) gave.
            backend.Files.Remove(name);
            backend.Deleted.Add(name);
        }

        return Task.FromResult(true);
    }
}

/// <summary>One simulated PC: a goals device (GoalSyncDevice) with the history service over its own state.</summary>
internal sealed class GoalHistoryDevice : IDisposable
{
    private readonly Clock _clock;

    public GoalHistoryDevice(string name, Guid id, Clock clock, SyncKey key, bool inGroup = true)
    {
        _clock = clock;
        Key = key;
        D = new GoalSyncDevice(name, id, clock, key);
        Id = id;
        State = new GoalHistoryStateStore(D.Docs, new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector());
        State.LoadBlocking();
        History = new GoalHistorySync(D.Goals, D.Sync.Held, State, clock, () => inGroup ? id : null, () => Key,
            () => Known.Select(pair => new GoalHistoryDeviceInfo(pair.Key, pair.Value.IsPc, false, pair.Value.At, pair.Value.IsPc ? "pc" : "phone", Versions.GetValueOrDefault(pair.Key, "99.0.0"))).ToList(), () => Enabled, line => Log.Add(line));
        D.Sync.YearsMerged = () => History.Marker;
        D.Sync.Merged = History.NoteRegularFile;
    }

    public GoalSyncDevice D { get; }

    public Guid Id { get; }

    public SyncKey? Key { get; set; }

    public GoalHistoryStateStore State { get; }

    public GoalHistorySync History { get; }

    public Dictionary<Guid, (bool IsPc, DateTimeOffset At)> Known { get; } = [];

    public List<string> Log { get; } = [];

    /// <summary>The app version each known device's card says (default: a current one).</summary>
    public Dictionary<Guid, string> Versions { get; } = [];

    public bool Enabled { get; set; } = true;

    /// <summary>This device hears another's regular sync file (its goals part merges here; the other becomes a known active device).</summary>
    public async Task Hear(GoalHistoryDevice other)
    {
        await D.ReceiveAsync(other.D.File());
        Known[other.Id] = (true, _clock.Now);
    }

    public void Dispose() => D.Dispose();
}
