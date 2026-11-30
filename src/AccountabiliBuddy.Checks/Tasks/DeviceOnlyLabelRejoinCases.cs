using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// LB1a review-fix parity fixtures, area "lb1" (ADR 89): merge-lists = TaskListRules.MergeLists (a device's own label and tag scope rejoin
/// after a newer list left them out); converge = three devices passing lists around in several orders; keep-hidden = TaskScopes.KeepHidden
/// (every writer of a task's tags or label); restore = TaskListRules.RestoredIncoming (a backup taken in as a restore). Times are minutes after
/// the fixed now.
/// </summary>
internal static class DeviceOnlyLabelRejoinCases
{
    private const string Area = "lb1";
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private static Guid A => DeviceOnlyLabelCases.DevA;
    private static Guid B => DeviceOnlyLabelCases.DevB;
    private static Guid C => DeviceOnlyLabelCases.DevC;

    private static DateTimeOffset T(int minutes) => DeviceOnlyLabelCases.T(minutes);

    private static string G(Guid id) => id.ToString("D");

    private static JsonNode? N<TValue>(TValue value) => DeviceOnlyLabelCases.N(value);

    public static SyncTaskLabel Only(int stamp, Guid by, params Guid[] devices) =>
        new(DeviceOnlyLabelCases.Work() with { OnlyOn = devices, OnlyOnStamp = DeviceOnlyLabelCases.St(stamp, by) });

    public static SyncTaskLabel Shared(int stamp, Guid by) => new(DeviceOnlyLabelCases.Work() with { OnlyOn = null, OnlyOnStamp = DeviceOnlyLabelCases.St(stamp, by) });

    // ---------------------------------------------------------------- a device never loses sight of its own label

    public sealed record RejoinCase(string Name, SyncTaskLabel[] HeldLabels, SyncTaskLabel[] IncomingLabels, SyncTagScope[] HeldScopes, SyncTagScope[] IncomingScopes, Guid Self, int At);

    public static readonly RejoinCase[] Rejoins =
    [
        new("a device's own label loses to a newer list without it: rejoined, just after the winning stamp", [Only(-100, A, A)], [Only(-90, B, B)], [], [], A, 0),
        new("the device in the winning list changes nothing", [Only(-90, B, B)], [Only(-100, A, A)], [], [], B, 0),
        new("the device that already is in the merged list changes nothing", [Only(-100, A, A)], [Only(-90, B, A, B)], [], [], A, 0),
        new("a make-shared stamped after the list is shared: no rejoin", [Only(-100, A, A)], [Shared(-50, B)], [], [], A, 0),
        new("a label this device never had a list for: no rejoin", [new SyncTaskLabel(DeviceOnlyLabelCases.Work())], [Only(-90, B, B)], [], [], A, 0),
        new("a tombstone: no rejoin", [Only(-100, A, A)], [new SyncTaskLabel(DeviceOnlyLabelCases.Work().Deleted(T(-50)))], [], [], A, 0),
        new("one of several: the merged list gets this device back", [Only(-100, A, A, B)], [Only(-50, C, C)], [], [], A, 0),
        new("a device with no id: no rejoin", [Only(-100, A, A)], [Only(-90, B, B)], [], [], Guid.Empty, 0),
        new("the tag scope: a device's own scope loses to a newer list without it: rejoined, edited just after", [], [], [DeviceOnlyLabelCases.Scope("Work", -100, A)], [DeviceOnlyLabelCases.Scope("Work", -90, B)], A, 0),
        new("the tag scope: the device in the winning list changes nothing", [], [], [DeviceOnlyLabelCases.Scope("Work", -90, B)], [DeviceOnlyLabelCases.Scope("Work", -100, A)], B, 0),
        new("the tag scope: a tombstone newer than the edit: no rejoin", [], [], [DeviceOnlyLabelCases.Scope("Work", -100, A)], [DeviceOnlyLabelCases.Scope("Work", -100, A).Deleted(T(-50))], A, 0),
        new("the tag scope: no scope held here: no rejoin", [], [], [], [DeviceOnlyLabelCases.Scope("Work", -90, B)], A, 0),
    ];

