using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// GS5a parity fixtures, area "gs5a": the task goal link (ADR 76 amended) as JSON for the phone's Kotlin twin (GS5b).
/// field-merge = TaskFieldMerge.Merge of the goal part (the same input / expected shape as r71/field-merge, each scenario forward, swapped
/// and again); task-json = a task with a goal link read and written again (text byte for byte: key "goalId" on the task, "goal" in its stamps,
/// both left out when none). The expected values of the merge are stated by hand in TaskGoalLinkChecks.cs; this file only writes what the C# code gives.
/// </summary>
internal static class TaskGoalLinkCases
{
    private const string Area = "gs5a";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static readonly Guid Pc = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
    public static readonly Guid Phone = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");
    public static readonly Guid Tablet = Guid.Parse("cccccccc-0000-0000-0000-00000000000c");
    public static readonly Guid Task1 = Guid.Parse("11111111-0000-0000-0000-000000000001");
    public static readonly Guid Task2 = Guid.Parse("11111111-0000-0000-0000-000000000002");
    public static readonly Guid GoalA = Guid.Parse("66666666-0000-0000-0000-00000000000a");
    public static readonly Guid GoalB = Guid.Parse("66666666-0000-0000-0000-00000000000b");

    public static readonly DateTimeOffset Now = T("2026-11-12T12:00:00-05:00");

    public static DateTimeOffset T(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);

    public static string S<TValue>(TValue value) => JsonSerializer.Serialize(value, SyncJson.Options);

    private static JsonNode? N<TValue>(TValue value) => JsonNode.Parse(S(value));

    public static TaskItem Plain(Guid id, string title = "Report")
    {
        DateTimeOffset at = T("2026-11-10T08:00:00-05:00");
        return new TaskItem(id, title, TaskBin.Queued, 1, at, at, at);
    }

    public static TaskFieldStamps Created => TaskFieldStamps.AllAt(new TaskFieldStamp(T("2026-11-10T08:00:00-05:00"), Pc));

    /// <summary>The task as it was created (no goal), then one goal edit by <paramref name="by"/> at <paramref name="at"/>.</summary>
    public static SyncTaskItem Linked(Guid? goal, string at, Guid by, SyncTaskItem? from = null)
    {
        SyncTaskItem start = from ?? new SyncTaskItem(Plain(Task1), Created);
        return TaskEdits.Edit(start, TaskField.Goal, start.Task with { GoalId = goal }, T(at), by);
    }

    /// <summary>What an older device that does not know the field sends: the task and every OTHER field stamped, no goal, no goal stamp.</summary>
    public static SyncTaskItem WithoutGoalField(SyncTaskItem item, string editedAt, Guid by)
    {
        SyncTaskItem edited = TaskEdits.Edit(item, TaskField.Title, item.Task with { Title = item.Task.Title + " (older device)" }, T(editedAt), by);
        return edited with { Task = edited.Task with { GoalId = null }, Stamps = edited.Stamps with { Goal = null } };
    }

    public static IReadOnlyList<(string Name, List<SyncTaskItem> First, List<SyncTaskItem> Second, DateTimeOffset Now)> MergeScenarios()
    {
        var scenarios = new List<(string, List<SyncTaskItem>, List<SyncTaskItem>, DateTimeOffset)>();
        void Add(string name, SyncTaskItem first, SyncTaskItem second, DateTimeOffset? now = null) => scenarios.Add((name, [first], [second], now ?? Now));

        SyncTaskItem plain = new(Plain(Task1), Created);
        SyncTaskItem onA = Linked(GoalA, "2026-11-11T09:00:00-05:00", Pc);
        Add("set against nothing: the set wins", plain, onA);
        Add("set on one device, a label on the other: both survive", onA,
            TaskEdits.Edit(plain, TaskField.Label, plain.Task with { LabelId = TaskLabel.IdFor("Work") }, T("2026-11-11T09:05:00-05:00"), Phone));
        Add("changed to another goal later: the later one wins", onA, Linked(GoalB, "2026-11-11T09:30:00-05:00", Phone, onA));
        Add("changed on two devices at once: the newer stamp wins", Linked(GoalB, "2026-11-11T09:10:00-05:00", Pc, onA), Linked(GoalA, "2026-11-11T09:20:00-05:00", Phone, plain));
        Add("cleared later than set: the clear wins", onA, Linked(null, "2026-11-11T10:00:00-05:00", Phone, onA));
        Add("set later than cleared: the set wins", Linked(null, "2026-11-11T09:30:00-05:00", Pc, onA), Linked(GoalB, "2026-11-11T10:00:00-05:00", Phone, onA));
        Add("the same time: the later device id wins", Linked(GoalA, "2026-11-11T09:00:00-05:00", Pc), Linked(GoalB, "2026-11-11T09:00:00-05:00", Phone));
        Add("the same time and device: the later value wins (a goal against none)", Linked(GoalA, "2026-11-11T09:00:00-05:00", Pc),
            new SyncTaskItem(Plain(Task1), Created with { Goal = new TaskFieldStamp(T("2026-11-11T09:00:00-05:00"), Pc) }));
        Add("an older device that does not know the field never clears it", onA, WithoutGoalField(plain, "2026-11-11T12:00:00-05:00", Phone));
        Add("an older device's newer edit of everything else leaves the link and its stamp", onA, WithoutGoalField(onA, "2026-11-11T12:30:00-05:00", Phone));
        Add("a stamp far in the future counts as two minutes ahead", Linked(GoalA, "2027-11-11T09:00:00-05:00", Pc), Linked(null, "2026-11-12T12:01:00-05:00", Phone, onA));
        // N1 (review): neither copy stamped the goal but the values differ (a task built whole with a link, no stamp): the later-made copy's value
        // wins by its creation time and the picked stamp is kept, so merging the result again with either copy changes nothing.
        SyncTaskItem earlyB = new(Plain(Task1) with { GoalId = GoalB }, Created);
        TaskItem lateTask = Plain(Task1) with { GoalId = GoalA, CreatedAt = T("2026-11-10T09:00:00-05:00"), EditedAt = T("2026-11-10T09:00:00-05:00"), TouchedAt = T("2026-11-10T09:00:00-05:00") };
        Add("neither copy stamped the goal and the values differ: the later-made copy wins and the result still merges to itself", earlyB, new SyncTaskItem(lateTask, Created));
        Add("a tombstone older than the link: the linked task is back", onA, plain.Deleted(T("2026-11-11T08:00:00-05:00")));
        Add("a tombstone newer than the link: the task is gone", onA, plain.Deleted(T("2026-11-11T11:00:00-05:00")));
        return scenarios;
    }

}
