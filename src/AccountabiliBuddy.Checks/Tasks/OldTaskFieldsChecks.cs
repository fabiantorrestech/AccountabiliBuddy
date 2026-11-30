using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// The old fields an older device reads and writes (write, an old phone's edit, read back), numbering, the codec, the session mapper and moves between the old lists. One method: the sections build on each other.
/// </summary>
internal static class OldTaskFieldsChecks
{
    public static void Run()
    {
        OldFieldsNumberingCodecAndMoves();
    }

    // Recovered checks, from "5. Old fields: write -> simulated old phone edit -> read".
    private static void OldFieldsNumberingCodecAndMoves()
    {
        // Rich PC state: reminders, highlight, due time, focus, number on tasks the old types can't carry.
        var rich = m.Tasks.ToList();
        SyncTaskItem Rich(Guid id, Func<SyncTaskItem, SyncTaskItem> f) { int i = rich.FindIndex(t => t.Id == id); rich[i] = f(rich[i]); return rich[i]; }
        DateTimeOffset tEdit = now.AddMinutes(-30);
        Rich(G(20), it => TaskEdits.Edit(TaskEdits.Edit(TaskEdits.Edit(it, TaskField.Reminders, it.Task with { Reminders = [new TaskReminder(G(701), TaskReminder.TenMinutesBefore)] }, tEdit, self),
            TaskField.Highlight, it.Task with { Highlight = true }, tEdit, self), TaskField.Due, it.Task with { DueOn = it.Task.DueOn, DueAt = new TimeOnly(17, 0) }, tEdit, self));
        Rich(G(22), it => TaskEdits.Edit(it, TaskField.Highlight, it.Task with { Highlight = true }, tEdit, self));
        Rich(G(10), it => TaskEdits.Edit(it, TaskField.CantMiss, it.Task with { CantMiss = true }, tEdit, self));
        var richLabels = m.Labels.ToList();
        var richHistory = m.History.ToList();

        OldTaskFields written = OldTaskFieldsWriter.Write(rich, richLabels, richHistory, now, zone);
        Check("old write: next list = session+queued+done today; later = later+next (+ticked history); parked = sort (+ticked)",
            written.NextTasks.Count(t => t.DeletedAt is null) == 5 && written.Later.Count(t => t.DeletedAt is null) == 3
            && written.Parked.Count(t => t.DeletedAt is null) == 2 && written.Comebacks.Count == 1 && written.Categories.Count == 3,
            $"next {written.NextTasks.Count(t => t.DeletedAt is null)} later {written.Later.Count(t => t.DeletedAt is null)} parked {written.Parked.Count(t => t.DeletedAt is null)} cb {written.Comebacks.Count}");
        Check("old write: Next carries the marker; local item is a stub; colours opaque", written.Later.Single(t => t.Id == G(22)).Bin == SyncLaterItem.NextBin
            && written.Later.Single(t => t.Id == G(23)) is { DeletedAt: not null, LocalTo: not null, Title: "" } && written.Categories.All(cat => cat.Color.Length == 7));

        OldTaskReadInput ReadIn(OldTaskFields f, IReadOnlyList<SyncTaskItem> tasks, IReadOnlyList<SyncTaskLabel>? ls = null, IReadOnlyList<SyncTaskLogItem>? hs = null)
            => new(f, phone, "phone", tasks, ls ?? richLabels, hs ?? richHistory, self, now, zone);
        OldTaskReadResult echo = OldTaskFieldsReader.Read(ReadIn(written with { Later = written.Later.Select(i => i with { Bin = null }).ToList() }, rich));
        Check("old read: an unchanged echo (marker dropped by the old app) changes nothing", !echo.Changed && J(echo.Tasks) == J(rich),
            $"applied {echo.FieldsApplied} added {echo.Added} deleted {echo.Deleted} revived {echo.Revived} moved {echo.Moved}");

        DateTimeOffset tPhone = now.AddMinutes(-5);
        // The old phone keeps everything it got (it doesn't know the marker), then edits.
        var pNext = written.NextTasks.ToList();
        var pLater = written.Later.Select(i => i with { Bin = null }).ToList();
        var pParked = written.Parked.ToList();
        int ix;
        ix = pLater.FindIndex(i => i.Id == G(20)); pLater[ix] = pLater[ix] with { Title = "L1 renamed on phone", EditedAt = tPhone };
        ix = pLater.FindIndex(i => i.Id == G(22)); pLater[ix] = pLater[ix] with { Note = "phone note on next", EditedAt = tPhone };
        ix = pNext.FindIndex(i => i.Id == G(10));
        pNext[ix] = pNext[ix] with { Subtasks = pNext[ix].Subtasks!.Select(s => s.Id == G(102) ? s with { DoneAt = tPhone } : s).ToList(), EditedAt = tPhone };
        ix = pNext.FindIndex(i => i.Id == G(12)); pNext[ix] = pNext[ix].Deleted(tPhone);
        pNext.Add(new SyncNextTask(G(80), "added on phone", null, "Home", "#16A34A", null, tPhone, null, 99));
        ix = pParked.FindIndex(i => i.Id == G(30)); pParked[ix] = pParked[ix] with { DoneAt = tPhone, EditedAt = tPhone };
        ix = pLater.FindIndex(i => i.Id == G(21)); pLater[ix] = pLater[ix] with { DoneAt = null, EditedAt = tPhone }; // untick a finished Later item
        var phoneFile = new OldTaskFields(pNext, pLater, pParked, [], written.Categories.Select(cat => cat.Name == "Home" ? cat with { Color = "#0EA5E9", ColorEditedAt = tPhone } : cat).ToList(), written.AutoSaved);
        OldTaskReadResult read = OldTaskFieldsReader.Read(ReadIn(phoneFile, rich));
        TaskItem R(Guid id) => read.Tasks.Single(t => t.Id == id).Task;
        SyncTaskItem richL1 = rich.Single(t => t.Id == G(20));
        TaskItem rl1 = R(G(20));
        Check("round trip: L1 title from phone; reminders, highlight, due time, number kept", rl1.Title == "L1 renamed on phone" && rl1.Reminders!.Count == 1 && rl1.Highlight
            && rl1.DueAt == new TimeOnly(17, 0) && rl1.Number == richL1.Task.Number && rl1.Bin == TaskBin.Later, J(rl1));
        TaskItem rl3 = R(G(22));
        Check("round trip: Next stays Next (marker dropped by old phone), note applied, highlight kept", rl3.Bin == TaskBin.Next && rl3.Note == "phone note on next" && rl3.Highlight);
        TaskItem rn1 = R(G(10));
        Check("round trip: step ticked on phone, focus flags and can't miss kept", rn1.Steps![1].IsDone && rn1.Steps[1].Focus && rn1.Steps[2].Focus && rn1.CantMiss
            && rn1.Number == rich.Single(t => t.Id == G(10)).Task.Number && rn1.Bin == TaskBin.Session);
        Check("round trip: delete on phone -> tombstone", !R(G(12)).IsLive);
        TaskItem added = R(G(80));
        Check("round trip: phone-added task -> new task (label, origin, This session: the phone's step tick freed a place; MIG1 fix: a new item from an older device keeps its list's bin)", added.Title == "added on phone" && added.LabelId == TaskLabel.IdFor("home")
            && added.Origin == TaskOrigins.FromPhone && added.Bin == TaskBin.Session, J(added));
        {
            // MIG1 fix: new items from an older PC keep their list's bin (as before MIG1), with no earlier-version note; an edit of a known item keeps its bin.
            var mig1File = phoneFile with { NextTasks = [.. phoneFile.NextTasks, new SyncNextTask(G(81), "new next on older PC", null, null, null, null, tPhone, null, 100)],
                Later = [.. phoneFile.Later, new SyncLaterItem(G(82), "new later on older PC", null, null, null, null, null, null, tPhone, null, 100)] };
            OldTaskReadResult mig1Read = OldTaskFieldsReader.Read(ReadIn(mig1File, rich) with { SenderKind = "pc" });
            TaskItem Rm(Guid id) => mig1Read.Tasks.Single(t => t.Id == id).Task;
            Check("MIG1 reader: new next-session and Later items from an older PC keep their list's bin (not To sort), no earlier-version note",
                Rm(G(81)) is { Bin: TaskBin.Session or TaskBin.Queued, Origin: null } && Rm(G(82)) is { Bin: TaskBin.Later, Origin: null }, J(Rm(G(81))) + J(Rm(G(82))));
            Check("MIG1 reader: a known item's edit keeps its bin (N1 stays in This session, L1 in Later)", Rm(G(10)).Bin == TaskBin.Session && Rm(G(20)).Bin == TaskBin.Later);
        }
        {
            // MIG1 fix, end to end: the real migration output goes through OldTaskFieldsWriter and is merged into an older app's lists with the old
            // SharedListMerge rules. Tasks last edited 45 days ago are in the mix: stamping the moved bins at their old edit time would leave no deletion
            // marker for them (older than 30 days), and the older device would show each of them twice (its own copy and the come-back).
            DateTimeOffset oldEdit = now.AddDays(-45);
            var e2eNext = nextTasks.Concat([new SyncNextTask(G(950), "E1 old next", null, null, null, null, oldEdit, null, 20), new SyncNextTask(G(951), "E2 old next", null, null, null, null, oldEdit, null, 21)]).ToList();
            var e2eLater = later.Concat([new SyncLaterItem(G(952), "E3 old later", null, null, null, null, null, null, oldEdit, null, 20)]).ToList();
            var e2eComebacks = comebacks.Concat([new SyncParked(G(953), "E4 old come-back", oldEdit, null, oldEdit, null, 20)]).ToList();
            TaskMigrationResult e2e = TaskMigration.Run(new TaskMigrationInput(categories, e2eNext, e2eLater, e2eComebacks, autoSaved, presets, current, now, zone, true));
            Check("MIG1 e2e: the moved tasks' bin stamps are the migration time, every other part keeps the old edit time",
                e2e.Tasks.Where(i => i.Task.IsLive).All(i => i.Stamps.Bin?.At == now) && e2e.Tasks.Single(i => i.Id == G(950)).Stamps.Title?.At == oldEdit, J(e2e.Tasks.Single(i => i.Id == G(950)).Stamps));
            OldTaskFields e2eWritten = OldTaskFieldsWriter.Write(e2e.Tasks, e2e.Labels, e2e.History, now, zone);
            // The older app's own lists (before the migration) merged with what the newer PC sent, the way the older app merges (SharedListMerge).
            List<SyncNextTask> oNext = SharedListMerge.Merge(e2eNext, e2eWritten.NextTasks, now);
            List<SyncLaterItem> oLater = SharedListMerge.Merge(e2eLater, e2eWritten.Later, now);
            List<SyncParked> oParked = SharedListMerge.Merge(e2eComebacks, e2eWritten.Parked, now);
            List<SyncAutoSavedItem> oAuto = SharedListMerge.Merge(autoSaved, e2eWritten.AutoSaved, now);
            int Copies(Guid id) => oNext.Count(i => i.Id == id && i.DeletedAt is null) + oLater.Count(i => i.Id == id && i.DeletedAt is null)
                + oParked.Count(i => i.Id == id && i.DeletedAt is null) + oAuto.Count(i => i.Id == id && i.DeletedAt is null);
            var wanted = e2e.Tasks.Where(i => i.Task.IsLive && (i.Task.Devices is null) && (i.Task.Bin == TaskBin.Sort || i.Task.Bin == TaskBin.Done && i.Task.DoneAt is not null && e2e.History.All(h => h.Id != i.Id))).Select(i => i.Id).ToList();
            var e2eTwice = wanted.Where(id => Copies(id) != 1).Select(id => id.ToString("D")[^3..] + "x" + Copies(id)).ToList();
            Check("MIG1 e2e: an older app that merges the newer PC's lists shows exactly one copy of every migrated task (incl. the 45-day-old ones)", wanted.Count >= 12 && e2eTwice.Count == 0, wanted.Count + ": " + string.Join(",", e2eTwice));
            // The older device ticks N1 and edits N2's title (both now sit in its come-backs), a bit later; the PC reads that file.
            DateTimeOffset later10 = now.AddMinutes(10);
            var oParkedEdited = oParked.Select(i => i.Id == G(10) ? i with { DoneAt = later10, EditedAt = later10 } : i.Id == G(11) ? i with { Text = "N2 renamed on the older device", EditedAt = later10 } : i.Id == G(950) ? i with { DoneAt = later10, EditedAt = later10 } : i).ToList();
            var oNextFile = new OldTaskFields(oNext, oLater, oParkedEdited, [], e2eWritten.Categories, oAuto);
            OldTaskReadResult e2eRead = OldTaskFieldsReader.Read(new OldTaskReadInput(oNextFile, phone, "pc", e2e.Tasks, e2e.Labels, e2e.History, self, later10.AddMinutes(1), zone));
            TaskItem E(Guid id) => e2eRead.Tasks.Single(t => t.Id == id).Task;
            Check("MIG1 e2e: a tick on the older device reaches the PC (N1 and the 45-day-old E1 are Finished)", E(G(10)) is { Bin: TaskBin.Done, DoneAt: not null } && E(G(950)) is { Bin: TaskBin.Done, DoneAt: not null }, J(E(G(10))));
            Check("MIG1 e2e: a To sort item the older device edits keeps its bin and takes the new title", E(G(11)) is { Bin: TaskBin.Sort, Title: "N2 renamed on the older device" }, J(E(G(11))));
            Check("MIG1 e2e: nothing bounces back (no task added or revived by the older device's file)", e2eRead.Added == 0 && e2eRead.Revived == 0, $"added {e2eRead.Added} revived {e2eRead.Revived}");
            Check("MIG1 e2e: the other migrated tasks stay in To sort", wanted.Where(id => id != G(10) && id != G(950) && e2e.Tasks.Single(i => i.Id == id).Task.Bin == TaskBin.Sort).All(id => E(id).Bin == TaskBin.Sort));
        }
        Check("round trip: come-back ticked on phone -> Finished, prevBin To sort", R(G(30)) is { Bin: TaskBin.Done, PrevBin: TaskBin.Sort, DoneAt: not null });
        TaskItem l2 = R(G(21));
        Check("round trip: unticked finished Later item comes back from History with its number", l2.IsLive && l2.Bin == TaskBin.Later && l2.DoneAt is null
            && l2.Number == m.History.Single(h => h.Id == G(21)).Entry.Task.Number && read.History.Single(h => h.Id == G(21)).Entry.DeletedAt is not null);
        Check("round trip: newer category colour taken (opaque), label id unchanged", read.Labels.Single(l => l.Label.Name == "Home").Label is { Color: "#0EA5E9" } home && home.Id == TaskLabel.IdFor("Home"));
        var untouchedIds = rich.Where(t => t.Task.IsLive).Select(t => t.Id).Except([G(20), G(22), G(10), G(12), G(30), G(21)]).ToList();
        Check("round trip: tasks the phone didn't touch are byte-identical", untouchedIds.All(id => J(rich.Single(t => t.Id == id)) == J(read.Tasks.Single(t => t.Id == id))));
        // Second pass: the PC writes again and the phone echoes; nothing moves.
        OldTaskFields written2 = OldTaskFieldsWriter.Write(read.Tasks, read.Labels, read.History, now, zone);
        OldTaskReadResult echo2 = OldTaskFieldsReader.Read(ReadIn(written2 with { Later = written2.Later.Select(i => i with { Bin = null }).ToList() }, read.Tasks, read.Labels, read.History));
        Check("round trip: second echo is stable", !echo2.Changed, $"applied {echo2.FieldsApplied} added {echo2.Added} deleted {echo2.Deleted} revived {echo2.Revived} moved {echo2.Moved}");
        // An older phone edit (before the PC's) never overwrites.
        var richTitled = rich.Select(t => t.Id == G(20) ? TaskEdits.Edit(t, TaskField.Title, t.Task with { Title = "PC title" }, tEdit, self) : t).ToList();
        var stale = written.Later.Select(i => i.Id == G(20) ? i with { Title = "stale", EditedAt = tEdit.AddMinutes(-1) } : i with { Bin = null }).ToList();
        Check("round trip: an old item older than the PC's edit of that field never overwrites it", OldTaskFieldsReader.Read(ReadIn(written with { Later = stale }, richTitled)).Tasks.Single(t => t.Id == G(20)).Task.Title == "PC title");
        // A file with Tasks is authoritative.
        var card = new SyncDeviceCard(phone, "Phone", "phone", "1", now, [], false, new Dictionary<Guid, DateTimeOffset>());
        var newFile = new SyncFile(1, card, [], [], null, [], NextTasks: pNext, Tasks: rich);
        Check("old read: a file with Tasks is authoritative (old fields ignored)", OldTaskFieldsReader.ReadFile(newFile, ReadIn(OldTaskFields.Empty, rich)) is null);

        // ---------- 6. Numbering ----------
        Guid? numberer = TaskNumbering.NumberingDevice([(phone, "phone"), (otherPc, "pc"), (self, "pc")]);
        Check("numbering: lowest PC id numbers", numberer == self);
        var temps = mOther.Tasks.ToList(); // temporary numbers from the other PC
        temps.Add(new SyncTaskItem(new TaskItem(G(81), "phone temp", TaskBin.Sort, 50, now.AddMinutes(1), now.AddMinutes(1), now.AddMinutes(1),
            new TaskNumber(TaskNumbering.NextFree(temps.Select(t => t.Task)), true), Steps: [new TaskStep(G(811), "s1"), new TaskStep(G(812), "s2")]), TaskFieldStamps.None));
        temps.Add(new SyncTaskItem(new TaskItem(G(82), "other temp same number", TaskBin.Sort, 51, now.AddMinutes(2), now.AddMinutes(2), now.AddMinutes(2),
            new TaskNumber(temps[^1].Task.Number!.Value, true)), TaskFieldStamps.None));
        int collided = temps[^1].Task.Number!.Value;
        List<SyncTaskItem> finals = TaskNumbering.AssignFinal(temps, self, numberer, now.AddMinutes(5));
        var finalNumbers = finals.Where(t => t.Task.IsLive).Select(t => t.Task.Number!).ToList();
        Check("numbering: all live tasks final, none alike", finalNumbers.All(n => !n.Temporary) && finalNumbers.Select(n => n.Value).Distinct().Count() == finalNumbers.Count);
        var moved = finals.Single(t => t.Id == G(82)).Task;
        Check("numbering: a clashing temporary number is renumbered and remembered; '<old>b' still finds a step of the first",
            moved.Number!.Value != collided && moved.FormerNumbers!.Contains(collided)
            && TaskNumbering.Find(finals.Select(t => t.Task), $"{collided}b") is { Task.Id: var fid, StepIndex: 1 } && fid == G(81)
            && TaskNumbering.Find(finals.Select(t => t.Task), $"{moved.Number.Value}") is { Task.Id: var mid } && mid == G(82));
        Check("numbering: other devices don't assign finals", J(TaskNumbering.AssignFinal(temps, otherPc, numberer, now)) == J(temps));
        // Duplicate finals repaired; fuzz.
        bool fuzzOk = true;
        var fz = new Random(11);
        for (int round = 0; round < 50; round++)
        {
            var list = Enumerable.Range(0, 60).Select(i => new SyncTaskItem(new TaskItem(Guid.NewGuid(), "f", TaskBin.Sort, i, now.AddSeconds(-fz.Next(1000)), now.AddSeconds(-1000), now.AddSeconds(-1000),
                fz.Next(4) == 0 ? null : new TaskNumber(fz.Next(1, 40), fz.Next(2) == 0)), TaskFieldStamps.None)).ToList();
            var done = TaskNumbering.AssignFinal(list, self, self, now);
            var nums = done.Select(t => t.Task.Number!).ToList();
            if (nums.Any(n => n.Temporary) || nums.Select(n => n.Value).Distinct().Count() != nums.Count) fuzzOk = false;
            var mergedBack = TaskFieldMerge.Merge(list, done, now.AddMinutes(1));
            if (mergedBack.Any(t => t.Task.Number is not { Temporary: false })) fuzzOk = false;
        }
        Check("numbering: 50 random lists with clashes -> unique finals, and finals win the merge", fuzzOk);

        // ---------- 7. Codec ----------
        var key = SyncKey.FromSecret(Enumerable.Range(1, 25).Select(i => (byte)i).ToArray());
        var full = new SyncFile(1, card, [], [], null, [], Tasks: rich, Labels: richLabels, Views: m.Views, TaskLog: richHistory);
        SyncFile? opened = SyncFileCodec.Open(SyncFileCodec.Seal(full, key), key);
        Check("codec: tasks/labels/views/taskLog round trip, format 1", opened is not null && opened.FormatVersion == 1 && J(opened.Tasks) == J(rich)
            && J(opened.Labels) == J(richLabels) && J(opened.Views) == J(m.Views) && J(opened.TaskLog) == J(richHistory));
        var plain = new SyncFile(1, card, [], [], null, []);
        string plainJson = J(plain);
        Check("codec: nothing writes the new parts unless set", !plainJson.Contains("\"tasks\"") && !plainJson.Contains("\"labels\"") && !plainJson.Contains("\"views\"") && !plainJson.Contains("\"taskLog\""));
        string withBad = J(full).Replace("\"tasks\":[", "\"tasks\":[{\"task\":{\"id\":\"" + G(98) + "\",\"title\":\"bad\",\"bin\":\"someNewBin\"}},7,");
        SyncFile? lenient = JsonSerializer.Deserialize<SyncFile>(withBad, SyncJson.Options);
        Check("codec: an unreadable entry is skipped, the file still reads", lenient?.Tasks?.Count == rich.Count);
        string oldShape = "{\"formatVersion\":1,\"device\":" + J(card) + ",\"sessions\":[],\"drift\":[],\"dayPlan\":null,\"documents\":[],\"tasks\":\"not a list\"}";
        Check("codec: a wrong type in tasks reads as none", JsonSerializer.Deserialize<SyncFile>(oldShape, SyncJson.Options) is { Tasks: null });

        // ---------- 8. Session mapper ----------
        SessionTask st = TaskSessionMapper.ToSessionTask(rn1, read.Labels.Select(l => l.Label).ToList());
        TaskItem back = TaskSessionMapper.Apply(rn1, st with { Title = "edited in session", Subtasks = st.Subtasks.Select(s => s with { DoneAt = now }).ToList() }, read.Labels.Select(l => l.Label).ToList());
        Check("mapper: session round trip keeps focus, number, can't miss, label", back.Title == "edited in session" && back.Steps!.All(s => s.IsDone) && back.Steps![2].Focus
            && back.Number == rn1.Number && back.CantMiss && back.LabelId == rn1.LabelId && st.Category == "Work");

        // ---------- 9. Fix round: auto-saved, ticked items after 30 days, moves ----------
        OldTaskReadInput ReadAt(OldTaskFields f, IReadOnlyList<SyncTaskItem> tasks, IReadOnlyList<SyncTaskLogItem> hs, DateTimeOffset at)
            => new(f, phone, "phone", tasks, richLabels, hs, self, at, zone);
        OldTaskFields PhoneEcho(OldTaskFields f) => f with { Later = f.Later.Select(i => i with { Bin = null }).ToList() };
        int LiveWithTitle(OldTaskReadResult r, string title) => r.Tasks.Count(t => t.Task.IsLive && t.Task.Title == title);

        // 9a. Auto-saved has one old home.
        Check("auto-saved: written in autoSaved only (not parked, not comebacks)", written.AutoSaved.Any(i => i.Id == G(40) && i.DeletedAt is null && i.WrapUpOf == new DateOnly(2026, 11, 5))
            && !written.Parked.Any(i => i.Id == G(40) && i.DeletedAt is null) && !written.Comebacks.Any(i => i.Id == G(40)));
        var asDeleted = PhoneEcho(written) with { AutoSaved = written.AutoSaved.Select(i => i.Id == G(40) ? i.Deleted(tPhone) : i).ToList() };
        OldTaskReadResult asDel = OldTaskFieldsReader.Read(ReadIn(asDeleted, rich));
        Check("auto-saved: a phone delete (autoSaved tombstone) deletes the task", !asDel.Tasks.Single(t => t.Id == G(40)).Task.IsLive && asDel.Deleted == 1);
        SyncAutoSavedItem a1Old = written.AutoSaved.Single(i => i.Id == G(40));
        var asMove = PhoneEcho(written) with
        {
            AutoSaved = written.AutoSaved.Select(i => i.Id == G(40) ? i.Deleted(tPhone) : i).ToList(),
            Later = PhoneEcho(written).Later.Append(new SyncLaterItem(G(140), a1Old.Title, null, a1Old.Category, a1Old.CategoryColor, null, null, null, tPhone, null, 500, Labels: a1Old.Labels)).ToList(),
        };
        OldTaskReadResult asMv = OldTaskFieldsReader.Read(ReadIn(asMove, rich));
        TaskItem a1Moved = asMv.Tasks.Single(t => t.Id == G(140)).Task;
        TaskItem a1Rich = rich.Single(t => t.Id == G(40)).Task;
        Check("auto-saved: phone 'Move to Later' (tombstone + new Later id) is a move, not a duplicate", LiveWithTitle(asMv, "A1 fresh") == 1 && a1Moved.Bin == TaskBin.Later
            && a1Moved.Number == a1Rich.Number && a1Moved.Origin == a1Rich.Origin && a1Moved.Tags!.Single() == "auto" && !asMv.Tasks.Single(t => t.Id == G(40)).Task.IsLive && asMv.Paired == 1,
            J(a1Moved));
        DateTimeOffset day31 = now.AddDays(31);
        OldTaskFields at31 = OldTaskFieldsWriter.Write(rich, richLabels, richHistory, day31, zone);
        Check("auto-saved: after its 30 days it is written in parked instead (never both)", at31.Parked.Any(i => i.Id == G(40) && i.DeletedAt is null) && !at31.AutoSaved.Any(i => i.Id == G(40) && i.DeletedAt is null));
        OldTaskReadResult switchEcho = OldTaskFieldsReader.Read(ReadAt(PhoneEcho(at31) with { AutoSaved = written.AutoSaved }, rich, richHistory, day31));
        Check("auto-saved: the day-30 switch of old home is no change (phone still holding the expired copy)", !switchEcho.Changed,
            $"applied {switchEcho.FieldsApplied} added {switchEcho.Added} moved {switchEcho.Moved}");
        var expiredUnknown = OldTaskFields.Empty with { AutoSaved = [new SyncAutoSavedItem(G(141), "old expired", new DateOnly(2026, 9, 1), now.AddDays(-35), now.AddDays(-35), null, 1)] };
        Check("auto-saved: an expired unknown auto-saved item is never added", OldTaskFieldsReader.Read(ReadIn(expiredUnknown, rich)).Added == 0);

        // 9b. Ticked items on day 31-89 never come back.
        foreach (int day in new[] { 31, 45, 89 })
        {
            DateTimeOffset later_ = now.AddDays(day);
            List<SyncTaskItem> aged = TaskFieldMerge.Merge(rich, [], later_); // tombstones past 30 days are gone
            var tickedEcho = PhoneEcho(written); // the phone still shows L2 and C2 ticked (it keeps them 90 days)
            OldTaskReadResult r1 = OldTaskFieldsReader.Read(ReadAt(tickedEcho, aged, richHistory, later_));
            OldTaskReadResult r2 = OldTaskFieldsReader.Read(ReadAt(tickedEcho, aged, [], later_));
            int liveBefore = aged.Count(t => t.Task.IsLive);
            Check($"ticked: day {day}, tombstones gone, History kept: ticked L2/C2 not re-added", !aged.Any(t => t.Id == G(21)) && r1.Revived == 0
                && r1.Tasks.Count(t => t.Task.IsLive) == liveBefore && LiveWithTitle(r1, "L2 ticked") == 0 && LiveWithTitle(r1, "C2 ticked") == 0, $"added {r1.Added} revived {r1.Revived}");
            Check($"ticked: day {day}, no trace at all: still never added", r2.Tasks.Count(t => t.Task.IsLive) == liveBefore && LiveWithTitle(r2, "L2 ticked") == 0 && LiveWithTitle(r2, "C2 ticked") == 0);
        }
        Check("ticked: History keeps entries 90 days (= how long finished show ticked)", TaskHistoryEntry.Kept == OldTaskFieldsWriter.FinishedShown);
        DateTimeOffset d45 = now.AddDays(45);
        var untick45 = PhoneEcho(written) with { Later = PhoneEcho(written).Later.Select(i => i.Id == G(21) ? i with { DoneAt = null, EditedAt = d45.AddMinutes(-1) } : i).ToList() };
        OldTaskReadResult u45 = OldTaskFieldsReader.Read(ReadAt(untick45, TaskFieldMerge.Merge(rich, [], d45), richHistory, d45));
        Check("ticked: unticked on the phone on day 45 comes back from History with its number", u45.Tasks.SingleOrDefault(t => t.Id == G(21))?.Task is { IsLive: true, Bin: TaskBin.Later } l2b
            && l2b.Number == m.History.Single(h => h.Id == G(21)).Entry.Task.Number);

        // 9c. Moves by delete + new id.
        SyncLaterItem l1Old = written.Later.Single(i => i.Id == G(20));
        var mvLaterToNext = PhoneEcho(written) with
        {
            Later = PhoneEcho(written).Later.Select(i => i.Id == G(20) ? i.Deleted(tPhone) : i).ToList(),
            NextTasks = written.NextTasks.Append(new SyncNextTask(G(150), l1Old.Title, null, l1Old.Category, l1Old.CategoryColor,
                l1Old.Subtasks!.Select(st => st with { DoneAt = null }).ToList(), tPhone, null, 900, l1Old.EstimateMinutes, l1Old.Note)).ToList(),
        };
        OldTaskReadResult mv1 = OldTaskFieldsReader.Read(ReadIn(mvLaterToNext, rich));
        TaskItem moved1 = mv1.Tasks.Single(t => t.Id == G(150)).Task;
        TaskItem l1Before = rich.Single(t => t.Id == G(20)).Task;
        Check("move: Later -> Next (delete + new id) keeps number, reminders, highlight, due date and time, origin, steps", moved1.Number == l1Before.Number && moved1.Reminders!.Count == 1
            && moved1.Highlight && moved1.DueOn == l1Before.DueOn && moved1.DueAt == new TimeOnly(17, 0) && moved1.Steps!.SequenceEqual(l1Before.Steps!) && moved1.Note == l1Before.Note
            && (moved1.Bin == TaskBin.Session || moved1.Bin == TaskBin.Queued) && !mv1.Tasks.Single(t => t.Id == G(20)).Task.IsLive && LiveWithTitle(mv1, "L1 due") == 1 && mv1.Paired == 1, J(moved1));
        var mvToParked = PhoneEcho(written) with
        {
            Later = PhoneEcho(written).Later.Select(i => i.Id == G(20) ? i.Deleted(tPhone) : i).ToList(),
            Parked = written.Parked.Append(new SyncParked(G(151), "L1 due (+1 step)", tPhone, null, tPhone, null, 900, l1Old.Category, l1Old.CategoryColor)).ToList(),
        };
        OldTaskReadResult mv2 = OldTaskFieldsReader.Read(ReadIn(mvToParked, rich));
        TaskItem moved2 = mv2.Tasks.Single(t => t.Id == G(151)).Task;
        Check("move: Later -> Come back to with \" (+1 step)\" pairs; title and steps kept", moved2.Title == "L1 due" && moved2.Bin == TaskBin.Sort && moved2.Steps!.Count == 1
            && moved2.Number == l1Before.Number && moved2.Reminders!.Count == 1 && moved2.Note == "later note");
        SyncParked c1Old = written.Parked.Single(i => i.Id == G(30));
        TaskItem c1Before = rich.Single(t => t.Id == G(30)).Task;
        var mvParkedToNext = PhoneEcho(written) with
        {
            Parked = written.Parked.Select(i => i.Id == G(30) ? i with { DoneAt = tPhone, EditedAt = tPhone } : i).ToList(),
            NextTasks = written.NextTasks.Append(new SyncNextTask(G(152), c1Old.Text, null, null, null, null, tPhone, null, 901)).ToList(),
        };
        OldTaskReadResult mv3 = OldTaskFieldsReader.Read(ReadIn(mvParkedToNext, rich));
        TaskItem moved3 = mv3.Tasks.Single(t => t.Id == G(152)).Task;
        Check("move: Come back to -> next list (tick + new id) keeps number and origin, no ticked leftover", moved3.Number == c1Before.Number && moved3.Origin == c1Before.Origin
            && LiveWithTitle(mv3, "C1 open") == 1 && !mv3.Tasks.Single(t => t.Id == G(30)).Task.IsLive);
        SyncNextTask n2Old = written.NextTasks.Single(i => i.Id == G(11));
        var mvNextToLater = PhoneEcho(written) with
        {
            NextTasks = written.NextTasks.Select(i => i.Id == G(11) ? i.Deleted(n2Old.EditedAt.AddTicks(1)) : i).ToList(),
            Later = PhoneEcho(written).Later.Append(new SyncLaterItem(G(153), n2Old.Title, null, null, null, null, null, null, n2Old.EditedAt.AddMinutes(-5), null, 902)).ToList(),
        };
        OldTaskReadResult mv4 = OldTaskFieldsReader.Read(ReadIn(mvNextToLater, rich));
        Check("move: next -> Later with the phone's '1 tick past the item' stamp (phone clock 5 min behind) pairs", mv4.Tasks.Single(t => t.Id == G(153)).Task is { Bin: TaskBin.Later } m4
            && m4.Number == rich.Single(t => t.Id == G(11)).Task.Number && LiveWithTitle(mv4, "N2 plain") == 1);
        var renamedMove = PhoneEcho(written) with
        {
            Later = PhoneEcho(written).Later.Select(i => i.Id == G(20) ? i.Deleted(tPhone) : i).ToList(),
            NextTasks = written.NextTasks.Append(new SyncNextTask(G(154), "something else", null, null, null, null, tPhone, null, 903)).ToList(),
        };
        OldTaskReadResult mv5 = OldTaskFieldsReader.Read(ReadIn(renamedMove, rich));
        Check("move: a different title is not paired (plain delete + new task)", mv5.Paired == 0 && !mv5.Tasks.Single(t => t.Id == G(20)).Task.IsLive
            && mv5.Tasks.Single(t => t.Id == G(154)).Task.Number is null);
        var farMove = PhoneEcho(written) with
        {
            Later = PhoneEcho(written).Later.Select(i => i.Id == G(20) ? i.Deleted(tPhone) : i).ToList(),
            NextTasks = written.NextTasks.Append(new SyncNextTask(G(155), l1Old.Title, null, null, null, null, tPhone.AddMinutes(-10), null, 904)).ToList(),
        };
        Check("move: halves 10 minutes apart are not paired", OldTaskFieldsReader.Read(ReadIn(farMove, rich)).Paired == 0);
        OldTaskFields afterMove = OldTaskFieldsWriter.Write(mv1.Tasks, mv1.Labels, mv1.History, now, zone);
        OldTaskReadResult mvEcho = OldTaskFieldsReader.Read(ReadIn(PhoneEcho(afterMove), mv1.Tasks, mv1.Labels, mv1.History));
        Check("move: after a paired move, the next echo is stable", !mvEcho.Changed, $"applied {mvEcho.FieldsApplied} added {mvEcho.Added} deleted {mvEcho.Deleted} moved {mvEcho.Moved}");
        var numbersAfter = mv1.Tasks.Where(t => t.Task.IsLive && t.Task.Number is not null).Select(t => t.Task.Number!.Value).ToList();
        Check("move: no two live tasks share a number after a move", numbersAfter.Distinct().Count() == numbersAfter.Count);

    }
}
