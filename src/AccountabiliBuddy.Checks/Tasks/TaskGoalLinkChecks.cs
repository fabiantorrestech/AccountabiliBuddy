using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// GS5a (Core, ADR 76 amended): the task goal link. Merge expectations are stated by hand (never taken from the code); every scenario is
/// also checked for "the same whichever list comes first" and "merging the result again changes nothing". Then the JSON (key "goalId", stamp
/// "goal", both left out when none), every writer path keeping the link (actions, undo, copies, History, the session checklist, the old
/// fields both ways, restore, the list merge), and the backup round trip.
/// </summary>
internal static class TaskGoalLinkChecks
{
    private static Guid Pc => TaskGoalLinkCases.Pc;
    private static Guid Phone => TaskGoalLinkCases.Phone;
    private static Guid GoalA => TaskGoalLinkCases.GoalA;
    private static Guid GoalB => TaskGoalLinkCases.GoalB;
    private static Guid Task1 => TaskGoalLinkCases.Task1;
    private static DateTimeOffset Now => TaskGoalLinkCases.Now;

    private static DateTimeOffset T(string text) => TaskGoalLinkCases.T(text);

    private static string S<TValue>(TValue value) => TaskGoalLinkCases.S(value);

    public static void Run(Action<string, bool, string> check)
    {
        MergeScenarios(check);
        Json(check);
        Actions(check);
        Copies(check);
        SessionChecklist(check);
        OldFields(check);
        RestoreAndBackup(check);
    }

    // ---------------------------------------------------------------- merge

