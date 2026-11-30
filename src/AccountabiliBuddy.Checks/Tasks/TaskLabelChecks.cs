using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// Task labels: add, colour, rings on; label sync (phones-only lists, rings on stamped on its own, old phones' categories); a revived label and label tombstones.
/// </summary>
internal static class TaskLabelChecks
{
    public static void Run()
    {
        LabelsAndRingsOn();
        LabelSync();
        LabelDelete();
    }

    // Recovered checks, from "M7 task 2: labels (add, colour, rings on) and the "Rings on" lists".
    private static void LabelsAndRingsOn()
    {
        DateTimeOffset l7Now = new(2026, 11, 11, 18, 0, 0, TimeSpan.Zero);
        Guid l7Self = Guid.Parse("aaaaaaaa-0000-0000-0000-0000000007b1");
        Guid pcId = Guid.Parse("11111111-0000-0000-0000-0000000007b1"), phoneId = Guid.Parse("33333333-0000-0000-0000-0000000007b3"),
            phone2 = Guid.Parse("44444444-0000-0000-0000-0000000007b4");
        TaskLabel? L(TaskLists lists, Guid id) => lists.Labels.Select(item => item.Label).FirstOrDefault(label => label.Id == id);

        var lb1 = TaskLabelEdits.Add(TaskLists.Empty, "  Work ", null, l7Now, l7Self, out Guid? workId);
        Check("m7t2/label: a new label gets the name-based id, the set's first colour and a trimmed name",
            workId == TaskLabel.IdFor("work") && L(lb1, workId!.Value) is { Name: "Work" } w && w.Color == TaskLabelColors.Set[0] && w.EditedAt == l7Now);
        var lb2 = TaskLabelEdits.Add(lb1, "Home", null, l7Now, l7Self, out Guid? homeId);
        Check("m7t2/label: the next new label takes the first colour no label has", L(lb2, homeId!.Value)?.Color == TaskLabelColors.Set[1]
            && L(lb2, homeId!.Value)!.Position > L(lb2, workId!.Value)!.Position);
        var lb3 = TaskLabelEdits.Add(lb2, "WORK", "#FF0000", l7Now, l7Self, out Guid? dupId);
        Check("m7t2/label: a taken name (any case) adds nothing", dupId is null && ReferenceEquals(lb3, lb2));
        TaskLabelEdits.Add(lb2, "   ", null, l7Now, l7Self, out Guid? blankId);
        Check("m7t2/label: a blank name adds nothing", blankId is null);
        Check("m7t2/label: name check (blank, taken by another, own name is fine)",
            TaskLabelEdits.CheckName(lb2.Labels.Select(item => item.Label), null, " ") == TaskLabelNameCheck.Blank
            && TaskLabelEdits.CheckName(lb2.Labels.Select(item => item.Label), homeId, "work") == TaskLabelNameCheck.Taken
            && TaskLabelEdits.CheckName(lb2.Labels.Select(item => item.Label), workId, "WORK") == TaskLabelNameCheck.Fine);
        var lb4 = TaskLabelEdits.Add(lb2, "Errands", "rgba(10,20,30,0.5)", l7Now, l7Self, out Guid? errandsId);
        Check("m7t2/label: a custom rgba colour is kept as given", L(lb4, errandsId!.Value)?.Color == "rgba(10,20,30,0.5)");

        var l7Later = l7Now.AddMinutes(1);
        var r1 = TaskLabelEdits.Recolour(lb4, workId!.Value, "rgba(47,107,234,0.6)", l7Later);
        Check("m7t2/colour: a recolour keeps the opacity and is stamped", L(r1, workId.Value) is { Color: "rgba(47,107,234,0.6)" } rw && rw.EditedAt == l7Later);
        Check("m7t2/colour: an opacity-only change is a change", !ReferenceEquals(TaskLabelEdits.Recolour(r1, workId.Value, "rgba(47,107,234,0.8)", l7Later), r1));
        Check("m7t2/colour: the same colour or a bad one changes nothing",
            ReferenceEquals(TaskLabelEdits.Recolour(r1, workId.Value, "rgba(47,107,234,0.6)", l7Later), r1) && ReferenceEquals(TaskLabelEdits.Recolour(r1, workId.Value, "blue", l7Later), r1));
        var stampAhead = lb4 with { Labels = lb4.Labels.Select(item => item.Id == workId ? new SyncTaskLabel(item.Label with { EditedAt = l7Later.AddMinutes(5) }) : item).ToList() };
        Check("m7t2/colour: an edit after a stamp ahead is stamped just after it",
            L(TaskLabelEdits.Recolour(stampAhead, workId.Value, "#000000", l7Later), workId.Value)!.EditedAt == l7Later.AddMinutes(5).AddTicks(1));

        var g1 = TaskLabelEdits.SetRingOn(r1, workId.Value, [phoneId, pcId, phoneId, Guid.Empty], l7Later, l7Self);
        Check("m7t2/rings: a label's list is stored without repeats or the empty id, in id order",
            L(g1, workId.Value)?.RingOn is { Count: 2 } list && list[0] == pcId && list[1] == phoneId);
        Check("m7t2/rings: the same devices again change nothing", ReferenceEquals(TaskLabelEdits.SetRingOn(g1, workId.Value, [phoneId, pcId], l7Later, l7Self), g1));
        var g2 = TaskLabelEdits.SetRingOn(g1, workId.Value, null, l7Later.AddMinutes(1), l7Self);
        Check("m7t2/rings: back to every device stores none", L(g2, workId.Value)!.RingOn is null && L(g2, workId.Value)!.EditedAt == l7Later.AddMinutes(1));
        Check("m7t2/rings: the label's list travels in the labels part (JSON ringOn, ids only)",
            J(new SyncTaskLabel(L(g1, workId.Value)!)).Contains("\"ringOn\":[\"" + pcId.ToString("D") + "\""));
        Check("m7t2/rings: a deleted label can't be recoloured or rung",
            ReferenceEquals(TaskLabelEdits.SetRingOn(TaskLists.Empty, workId.Value, [pcId], l7Later, l7Self), TaskLists.Empty));
        var tomb = g2 with { Labels = g2.Labels.Select(item => item.Id == homeId ? new SyncTaskLabel(item.Label.Deleted(l7Later.AddMinutes(2))) : item).ToList() };
        var revived = TaskLabelEdits.Add(tomb, "Home", null, l7Later, l7Self, out Guid? homeAgain);
        Check("m7t2/label: adding a deleted label's name brings it back, stamped after its tombstone",
            homeAgain == homeId && L(revived, homeId!.Value) is { IsLive: true } h && h.EditedAt > l7Later.AddMinutes(2));

        IReadOnlyList<Guid> known = [phoneId, phone2];
        var off = TaskRingDevices.Toggled(null, known, phoneId, on: false);
        Check("m7t2/ringlist: turning one phone off from all lists the other phones (no PC ids)", off is { Count: 1 } && off.Contains(phone2) && !off.Contains(pcId));
        Check("m7t2/ringlist: turning it on again gives every device (none)", TaskRingDevices.Toggled(off, known, phoneId, on: true) is null);
        Check("m7t2/ringlist: a PC always rings; a phone only when both lists name it",
            TaskRingDevices.RingsFor([phone2], [phone2], pcId, isPc: true) && TaskRingDevices.RingsFor(null, null, phoneId, false)
            && !TaskRingDevices.RingsFor(off, null, phoneId, false) && !TaskRingDevices.RingsFor(null, [phone2], phoneId, false)
            && TaskRingDevices.RingsFor([phoneId], [phoneId, phone2], phoneId, false));
        Check("m7t2/ringlist: none differs from an empty list", !TaskRingDevices.Same(null, []) && TaskRingDevices.Same([phoneId, pcId], [pcId, phoneId]));

        Check("m7t2/colours: typed hex without # is stored upper case", TaskLabelColors.Typed("2f6bea") == "#2F6BEA");
        Check("m7t2/colours: #RRGGBBAA becomes rgba with its opacity", TaskLabelColors.Typed("#2F6BEA80") == "rgba(47,107,234,0.5)", TaskLabelColors.Typed("#2F6BEA80") ?? "null");
        Check("m7t2/colours: an opacity under 20% is raised to 20%", TaskLabelColors.Typed("rgba(1,2,3,0.05)") == "rgba(1,2,3,0.2)");
        Check("m7t2/colours: WithOpacity 1 gives #RRGGBB; ArgbHex puts alpha first",
            TaskLabelColors.WithOpacity("rgba(47,107,234,0.5)", 1) == "#2F6BEA" && TaskLabelColors.ArgbHex("rgba(47,107,234,0.5)") == "#802F6BEA");
        Check("m7t2/colours: not a colour", TaskLabelColors.Typed("blue") is null && TaskLabelColors.Typed("#12345") is null);
    }

