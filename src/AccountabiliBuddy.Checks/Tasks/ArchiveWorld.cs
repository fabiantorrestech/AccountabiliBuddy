using System.Globalization;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>AR1-fix: the made-up worlds (two PCs, a phone, the one task list) the Archive builder is checked against; used by the Core checks and the parity fixtures.</summary>
internal static class ArchiveWorld
{
    public static readonly Guid A = Id(900);
    public static readonly Guid B = Id(901);
    public static readonly DateTimeOffset Now = T("2026-11-13T12:00:00+00:00");

    public static Guid Id(int n) => Guid.Parse($"a1a1a1a1-0000-0000-0000-{n:D12}");

    public static DateTimeOffset T(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);

    public static SessionTask Task(int n, string title, string? doneAt = null, params SessionSubtask[] steps) =>
        new(Id(n), title, doneAt is null ? null : T(doneAt), steps);

    public static SessionSubtask Step(int n, string title, string? doneAt = null) => new(Id(n), title, doneAt is null ? null : T(doneAt));

    public static SyncTaskHistoryEntry Session(string start, params SessionTask[] tasks) => new(T(start), tasks);

    public static SyncTaskHistoryEntry Outside(params SessionTask[] tasks) => new(null, tasks, true);

    public static TaskItem Item(int n, string title, string? doneAt = null) =>
        new(Id(n), title, doneAt is null ? TaskBin.Queued : TaskBin.Done, n, T("2026-11-01T09:00:00+00:00"), T("2026-11-12T09:00:00+00:00"), T("2026-11-12T09:00:00+00:00"))
        { DoneAt = doneAt is null ? null : T(doneAt) };

    public static SyncTaskItem Live(TaskItem task) => new(task, TaskFieldStamps.None);

    public static SyncTaskLogItem Entry(TaskHistoryKind kind, string when, TaskItem task) =>
        new(new TaskHistoryEntry(task.Id, kind, T(when), task, T(when)));

    public static TaskLists Lists(IEnumerable<SyncTaskItem>? tasks = null, IEnumerable<SyncTaskLogItem>? log = null) =>
        new((tasks ?? []).ToList(), [], [], (log ?? []).ToList());

    public static SyncPastSettled Settle(int n, string state, string at) => new(Id(n), state, T(at));

    public static ArchiveReceivedDevice Received(Guid device, string name, params SyncTaskHistoryEntry[] entries) => new(device, name, entries);

    public static ArchiveInput Input(
        IEnumerable<SyncTaskHistoryEntry>? own = null, IEnumerable<ArchiveReceivedDevice>? received = null, IEnumerable<SyncKeptPast>? kept = null,
        IEnumerable<SyncPastSettled>? settled = null, TaskLists? lists = null, IEnumerable<Guid>? running = null) =>
        new((own ?? []).ToList(), (received ?? []).ToList(), (kept ?? []).ToList(), (settled ?? []).ToList(), lists ?? TaskLists.Empty, Now, running?.ToHashSet());

    public static SyncKeptPast Kept(string start, SessionTask task) => new(A, "Work PC", T(start), task, T(start));

    /// <summary>A's session (two tasks, one with a done step) as B holds it.</summary>
    private static SyncTaskHistoryEntry AsSession() => Session(
        "2026-11-12T16:05:00+00:00",
        Task(1, "Write the report", "2026-11-12T16:40:00+00:00", Step(11, "Outline", "2026-11-12T16:30:00+00:00"), Step(12, "Draft", "2026-11-12T16:40:00+00:00")),
        Task(2, "Email Sam", null, Step(21, "Find the address")));

