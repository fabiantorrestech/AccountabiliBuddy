using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;
using static AccountabiliBuddy.Checks.Tasks.TaskActionFixtures;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// Bulk task actions.
/// </summary>
internal static class TaskBulkChecks
{
    public static void Run()
    {
        Bulk();
    }

    // Recovered checks, from "bulk".
    private static void Bulk()
    {
        var b0 = XLists();
        var bm = TaskActions.Move(b0, [G(3), G(1), G(2)], TaskBin.Later, now, self);
        var bl = XNorm(bm.Lists, now);
        Check("bulk/move: N tasks go to the end of the bin in the order given, each keeping id and number",
            string.Join(",", bl.Tasks.Where(i => i.Task.IsLive && i.Task.Bin == TaskBin.Later).Select(i => i.Task).OrderBy(t => t.Position).Select(t => int.Parse(t.Id.ToString("D")[^12..]))) == "4,3,1,2"
            && XLive(bl, G(1))!.Number!.Value == 10 && bm.Toast == "3 tasks → Later");
        Check("bulk/move: moving to where they already are does nothing", !TaskActions.Move(b0, [G(4)], TaskBin.Later, now, self).Changed);
        var bt = TaskActions.ToggleTag(b0, [G(1), G(2)], "a", now, self, null);
        Check("bulk/tags: a tag on some goes on all; on all, comes off all", XLive(bt.Lists, G(1))!.Tags!.SequenceEqual(["a"]) && bt.Toast == "Tagged #a"
            && XLive(TaskActions.ToggleTag(bt.Lists, [G(1), G(2)], "a", now, self, null).Lists, G(1))!.Tags is null && TaskActions.ToggleTag(bt.Lists, [G(1), G(2)], "a", now, self, null).Toast == "Untagged #a");
        var btl = TaskActions.SetTimeLimit(b0, [G(1), G(3)], 25, now, self);
        Check("bulk/time limit: set on N, removed with none", XLive(btl.Lists, G(3))!.EstimateMinutes == 25 && btl.Toast == "Time limit 25 min" && XLive(TaskActions.SetTimeLimit(btl.Lists, [G(1), G(3)], null, now, self).Lists, G(1))!.EstimateMinutes is null
            && TaskActions.SetTimeLimit(btl.Lists, [G(1), G(3)], null, now, self).Toast == "Time limit removed");
        Check("bulk/label: an unknown label does nothing; No label removes it", !TaskActions.SetLabel(b0, [G(1)], G(777), now, self, null).Changed && XLive(TaskActions.SetLabel(b0, [G(2)], null, now, self, null).Lists, G(2))!.LabelId is null
            && TaskActions.SetLabel(b0, [G(2)], null, now, self, null).Toast == "Label removed");
        var bd = TaskActions.Delete(b0, [G(1), G(2), G(3)], now, self);
        var bdn = XNorm(bd.Lists, now);
        Check("bulk/delete: N tasks deleted with N entries and the count in the toast", bd.Toast == "Deleted 3 tasks" && bdn.Log.Count(i => i.Entry.IsLive && i.Entry.Kind == TaskHistoryKind.Deleted) == 3 && TaskHistoryRules.List(bdn, now).Removed.Count == 3);
        var br = TaskActions.RenameEach(b0, new Dictionary<Guid, string> { [G(1)] = "  New alpha ", [G(2)] = "   ", [G(3)] = "Gamma task", [G(4)] = "New delta", [G(99)] = "Nobody" }, now, self);
        Check("bulk/rename one by one: only real new names apply, together; blank, unchanged and unknown are skipped", br.Affected.Count == 2 && br.Toast == "Renamed 2 tasks" && XLive(br.Lists, G(1))!.Title == "New alpha"
            && XLive(br.Lists, G(2))!.Title == "Beta task" && XLive(br.Lists, G(4))!.Title == "New delta");
        var bh = TaskActions.ToggleHighlight(b0, [G(1), G(2)], now, self);
        Check("bulk/highlight: when not all are highlighted all get it, when all are it comes off", XLive(bh.Lists, G(1))!.Highlight && bh.Toast == "Highlighted" && !XLive(TaskActions.ToggleHighlight(bh.Lists, [G(1), G(2)], now, self).Lists, G(1))!.Highlight);
        Check("bulk/edits are field-level: a label set here and a title renamed on another device both survive the merge",
            TaskFieldMerge.Merge(TaskActions.SetLabel(b0, [G(1)], xLabHome, now, self, null).Lists.Tasks, TaskActions.Rename(b0, G(1), "Other title", now, otherPc).Lists.Tasks, now, self).First(i => i.Id == G(1)).Task is { Title: "Other title", LabelId: var lh } && lh == xLabHome);
        Check("toasts: moved, finished, deleted use the short title", TaskToasts.Short(new string('x', 40)) == new string('x', 28) + "…" && TaskToasts.Moved([b0.Tasks[0].Task], TaskBin.Done) == "“Alpha task” → Finished today");
    }
}