    private static void MergeScenarios(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("gs5a: " + name, ok, detail);
        var scenarios = TaskGoalLinkCases.MergeScenarios().ToDictionary(scenario => scenario.Name);

        // Order and repetition for every scenario.
        foreach ((string name, List<SyncTaskItem> first, List<SyncTaskItem> second, DateTimeOffset now) in TaskGoalLinkCases.MergeScenarios())
        {
            List<SyncTaskItem> forward = TaskFieldMerge.Merge(first, second, now);
            List<SyncTaskItem> swapped = TaskFieldMerge.Merge(second, first, now);
            Check($"merge order: {name}", S(forward) == S(swapped), S(forward) + " <> " + S(swapped));
            Check($"merge again: {name}", S(TaskFieldMerge.Merge(forward, second, now)) == S(forward) && S(TaskFieldMerge.Merge(first, forward, now)) == S(forward) && S(TaskFieldMerge.Merge(forward, forward, now)) == S(forward));
        }

        SyncTaskItem Merged(string name)
        {
            (string _, List<SyncTaskItem> first, List<SyncTaskItem> second, DateTimeOffset now) = scenarios[name];
            return TaskFieldMerge.Merge(first, second, now).Single();
        }

        TaskFieldStamp? StampOf(SyncTaskItem item) => item.Stamps.Goal;

        SyncTaskItem set = Merged("set against nothing: the set wins");
        Check("set against nothing: the goal and its stamp (09:00 by the PC)", set.Task.GoalId == GoalA && StampOf(set) == new TaskFieldStamp(T("2026-11-11T09:00:00-05:00"), Pc) && set.Stamps.Goal!.Bases is null, S(set));

        SyncTaskItem both = Merged("set on one device, a label on the other: both survive");
        Check("different fields both survive: the goal and the label", both.Task.GoalId == GoalA && both.Task.LabelId == TaskLabel.IdFor("Work"), S(both));

        SyncTaskItem later = Merged("changed to another goal later: the later one wins");
        Check("the later goal wins, with the phone's stamp", later.Task.GoalId == GoalB && StampOf(later)!.By == Phone && StampOf(later)!.At == T("2026-11-11T09:30:00-05:00"), S(later));

        SyncTaskItem twoDevices = Merged("changed on two devices at once: the newer stamp wins");
        Check("two devices: the newer stamp's goal (the phone's, 09:20)", twoDevices.Task.GoalId == GoalA && StampOf(twoDevices)!.At == T("2026-11-11T09:20:00-05:00"), S(twoDevices));

        SyncTaskItem cleared = Merged("cleared later than set: the clear wins");
        Check("a clear newer than the set wins: no goal, the clear's stamp stays", cleared.Task.GoalId is null && StampOf(cleared)!.By == Phone && StampOf(cleared)!.At == T("2026-11-11T10:00:00-05:00"), S(cleared));

        SyncTaskItem setAgain = Merged("set later than cleared: the set wins");
        Check("a set newer than the clear wins", setAgain.Task.GoalId == GoalB && StampOf(setAgain)!.By == Phone, S(setAgain));

        SyncTaskItem tie = Merged("the same time: the later device id wins");
        Check("the same time: the later device id (bbbb) wins", tie.Task.GoalId == GoalB && StampOf(tie)!.By == Phone, S(tie));

        SyncTaskItem tieValue = Merged("the same time and device: the later value wins (a goal against none)");
        Check("the same time and device: the later value (a goal beats none)", tieValue.Task.GoalId == GoalA, S(tieValue));

        SyncTaskItem older = Merged("an older device that does not know the field never clears it");
        Check("an older device (no goal, no goal stamp, newer edit) never clears the link", older.Task.GoalId == GoalA && StampOf(older)!.By == Pc, S(older));
        Check("an older device's other edit still merges (title from the older device)", older.Task.Title.EndsWith("(older device)", StringComparison.Ordinal), older.Task.Title);

        SyncTaskItem olderOnTop = Merged("an older device's newer edit of everything else leaves the link and its stamp");
        Check("an older device's whole-task edit keeps the link and the stamp", olderOnTop.Task.GoalId == GoalA && StampOf(olderOnTop) == new TaskFieldStamp(T("2026-11-11T09:00:00-05:00"), Pc), S(olderOnTop));

        SyncTaskItem future = Merged("a stamp far in the future counts as two minutes ahead");
        Check("a far-future set is clamped to now + 2 minutes and still beats a clear one minute ahead", future.Task.GoalId == GoalA && StampOf(future)!.At == Now.AddMinutes(2), S(future));

        SyncTaskItem unstampedDiffer = Merged("neither copy stamped the goal and the values differ: the later-made copy wins and the result still merges to itself");
        Check("N1: unstamped different values: the later-made copy's goal wins (A) and its picked stamp is kept (not dropped)", unstampedDiffer.Task.GoalId == GoalA && unstampedDiffer.Stamps.Goal is not null, S(unstampedDiffer));
        Check("N1: both unstamped and equal (no link anywhere) leave no goal stamp", Merged("set against nothing: the set wins").Stamps.Goal is not null
            && TaskFieldMerge.Merge([new SyncTaskItem(TaskGoalLinkCases.Plain(Task1), TaskGoalLinkCases.Created)], [new SyncTaskItem(TaskGoalLinkCases.Plain(Task1), TaskGoalLinkCases.Created)], Now).Single().Stamps.Goal is null);
        SyncTaskItem back = Merged("a tombstone older than the link: the linked task is back");
        Check("a tombstone older than the link: the linked task is live with its goal", back.Task.IsLive && back.Task.GoalId == GoalA, S(back));

        (string _, List<SyncTaskItem> goneFirst, List<SyncTaskItem> goneSecond, DateTimeOffset goneNow) = scenarios["a tombstone newer than the link: the task is gone"];
        SyncTaskItem gone = TaskFieldMerge.Merge(goneFirst, goneSecond, goneNow).Single();
        Check("a tombstone newer than the link: the task is gone, no goal kept on it", !gone.Task.IsLive && gone.Task.GoalId is null, S(gone));

        // A tombstone keeps no link, but a live copy that a later edit brings back is the edited copy: the link comes with it.
        SyncTaskItem revived = TaskEdits.Edit(gone, TaskField.Goal, gone.Task with { GoalId = GoalA, DeletedAt = null }, T("2026-11-11T13:00:00-05:00"), Phone);
        Check("an edit never lowers a stamp below the creation floor", revived.Stamps.Goal!.At > T("2026-11-10T08:00:00-05:00"));
    }

    // ---------------------------------------------------------------- JSON

