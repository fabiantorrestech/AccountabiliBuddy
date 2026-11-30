using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>
/// The goals' parity fixture cases (round 2 R4) for the Kotlin mirror (R4.7, android/checks), recorded in memory while the checks run (the fixture writer, P0.3, turns them into files) =
/// { "area": "goals", "name", "source", "cases": [ { "name", "input", "expected" } ] }. Inputs use the synced shape only
/// (plan §3b 5): sessions as the sealed sync file's `sessions` (one array per device), goals and entries as their JSON
/// (camelCase, enums by name, dates yyyy-MM-dd, times HH:mm:ss), a fixed zone offset.
/// </summary>
internal static class GoalFixtures
{
    private static readonly Dictionary<string, (string Source, JsonArray Cases)> Files = new();

    public static JsonNode? Json<T>(T value) => JsonSerializer.SerializeToNode(value, SyncJson.Options);

    public static void Add(string file, string source, string name, JsonObject input, JsonNode? expected)
    {
        if (!Files.TryGetValue(file, out (string Source, JsonArray Cases) entry))
        {
            entry = (source, new JsonArray());
            Files[file] = entry;
        }

        entry.Cases.Add(new JsonObject { ["name"] = name, ["input"] = input, ["expected"] = expected });
    }

    /// <summary>The world as the Kotlin side reads it.</summary>
    public static JsonObject Input(Goal goal, IReadOnlyList<IReadOnlyList<SyncSession>> devices, IReadOnlyList<GoalEntry>? entries, DateOnly today,
        GoalWeekStart weekStart = GoalWeekStart.Sunday, bool tags = true, DateTimeOffset? now = null)
    {
        var deviceArray = new JsonArray();
        foreach (IReadOnlyList<SyncSession> device in devices)
        {
            deviceArray.Add(Json(device));
        }

        return new JsonObject
        {
            ["zoneOffsetMinutes"] = GoalsWorld.ZoneOffsetMinutes,
            ["now"] = Json(now ?? GoalsWorld.Now),
            ["today"] = Json(today),
            ["weekStart"] = Json(weekStart),
            ["tagsAvailable"] = tags,
            ["goal"] = Json(goal),
            ["entries"] = Json(entries ?? []),
            ["devices"] = deviceArray,
        };
    }

    /// <summary>Everything the Core computes for a goal on a day: the Kotlin mirror must give the same.</summary>
    public static JsonObject Snapshot(Goal goal, GoalSourceData data, DateOnly today, GoalWeekStart weekStart, DateOnly from)
    {
        IReadOnlyList<GoalDayState> days = GoalCounting.Days(goal, data, from, today, today);
        var dayArray = new JsonArray();
        foreach (GoalDayState state in days)
        {
            dayArray.Add(new JsonObject
            {
                ["day"] = Json(state.Day),
                ["value"] = state.Value,
                ["minutes"] = state.Minutes,
                ["hasValue"] = state.HasValue,
                ["hit"] = state.Hit,
                ["status"] = Json(state.Status),
                ["short"] = state.Short,
                ["sources"] = Json(state.Sources),
                ["byHand"] = state.ByHand,
                ["backFilled"] = state.BackFilled,
                ["heat"] = GoalHeat.Step(goal, state),
            });
        }

        GoalPeriodSpan span = GoalStatus.ThisPeriodSpan(goal, today, weekStart, data.Zone);
        GoalPeriodResult period = GoalStatus.Period(goal, data, span, today);
        GoalAge age = GoalAge.For(goal, today, data.Zone);
        return new JsonObject
        {
            ["days"] = dayArray,
            ["status"] = Json(GoalStatus.ThisPeriod(goal, data, today, weekStart)),
            ["thisPeriod"] = new JsonObject
            {
                ["start"] = Json(span.Start), ["end"] = Json(span.End), ["required"] = period.Required, ["progress"] = period.Progress,
                ["met"] = period.Met, ["skipped"] = period.Skipped, ["aliveDays"] = period.AliveDays,
            },
            ["streak"] = GoalStreak.Count(goal, data, today, weekStart),
            ["strip"] = Json(GoalStrip14.For(goal, data, today)),
            ["age"] = Json(age),
            ["target"] = Json(GoalStatus.Target(goal, data, today)),
            ["whatItTakes"] = Json(GoalWhatItTakes.For(goal, data, today)),
            ["review"] = Json(GoalReviewSuggestion.For(goal, data, today, weekStart)),
        };
    }

    /// <summary>Every recorded file name with its cases (what the fixture writer will write).</summary>
    public static IReadOnlyDictionary<string, (string Source, JsonArray Cases)> Recorded => Files;

    private static readonly Dictionary<(string Area, string Name), (string Source, JsonArray Cases)> OwnFiles = new();

    /// <summary>A whole fixture file in an area of its own (the gs5a counting and links files): recorded, not written.</summary>
    public static void AddFile(string area, string name, string source, JsonArray cases) => OwnFiles[(area, name)] = (source, cases);

    /// <summary>The files recorded with <see cref="AddFile"/>.</summary>
    public static IReadOnlyDictionary<(string Area, string Name), (string Source, JsonArray Cases)> RecordedFiles => OwnFiles;

    public static int CaseCount => Files.Values.Sum(file => file.Cases.Count);
}
