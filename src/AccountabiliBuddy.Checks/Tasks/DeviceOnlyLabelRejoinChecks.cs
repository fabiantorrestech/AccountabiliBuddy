using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// LB1a review fixes (Core, ADR 89), each expected value stated by hand: a device never loses sight of its own label (finding 1, also the
/// three-device convergence), the same name joins and is never made shared (2), every writer keeps the hidden labels and tags (3: one
/// check per writer path), name lookups join instead of binding unseen (4), a rename still sees hidden labels (5), a restore swaps the backup's
/// device for this one and keeps what is hidden (6), a join leaves the label's edit time alone, the scope cap. The same cases are parity fixtures (DeviceOnlyLabelRejoinCases).
/// </summary>
internal static class DeviceOnlyLabelRejoinChecks
{
    private static Guid A => DeviceOnlyLabelCases.DevA;
    private static Guid B => DeviceOnlyLabelCases.DevB;
    private static Guid C => DeviceOnlyLabelCases.DevC;

    private static string Text(IEnumerable<Guid>? ids) => ids is null ? "shared" : string.Join(",", ids.Select(id => id.ToString("D")[..1]));

    private static DateTimeOffset T(int minutes) => DeviceOnlyLabelCases.T(minutes);

    private static TaskItem Task(int n, Guid? label, params string[] tags)
    {
        DateTimeOffset at = T(-1000);
        return new TaskItem(Guid.Parse($"11111111-0000-0000-0000-{n:D12}"), "task " + n, TaskBin.Queued, n, at, at, at) with { LabelId = label, Tags = tags.Length == 0 ? null : tags };
    }

