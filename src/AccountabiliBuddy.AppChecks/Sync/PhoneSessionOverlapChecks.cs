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
using AccountabiliBuddy.Core.Engine;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using System.Text.Json.Nodes;

namespace AccountabiliBuddy.AppChecks.Sync;

/// <summary>
/// PS1a (App side): overlapping minutes across devices count once (R4) through the real counting code (DeepWork, the earned-time unlock's
/// maths, ReceivedSessions.Covered / ExtraTime, GoalFocusAttribution), a phone's open piece ends at its file's time but never after now
/// (B4, ReceivedSessions.Closed / In), and the PC's live-session rule is exactly what it was (OtherPcSessions over GroupSessions).
/// Hand-stated minutes sit in the case lists; this file writes round2-fixtures/ps1/overlap.json from what the code gives.
/// </summary>
internal static class PhoneSessionOverlapChecks
{
    private static readonly TimeZoneInfo Zone = PhoneSessionFixtures.Zone;
    private static readonly TimeSpan Offset = TimeSpan.FromHours(-5);

    private static DateTimeOffset T(int day, int hour, int minute) => new(2026, 11, 16 + day, hour, minute, 0, Offset);

    private sealed record Own(DateTimeOffset Start, DateTimeOffset End, bool Added);

    /// <summary>A received file with the time it arrived (the receiver's trusted time).</summary>
    private sealed record Arrived(SyncFile File, DateTimeOffset ReceivedAt)
    {
        public Arrived At(DateTimeOffset received) => this with { ReceivedAt = received };

        public Arrived Running(SyncRunning running) => this with { File = File with { Running = running } };
    }

    private sealed record OverlapCase(
        string Name, DateTimeOffset Now, Own[] Own, Arrived[] Files, int Days,
        int[] DayMinutes, int[] BudgetMinutes, int[] UnlockMinutes, int CoveredMinutes, int ExtraMinutes);

    private static Arrived PcPhoneShaped(Guid id, string name, DateTimeOffset writtenAt, params SyncSession[] sessions)
    {
        return new Arrived(new SyncFile(SyncFile.CurrentFormatVersion, PhoneSessionFixtures.Card(SyncDeviceCard.KindPc, name, id, writtenAt), sessions, [], null, []), writtenAt);
    }

    // The file arrived when it was written unless a case says otherwise.
    private static Arrived Phone(Guid id, string name, DateTimeOffset writtenAt, params SyncSession[] sessions)
    {
        return new Arrived(new SyncFile(SyncFile.CurrentFormatVersion, PhoneSessionFixtures.Card(SyncDeviceCard.KindPhone, name, id, writtenAt), sessions, [], null, []), writtenAt);
    }

    private static SyncSession Done(DateTimeOffset start, DateTimeOffset? end, bool added = false, IReadOnlyList<SessionTask>? tasks = null, string profile = "Deep work")
    {
        return new SyncSession(start, end, added ? null : profile, added, tasks);
    }