    public static TaskLists MergeResult(RejoinCase c)
    {
        var held = new TaskLists([], c.HeldLabels, [], [], null, c.HeldScopes.Length == 0 ? null : c.HeldScopes);
        var incoming = new TaskLists([], c.IncomingLabels, [], [], null, c.IncomingScopes.Length == 0 ? null : c.IncomingScopes);
        return TaskListRules.MergeLists(held, incoming, c.Self, T(c.At));
    }

    // ---------------------------------------------------------------- three devices passing lists around

    public sealed record ConvergeCase(string Name, SyncTaskLabel[] A, SyncTaskLabel[] B, SyncTaskLabel[] C, SyncTagScope[] ScopesA, SyncTagScope[] ScopesB, string[][] Steps);

    private static string[][] Rounds(params string[] pairs) => pairs.Select(pair => new[] { pair[..1], pair[1..] }).ToArray();

    // "AB" = A receives B's list as it is now. Every order ends with every pair exchanged at least twice.
    public static readonly ConvergeCase[] Converges =
    [
        new("A and B made Work device-only offline; C has none: A hears B first", [Only(-100, A, A)], [Only(-90, B, B)], [], [DeviceOnlyLabelCases.Scope("Work", -100, A)], [DeviceOnlyLabelCases.Scope("Work", -90, B)],
            Rounds("AB", "BA", "CA", "CB", "AB", "BA", "CA", "CB", "AC", "BC")),
        new("B hears A first", [Only(-100, A, A)], [Only(-90, B, B)], [], [DeviceOnlyLabelCases.Scope("Work", -100, A)], [DeviceOnlyLabelCases.Scope("Work", -90, B)],
            Rounds("BA", "AB", "CB", "CA", "BA", "AB", "CB", "CA", "AC", "BC")),
        new("C hears the stale list before the join", [Only(-100, A, A)], [Only(-90, B, B)], [], [DeviceOnlyLabelCases.Scope("Work", -100, A)], [DeviceOnlyLabelCases.Scope("Work", -90, B)],
            Rounds("CA", "AB", "CA", "BA", "AB", "BA", "CA", "CB", "AC", "BC")),
        new("A is the newer one", [Only(-80, A, A)], [Only(-90, B, B)], [], [DeviceOnlyLabelCases.Scope("Work", -80, A)], [DeviceOnlyLabelCases.Scope("Work", -90, B)],
            Rounds("BA", "AB", "CB", "CA", "BA", "AB", "CB", "CA", "AC", "BC")),
    ];

    public static Dictionary<string, TaskLists> ConvergeResult(ConvergeCase c)
    {
        var devices = new Dictionary<string, TaskLists>
        {
            ["A"] = new([], c.A, [], [], null, c.ScopesA),
            ["B"] = new([], c.B, [], [], null, c.ScopesB),
            ["C"] = new([], c.C, [], []),
        };
        var ids = new Dictionary<string, Guid> { ["A"] = A, ["B"] = B, ["C"] = C };
        int step = 0;
        foreach (string[] pair in c.Steps)
        {
            devices[pair[0]] = TaskListRules.MergeLists(devices[pair[0]], devices[pair[1]], ids[pair[0]], T(step++));
        }

        return devices;
    }

    // ---------------------------------------------------------------- every writer keeps what the device can't see

    private static SyncTaskItem Item(int n, string title, Guid? label, params string[] tags)
    {
        DateTimeOffset at = T(-1000);
        var task = new TaskItem(Guid.Parse($"11111111-0000-0000-0000-{n:D12}"), title, TaskBin.Queued, n, at, at, at) with { LabelId = label, Tags = tags.Length == 0 ? null : tags };
        return new SyncTaskItem(task, TaskFieldStamps.None);
    }

    public sealed record KeepCase(string Name, TaskLists Before, TaskLists After, Guid Self, Guid[] Removed, int At, bool JoinNew = true);

    private static TaskLists Lists(SyncTaskItem[] tasks, SyncTaskLabel[] labels, SyncTagScope[] scopes) => new(tasks, labels, [], [], null, scopes.Length == 0 ? null : scopes);

    private static SyncTaskLabel[] Labels() => [new(DeviceOnlyLabelCases.Work()), new(DeviceOnlyLabelCases.Secret(A))];

