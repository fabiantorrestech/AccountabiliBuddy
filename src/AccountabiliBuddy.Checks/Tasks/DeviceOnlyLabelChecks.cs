using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// LB1a (Core, ADR 89): device-only labels and tags. "Only on" merges on its own stamp, the same name on two devices is shared by them, a
/// revive is shared, a removed device's labels are shared at display (nothing written), tag scopes merge and tombstone, every writer keeps
/// the hidden labels and tags, an older file without the part leaves the scopes alone, the part is last in the file and never in a QR file or
/// the kept copy, and search finds nothing hidden. Each expected value is stated here by hand, case by case; the same cases are the
/// parity fixtures (DeviceOnlyLabelCases) the Kotlin checks read.
/// </summary>
internal static class DeviceOnlyLabelChecks
{
    private static readonly Guid A = DeviceOnlyLabelCases.DevA;
    private static readonly Guid B = DeviceOnlyLabelCases.DevB;
    private static readonly Guid C = DeviceOnlyLabelCases.DevC;
    private static readonly Guid D = DeviceOnlyLabelCases.DevD;

    private sealed record OldReaderFile(int FormatVersion, SyncDeviceCard Device, IReadOnlyList<SyncSession> Sessions, IReadOnlyList<SyncDrift> Drift, SyncDayPlan? DayPlan, IReadOnlyList<SyncDocument> Documents);

    private static string Text(IEnumerable<Guid>? ids) => ids is null ? "shared" : string.Join(",", ids.Select(id => id.ToString("D")[..1]));