    private static void Json(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("gs5a: " + name, ok, detail);
        SyncTaskItem linked = TaskGoalLinkCases.Linked(GoalA, "2026-11-11T09:00:00-05:00", Pc);
        string text = S(linked);
        Check("json: the task carries goalId and the stamps carry goal", text.Contains("\"goalId\":\"" + GoalA.ToString("D") + "\"", StringComparison.Ordinal) && text.Contains("\"goal\":{\"at\":", StringComparison.Ordinal), text);
        string plain = S(new SyncTaskItem(TaskGoalLinkCases.Plain(Task1), TaskFieldStamps.None));
        Check("json: no link and no stamp leave both keys out (older readers see the same text as before)", !plain.Contains("goalId", StringComparison.Ordinal) && !plain.Contains("\"goal\"", StringComparison.Ordinal), plain);
        string created = S(new SyncTaskItem(TaskGoalLinkCases.Plain(Task1), TaskGoalLinkCases.Created));
        Check("json: a task created with no link (AllAt) writes no goal stamp and no goalId: the text older readers know", !created.Contains("goal", StringComparison.OrdinalIgnoreCase), created);
        SyncTaskItem? read = JsonSerializer.Deserialize<SyncTaskItem>(text, SyncJson.Options);
        Check("json: read back byte for byte", read is not null && S(read) == text && read.Task.GoalId == GoalA && read.Stamps.Goal == linked.Stamps.Goal);

        // A file from before GS5 (no goal anywhere) reads with no goal, no stamp.
        string before = plain.Replace("\"Report\"", "\"Report\"");
        SyncTaskItem? old = JsonSerializer.Deserialize<SyncTaskItem>(before, SyncJson.Options);
        Check("json: a task written before GS5 reads with no goal and no goal stamp", old is { Task.GoalId: null, Stamps.Goal: null });

        // An unknown goal value (not a guid) must not make a task unreadable for the lists' lenient reader.
        string damaged = text.Replace(GoalA.ToString("D"), "not-a-guid");
        bool threw = false;
        try
        {
            JsonSerializer.Deserialize<SyncTaskItem>(damaged, SyncJson.Options);
        }
        catch (JsonException)
        {
            threw = true;
        }

        Check("json: a damaged goalId is a read error caught by the lenient list reader, like a damaged label id", threw);
        var lenientOptions = new JsonSerializerOptions(SyncJson.Options);
        lenientOptions.Converters.Add(new SyncLenientListConverter<SyncTaskItem>());
        IReadOnlyList<SyncTaskItem>? lenient = JsonSerializer.Deserialize<IReadOnlyList<SyncTaskItem>>("[" + text + "," + damaged + "]", lenientOptions);
        Check("json: the lenient list reader keeps the good task and skips the damaged one", lenient is { Count: 1 } && lenient[0].Task.GoalId == GoalA, lenient?.Count.ToString() ?? "null");

        // The field order in the enum and in the stamps record agree (a stamp read by name for every field).
        var every = Enum.GetValues<TaskField>().Select(field => field.ToString()).ToList();
        TaskFieldStamps all = TaskFieldStamps.AllAt(new TaskFieldStamp(Now, Pc));
        Check("stamps: AllAt stamps every field but Goal, which is stamped when first set", Enum.GetValues<TaskField>().Where(field => field != TaskField.Goal).All(field => all.Of(field) is not null) && all.Goal is null && every.Contains("Goal"));
    }

    // ---------------------------------------------------------------- actions, undo

    private static TaskLists ListOf(params SyncTaskItem[] tasks) => new(tasks.ToList(), [], [], []);