    private static SyncTagScope[] Scopes() => [DeviceOnlyLabelCases.Scope("private", -10, A)];

    private static Guid WorkId => DeviceOnlyLabelCases.Work().Id;

    private static Guid SecretId => DeviceOnlyLabelCases.Secret().Id;

    public static readonly KeepCase[] Keeps =
    [
        new("a writer that sets no label leaves the hidden one on the task", Lists([Item(1, "a", SecretId)], Labels(), []), Lists([Item(1, "a", null)], Labels(), []), B, [], 0),
        new("a label chosen here replaces the hidden one (the user's act)", Lists([Item(1, "a", SecretId)], Labels(), []), Lists([Item(1, "a", WorkId)], Labels(), []), B, [], 0),
        new("a writer that clears the shown tags leaves the hidden ones", Lists([Item(1, "a", null, "home", "private")], Labels(), Scopes()), Lists([Item(1, "a", null)], Labels(), Scopes()), B, [], 0),
        new("a writer that edits the shown tags keeps the hidden ones", Lists([Item(1, "a", null, "home", "private")], Labels(), Scopes()), Lists([Item(1, "a", null, "new")], Labels(), Scopes()), B, [], 0),
        new("a hidden tag the user typed is theirs: kept, and this device joins its scope", Lists([Item(1, "a", null)], Labels(), Scopes()), Lists([Item(1, "a", null, "Private")], Labels(), Scopes()), B, [], 0),
        new("a hidden label the user chose is joined, never made shared", Lists([Item(1, "a", null)], Labels(), []), Lists([Item(1, "a", SecretId)], Labels(), []), B, [], 0),
        new("a hidden label the task already held is not joined", Lists([Item(1, "a", SecretId)], Labels(), []), Lists([Item(1, "a", SecretId)], Labels(), []), B, [], 0),
        new("a new task with a hidden tag typed joins it", Lists([], Labels(), Scopes()), Lists([Item(2, "b", null, "private")], Labels(), Scopes()), B, [], 0),
        new("the owning device clearing its tag removes it", Lists([Item(1, "a", SecretId, "private")], Labels(), Scopes()), Lists([Item(1, "a", null)], Labels(), Scopes()), A, [], 0),
        new("a device with no id changes nothing", Lists([Item(1, "a", SecretId)], Labels(), []), Lists([Item(1, "a", null)], Labels(), []), Guid.Empty, [], 0),
        // LB1b review (Q1090): a copied, restored or carried-over task is not "typed here": it never joins what it carries.
        new("joinNew false: a new task (a copy) with a hidden tag keeps it and does not join its scope", Lists([], Labels(), Scopes()), Lists([Item(2, "b", null, "private")], Labels(), Scopes()), B, [], 0, JoinNew: false),
        new("joinNew false: a new task (a copy) with a hidden label keeps it and does not join the label", Lists([], Labels(), []), Lists([Item(2, "b", SecretId)], Labels(), []), B, [], 0, JoinNew: false),
        new("joinNew false: a task already here that gets a hidden label typed still joins", Lists([Item(1, "a", null)], Labels(), []), Lists([Item(1, "a", SecretId)], Labels(), []), B, [], 0, JoinNew: false),
        new("joinNew false: a task already here that gets a hidden tag typed still joins", Lists([Item(1, "a", null)], Labels(), Scopes()), Lists([Item(1, "a", null, "private")], Labels(), Scopes()), B, [], 0, JoinNew: false),
        new("a removed device's label is shown, so clearing it clears it", Lists([Item(1, "a", SecretId)], Labels(), []), Lists([Item(1, "a", null)], Labels(), []), B, [A], 0),
    ];

    public static TaskLists KeepResult(KeepCase c) => TaskScopes.KeepHidden(c.Before, c.After, c.Self, c.Removed, T(c.At), c.JoinNew);

    // ---------------------------------------------------------------- a backup taken in as a restore

    public sealed record RestoreCase(string Name, TaskLists Current, TaskLists Backup, Guid? BackupDevice, Guid Self, Guid[] Removed, int At);