    public static void Run(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("lb1a: " + name, ok, detail);
        DateTimeOffset T(int minutes) => DeviceOnlyLabelCases.T(minutes);
        SyncTaskLabel Only(TaskLabel label, int stamp, Guid by, params Guid[] devices) => new(label with { OnlyOn = devices, OnlyOnStamp = DeviceOnlyLabelCases.St(stamp, by) });
        List<SyncTaskLabel> Merge(string name) => DeviceOnlyLabelCases.LabelMerges.Where(c => c.Name == name).Select(c => DeviceOnlyLabelCases.MergedLabels(c.Held, c.Incoming, c.At)).Single();
        TaskLabel One(List<SyncTaskLabel> list) => list.Single(item => item.Label.Id == DeviceOnlyLabelCases.Work().Id).Label;
        string Where(TaskLabel label) => $"{Text(label.OnlyOn)}@{(label.OnlyOnStamp is { } s ? (int)(s.At - DeviceOnlyLabelCases.Now).TotalMinutes : "none")}";

        // ---- the label's own stamp
        TaskLabel survived = One(Merge("OnlyOn survives a newer whole-label edit made without the stamp"));
        Check("merge: OnlyOn survives a newer whole-label edit made without the stamp (and the edit's colour is kept)",
            survived.Color == "#E0322C" && Text(survived.OnlyOn) == "a" && survived.OnlyOnStamp!.At == T(-100) && survived.EditedAt == T(-50), Where(survived));
        TaskLabel shared = One(Merge("a stamped make-shared beats an older stamped list"));
        Check("merge: a stamped make-shared beats an older stamped list", shared.OnlyOn is null && shared.OnlyOnStamp!.At == T(-50), Where(shared));
        TaskLabel joined = One(Merge("two devices' same-name device-only: the later stamped list (the join) wins, both devices in it"));
        Check("merge: two devices' same-name device-only: both devices in the label's list, whichever order", Text(joined.OnlyOn) == "a,b", Where(joined));
        TaskLabel olderCopy = One(Merge("the later choice sits on the older copy of the label"));
        Check("merge: the later choice wins from the older copy; the newer record's name stays", olderCopy.Name == "Work (pc)" && Text(olderCopy.OnlyOn) == "b", Where(olderCopy) + " " + olderCopy.Name);
        Check("merge: the same time: the later device id", Text(One(Merge("the same time: the later device id")).OnlyOn) == "b");
        Check("merge: the same time and device: the later list text", Text(One(Merge("the same time and device: the later list text")).OnlyOn) == "c");
        Check("merge: shared against a list at the same time and device: the list (\"*\" sorts before ids)", Text(One(Merge("shared against a list at the same time and device")).OnlyOn) == "a");
        Check("merge: a far-future stamp counts as 2 minutes ahead (a later real stamp beats it)", Text(One(Merge("a far-future stamp counts as 2 minutes ahead")).OnlyOn) == "c", Where(One(Merge("a far-future stamp counts as 2 minutes ahead"))));
        Check("merge: a list in another order or with repeats is the same list", Text(One(Merge("a list in another order or with repeats is the same list")).OnlyOn) == "a,b");
        Check("merge: an unstamped list on a newer record is not taken over a stamped one", Text(One(Merge("an unstamped list on a newer record is not taken over a stamped one")).OnlyOn) == "a");
        Check("merge: an unstamped list alone follows the newest record", One(Merge("an unstamped list alone: the newest record decides (no stamp, no field of its own)")).OnlyOn is null);
        TaskLabel revived = One(Merge("a revived label is shared, stamped at the revive, over an old stale list"));
        Check("merge: a revive is shared, over a stale list stamped before it", revived.OnlyOn is null && revived.OnlyOnStamp!.At == T(-100), Where(revived));
        TaskLabel tomb = One(Merge("a tombstone newer than the edit deletes it; it keeps the stamp, not the list"));
        Check("merge: a tombstone keeps the stamp, not the list", !tomb.IsLive && tomb.OnlyOn is null && tomb.OnlyOnStamp!.At == T(-100), Where(tomb));
        Check("merge: a stale live copy with a list never revives a tombstone", !One(Merge("a stale live copy with a list never revives a tombstone")).IsLive);
        TaskLabel both = One(Merge("rings on and only on are chosen on their own, by their own stamps"));
        Check("merge: rings on and only on take different winners", Text(both.RingOn) == "a" && Text(both.OnlyOn) == "b", $"{Text(both.RingOn)} / {Text(both.OnlyOn)}");
        Check("merge: labels only one list has keep their own lists", Merge("labels only one list has are all kept; each keeps its own list").Count == 2);
        Check("merge: nothing on either side is nothing", Merge("both empty").Count == 0);

        // ---- who sees what
        Check("visible: shared everywhere", TaskScopes.IsVisible(null, B, null) && TaskScopes.IsShared(null, null) && TaskScopes.IsShared([], null));
        Check("visible: a list shows on the devices in it only", TaskScopes.IsVisible([A], A, null) && !TaskScopes.IsVisible([A], B, null));
        Check("visible: shared by two devices is shown on each, hidden on a third", TaskScopes.IsVisible([A, B], A, null) && TaskScopes.IsVisible([A, B], B, null) && !TaskScopes.IsVisible([A, B], C, null));
        Check("visible: a device not seen yet stays hidden", !TaskScopes.IsVisible([C], B, [D]));
        Check("visible: removed device -> the label is shared at display (all of its devices removed)", TaskScopes.IsVisible([A], B, [A]) && TaskScopes.IsShared([A], [A]));
        Check("visible: one of two removed: the other still holds it", !TaskScopes.IsVisible([A, D], B, [D]) && TaskScopes.IsVisible([A, D], A, [D]));
        Check("visible: a device with no id shows everything", TaskScopes.IsVisible([A], Guid.Empty, null));
        Check("visible: ids tidied", TaskScopes.Effective([A, A, Guid.Empty], null)!.SequenceEqual([A]) && TaskScopes.Normalized([Guid.Empty]) is null);
        var listed = new[] { DeviceOnlyLabelCases.Work(), DeviceOnlyLabelCases.Secret(A) };
        Check("visible: the picker's labels are the shown ones", TaskScopes.VisibleLabels(listed, B, null).Select(label => label.Name).SequenceEqual(["Work"]) && TaskScopes.VisibleLabels(listed, A, null).Count == 2 && TaskScopes.VisibleLabels(listed, B, [A]).Count == 2);
        Check("visible: a task whose label is hidden reads as No label (the label is kept)", TaskScopes.ShownLabel(listed[1].Id, listed, B, null) is null && TaskScopes.ShownLabel(listed[1].Id, listed, A, null) == listed[1].Id && TaskScopes.ShownLabel(listed[0].Id, listed, B, null) == listed[0].Id);
        SyncTagScope[] scopes = [DeviceOnlyLabelCases.Scope("secret", -10, A)];
        Check("visible: a tag is shared unless it has a live scope", TaskScopes.TagVisible("home", scopes, B, null) && !TaskScopes.TagVisible("Secret", scopes, B, null) && TaskScopes.TagVisible("secret", scopes, A, null) && TaskScopes.TagVisible("secret", [DeviceOnlyLabelCases.Gone("secret", -20, -10)], B, null) && TaskScopes.TagVisible("secret", scopes, B, [A]));
        Check("visible: shown tags", TaskScopes.ShownTags(["home", "secret"], scopes, B, null)!.SequenceEqual(["home"]) && TaskScopes.ShownTags(["secret"], scopes, B, null) is null);
        Check("ids: a tag's scope id is its own namespace, not the label's", TaskScopes.TagIdFor("Work") == TaskScopes.TagIdFor(" work ") && TaskScopes.TagIdFor("Work") != TaskLabel.IdFor("Work"));

        // ---- creating, joining, sharing
        (TaskLists addShared, Guid? sharedId) = DeviceOnlyLabelCases.AddResult(DeviceOnlyLabelCases.Adds[0]);
        Check("add: a new shared label has no list and no stamp (as before)", addShared.Labels.Single().Label.OnlyOn is null && addShared.Labels.Single().Label.OnlyOnStamp is null && sharedId is not null);
        (TaskLists addOnly, _) = DeviceOnlyLabelCases.AddResult(DeviceOnlyLabelCases.Adds[1]);
        Check("add: a new device-only label lists this device, stamped by it", Text(addOnly.Labels.Single().Label.OnlyOn) == "a" && addOnly.Labels.Single().Label.OnlyOnStamp!.By == A);
        (TaskLists addNoId, _) = DeviceOnlyLabelCases.AddResult(DeviceOnlyLabelCases.Adds[2]);
        Check("add: a device with no id can't be named: the label is shared", addNoId.Labels.Single().Label.OnlyOn is null);
        (TaskLists addDup, Guid? dupId) = DeviceOnlyLabelCases.AddResult(DeviceOnlyLabelCases.Adds[3]);
        Check("add: a name already shown here adds nothing", dupId is null && addDup.Labels.Count == 1 && addDup.Labels[0].Label.OnlyOn is null);
        (TaskLists addJoin, Guid? joinId) = DeviceOnlyLabelCases.AddResult(DeviceOnlyLabelCases.Adds[4]);
        TaskLabel joinedLabel = addJoin.Labels.Single().Label;
        Check("add: the same name made device-only on a second device joins the first: one label, both devices, stamped by the joiner",
            addJoin.Labels.Count == 1 && joinId == DeviceOnlyLabelCases.Work().Id && Text(joinedLabel.OnlyOn) == "a,b" && joinedLabel.OnlyOnStamp!.By == B && joinedLabel.Name == "Work", Where(joinedLabel));
        Check("add: and both devices see it", TaskScopes.LabelVisible(joinedLabel, A, null) && TaskScopes.LabelVisible(joinedLabel, B, null) && !TaskScopes.LabelVisible(joinedLabel, C, null));
        (TaskLists addBack, _) = DeviceOnlyLabelCases.AddResult(DeviceOnlyLabelCases.Adds[5]);
        Check("add: joined the other way round gives the same list", Text(addBack.Labels.Single().Label.OnlyOn) == "a,b");
        (TaskLists addShare, Guid? shareId) = DeviceOnlyLabelCases.AddResult(DeviceOnlyLabelCases.Adds[6]);
        Check("add: asked shared over a label hidden here: joined all the same, never made shared for everyone (BINDING: spec row and owner answer)",
            shareId is not null && Text(addShare.Labels.Single().Label.OnlyOn) == "a,b" && addShare.Labels.Single().Label.OnlyOnStamp!.By == B, Where(addShare.Labels.Single().Label));
        Check("add: a join leaves the whole label's edit time alone (a rename made at the same time can't be reverted by it)", addShare.Labels.Single().Label.EditedAt == DeviceOnlyLabelCases.Work().EditedAt && joinedLabel.EditedAt == DeviceOnlyLabelCases.Work().EditedAt);
        (TaskLists addRemoved, Guid? removedId) = DeviceOnlyLabelCases.AddResult(DeviceOnlyLabelCases.Adds[7]);
        Check("add: a removed device's label is shown here: Taken, nothing added", removedId is null && Text(addRemoved.Labels.Single().Label.OnlyOn) == "a");
        (TaskLists addRevive, _) = DeviceOnlyLabelCases.AddResult(DeviceOnlyLabelCases.Adds[8]);
        TaskLabel revivedLabel = addRevive.Labels.Single().Label;
        Check("add: a deleted label comes back shared, stamped at the revive, after the tombstone", revivedLabel.IsLive && revivedLabel.OnlyOn is null && revivedLabel.OnlyOnStamp is { } rs && rs.At > T(-50), Where(revivedLabel));
        Check("add: the revive wins over a stale copy that still holds the list",
            One(TaskLabelMerge.Merge(addRevive.Labels, [Only(DeviceOnlyLabelCases.Work(-400), -300, A, A)], T(0))).OnlyOn is null);
        (TaskLists addRevive2, _) = DeviceOnlyLabelCases.AddResult(DeviceOnlyLabelCases.Adds[9]);
        Check("add: a deleted label comes back device-only when asked", Text(addRevive2.Labels.Single().Label.OnlyOn) == "b");
        Check("add: a blank name adds nothing", DeviceOnlyLabelCases.AddResult(DeviceOnlyLabelCases.Adds[10]).Lists.Labels.Count == 0);
        Check("check name: a rename still sees a hidden label (no two live labels share a name); a new label does not",
            TaskLabelEdits.CheckName([DeviceOnlyLabelCases.Secret(A), new TaskLabel(TaskLabel.IdFor("Home"), "Home", "#E0322C", 3, T(-600))], TaskLabel.IdFor("Home"), "secret", B) == TaskLabelNameCheck.Taken
            && TaskLabelEdits.CheckName([DeviceOnlyLabelCases.Secret(A), new TaskLabel(TaskLabel.IdFor("Home"), "Home", "#E0322C", 3, T(-600))], null, "secret", B) == TaskLabelNameCheck.Fine,
            TaskLabelEdits.CheckName([DeviceOnlyLabelCases.Secret(A), new TaskLabel(TaskLabel.IdFor("Home"), "Home", "#E0322C", 3, T(-600))], TaskLabel.IdFor("Home"), "secret", B) + "/" + TaskLabelEdits.CheckName([DeviceOnlyLabelCases.Secret(A)], null, "secret", B));
        Check("check name: a label hidden here is not Taken; shown to its owner it is; after its device is removed it is",
            TaskLabelEdits.CheckName([DeviceOnlyLabelCases.Secret(A)], null, "secret", B) == TaskLabelNameCheck.Fine
            && TaskLabelEdits.CheckName([DeviceOnlyLabelCases.Secret(A)], null, "secret", A) == TaskLabelNameCheck.Taken
            && TaskLabelEdits.CheckName([DeviceOnlyLabelCases.Secret(A)], null, "secret", B, [A]) == TaskLabelNameCheck.Taken
            && TaskLabelEdits.CheckName([DeviceOnlyLabelCases.Secret(A)], null, "secret") == TaskLabelNameCheck.Taken);
        TaskLists setShared = DeviceOnlyLabelCases.SetResult(DeviceOnlyLabelCases.Sets[1]);
        Check("set: make shared clears the list with a stamp of its own", setShared.Labels.Single().Label.OnlyOn is null && setShared.Labels.Single().Label.OnlyOnStamp!.At > T(-100));
        TaskLists setSame = DeviceOnlyLabelCases.SetResult(DeviceOnlyLabelCases.Sets[2]);
        Check("set: the same list changes nothing", setSame.Labels.Single().Label.OnlyOnStamp!.At == T(-100));
        Check("set: a stamp ahead is followed just after it", DeviceOnlyLabelCases.SetResult(DeviceOnlyLabelCases.Sets[5]).Labels.Single().Label.OnlyOnStamp!.At == T(30).AddTicks(1));
        Check("set: shared when never chosen writes nothing; shared again changes nothing", DeviceOnlyLabelCases.SetResult(DeviceOnlyLabelCases.Sets[7]).Labels.Single().Label.OnlyOnStamp is null && DeviceOnlyLabelCases.SetResult(DeviceOnlyLabelCases.Sets[3]).Labels.Single().Label.OnlyOnStamp!.At == T(-100));
        Check("set: ids tidied", Text(DeviceOnlyLabelCases.SetResult(DeviceOnlyLabelCases.Sets[6]).Labels.Single().Label.OnlyOn) == "a,b");

        // ---- the Labels screen's category list never takes a hidden label off
        var withHidden = new TaskLists([], [new SyncTaskLabel(DeviceOnlyLabelCases.Work()), new SyncTaskLabel(DeviceOnlyLabelCases.Secret(A))], [], []);
        TaskCategory workCategory = new(Guid.NewGuid(), "Work", "#2F6BEA");
        (TaskLists kept, _) = TaskCategoryEdits.Apply(withHidden, [workCategory], new Dictionary<Guid, Guid>(), B, T(0), null);
        (TaskLists dropped, _) = TaskCategoryEdits.Apply(withHidden, [workCategory], new Dictionary<Guid, Guid>(), Guid.Empty, T(0), null);
        Check("categories: a hidden label isn't taken off when the shown categories are applied", kept.Labels.Count(item => item.Label.IsLive) == 2 && dropped.Labels.Count(item => item.Label.IsLive) == 1);

        // ---- tag scopes
        List<SyncTagScope> TagMerge(string name) => DeviceOnlyLabelCases.ScopeMerges.Where(c => c.Name == name).Select(c => TagScopeMerge.Merge(c.Held, c.Incoming, T(c.At)) ?? []).Single();
        Check("tags: the newer scope wins", TagMerge("the newer scope wins").Single() is { } w && Text(w.OnlyOn) == "a,b" && w.Name == "work");
        List<SyncTagScope> tagGone = TagMerge("a tombstone newer than the edit makes the tag shared; it holds no name or devices");
        Check("tags: a tombstone newer than the edit makes the tag shared and holds no name or devices", tagGone.Single().DeletedAt is not null && tagGone.Single().Name is null && tagGone.Single().OnlyOn is null);
        Check("tags: an edit newer than the tombstone brings the scope back", TagMerge("an edit newer than the tombstone brings the scope back").Single().DeletedAt is null);
        Check("tags: a tombstone and an edit at the same time: the deletion wins", TagMerge("a tombstone and an edit at the same time: the deletion wins").Single().DeletedAt is not null);
        Check("tags: two tags both stay", TagMerge("two tags both stay, in id order").Count == 2);
        Check("tags: a tombstone 29 days old is kept, 31 days goes", TagMerge("a tombstone 29 days old is kept").Count == 1 && TagMerge("a tombstone 31 days old goes").Count == 0);
        Check("tags: a time 2 hours ahead is taken as 2 minutes ahead", TagMerge("a time 2 hours ahead is taken as 2 minutes ahead").Single().EditedAt == T(2), TagMerge("a time 2 hours ahead is taken as 2 minutes ahead").Single().EditedAt.ToString("O"));
        Check("tags: a far-ahead scope loses to a later real edit", TagScopeMerge.Merge(TagMerge("a time 2 hours ahead is taken as 2 minutes ahead"), [DeviceOnlyLabelCases.Scope("Work", 3, B)], T(10))!.Single().EditedAt == T(3));
        Check("tags: nothing is none (null), so a device that never used scopes writes none", TagScopeMerge.Merge(null, null, T(0)) is null && TagScopeMerge.Merge([], [], T(0)) is null);
        Check("tags: different lists made at once: the merge alone gives the newest list whole (the rejoin after a MergeLists puts the loser back: see the rejoin checks)", Text(TagMerge("different lists made at once on two devices: the newest list wins whole").Single().OnlyOn) == "b");
        IReadOnlyList<SyncTagScope>? tagJoin = DeviceOnlyLabelCases.TagEditResult(DeviceOnlyLabelCases.TagEdits[1]);
        Check("tag edits: the same name on a second device joins: both devices", tagJoin!.Single() is { } j && Text(j.OnlyOn) == "a,b" && j.Name == "Work" && j.EditedAt > T(-100));
        Check("tag edits: already on this device changes nothing; make shared deletes the scope; none changes nothing",
            DeviceOnlyLabelCases.TagEditResult(DeviceOnlyLabelCases.TagEdits[2])!.Single().EditedAt == T(-100)
            && DeviceOnlyLabelCases.TagEditResult(DeviceOnlyLabelCases.TagEdits[3])!.Single().DeletedAt is not null
            && DeviceOnlyLabelCases.TagEditResult(DeviceOnlyLabelCases.TagEdits[4]) is { Count: 0 });
        Check("tag edits: a device with no id can't be named; a deleted scope comes back after its tombstone",
            DeviceOnlyLabelCases.TagEditResult(DeviceOnlyLabelCases.TagEdits[5]) is { Count: 0 }
            && DeviceOnlyLabelCases.TagEditResult(DeviceOnlyLabelCases.TagEdits[6])!.Single() is { DeletedAt: null } back && back.EditedAt > T(30));

        // ---- WithHidden: every writer keeps what the device can't see
        bool TagsAre(int index, string[] expected) => Tags(index) is { } got && got.SequenceEqual(expected);
        IReadOnlyList<string>? Tags(int index) => TaskScopes.WithHiddenTags(DeviceOnlyLabelCases.HiddenTags[index].ShownEdit, DeviceOnlyLabelCases.HiddenTags[index].Held, DeviceOnlyLabelCases.HiddenTags[index].Scopes, DeviceOnlyLabelCases.HiddenTags[index].Self, DeviceOnlyLabelCases.HiddenTags[index].Removed);
        Check("hidden tags: editing the shown tags keeps the hidden", TagsAre(0, ["home", "new", "secret"]), string.Join(",", Tags(0) ?? []));
        Check("hidden tags: clearing the shown tags leaves the hidden ones", TagsAre(1, ["secret"]));
        Check("hidden tags: nothing shown, nothing hidden: none", Tags(2) is null);
        Check("hidden tags: on its own device the tag is shown, so clearing removes it", Tags(3) is null);
        Check("hidden tags: a hidden tag the user typed counts as theirs, once", TagsAre(4, ["secret"]));
        Check("hidden tags: the scope's name matches without case", TagsAre(5, ["Secret"]));
        Check("hidden tags: a removed device's tag is shared: clearing removes it", Tags(6) is null);
        Check("hidden tags: a full list gives way for the hidden ones", Tags(7) is { } full && full.Count == TaskLabels.MaxPerTask && full.Contains("x") && full.Contains("y"), string.Join(",", Tags(7) ?? []));
        Check("hidden tags: no held tags and an edit", TagsAre(8, ["new"]));
        Check("hidden tags: a deleted scope shares the tag", Tags(9) is null);
        Guid? Label(int index) => TaskScopes.WithHiddenLabel(DeviceOnlyLabelCases.HiddenLabels[index].Chosen, DeviceOnlyLabelCases.HiddenLabels[index].Held, DeviceOnlyLabelCases.HiddenLabels[index].Labels, DeviceOnlyLabelCases.HiddenLabels[index].Self, DeviceOnlyLabelCases.HiddenLabels[index].Removed);
        Guid secretId = DeviceOnlyLabelCases.Secret().Id;
        Check("hidden label: a task shown as No label keeps its device-only label", Label(0) == secretId);
        Check("hidden label: a label chosen here replaces the hidden one (the user's act)", Label(1) == DeviceOnlyLabelCases.Work().Id);
        Check("hidden label: the owner clearing the label clears it; a shown label cleared is none; a removed device's is shown", Label(2) is null && Label(3) is null && Label(4) is null);
        Check("hidden label: a label that is gone or never set is none", Label(5) is null && Label(6) is null);

        // ---- the lists: a file without the part leaves the scopes alone
        var self = A;
        SyncTagScope held = DeviceOnlyLabelCases.Scope("Work", -100, A);
        var lists = new TaskLists([], [Only(DeviceOnlyLabelCases.Work(), -100, A, A)], [], [], null, [held]);
        SyncFile Base(SyncFile? from = null) => (from ?? new SyncFile(1, new SyncDeviceCard(B, "Phone", SyncDeviceCard.KindPhone, "0.1.77", DeviceOnlyLabelCases.Now, [SyncDeviceCard.MethodDrive], false, new Dictionary<Guid, DateTimeOffset>()), [], [], null, []));
        SyncFile oldFile = Base() with { Tasks = [], Labels = [], Views = [], TaskLog = [] };
        TaskLists? afterOld = TaskListRules.MergeFile(lists, oldFile, self, T(0), TimeZoneInfo.Utc, 0);
        Check("file: an older file without the part leaves the scopes (and the label's list) alone", afterOld is not null && afterOld.TagScopes is { } keptScopes && keptScopes.SequenceEqual([held]) && Text(afterOld.Labels.Single().Label.OnlyOn) == "a");
        SyncFile noTasks = Base();
        Check("file: a file with no task parts at all changes nothing", TaskListRules.MergeFile(lists, noTasks, self, T(0), TimeZoneInfo.Utc, 0) is null);
        SyncTagScope incoming = DeviceOnlyLabelCases.Scope("Gym", -10, B);
        TaskLists? withScopes = TaskListRules.MergeFile(lists, oldFile with { TagScopes = [incoming] }, self, T(0), TimeZoneInfo.Utc, 0);
        Check("file: a file with the part merges it item by item", withScopes?.TagScopes is { Count: 2 } twoScopes && twoScopes.Any(scope => scope.Name == "Gym"));
        TaskLists? onlyScopes = TaskListRules.MergeFile(lists, noTasks with { TagScopes = [incoming] }, self, T(0), TimeZoneInfo.Utc, 0);
        Check("file: a file whose only task part is the scopes still merges them", onlyScopes?.TagScopes is { Count: 2 } && onlyScopes.Tasks.Count == 0);
        TaskLists? tombstoned = TaskListRules.MergeFile(lists, oldFile with { TagScopes = [held.Deleted(T(-5))] }, self, T(0), TimeZoneInfo.Utc, 0);
        Check("file: a tombstone from another device makes the tag shared here", tombstoned?.TagScopes?.SingleOrDefault()?.DeletedAt is not null && TaskScopes.TagVisible("work", tombstoned.TagScopes, B, null));
        TaskLists backup = TaskListRules.MergeLists(lists, new TaskLists([], [], [], []), self, T(0));
        Check("lists: an incoming list without scopes keeps this device's", backup.TagScopes?.SequenceEqual([held]) == true);
        Check("lists: pruned keeps a live scope and drops a tombstone past 30 days", TaskListRules.Pruned(lists, T(0), self).TagScopes?.Count == 1
            && TaskListRules.Pruned(lists with { TagScopes = [held.Deleted(T(-31 * 24 * 60))] }, T(0), self).TagScopes is null);
        Check("lists: normalizing never rewrites the label's list or the scopes (a removed or unseen device writes nothing)",
            TaskListRules.Normalize(lists with { Labels = [Only(DeviceOnlyLabelCases.Work(), -100, A, A, D)] }, A, A, T(0)) is { } normalized && Text(normalized.Labels.Single().Label.OnlyOn) == "a,d" && normalized.TagScopes?.SequenceEqual([held]) == true);
        Check("lists: ApplyLocal of the old lists keeps the scopes and the label's list", TaskListRules.ApplyLocal(lists, OldTaskFields.Empty, A, T(0), TimeZoneInfo.Utc, 0, null) is { } applied && applied.TagScopes?.SequenceEqual([held]) == true && Text(applied.Labels.Single().Label.OnlyOn) == "a");
        SyncFile written = TaskListRules.WithParts(Base(), lists, T(0), TimeZoneInfo.Utc);
        Check("parts: this device's file carries the scopes and the label's list; none to send leaves the part out",
            written.TagScopes?.SequenceEqual([held]) == true && Text(written.Labels!.Single().Label.OnlyOn) == "a" && TaskListRules.WithParts(Base(), lists with { TagScopes = null }, T(0), TimeZoneInfo.Utc).TagScopes is null);
        Check("parts: tombstoned scopes travel (30 days)", TaskListRules.WithParts(Base(), lists with { TagScopes = [held.Deleted(T(-5))] }, T(0), TimeZoneInfo.Utc).TagScopes?.SingleOrDefault()?.DeletedAt is not null);

        // ---- the file: the wire, the lenient read, the QR file, an older reader
        var key = SyncKey.FromSecret(Enumerable.Range(1, 25).Select(i => (byte)(i + 3)).ToArray());
        SyncFile file = written;
        string json = JsonSerializer.Serialize(file, SyncJson.Options);
        JsonObject root = JsonNode.Parse(json)!.AsObject();
        Check("file: the part is `tagScopes`, the last one written", root.Last().Key == "tagScopes" && root["tagScopes"]!.AsArray().Count == 1, root.Last().Key);
        JsonObject scopeWire = root["tagScopes"]![0]!.AsObject();
        Check("file: a scope has id, name, onlyOn, editedAt (in this order); a tombstone has no name or devices",
            scopeWire.Select(pair => pair.Key).SequenceEqual(["id", "name", "onlyOn", "editedAt"])
            && JsonNode.Parse(JsonSerializer.Serialize(held.Deleted(T(-5)), SyncJson.Options))!.AsObject().Select(pair => pair.Key).SequenceEqual(["id", "editedAt", "deletedAt"]), scopeWire.ToJsonString());
        JsonObject labelWire = root["labels"]![0]!["label"]!.AsObject();
        Check("file: a label's onlyOn and onlyOnStamp come after ringOnStamp", labelWire.Select(pair => pair.Key).SequenceEqual(["id", "name", "color", "position", "editedAt", "onlyOn", "onlyOnStamp"]), labelWire.ToJsonString());
        SyncFile? opened = SyncFileCodec.Open(SyncFileCodec.Seal(file, key), key);
        Check("file: a sealed file carries the scopes and the label's list and opens with them", opened?.TagScopes is { Count: 1 } s && s[0].Name == "Work" && Text(s[0].OnlyOn) == "a" && Text(opened.Labels!.Single().Label.OnlyOn) == "a");
        Check("file: a file without the part reads as null (not an empty list)", SyncFileCodec.Open(SyncFileCodec.Seal(file with { TagScopes = null }, key), key)?.TagScopes is null);
        SyncFile qr = SyncFileBuilder.ForQr(file, TimeZoneInfo.Utc);
        Check("qr: a QR file carries no scopes (nor labels)", qr.TagScopes is null && qr.Labels is null && !JsonSerializer.Serialize(qr, SyncJson.Options).Contains("tagScopes", StringComparison.Ordinal));
        string withBad = json.Replace("\"tagScopes\":[", "\"tagScopes\":[{\"id\":\"x\",\"editedAt\":\"not a time\"},[1],", StringComparison.Ordinal);
        Check("file: a bad entry is skipped and the file still reads, the good scope stays", JsonSerializer.Deserialize<SyncFile>(withBad, SyncJson.Options)?.TagScopes is { Count: 1 });
        JsonNode notAList = JsonNode.Parse(json)!;
        notAList["tagScopes"] = JsonValue.Create(5);
        Check("file: a value that isn't a list reads as none", JsonSerializer.Deserialize<SyncFile>(notAList.ToJsonString(), SyncJson.Options) is { TagScopes: null });
        OldReaderFile? old = JsonSerializer.Deserialize<OldReaderFile>(json, SyncJson.Options);
        Check("older reader: a file with the part opens with the released readers' options (the unknown part is ignored)", old is not null && old.Device.DeviceId == B);
        SyncFile sizeBase = file with { TagScopes = null };
        Check("size: the part is small next to a file", SyncFileCodec.SealedLength(file) - SyncFileCodec.SealedLength(sizeBase) < 400);

        // ---- the clean-up table of a file's parts
        foreach ((string name, string part, string partJson) in DeviceOnlyLabelCases.Cleans)
        {
            string? again = DeviceOnlyLabelCases.PartAgain(part, partJson);
            bool ok = name switch
            {
                "labels: only on is tidied: no empty or repeated ids, in id order" => again!.Contains($"\"onlyOn\":[\"{A:D}\",\"{B:D}\"]", StringComparison.Ordinal),
                "labels: an empty list is shared (the stamp stays)" => !again!.Contains("\"onlyOn\"", StringComparison.Ordinal) && again.Contains("onlyOnStamp", StringComparison.Ordinal),
                "labels: more than 64 devices drops the list and its stamp" => !again!.Contains("onlyOn", StringComparison.Ordinal),
                "labels: a tombstone keeps its stamp and no list" => !again!.Contains("\"onlyOn\":", StringComparison.Ordinal) && again!.Contains("onlyOnStamp", StringComparison.Ordinal),
                "tag scopes: entries the merge can't use are left out (the empty id, no name, no devices, an empty list, not an object)" => JsonNode.Parse(again!)!.AsArray().Count == 1 && again!.Contains("kept", StringComparison.Ordinal),
                "tag scopes: a tombstone holds no name or devices even when the file had them" => !again!.Contains("\"name\"", StringComparison.Ordinal) && !again!.Contains("onlyOn", StringComparison.Ordinal) && again!.Contains("deletedAt", StringComparison.Ordinal),
                "tag scopes: a time that is not a time skips that entry only" => JsonNode.Parse(again!)!.AsArray().Count == 1 && again!.Contains("\"y\"", StringComparison.Ordinal),
                "tag scopes: more than 64 devices leaves the entry out" => JsonNode.Parse(again!)!.AsArray().Count == 0,
                "tag scopes: not a list reads as absent" => again is null,
                _ => again is not null,
            };
            Check($"clean: {name}", ok, again ?? "(absent)");
        }

        // ---- search finds nothing hidden
        IReadOnlyList<string> Found(int index)
        {
            HashSet<Guid>? ids = DeviceOnlyLabelCases.SearchResult(DeviceOnlyLabelCases.Searches[index]);
            return ids is null ? ["(all)"] : DeviceOnlyLabelCases.SearchTasks.Where(task => ids.Contains(task.Id)).Select(task => task.Title).ToList();
        }

        Check("search: @label finds a label shown here", Found(0).SequenceEqual(["Water the plants"]));
        Check("search: @label finds nothing for a label hidden here (BINDING)", Found(1).Count == 0);
        Check("search: @label finds it on the device that owns it", Found(2).SequenceEqual(["Call the bank"]));
        Check("search: a removed device's label is found", Found(3).SequenceEqual(["Call the bank"]));
        Check("search: #tag finds nothing for a tag hidden here (BINDING)", Found(4).Count == 0);
        Check("search: #tag finds it on its own device", Found(5).SequenceEqual(["Call the bank", "Plan the trip"]));
        Check("search: a plain word finds a shown tag", Found(6).SequenceEqual(["Plan the trip"]));
        Check("search: a plain word that is a hidden tag finds only the title that holds it", Found(7).SequenceEqual(["Private notes"]), string.Join(",", Found(7)));
        Check("search: and everything on its own device", Found(8).SequenceEqual(["Call the bank", "Plan the trip", "Private notes"]));
        Check("search: a shown tag next to a hidden one", Found(9).SequenceEqual(["Plan the trip"]));
        Check("search: a device with no id sees everything", Found(10).SequenceEqual(["Call the bank"]));
        Check("search: without tests every label and tag is searched (as before)", SearchCalls.MatchingTaskIds(DeviceOnlyLabelCases.SearchTasks, "@secret", DeviceOnlyLabelCases.SearchLabels)!.Count == 1 && TaskSearch.Find(DeviceOnlyLabelCases.SearchTasks, "#private").Count == 2);
        Check("search: Find hides hidden too", TaskSearch.Find(DeviceOnlyLabelCases.SearchTasks, "#private", DeviceOnlyLabelCases.SearchLabels, TaskScopes.LabelTest(B, null), TaskScopes.TagTest(DeviceOnlyLabelCases.SearchScopes, B, null)).Count == 0
            && TaskSearch.Find(DeviceOnlyLabelCases.SearchTasks, "@secret", DeviceOnlyLabelCases.SearchLabels, TaskScopes.LabelTest(B, null), null).Count == 0);
        DeviceOnlyLabelRejoinChecks.Run(check);
    }
}
