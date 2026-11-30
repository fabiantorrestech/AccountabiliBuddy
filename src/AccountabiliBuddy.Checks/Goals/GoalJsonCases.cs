using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.Checks.Goals;

/// <summary>
/// GS0 (ADR 79 forward compatibility) parity fixtures, area "gs0":
/// round-trip = a stored goal list read and written again the store's way (GoalNewerJson with SyncJson.Options): unknown fields kept
/// on every object kind and nested level, an item with an unknown enum kept as written at its place, known-only lists byte for byte,
/// damaged JSON still refused; keep = GoalUnknowns after a change rebuilt items; tidy = GoalAreaTidy.Rehome.
/// The samples are also used by the Core checks (gs0/...).
/// </summary>
internal static class GoalJsonCases
{
    public const string Area = "aaaaaaaa-0000-0000-0000-000000000001";
    public const string DeadArea = "aaaaaaaa-0000-0000-0000-000000000002";
    public const string WorkArea = "d33b0a11-6f0c-4e2a-9d51-0000000000a1";
    public const string Goal1 = "99999999-0000-0000-0000-000000000001";
    public const string Goal2 = "99999999-0000-0000-0000-000000000002";
    public const string Goal3 = "99999999-0000-0000-0000-000000000003";
    public const string Rule1 = "88888888-0000-0000-0000-000000000001";
    public const string Rule2 = "88888888-0000-0000-0000-000000000002";
    public const string Rule3 = "88888888-0000-0000-0000-000000000003";
    public const string Device = "77777777-0000-0000-0000-000000000001";

    private static JsonSerializerOptions Options => SyncJson.Options;

    // ---------------------------------------------------------------- samples

    public static string KnownArea(string id = Area, string extra = "") =>
        $$"""{"id":"{{id}}","name":"Learning","icon":"school","color":"#2E7D6B","position":1,"editedAt":"2026-11-10T09:00:00-05:00"{{extra}}}""";

    public static string KnownRuleTag(string extra = "") =>
        $$"""{"id":"{{Rule1}}","type":"FocusTag","tag":"spanish","thresholdMinutes":15,"automatic":true{{extra}}}""";

    public static string KnownRuleScreen(string appExtra = "", string extra = "") =>
        $$"""{"id":"{{Rule2}}","type":"ScreenTime","screenDirection":"AtLeast","automatic":false,"apps":[{"kind":"Package","text":"com.duolingo"{{appExtra}}},{"kind":"Website","text":"duolingo.com"}],"app":"com.duolingo","devices":["{{Device}}"],"allDevices":true,"createdOn":"{{Device}}"{{extra}}}""";

    public static string KnownGoal(
        string id = Goal1, string kind = "\"Time\"", string sources = "", string extra = "", string targetExtra = "", string pendingExtra = "",
        string secondExtra = "", string pauseExtra = "", string tilesExtra = "", string period = "\"Week\"", string unit = "\"Minutes\"",
        string direction = "\"AtLeast\"", string area = Area) =>
        $$"""{"id":"{{id}}","areaId":"{{area}}","name":"Spanish","icon":"school","color":"#2E7D6B","kind":{{kind}},"target":{"period":{{period}},"amount":120,"unit":{{unit}},"direction":{{direction}},"targetAmount":1000,"targetDate":"2027-01-31","weeklyDays":3,"missesAllowed":1,"pendingChange":{"amount":90,"appliesAt":"2026-11-12T10:00:00-05:00","madeInProductaBuddy":true{{pendingExtra}}}{{targetExtra}}},"sources":[{{(sources.Length > 0 ? sources : KnownRuleTag() + "," + KnownRuleScreen())}}],"createdAt":"2026-05-01T08:00:00-05:00","position":2,"editedAt":"2026-11-10T09:00:00-05:00","builtIn":false,"secondTarget":{"period":"Month","amount":400,"unit":"Minutes","direction":"AtLeast"{{secondExtra}}},"pauses":[{"from":"2026-08-01","resumedOn":"2026-08-10"{{pauseExtra}}},{"from":"2026-10-01"}],"showOnToday":true,"extraTiles":{"streak":true,"total":false{{tilesExtra}}},"notes":"Why it matters"{{extra}}}""";

    public static string KnownEntry(string id = "66666666-0000-0000-0000-000000000001", string source = "\"Hand\"", string extra = "") =>
        $$"""{"id":"{{id}}","goalId":"{{Goal1}}","day":"2026-11-10","time":"08:15:00","value":30,"source":{{source}},"editedAt":"2026-11-10T09:00:00-05:00","position":1{{extra}}}""";