    public static readonly RestoreCase[] Restores =
    [
        new("a reinstalled device (a new id) sees the labels and tags it made: the backup's device is swapped for it, stamped now",
            Lists([], [], []), Lists([Item(1, "a", SecretId, "private")], [Only(-100, A, A)], Scopes()), A, B, [], 0),
        new("the same device: nothing swapped, stamps now", Lists([], [], []), Lists([Item(1, "a", SecretId, "private")], [Only(-100, A, A)], Scopes()), A, A, [], 0),
        new("an older backup (no device): nothing swapped", Lists([], [], []), Lists([Item(1, "a", SecretId)], [Only(-100, A, A)], Scopes()), null, B, [], 0),
        new("a label never stamped stays unstamped", Lists([], [], []), Lists([], [new SyncTaskLabel(DeviceOnlyLabelCases.Work())], []), A, B, [], 0),
        new("another device in a list stays", Lists([], [], []), Lists([], [Only(-100, A, A, C)], []), A, B, [], 0),
        new("a restore keeps the hidden label and tag the task holds here", Lists([Item(1, "a", SecretId, "private", "home")], Labels(), Scopes()), Lists([Item(1, "a", null, "travel")], Labels(), Scopes()), C, B, [], 0),
        new("a deleted label and scope in the backup don't come back", Lists([], [], []), Lists([], [new SyncTaskLabel(DeviceOnlyLabelCases.Work().Deleted(T(-50)))], [DeviceOnlyLabelCases.Scope("private", -10, A).Deleted(T(-5))]), A, B, [], 0),
    ];

    public static TaskLists RestoreResult(RestoreCase c) => TaskListRules.RestoredIncoming(c.Current, c.Backup, c.BackupDevice, c.Self, T(c.At), c.Removed);

    // ---------------------------------------------------------------- the default-view fallback (LB1b review, binding Med row)

    public sealed record FallbackCase(string Name, SyncTaskLabel[] Labels, SyncTagScope[] Scopes, Guid Self, Guid[] ViewLabels, string[] ViewTags, bool NoLabel, string[]? Time);

    public static readonly FallbackCase[] Fallbacks =
    [
        new("a view of only a hidden label falls back", Labels(), [], B, [SecretId], [], false, null),
        new("a view of only a hidden tag falls back", Labels(), Scopes(), B, [], ["private"], false, null),
        new("a hidden label and a shown label: no fallback", Labels(), [], B, [SecretId, WorkId], [], false, null),
        new("a hidden tag and a shown tag: no fallback", Labels(), Scopes(), B, [], ["private", "home"], false, null),
        new("a hidden label with another filter: no fallback", Labels(), [], B, [SecretId], [], false, ["le25"]),
        new("a hidden label with No label ticked: no fallback", Labels(), [], B, [SecretId], [], true, null),
        new("a view naming nothing: no fallback", Labels(), [], B, [], [], false, null),
        new("the owning device sees its own label: no fallback", Labels(), [], A, [SecretId], [], false, null),
        new("a deleted label alone (not hidden, just gone): no fallback", [new SyncTaskLabel(DeviceOnlyLabelCases.Secret(A).Deleted(T(-5)))], [], B, [SecretId], [], false, null),
    ];

    public static bool FallbackResult(FallbackCase c)
    {
        var config = TaskViewConfig.Everything with
        {
            Labels = c.ViewLabels.Length == 0 ? null : c.ViewLabels, Tags = c.ViewTags.Length == 0 ? null : c.ViewTags, NoLabel = c.NoLabel,
            Only = c.Time is null ? TaskViewFilter.None : new TaskViewFilter(Time: c.Time),
        };
        TaskLists lists = Lists([], c.Labels, c.Scopes);
        return TaskViewFallback.ShouldFallBack(config, c.Labels.Select(item => item.Label).ToList(), label => TaskScopes.LabelVisible(label, c.Self, null), tag => TaskScopes.TagVisible(tag, lists.TagScopes, c.Self, null));
    }

    // ---------------------------------------------------------------- writing

    // The lists' parts these rules touch: tasks, labels, scopes and views (History is not part of the cases).
    private static JsonNode ListsNode(TaskLists lists) => new JsonObject { ["tasks"] = N(lists.Tasks), ["labels"] = N(lists.Labels), ["scopes"] = N(lists.TagScopes ?? []), ["views"] = N(lists.Views) };

}
