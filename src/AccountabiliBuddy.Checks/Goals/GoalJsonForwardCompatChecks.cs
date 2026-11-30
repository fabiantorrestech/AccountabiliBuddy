using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;

namespace AccountabiliBuddy.Checks.Goals;

/// <summary>
/// Goal JSON written by a newer app (ADR 79 forward compatibility): unknown fields and newer items kept and written back in place.
/// </summary>
internal static class GoalJsonForwardCompatChecks
{
    public static void Run()
    {
        NewerGoalJson();
    }

    // Recovered checks, from "GS0 (ADR 79 forward compatibility): goal JSON written by a newer app".
    private static void NewerGoalJson()
    {
        var gs0Options = SyncJson.Options;
        string Again(string kind, string json) => GoalJsonCases.RoundTrip(kind, json);
        JsonElement Parsed(string json) => JsonDocument.Parse(json).RootElement;
        bool Has(JsonElement obj, string name, string rawValue) => obj.TryGetProperty(name, out JsonElement value) && value.GetRawText() == rawValue;

        // Unknown fields on every object kind and nested level, written back after the known fields.
        JsonElement gArea = Parsed(Again("areas", GoalJsonCases.WithUnknownFields[0].Json))[0];
        Check("gs0/fields: an area keeps its unknown fields (a text and a nested object)", Has(gArea, "futureColorMode", "\"dynamic\"") && Has(gArea, "zLayout", "{\"columns\":2,\"tags\":[\"a\",\"b\"]}"));
        JsonElement gGoal = Parsed(Again("goals", GoalJsonCases.WithUnknownFields[1].Json))[0];
        Check("gs0/fields: a goal keeps its unknown fields", Has(gGoal, "focusMode", "\"strict\"") && Has(gGoal, "zMeta", "{\"v\":3,\"list\":[1,2,3]}"));
        Check("gs0/fields: its target, waiting change and second target keep theirs",
            Has(gGoal.GetProperty("target"), "rollover", "true") && Has(gGoal.GetProperty("target").GetProperty("pendingChange"), "reasonCode", "4")
            && Has(gGoal.GetProperty("secondTarget"), "smoothing", "\"weekly\""));
        Check("gs0/fields: its source rules and a rule's app entry keep theirs",
            Has(gGoal.GetProperty("sources")[0], "weight", "2") && Has(gGoal.GetProperty("sources")[1], "budgetMode", "\"soft\"")
            && Has(gGoal.GetProperty("sources")[1].GetProperty("apps")[0], "platform", "\"android\""));
        Check("gs0/fields: its pause and extra tiles keep theirs", Has(gGoal.GetProperty("pauses")[0], "why", "\"holiday\"") && Has(gGoal.GetProperty("extraTiles"), "chart", "true"));
        JsonElement gEntry = Parsed(Again("entries", GoalJsonCases.WithUnknownFields[2].Json))[0];
        Check("gs0/fields: an entry keeps its unknown fields", Has(gEntry, "deviceId", "\"77777777-0000-0000-0000-000000000001\"") && Has(gEntry, "confidence", "0.5"));
        JsonElement gReminder = Parsed(Again("reminders", GoalJsonCases.WithUnknownFields[3].Json))[0];
        Check("gs0/fields: a reminder keeps its unknown fields", Has(gReminder, "sound", "\"chime\"") && Has(gReminder, "snoozeMinutes", "10"));
        JsonElement gReview = Parsed(Again("reviews", GoalJsonCases.WithUnknownFields[4].Json))[0];
        Check("gs0/fields: a review and its decision keep theirs", Has(gReview, "mood", "\"good\"") && Has(gReview.GetProperty("decisions")[0], "note", "\"keep going\""));
        string gMiddle = Again("areas", GoalJsonCases.WithUnknownFields[5].Json);
        Check("gs0/fields: an unknown field written in the middle goes back after the known ones, in its order", gMiddle.EndsWith("\"editedAt\":\"2026-11-10T09:00:00-05:00\",\"zFirst\":1,\"midField\":\"x\"}]", StringComparison.Ordinal), gMiddle);

        // Items with an enum value this version doesn't know: kept as written at their places; the list still reads.
        (List<Goal> kindKnown, List<GoalNewerItem> kindNewer) = GoalNewerJson.ReadList<Goal>(GoalJsonCases.WithNewerItems[0].Json, gs0Options);
        Check("gs0/enum: an unknown goal kind keeps the item as written (not counted: not among the goals), the list reads",
            kindKnown.Select(goal => goal.Id.ToString()).SequenceEqual([GoalJsonCases.Goal1, GoalJsonCases.Goal3]) && kindNewer is [{ Index: 1 }]);
        Check("gs0/enum: written back at its place, unchanged", Again("goals", GoalJsonCases.WithNewerItems[0].Json) == GoalJsonCases.WithNewerItems[0].Json,
            Again("goals", GoalJsonCases.WithNewerItems[0].Json));
        Check("gs0/enum: an unknown number for a kind is newer; a known number or number text reads",
            GoalNewerJson.ReadList<Goal>(GoalJsonCases.WithNewerItems[1].Json, gs0Options) is { Known.Count: 1, Newer: [{ Index: 0 }] }
            && GoalNewerJson.ReadList<Goal>(GoalJsonCases.WithNewerItems[2].Json, gs0Options).Known.Select(goal => goal.Kind).SequenceEqual([GoalKind.Amount, GoalKind.Time]));
        Check("gs0/enum: an unknown target period, unit or direction keeps the goal as written",
            GoalNewerJson.ReadList<Goal>(GoalJsonCases.WithNewerItems[3].Json, gs0Options) is { Known.Count: 1, Newer: [{ Index: 0 }] }
            && GoalNewerJson.ReadList<Goal>(GoalJsonCases.WithNewerItems[4].Json, gs0Options) is { Known.Count: 1, Newer: [{ Index: 1 }] }
            && GoalNewerJson.ReadList<Goal>(GoalJsonCases.WithNewerItems[5].Json, gs0Options) is { Known.Count: 0, Newer: [{ Index: 0 }] });
        Goal withNewerRule = GoalNewerJson.ReadList<Goal>(GoalJsonCases.WithNewerItems[6].Json, gs0Options).Known.Single();
        Check("gs0/enum: an unknown source type keeps the goal; the rule is kept as written beside its known rules, never counted",
            withNewerRule.Sources.Select(rule => rule.Id.ToString()).SequenceEqual([GoalJsonCases.Rule1, GoalJsonCases.Rule2])
            && GoalNewerJson.NewerOf(withNewerRule.Sources) is [{ Index: 1 }]);
        Check("gs0/enum: the rule goes back at its place inside the goal", Again("goals", GoalJsonCases.WithNewerItems[6].Json) == GoalJsonCases.WithNewerItems[6].Json);
        Goal withNewerDirection = GoalNewerJson.ReadList<Goal>(GoalJsonCases.WithNewerItems[7].Json, gs0Options).Known.Single();
        Check("gs0/enum: an unknown screen direction or app kind keeps that rule as written (the whole rule), the goal reads",
            withNewerDirection.Sources.Select(rule => rule.Id.ToString()).SequenceEqual([GoalJsonCases.Rule1]) && GoalNewerJson.NewerOf(withNewerDirection.Sources) is [{ Index: 0 }, { Index: 2 }]);
        (List<GoalEntry> entryKnown, List<GoalNewerItem> entryNewer) = GoalNewerJson.ReadList<GoalEntry>(GoalJsonCases.WithNewerItems[8].Json, gs0Options);
        Check("gs0/enum: an unknown entry source (name or number) is kept as written; any case of a known name reads",
            entryKnown.Count == 2 && entryKnown[1].Source == GoalEntrySource.HealthConnect && entryNewer.Select(item => item.Index).SequenceEqual([1, 2]));
        (List<GoalReminder> remKnown, List<GoalNewerItem> remNewer) = GoalNewerJson.ReadList<GoalReminder>(GoalJsonCases.WithNewerItems[9].Json, gs0Options);
        Check("gs0/enum: an unknown reminder kind (days) or weekday keeps that reminder as written; numbered weekdays still read",
            remKnown.Count == 2 && remKnown[1].Weekdays!.SequenceEqual([GoalWeekday.Monday, GoalWeekday.Friday]) && remNewer.Select(item => item.Index).SequenceEqual([1, 2]));
        GoalReviewRecord reviewWithNewer = GoalNewerJson.ReadList<GoalReviewRecord>(GoalJsonCases.WithNewerItems[10].Json, gs0Options).Known.Single();
        Check("gs0/enum: an unknown review choice keeps the review; that decision is kept as written, never applied",
            reviewWithNewer.Decisions.Count == 2 && GoalNewerJson.NewerOf(reviewWithNewer.Decisions) is [{ Index: 1 }]
            && Again("reviews", GoalJsonCases.WithNewerItems[10].Json) == GoalJsonCases.WithNewerItems[10].Json);
        Check("gs0/enum: a list of only newer items reads empty and writes them all back",
            GoalNewerJson.ReadList<Goal>(GoalJsonCases.WithNewerItems[11].Json, gs0Options) is { Known.Count: 0, Newer.Count: 2 }
            && Again("goals", GoalJsonCases.WithNewerItems[11].Json) == GoalJsonCases.WithNewerItems[11].Json);

        // Known-only lists: byte for byte; damaged JSON: still refused (never taken for a newer item).
        foreach ((string name, string kind, string json) in GoalJsonCases.Canonical())
        {
            Check($"gs0/bytes: a known-only {name} list reads and writes back byte for byte (and as the plain serializer wrote it)",
                Again(kind, json) == json && json == kind switch
                {
                    "goals" => J(GoalNewerJson.ReadList<Goal>(json, gs0Options).Known),
                    "areas" => J(GoalNewerJson.ReadList<GoalArea>(json, gs0Options).Known),
                    "entries" => J(GoalNewerJson.ReadList<GoalEntry>(json, gs0Options).Known),
                    "reminders" => J(GoalNewerJson.ReadList<GoalReminder>(json, gs0Options).Known),
                    _ => J(GoalNewerJson.ReadList<GoalReviewRecord>(json, gs0Options).Known),
                }, json);
        }

        foreach ((string name, string kind, string json) in GoalJsonCases.Damaged)
        {
            bool refused;
            try
            {
                Again(kind, json);
                refused = false;
            }
            catch (JsonException ex)
            {
                refused = ex is not GoalNewerValueException;
            }

            Check($"gs0/damaged: {name} is still refused (damaged, not a newer item)", refused);
        }

        // Edits keep what this version doesn't know.
        Goal gFull = GoalNewerJson.ReadList<Goal>(GoalJsonCases.WithUnknownFields[1].Json, gs0Options).Known.Single();
        Goal renamed = gFull with { Name = "Español", EditedAt = gFull.EditedAt.AddMinutes(1) };
        Check("gs0/edit: changing a known field (with) keeps the item's unknown fields and nested ones",
            renamed.Extra is { Count: 2 } && renamed.Target.Extra is { Count: 1 } && renamed.Sources[0].Extra is { Count: 1 } && J(renamed).Contains("\"focusMode\":\"strict\"", StringComparison.Ordinal));
        Goal rebuilt = GoalNewerJson.ReadList<Goal>("[" + GoalJsonCases.KnownGoal() + "]", gs0Options).Known.Single() with { Name = "Español" };
        Goal kept = GoalUnknowns.Keep([gFull], [rebuilt]).Single();
        Check("gs0/edit: a goal rebuilt by a screen (new target, tiles, rules, pauses) gets every unknown field back",
            kept.Name == "Español" && kept.Extra == gFull.Extra && kept.Target.Extra == gFull.Target.Extra && kept.Target.PendingChange!.Extra == gFull.Target.PendingChange!.Extra
            && kept.SecondTarget!.Extra == gFull.SecondTarget!.Extra && kept.ExtraTiles!.Extra == gFull.ExtraTiles!.Extra && kept.Pauses![0].Extra == gFull.Pauses![0].Extra
            && kept.Sources[0].Extra == gFull.Sources[0].Extra && kept.Sources[1].Apps![0].Extra == gFull.Sources[1].Apps![0].Extra);
        Goal ruleGoal = GoalNewerJson.ReadList<Goal>(GoalJsonCases.WithNewerItems[6].Json, gs0Options).Known.Single();
        Goal rulesRebuilt = GoalUnknowns.Keep([ruleGoal], [ruleGoal with { Sources = ruleGoal.Sources.Where(rule => rule.Type == GoalSourceType.FocusTag).ToList() }]).Single();
        Check("gs0/edit: rules rebuilt by the editor keep the goal's newer rule; a known rule the user removed stays removed",
            rulesRebuilt.Sources.Count == 1 && GoalNewerJson.NewerOf(rulesRebuilt.Sources) is [{ Index: 1 }]);
        Check("gs0/edit: an item that brings its own unknown fields keeps those", GoalUnknowns.Keep(gFull, rebuilt with { Extra = renamed.Target.Extra }).Extra == renamed.Target.Extra);
        Check("gs0/edit: a list's newer items stay when a change rebuilt the list", GoalUnknowns.KeepNewer(kindNewer, []) == kindNewer && GoalUnknowns.KeepNewer([], kindNewer) == kindNewer);
        Goal twin = GoalNewerJson.ReadList<Goal>(GoalJsonCases.WithUnknownFields[1].Json, gs0Options).Known.Single();
        Check("gs0/equality: two reads of the same goal with unknown fields are equal records (unknown fields compare by value)",
            Equals(twin.Extra, gFull.Extra) && twin.Target == gFull.Target && twin.Sources[0] == gFull.Sources[0] && twin.ExtraTiles == gFull.ExtraTiles
            && (twin with { Sources = gFull.Sources, Pauses = gFull.Pauses }) == gFull && (twin with { Extra = null, Sources = gFull.Sources, Pauses = gFull.Pauses }) != gFull);

        // Tidy: a live goal in a dead area goes to Work with stamps from the lists, never the clock.
        var gsWork = new GoalArea(Guid.Parse(GoalJsonCases.WorkArea), "Work", "work", "#457B9D", 0, new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var gsDead = new GoalArea(Guid.Parse(GoalJsonCases.DeadArea), "", "", "", 3, now.AddDays(-2), now.AddDays(-1));
        Goal orphan = gFull with { AreaId = gsDead.Id, EditedAt = now.AddDays(-3) };
        (IReadOnlyList<GoalArea> tidyAreas, IReadOnlyList<Goal> tidyGoals) = GoalAreaTidy.Rehome([gsDead], [orphan], gsWork);
        Check("gs0/tidy: a goal in a deleted area goes to a new Work, one tick after the deletion; Work is stamped the same, placed last",
            tidyGoals.Single().AreaId == gsWork.Id && tidyGoals.Single().EditedAt == now.AddDays(-1).AddTicks(1)
            && tidyAreas.Count == 2 && tidyAreas[1] is { Id: var workId, IsLive: true, Position: 4 } && workId == gsWork.Id && tidyAreas[1].EditedAt == now.AddDays(-1).AddTicks(1));
        Check("gs0/tidy: the same lists give the same result whatever the clock (no time read)",
            J(GoalAreaTidy.Rehome([gsDead], [orphan], gsWork with { EditedAt = now }).Goals) == J(tidyGoals));
    }
}
