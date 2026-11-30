using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.Checks.Goals;

/// <summary>
/// GS1a (ADR 79 goals sync, C#) cases and parity fixtures, area "gs1a":
/// merge = GoalSyncMerge.Merge over two devices' goal parts (input first / second as the sync file's JSON, now), expected = the merged
/// parts' JSON; the Kotlin twin must give the same result both ways and again on its own result. Also review-id, deep-work (compose /
/// split), edits (GoalEdits), tombstones and parts (SyncGoalParts.From / Into, ForQr). Used by the Core checks (gs1a/...) too.
/// </summary>
internal static class GoalSyncCases
{
    public static readonly DateTimeOffset Now = new(2026, 11, 12, 12, 0, 0, TimeSpan.FromHours(-5));
    public static readonly Guid Pc = Guid.Parse("11111111-0000-0000-0000-000000000001");
    public static readonly Guid Phone = Guid.Parse("33333333-0000-0000-0000-000000000003");
    public static readonly Guid AreaL = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid AreaX = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    public static readonly Guid AreaY = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003");
    public static readonly Guid G1 = Guid.Parse("99999999-0000-0000-0000-000000000001");
    public static readonly Guid G2 = Guid.Parse("99999999-0000-0000-0000-000000000002");
    public static readonly Guid GNew = Guid.Parse("99999999-0000-0000-0000-000000000009");
    public static readonly Guid Rule1 = Guid.Parse("88888888-0000-0000-0000-000000000001");
    public static readonly Guid E1 = Guid.Parse("66666666-0000-0000-0000-000000000001");
    public static readonly Guid E2 = Guid.Parse("66666666-0000-0000-0000-000000000002");
    public static readonly Guid R1 = Guid.Parse("55555555-0000-0000-0000-000000000001");
    public static readonly DateOnly Week = new(2026, 11, 8);

    public static DateTimeOffset T(double minutesAgo) => Now.AddMinutes(-minutesAgo);

    // ---------------------------------------------------------------- samples

    public static GoalArea Learning(DateTimeOffset at) => new(AreaL, "Learning", "school", "#2E7D6B", 1, at);

    public static GoalArea Other(DateTimeOffset at) => new(AreaX, "Side", "build", "#E76F51", 2, at);

    public static Goal Spanish(DateTimeOffset at, Guid by) => GoalEdits.New(new Goal(
        G1, AreaL, "Spanish", "school", "#2E7D6B", GoalKind.Time, new GoalTarget(GoalPeriod.Week, 120, GoalUnit.Minutes),
        [new GoalSourceRule(Rule1, GoalSourceType.FocusTag, Tag: "spanish")], T(10000), 1, at), by);

    public static Goal Run(DateTimeOffset at, Guid by) => GoalEdits.New(new Goal(
        G2, AreaL, "Run", "directions_run", "#264653", GoalKind.Habit, new GoalTarget(GoalPeriod.Day, 1, GoalUnit.Count),
        [], T(9000), 2, at), by);

    public static GoalEntry Entry(Guid id, Guid goal, double value, DateTimeOffset at) => new(id, goal, new DateOnly(2026, 11, 10), null, value, GoalEntrySource.Hand, at);

    public static GoalReminder Reminder(DateTimeOffset at, string reason = "Practice") =>
        new(R1, G1, GoalReminderDays.Weekdays, new TimeOnly(20, 0), 1, at, [GoalWeekday.Monday], Reason: reason);

    public static GoalSyncLists L(IReadOnlyList<GoalArea>? areas = null, IReadOnlyList<Goal>? goals = null, IReadOnlyList<GoalEntry>? entries = null,
        IReadOnlyList<GoalReminder>? reminders = null, IReadOnlyList<GoalReviewRecord>? reviews = null)
    {
        return new GoalSyncLists(areas ?? [], goals ?? [], entries ?? [], reminders ?? [], reviews ?? []);
    }

    public static string J(GoalSyncLists lists) => GoalSyncPartsJson.Text(lists);

