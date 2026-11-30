using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.Checks.Goals;

/// <summary>
/// The five goal parts exactly as a sync file carries them (same names, same lenient forward-compatible converter), for the GS1a
/// fixtures: inputs and expected results are this JSON object, so the Kotlin side reads them as its SyncFileJson would.
/// </summary>
internal sealed record GoalSyncPartsJson(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] [property: JsonConverter(typeof(SyncGoalListConverter<Goal>))] IReadOnlyList<Goal>? Goals = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] [property: JsonConverter(typeof(SyncGoalListConverter<GoalArea>))] IReadOnlyList<GoalArea>? GoalAreas = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] [property: JsonConverter(typeof(SyncGoalEntryListConverter))] IReadOnlyList<GoalEntry>? GoalEntries = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] [property: JsonConverter(typeof(SyncGoalListConverter<GoalReminder>))] IReadOnlyList<GoalReminder>? GoalReminders = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] [property: JsonConverter(typeof(SyncGoalListConverter<GoalReviewRecord>))] IReadOnlyList<GoalReviewRecord>? GoalReviews = null)
{
    public static string Text(GoalSyncLists lists)
    {
        return JsonSerializer.Serialize(new GoalSyncPartsJson(lists.Goals, lists.Areas, lists.Entries, lists.Reminders, lists.Reviews), SyncJson.Options);
    }

    public static JsonNode Node(GoalSyncLists lists)
    {
        return JsonNode.Parse(Text(lists))!;
    }

    public static GoalSyncLists Read(string json)
    {
        GoalSyncPartsJson parts = JsonSerializer.Deserialize<GoalSyncPartsJson>(json, SyncJson.Options)!;
        return new GoalSyncLists(parts.GoalAreas ?? [], parts.Goals ?? [], parts.GoalEntries ?? [], parts.GoalReminders ?? [], parts.GoalReviews ?? []);
    }
}