    private static IReadOnlyList<OverlapCase> Cases()
    {
        return
        [
            new("a PC session 10:00-11:00 and a phone session 10:30-11:30 count 90 minutes; the earned-time unlock counts the phone only",
                T(0, 12, 0), [new(T(0, 10, 0), T(0, 11, 0), false)], [Phone(PhoneSessionFixtures.PhoneA, "Pixel", T(0, 11, 45), Done(T(0, 10, 30), T(0, 11, 30)))], 1,
                [90], [90], [60], 90, 30),
            new("two phones overlapping count once",
                T(0, 12, 0), [], [Phone(PhoneSessionFixtures.PhoneA, "Pixel", T(0, 11, 45), Done(T(0, 10, 0), T(0, 11, 0))),
                    Phone(PhoneSessionFixtures.PhoneB, "Tablet", T(0, 11, 45), Done(T(0, 10, 30), T(0, 11, 30)))], 1,
                [90], [90], [90], 90, 90),
            new("a phone's open piece ends when its file was written (10:40), not at now",
                T(0, 11, 30), [], [Phone(PhoneSessionFixtures.PhoneA, "Pixel", T(0, 10, 40), Done(T(0, 10, 0), null))], 1,
                [40], [40], [40], 40, 40),
            new("B4: a phone file written 3 hours ahead counts its open piece only until now",
                T(0, 11, 30), [], [Phone(PhoneSessionFixtures.PhoneA, "Pixel", T(0, 14, 30), Done(T(0, 10, 30), null)).At(T(0, 11, 30))], 1,
                [60], [60], [60], 60, 60),
            new("B2: a dead phone stamped 3 hours ahead, last arrived 11:00: its open piece ends at 11:00 and does not grow with now (13:30)",
                T(0, 13, 30), [], [Phone(PhoneSessionFixtures.PhoneA, "Pixel", T(0, 14, 30), Done(T(0, 10, 30), null)).At(T(0, 11, 0))], 1,
                [30], [30], [30], 30, 30),
            new("B1: a paused phone (paused since 10:40) with a fresh file counts only up to 10:40, for the day, Budget and the earned-time unlock",
                T(0, 11, 5), [], [Phone(PhoneSessionFixtures.PhoneA, "Pixel", T(0, 11, 0), Done(T(0, 10, 0), null)).Running(
                    new SyncRunning("Deep work", T(0, 10, 0), T(0, 10, 25), false, T(0, 10, 40)))], 1,
                [40], [40], [40], 40, 40),
            new("owner: a pause going now: the writer ends the piece where the pause began (10:00-10:40) and the open piece that follows starts at 11:00 and counts nothing",
                T(0, 11, 5), [], [Phone(PhoneSessionFixtures.PhoneA, "Pixel", T(0, 11, 0), Done(T(0, 10, 0), T(0, 10, 40)), Done(T(0, 11, 0), null))], 1,
                [40], [40], [40], 40, 40),
            new("owner: an older PC writer (open piece from 10:00, awaySince 10:40): the receiver cuts the piece at 10:40 for a PC too",
                T(0, 11, 5), [], [PcPhoneShaped(PhoneSessionFixtures.Pc1, "Work PC", T(0, 11, 0), Done(T(0, 10, 0), null)).Running(
                    new SyncRunning("Deep work", T(0, 10, 0), null, false, T(0, 10, 40)))], 1,
                [40], [40], [40], 40, 40),
            new("B2: a dead PC stamped 3 hours ahead, last arrived 11:00: its open piece ends at 11:00 and does not grow with now (13:30)",
                T(0, 13, 30), [], [PcPhoneShaped(PhoneSessionFixtures.Pc1, "Work PC", T(0, 14, 30), Done(T(0, 10, 30), null)).At(T(0, 11, 0))], 1,
                [30], [30], [30], 30, 30),
            new("B1: a phone that paused and resumed: the finished pause is already cut out of its pieces (10:00-10:20, 10:50-open ends at its file time 11:00)",
                T(0, 11, 5), [], [Phone(PhoneSessionFixtures.PhoneA, "Pixel", T(0, 11, 0), Done(T(0, 10, 0), T(0, 10, 20)), Done(T(0, 10, 50), null))], 1,
                [30], [30], [30], 30, 30),
            new("a session added by hand counts in the day but not in the Budget count or the earned-time unlock",
                T(0, 14, 0), [], [Phone(PhoneSessionFixtures.PhoneA, "Pixel", T(0, 13, 30),
                    Done(T(0, 10, 0), T(0, 10, 30)), Done(T(0, 12, 0), T(0, 13, 0), added: true))], 1,
                [90], [30], [30], 90, 90),
            new("a phone session across midnight splits 30 and 30 over the two days",
                T(1, 12, 0), [], [Phone(PhoneSessionFixtures.PhoneA, "Pixel", T(1, 11, 0), Done(T(0, 23, 30), T(1, 0, 30)))], 2,
                [30, 30], [30, 30], [30, 30], 60, 60),
            new("an own session added by hand overlapping a phone session: the day counts the union, Budget and unlock leave the added one out",
                T(0, 12, 0), [new(T(0, 9, 0), T(0, 10, 0), true)], [Phone(PhoneSessionFixtures.PhoneA, "Pixel", T(0, 11, 45), Done(T(0, 9, 30), T(0, 10, 30)))], 1,
                [90], [60], [60], 90, 30),
        ];
    }