    public static Goal Edit(Goal goal, GoalField field, Func<Goal, Goal> change, DateTimeOffset at, Guid by) => GoalEdits.Edit(goal, field, change(goal), at, by);

    public static Goal Find(GoalSyncLists lists, Guid id) => lists.Goals.Single(goal => goal.Id == id);

    public static GoalDeepWorkTargets NoWeekly(DateTimeOffset at) => new(null, false, new GoalFieldStamp(at, Guid.Empty));

    // ---------------------------------------------------------------- merge cases

    public static IReadOnlyList<GoalMergeCase> MergeCases()
    {
        var cases = new List<GoalMergeCase>();
        void Case(string name, GoalSyncLists first, GoalSyncLists second, Func<GoalSyncLists, bool> holds) => cases.Add(new GoalMergeCase(name, J(first), J(second), Now, holds));
        void CaseJson(string name, string first, string second, Func<GoalSyncLists, bool> holds) => cases.Add(new GoalMergeCase(name, first, second, Now, holds));

        Goal baseGoal = Spanish(T(600), Pc);
        GoalArea learning = Learning(T(700));

        // Two devices edit different parts of one goal: both survive.
        Goal renamed = Edit(baseGoal, GoalField.Name, goal => goal with { Name = "Español" }, T(100), Pc);
        Goal paused = Edit(baseGoal, GoalField.Pauses, goal => goal with { Pauses = [new GoalPauseStretch(new DateOnly(2026, 11, 11))] }, T(50), Phone);
        Case("different parts: the PC renames, the phone pauses: both survive",
            L([learning], [renamed]), L([learning], [paused]),
            merged => Find(merged, G1) is { Name: "Español", Pauses: [{ ResumedOn: null }] } goal
                && goal.Stamps!.Name!.By == Pc && goal.Stamps.Pauses!.By == Phone && goal.EditedAt == paused.EditedAt);

        // Same part on both: the newest stamp wins, silently.
        Goal phoneRenamed = Edit(baseGoal, GoalField.Name, goal => goal with { Name = "Spanish B1" }, T(40), Phone);
        Case("same part: the newer name wins (no conflict)",
            L([learning], [renamed]), L([learning], [phoneRenamed]),
            merged => Find(merged, G1).Name == "Spanish B1");
        Goal pcSameTime = Edit(baseGoal, GoalField.Look, goal => goal with { Color = "#111111" }, T(30), Pc);
        Goal phoneSameTime = Edit(baseGoal, GoalField.Look, goal => goal with { Color = "#222222" }, T(30), Phone);
        Case("same part, same time: the device id decides (the phone's id sorts later)",
            L([learning], [pcSameTime]), L([learning], [phoneSameTime]),
            merged => Find(merged, G1).Color == "#222222");
        Goal targetChanged = Edit(baseGoal, GoalField.Target, goal => goal with { Kind = GoalKind.Amount, Target = new GoalTarget(GoalPeriod.Day, 20, GoalUnit.Count) }, T(20), Phone);
        Goal notesChanged = Edit(baseGoal, GoalField.Notes, goal => goal with { Notes = "Trip in May" }, T(10), Pc);
        Case("kind and target travel as one part; notes on the other device survive",
            L([learning], [notesChanged]), L([learning], [targetChanged]),
            merged => Find(merged, G1) is { Kind: GoalKind.Amount, Target: { Period: GoalPeriod.Day, Amount: 20 }, Notes: "Trip in May" });

        // Delete vs a later edit: the goal comes back with its entries and reminders (the delete never touched them).
        GoalEntry entry = Entry(E1, G1, 30, T(500));
        GoalReminder reminder = Reminder(T(500));
        Goal deleted = GoalTombstones.Delete(baseGoal, T(200));
        Goal laterEdit = Edit(baseGoal, GoalField.Notes, goal => goal with { Notes = "Keep it" }, T(100), Phone);
        Case("delete on the PC, a later edit on the phone: the goal is back with its entries and reminders",
            L([learning], [deleted], [entry], [reminder]), L([learning], [laterEdit], [entry], [reminder]),
            merged => Find(merged, G1) is { IsLive: true, Name: "Spanish", Notes: "Keep it" }
                && merged.Entries.Single(e => e.Id == E1).IsLive && merged.Reminders.Single(r => r.Id == R1) is { IsLive: true, Reason: "Practice" });

        // Delete vs an older new entry: the goal stays deleted, the entry is kept but hidden.
        GoalEntry newEntry = Entry(E2, G1, 45, T(300));
        Case("delete on the PC, an older hand entry on the phone: stays deleted, the entry kept (hidden), no text on the tombstone",
            L([learning], [GoalTombstones.Delete(baseGoal, T(200))], [entry]), L([learning], [baseGoal], [entry, newEntry]),
            merged => Find(merged, G1) is { IsLive: false, Name: "", Notes: null, Sources.Count: 0, Stamps: null, Extra: null }
                && merged.Entries.Count == 2 && merged.Entries.All(e => e.IsLive)
                && !GoalSyncMerge.IsShown(merged.Entries.Single(e => e.Id == E2), merged.Goals.Where(g => g.IsLive).Select(g => g.Id).ToHashSet()));

        // Area deleted on one device while the other moves a goal into it (older and newer): the goal lands in Work, the same stamp both ways.
        GoalArea work = GoalSeeds.WorkArea(T(9000));
        GoalArea side = Other(T(800));
        GoalArea sideDeleted = GoalTombstones.Clean(side with { DeletedAt = T(150), EditedAt = T(150) });
        Goal movedOlder = Edit(baseGoal, GoalField.Area, goal => goal with { AreaId = AreaX, Position = 3 }, T(250), Phone);
        Case("area deleted on the PC, the phone moved a goal into it earlier: the goal goes to Work one tick after the deletion",
            L([work, learning, sideDeleted], [baseGoal]), L([work, learning, side], [movedOlder]),
            merged => Find(merged, G1) is { AreaId: var area } goal && area == GoalSeeds.WorkAreaId
                && goal.EditedAt == T(150).AddTicks(1) && goal.Stamps!.Area == new GoalFieldStamp(T(150).AddTicks(1), GoalAreaTidy.StampId));
        Goal movedNewer = Edit(baseGoal, GoalField.Area, goal => goal with { AreaId = AreaX, Position = 3 }, T(60), Phone);
        Case("area deleted on the PC, the phone moved a goal into it later (not knowing): the goal goes to Work one tick after its move",
            L([work, learning, sideDeleted], [baseGoal]), L([work, learning, side], [movedNewer]),
            merged => Find(merged, G1).AreaId == GoalSeeds.WorkAreaId && Find(merged, G1).EditedAt == T(60).AddTicks(1)
                && merged.Areas.Single(a => a.Id == AreaX) is { IsLive: false, Name: "" });
        GoalArea workDeleted = GoalTombstones.Clean(work with { DeletedAt = T(120), EditedAt = T(120) });
        Goal inWork = Edit(baseGoal, GoalField.Area, goal => goal with { AreaId = GoalSeeds.WorkAreaId }, T(400), Phone);
        Case("Work deleted on the PC, the phone's goal still in it: Work is made again in its place one tick after the deletion",
            L([workDeleted, learning], [baseGoal with { }]), L([work, learning], [inWork]),
            merged => merged.Areas.Single(a => a.Id == GoalSeeds.WorkAreaId) is { IsLive: true, Name: "Work", EditedAt: var at } && at == T(120).AddTicks(1)
                && Find(merged, G1).AreaId == GoalSeeds.WorkAreaId);

        // The pristine seed loses: a phone installed later (newer seed stamps) never wipes what was changed on the PC.
        Goal pcDeepWork = GoalSeeds.DeepWork(T(20000));
        pcDeepWork = Edit(pcDeepWork, GoalField.Name, goal => goal with { Name = "Focus" }, T(5000), Pc);
        pcDeepWork = Edit(pcDeepWork, GoalField.Notes, goal => goal with { Notes = "Mornings" }, T(5000), Pc);
        Goal pcComposed = GoalDeepWorkSync.Compose(pcDeepWork, new GoalDeepWorkTargets(600, false, new GoalFieldStamp(T(4000), Pc)));
        GoalArea office = work with { Name = "Office", EditedAt = T(5000) };
        Goal phoneSeed = GoalDeepWorkSync.Compose(GoalSeeds.DeepWork(T(5)), NoWeekly(T(5)));
        GoalArea phoneWork = GoalSeeds.WorkArea(T(5));
        Case("pristine seeds lose: the phone's untouched Work and Deep work (newer stamps) never beat the PC's edits; created = the earlier",
            L([office], [pcComposed]), L([phoneWork], [phoneSeed]),
            merged => merged.Areas.Single(a => a.Id == GoalSeeds.WorkAreaId).Name == "Office"
                && Find(merged, Goal.DeepWorkId) is { Name: "Focus", Notes: "Mornings", SecondTarget.Amount: 600, BuiltIn: true } dw
                && dw.CreatedAt == T(20000));
        Goal phoneColour = Edit(phoneSeed, GoalField.Look, goal => goal with { Color = "#000000" }, T(4), Phone);
        Case("a seed with one part changed on the phone: that part wins, its untouched parts still lose",
            L([office], [pcComposed]), L([phoneWork], [phoneColour]),
            merged => Find(merged, Goal.DeepWorkId) is { Name: "Focus", Color: "#000000", SecondTarget.Amount: 600 });
        Goal pcSeed = GoalDeepWorkSync.Compose(GoalSeeds.DeepWork(T(20000)), NoWeekly(T(20000)));
        Case("two untouched seeds: one Work, one Deep work, created = the earlier",
            L([GoalSeeds.WorkArea(T(20000))], [pcSeed]), L([phoneWork], [phoneSeed]),
            merged => merged.Areas.Count == 1 && merged.Goals.Count == 1 && Find(merged, Goal.DeepWorkId).CreatedAt == T(20000));

        // Deep work guards.
        Goal phoneBadDeepWork = GoalEdits.Restamp(phoneSeed, phoneSeed with
        {
            Name = "Deep",
            Kind = GoalKind.Amount,
            Target = new GoalTarget(GoalPeriod.Day, 5, GoalUnit.Count),
            Sources = [new GoalSourceRule(Rule1, GoalSourceType.Hand)],
            Pauses = [new GoalPauseStretch(new DateOnly(2026, 11, 1))],
            BuiltIn = false,
        }, T(3), Phone);
        Case("Deep work is never re-kinded, paused or given other sources by another copy; its name still merges",
            L([office], [pcComposed]), L([phoneWork], [phoneBadDeepWork]),
            merged => Find(merged, Goal.DeepWorkId) is { Name: "Deep", Kind: GoalKind.Time, Pauses: null, BuiltIn: true, Target.Amount: null } dw
                && dw.Sources.Single().Id == GoalSources.DeepWorkRule.Id && dw.Target.Period == GoalPeriod.Day);
        Goal deepWorkTombstone = GoalTombstones.Delete(pcDeepWork, T(1));
        Case("a tombstone for Deep work is ignored (even a newer one)",
            L([office], [pcComposed]), L([office], [deepWorkTombstone]),
            merged => Find(merged, Goal.DeepWorkId).IsLive && merged.Goals.Count == 1);
        Goal fakeBuiltIn = Run(T(300), Phone) with { BuiltIn = true };
        Case("no other goal is built in",
            L([learning]), L([learning], [fakeBuiltIn]),
            merged => Find(merged, G2) is { BuiltIn: false, IsDeepWork: false });

        // Reviews: the same week from two devices is one record; decisions per goal, newest wins.
        var pcReview = new GoalReviewRecord(Guid.Parse("44444444-0000-0000-0000-000000000001"), Week,
            [new GoalReviewDecision(G1, GoalReviewChoice.KeepGoing)], 0, T(300), Notes: "Good week");
        var phoneReview = new GoalReviewRecord(Guid.Parse("44444444-0000-0000-0000-000000000002"), Week,
            [new GoalReviewDecision(G2, GoalReviewChoice.Adjust), new GoalReviewDecision(G1, GoalReviewChoice.Pause)], 0, T(100));
        Case("reviews: the same week from two devices (random ids) folds into one record with the week's id; G1 from the newer",
            L(reviews: [pcReview]), L(reviews: [phoneReview]),
            merged => merged.Reviews.Single() is { Notes: null } review && review.Id == GoalReviewIds.For(Week) && review.EditedAt == T(100)
                && review.Decisions.Select(d => (d.GoalId, d.Choice)).SequenceEqual([(G1, GoalReviewChoice.Pause), (G2, GoalReviewChoice.Adjust)]));
        Case("reviews: an old random-id record and a week-id record on the same device fold too",
            L(reviews: [pcReview, phoneReview with { Id = GoalReviewIds.For(Week) }]), L(),
            merged => merged.Reviews.Count == 1 && merged.Reviews[0].Decisions.Count == 2);
        var sameTimeA = new GoalReviewRecord(GoalReviewIds.For(Week), Week, [new GoalReviewDecision(G1, GoalReviewChoice.KeepGoing)], 0, T(100), Notes: "a");
        var sameTimeB = new GoalReviewRecord(GoalReviewIds.For(Week), Week, [new GoalReviewDecision(G1, GoalReviewChoice.Pause)], 0, T(100), Notes: "b");
        Case("reviews: same time, different decisions: decided by content, the same both ways and again",
            L(reviews: [sameTimeA]), L(reviews: [sameTimeB]),
            merged => merged.Reviews.Single().Decisions.Single().Choice == GoalReviewChoice.Pause && merged.Reviews[0].Notes == "b");

        // A waiting change never takes part.
        Goal pending = baseGoal with { Target = baseGoal.Target with { PendingChange = new GoalPendingChange(60, T(-30)) } };
        Case("a waiting change is left out of the merge (both copies had one)",
            L([learning], [pending]), L([learning], [pending]),
            merged => Find(merged, G1).Target.PendingChange is null);

        // Unknown fields: missing = keep only when the winner has none; a newer writer that dropped one wins.
        string goalWithExtra = J(L([learning], [baseGoal])).Replace("\"stamps\":", "\"zNewer\":{\"v\":1},\"stamps\":", StringComparison.Ordinal);
        Goal laterName = Edit(baseGoal, GoalField.Name, goal => goal with { Name = "Spanish 2" }, T(30), Phone);
        CaseJson("unknown fields of a goal survive a newer edit from a device that didn't know them",
            goalWithExtra, J(L([learning], [laterName])),
            merged => Find(merged, G1) is { Name: "Spanish 2", Extra: { } extra } && extra.ContainsKey("zNewer"));
        string olderTwoFields = J(L([learning], [baseGoal])).Replace("\"stamps\":", "\"zA\":1,\"zB\":2,\"stamps\":", StringComparison.Ordinal);
        string newerOneField = J(L([learning], [laterName])).Replace("\"stamps\":", "\"zA\":1,\"stamps\":", StringComparison.Ordinal);
        CaseJson("a newer copy with its own unknown fields wins whole (a newer writer dropped zB)",
            olderTwoFields, newerOneField,
            merged => Find(merged, G1).Extra is { Count: 1 } extra && extra.ContainsKey("zA"));
        // GS1b: an entry with unknown fields travels in the object form (a compact row can't hold them).
        string entryWithExtra = J(L([learning], [baseGoal], [entry with { Extra = new GoalUnknownFields { ["deviceHint"] = JsonDocument.Parse("\"x\"").RootElement.Clone() } }]));
        CaseJson("unknown fields of an entry survive a newer copy without any",
            entryWithExtra, J(L([learning], [baseGoal], [entry with { Value = 50, EditedAt = T(20) }])),
            merged => merged.Entries.Single() is { Value: 50, Extra: { } extra } && extra.ContainsKey("deviceHint"));

        // Newer items: kept, merged by id and stamps, their entries kept.
        string rawGoal = $$"""{"id":"{{GNew}}","areaId":"{{AreaL}}","name":"Ritual","icon":"spa","color":"#000000","kind":"Ritual","target":{"period":"Day","amount":1,"unit":"Count","direction":"AtLeast"},"sources":[],"createdAt":"2026-11-01T08:00:00-05:00","position":5,"editedAt":"2026-11-12T11:00:00-05:00","builtIn":false,"showOnToday":false}""";
        string withRaw = J(L([learning], [baseGoal], [Entry(E2, GNew, 1, T(90))])).Replace("\"goals\":[", "\"goals\":[" + rawGoal + ",", StringComparison.Ordinal);
        CaseJson("a newer app's goal (unknown kind) survives the merge with its entry, written back as it came",
            withRaw, J(L([learning], [laterName])),
            merged => merged.Goals.Count == 1 && GoalNewerJson.NewerOf(merged.Goals) is [{ } newer] && newer.Json.GetProperty("kind").GetString() == "Ritual"
                && merged.Entries.Single().GoalId == GNew);
        Goal knownOlderOfRaw = Run(T(400), Phone) with { Id = GNew };
        CaseJson("a newer app's version of a goal wins over an older known copy (by stamp)",
            withRaw, J(L([learning], [knownOlderOfRaw])),
            merged => !merged.Goals.Any(goal => goal.Id == GNew) && GoalNewerJson.NewerOf(merged.Goals).Count == 1);
        Goal knownNewerOfRaw = Run(T(5), Phone) with { Id = GNew };
        CaseJson("a newer known copy wins over a newer app's older version",
            withRaw, J(L([learning], [knownNewerOfRaw])),
            merged => merged.Goals.Any(goal => goal.Id == GNew) && GoalNewerJson.NewerOf(merged.Goals).Count == 0);

        // A tombstone with text and unknown fields (an old rule wrote it) goes without them.
        Goal dirtyTombstone = baseGoal with { DeletedAt = T(10), EditedAt = T(10), Extra = goalWithExtraGoal.Value };
        Case("a tombstone carries no text or unknown fields after a merge",
            L([learning], [dirtyTombstone]), L([learning], [baseGoal]),
            merged => Find(merged, G1) is { IsLive: false, Name: "", Notes: null, Extra: null, Stamps: null, Sources.Count: 0 });

        // Stamps from a fast clock are taken as 2 minutes ahead.
        Goal future = Edit(baseGoal, GoalField.Name, goal => goal with { Name = "Future" }, Now.AddHours(1), Phone);
        Case("a stamp from a fast clock counts as 2 minutes ahead",
            L([learning], [renamed]), L([learning], [future]),
            merged => Find(merged, G1) is { Name: "Future" } goal && goal.Stamps!.Name!.At == Now.AddMinutes(2) && goal.EditedAt == Now.AddMinutes(2));

        // 30 days: an old tombstone goes, and with it its goal's entries and reminders.
        Goal oldTombstone = GoalTombstones.Delete(baseGoal, Now.AddDays(-31));
        Case("a tombstone older than 30 days is pruned, and its goal's entries and reminders go with it",
            L([learning], [oldTombstone], [entry], [reminder]), L([learning]),
            merged => merged.Goals.Count == 0 && merged.Entries.Count == 0 && merged.Reminders.Count == 0);

        // Whole items: newest wins.
        Case("entries, reminders and areas: the newest whole item wins",
            L([learning with { Name = "Study", EditedAt = T(20) }], [baseGoal], [entry with { Value = 45, EditedAt = T(30) }], [reminder]),
            L([learning], [baseGoal], [entry], [reminder with { Time = new TimeOnly(7, 30), EditedAt = T(25) }]),
            merged => merged.Areas.Single().Name == "Study" && merged.Entries.Single().Value == 45 && merged.Reminders.Single().Time == new TimeOnly(7, 30));
        Case("an untick is a live entry with value 0, newer than the tick: it wins",
            L([learning], [baseGoal], [entry with { Value = 1 }]), L([learning], [baseGoal], [entry with { Value = 0, EditedAt = T(5) }]),
            merged => merged.Entries.Single() is { Value: 0, IsLive: true });

        return cases;
    }

