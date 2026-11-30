using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// One migrated task (L1) edited on two devices: the field merge checks and the conflict dialog checks both use these copies.
/// </summary>
internal static class TaskConflictItems
{
    public static readonly SyncTaskItem baseItem = m.Tasks.Single(i => i.Id == G(20));
    public static readonly SyncTaskItem x0 = baseItem; // title "L1 due"
    public static readonly SyncTaskItem a1 = TaskEdits.Edit(x0, TaskField.Title, x0.Task with { Title = "y" }, now.AddMinutes(1), self);
    public static readonly SyncTaskItem bDiv = TaskEdits.Edit(x0, TaskField.Title, x0.Task with { Title = "w" }, now.AddMinutes(2), phone);
    public static readonly SyncTaskItem div1 = TaskFieldMerge.MergeItem(a1, bDiv), div2 = TaskFieldMerge.MergeItem(bDiv, a1);
    public static readonly SyncTaskItem nA = TaskEdits.Edit(x0, TaskField.Note, x0.Task with { Note = "note A" }, now.AddMinutes(1), self);
    public static readonly SyncTaskItem nB = TaskEdits.Edit(x0, TaskField.Note, x0.Task with { Note = null }, now.AddMinutes(2), phone);
    public static readonly SyncTaskItem nDiv = TaskFieldMerge.MergeItem(nA, nB);
}