    // Recovered checks, from "M7 label sync fixes (Opus review of 840b2c05): phones-only lists, rings on stamped on its own, old phones' categories".
    private static void LabelSync()
    {
        DateTimeOffset t0 = new(2026, 11, 11, 9, 0, 0, TimeSpan.Zero);
        Guid pcA = Guid.Parse("aaaaaaaa-0000-0000-0000-0000000000f1"), pcB = Guid.Parse("bbbbbbbb-0000-0000-0000-0000000000f2");
        Guid ph = Guid.Parse("cccccccc-0000-0000-0000-0000000000f3"), ph2 = Guid.Parse("dddddddd-0000-0000-0000-0000000000f4");
        Guid pc2 = Guid.Parse("eeeeeeee-0000-0000-0000-0000000000f5"), ph3 = Guid.Parse("ffffffff-0000-0000-0000-0000000000f6");

        // 1. Q242: a list made before another PC joined still goes back to every device; PCs never enter it.
        var r = TaskRingDevices.Toggled(null, [ph, ph2], ph2, false);
        var r2 = TaskRingDevices.Toggled(r, [ph, ph2], ph2, true);
        Check("m7fix/1: after another PC joined, all phones on again is every device (none)", r2 is null, TaskRingDevices.Text(r2));
        Check("m7fix/1: a PC passed to Toggled changes nothing", TaskRingDevices.Same(TaskRingDevices.Toggled(r, [ph, ph2], pc2, false), r)
            && TaskRingDevices.Toggled(null, [ph, ph2], pcA, false) is null);
        var withOldPc = TaskRingDevices.Toggled(new List<Guid> { pcA, ph }, [ph, ph2], ph2, true);
        Check("m7fix/1: an older list holding a PC id still becomes every device once all phones are on", withOldPc is null);
        var oneOff = TaskRingDevices.Toggled(null, [ph, ph2, ph3], ph3, false);
        Check("m7fix/1: a phone linked later rings while the list is none; off on a list stays off", TaskRingDevices.Rings(null, ph3) && !TaskRingDevices.Rings(oneOff, ph3)
            && !oneOff!.Contains(pcA));

        // 2. An older phone's category colour read on two PCs, one without the newest rings on: the choice is kept everywhere.
        var label = new TaskLabel(TaskLabel.IdFor("Work"), "Work", TaskLabelColors.Set[0], 1, t0);
        var listsA = TaskLabelEdits.SetRingOn(new TaskLists([], [new SyncTaskLabel(label)], [], []), label.Id, [ph], t0.AddHours(1), pcA);
        var listsB = new TaskLists([], [new SyncTaskLabel(label)], [], []);
        Check("m7fix/2: rings on is stamped on its own (time and device)", listsA.Labels[0].Label.RingOnStamp == new TaskFieldStamp(t0.AddHours(1), pcA));
        var phoneFields = OldTaskFields.Empty with { Categories = [new SyncCategory("Work", "#123456", t0.AddHours(2))] };
        OldTaskReadResult ReadPhone(TaskLists lists, OldTaskFields fields) =>
            OldTaskFieldsReader.Read(new OldTaskReadInput(fields, ph, "phone", lists.Tasks, lists.Labels, lists.Log, pcA, t0.AddHours(3), TimeZoneInfo.Utc));
        var afterA = ReadPhone(listsA, phoneFields).Labels;
        var afterB = ReadPhone(listsB, phoneFields).Labels;
        var mergedAB = TaskLabelMerge.Merge(afterA, afterB, t0.AddHours(3));
        var mergedBA = TaskLabelMerge.Merge(afterB, afterA, t0.AddHours(3));
        Check("m7fix/2: the phone's colour is taken and the ring list kept, both orders",
            TaskRingDevices.Same(mergedAB[0].Label.RingOn, [ph]) && TaskRingDevices.Same(mergedBA[0].Label.RingOn, [ph])
            && mergedAB[0].Label.Color == "#123456" && J(mergedAB) == J(mergedBA), J(mergedAB) + " | " + J(mergedBA));
        var viaRules = TaskListRules.MergeLists(new TaskLists([], afterB, [], []), new TaskLists([], afterA, [], []), pcB, t0.AddHours(3));
        Check("m7fix/2: through MergeLists too", TaskRingDevices.Same(viaRules.Labels[0].Label.RingOn, [ph]));
        var newer = TaskLabelEdits.SetRingOn(listsA, label.Id, null, t0.AddHours(4), pcB);
        var renamedLater = listsA with { Labels = [new SyncTaskLabel(listsA.Labels[0].Label with { Name = "Job", EditedAt = t0.AddHours(5) })] };
        var both1 = TaskLabelMerge.Merge(newer.Labels, renamedLater.Labels, t0.AddHours(6));
        var both2 = TaskLabelMerge.Merge(renamedLater.Labels, newer.Labels, t0.AddHours(6));
        Check("m7fix/2: field by field: the newer rename and the newer ring choice both stay, both orders",
            both1[0].Label is { Name: "Job", RingOn: null } && J(both1) == J(both2), J(both1));
        var tie1 = TaskLabelEdits.SetRingOn(listsB, label.Id, [ph], t0.AddHours(1), pcA);
        var tie2 = TaskLabelEdits.SetRingOn(listsB, label.Id, [ph2], t0.AddHours(1), pcA);
        Check("m7fix/2: same stamp: the list decides, both orders",
            J(TaskLabelMerge.Merge(tie1.Labels, tie2.Labels, t0.AddHours(2))) == J(TaskLabelMerge.Merge(tie2.Labels, tie1.Labels, t0.AddHours(2))));
        var unstamped = listsB with { Labels = [new SyncTaskLabel(label with { RingOn = [ph2], EditedAt = t0.AddHours(9) })] };
        Check("m7fix/2: a newer copy whose list has no stamp never takes a stamped choice back",
            TaskRingDevices.Same(TaskLabelMerge.Merge(listsA.Labels, unstamped.Labels, t0.AddHours(10))[0].Label.RingOn, [ph]));
        var farAhead = TaskLabelEdits.SetRingOn(listsB, label.Id, [ph2], t0.AddDays(3), pcB);
        Check("m7fix/2: a ring stamp far ahead counts as 2 minutes ahead",
            TaskLabelMerge.Merge(listsA.Labels, farAhead.Labels, t0.AddHours(1))[0].Label.RingOnStamp!.At == t0.AddHours(1) + SharedListMerge.FutureLimit);
        var tomb = listsA with { Labels = [new SyncTaskLabel(label.Deleted(t0.AddHours(5)))] };
        Check("m7fix/2: a delete still wins (no list on a tombstone)", TaskLabelMerge.Merge(listsA.Labels, tomb.Labels, t0.AddHours(6))[0].Label is { IsLive: false, RingOn: null });
        Check("m7fix/2: the stamp travels in the labels part (ids and a stamp only)", J(listsA.Labels[0]).Contains("\"ringOnStamp\":{"));

        // 3. A label deleted or renamed on the PC doesn't come back from an older phone that still lists the category.
        var deleted = new TaskLists([], [new SyncTaskLabel(label.Deleted(t0.AddHours(1)))], [], []);
        var phoneOld = OldTaskFields.Empty with { Categories = [new SyncCategory("Work", "#123456", null)] };
        var rev = ReadPhone(deleted, phoneOld).Labels;
        Check("m7fix/3: after a delete, the phone's unstamped category doesn't bring it back", rev.Count == 1 && !rev[0].Label.IsLive);
        var phoneOlder = OldTaskFields.Empty with { Categories = [new SyncCategory("Work", "#123456", t0.AddMinutes(30))] };
        Check("m7fix/3: nor one whose colour was chosen before the delete", !ReadPhone(deleted, phoneOlder).Labels[0].Label.IsLive);
        var phoneNewer = OldTaskFields.Empty with { Categories = [new SyncCategory("Work", "#123456", t0.AddHours(2))] };
        var fBack = ReadPhone(deleted, phoneNewer).Labels;
        Check("m7fix/3: a colour chosen on the phone after the delete brings it back", fBack.Count == 1 && fBack[0].Label is { IsLive: true, Name: "Work" });
        var renamed = new TaskLists([], [new SyncTaskLabel(label with { Name = "Job", EditedAt = t0.AddHours(1), RingOn = [ph], RingOnStamp = new TaskFieldStamp(t0.AddHours(1), pcA) })], [], []);
        var ren = ReadPhone(renamed, phoneOld).Labels;
        Check("m7fix/3: after a rename, the phone's old name adds no second label", ren.Count == 1 && ren[0].Label is { Name: "Job", IsLive: true }
            && TaskRingDevices.Same(ren[0].Label.RingOn, [ph]), string.Join("; ", ren.Select(item => item.Label.Name)));
        var renNewer = ReadPhone(renamed, phoneNewer).Labels;
        Check("m7fix/3: a colour chosen on the phone after the rename adds it again (its own id)", renNewer.Count(item => item.Label.IsLive) == 2
            && renNewer.Any(item => item.Label.Name == "Work" && item.Label.Id != label.Id));
        var fFresh = ReadPhone(TaskLists.Empty, phoneOld).Labels;
        Check("m7fix/3: a category nobody had is still adopted", fFresh.Count == 1 && fFresh[0].Label is { Name: "Work", IsLive: true });
        var taskWork = new SyncNextTask(Guid.Parse("abababab-0000-0000-0000-0000000000f7"), "phone task", null, "Work", "#123456", null, t0.AddHours(4), null, 1);
        var withTask = ReadPhone(deleted, OldTaskFields.Empty with { NextTasks = [taskWork] });
        Check("m7fix/3: a task the phone edited after the delete still brings its label (task-driven names untouched)",
            withTask.Labels.Any(item => item.Label.IsLive && item.Label.Name == "Work"));

        // NIT: labels' rings on read from a file is cleaned like the account's.
        var fKey = SyncKey.FromSecret(Enumerable.Range(1, 25).Select(i => (byte)i).ToArray());
        var fCard = new SyncDeviceCard(pcA, "PC", "pc", "1", t0, [], false, new Dictionary<Guid, DateTimeOffset>());
        var big = new TaskLabel(Guid.Parse("abababab-0000-0000-0000-0000000000f8"), "big", TaskLabelColors.Set[0], 1, t0,
            RingOn: Enumerable.Range(1, 65).Select(n => Guid.Parse($"12121212-0000-0000-0000-{n:D12}")).ToList(), RingOnStamp: new TaskFieldStamp(t0, pcA));
        var messy = new TaskLabel(Guid.Parse("abababab-0000-0000-0000-0000000000f9"), "messy", TaskLabelColors.Set[1], 2, t0,
            RingOn: [ph2, Guid.Empty, ph, ph2], RingOnStamp: new TaskFieldStamp(t0, pcA));
        SyncFile? fOpened = SyncFileCodec.Open(SyncFileCodec.Seal(new SyncFile(1, fCard, [], [], null, [], Labels: [new SyncTaskLabel(big), new SyncTaskLabel(messy)]), fKey), fKey);
        Check("m7fix/nit: a label's list of over 64 ids is dropped with its stamp; a messy one is cleaned",
            fOpened?.Labels is { Count: 2 } fRead && fRead[0].Label is { RingOn: null, RingOnStamp: null }
            && fRead[1].Label.RingOn is { Count: 2 } clean && clean[0] == ph && clean[1] == ph2, J(fOpened?.Labels));
    }