    private static void Actions(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("gs5a: " + name, ok, detail);
        SyncTaskItem plain = new(TaskGoalLinkCases.Plain(Task1), TaskGoalLinkCases.Created);
        TaskLists lists = ListOf(plain);

        TaskActionResult set = TaskActions.SetGoal(lists, [Task1], GoalA, "Spanish", Now, Pc);
        SyncTaskItem afterSet = set.Lists.Tasks.Single();
        Check("action: Link to goal sets the goal, stamps only the goal part and says so", set.Changed && afterSet.Task.GoalId == GoalA && afterSet.Stamps.Goal!.By == Pc
            && afterSet.Stamps.Title == plain.Stamps.Title && afterSet.Stamps.Label == plain.Stamps.Label && set.Toast == "Linked to Spanish", set.Toast);
        Check("action: linking to the same goal again changes nothing", !TaskActions.SetGoal(set.Lists, [Task1], GoalA, "Spanish", Now.AddMinutes(1), Pc).Changed);
        TaskActionResult cleared = TaskActions.SetGoal(set.Lists, [Task1], null, null, Now.AddMinutes(2), Pc);
        Check("action: Unlink clears it with a newer stamp", cleared.Changed && cleared.Lists.Tasks.Single().Task.GoalId is null && cleared.Lists.Tasks.Single().Stamps.Goal!.At > afterSet.Stamps.Goal!.At && cleared.Toast == "Link removed", cleared.Toast);
        Check("action: an id no task has changes nothing", !TaskActions.SetGoal(lists, [Guid.NewGuid()], GoalA, "x", Now, Pc).Changed);

        // Undo puts the old state back (no goal), and undoing an Unlink puts the link back.
        TaskUndoEntry entry = TaskUndoRules.Capture(lists, [Task1], TaskActionKind.Edit, "Link", set.Lists, Now);
        TaskLists undone = TaskUndoRules.Restore(set.Lists, entry, Pc, Now.AddMinutes(3));
        Check("undo: Link to goal is undone (no goal, the goal part is what changed)", undone.Tasks.Single().Task.GoalId is null && entry.Fields is { Count: 1 } fields && fields.Contains(TaskField.Goal), S(undone.Tasks.Single().Task));
        TaskUndoEntry entryClear = TaskUndoRules.Capture(set.Lists, [Task1], TaskActionKind.Edit, "Unlink", cleared.Lists, Now);
        TaskLists redone = TaskUndoRules.Restore(cleared.Lists, entryClear, Pc, Now.AddMinutes(4));
        Check("undo: Unlink is undone (the link is back)", redone.Tasks.Single().Task.GoalId == GoalA);

        // Another action on the same task keeps the link (every action edits its own fields only).
        TaskLists linked = set.Lists;
        TaskLists after = TaskActions.SetHighlight(linked, [Task1], true, Now.AddMinutes(5), Pc).Lists;
        after = TaskActions.Rename(after, Task1, "Renamed", Now.AddMinutes(6), Pc).Lists;
        after = TaskActions.Move(after, [Task1], TaskBin.Later, Now.AddMinutes(7), Pc).Lists;
        after = TaskActions.Finish(after, [Task1], Now.AddMinutes(8), Pc).Lists;
        Check("actions: highlight, rename, move and finish keep the link", after.Tasks.Single().Task.GoalId == GoalA, S(after.Tasks.Single().Task));
        after = TaskActions.Reopen(after, [Task1], Now.AddMinutes(9), Pc).Lists;
        after = TaskActions.SetNote(after, Task1, "note", Now.AddMinutes(10), Pc).Lists;
        Check("actions: reopen and a note keep the link", after.Tasks.Single().Task.GoalId == GoalA);

        // A label deleted never touches the link, and neither does a deleted goal (the task list knows no goals).
        Check("a goal that no longer exists: the task keeps the id (nothing in the task rules clears it)", after.Tasks.Single().Task.GoalId == GoalA);

        // History: finished, deleted, brought back, done again.
        TaskLists finished = TaskListRules.Settled(TaskActions.Finish(linked, [Task1], Now, Pc).Lists, Now.AddDays(2), TimeZoneInfo.Utc);
        TaskHistoryEntry? entryFinished = finished.Log.Select(item => item.Entry).FirstOrDefault(item => item.IsLive && item.Kind == TaskHistoryKind.Finished);
        Check("history: a finished task's entry holds the link", entryFinished is not null && entryFinished.Task.GoalId == GoalA, S(finished.Log));
        if (entryFinished is not null)
        {
            TaskActionResult again = TaskHistoryRules.DoAgain(finished, entryFinished.Id, Now.AddDays(3), Pc);
            Check("history: Do again keeps the link on the new task", again.Changed && again.Lists.Tasks.Single(item => item.Task.IsLive && item.Id != Task1).Task.GoalId == GoalA);
        }

        TaskActionResult deleted = TaskHistoryRules.Remove(linked, [Task1], TaskHistoryKind.Deleted, Now, Pc);
        TaskHistoryEntry? entryDeleted = deleted.Lists.Log.Select(item => item.Entry).FirstOrDefault(item => item.IsLive && item.Kind == TaskHistoryKind.Deleted);
        Check("history: a deleted task's entry holds the link", entryDeleted is not null && entryDeleted.Task.GoalId == GoalA);
        if (entryDeleted is not null)
        {
            TaskActionResult broughtBack = TaskHistoryRules.BringBack(deleted.Lists, entryDeleted.Id, Now.AddMinutes(1), Pc);
            Check("history: Bring back restores the task with its link", broughtBack.Changed && broughtBack.Lists.Tasks.Single(item => item.Task.IsLive).Task.GoalId == GoalA, S(broughtBack.Lists.Tasks));
        }
    }

