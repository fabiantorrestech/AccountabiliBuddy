using System.Diagnostics;
using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Goals.GoalSyncCases;

namespace AccountabiliBuddy.Checks.Goals;

/// <summary>GS1a (ADR 79 goals sync, C# Core): parts, stamps, the field merge, entries / reminders / reviews / areas, seeds, the delete rule.</summary>
internal static class GoalSyncMergeChecks
{
    public static void Run(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);
        GoalSyncLists Merge(GoalSyncLists a, GoalSyncLists b, DateTimeOffset now) => GoalSyncMerge.Merge(a, b, now);

        // ---- Every merge case: holds, the same both ways, and again (idempotent with either input and with itself) ----
        foreach (GoalMergeCase item in MergeCases())
        {
            try
            {
                RunCase(item);
            }
            catch (Exception ex)
            {
                Check("gs1a/merge: " + item.Name, false, "throws " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        void RunCase(GoalMergeCase item)
        {
            GoalSyncLists first = GoalSyncPartsJson.Read(item.First);
            GoalSyncLists second = GoalSyncPartsJson.Read(item.Second);
            GoalSyncLists merged = Merge(first, second, item.Now);
            string text = GoalSyncCases.J(merged);
            string swapped = GoalSyncCases.J(Merge(second, first, item.Now));
            GoalSyncLists reread = GoalSyncPartsJson.Read(text);
            string[] again =
            [
                GoalSyncCases.J(Merge(reread, first, item.Now)), GoalSyncCases.J(Merge(first, reread, item.Now)),
                GoalSyncCases.J(Merge(reread, second, item.Now)), GoalSyncCases.J(Merge(second, reread, item.Now)), GoalSyncCases.J(Merge(reread, reread, item.Now)),
            ];
            bool holds;
            try
            {
                holds = item.Holds(merged);
            }
            catch (Exception ex)
            {
                holds = false;
                text = ex.GetType().Name + ": " + ex.Message;
            }

            Check("gs1a/merge: " + item.Name, holds, text);
            Check("gs1a/merge both ways: " + item.Name, swapped == text, swapped);
            Check("gs1a/merge again (idempotent, read back from JSON): " + item.Name, again.All(other => other == text),
                again.FirstOrDefault(other => other != text) ?? "");
        }

        // ---- Mutation guards in plain words (each must fail if the rule is off) ----
        Goal baseGoal = Spanish(GoalSyncCases.T(600), Pc);
        Goal renamed = Edit(baseGoal, GoalField.Name, goal => goal with { Name = "Español" }, GoalSyncCases.T(100), Pc);
        Goal paused = Edit(baseGoal, GoalField.Pauses, goal => goal with { Pauses = [new GoalPauseStretch(new DateOnly(2026, 11, 11))] }, GoalSyncCases.T(50), Phone);
        Goal both = GoalSyncMerge.MergeGoal(renamed, paused);
        Check("gs1a/field: merging two copies keeps the older copy's newer part (not whole-goal newest wins)",
            both.Name == "Español" && both.Pauses is [_] && both == GoalSyncMerge.MergeGoal(paused, renamed));

        // ---- Stamps and edits ----
        Goal unstamped = baseGoal with { Stamps = null };
        Check("gs1a/stamps: a goal without stamps counts every part as changed at its edit time by nobody",
            GoalFieldStamps.Fields.All(field => GoalFieldStamps.For(unstamped).Of(field) == new GoalFieldStamp(unstamped.EditedAt, Guid.Empty)));
        Check("gs1a/stamps: a new goal is stamped whole by its device; stamps written in the goal's JSON as \"stamps\" and read back",
            GoalFieldStamps.Fields.All(field => baseGoal.Stamps!.Of(field)!.By == Pc)
            && JsonSerializer.Deserialize<Goal>(JsonSerializer.Serialize(baseGoal, SyncJson.Options), SyncJson.Options)!.Stamps == baseGoal.Stamps
            && JsonSerializer.Serialize(unstamped, SyncJson.Options).Contains("\"stamps\"", StringComparison.Ordinal) == false);
        Check("gs1a/stamps: unknown stamps (a newer app's part) are kept", JsonSerializer.Deserialize<GoalFieldStamps>(
            """{"name":{"at":"2026-11-12T10:00:00-05:00","by":"11111111-0000-0000-0000-000000000001"},"mood":{"at":"2026-11-12T10:00:00-05:00","by":"11111111-0000-0000-0000-000000000001"}}""",
            SyncJson.Options) is { Extra: { } extra, Name: not null } && extra.ContainsKey("mood"));
        Check("gs1a/edits: an edit that changes nothing changes nothing", ReferenceEquals(GoalEdits.Edit(baseGoal, GoalField.Name, baseGoal, Now, Phone), baseGoal));
        Goal late = GoalEdits.Edit(baseGoal, GoalField.Name, baseGoal with { Name = "Late" }, GoalSyncCases.T(700), Phone);
        Check("gs1a/edits: a clock behind the goal's newest stamp stamps one tick after it, never before",
            late.Stamps!.Name == new GoalFieldStamp(baseGoal.EditedAt.AddTicks(1), Phone) && late.EditedAt == baseGoal.EditedAt.AddTicks(1));
        Goal restamped = GoalEdits.Restamp(baseGoal, baseGoal with { Color = "#000000", Notes = "n" }, GoalSyncCases.T(100), Phone);
        Check("gs1a/edits: Restamp stamps exactly the changed parts",
            restamped.Stamps!.Look!.By == Phone && restamped.Stamps.Notes!.By == Phone && restamped.Stamps.Name!.By == Pc && restamped.Stamps.Area!.By == Pc);
        Goal fromUnstamped = GoalEdits.Restamp(unstamped, unstamped with { Notes = "x" }, GoalSyncCases.T(100), Phone);
        Check("gs1a/edits: the first edit of an unstamped goal gives its other parts the old edit time (not the new one)",
            fromUnstamped.Stamps!.Notes!.At == GoalSyncCases.T(100) && fromUnstamped.Stamps.Name == new GoalFieldStamp(unstamped.EditedAt, Guid.Empty));

        // ---- Seeds ----
        Check("gs1a/seeds: the first run's Work is pristine; renamed, moved or deleted it isn't",
            GoalSeeds.IsPristine(GoalSeeds.WorkArea(Now)) && !GoalSeeds.IsPristine(GoalSeeds.WorkArea(Now) with { Name = "Office" })
            && !GoalSeeds.IsPristine(GoalSeeds.WorkArea(Now) with { Position = 2 }) && !GoalSeeds.IsPristine(GoalSeeds.WorkArea(Now) with { DeletedAt = Now }));
        Goal seed = GoalSeeds.DeepWork(GoalSyncCases.T(10));
        Check("gs1a/seeds: a Deep work part is pristine only while its value is the seed's and no device changed it",
            GoalSeeds.IsPristine(seed, GoalField.Name, new GoalFieldStamp(GoalSyncCases.T(10), Guid.Empty))
            && !GoalSeeds.IsPristine(seed, GoalField.Name, new GoalFieldStamp(GoalSyncCases.T(10), Pc))
            && !GoalSeeds.IsPristine(seed with { Name = "Focus" }, GoalField.Name, new GoalFieldStamp(GoalSyncCases.T(10), Guid.Empty))
            && !GoalSeeds.IsPristine(baseGoal, GoalField.ShowOnToday, new GoalFieldStamp(GoalSyncCases.T(10), Guid.Empty)));

        // ---- Deep work compose / split ----
        Goal storedDeepWork = GoalSeeds.DeepWork(GoalSyncCases.T(1000));
        Goal composed = GoalDeepWorkSync.Compose(storedDeepWork with { Target = storedDeepWork.Target with { PendingChange = new GoalPendingChange(30, Now) } },
            new GoalDeepWorkTargets(600, true, new GoalFieldStamp(GoalSyncCases.T(5), Pc)));
        (Goal split, GoalDeepWorkTargets received) = GoalDeepWorkSync.Split(composed);
        Check("gs1a/deep work: the record goes out with the effective weekly target, Track time only and their stamp, the placeholder target, no waiting change",
            composed is { SecondTarget: { Period: GoalPeriod.Week, Amount: 600, Unit: GoalUnit.Minutes, PendingChange: null }, TrackTimeOnly: true, Target.PendingChange: null }
            && composed.Stamps!.SecondTarget == new GoalFieldStamp(GoalSyncCases.T(5), Pc)
            && JsonSerializer.Serialize(composed, SyncJson.Options).Contains("\"trackTimeOnly\":true", StringComparison.Ordinal));
        Check("gs1a/deep work: the split gives the received weekly target and Track time only with their stamp; the stored record has neither",
            received == new GoalDeepWorkTargets(600, true, new GoalFieldStamp(GoalSyncCases.T(5), Pc)) && split is { SecondTarget: null, TrackTimeOnly: false }
            && split.Target == GoalSeeds.DeepWorkStoredTarget
            && !JsonSerializer.Serialize(split, SyncJson.Options).Contains("trackTimeOnly", StringComparison.Ordinal));

        // ---- Reviews ----
        Check("gs1a/reviews: the id comes from the week (the same every time, another week another id, a version 5 id)",
            GoalReviewIds.For(Week) == GoalReviewIds.For(new DateOnly(2026, 11, 8)) && GoalReviewIds.For(Week) != GoalReviewIds.For(Week.AddDays(7))
            && GoalReviewIds.For(Week).ToString("D")[14] == '5');

        // ---- Delete rule ----
        Goal deleted = GoalTombstones.Delete(baseGoal with { Notes = "secret" }, GoalSyncCases.T(5));
        Check("gs1a/delete: deleting a goal makes a tombstone without text or stamps (its entries and reminders are left to the caller: untouched)",
            deleted is { IsLive: false, Name: "", Notes: null, Sources.Count: 0, Stamps: null } && deleted.DeletedAt == GoalSyncCases.T(5) && deleted.EditedAt == GoalSyncCases.T(5));
        var liveIds = new HashSet<Guid> { G2 };
        Check("gs1a/delete: a deleted goal's entries and reminders are hidden; a live goal's are shown",
            !GoalSyncMerge.IsShown(Entry(E1, G1, 1, GoalSyncCases.T(5)), liveIds) && GoalSyncMerge.IsShown(Entry(E1, G2, 1, GoalSyncCases.T(5)), liveIds)
            && !GoalSyncMerge.IsShown(Reminder(GoalSyncCases.T(5)), liveIds));

        // ---- The sync file ----
        GoalSyncLists sample = L([Learning(GoalSyncCases.T(700))], [baseGoal with { Target = baseGoal.Target with { PendingChange = new GoalPendingChange(60, Now) } }],
            [Entry(E1, G1, 30, GoalSyncCases.T(500))], [Reminder(GoalSyncCases.T(500))], [new GoalReviewRecord(GoalReviewIds.For(Week), Week, [new GoalReviewDecision(G1, GoalReviewChoice.KeepGoing)], 0, GoalSyncCases.T(100))]);
        SyncFile withParts = SyncGoalParts.Into(EmptyFile(), sample);
        string fileJson = JsonSerializer.Serialize(withParts, SyncJson.Options);
        Check("gs1a/file: the five parts are written as goals, goalAreas, goalEntries, goalReminders, goalReviews; no waiting change goes out",
            new[] { "\"goals\":[", "\"goalAreas\":[", "\"goalEntries\":[", "\"goalReminders\":[", "\"goalReviews\":[" }.All(name => fileJson.Contains(name, StringComparison.Ordinal))
            && !fileJson.Contains("pendingChange", StringComparison.Ordinal));
        Check("gs1a/file: a file without goal parts writes none and gives no lists (the receiver keeps its goals)",
            !JsonSerializer.Serialize(EmptyFile(), SyncJson.Options).Contains("goal", StringComparison.OrdinalIgnoreCase) && SyncGoalParts.From(EmptyFile()) is null);
        Check("gs1a/file: a QR file carries no goal part", SyncFileBuilder.ForQr(withParts, TimeZoneInfo.Utc) is { Goals: null, GoalAreas: null, GoalEntries: null, GoalReminders: null, GoalReviews: null });
        SyncFile incomingPending = withParts with { Goals = [baseGoal with { Target = baseGoal.Target with { PendingChange = new GoalPendingChange(60, Now) } }] };
        Check("gs1a/file: an incoming waiting change is ignored", SyncGoalParts.From(incomingPending)!.Goals.Single().Target.PendingChange is null);
        Check("gs1a/file: a file with only some parts gives empty lists for the others",
            SyncGoalParts.From(EmptyFile() with { GoalEntries = [Entry(E1, G1, 30, GoalSyncCases.T(500))] }) is { Goals.Count: 0, Entries.Count: 1 });
        var syncKey = SyncKey.FromSecret(Enumerable.Range(1, 25).Select(i => (byte)i).ToArray());
        SyncFile? opened = SyncFileCodec.Open(SyncFileCodec.Seal(withParts, syncKey), syncKey);
        Check("gs1a/file: sealed and opened, the goal parts come back the same",
            opened is not null && JsonSerializer.Serialize(opened, SyncJson.Options) == fileJson);
        string oddParts = fileJson
            .Replace("\"goalAreas\":[", "\"goalAreas\":[{\"id\":5},", StringComparison.Ordinal)
            .Replace("\"goalReviews\":[", "\"goalReviews\":\"no\",\"x\":[", StringComparison.Ordinal)
            .Replace(",\"e\":", ",\"s\":\"sw\",\"e\":", StringComparison.Ordinal); // GS1b: entries travel as rows; an unknown source code
        SyncFile odd = JsonSerializer.Deserialize<SyncFile>(oddParts, SyncJson.Options)!;
        Check("gs1a/file: lenient parts: a damaged item is left out, a non-array part reads as none, a newer item is kept as written",
            odd.GoalAreas!.Count == 1 && odd.GoalReviews is null && odd.GoalEntries!.Count == 0 && GoalNewerJson.NewerOf(odd.GoalEntries) is [{ Index: 0 }]
            && JsonSerializer.Serialize(odd, SyncJson.Options).Contains("\"s\":\"sw\"", StringComparison.Ordinal));
        string olderFile = JsonSerializer.Serialize(EmptyFile(), SyncJson.Options);
        Check("gs1a/file: a file from an app that predates the parts still reads, with no goal part",
            JsonSerializer.Deserialize<SyncFile>(olderFile, SyncJson.Options) is { Goals: null, GoalEntries: null });

        // ---- Order and positions ----
        GoalSyncLists ordered = Merge(L([Learning(GoalSyncCases.T(700)) with { Position = 5 }, Other(GoalSyncCases.T(700)) with { Position = 1 }]), L(), Now);
        Check("gs1a/order: merged items come by position then id", ordered.Areas.Select(area => area.Id).SequenceEqual([AreaX, AreaL]));

        // ---- GS1a review fixes (+ Q584, Q586) ----
        Fixes(check);

        // ---- Size (owner: all history travels; measure only) ----
        Size(check);
    }

    private static void Fixes(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);
        static bool Throws(Action action)
        {
            try
            {
                action();
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }

        // 1. The tidy's stamp id (Kotlin and GoalStore.Normalize use the same).
        Check("gs1afix/tidy: the tidy stamp id is d33b0a11-6f0c-4e2a-9d51-0000000000b1, never the empty id",
            GoalAreaTidy.StampId == Guid.Parse("d33b0a11-6f0c-4e2a-9d51-0000000000b1"));
        Goal dwSeed = GoalEdits.New(GoalSeeds.DeepWork(GoalSyncCases.T(5000)), Guid.Empty);
        Goal dwMoved = GoalEdits.Restamp(dwSeed, dwSeed with { AreaId = AreaX }, GoalSyncCases.T(300), Phone);
        GoalSyncLists pcSide = L([GoalSeeds.WorkArea(GoalSyncCases.T(5000)), Other(GoalSyncCases.T(700)) with { DeletedAt = GoalSyncCases.T(100), EditedAt = GoalSyncCases.T(100) }], [dwSeed]);
        GoalSyncLists phoneSide = L([GoalSeeds.WorkArea(GoalSyncCases.T(5000)), Other(GoalSyncCases.T(700))], [dwMoved]);
        GoalSyncLists once = GoalSyncMerge.Merge(pcSide, phoneSide, Now);
        GoalSyncLists tenTimes = once;
        for (int round = 0; round < 10; round++)
        {
            tenTimes = GoalSyncMerge.Merge(GoalSyncMerge.Merge(tenTimes, phoneSide, Now), pcSide, Now);
        }

        Check("gs1afix/tidy: Deep work moved back to Work keeps one stamp over 20 more merges with both inputs (no creep)",
            GoalSyncCases.J(tenTimes) == GoalSyncCases.J(once), GoalSyncCases.J(tenTimes));

        // 2. Incomplete items: the file opens cleaned, the parts read, the merge never throws.
        string parts = """
            "goals":[{"id":"99999999-0000-0000-0000-000000000001","editedAt":"2026-11-12T10:00:00-05:00"},
              {"id":"99999999-0000-0000-0000-000000000002","editedAt":"2026-11-12T10:00:00-05:00","deletedAt":"2026-11-12T10:00:00-05:00"},
              {"id":"00000000-0000-0000-0000-000000000000","editedAt":"2026-11-12T10:00:00-05:00","deletedAt":"2026-11-12T10:00:00-05:00"}],
            "goalAreas":[{"id":"aaaaaaaa-0000-0000-0000-000000000002","editedAt":"2026-11-12T10:00:00-05:00"}],
            "goalEntries":[{"id":"66666666-0000-0000-0000-000000000006","editedAt":"2026-11-12T10:00:00-05:00"}],
            "goalReminders":[{"id":"55555555-0000-0000-0000-000000000005","editedAt":"2026-11-12T10:00:00-05:00"}],
            "goalReviews":[{"id":"99999999-0000-0000-0000-000000000003","week":"2026-11-08","editedAt":"2026-11-12T10:00:00-05:00"}]
            """;
        string fileJson = JsonSerializer.Serialize(EmptyFile(), SyncJson.Options);
        fileJson = fileJson[..fileJson.LastIndexOf('}')] + "," + parts + "}";
        SyncFile raw = JsonSerializer.Deserialize<SyncFile>(fileJson, SyncJson.Options)!;
        Check("gs1afix/clean: before the fix's clean, the raw parts hold the incomplete items (the probe's input)",
            raw.Goals!.Count == 3 && raw.GoalReviews!.Single().Decisions is null);
        var key = SyncKey.FromSecret(Enumerable.Range(1, 25).Select(i => (byte)i).ToArray());
        SyncFile? opened = SyncFileCodec.Open(SyncFileCodec.Seal(raw, key), key);
        Check("gs1afix/clean: SyncFileCodec.Open leaves out what the merge can't use (live goal without name/target/sources, empty id, live area without name, entry/reminder without goal id); a minimal tombstone stays; no decisions = none",
            opened is { Goals: [{ IsLive: false } tomb], GoalAreas.Count: 0, GoalEntries.Count: 0, GoalReminders.Count: 0, GoalReviews: [{ Decisions.Count: 0 }] }
            && tomb.Id == G2 && tomb.Target == GoalTombstones.PlaceholderTarget,
            opened is null ? "null" : JsonSerializer.Serialize(opened, SyncJson.Options));
        Check("gs1afix/clean: SyncGoalParts.From and the merge take the raw (uncleaned) parts without throwing",
            !Throws(() => SyncGoalParts.From(raw)) && !Throws(() => GoalSyncMerge.Merge(
                new GoalSyncLists(raw.GoalAreas!, raw.Goals!, raw.GoalEntries!, raw.GoalReminders!, raw.GoalReviews!), L([Learning(GoalSyncCases.T(700))]), Now)));
        Check("gs1afix/clean: a goal list holding a null item and a goal with null lists merges",
            !Throws(() => GoalSyncMerge.Merge(new GoalSyncLists(null!, [null!, Spanish(GoalSyncCases.T(600), Pc) with { Sources = null! }], null!, null!, null!), L(), Now)));

        // 3. No-op Restamp.
        Goal unstamped = Spanish(GoalSyncCases.T(600), Pc) with { Stamps = null };
        Goal saved = GoalEdits.Restamp(unstamped, unstamped with { EditedAt = GoalSyncCases.T(10) }, GoalSyncCases.T(10), Pc);
        Check("gs1afix/edits: a save that changed nothing keeps the edit time and stamps the unstamped goal as it read (old time, empty id)",
            saved.EditedAt == unstamped.EditedAt && saved.Stamps == GoalFieldStamps.For(unstamped));

        // 4. Waiting change.
        Goal stamped = Spanish(GoalSyncCases.T(600), Pc);
        Goal waiting = GoalEdits.Restamp(stamped, stamped with { Target = stamped.Target with { PendingChange = new GoalPendingChange(60, Now) } }, GoalSyncCases.T(50), Pc);
        Check("gs1afix/edits: a waiting change stamps no part and keeps the edit time; the change itself stays on the goal",
            waiting.Stamps == stamped.Stamps && waiting.EditedAt == stamped.EditedAt && waiting.Target.PendingChange is not null
            && GoalEdits.Edit(stamped, GoalField.Target, waiting, Now, Pc) == stamped);

        // 6. Three devices' review records, every order.
        List<string> orders = ThreeReviewOrders();
        Check("gs1afix/reviews: three devices' records of one week give one record in every order ((x+y)+z and x+(y+z))",
            orders.Distinct(StringComparer.Ordinal).Count() == 1, string.Join("\n", orders.Distinct(StringComparer.Ordinal)));
        GoalSyncLists folded = GoalSyncPartsJson.Read(orders[0]);
        Check("gs1afix/reviews: each goal's newest decision by its own time, written in; decisions by goal id",
            folded.Reviews.Single().Decisions is [{ } d1, { } d2, { } d3]
            && d1.GoalId == G1 && d1.Choice == GoalReviewChoice.DecideNextWeek && d1.DecidedAt == GoalSyncCases.T(30)
            && d2.GoalId == G2 && d2.DecidedAt == GoalSyncCases.T(10)
            && d3.GoalId == GNew && d3.Choice == GoalReviewChoice.Pause && d3.DecidedAt == GoalSyncCases.T(50),
            orders[0]);
        Check("gs1afix/reviews: a decision without decidedAt writes none until a merge (known JSON unchanged)",
            !JsonSerializer.Serialize(new GoalReviewDecision(G1, GoalReviewChoice.KeepGoing), SyncJson.Options).Contains("decidedAt", StringComparison.Ordinal));

        // 7. Split.
        Goal record = GoalDeepWorkSync.Compose(GoalSeeds.DeepWork(GoalSyncCases.T(20000)), new GoalDeepWorkTargets(600, false, new GoalFieldStamp(GoalSyncCases.T(4000), Pc)));
        List<(string Name, double? Weekly)> splits = SplitInputs(record).Select(item => (item.Name, GoalDeepWorkSync.Split(item.Record).Received.WeeklyMinutes)).ToList();
        Check("gs1afix/deep work: Split takes only Week + Minutes + a positive amount as the weekly target",
            splits[0].Weekly == 600 && splits.Skip(1).All(item => item.Weekly is null), string.Join("; ", splits));

        // Q586: a duplicated id whose winner is an old tombstone.
        DateTimeOffset taskNow = Now;
        TaskItem basis = new(Guid.Parse("12121212-0000-0000-0000-000000000001"), "Report", TaskBin.Queued, 1, taskNow.AddDays(-60), taskNow.AddDays(-50), taskNow.AddDays(-50));
        var live = new SyncTaskItem(basis, TaskFieldStamps.AllAt(new TaskFieldStamp(taskNow.AddDays(-50), Pc)));
        var tombstone = new SyncTaskItem(basis with { EditedAt = taskNow.AddDays(-40), DeletedAt = taskNow.AddDays(-40) }, TaskFieldStamps.None);
        Check("gs1afix/q586: TaskFieldMerge with an id twice in one list (the winner a tombstone past 30 days): no throw, the id gone",
            !Throws(() => TaskFieldMerge.Merge([live, tombstone], [], taskNow, Pc)) && TaskFieldMerge.Merge([live, tombstone], [], taskNow, Pc).Count == 0);
        SyncFile taskFile = EmptyFile() with { Tasks = [live, tombstone, tombstone], Labels = [], Views = [], TaskLog = [] };
        Check("gs1afix/q586: TaskListRules.MergeFile (TaskStore.MergeFileAsync's path) takes such a file without throwing",
            !Throws(() => TaskListRules.MergeFile(TaskLists.Empty, taskFile, Pc, taskNow, TimeZoneInfo.Utc, 0)));
    }

    // 3 years x 20 goals x 3 devices of daily entries, every one in the file: the JSON size, the sealed size, the time to seal and to merge.
    private static void Size(Action<string, bool, string> check)
    {
        var goals = new List<Goal>();
        var entries = new List<GoalEntry>();
        Guid[] devices = [Pc, Phone, Guid.Parse("22222222-0000-0000-0000-000000000002")];
        var random = new Random(79);
        DateOnly start = DateOnly.FromDateTime(Now.Date).AddDays(-3 * 365);
        for (int g = 0; g < 20; g++)
        {
            Guid goalId = new($"99999999-0000-0000-0000-{g + 100:D12}");
            goals.Add(GoalEdits.New(new Goal(goalId, AreaL, $"Goal {g}", "flag", "#2E7D6B", GoalKind.Amount, new GoalTarget(GoalPeriod.Day, 10, GoalUnit.Count),
                [new GoalSourceRule(Guid.NewGuid(), GoalSourceType.Hand)], GoalSyncCases.T(3 * 365 * 1440), g, GoalSyncCases.T(1000)), Pc));
            for (int day = 0; day < 3 * 365; day++)
            {
                foreach (Guid device in devices)
                {
                    DateOnly date = start.AddDays(day);
                    entries.Add(new GoalEntry(Guid.NewGuid(), goalId, date, null, random.Next(0, 200), GoalEntrySource.HealthConnect,
                        new DateTimeOffset(date.ToDateTime(new TimeOnly(21, 0)), TimeSpan.FromHours(-5))));
                }
            }
        }

        GoalSyncLists lists = L([Learning(GoalSyncCases.T(700))], goals, entries);
        var stopwatch = Stopwatch.StartNew();
        SyncFile file = SyncGoalParts.Into(EmptyFile(), lists);
        int jsonBytes = JsonSerializer.SerializeToUtf8Bytes(file, SyncJson.Options).Length;
        double buildMs = stopwatch.Elapsed.TotalMilliseconds;
        stopwatch.Restart();
        int sealedBytes = SyncFileCodec.SealedLength(file);
        double sealMs = stopwatch.Elapsed.TotalMilliseconds;

        // Another device's copy: the same entries, a tenth edited later.
        List<GoalEntry> other = entries.Select((entry, index) => index % 10 == 0 ? entry with { Value = entry.Value + 1, EditedAt = entry.EditedAt.AddMinutes(1) } : entry).ToList();
        stopwatch.Restart();
        GoalSyncLists merged = GoalSyncMerge.Merge(lists, L([Learning(GoalSyncCases.T(700))], goals, other), Now);
        double mergeMs = stopwatch.Elapsed.TotalMilliseconds;

        var syncKey = SyncKey.FromSecret(Enumerable.Range(1, 25).Select(i => (byte)i).ToArray());
        stopwatch.Restart();
        SyncFile? opened = SyncFileCodec.Open(SyncFileCodec.Seal(file, syncKey), syncKey);
        double openMs = stopwatch.Elapsed.TotalMilliseconds;

        string line = $"entries {entries.Count}, JSON {jsonBytes / 1024.0 / 1024.0:F2} MB, sealed {sealedBytes / 1024.0 / 1024.0:F2} MB, "
            + $"build+serialize {buildMs:F0} ms, seal (compress) {sealMs:F0} ms, seal+open {openMs:F0} ms, merge {mergeMs:F0} ms, "
            + $"opened {(opened is null ? "NO (refused)" : "yes")}";
        Console.WriteLine("SIZE  gs1a/size: " + line);
        check("gs1a/size: measured and logged (3 years x 20 goals x 3 devices); merge keeps every entry; " + line,
            merged.Entries.Count == entries.Count && merged.Entries.Count(entry => entry.Value != entries[0].Value) >= 0, line);
    }
}