    private static (double[] Day, double[] Longest, double[] Budget, double[] Unlock, double Covered, double Extra) Compute(OverlapCase c)
    {
        var devices = c.Files.Select(arrived => new ReceivedDevice(arrived.File, arrived.ReceivedAt, "relay", [])).ToList();
        List<SessionRecord> records = c.Own
            .OrderByDescending(own => own.Start)
            .Select(own => new SessionRecord(own.Start, own.Added ? SessionMode.Added : SessionMode.Manual, null, own.End, null, null))
            .ToList();
        List<SyncSession> others = ReceivedSessions.Closed(devices, c.Now).ToList();
        DateOnly from = DateOnly.FromDateTime(c.Now.Date.AddDays(-(c.Days - 1)));
        DateOnly to = DateOnly.FromDateTime(c.Now.Date);
        IReadOnlyList<DeepWorkDay> days = DeepWork.Days(records, others, _ => false, false, from, to, c.Now, Zone);
        IReadOnlyList<SessionRecord> ran = records.Where(record => record.Mode != SessionMode.Added).ToList();
        IReadOnlyList<LocalWindow> counted = DeepWork.Windows(ran, others.Where(session => !session.Added), _ => false, false, c.Now, Zone);
        IReadOnlyList<DeepWorkDay> budget = DeepWork.DaysIn(counted, from, to);
        IReadOnlyList<DeepWorkDay> unlock = DeepWork.Days([], others.Where(session => !session.Added), _ => false, false, from, to, c.Now, Zone);

        DateTimeOffset spanFrom = new(from.ToDateTime(TimeOnly.MinValue), Offset);
        DateTimeOffset spanTo = new(to.AddDays(1).ToDateTime(TimeOnly.MinValue), Offset);
        List<TimeRange> mine = c.Own.Select(own => new TimeRange(own.Start, own.End)).ToList();
        IReadOnlyList<ReceivedSession> theirs = ReceivedSessions.In(devices, spanFrom, spanTo, c.Now);
        double covered = ReceivedSessions.Covered(mine.Concat(theirs.Select(session => new TimeRange(session.Start, session.End))), spanFrom, spanTo).TotalSeconds;
        double extra = ReceivedSessions.ExtraTime(mine, theirs, spanFrom, spanTo).TotalSeconds;
        return (days.Select(d => d.Focused.TotalSeconds).ToArray(), days.Select(d => d.Longest.TotalSeconds).ToArray(),
            budget.Select(d => d.Focused.TotalSeconds).ToArray(), unlock.Select(d => d.Focused.TotalSeconds).ToArray(), covered, extra);
    }

    // ---------------------------------------------------------------- goals

    private static readonly Guid WorkLabel = TaskLabel.IdFor("Work");
    private static readonly Guid GoalTask = Guid.Parse("aaaaaaaa-0000-0000-0000-0000000000a1");

    private static SessionTask Tagged(Guid id, string? category) => new(id, "A task", null, [], category is null ? null : WorkLabel, category, category is null ? null : "#2563EB");

    private sealed record GoalCase(string Name, DateTimeOffset Now, Own[] Own, Arrived[] Files, int AllMinutes, int LabelMinutes, int TaskMinutes);

    private static GoalCase GoalScenario()
    {
        // The phone's session goes in two pieces (time away cut out): the first carries the checklist, the second continues it.
        Arrived pixel = Phone(PhoneSessionFixtures.PhoneA, "Pixel", T(0, 11, 0),
            Done(T(0, 10, 0), T(0, 10, 20), tasks: [Tagged(GoalTask, "Work")]), Done(T(0, 10, 30), T(0, 10, 50)));
        // Another phone's session with no checklist inside it adds to "all focus" only where it reaches outside nothing.
        Arrived tablet = Phone(PhoneSessionFixtures.PhoneB, "Tablet", T(0, 11, 0), Done(T(0, 10, 5), T(0, 10, 15), profile: "Other"));
        return new GoalCase("a phone session in two pieces joined, a PC session and a second phone inside it: all focus is the union, the label and the task goal count the labelled session's own 40 minutes",
            T(0, 12, 0), [new(T(0, 10, 10), T(0, 10, 40), false)], [pixel, tablet], 50, 40, 40);
    }

