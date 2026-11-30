using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// AR1b Core checks: the Archive builder's notes (every device's, each marked "from &lt;device&gt;") and its Recently deleted built from synced data
/// only, so the same data gives the same list on every PC (a fixture with a task-list delete, two past tasks deleted by the other PC and one
/// kept only as a snapshot), each restorable through a History entry or a stamped settle record.
/// </summary>
internal static class ArchiveNotesChecks
{
    private static SyncSessionNote Note(int n, string text, string at, Guid by, string? deleted = null) =>
        new(ArchiveWorld.Id(n), deleted is null ? text : null, ArchiveWorld.T(at), null, null, by, ArchiveWorld.T(deleted ?? at), deleted is null ? null : ArchiveWorld.T(deleted));

    public static void Run(Action<string, bool, string> report)
    {
        void check(string name, bool ok, string detail = "") => report("ar1b " + name, ok, detail);
        Guid a = ArchiveWorld.A, b = ArchiveWorld.B, gone = ArchiveWorld.Id(999);

        // ---- notes ----
        SyncSessionNote[] notes =
        [
            Note(501, "typed on A", "2026-11-12T09:00:00+00:00", a),
            Note(502, "typed on B", "2026-11-12T10:00:00+00:00", b),
            Note(503, "typed on a removed device", "2026-11-12T11:00:00+00:00", gone),
            Note(504, "old and unstamped", "2026-11-12T08:00:00+00:00", Guid.Empty),
            Note(505, "deleted", "2026-11-12T12:00:00+00:00", b, deleted: "2026-11-12T12:30:00+00:00"),
        ];
        IReadOnlyDictionary<Guid, string> names = new Dictionary<Guid, string> { [a] = "Work PC", [b] = "Home PC" };
        ArchiveRows onA = ArchiveBuilder.Build(ArchiveWorld.Input() with { Notes = notes, Self = a, DeviceNames = names });
        ArchiveNoteRow? NoteOf(ArchiveRows rows, int n) => rows.Notes.FirstOrDefault(row => row.Id == ArchiveWorld.Id(n));
        check("notes: every device's live note shows, a deleted one does not", onA.Notes.Count == 4 && NoteOf(onA, 505) is null, onA.Notes.Count.ToString());
        check("notes: this PC's own note is unmarked", NoteOf(onA, 501) is { FromOther: false, FromText: null });
        check("notes: another PC's note says \"from <its name>\"", NoteOf(onA, 502) is { FromOther: true, FromText: "from Home PC" });
        check("notes: a removed device whose name is not known says \"from another device\"", NoteOf(onA, 503) is { FromOther: true, FromText: "from another device", DeviceName: null });
        check("notes: an old note not stamped yet is this PC's own", NoteOf(onA, 504) is { FromOther: false });
        check("notes: newest first", onA.Notes.Select(row => row.Id).SequenceEqual([ArchiveWorld.Id(503), ArchiveWorld.Id(502), ArchiveWorld.Id(501), ArchiveWorld.Id(504)]));
        ArchiveRows onB = ArchiveBuilder.Build(ArchiveWorld.Input() with { Notes = notes, Self = b, DeviceNames = names });
        check("notes: the same notes on the other PC, marked from its side", onB.Notes.Count == 4 && NoteOf(onB, 502) is { FromOther: false } && NoteOf(onB, 501) is { FromText: "from Work PC" });
        check("notes: a removed device's note stays, with its last known name", ArchiveBuilder.Build(ArchiveWorld.Input() with { Notes = notes, Self = a, DeviceNames = new Dictionary<Guid, string> { [gone] = "Old laptop" } }).Notes
            .First(row => row.Id == ArchiveWorld.Id(503)).FromText == "from Old laptop");
        check("notes: none given is none", ArchiveBuilder.Build(ArchiveWorld.Input()).Notes.Count == 0);

        // ---- Recently deleted: one fixture, three sources plus a snapshot, seen from A and from B ----
        // 71: deleted from the one task list (its History entry). 72: A's past task, deleted on B. 73: B's past task, deleted on A.
        // 74: a past task whose owner's next file no longer carries it; both PCs hold a snapshot of it.
        TaskItem listTask = ArchiveWorld.Item(71, "Buy stamps");
        SyncTaskHistoryEntry sessionA = ArchiveWorld.Session("2026-11-12T16:05:00+00:00", ArchiveWorld.Task(72, "Email Sam", "2026-11-12T16:40:00+00:00"));
        SyncTaskHistoryEntry sessionB = ArchiveWorld.Session("2026-11-12T09:00:00+00:00", ArchiveWorld.Task(73, "Call Bo"));
        SyncPastSettled[] settled =
        [
            ArchiveWorld.Settle(72, SyncPastSettled.Deleted, "2026-11-13T09:00:00+00:00"),
            ArchiveWorld.Settle(73, SyncPastSettled.Deleted, "2026-11-13T10:00:00+00:00"),
            ArchiveWorld.Settle(74, SyncPastSettled.Deleted, "2026-11-13T11:00:00+00:00"),
        ];
        TaskLists lists = ArchiveWorld.Lists(log: [ArchiveWorld.Entry(TaskHistoryKind.Deleted, "2026-11-13T08:00:00+00:00", listTask)]);
        SessionTask snapshot = ArchiveWorld.Task(74, "Water the plants");
        ArchiveInput ViewOf(Guid self) => ArchiveWorld.Input(
            own: self == a ? [sessionA] : [sessionB],
            received: [self == a ? ArchiveWorld.Received(b, "Home PC", sessionB) : ArchiveWorld.Received(a, "Work PC", sessionA)],
            settled: settled, lists: lists) with { Self = self, Snapshots = [snapshot] };
        ArchiveRows rowsA = ArchiveBuilder.Build(ViewOf(a)), rowsB = ArchiveBuilder.Build(ViewOf(b));
        string Key(ArchiveDeletedRow row) => $"{row.Id:D}|{row.Title}|{row.DeletedAt:O}|{row.CanRestore}|{row.CanRestoreByStamp}|{row.RestoreAs}|{row.EntryId}";
        check("recently deleted: four lines on A (task list, two past tasks of either PC, one kept as a snapshot)", rowsA.Deleted.Count == 4, rowsA.Deleted.Count.ToString());
        check("recently deleted: the very same lines, order and restore way on A and on B", rowsA.Deleted.Select(Key).SequenceEqual(rowsB.Deleted.Select(Key)),
            string.Join(" ;; ", rowsA.Deleted.Select(Key)) + " <> " + string.Join(" ;; ", rowsB.Deleted.Select(Key)));
        check("recently deleted: newest first", rowsA.Deleted.Select(row => row.Title).SequenceEqual(["Water the plants", "Call Bo", "Email Sam", "Buy stamps"]), string.Join(",", rowsA.Deleted.Select(row => row.Title)));
        ArchiveDeletedRow Listed(ArchiveRows rows, int n) => rows.Deleted.FirstOrDefault(row => row.Id == ArchiveWorld.Id(n)) ?? new ArchiveDeletedRow(Guid.Empty, "(missing)", default, ArchiveSource.Own, null, null);
        check("recently deleted: the task list's line restores through its History entry", Listed(rowsA, 71) is { CanRestore: true, CanRestoreByStamp: false, Source: ArchiveSource.TaskList });
        check("recently deleted: a past task restores through a stamped settle record (done when it was done, else open)",
            Listed(rowsA, 72) is { CanRestore: false, CanRestoreByStamp: true, RestoreAs: SyncPastSettled.Done } && Listed(rowsA, 73) is { CanRestoreByStamp: true, RestoreAs: SyncPastSettled.Open }
            && Listed(rowsA, 74) is { CanRestoreByStamp: true, RestoreAs: SyncPastSettled.Open });
        check("recently deleted: the PC a deleted past task came from is named only on the other side", Listed(rowsA, 73).DeviceName == "Home PC" && Listed(rowsB, 73).DeviceName is null);
        check("recently deleted: none of the four is in the Archive's tasks", rowsA.Tasks.Count == 0 && rowsB.Tasks.Count == 0);

        // The snapshot is used only for a delete that is recorded, and only inside 30 days.
        check("recently deleted: a snapshot with no settle record is not listed", ArchiveBuilder.Build(ArchiveWorld.Input() with { Snapshots = [snapshot] }).Deleted.Count == 0);
        ArchiveRows expired = ArchiveBuilder.Build(ArchiveWorld.Input(settled: [ArchiveWorld.Settle(74, SyncPastSettled.Deleted, "2026-10-01T09:00:00+00:00")]) with { Snapshots = [snapshot] });
        check("recently deleted: a delete older than 30 days drops off", expired.Deleted.Count == 0);

        // Restore: a settle record newer than the delete puts the task back in the Archive and takes it out of Recently deleted.
        SyncPastSettled[] restored = [.. settled.Where(record => record.Id != ArchiveWorld.Id(72)), ArchiveWorld.Settle(72, SyncPastSettled.Done, "2026-11-13T11:30:00+00:00")];
        ArchiveRows afterB = ArchiveBuilder.Build(ViewOf(b) with { Settled = restored });
        check("restore: the stamped record brings the task back and it leaves Recently deleted", afterB.Tasks.Any(row => row.Id == ArchiveWorld.Id(72) && row.IsDone) && afterB.Deleted.All(row => row.Id != ArchiveWorld.Id(72)));
    }
}