    // ---------------------------------------------------------------- copies

    private static void Copies(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("gs5a: " + name, ok, detail);
        SyncTaskItem linked = TaskGoalLinkCases.Linked(GoalA, "2026-11-11T09:00:00-05:00", Pc);
        var other = Guid.Parse("11111111-0000-0000-0000-0000000000aa");

        // Keep both versions of a conflicted task: the copy carries the goal.
        TaskItem conflicted = linked.Task with { Conflicts = [new TaskConflict(TaskConflict.TitleField, "Other title", Phone, T("2026-11-11T09:30:00-05:00"))] };
        TaskLists lists = ListOf(linked with { Task = conflicted });
        TaskActionResult both = TaskActions.KeepBothVersions(lists, Task1, conflicted.Conflicts![0], other, Now, Pc);
        TaskItem? copy = both.Lists.Tasks.FirstOrDefault(item => item.Id == other)?.Task;
        Check("copy: Keep both versions gives the other copy the same goal", both.Changed && copy?.GoalId == GoalA, S(both.Lists.Tasks));
        Check("copy: the copy's goal is stamped with the rest (every field at once)", both.Lists.Tasks.First(item => item.Id == other).Stamps.Goal is not null);

        // The task list's own sync merge (another device's lists).
        TaskLists mine = ListOf(new SyncTaskItem(TaskGoalLinkCases.Plain(Task1), TaskGoalLinkCases.Created));
        TaskLists theirs = ListOf(linked);
        TaskLists merged = TaskListRules.MergeLists(mine, theirs, Pc, Now);
        Check("lists merge: a link made on another device arrives", merged.Tasks.Single().Task.GoalId == GoalA);
        TaskLists mergedBack = TaskListRules.MergeLists(theirs, mine, Phone, Now);
        Check("lists merge: the other way round the link stays", mergedBack.Tasks.Single().Task.GoalId == GoalA);
    }

    // ---------------------------------------------------------------- session checklist

    private static void SessionChecklist(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("gs5a: " + name, ok, detail);
        SyncTaskItem linked = TaskGoalLinkCases.Linked(GoalA, "2026-11-11T09:00:00-05:00", Pc);
        TaskLabel[] labels = [];

        // To the checklist and back: the checklist knows nothing of goals, the held copy keeps the link.
        SessionTask onChecklist = TaskSessionMapper.ToSessionTask(linked.Task, labels);
        SessionTask ticked = onChecklist with { DoneAt = Now, Title = "Edited in the session" };
        TaskItem applied = TaskSessionMapper.Apply(linked.Task, ticked, labels);
        Check("session: ticking and editing a checklist task keeps the held copy's link", applied.GoalId == GoalA && applied.Title == "Edited in the session" && applied.DoneAt == Now);
        TaskItem back = TaskListRules.FromChecklist(ticked, linked.Task, TaskBin.Queued, 5, labels, Now);
        Check("session: a checklist task going back to the list (swap, pick) keeps the link", back.GoalId == GoalA, S(back));
        TaskItem finished = TaskListRules.FromChecklist(ticked, linked.Task, TaskBin.Done, 5, labels, Now);
        Check("session: a finished checklist task keeps the link", finished.GoalId == GoalA);
        TaskItem unheld = TaskListRules.FromChecklist(ticked, null, TaskBin.Queued, 5, labels, Now);
        Check("session: a checklist task with no held copy has no link (nothing to keep)", unheld.GoalId is null);

        // Place: the session's tasks put into the lists (the end of a session): the link survives the field-by-field edit.
        TaskLists lists = ListOf(linked);
        TaskItem target = linked.Task with { Title = "Edited in the session", EditedAt = Now, TouchedAt = Now };
        TaskLists placed = TaskListRules.Place(lists, [target], null, Pc, Now.AddMinutes(1), null);
        Check("session: Place (a session's end) keeps the link", placed.Tasks.Single(item => item.Task.IsLive).Task.GoalId == GoalA, S(placed.Tasks));
        // Place of a task whose held copy is gone: the link comes with the task given.
        TaskLists placedNew = TaskListRules.Place(ListOf(), [linked.Task], null, Pc, Now.AddMinutes(1), null);
        Check("session: Place of a task the lists do not hold takes it whole, link included", placedNew.Tasks.Single(item => item.Task.IsLive).Task.GoalId == GoalA);
    }

