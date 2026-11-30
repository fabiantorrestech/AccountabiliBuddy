using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// A small task list in every bin (Alpha to Zeta) with two labels, and its helpers: what the task action checks (undo, history, views, bulk, reminders...) start from.
/// </summary>
internal static class TaskActionFixtures
{
    public static readonly DateTimeOffset xNow = now;
    public static readonly Guid xLabWork = G(1001), xLabHome = G(1002);
    public static readonly List<SyncTaskLabel> xLabels = new List<SyncTaskLabel>
    {
        new(new TaskLabel(xLabWork, "Work", "#2563EB", 1, now)),
        new(new TaskLabel(xLabHome, "Home", "#16A34A", 2, now)),
    };
    public static SyncTaskItem XT(int n, string title, TaskBin bin, double pos, int number, double createdHoursAgo = 100, double touchedHoursAgo = 1, Func<TaskItem, TaskItem>? edit = null)
    {
        var task = new TaskItem(G(n), title, bin, pos, T(createdHoursAgo), T(touchedHoursAgo), T(touchedHoursAgo), Number: new TaskNumber(number));
        if (edit is not null) task = edit(task);
        return new SyncTaskItem(task, TaskFieldStamps.AllAt(new TaskFieldStamp(T(createdHoursAgo), self)));
    }
    public static TaskLists XNorm(TaskLists l, DateTimeOffset at) => TaskListRules.Normalize(l, self, self, at);
    public static TaskItem? XLive(TaskLists l, Guid id) => l.Tasks.FirstOrDefault(i => i.Id == id && i.Task.IsLive)?.Task;
    public static bool XSame(TaskItem? a, TaskItem? b) => a is not null && b is not null && a.Id == b.Id && a.Number == b.Number && a.Origin == b.Origin
        && TaskFieldValues.All.All(f => TaskFieldValues.Canonical(a, f) == TaskFieldValues.Canonical(b, f));
    public static string XList(IEnumerable<TaskItem> ts) => string.Join(",", ts.Select(t => int.Parse(t.Id.ToString("D")[^12..])));

    public static readonly List<TaskStep> xSteps = new List<TaskStep> { new(G(2001), "first step"), new(G(2002), "second step", EstimateMinutes: 5), new(G(2003), "third step") };
    public static TaskLists XLists() => new(
    [
        XT(1, "Alpha task", TaskBin.Sort, 1, 10),
        XT(2, "Beta task", TaskBin.Sort, 2, 11, edit: t => t with { Steps = xSteps, LabelId = xLabWork, Tags = ["a", "b"], EstimateMinutes = 25, Note = "private note", Highlight = true }),
        XT(3, "Gamma task", TaskBin.Next, 1, 12),
        XT(4, "Delta task", TaskBin.Later, 1, 13, edit: t => t with { DueOn = new DateOnly(2026, 11, 14) }),
        XT(5, "Epsilon", TaskBin.Queued, 1, 14, edit: t => t with { Steps = [new TaskStep(G(2005), "only step")] }),
        XT(6, "Zeta in session", TaskBin.Session, 1, 15),
    ], xLabels, TaskViewEdits.WithBuiltIns(TaskLists.Empty, now).Views, []);
}