    public static List<(string Name, ArchiveInput Input)> Cases()
    {
        var cases = new List<(string, ArchiveInput)>();
        void Add(string name, ArchiveInput input) => cases.Add((name, input));

        Add("two PCs: A's session shows on B", Input(received: [Received(A, "Work PC", AsSession())]));
        Add("B ticks A's open task: done at once", Input(received: [Received(A, "Work PC", AsSession())], settled: [Settle(2, SyncPastSettled.Done, "2026-11-13T09:00:00+00:00")]));
        Add("B unticks A's done task", Input(received: [Received(A, "Work PC", AsSession())], settled: [Settle(1, SyncPastSettled.Open, "2026-11-13T09:00:00+00:00")]));
        Add("deleted on B: gone, listed in Recently deleted", Input(received: [Received(A, "Work PC", AsSession())], settled: [Settle(2, SyncPastSettled.Deleted, "2026-11-13T09:00:00+00:00")]));
        Add("moved to a list stays shown as it was", Input(received: [Received(A, "Work PC", AsSession())], settled: [Settle(2, SyncPastSettled.Moved, "2026-11-13T09:00:00+00:00")]));
        Add("a removed settle record changes nothing", Input(
            received: [Received(A, "Work PC", AsSession())],
            settled: [Settle(2, SyncPastSettled.Done, "2026-11-13T09:00:00+00:00") with { DeletedAt = T("2026-11-13T09:05:00+00:00") }]));
        Add("a later-done task deleted on A: gone here too", Input(
            own: [Outside(Task(31, "Pay the rent", "2026-11-12T10:00:00+00:00"))],
            lists: Lists(log: [Entry(TaskHistoryKind.Deleted, "2026-11-13T08:00:00+00:00", Item(31, "Pay the rent", "2026-11-12T10:00:00+00:00"))])));
        Add("a later-done task renamed on A: the list's text shows", Input(
            own: [Outside(Task(32, "Old name", "2026-11-12T10:00:00+00:00"))],
            lists: Lists(tasks: [Live(Item(32, "New name", "2026-11-12T10:00:00+00:00") with { Steps = [new TaskStep(Id(321), "A new step", T("2026-11-12T10:00:00+00:00"))] })])));
        Add("a queued task finished on the phone: in Done", Input(lists: Lists(
            tasks: [Live(Item(41, "Call the dentist", "2026-11-13T07:00:00+00:00")), Live(Item(42, "Still open"))],
            log: [Entry(TaskHistoryKind.Finished, "2026-11-12T15:00:00+00:00", Item(43, "Buy milk", "2026-11-12T15:00:00+00:00"))])));
        Add("no duplicate ids: own wins over kept, received and the list", Input(
            own: [Session("2026-11-12T09:00:00+00:00", Task(51, "Own title"))],
            received: [Received(A, "Work PC", Session("2026-11-12T09:00:00+00:00", Task(51, "Other title")))],
            kept: [Kept("2026-11-12T09:00:00+00:00", Task(51, "Kept title"))],
            lists: Lists(log: [Entry(TaskHistoryKind.Finished, "2026-11-12T10:00:00+00:00", Item(51, "List title", "2026-11-12T10:00:00+00:00"))])));
        Add("kept wins over received", Input(
            received: [Received(A, "Work PC", Session("2026-11-12T09:00:00+00:00", Task(52, "Received title")))],
            kept: [Kept("2026-11-12T09:00:00+00:00", Task(52, "Kept title"))]));
        Add("a kept task is shown, ticked and deleted here only", Input(kept: [Kept("2026-11-12T09:00:00+00:00", Task(53, "Kept from A"))], settled: [Settle(53, SyncPastSettled.Done, "2026-11-13T09:00:00+00:00")]));
        Add("two PCs hold one task: the lower device id wins", Input(received:
        [
            Received(B, "Home PC", Outside(Task(54, "Home copy", "2026-11-12T10:00:00+00:00"))),
            Received(A, "Work PC", Outside(Task(54, "Work copy", "2026-11-12T10:00:00+00:00"))),
        ]));
        Add("a local stub of another device is not shown", Input(received: [Received(A, "Work PC", Session("2026-11-12T09:00:00+00:00", Task(55, string.Empty) with { LocalTo = B }, Task(56, "Kept elsewhere") with { LocalTo = B }))]));
        Add("deleted before it was done again: still shown", Input(
            own: [Session("2026-11-12T09:00:00+00:00", Task(57, "Done again", "2026-11-13T09:00:00+00:00"))],
            lists: Lists(log: [Entry(TaskHistoryKind.Deleted, "2026-11-12T20:00:00+00:00", Item(57, "Done again"))])));
        Add("a live task that is open again has no finished entry that counts", Input(lists: Lists(
            tasks: [Live(Item(58, "Open again"))],
            log: [Entry(TaskHistoryKind.Finished, "2026-11-12T20:00:00+00:00", Item(58, "Open again", "2026-11-12T20:00:00+00:00"))])));
        Add("things age out: deleted 40 days ago, finished 100 days ago", Input(
            received: [Received(A, "Work PC", AsSession())],
            settled: [Settle(2, SyncPastSettled.Deleted, "2026-10-03T09:00:00+00:00")],
            lists: Lists(log:
            [
                Entry(TaskHistoryKind.Deleted, "2026-10-03T08:00:00+00:00", Item(61, "Deleted long ago")),
                Entry(TaskHistoryKind.Finished, "2026-08-01T08:00:00+00:00", Item(62, "Finished long ago", "2026-08-01T08:00:00+00:00")),
            ])));
        Add("deleted in the list and in the settle records: one line, the list's", Input(
            received: [Received(A, "Work PC", AsSession())],
            settled: [Settle(2, SyncPastSettled.Deleted, "2026-11-13T09:00:00+00:00")],
            lists: Lists(log: [Entry(TaskHistoryKind.Deleted, "2026-11-13T08:00:00+00:00", Item(2, "Email Sam"))])));
        Add("own session left open and done, newest first, with the category", Input(own:
        [
            Session("2026-11-12T09:00:00+00:00", Task(71, "Plan the week", "2026-11-12T09:30:00+00:00") with { Category = "Work", CategoryColor = "#2F6BEA" }, Task(72, "Tidy the desk")),
            Outside(Task(73, "Water the plants", "2026-11-13T08:00:00+00:00")),
        ]));
        Add("a draft is not history", Input(own: [new SyncTaskHistoryEntry(null, [Task(74, "A draft task")])]));
        Add("a step tick of an own task stays after an older settle record", Input(
            own: [Session("2026-11-12T09:00:00+00:00", Task(81, "Own task", null, Step(811, "Ticked step", "2026-11-12T09:20:00+00:00"), Step(812, "Open step")))],
            settled: [Settle(81, SyncPastSettled.Open, "2026-11-12T10:00:00+00:00")]));
        Add("an own task done in the copy: a settle Done changes nothing", Input(
            own: [Session("2026-11-12T09:00:00+00:00", Task(82, "Own done", "2026-11-12T09:30:00+00:00", Step(821, "Open step")))],
            settled: [Settle(82, SyncPastSettled.Done, "2026-11-13T09:00:00+00:00")]));
        Add("a received step tick stays under a settle Open", Input(
            received: [Received(A, "Work PC", Session("2026-11-12T09:00:00+00:00", Task(83, "Their task", null, Step(831, "Ticked step", "2026-11-12T09:20:00+00:00"))))],
            settled: [Settle(83, SyncPastSettled.Open, "2026-11-13T09:00:00+00:00")]));
        Add("a received open step stays open under a settle Done", Input(
            received: [Received(A, "Work PC", Session("2026-11-12T09:00:00+00:00", Task(84, "Their other task", null, Step(841, "Open step"))))],
            settled: [Settle(84, SyncPastSettled.Done, "2026-11-13T09:00:00+00:00")]));
        Add("a received task already done: a settle Done keeps its time", Input(
            received: [Received(A, "Work PC", Session("2026-11-12T09:00:00+00:00", Task(85, "Done there", "2026-11-12T09:30:00+00:00")))],
            settled: [Settle(85, SyncPastSettled.Done, "2026-11-13T09:00:00+00:00")]));
        Add("a task ticked in the running session is not 'from your task list' yet", Input(
            lists: Lists(tasks: [Live(Item(86, "Ticked now", "2026-11-13T11:00:00+00:00")), Live(Item(87, "Done earlier", "2026-11-13T07:00:00+00:00"))]),
            running: [Id(86)]));
        Add("nothing at all", Input());
        return cases;
    }
}