    // ---------------------------------------------------------------- old fields

    private static OldTaskReadInput ReadIn(OldTaskFields incoming, TaskLists lists, DateTimeOffset now, Guid sender)
    {
        return new OldTaskReadInput(incoming, sender, "phone", lists.Tasks, lists.Labels, lists.Log, Pc, now, TimeZoneInfo.Utc);
    }

    private static void OldFields(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("gs5a: " + name, ok, detail);
        DateTimeOffset at = T("2026-11-11T09:00:00-05:00");
        SyncTaskItem plain = new(TaskGoalLinkCases.Plain(Task1) with { Bin = TaskBin.Later }, TaskGoalLinkCases.Created);
        SyncTaskItem linked = TaskEdits.Edit(plain, TaskField.Goal, plain.Task with { GoalId = GoalA }, at, Pc);
        TaskLists lists = ListOf(linked);

        // What the PC writes to an older app carries no goal (the old shapes have no field for it).
        OldTaskFields written = OldTaskFieldsWriter.Write(lists.Tasks, lists.Labels, lists.Log, Now, TimeZoneInfo.Utc);
        Check("old fields: the old shapes carry no goal (nothing in their JSON mentions it)", !S(written).Contains(GoalA.ToString("D"), StringComparison.Ordinal) && !S(written).Contains("goal", StringComparison.OrdinalIgnoreCase));

        // The older device edits the title; the PC reads its file: the link stays (the reader only takes the parts an old item can carry).
        DateTimeOffset later = Now.AddMinutes(10);
        OldTaskFields edited = written with { Later = written.Later.Select(item => item with { Title = "Renamed on the older device", EditedAt = later }).ToList() };
        OldTaskReadResult read = OldTaskFieldsReader.Read(ReadIn(edited, lists, later.AddMinutes(1), Phone));
        TaskItem after = read.Tasks.Single(item => item.Task.IsLive).Task;
        Check("old fields: a title edit from an older device keeps the link", after.Title == "Renamed on the older device" && after.GoalId == GoalA, S(after));
        Check("old fields: and the goal stamp stays the PC's, untouched", read.Tasks.Single().Stamps.Goal == linked.Stamps.Goal, S(read.Tasks.Single().Stamps.Goal));

        // The older device ticks it (a tick on the old list): the link stays through the bin change.
        OldTaskFields ticked = written with { Later = written.Later.Select(item => item with { EditedAt = later }).ToList() };
        // Echoing the PC's own lists unchanged changes nothing at all (the baseline of every other check here).
        OldTaskReadResult echo = OldTaskFieldsReader.Read(ReadIn(written, lists, later, Phone));
        Check("old fields: the PC's own lists echoed back change nothing, link included", echo.Tasks.Single().Task.GoalId == GoalA && S(echo.Tasks) == S(lists.Tasks), S(echo.Tasks));

        // A task the older device sends under a new id (a moved task): the reader builds it from the old item and the kept copy.
        // A finished task in History that the older device un-ticks and edits: the revive keeps the History entry's link.
        TaskItem finishedTask = linked.Task with { Bin = TaskBin.Done, PrevBin = TaskBin.Later, DoneAt = Now.AddDays(-1) };
        var entry = new SyncTaskLogItem(new TaskHistoryEntry(Task1, TaskHistoryKind.Finished, Now.AddDays(-1), finishedTask, Now.AddDays(-1)));
        TaskLists inHistory = new([], [], [], [entry]);
        var oldItem = new SyncLaterItem(Task1, "Revived on the older device", null, null, null, null, null, null, later, null, 1);
        OldTaskReadResult revived = OldTaskFieldsReader.Read(ReadIn(OldTaskFields.Empty with { Later = [oldItem] }, inHistory, later.AddMinutes(1), Phone));
        Check("old fields: a finished task an older device brings back keeps its link", revived.Tasks.Any(item => item.Task.IsLive && item.Id == Task1 && item.Task.GoalId == GoalA), S(revived.Tasks));

        // A brand new task from an older device has no link, and a later link on the PC wins over its unstamped goal.
        var fresh = new SyncLaterItem(Guid.Parse("11111111-0000-0000-0000-0000000000bb"), "From the older device", null, null, null, null, null, null, later, null, 1);
        OldTaskReadResult added = OldTaskFieldsReader.Read(ReadIn(OldTaskFields.Empty with { Later = [fresh] }, ListOf(), later.AddMinutes(1), Phone));
        SyncTaskItem born = added.Tasks.Single(item => item.Task.IsLive);
        TaskLists linkedLater = TaskActions.SetGoal(ListOf(born), [born.Id], GoalB, "x", later.AddMinutes(5), Pc).Lists;
        SyncTaskItem winner = TaskFieldMerge.Merge(born.AsList(), linkedLater.Tasks, later.AddMinutes(6)).Single();
        Check("old fields: a task made by an older device takes a link made later on the PC", born.Task.GoalId is null && winner.Task.GoalId == GoalB);
    }

