using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;
using static AccountabiliBuddy.Checks.Tasks.TaskConflictItems;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// The task field merge: field by field, symmetric (also over random edits), and title / note conflicts.
/// </summary>
internal static class TaskFieldMergeChecks
{
    public static void Run()
    {
        MergeSymmetry();
        TitleAndNoteConflicts();
    }

    // Recovered checks, from "3. Merge symmetry and field-level".
    private static void MergeSymmetry()
    {
        SyncTaskItem onA = TaskEdits.Edit(baseItem, TaskField.Title, baseItem.Task with { Title = "L1 renamed on A" }, now.AddMinutes(1), self);
        onA = TaskEdits.Edit(onA, TaskField.Highlight, onA.Task with { Highlight = true }, now.AddMinutes(1), self);
        SyncTaskItem onB = TaskEdits.Edit(baseItem, TaskField.Note, baseItem.Task with { Note = "note from B" }, now.AddMinutes(2), phone);
        onB = TaskEdits.Edit(onB, TaskField.Reminders, onB.Task with { Reminders = [new TaskReminder(G(700), TaskReminder.OneHourBefore)] }, now.AddMinutes(2), phone);
        SyncTaskItem ab = TaskFieldMerge.MergeItem(onA, onB), ba = TaskFieldMerge.MergeItem(onB, onA);
        Check("merge: field-level (title+highlight from A, note+reminders from B)", ab.Task.Title == "L1 renamed on A" && ab.Task.Highlight && ab.Task.Note == "note from B"
            && ab.Task.Reminders!.Count == 1 && ab.Task.Conflicts is null);
        Check("merge: symmetric item merge", J(ab) == J(ba));
        var listA = m.Tasks.Select(i => i.Id == G(20) ? onA : i).ToList();
        var listB = m.Tasks.Select(i => i.Id == G(20) ? onB : i).Append(new SyncTaskItem(new TaskItem(G(99), "new on B", TaskBin.Sort, 9, now, now, now), TaskFieldStamps.None)).ToList();
        Check("merge: symmetric list merge", J(TaskFieldMerge.Merge(listA, listB, now.AddMinutes(3))) == J(TaskFieldMerge.Merge(listB, listA, now.AddMinutes(3))));
        // Randomised symmetry.
        var rng = new Random(7);
        bool allSymmetric = true;
        for (int round = 0; round < 300; round++)
        {
            SyncTaskItem x = baseItem, y = baseItem;
            foreach (var (dev, which) in new[] { (self, 0), (phone, 1) })
            {
                for (int e = 0; e < rng.Next(1, 4); e++)
                {
                    SyncTaskItem cur = which == 0 ? x : y;
                    DateTimeOffset at = now.AddSeconds(rng.Next(0, 5));
                    SyncTaskItem next = rng.Next(5) switch
                    {
                        0 => TaskEdits.Edit(cur, TaskField.Title, cur.Task with { Title = "t" + rng.Next(3) }, at, dev),
                        1 => TaskEdits.Edit(cur, TaskField.Note, cur.Task with { Note = rng.Next(2) == 0 ? null : "n" + rng.Next(3) }, at, dev),
                        2 => TaskEdits.Edit(cur, TaskField.Bin, cur.Task with { Bin = (TaskBin)rng.Next(6), Position = rng.Next(5) }, at, dev),
                        3 => TaskEdits.Edit(cur, TaskField.Highlight, cur.Task with { Highlight = !cur.Task.Highlight }, at, dev),
                        _ => TaskEdits.Edit(cur, TaskField.Tags, cur.Task with { Tags = ["k" + rng.Next(3)] }, at, dev),
                    };
                    if (which == 0) x = next; else y = next;
                }
            }

            if (J(TaskFieldMerge.MergeItem(x, y)) != J(TaskFieldMerge.MergeItem(y, x)))
            {
                allSymmetric = false;
            }
        }
        Check("merge: symmetric over 300 random edit pairs", allSymmetric);

    }

    // Recovered checks, from "4. Title/note conflicts".
    private static void TitleAndNoteConflicts()
    {
        SyncTaskItem ff = TaskFieldMerge.MergeItem(a1, x0);
        Check("conflict: fast-forward one edit", ff.Task.Title == "y" && ff.Task.Conflicts is null);
        SyncTaskItem a2 = TaskEdits.Edit(a1, TaskField.Title, a1.Task with { Title = "z" }, now.AddMinutes(2), self);
        SyncTaskItem ff2 = TaskFieldMerge.MergeItem(x0, a2);
        Check("conflict: fast-forward two edits in a row", ff2.Task.Title == "z" && ff2.Task.Conflicts is null);
        SyncTaskItem bGot = TaskFieldMerge.MergeItem(x0, a1); // B received y
        SyncTaskItem bEdit = TaskEdits.Edit(bGot, TaskField.Title, bGot.Task with { Title = "w-after-y" }, now.AddSeconds(30), phone); // B's clock behind A's
        SyncTaskItem ff3 = TaskFieldMerge.MergeItem(a1, bEdit);
        Check("conflict: a later edit made from the other's value wins even with an older clock", ff3.Task.Title == "w-after-y" && ff3.Task.Conflicts is null);
        SyncTaskItem aAgain = TaskEdits.Edit(TaskFieldMerge.MergeItem(a1, x0), TaskField.Title, a1.Task with { Title = "y2" }, now.AddMinutes(3), self);
        Check("conflict: edit, sync, edit again is no conflict", TaskFieldMerge.MergeItem(bGot, aAgain) is { Task: { Title: "y2", Conflicts: null } });
        Check("conflict: diverged title -> newer shown, other kept", div1.Task.Title == "w" && div1.Task.Conflicts is { Count: 1 }
            && div1.Task.Conflicts[0] is { Field: "title", OtherValue: "y" } && div1.Task.Conflicts[0].OtherDeviceId == self, J(div1.Task.Conflicts));
        Check("conflict: diverged result is order-independent", J(div1) == J(div2));
        Check("conflict: diverged note (one cleared) detected", nDiv.Task.Note is null && nDiv.Task.Conflicts is { Count: 1 } && nDiv.Task.Conflicts[0] is { Field: "note", OtherValue: "note A" });
        SyncTaskItem resolved = TaskEdits.Resolve(div1, div1.Task.Conflicts![0], "y", now.AddMinutes(4), self);
        Check("conflict: resolving closes it on every merge order", TaskFieldMerge.MergeItem(resolved, bDiv).Task is { Title: "y", Conflicts: null }
            && TaskFieldMerge.MergeItem(bDiv, resolved).Task is { Title: "y", Conflicts: null } && TaskFieldMerge.MergeItem(div2, resolved).Task is { Title: "y", Conflicts: null });
        SyncTaskItem stillOpen = TaskFieldMerge.MergeItem(div1, bDiv);
        Check("conflict: stays open until picked (re-merging keeps it)", stillOpen.Task.Conflicts is { Count: 1 });

    }
}