    public static string KnownReminder(string id = "55555555-0000-0000-0000-000000000001", string days = "\"Weekdays\"", string weekdays = "[\"Monday\",\"Friday\"]", string extra = "") =>
        $$"""{"id":"{{id}}","goalId":"{{Goal1}}","days":{{days}},"time":"20:00:00","position":1,"editedAt":"2026-11-10T09:00:00-05:00","weekdays":{{weekdays}},"repeat":true,"reason":"Practice","skipWhenDone":true,"nudgeWhenBehind":false{{extra}}}""";

    public static string KnownReview(string decisions = "", string extra = "") =>
        $$"""{"id":"44444444-0000-0000-0000-000000000001","week":"2026-11-08","decisions":[{{(decisions.Length > 0 ? decisions : KnownDecision(Goal1) + "," + KnownDecision(Goal2, "\"Adjust\""))}}],"position":0,"editedAt":"2026-11-10T09:00:00-05:00","notes":"Good week"{{extra}}}""";

    public static string KnownDecision(string goal, string choice = "\"KeepGoing\"", string extra = "") =>
        $$"""{"goalId":"{{goal}}","choice":{{choice}}{{extra}}}""";

    /// <summary>A sample of every list kind with unknown fields on every object and nested level.</summary>
    public static IReadOnlyList<(string Name, string Kind, string Json)> WithUnknownFields { get; } =
    [
        ("area", "areas", "[" + KnownArea(extra: ""","futureColorMode":"dynamic","zLayout":{"columns":2,"tags":["a","b"]}""") + "]"),
        ("goal at every level", "goals", "[" + KnownGoal(
            sources: KnownRuleTag(""","weight":2""") + "," + KnownRuleScreen(appExtra: ""","platform":"android" """.TrimEnd(), extra: ""","budgetMode":"soft" """.TrimEnd()),
            extra: ""","focusMode":"strict","zMeta":{"v":3,"list":[1,2,3]}""", targetExtra: ""","rollover":true""", pendingExtra: ""","reasonCode":4""",
            secondExtra: ""","smoothing":"weekly" """.TrimEnd(), pauseExtra: ""","why":"holiday" """.TrimEnd(), tilesExtra: ""","chart":true""") + "]"),
        ("entry", "entries", "[" + KnownEntry(extra: ""","deviceId":"77777777-0000-0000-0000-000000000001","confidence":0.5""") + "]"),
        ("reminder", "reminders", "[" + KnownReminder(extra: ""","sound":"chime","snoozeMinutes":10""") + "]"),
        ("review and decisions", "reviews", "[" + KnownReview(decisions: KnownDecision(Goal1, extra: ""","note":"keep going" """.TrimEnd()) + "," + KnownDecision(Goal2), extra: ""","mood":"good" """.TrimEnd()) + "]"),
        ("unknown field written in the middle of an object", "areas",
            $$"""[{"id":"{{Area}}","zFirst":1,"name":"Learning","icon":"school","midField":"x","color":"#2E7D6B","position":1,"editedAt":"2026-11-10T09:00:00-05:00"}]"""),
    ];

    /// <summary>Lists holding items with enum values this version doesn't know, between known items.</summary>
    public static IReadOnlyList<(string Name, string Kind, string Json)> WithNewerItems { get; } =
    [
        ("goal kind", "goals", "[" + KnownGoal(Goal1) + "," + KnownGoal(Goal2, kind: "\"Quest\"") + "," + KnownGoal(Goal3) + "]"),
        ("goal kind as an unknown number", "goals", "[" + KnownGoal(Goal1, kind: "9") + "," + KnownGoal(Goal2) + "]"),
        ("goal kind as a known number and number text", "goals", "[" + KnownGoal(Goal1, kind: "1") + "," + KnownGoal(Goal2, kind: "\"2\"") + "]"),
        ("target period", "goals", "[" + KnownGoal(Goal1, period: "\"Fortnight\"") + "," + KnownGoal(Goal2) + "]"),
        ("target unit", "goals", "[" + KnownGoal(Goal1) + "," + KnownGoal(Goal2, unit: "\"Kilojoules\"") + "]"),
        ("target direction", "goals", "[" + KnownGoal(Goal1, direction: "\"Exactly\"") + "]"),
        ("source type (the goal stays, the rule is kept as written)", "goals", "[" + KnownGoal(Goal1, sources:
            KnownRuleTag() + "," + $$"""{"id":"{{Rule3}}","type":"Telepathy","automatic":true,"mind":"open"}""" + "," + KnownRuleScreen()) + "]"),
        ("source screen direction and app kind", "goals", "[" + KnownGoal(Goal1, sources:
            $$"""{"id":"{{Rule3}}","type":"ScreenTime","screenDirection":"Exactly","automatic":true}""" + "," + KnownRuleTag() + ","
            + $$"""{"id":"{{Rule2}}","type":"ScreenTime","automatic":true,"apps":[{"kind":"Bundle","text":"x"}]}""") + "]"),
        ("entry source", "entries", "[" + KnownEntry() + "," + KnownEntry("66666666-0000-0000-0000-000000000002", "\"Telescope\"") + ","
            + KnownEntry("66666666-0000-0000-0000-000000000003", "7") + "," + KnownEntry("66666666-0000-0000-0000-000000000004", "\"healthconnect\"") + "]"),
        ("reminder days and weekday", "reminders", "[" + KnownReminder() + "," + KnownReminder("55555555-0000-0000-0000-000000000002", "\"Lunar\"") + ","
            + KnownReminder("55555555-0000-0000-0000-000000000003", weekdays: "[\"Monday\",\"Caturday\"]") + "," + KnownReminder("55555555-0000-0000-0000-000000000004", weekdays: "[1,5]") + "]"),
        ("review decision choice (the review stays, the decision is kept as written)", "reviews", "[" + KnownReview(decisions:
            KnownDecision(Goal1) + "," + KnownDecision(Goal2, "\"Defer\"") + "," + KnownDecision(Goal3, "\"Pause\"")) + "]"),
        ("only newer items", "goals", "[" + KnownGoal(Goal1, kind: "\"Quest\"") + "," + KnownGoal(Goal2, kind: "\"Saga\"") + "]"),
        ("a null item is skipped", "areas", "[null," + KnownArea() + "]"),
    ];