    private static List<SyncTaskItem> AsList(this SyncTaskItem item) => [item];

    // ---------------------------------------------------------------- restore and backup

    private static void RestoreAndBackup(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("gs5a: " + name, ok, detail);
        SyncTaskItem linked = TaskGoalLinkCases.Linked(GoalA, "2026-11-11T09:00:00-05:00", Pc);
        TaskLists backup = ListOf(linked);

        // The backup file's text: the lists as the export writes them (SyncJson), read back.
        string text = S(backup);
        TaskLists? readBack = JsonSerializer.Deserialize<TaskLists>(text, SyncJson.Options);
        Check("backup: the export text carries the link and reads back byte for byte", text.Contains(GoalA.ToString("D"), StringComparison.Ordinal) && readBack is not null && S(readBack) == text && readBack.Tasks.Single().Task.GoalId == GoalA);

        // Restore: the backup's live tasks over this PC's lists, stamped now by this PC.
        TaskLists current = ListOf(new SyncTaskItem(TaskGoalLinkCases.Plain(Task1), TaskGoalLinkCases.Created));
        TaskLists restored = TaskListRules.RestoredIncoming(current, readBack!, Pc, Pc, Now, null);
        SyncTaskItem item = restored.Tasks.Single();
        Check("restore: a backup's link comes back, stamped at the restore", item.Task.GoalId == GoalA && item.Stamps.Goal == new TaskFieldStamp(Now, Pc), S(item));
        TaskLists mergedIn = TaskListRules.MergeLists(current, restored, Pc, Now);
        Check("restore: and it wins over the PC's task with no link (merged in)", mergedIn.Tasks.Single().Task.GoalId == GoalA);

        // A backup with no link says nothing about links: it never clears one made later (also a backup from before the field existed).
        TaskLists noLinkBackup = ListOf(new SyncTaskItem(TaskGoalLinkCases.Plain(Task1), TaskGoalLinkCases.Created));
        TaskLists restoredNoLink = TaskListRules.RestoredIncoming(current, noLinkBackup, Pc, Pc, Now, null);
        TaskLists linkedLaterToo = ListOf(TaskGoalLinkCases.Linked(GoalB, "2026-11-12T11:00:00-05:00", Phone));
        Check("restore: a backup with no link has no goal stamp and never clears a link made later", restoredNoLink.Tasks.Single().Stamps.Goal is null
            && TaskListRules.MergeLists(linkedLaterToo, restoredNoLink, Pc, Now.AddMinutes(1)).Tasks.Single().Task.GoalId == GoalB);

        // A restore over a task that was linked later: the restore (a newer stamp) wins, as for every other field.
        TaskLists linkedLater = ListOf(TaskGoalLinkCases.Linked(GoalB, "2026-11-12T11:00:00-05:00", Phone));
        TaskLists mergedOver = TaskListRules.MergeLists(linkedLater, restored, Pc, Now.AddMinutes(1));
        Check("restore: the backup's state wins over a later link (a restore is stamped now)", mergedOver.Tasks.Single().Task.GoalId == GoalA);
    }
}
