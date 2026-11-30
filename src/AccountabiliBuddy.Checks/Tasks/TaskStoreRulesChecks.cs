using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;
using static AccountabiliBuddy.Checks.Tasks.TaskStoreFixtures;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// The task store's rules: the old lists read back from the task list, local edits through them, categories, sync round trips, and a renamed label an old name can't undo.
/// </summary>
internal static class TaskStoreRulesChecks
{
    public static void Run()
    {
        StoreRules();
    }

    // Recovered checks, from "M2: the task store's rules (facades, local edits, sync round trips)".
    private static void StoreRules()
    {

        // A. The PC's old lists, read back from the task list, show what the old stores held.
        List<SyncNextTask> draft0 = TaskFacadeLists.Draft(L0, now);
        Check("facade: draft = the old list's live tasks (done days ago went to History, tombstones and other devices' stubs hidden)",
            draft0.Select(i => i.Id).OrderBy(id => id).SequenceEqual(new[] { G(10), G(11), G(12), G(13), G(17) }.OrderBy(id => id)), J(draft0.Select(i => i.Title)));
        bool SameNext(SyncNextTask x, SyncNextTask y) => x.Title == y.Title && x.DoneAt == y.DoneAt && string.Equals(x.Category, y.Category, StringComparison.OrdinalIgnoreCase)
            && J(x.Subtasks ?? []) == J(y.Subtasks ?? []) && x.EstimateMinutes == y.EstimateMinutes && x.Note == y.Note && x.PlannedFor == y.PlannedFor
            && J(TaskLabels.Clean(x.Labels)) == J(TaskLabels.Clean(y.Labels));
        Check("facade: draft fields equal the old items' (title, done, category, steps, estimate, note, plan, tags)",
            draft0.All(p => SameNext(p, nextTasks.Single(o => o.Id == p.Id))), J(draft0.Where(p => !SameNext(p, nextTasks.Single(o => o.Id == p.Id))).Select(p => p.Title)));
        List<SyncLaterItem> later0 = TaskFacadeLists.Later(L0, now);
        Check("facade: Later open = L1, L3 (Next), L4 (local here, with text); ticked L2 shown ticked from History",
            later0.Where(i => i.DoneAt is null).Select(i => i.Id).OrderBy(id => id).SequenceEqual(new[] { G(20), G(22), G(23) })
            && later0.Single(i => i.Id == G(21)).DoneAt == T(240) && later0.Single(i => i.Id == G(23)).Title == "L4 local here"
            && later0.Single(i => i.Id == G(20)).DueOn == new DateOnly(2026, 11, 20), J(later0.Select(i => i.Title)));
        List<SyncParked> parked0 = TaskFacadeLists.Parked(L0, now);
        Check("facade: come-backs = C1 open, C2 ticked (from History); Auto-saved's not among them",
            parked0.Select(i => i.Id).OrderBy(id => id).SequenceEqual(new[] { G(30), G(31) }) && parked0.Single(i => i.Id == G(31)).DoneAt == T(50), J(parked0.Select(i => i.Text)));
        List<SyncAutoSavedItem> auto0 = TaskFacadeLists.AutoSaved(L0, now);
        Check("facade: Auto-saved = A1 only (A2 expired), with its day and tags",
            auto0.Count == 1 && auto0[0].Id == G(40) && auto0[0].WrapUpOf == new DateOnly(2026, 11, 5) && auto0[0].SavedAt == T(140) && auto0[0].Labels!.SequenceEqual(["auto"]));
        var aliases = new Dictionary<Guid, Guid> { [TaskLabel.IdFor("work")] = G(1), [TaskLabel.IdFor("home")] = G(2) };
        List<TaskCategory> cats0 = TaskFacadeLists.Categories(L0.Labels, aliases);
        Check("facade: categories keep their ids here (Work G1, Home G2), item-only Errands gets the label id",
            cats0.Select(cat => cat.Name).SequenceEqual(["Work", "Home", "Errands"]) && cats0[0].Id == G(1) && cats0[1].Id == G(2) && cats0[2].Id == TaskLabel.IdFor("errands"), J(cats0));
        var allLocal = OldTaskFields.Empty with { NextTasks = draft0, Later = later0, Parked = parked0, AutoSaved = auto0 };
        Check("local: sending every item unchanged changes nothing", Sig(Norm(TaskListRules.ApplyLocal(L0, allLocal, self, now, zone, 3, null), self, now)) == Sig(L0));

        // B. Local edits through the old lists.
        DateTimeOffset t1 = now.AddMinutes(1);
        SyncLaterItem lItem = later0.Single(i => i.Id == G(20));
        TaskLists L1 = Local(L0, OldTaskFields.Empty with { Later = [lItem with { Title = "L1 renamed", EditedAt = SharedListMerge.NextStamp(t1, lItem) }] }, t1);
        SyncTaskItem g20 = L1.Tasks.Single(t => t.Id == G(20));
        Check("local: a Later rename edits the title only (stamped by this PC), number, steps and due date kept",
            g20.Task.Title == "L1 renamed" && g20.Stamps.Title!.By == self && g20.Task.Number == In(L0, G(20))!.Number && g20.Task.DueOn == new DateOnly(2026, 11, 20)
            && J(g20.Task.Steps) == J(In(L0, G(20))!.Steps) && TaskFacadeLists.Later(L1, t1).Single(i => i.Id == G(20)).Title == "L1 renamed");
        var allLocal1 = OldTaskFields.Empty with { NextTasks = TaskFacadeLists.Draft(L1, t1), Later = TaskFacadeLists.Later(L1, t1), Parked = TaskFacadeLists.Parked(L1, t1), AutoSaved = TaskFacadeLists.AutoSaved(L1, t1) };
        Check("local: after an edit, the lists read back are a fixed point", Sig(Local(L1, allLocal1, t1)) == Sig(L1));

        DateTimeOffset t2 = now.AddMinutes(2);
        SyncLaterItem l1b = TaskFacadeLists.Later(L1, t2).Single(i => i.Id == G(20));
        TaskLists L2 = Local(L1, OldTaskFields.Empty with { Later = [l1b with { DoneAt = t2, EditedAt = SharedListMerge.NextStamp(t2, l1b) }] }, t2);
        Check("local: ticking a Later item puts it in History (finished) and shows it ticked in Later",
            !In(L2, G(20))!.IsLive && L2.Log.Any(e => e.Id == G(20) && e.Entry.IsLive && e.Entry.Kind == TaskHistoryKind.Finished)
            && TaskFacadeLists.Later(L2, t2).Single(i => i.Id == G(20)).DoneAt == t2);
        DateTimeOffset t3 = now.AddMinutes(3);
        SyncLaterItem ticked = TaskFacadeLists.Later(L2, t3).Single(i => i.Id == G(20));
        TaskLists L3 = Local(L2, OldTaskFields.Empty with { Later = [ticked with { DoneAt = null, EditedAt = SharedListMerge.NextStamp(t3, ticked) }] }, t3);
        Check("local: unticking it brings the task back to Later with all it had (number, due date), out of History",
            In(L3, G(20)) is { IsLive: true, Bin: TaskBin.Later, Title: "L1 renamed" } backTask && backTask.Number == In(L0, G(20))!.Number && backTask.DueOn == new DateOnly(2026, 11, 20)
            && !L3.Log.Any(e => e.Id == G(20) && e.Entry.IsLive));
        TaskLists L3d = Local(L2, OldTaskFields.Empty with { Later = [ticked.Deleted(SharedListMerge.NextStamp(t3, ticked))] }, t3);
        Check("local: deleting a ticked Later item takes it out of History too (it doesn't come back ticked)",
            !L3d.Log.Any(e => e.Id == G(20) && e.Entry.IsLive) && TaskFacadeLists.Later(L3d, t3).All(i => i.Id != G(20)));

        List<Guid> order0 = TaskFacadeLists.Draft(L0, t1).Select(i => i.Id).ToList();
        var firstTask = new SyncNextTask(G(500), "New first", null, null, null, null, t1, null, draft0.Min(i => i.Position) - 1);
        TaskLists D1 = Local(L0, OldTaskFields.Empty with { NextTasks = [firstTask] }, t1);
        List<Guid> order1 = TaskFacadeLists.Draft(D1, t1).Select(i => i.Id).ToList();
        Check("local: a task added at the top of the draft stays at the top, gets a final number, others keep their order",
            order1[0] == G(500) && order1.Skip(1).SequenceEqual(order0) && In(D1, G(500))!.Number is { Temporary: false }, J(order1));
        SyncNextTask n2 = TaskFacadeLists.Draft(D1, t2).Single(i => i.Id == G(11));
        TaskLists D2 = Local(D1, OldTaskFields.Empty with { NextTasks = [n2 with { DoneAt = t2, EditedAt = SharedListMerge.NextStamp(t2, n2) }] }, t2);
        Check("local: ticking a draft task keeps its place and keeps it in the draft (Finished)",
            TaskFacadeLists.Draft(D2, t2).Select(i => i.Id).SequenceEqual(order1) && In(D2, G(11)) is { Bin: TaskBin.Done, PrevBin: TaskBin.Session }, J(TaskFacadeLists.Draft(D2, t2).Select(i => i.Title)));
        TaskLists D3 = Local(D2, OldTaskFields.Empty with { NextTasks = TaskFacadeLists.Draft(D2, t3).Select(i => i.Deleted(SharedListMerge.NextStamp(t3, i))).ToList() }, t3);
        Check("local: a session start (every draft item tombstoned) empties the draft, nothing else moves",
            TaskFacadeLists.Draft(D3, t3).Count == 0 && TaskFacadeLists.Later(D3, t3).Count == TaskFacadeLists.Later(D2, t3).Count);

        var jot = new SyncParked(G(510), "a jotted thought", t1, null, t1, null, 99);
        TaskLists C1 = Local(L0, OldTaskFields.Empty with { Parked = [jot] }, t1);
        Check("local: a new come-back is a To sort task with its Parked origin and a number",
            In(C1, G(510)) is { Bin: TaskBin.Sort } cTask && cTask.Origin == TaskOrigins.Parked(t1, zone) && cTask.Number is not null && TaskFacadeLists.Parked(C1, t1).Any(i => i.Id == G(510)));
        SyncParked jotShown = TaskFacadeLists.Parked(C1, t2).Single(i => i.Id == G(510));
        TaskLists C2 = Local(C1, OldTaskFields.Empty with { Parked = [jotShown with { DoneAt = t2, EditedAt = SharedListMerge.NextStamp(t2, jotShown) }] }, t2);
        Check("local: ticking a come-back puts it in History and it shows ticked", TaskFacadeLists.Parked(C2, t2).Single(i => i.Id == G(510)).DoneAt == t2 && !In(C2, G(510))!.IsLive);
        var savedItem = new SyncAutoSavedItem(G(520), "tomorrow first", new DateOnly(2026, 11, 10), t1, t1, null, 50);
        TaskLists A1 = Local(L0, OldTaskFields.Empty with { AutoSaved = [savedItem] }, t1);
        Check("local: a new Auto-saved item is a To sort task from Auto-saved, listed there and not with the come-backs",
            In(A1, G(520)) is { Bin: TaskBin.Sort, AutoSavedFor: not null } aTask && aTask.Origin == TaskOrigins.AutoSaved(new DateOnly(2026, 11, 10))
            && TaskFacadeLists.AutoSaved(A1, t1).Any(i => i.Id == G(520)) && TaskFacadeLists.Parked(A1, t1).All(i => i.Id != G(520)));

        // A handover taken in: this PC held only the stub; the item comes back with the same stamp the stub had.
        SyncTaskItem l3item = L0.Tasks.Single(t => t.Id == G(22));
        SyncTaskItem stubItem = new(l3item.Task.Deleted(t1) with { Devices = [self] }, TaskFieldStamps.None);
        TaskLists H0 = L0 with { Tasks = L0.Tasks.Select(t => t.Id == G(22) ? stubItem : t).ToList() };
        SyncLaterItem handed = OldTaskFieldsWriter.ToLaterItem(l3item.Task with { EditedAt = t1, Devices = [self] }, L0.Labels.Select(l => l.Label).ToList());
        TaskLists H1 = Local(H0, OldTaskFields.Empty with { Later = [handed] }, t2);
        Check("local: a handover taken in revives the task over its own stub", In(H1, G(22)) is { IsLive: true, Title: "L3 next" } hTask && hTask.LocalTo == self);

        // Categories as label edits.
        (TaskLists K1, Dictionary<Guid, Guid> ids1) = TaskCategoryEdits.Apply(L0, cats0.Select(cat => cat.Id == G(1) ? cat with { Name = "Job" } : cat).ToList(), aliases, self, t1, null);
        Check("categories: a rename keeps the label (and the category id here); its tasks show the new name",
            TaskFacadeLists.Categories(K1.Labels, ids1)[0] is { Name: "Job" } job && job.Id == G(1) && In(K1, G(10))!.LabelId == TaskLabel.IdFor("work")
            && TaskFacadeLists.Draft(K1, t1).Single(i => i.Id == G(10)).Category == "Job");
        (TaskLists K2, _) = TaskCategoryEdits.Apply(L0, cats0.Where(cat => cat.Id != G(2)).ToList(), aliases, self, t1, null);
        Check("categories: one taken off deletes its label and leaves its tasks with none (draft and Later)",
            K2.Labels.Single(l => l.Id == TaskLabel.IdFor("home")).Label.DeletedAt is not null && In(K2, G(12))!.LabelId is null && In(K2, G(20))!.LabelId is null);
        (TaskLists K3, Dictionary<Guid, Guid> ids3) = TaskCategoryEdits.Apply(L0, cats0.Append(new TaskCategory(G(20), "Fresh", "#0EA5E9")).ToList(), aliases, self, t1, null);
        Check("categories: a new one is a label that keeps the category's id here",
            ids3[TaskLabel.IdFor("fresh")] == G(20) && TaskFacadeLists.Categories(K3.Labels, ids3).Last() is { Name: "Fresh" } fresh && fresh.Id == G(20));
        (TaskLists K4, _) = TaskCategoryEdits.Apply(L0, cats0, aliases, self, t1, null);
        Check("categories: the same list changes nothing", Sig(K4) == Sig(L0));

        // C. Sync round trips.
        SyncTaskItem rich20 = TaskEdits.Edit(L0.Tasks.Single(t => t.Id == G(20)), TaskField.Highlight, In(L0, G(20))! with { Highlight = true }, now, self);
        TaskLists P = Norm(L0 with { Tasks = L0.Tasks.Select(t => t.Id == G(20) ? rich20 : t).ToList() }, self, now);
        SyncFile pcFile = TaskListRules.WithParts(BaseFile(self, "pc", now), P, now, zone);
        Check("sync write: new parts and every old field (later always), Auto-saved in its own field (elsewhere at most a tombstone)",
            pcFile.Tasks is { Count: > 0 } && pcFile.Labels is not null && pcFile.Views is not null && pcFile.TaskLog is not null && pcFile.Later is not null
            && pcFile.NextTasks is not null && pcFile.Parked is not null && pcFile.Categories is not null && pcFile.AutoSaved!.Any(i => i.Id == G(40) && i.DeletedAt is null)
            && pcFile.Parked.Where(i => i.Id == G(40)).All(i => i.DeletedAt is not null));
        Check("sync write: a local item kept here goes as its stub only", pcFile.Tasks!.Single(t => t.Id == G(23)).Task is { IsLive: false, Title: "" }
            && pcFile.Later!.Single(i => i.Id == G(23)).Title.Length == 0);
        DateTimeOffset tp = now.AddMinutes(5);
        SyncFile phoneSync = BaseFile(phone, "phone", tp) with
        {
            NextTasks = pcFile.NextTasks!.Select(i => i.Id == G(12) ? i.Deleted(tp) : i).Append(new SyncNextTask(G(700), "from the phone", null, null, null, null, tp, null, 50)).ToList(),
            Later = pcFile.Later!.Select(i => i.Id == G(20) ? i with { Title = "phone title", EditedAt = tp, Bin = null } : i with { Bin = null }).ToList(),
            Parked = pcFile.Parked!.Select(i => i.Id == G(30) ? i with { DoneAt = tp, EditedAt = tp } : i).ToList(),
            Categories = pcFile.Categories,
            AutoSaved = pcFile.AutoSaved,
        };
        DateTimeOffset tr = now.AddMinutes(6);
        TaskLists afterPhone = Norm(TaskListRules.MergeFile(P, phoneSync, self, tr, zone, 3)!, self, tr);
        Check("phone round trip: the phone's title edit lands; the highlight, number and due date it can't carry stay",
            In(afterPhone, G(20)) is { Title: "phone title", Highlight: true } p20 && p20.Number == In(P, G(20))!.Number && p20.DueOn == new DateOnly(2026, 11, 20));
        Check("phone round trip: tick -> History, delete -> tombstone, new item -> task from the phone with a number",
            !In(afterPhone, G(30))!.IsLive && afterPhone.Log.Any(e => e.Id == G(30) && e.Entry.IsLive) && !In(afterPhone, G(12))!.IsLive
            && In(afterPhone, G(700)) is { IsLive: true, Origin: TaskOrigins.FromPhone } n700 && n700.Number is { Temporary: false });
        HashSet<Guid> touched = [G(12), G(20), G(30), G(700)];
        var unchangedBefore = P.Tasks.Where(t => !touched.Contains(t.Id)).OrderBy(t => t.Id).Select(t => J(t)).ToList();
        var unchangedAfter = afterPhone.Tasks.Where(t => !touched.Contains(t.Id)).OrderBy(t => t.Id).Select(t => J(t)).ToList();
        Check("phone round trip: every other task is exactly as it was (Next stays Next without the marker)", unchangedBefore.SequenceEqual(unchangedAfter) && In(afterPhone, G(22))!.Bin == TaskBin.Next,
            $"{unchangedBefore.Count} vs {unchangedAfter.Count}");
        SyncFile pcFile2 = TaskListRules.WithParts(BaseFile(self, "pc", tr), afterPhone, tr, zone);
        SyncFile phoneEcho = BaseFile(phone, "phone", tr) with
        {
            NextTasks = pcFile2.NextTasks, Later = pcFile2.Later!.Select(i => i with { Bin = null }).ToList(), Parked = pcFile2.Parked, Categories = pcFile2.Categories, AutoSaved = pcFile2.AutoSaved,
        };
        TaskLists echoed = Norm(TaskListRules.MergeFile(afterPhone, phoneEcho, self, tr.AddMinutes(1), zone, 3)!, self, tr.AddMinutes(1));
        Check("phone round trip: the phone echoing the PC's file back changes nothing", Sig(echoed) == Sig(afterPhone));
        SyncFile oldPhone = BaseFile(phone, "phone", tr) with { NextTasks = pcFile2.NextTasks!.Select(i => i.Id == G(10) ? i with { Note = null, EstimateMinutes = null, PlannedFor = null, Title = "renamed on an old phone", EditedAt = tr } : i).ToList() };
        TaskLists afterOld = Norm(TaskListRules.MergeFile(afterPhone, oldPhone, self, tr.AddMinutes(1), zone, 3)!, self, tr.AddMinutes(1));
        Check("phone round trip: a phone older than ADR 50 (no later part) can't clear the note, estimate or plan",
            In(afterOld, G(10)) is { Title: "renamed on an old phone", Note: "secret note", EstimateMinutes: 25 } o10 && o10.PlannedFor == plan);

        // New-build PC <-> PC: B starts empty, takes A's file, both edit the same task (different fields), B adds one.
        DateTimeOffset ta = now.AddMinutes(10);
        SyncFile fileA = TaskListRules.WithParts(BaseFile(self, "pc", ta), afterPhone, ta, zone);
        TaskLists B0 = TaskListRules.Normalize(TaskListRules.MergeFile(TaskLists.Empty, fileA, otherPc, ta, zone, 3)!, otherPc, self, ta);
        Check("PC<->PC: a new PC takes the whole task list from the other's file (live tasks and History equal)",
            B0.Tasks.Where(t => t.Task.IsLive).OrderBy(t => t.Id).Select(t => J(t)).SequenceEqual(afterPhone.Tasks.Where(t => t.Task.IsLive && t.Task.LocalTo is null).OrderBy(t => t.Id).Select(t => J(t)))
            && B0.Log.Count(e => e.Entry.IsLive) == afterPhone.Log.Count(e => e.Entry.IsLive));
        DateTimeOffset tb = ta.AddMinutes(1);
        SyncNextTask bN2 = TaskFacadeLists.Draft(B0, tb).Single(i => i.Id == G(11));
        TaskLists B1 = TaskListRules.Normalize(TaskListRules.ApplyLocal(B0, OldTaskFields.Empty with
        {
            NextTasks = [bN2 with { Title = "title from B", EditedAt = SharedListMerge.NextStamp(tb, bN2) }],
            Later = [new SyncLaterItem(G(800), "added on B", null, null, null, null, null, null, tb, null, 9_000_000)],
        }, otherPc, tb, zone, 3, null), otherPc, self, tb);
        Check("PC<->PC: the non-numbering PC gives a temporary number", In(B1, G(800))!.Number is { Temporary: true });
        SyncNextTask aN2 = TaskFacadeLists.Draft(afterPhone, tb).Single(i => i.Id == G(11));
        TaskLists A2 = Local(afterPhone, OldTaskFields.Empty with { NextTasks = [aN2 with { Note = "note from A", EditedAt = SharedListMerge.NextStamp(tb, aN2) }] }, tb);
        DateTimeOffset tm = tb.AddMinutes(1);
        TaskLists A3 = Norm(TaskListRules.MergeFile(A2, TaskListRules.WithParts(BaseFile(otherPc, "pc", tm), B1, tm, zone), self, tm, zone, 3)!, self, tm);
        TaskLists B2 = TaskListRules.Normalize(TaskListRules.MergeFile(B1, TaskListRules.WithParts(BaseFile(self, "pc", tm), A3, tm, zone), otherPc, tm, zone, 3)!, otherPc, self, tm);
        Check("PC<->PC: both edits of one task survive (title from B, note from A), on both PCs",
            In(A3, G(11)) is { Title: "title from B", Note: "note from A" } && In(B2, G(11)) is { Title: "title from B", Note: "note from A" });
        Check("PC<->PC: the numbering PC makes B's number final, and B takes it", In(A3, G(800))!.Number is { Temporary: false } fa && In(B2, G(800))!.Number == fa);
        Check("PC<->PC: after one exchange each way both PCs hold the same live tasks (but A's own local item)",
            A3.Tasks.Where(t => t.Task.IsLive && t.Task.LocalTo is null).OrderBy(t => t.Id).Select(t => J(t.Task)).SequenceEqual(B2.Tasks.Where(t => t.Task.IsLive).OrderBy(t => t.Id).Select(t => J(t.Task))));
        TaskLists A4 = Norm(TaskListRules.MergeFile(A3, TaskListRules.WithParts(BaseFile(otherPc, "pc", tm), B2, tm, zone), self, tm.AddMinutes(1), zone, 3)!, self, tm.AddMinutes(1));
        Check("PC<->PC: a second exchange changes nothing", Sig(A4) == Sig(A3));

        // ---------- M2 fix round: a renamed label isn't undone by an old name ----------
        DateTimeOffset tf = now.AddMinutes(30);
        SyncFile staleWork = BaseFile(phone, "phone", tf) with
        {
            NextTasks = [new SyncNextTask(G(900), "old phone item", null, "Work", "#2563EB", null, tf, null, 77)],
            Categories = [new SyncCategory("Work", "#2563EB", tf)],
        };
        TaskLists R1 = Norm(TaskListRules.MergeFile(K1, staleWork, self, tf, zone, 3)!, self, tf);
        TaskLabel? jobLabel = R1.Labels.Select(l => l.Label).FirstOrDefault(l => l.Id == TaskLabel.IdFor("work"));
        TaskLabel? workAgain = R1.Labels.Select(l => l.Label).FirstOrDefault(l => l.IsLive && l.Name == "Work");
        Check("label rename: an old item and category still naming 'Work' leave 'Job' as it is",
            jobLabel is { IsLive: true, Name: "Job" } && jobLabel.EditedAt == K1.Labels.Single(l => l.Id == TaskLabel.IdFor("work")).Label.EditedAt, J(jobLabel));
        Check("label rename: 'Work' comes back as a separate label (the name's numbered id), with the old item in it; Job's tasks stay in Job",
            workAgain is not null && workAgain.Id == TaskLabel.IdFor("Work#2") && In(R1, G(900))!.LabelId == workAgain.Id && In(R1, G(10))!.LabelId == TaskLabel.IdFor("work"));
        TaskLists R2 = Norm(TaskListRules.MergeFile(K1, staleWork, otherPc, tf, zone, 3)!, otherPc, tf);
        Check("label rename: another device reading the same file makes the same separate label (same id)",
            R2.Labels.Any(l => l.Label.IsLive && l.Label.Name == "Work" && l.Id == workAgain?.Id));
        Check("label rename: reading the file again changes nothing", Sig(Norm(TaskListRules.MergeFile(R1, staleWork, self, tf.AddMinutes(1), zone, 3)!, self, tf.AddMinutes(1))) == Sig(R1));
        SyncFile staleHome = BaseFile(phone, "phone", tf) with { NextTasks = [new SyncNextTask(G(901), "home again", null, "Home", "#16A34A", null, tf, null, 78)] };
        TaskLists R3 = Norm(TaskListRules.MergeFile(K2, staleHome, self, tf, zone, 3)!, self, tf);
        Check("label rename: a deleted label's name used later brings that label back (same id), not a new one",
            R3.Labels.Single(l => l.Id == TaskLabel.IdFor("home")).Label is { IsLive: true, Name: "Home" } && In(R3, G(901))!.LabelId == TaskLabel.IdFor("home")
            && R3.Labels.Count(l => l.Label.IsLive && l.Label.Name == "Home") == 1);
        (TaskLists R4, Dictionary<Guid, Guid> ids4) = TaskCategoryEdits.Apply(K1, TaskFacadeLists.Categories(K1.Labels, ids1).Append(new TaskCategory(G(610), "Work", "#DC2626")).ToList(), ids1, self, tf, null);
        Check("label rename: a new 'Work' category made on this PC after the rename gets the same numbered id",
            R4.Labels.Any(l => l.Id == TaskLabel.IdFor("Work#2") && l.Label is { IsLive: true, Name: "Work" }) && ids4[TaskLabel.IdFor("Work#2")] == G(610)
            && R4.Labels.Single(l => l.Id == TaskLabel.IdFor("work")).Label.Name == "Job");

    }
}