    /// <summary>Damaged lists: still refused on both sides (never taken for a newer item).</summary>
    public static IReadOnlyList<(string Name, string Kind, string Json)> Damaged { get; } =
    [
        ("enum as an object", "goals", "[" + KnownGoal(Goal1, kind: "{\"x\":1}") + "]"),
        ("enum as true", "entries", "[" + KnownEntry(source: "true") + "]"),
        ("not a time", "areas", $$"""[{"id":"{{Area}}","name":"x","icon":"x","color":"x","position":1,"editedAt":"yesterday"}]"""),
        ("an item that isn't an object", "areas", "[5]"),
        ("not a list", "areas", "{}"),
    ];

    // ---------------------------------------------------------------- reading and writing per kind

    public static string RoundTrip(string kind, string json)
    {
        return kind switch
        {
            "areas" => Again<GoalArea>(json),
            "goals" => Again<Goal>(json),
            "entries" => Again<GoalEntry>(json),
            "reminders" => Again<GoalReminder>(json),
            "reviews" => Again<GoalReviewRecord>(json),
            _ => throw new ArgumentException(kind),
        };
    }

    private static string Again<T>(string json)
    {
        (List<T> known, List<GoalNewerItem> newer) = GoalNewerJson.ReadList<T>(json, Options);
        return GoalNewerJson.WriteList(known, newer, Options);
    }

    /// <summary>Known-only lists made by the C# records themselves (their text is canonical).</summary>
    public static IReadOnlyList<(string Name, string Kind, string Json)> Canonical()
    {
        string Canon<T>(string json) => GoalNewerJson.WriteList(GoalNewerJson.ReadList<T>(json, Options).Known, [], Options);
        return
        [
            ("areas", "areas", Canon<GoalArea>("[" + KnownArea() + "," + KnownArea(DeadArea).Replace("\"editedAt\"", "\"deletedAt\":\"2026-11-11T09:00:00-05:00\",\"editedAt\"") + "]")),
            ("goals", "goals", Canon<Goal>("[" + KnownGoal(Goal1) + "," + KnownGoal(Goal2, kind: "\"Habit\"") + "]")),
            ("entries", "entries", Canon<GoalEntry>("[" + KnownEntry() + "]")),
            ("reminders", "reminders", Canon<GoalReminder>("[" + KnownReminder() + "]")),
            ("reviews", "reviews", Canon<GoalReviewRecord>("[" + KnownReview() + "]")),
        ];
    }

    // ---------------------------------------------------------------- fixture files

    // What a screen or rule builds again: the same items without their unknown fields (or newer items).

    private static string Kept<T>(string before, string after, Func<IReadOnlyList<T>, IReadOnlyList<T>, IReadOnlyList<T>> keep)
    {
        (List<T> oldKnown, List<GoalNewerItem> oldNewer) = GoalNewerJson.ReadList<T>(before, Options);
        (List<T> nowKnown, List<GoalNewerItem> nowNewer) = GoalNewerJson.ReadList<T>(after, Options);
        return GoalNewerJson.WriteList(keep(oldKnown, nowKnown), GoalUnknowns.KeepNewer(oldNewer, nowNewer), Options);
    }

}