    public static void Run(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("lb1a-fix: " + name, ok, detail);
        Guid secretId = DeviceOnlyLabelCases.Secret().Id;
        Guid workId = DeviceOnlyLabelCases.Work().Id;
        SyncTaskLabel[] labels = [new(DeviceOnlyLabelCases.Work()), new(DeviceOnlyLabelCases.Secret(A))];
        SyncTagScope[] scopes = [DeviceOnlyLabelCases.Scope("private", -10, A)];
        TaskLists World(params TaskItem[] tasks) => new(tasks.Select(task => new SyncTaskItem(task, TaskFieldStamps.None)).ToList(), labels, [], [], null, scopes);
        TaskItem Of(TaskLists lists, int n) => lists.Tasks.Single(item => item.Id == Guid.Parse($"11111111-0000-0000-0000-{n:D12}")).Task;

        // ---- finding 1: a device never loses sight of its own label
        foreach ((DeviceOnlyLabelRejoinCases.RejoinCase c, int index) in DeviceOnlyLabelRejoinCases.Rejoins.Select((c, index) => (c, index)))
        {
            TaskLists result = DeviceOnlyLabelRejoinCases.MergeResult(c);
            TaskLabel? label = result.Labels.Select(item => item.Label).SingleOrDefault(item => item.Id == DeviceOnlyLabelCases.Work().Id);
            SyncTagScope? scope = result.TagScopes?.SingleOrDefault();
            (bool ok, string detail) = index switch
            {
                0 => (label is { IsLive: true } own && Text(own.OnlyOn) == "a,b" && own.OnlyOnStamp == new TaskFieldStamp(T(-90).AddTicks(1), A) && own.EditedAt == DeviceOnlyLabelCases.Work().EditedAt, Text(label?.OnlyOn)),
                1 => (label is { } kept && Text(kept.OnlyOn) == "b" && kept.OnlyOnStamp!.By == B && kept.OnlyOnStamp.At == T(-90), Text(label?.OnlyOn)),
                2 => (label is { } already && Text(already.OnlyOn) == "a,b" && already.OnlyOnStamp!.At == T(-90), Text(label?.OnlyOn)),
                3 => (label is { } sharedNow && sharedNow.OnlyOn is null && sharedNow.OnlyOnStamp!.At == T(-50), Text(label?.OnlyOn)),
                4 => (label is { } never && Text(never.OnlyOn) == "b", Text(label?.OnlyOn)),
                5 => (label is { IsLive: false }, "tombstone"),
                6 => (label is { } several && Text(several.OnlyOn) == "a,c" && several.OnlyOnStamp!.At == T(-50).AddTicks(1), Text(label?.OnlyOn)),
                7 => (label is { } noId && Text(noId.OnlyOn) == "b", Text(label?.OnlyOn)),
                8 => (scope is { DeletedAt: null } own8 && Text(own8.OnlyOn) == "a,b" && own8.EditedAt == T(-90).AddTicks(1), Text(scope?.OnlyOn)),
                9 => (scope is { } kept9 && Text(kept9.OnlyOn) == "b" && kept9.EditedAt == T(-90), Text(scope?.OnlyOn)),
                10 => (scope is { DeletedAt: not null }, "tombstone"),
                _ => (scope is { } none && Text(none.OnlyOn) == "b", Text(scope?.OnlyOn)),
            };
            Check("rejoin: " + c.Name, ok, detail);
        }

        foreach (DeviceOnlyLabelRejoinCases.ConvergeCase c in DeviceOnlyLabelRejoinCases.Converges)
        {
            Dictionary<string, TaskLists> end = DeviceOnlyLabelRejoinCases.ConvergeResult(c);
            bool labelsAgree = end.Values.Select(lists => DeviceOnlyLabelCases.S(lists.Labels)).Distinct().Count() == 1;
            bool scopesAgree = end.Values.Select(lists => DeviceOnlyLabelCases.S(lists.TagScopes)).Distinct().Count() == 1;
            TaskLabel one = end["A"].Labels.Single().Label;
            SyncTagScope scopeOne = end["A"].TagScopes!.Single();
            Check($"converge ({c.Name}): every device ends with the label on A and B, each of them sees it, C doesn't", labelsAgree && Text(one.OnlyOn) == "a,b"
                && TaskScopes.LabelVisible(one, A, null) && TaskScopes.LabelVisible(one, B, null) && !TaskScopes.LabelVisible(one, C, null), Text(one.OnlyOn));
            Check($"converge ({c.Name}): the tag's scope the same", scopesAgree && Text(scopeOne.OnlyOn) == "a,b"
                && TaskScopes.TagVisible("work", end["A"].TagScopes, A, null) && TaskScopes.TagVisible("work", end["B"].TagScopes, B, null) && !TaskScopes.TagVisible("work", end["C"].TagScopes, C, null), Text(scopeOne.OnlyOn));
        }

        // ---- finding 2: the same name joins, never makes it shared
        TaskLists hiddenWork = new([], [new SyncTaskLabel(DeviceOnlyLabelCases.Work() with { OnlyOn = [A], OnlyOnStamp = DeviceOnlyLabelCases.St(-100, A) })], [], []);
        TaskLists askedPlain = TaskLabelEdits.Add(hiddenWork, "Work", null, T(0), B, out Guid? plainId);
        Check("join: asking for a name that exists hidden, not even device-only, joins it (this device added); the label stays on A",
            plainId == workId && Text(askedPlain.Labels.Single().Label.OnlyOn) == "a,b" && TaskScopes.LabelVisible(askedPlain.Labels.Single().Label, A, null));

        // ---- finding 3: every writer keeps what the device can't see
        TaskLists held = World(Task(1, secretId, "private", "home"), Task(2, workId, "home"));
        TaskActionResult noLabel = TaskActions.SetLabel(held, [Of(held, 1).Id], null, T(0), B, null);
        Check("writer: bulk Set label to none keeps the hidden label", Of(noLabel.Lists, 1).LabelId == secretId);
        TaskActionResult otherLabel = TaskActions.SetLabel(held, [Of(held, 1).Id], workId, T(0), B, null);
        Check("writer: bulk Set label to a shown one replaces the hidden one (the user's act)", Of(otherLabel.Lists, 1).LabelId == workId);
        TaskActionResult removeHome = TaskActions.RemoveTags(held, [Of(held, 1).Id], ["home", "private"], T(0), B, null);
        Check("writer: bulk Remove tags keeps the hidden tag even when asked for it by name", Of(removeHome.Lists, 1).Tags is { Count: 1 } removed && removed[0] == "private");
        TaskActionResult addTyped = TaskActions.AddTags(held, [Of(held, 2).Id], ["Private"], T(0), B, null);
        Check("writer: bulk Add tags with a hidden tag typed joins its scope (this device added), never makes it shared",
            Text(addTyped.Lists.TagScopes!.Single().OnlyOn) == "a,b" && Of(addTyped.Lists, 2).Tags!.SequenceEqual(["home", "Private"]));
        TaskActionResult toggled = TaskActions.ToggleTag(held, [Of(held, 1).Id], "home", T(0), B, null);
        Check("writer: bulk Toggle tag off keeps the hidden tag", Of(toggled.Lists, 1).Tags is { Count: 1 } toggledTags && toggledTags[0] == "private");

        TaskItem wantedBlank = Of(held, 1) with { LabelId = null, Tags = null };
        TaskLists placed = TaskListRules.Place(held, [wantedBlank], null, B, T(0), null);
        Check("writer: Place (a checklist or detail edit that only knew the shown ones) keeps the hidden label and tag", Of(placed, 1).LabelId == secretId && Of(placed, 1).Tags is { Count: 1 } placedTags && placedTags[0] == "private");
        var running = new Dictionary<Guid, SyncTaskItem> { [Task(3, null).Id] = new(Task(3, secretId, "private"), TaskFieldStamps.None) };
        TaskLists placedHeld = TaskListRules.Place(held, [Task(3, null, "mine")], running, B, T(0), null);
        Check("writer: Place of a task coming back from a running session keeps what its held copy had hidden", Of(placedHeld, 3).LabelId == secretId && Of(placedHeld, 3).Tags!.SequenceEqual(["mine", "private"]));

        List<SyncNextTask> draft = TaskFacadeLists.Draft(held, T(0));
        SyncNextTask stripped = draft.Single(item => item.Id == Of(held, 1).Id) with { Category = null, CategoryColor = null, Labels = null, EditedAt = T(5) };
        TaskLists local = TaskListRules.ApplyLocal(held, OldTaskFields.Empty with { NextTasks = [stripped] }, B, T(5), TimeZoneInfo.Utc, 3, null);
        Check("writer: ApplyLocal (the old lists, which show only what this device shows) keeps the hidden label and tag", Of(local, 1).LabelId == secretId && Of(local, 1).Tags is { Count: 1 } localTags && localTags[0] == "private");
        SyncNextTask typed = draft.Single(item => item.Id == Of(held, 2).Id) with { Category = "Secret", CategoryColor = "#E0322C", Labels = ["home"], EditedAt = T(5) };
        TaskLists typedLocal = TaskListRules.ApplyLocal(held, OldTaskFields.Empty with { NextTasks = [typed] }, B, T(5), TimeZoneInfo.Utc, 3, null);
        Check("writer + name lookup: a category typed whose name is a hidden label's joins it (this device added), never binds unseen or makes it shared",
            Of(typedLocal, 2).LabelId == secretId && Text(typedLocal.Labels.Select(item => item.Label).Single(label => label.Id == secretId).OnlyOn) == "a,b");

        // ---- finding 4: name lookups join instead of binding unseen (the category list)
        var twoLabels = new TaskLists([new SyncTaskItem(Task(1, secretId), TaskFieldStamps.None)], labels, [], []);
        (TaskLists applied, _) = TaskCategoryEdits.Apply(twoLabels, [new TaskCategory(Guid.NewGuid(), "Work", "#2F6BEA"), new TaskCategory(Guid.NewGuid(), "Secret", "#E0322C")], new Dictionary<Guid, Guid>(), B, T(0), null);
        TaskLabel joinedSecret = applied.Labels.Select(item => item.Label).Single(label => label.Id == secretId);
        Check("categories: a category named like a hidden label joins it (one label, both devices), no second label is made", Text(joinedSecret.OnlyOn) == "a,b" && applied.Labels.Count == 2 && joinedSecret.EditedAt == DeviceOnlyLabelCases.Secret().EditedAt, Text(joinedSecret.OnlyOn));
        (TaskLists keptHidden, _) = TaskCategoryEdits.Apply(twoLabels, [new TaskCategory(Guid.NewGuid(), "Work", "#2F6BEA")], new Dictionary<Guid, Guid>(), B, T(0), null);
        Check("categories: a hidden label isn't taken off when it isn't among the shown categories, and its task keeps it", keptHidden.Labels.Count(item => item.Label.IsLive) == 2 && Of(keptHidden, 1).LabelId == secretId);
        (TaskLists takenOff, _) = TaskCategoryEdits.Apply(twoLabels, [new TaskCategory(Guid.NewGuid(), "Work", "#2F6BEA")], new Dictionary<Guid, Guid>(), B, T(0), [A]);
        Check("categories: a removed device's label is shown, so leaving it out takes it off", takenOff.Labels.Count(item => item.Label.IsLive) == 1 && Of(takenOff, 1).LabelId is null);

        // ---- finding 6: a restore
        foreach ((DeviceOnlyLabelRejoinCases.RestoreCase c, int index) in DeviceOnlyLabelRejoinCases.Restores.Select((c, index) => (c, index)))
        {
            TaskLists result = DeviceOnlyLabelRejoinCases.RestoreResult(c);
            TaskLabel? label = result.Labels.Select(item => item.Label).FirstOrDefault();
            SyncTagScope? scope = result.TagScopes?.FirstOrDefault();
            TaskItem? task = result.Tasks.Select(item => item.Task).FirstOrDefault();
            (bool ok, string detail) = index switch
            {
                0 => (label is { } l0 && Text(l0.OnlyOn) == "b" && l0.OnlyOnStamp == new TaskFieldStamp(T(0), B) && scope is { } s0 && Text(s0.OnlyOn) == "b" && s0.EditedAt == T(0)
                    && TaskScopes.LabelVisible(l0, B, null), Text(label?.OnlyOn)),
                1 => (label is { } l1 && Text(l1.OnlyOn) == "a" && l1.OnlyOnStamp == new TaskFieldStamp(T(0), A) && Text(scope?.OnlyOn) == "a", Text(label?.OnlyOn)),
                2 => (label is { } l2 && Text(l2.OnlyOn) == "a" && l2.OnlyOnStamp == new TaskFieldStamp(T(0), B), Text(label?.OnlyOn)),
                3 => (label is { } l3 && l3.OnlyOnStamp is null && l3.OnlyOn is null, "stamp " + label?.OnlyOnStamp),
                4 => (label is { } l4 && Text(l4.OnlyOn) == "b,c", Text(label?.OnlyOn)),
                5 => (task is { } t5 && t5.LabelId == secretId && t5.Tags!.SequenceEqual(["travel", "private"]), string.Join(",", task?.Tags ?? []) + " " + task?.LabelId),
                _ => (result.Labels.Count == 0 && result.TagScopes is { Count: 0 }, result.Labels.Count + " labels"),
            };
            Check("restore: " + c.Name, ok, detail);
        }

        // ---- NITs
        TaskLists renamedAtOnce = TaskLabelEdits.SetOnlyOn(hiddenWork, workId, TaskLabelEdits.Joined([A], B), T(0), B);
        Check("set: a join stamps the device list only; the label's own edit time (a rename or recolour made at the same time) is not bumped",
            renamedAtOnce.Labels.Single().Label.EditedAt == DeviceOnlyLabelCases.Work().EditedAt && Text(renamedAtOnce.Labels.Single().Label.OnlyOn) == "a,b");
        List<SyncTagScope> many = Enumerable.Range(0, TagScopeMerge.MaxScopes + 30)
            .Select(index => index < 20 ? DeviceOnlyLabelCases.Scope("tombstone " + index, -5000 + index, A).Deleted(T(-4000 + index)) : DeviceOnlyLabelCases.Scope("live " + index, -3000 + index, A))
            .ToList();
        List<SyncTagScope>? capped = TagScopeMerge.Merge(many, [], T(0));
        Check("cap: at most 2000 scopes; the oldest tombstones go first, then the oldest live ones",
            capped is { Count: TagScopeMerge.MaxScopes } && capped.All(scope => scope.DeletedAt is null) && !capped.Any(scope => scope.Name == "live 20" || scope.Name == "live 29") && capped.Any(scope => scope.Name == "live 30"),
            capped?.Count.ToString() ?? "null");
        Check("cap: under the limit nothing goes", TagScopeMerge.Merge(many.Take(TagScopeMerge.MaxScopes).ToList(), [], T(0))!.Count == TagScopeMerge.MaxScopes);
    }
}