    private static double[] GoalMinutes(GoalCase c, GoalSourceRule rule)
    {
        var devices = c.Files.Select(arrived => new ReceivedDevice(arrived.File, arrived.ReceivedAt, "relay", [])).ToList();
        var sessions = new List<GoalFocusSession>();
        sessions.AddRange(GoalFocusAttribution.FromRecords(
            c.Own.Select(own => new SessionRecord(own.Start, SessionMode.Manual, null, own.End, null, null)).ToList(), _ => null, _ => false, false, c.Now, Zone));
        foreach (ReceivedDevice device in devices)
        {
            sessions.AddRange(GoalFocusAttribution.FromSynced(ReceivedSessions.Closed([device], c.Now), c.Now, Zone));
        }

        IReadOnlyList<LocalWindow> windows = GoalFocusAttribution.FocusWindows(sessions, [rule], true, new HashSet<Guid> { GoalTask });
        DateOnly day = DateOnly.FromDateTime(c.Now.Date);
        return [DeepWork.DaysIn(windows, day, day)[0].Focused.TotalMinutes];
    }

    private static GoalSourceRule All => new(Guid.Parse("bbbbbbbb-0000-0000-0000-0000000000b1"), GoalSourceType.FocusAll);

    private static GoalSourceRule Label => new(Guid.Parse("bbbbbbbb-0000-0000-0000-0000000000b2"), GoalSourceType.FocusLabel, LabelId: WorkLabel);

    private static GoalSourceRule TaskCarriesGoal => new(Guid.Parse("bbbbbbbb-0000-0000-0000-0000000000b3"), GoalSourceType.GoalField);

    // ---------------------------------------------------------------- the PC rule as it was

    // The PC's live-session rule copied from before ADR 85 (OtherPcSessions at 9bcd1fab), to prove the delegation changed nothing.
    private static bool OldRule(SyncRunning running, DateTimeOffset writtenAt, DateTimeOffset now)
    {
        if (running.OffSince is not null || now - writtenAt > TimeSpan.FromMinutes(15))
        {
            return false;
        }

        if (running.PlanningEndsAt is DateTimeOffset planningEnd)
        {
            TimeSpan focusLength = running.PhaseEndsAt is DateTimeOffset end ? end - running.PhaseStartedAt : TimeSpan.FromHours(12);
            return now < planningEnd + focusLength + TimeSpan.FromMinutes(10);
        }

        return running.PhaseEndsAt is DateTimeOffset phaseEnd ? now < phaseEnd : now - writtenAt < TimeSpan.FromMinutes(30);
    }

