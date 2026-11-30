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
/// A new task through the task actions (add box, jot) and its default time limit.
/// </summary>
internal static class TaskAddChecks
{
    public static void Run()
    {
        AddBoxAndJot();
        DefaultTimeLimit();
    }

    // Recovered checks, from "M5 task 1 (add box / jot): a new task through the task actions".
    private static void AddBoxAndJot()
    {
        var la = XLists();
        var addAt = now.AddMinutes(5);
        var ra = TaskActions.Add(la, G(7001), "  Fix tray icon  ", TaskBin.Sort, xLabWork, ["home", "Home", "ui"], "a note", null, addAt, self);
        var m5t = XLive(ra.Lists, G(7001));
        Check("m5/add: a typed task lands at the end of To sort, trimmed, with its label, tags and note",
            ra.Changed && m5t is not null && m5t.Bin == TaskBin.Sort && m5t.Title == "Fix tray icon" && m5t.LabelId == xLabWork
            && m5t.Tags!.Count == 2 && m5t.Note == "a note" && m5t.Position > XLive(la, G(2))!.Position && m5t.CreatedAt == addAt && m5t.TouchedAt == addAt);
        Check("m5/add: the toast names the bin", ra.Toast == "Added “Fix tray icon” to To sort", ra.Toast);
        Check("m5/add: the new task is stamped as this device's edit", ra.Lists.Tasks.First(i => i.Id == G(7001)).Stamps == TaskFieldStamps.AllAt(new TaskFieldStamp(addAt, self)));
        Check("m5/add: normalizing gives it the next number", XLive(XNorm(ra.Lists, addAt), G(7001))?.Number?.Value == 16,
            XLive(XNorm(ra.Lists, addAt), G(7001))?.Number?.Value.ToString() ?? "none");
        var unknownLabel = TaskActions.Add(la, G(7002), "Other", TaskBin.Later, G(9999), null, null, null, addAt, self);
        Check("m5/add: an unknown label is left off; Later works", unknownLabel.Changed && XLive(unknownLabel.Lists, G(7002)) is { Bin: TaskBin.Later, LabelId: null });
        Check("m5/add: Queued and Next are taken", TaskActions.Add(la, G(7003), "Q", TaskBin.Queued, null, null, null, null, addAt, self).Changed
            && TaskActions.Add(la, G(7004), "N", TaskBin.Next, null, null, null, null, addAt, self).Changed);
        Check("m5/add: This session is refused (it goes through the cap)", !TaskActions.Add(la, G(7005), "S", TaskBin.Session, null, null, null, null, addAt, self).Changed);
        Check("m5/add: Finished today, a blank title and a taken id are refused",
            !TaskActions.Add(la, G(7006), "D", TaskBin.Done, null, null, null, null, addAt, self).Changed
            && !TaskActions.Add(la, G(7007), "   ", TaskBin.Sort, null, null, null, null, addAt, self).Changed
            && !TaskActions.Add(la, G(1), "Dup", TaskBin.Sort, null, null, null, null, addAt, self).Changed);
        var undone = XNorm(TaskUndoRules.Restore(ra.Lists, TaskUndoRules.Capture(la, ra.Affected, TaskActionKind.Add, ra.Toast, ra.Lists, addAt), self, addAt.AddMinutes(1)), addAt.AddMinutes(1));
        Check("m5/add: undo takes the new task away again", XLive(undone, G(7001)) is null && XLive(undone, G(1)) is not null);
        var withOrigin = TaskActions.Add(la, G(7008), "Jotted", TaskBin.Sort, null, null, null, "  Come back to ", addAt, self);
        Check("m5/add: an origin is kept trimmed; blank is none", XLive(withOrigin.Lists, G(7008))?.Origin == "Come back to" && m5t!.Origin is null);
        var learned = TaskProjectMarkers.Find("⟦AI⟧ Wire the add box", [], [new ProjectMarkerPattern("⟦", "⟧")]);
        Check("m5/markers: a taught marker style is found with its tag", learned is { Raw: "AI", Tag: "AI" } && learned.Rest.StartsWith("Wire"), learned?.Raw ?? "none");
    }

    // Recovered checks, from "M7 task 1: Settings › Tasks › Default time limit (a new task's time limit through TaskActions.Add)".
    private static void DefaultTimeLimit()
    {
        Guid m7Self = Guid.Parse("aaaaaaaa-0000-0000-0000-0000000007a1");
        DateTimeOffset m7Now = new(2026, 11, 11, 18, 0, 0, TimeSpan.Zero);
        Guid m7a = Guid.Parse("cccccccc-0000-0000-0000-0000000007a1"), m7b = Guid.Parse("cccccccc-0000-0000-0000-0000000007a2"),
            m7c = Guid.Parse("cccccccc-0000-0000-0000-0000000007a3"), m7d = Guid.Parse("cccccccc-0000-0000-0000-0000000007a4");
        var m7Lists = TaskActions.Add(TaskLists.Empty, m7a, "with 25", TaskBin.Sort, null, null, null, null, m7Now, m7Self, 25).Lists;
        m7Lists = TaskActions.Add(m7Lists, m7b, "none", TaskBin.Sort, null, null, null, null, m7Now, m7Self).Lists;
        m7Lists = TaskActions.Add(m7Lists, m7c, "zero", TaskBin.Sort, null, null, null, null, m7Now, m7Self, 0).Lists;
        m7Lists = TaskActions.Add(m7Lists, m7d, "huge", TaskBin.Sort, null, null, null, null, m7Now, m7Self, 100000).Lists;
        int? M7(Guid id) => m7Lists.Tasks.First(item => item.Id == id).Task.EstimateMinutes;
        Check("m7t1/add: a time limit given to the add is kept", M7(m7a) == 25);
        Check("m7t1/add: no time limit, or 0, gives none", M7(m7b) is null && M7(m7c) is null);
        Check("m7t1/add: a time limit is held to a day", M7(m7d) == SessionChecklist.MaxEstimateMinutes);
    }
}