    // A small holder so the tombstone case can reuse the unknown fields of goalWithExtra.
    private static readonly Lazy<GoalUnknownFields> goalWithExtraGoal = new(() =>
    {
        using JsonDocument document = JsonDocument.Parse("""{"zNewer":{"v":1},"zPrivate":"text"}""");
        var fields = new GoalUnknownFields();
        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            fields[property.Name] = property.Value.Clone();
        }

        return fields;
    });

    // ---------------------------------------------------------------- fixtures

    // Restored from the session transcript (the recovered copy lost these): the three review records of the 3-device case and the deep work split inputs.
    /// <summary>The three review records of the 3-device fixture (fix 6): every order of folding them gives the same record.</summary>
    public static (GoalSyncLists A, GoalSyncLists B, GoalSyncLists C) ThreeReviews()
    {
        GoalReviewRecord Rv(string id, double ago, params GoalReviewDecision[] decisions) => new(Guid.Parse(id), Week, decisions, 0, T(ago));
        return (
            L(reviews: [Rv("77777777-0000-0000-0000-000000000001", 10, new GoalReviewDecision(G2, GoalReviewChoice.KeepGoing))]),
            L(reviews: [Rv("77777777-0000-0000-0000-000000000002", 50, new GoalReviewDecision(G1, GoalReviewChoice.KeepGoing), new GoalReviewDecision(GNew, GoalReviewChoice.Pause))]),
            L(reviews: [Rv("77777777-0000-0000-0000-000000000003", 30, new GoalReviewDecision(G1, GoalReviewChoice.DecideNextWeek), new GoalReviewDecision(GNew, GoalReviewChoice.Adjust) { DecidedAt = T(60) })]));
    }

    /// <summary>Every order of merging the three: (x + y) + z for each order, and x + (y + z).</summary>
    public static List<string> ThreeReviewOrders()
    {
        (GoalSyncLists a, GoalSyncLists b, GoalSyncLists c) = ThreeReviews();
        GoalSyncLists[] all = [a, b, c];
        var texts = new List<string>();
        foreach (int[] order in new[] { new[] { 0, 1, 2 }, [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0] })
        {
            GoalSyncLists x = all[order[0]], y = all[order[1]], z = all[order[2]];
            texts.Add(J(GoalSyncMerge.Merge(GoalSyncMerge.Merge(x, y, Now), z, Now)));
            texts.Add(J(GoalSyncMerge.Merge(x, GoalSyncMerge.Merge(y, z, Now), Now)));
        }

        return texts;
    }

    /// <summary>Deep work records for the split fixture: a good weekly target and ones that must read as none.</summary>
    public static IEnumerable<(string Name, Goal Record)> SplitInputs(Goal record)
    {
        yield return ("a weekly target (Week, Minutes, 600)", record);
        yield return ("a Day period reads as no weekly target", record with { SecondTarget = new GoalTarget(GoalPeriod.Day, 600, GoalUnit.Minutes) });
        yield return ("a Count unit reads as no weekly target", record with { SecondTarget = new GoalTarget(GoalPeriod.Week, 600, GoalUnit.Count) });
        yield return ("an amount of 0 reads as no weekly target", record with { SecondTarget = new GoalTarget(GoalPeriod.Week, 0, GoalUnit.Minutes) });
        yield return ("a negative amount reads as no weekly target", record with { SecondTarget = new GoalTarget(GoalPeriod.Week, -30, GoalUnit.Minutes) });
        yield return ("no amount reads as no weekly target", record with { SecondTarget = new GoalTarget(GoalPeriod.Week, null, GoalUnit.Minutes) });
        yield return ("Track time only on, no weekly target", record with { SecondTarget = null, TrackTimeOnly = true });
    }

    public static SyncFile EmptyFile()
    {
        var card = new SyncDeviceCard(Pc, "PC", "pc", "1", Now, [], false, new Dictionary<Guid, DateTimeOffset>());
        return new SyncFile(SyncFile.CurrentFormatVersion, card, [], [], null, []);
    }

}