    // Recovered checks, from "M7 label delete fixes (re-check of c322fe46): a revived label rings on every device; label tombstones are kept for good".
    private static void LabelDelete()
    {
        DateTimeOffset d0 = new(2026, 11, 11, 9, 0, 0, TimeSpan.Zero);
        Guid dA = Guid.Parse("aaaaaaaa-0000-0000-0000-0000000000d1"), dP1 = Guid.Parse("cccccccc-0000-0000-0000-0000000000d3");
        var dLabel = new TaskLabel(TaskLabel.IdFor("Work"), "Work", TaskLabelColors.Set[0], 1, d0);
        // "Work" rings on [p1] (10:00), deleted (11:00), added again (12:00); a PC still holds the live 10:00 copy.
        var dStale = new SyncTaskLabel(dLabel with { RingOn = [dP1], RingOnStamp = new TaskFieldStamp(d0.AddHours(1), dA), EditedAt = d0.AddHours(1) });
        var dTomb = new SyncTaskLabel(dLabel.Deleted(d0.AddHours(2)));
        var dReadd = TaskLabelEdits.Add(new TaskLists([], [dTomb], [], []), "Work", null, d0.AddHours(3), dA, out _);
        var dm1 = TaskLabelMerge.Merge(dReadd.Labels, [dStale], d0.AddHours(4));
        var dm2 = TaskLabelMerge.Merge([dStale], dReadd.Labels, d0.AddHours(4));
        Check("m7del/1: a label added again after a delete rings on every device, whatever a stale copy holds (both orders)",
            dm1[0].Label is { IsLive: true, RingOn: null } && J(dm1) == J(dm2) && dm1[0].Label.RingOnStamp == new TaskFieldStamp(d0.AddHours(3), dA), J(dm1));

        // The same through the category path (the PC's category list) and an older phone's category (the old-field reader).
        var dViaCategory = TaskCategoryEdits.Apply(new TaskLists([], [dTomb], [], []), [new TaskCategory(Guid.NewGuid(), "Work", "#2F6BEA")],
            new Dictionary<Guid, Guid>(), dA, d0.AddHours(3), removed: null).Lists;
        Check("m7del/1: through the category list too", TaskLabelMerge.Merge(dViaCategory.Labels, [dStale], d0.AddHours(4))[0].Label is { IsLive: true, RingOn: null });
        var dPhoneNewer = OldTaskFields.Empty with { Categories = [new SyncCategory("Work", "#123456", d0.AddHours(3))] };
        var dViaPhone = OldTaskFieldsReader.Read(new OldTaskReadInput(dPhoneNewer, dP1, "phone", [], [dTomb], [], dA, d0.AddHours(4), TimeZoneInfo.Utc)).Labels;
        var dPhoneMerged = TaskLabelMerge.Merge(dViaPhone, [dStale], d0.AddHours(4));
        Check("m7del/1: and through an older phone's category chosen after the delete (stamped by the phone)",
            dPhoneMerged[0].Label is { IsLive: true, RingOn: null } && dPhoneMerged[0].Label.RingOnStamp?.By == dP1, J(dPhoneMerged));

        // 2. 31 days later the label's tombstone is still there, so the phone's unstamped category doesn't bring it back.
        DateTimeOffset dLater = d0.AddDays(31);
        var dKept = TaskLabelMerge.Merge([dTomb], [], dLater);
        Check("m7del/2: a label tombstone outlives 30 days (ids and stamps only)", dKept.Count == 1 && dKept[0].Label is { IsLive: false, Name: "" });
        var dNormalized = TaskListRules.Normalize(new TaskLists([], [dTomb], [], []), dA, dA, dLater);
        Check("m7del/2: also through the lists' pruning", dNormalized.Labels.Count == 1);
        var dPhoneOld = OldTaskFields.Empty with { Categories = [new SyncCategory("Work", "#123456", null)] };
        var dAfterMonth = OldTaskFieldsReader.Read(new OldTaskReadInput(dPhoneOld, dP1, "phone", [], dNormalized.Labels, [], dA, dLater, TimeZoneInfo.Utc)).Labels;
        Check("m7del/2: a month on, the phone's category still doesn't bring the label back", dAfterMonth.Count == 1 && !dAfterMonth[0].Label.IsLive);
        var dDeadTask = new SyncTaskItem(new TaskItem(Guid.Parse("abababab-0000-0000-0000-0000000000d5"), string.Empty, TaskBin.Sort, 1, d0, d0, d0,
            DeletedAt: d0.AddHours(1)), TaskFieldStamps.None);
        var dDeadView = new SyncTaskView(TaskView.BuiltIns(d0)[0] with { BuiltIn = false, Id = Guid.Parse("abababab-0000-0000-0000-0000000000d6"), EditedAt = d0, DeletedAt = d0.AddHours(1) });
        var dOthers = TaskListRules.Pruned(new TaskLists([dDeadTask], [dTomb], [dDeadView], []), dLater, dA);
        Check("m7del/2: only labels: task and view tombstones still go after 30 days", dOthers.Tasks.Count == 0 && dOthers.Views.Count == 0 && dOthers.Labels.Count == 1);

        // NIT: a dNumbered id ("Work#2") deleted later counts as the name's last change.
        var dRenamedJob = new SyncTaskLabel(dLabel with { Name = "Job", EditedAt = d0.AddHours(1) });
        var dWork2 = new TaskLabel(TaskLabel.IdFor("Work#2"), "Work", TaskLabelColors.Set[1], 2, d0.AddHours(2));
        var dWork2Tomb = new SyncTaskLabel(dWork2.Deleted(d0.AddHours(5)));
        var dBetweenFields = OldTaskFields.Empty with { Categories = [new SyncCategory("Work", "#123456", d0.AddHours(3))] };
        var dNumbered = OldTaskFieldsReader.Read(new OldTaskReadInput(dBetweenFields, dP1, "phone", [], [dRenamedJob, dWork2Tomb], [], dA, d0.AddHours(6), TimeZoneInfo.Utc)).Labels;
        Check("m7del/nit: a colour chosen after the rename but before the numbered label's delete doesn't bring it back",
            dNumbered.All(item => !(item.Label.IsLive && item.Label.Name == "Work")), string.Join("; ", dNumbered.Select(item => item.Label.Name + "/" + item.Label.IsLive)));
        var dAfterAll = OldTaskFields.Empty with { Categories = [new SyncCategory("Work", "#123456", d0.AddHours(5.5))] };
        var dNumbered2 = OldTaskFieldsReader.Read(new OldTaskReadInput(dAfterAll, dP1, "phone", [], [dRenamedJob, dWork2Tomb], [], dA, d0.AddHours(6), TimeZoneInfo.Utc)).Labels;
        Check("m7del/nit: one chosen after both brings it back", dNumbered2.Any(item => item.Label.IsLive && item.Label.Name == "Work"));
    }
}