    public static void Run(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("ps1: " + name, ok, detail);
        DateTimeOffset now = PhoneSessionFixtures.Now;

        // The PC rule: every combination of file age, set end, planning and offSince gives what the old rule gave, for PCs; and OtherPcSessions never reads a phone.
        int compared = 0;
        int mismatches = 0;
        foreach (int age in new[] { -20, -1, 0, 1, 14, 15, 16, 29, 30, 31, 60 })
        {
            foreach (int? end in new int?[] { null, -30, -1, 0, 1, 20 })
            {
                foreach (int? planning in new int?[] { null, -30, 5, 30 })
                {
                    foreach (int? off in new int?[] { null, -2 })
                    {
                        SyncRunning running = PhoneSessionFixtures.Run(-20, end, offMinutes: off, planningStartMinutes: planning is null ? null : planning - 10, planningEndMinutes: planning);
                        SyncFile pc = PhoneSessionFixtures.FileOf(SyncDeviceCard.KindPc, "Work PC", PhoneSessionFixtures.Pc1, -age, running);
                        var received = new[] { new ReceivedDevice(pc, pc.Device.WrittenAt, "relay", []) };
                        bool old = OldRule(running, pc.Device.WrittenAt, now);
                        compared++;
                        // On an honest clock (the file arrives at or after its stamp) the PC rule gives the old rule's answer, whatever the delay.
                        if (OtherPcSessions.IsRunning(received, now) != old || GroupSessions.IsLive(pc, pc.Device.WrittenAt, now) != old
                            || GroupSessions.IsLive(pc, pc.Device.WrittenAt.AddMinutes(7), now) != old
                            || GroupSessions.IsLive(pc, pc.Device.WrittenAt.AddSeconds(-30), now) != old
                            || GroupSessions.IsLive(pc, pc.Device.WrittenAt.AddSeconds(-90), now) != old)
                        {
                            mismatches++;
                        }
                    }
                }
            }
        }

        Check($"PC rule: OtherPcSessions and GroupSessions give the old rule's answer in all {compared} combinations (honest clocks, delays and receiver clocks up to 90 s behind)", mismatches == 0, mismatches + " differ");
        SyncFile phoneRunning = PhoneSessionFixtures.FileOf(SyncDeviceCard.KindPhone, "Pixel", PhoneSessionFixtures.PhoneA, -1, PhoneSessionFixtures.Run(-20, 30));
        Check("PC rule: OtherPcSessions still looks at PCs only (a live phone doesn't hold the PC lunch auto-start yet)",
            !OtherPcSessions.IsRunning([new ReceivedDevice(phoneRunning, phoneRunning.Device.WrittenAt, "relay", [])], now));
        SyncFile watchRunning = PhoneSessionFixtures.FileOf(SyncDeviceCard.KindWatch, "Watch", PhoneSessionFixtures.Watch, -1, PhoneSessionFixtures.Run(-20, 30));
        Check("PC rule: a watch file is not a PC", !OtherPcSessions.IsRunning([new ReceivedDevice(watchRunning, watchRunning.Device.WrittenAt, "relay", [])], now));

        var cases = new JsonArray();
        foreach (OverlapCase c in Cases())
        {
            var (day, longest, budget, unlock, covered, extra) = Compute(c);
            Check($"overlap: {c.Name}: day minutes", day.Select(d => d / 60).SequenceEqual(c.DayMinutes.Select(m => (double)m)), string.Join(",", day.Select(d => d / 60)));
            Check($"overlap: {c.Name}: Budget minutes", budget.Select(d => d / 60).SequenceEqual(c.BudgetMinutes.Select(m => (double)m)), string.Join(",", budget.Select(d => d / 60)));
            Check($"overlap: {c.Name}: earned-time unlock minutes", unlock.Select(d => d / 60).SequenceEqual(c.UnlockMinutes.Select(m => (double)m)), string.Join(",", unlock.Select(d => d / 60)));
            Check($"overlap: {c.Name}: covered and extra time", covered / 60 == c.CoveredMinutes && extra / 60 == c.ExtraMinutes, $"{covered / 60} / {extra / 60}");

            DateOnly first = DateOnly.FromDateTime(c.Now.Date.AddDays(-(c.Days - 1)));
            var dayNodes = new JsonArray();
            for (int i = 0; i < day.Length; i++)
            {
                dayNodes.Add(new JsonObject
                {
                    ["date"] = first.AddDays(i).ToString("yyyy-MM-dd"),
                    ["focusedSeconds"] = day[i],
                    ["longestSeconds"] = longest[i],
                    ["budgetSeconds"] = budget[i],
                    ["unlockSeconds"] = unlock[i],
                });
            }

            cases.Add(new JsonObject
            {
                ["name"] = c.Name,
                ["input"] = new JsonObject
                {
                    ["now"] = PhoneSessionFixtures.Iso(c.Now),
                    ["zoneOffsetMinutes"] = -300,
                    ["days"] = c.Days,
                    ["own"] = new JsonArray(c.Own.Select(own => (JsonNode?)new JsonObject
                    {
                        ["start"] = PhoneSessionFixtures.Iso(own.Start), ["end"] = PhoneSessionFixtures.Iso(own.End), ["added"] = own.Added,
                    }).ToArray()),
                    ["files"] = PhoneSessionFixtures.N(c.Files.Select(arrived => arrived.File).ToArray()),
                    ["receivedAt"] = new JsonArray(c.Files.Select(arrived => (JsonNode?)PhoneSessionFixtures.Iso(arrived.ReceivedAt)).ToArray()),
                },
                ["expected"] = new JsonObject { ["days"] = dayNodes, ["coveredSeconds"] = covered, ["extraSeconds"] = extra },
            });
        }

        // Goals: the label goal and "a task carries this goal" count only the labelled session's focus; every minute counts once per goal.
        GoalCase goal = GoalScenario();
        double all = GoalMinutes(goal, All)[0], label = GoalMinutes(goal, Label)[0], task = GoalMinutes(goal, TaskCarriesGoal)[0];
        Check($"overlap: {goal.Name}", all == goal.AllMinutes && label == goal.LabelMinutes && task == goal.TaskMinutes, $"{all}/{label}/{task}");
        cases.Add(new JsonObject
        {
            ["name"] = goal.Name,
            ["input"] = new JsonObject
            {
                ["now"] = PhoneSessionFixtures.Iso(goal.Now),
                ["zoneOffsetMinutes"] = -300,
                ["own"] = new JsonArray(goal.Own.Select(own => (JsonNode?)new JsonObject
                {
                    ["start"] = PhoneSessionFixtures.Iso(own.Start), ["end"] = PhoneSessionFixtures.Iso(own.End), ["added"] = own.Added,
                }).ToArray()),
                ["files"] = PhoneSessionFixtures.N(goal.Files.Select(arrived => arrived.File).ToArray()),
                ["receivedAt"] = new JsonArray(goal.Files.Select(arrived => (JsonNode?)PhoneSessionFixtures.Iso(arrived.ReceivedAt)).ToArray()),
                ["labelId"] = WorkLabel.ToString("D"),
                ["goalTaskIds"] = new JsonArray(GoalTask.ToString("D")),
            },
            ["expected"] = new JsonObject { ["goalFocusMinutes"] = new JsonObject { ["all"] = all, ["label"] = label, ["goalTask"] = task } },
        });

        PhoneSessionFixtures.Write("overlap", "DeepWork.Days / DeepWork.Windows (Budget and unlock counts) / ReceivedSessions.Covered, ExtraTime / GoalFocusAttribution.FromSynced + FocusWindows, over ReceivedSessions.Closed", cases);
        Check("overlap: fixture written", File.Exists(Path.Combine(PhoneSessionFixtures.Root, PhoneSessionFixtures.Area, "overlap.json")));

        // B1 / B2 on the App readers (Closed and In, over the received device's arrival time).
        DateTimeOffset at1130 = T(0, 11, 30);
        ReceivedDevice Dev(SyncFile file, DateTimeOffset received) => new(file, received, "relay", []);
        SyncFile ahead = Phone(PhoneSessionFixtures.PhoneA, "Pixel", T(0, 14, 30), Done(T(0, 10, 30), null)).File;
        Check("B2: Closed ends a phone's open piece (stamped ahead) when its file arrived", ReceivedSessions.Closed([Dev(ahead, at1130)], at1130).Single().End == at1130);
        Check("B2: In ends a phone's open piece (stamped ahead) when its file arrived", ReceivedSessions.In([Dev(ahead, at1130)], T(0, 0, 0), T(1, 0, 0), at1130).Single().End == at1130);
        Check("B2: the open piece does not grow with now", ReceivedSessions.Closed([Dev(ahead, T(0, 11, 0))], T(0, 13, 0)).Single().End == T(0, 11, 0));
        SyncFile pcAhead = ahead with { Device = PhoneSessionFixtures.Card(SyncDeviceCard.KindPc, "Work PC", PhoneSessionFixtures.Pc1, T(0, 14, 30)) };
        Check("B2: a PC's open piece (stamped ahead) ends when its file arrived", ReceivedSessions.Closed([Dev(pcAhead, at1130)], at1130).Single().End == at1130);
        SyncFile pcHonestFile = ahead with { Device = PhoneSessionFixtures.Card(SyncDeviceCard.KindPc, "Work PC", PhoneSessionFixtures.Pc1, T(0, 11, 0)) };
        Check("B2: an honest PC's open piece ends at its file time, as before", ReceivedSessions.Closed([Dev(pcHonestFile, T(0, 11, 1))], T(0, 11, 30)).Single().End == T(0, 11, 0));
        SyncFile futureStart = Phone(PhoneSessionFixtures.PhoneA, "Pixel", T(0, 14, 30), Done(T(0, 12, 0), null)).File;
        Check("B2: a phone's open piece that starts after it was last heard is left out", !ReceivedSessions.Closed([Dev(futureStart, at1130)], at1130).Any());
        SyncFile pausedFile = Phone(PhoneSessionFixtures.PhoneA, "Pixel", T(0, 11, 0), Done(T(0, 10, 0), null)).Running(
            new SyncRunning("Deep work", T(0, 10, 0), null, false, T(0, 10, 40))).File;
        Check("B1: Closed ends a paused phone's open piece where the pause began", ReceivedSessions.Closed([Dev(pausedFile, T(0, 11, 0))], T(0, 11, 5)).Single().End == T(0, 10, 40));
        Check("B1: In ends a paused phone's open piece where the pause began", ReceivedSessions.In([Dev(pausedFile, T(0, 11, 0))], T(0, 0, 0), T(1, 0, 0), T(0, 11, 5)).Single().End == T(0, 10, 40));
        SyncFile pausedPc = pausedFile with { Device = PhoneSessionFixtures.Card(SyncDeviceCard.KindPc, "Work PC", PhoneSessionFixtures.Pc1, T(0, 11, 0)) };
        Check("B1: a paused PC's open piece ends where the pause began too", ReceivedSessions.Closed([Dev(pausedPc, T(0, 11, 0))], T(0, 11, 5)).Single().End == T(0, 10, 40));

        // The wiring that no behaviour check reaches: the receiving PC passes its arrival times, the refusal path holds a phone's stamp to them,
        // and the PC's sync-file tasks go through ForSyncFile.
        string src = Path.GetFullPath(RepoPaths.Root + "/src/AccountabiliBuddy.App/");
        string coordinator = File.ReadAllText(src + "Services/Sync/SyncCoordinator.cs");
        Check("B2: the refusal as older holds a phone's stored stamp to its arrival",
            coordinator.Contains("sender.WrittenAt < GroupSessions.HeardAt(stored.File.Device, stored.ReceivedAt)", StringComparison.Ordinal));
        string devicesService = File.ReadAllText(src + "Services/Sync/ReceivedDevicesService.cs");
        Check("B2: the merge gets the stored copy's arrival time", devicesService.Contains("SyncMerge.Merge(stored?.File, file, now, stored?.ReceivedAt)", StringComparison.Ordinal));
        string app = File.ReadAllText(src + "App.axaml.cs");
        Check("PS1a follow-up: the PC's file says when the running session started", coordinator.Contains("SyncFileBuilder.RunningSessionStart(records)", StringComparison.Ordinal));
        string pickups = File.ReadAllText(src + "Services/Sync/PcPickupsService.cs");
        Check("PS1a follow-up: pickups of another PC's running session are keyed by its session start",
            pickups.Contains("device.File.Running?.SessionStartedAt is DateTimeOffset started", StringComparison.Ordinal));
        // #51 (ADR 95): the session's tasks for the file are TasksForGoals (the record's tasks plus the open ones sent back, labelled for sync).
        string sessionTasksSource = File.ReadAllText(src + "Services/SessionTasksService.cs");
        Check("S4: the PC's sync-file tasks go as stubs when local", app.Contains("syncCoordinator.TasksOf = start => sessionTasks.TasksForGoals(start)?.Select(task => task.ForSyncFile()).ToList();", StringComparison.Ordinal)
            && sessionTasksSource.Contains("return worked.HasTasks ? LabelledForSync(worked) : null;", StringComparison.Ordinal));
        Check("S5: the receiving PC passes its trusted now to every received-session reader",
            app.Contains("ReceivedSessions.Closed(receivedDevices.Devices, time.GetUtcNow())", StringComparison.Ordinal)
            && app.Contains("ReceivedSessions.Closed([device], time.GetUtcNow())", StringComparison.Ordinal));
    }
}
