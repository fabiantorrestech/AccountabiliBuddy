using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;
using static AccountabiliBuddy.Checks.Tasks.TaskActionFixtures;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// Task views: filters, group, sort.
/// </summary>
internal static class TaskViewChecks
{
    public static void Run()
    {
        Views();
    }

    // Recovered checks, from "views: filters, group, sort".
    private static void Views()
    {
        var vl = new List<SyncTaskItem>
        {
            XT(1, "overdue yesterday", TaskBin.Sort, 1, 101, createdHoursAgo: 500, touchedHoursAgo: 24 * 5, edit: t => t with { DueOn = new DateOnly(2026, 11, 10), EstimateMinutes = 10, LabelId = xLabWork, Tags = ["a"] }),
            XT(2, "due today", TaskBin.Next, 1, 102, createdHoursAgo: 400, touchedHoursAgo: 24 * 3, edit: t => t with { DueOn = new DateOnly(2026, 11, 11), EstimateMinutes = 25, LabelId = xLabWork, Tags = ["a", "b"], Highlight = true }),
            XT(3, "due tomorrow", TaskBin.Later, 1, 103, createdHoursAgo: 300, touchedHoursAgo: 24 * 10, edit: t => t with { DueOn = new DateOnly(2026, 11, 12), EstimateMinutes = 50, LabelId = xLabHome, Tags = ["b"] }),
            XT(4, "due in five", TaskBin.Sort, 2, 104, createdHoursAgo: 200, touchedHoursAgo: 24 * 2, edit: t => t with { DueOn = new DateOnly(2026, 11, 16) }),
            XT(5, "no due, long, old", TaskBin.Later, 2, 105, createdHoursAgo: 100, touchedHoursAgo: 24 * 60, edit: t => t with { EstimateMinutes = 90 }),
            XT(6, "queued, today 8 am", TaskBin.Queued, 1, 106, createdHoursAgo: 50, touchedHoursAgo: 1, edit: t => t with { DueOn = new DateOnly(2026, 11, 11), DueAt = new TimeOnly(8, 0) }),
            XT(7, "deleted", TaskBin.Sort, 3, 107),
        };
        vl[6] = vl[6].Deleted(now);
        var vtasks = vl.Select(i => i.Task).ToList();
        var ctx = new TaskViewContext(now, zone, xLabels.Select(i => i.Label).ToList());
        string V(TaskViewConfig cfg, TaskViewContext? c = null) => XList(TaskViewRules.Apply(vtasks, cfg, c ?? ctx).Tasks.OrderBy(t => t.Id));
        string Vo(TaskViewConfig cfg, TaskViewContext? c = null) => XList(TaskViewRules.Apply(vtasks, cfg, c ?? ctx).Tasks);
        TaskViewConfig F(TaskViewFilter only) => new(only);

        Check("view: everything shows every live task (not the deleted one)", V(TaskViewConfig.Everything) == "1,2,3,4,5,6");
        Check("view/due: Overdue = a past date, or today with its time passed (not the one due today without a time)", V(F(new(Due: ["overdue"]))) == "1,6");
        Check("view/due: Today, Tomorrow, This week (today and six more), No due date", V(F(new(Due: ["today"]))) == "2,6" && V(F(new(Due: ["tomorrow"]))) == "3"
            && V(F(new(Due: ["thisWeek"]))) == "2,3,4,6" && V(F(new(Due: ["none"]))) == "5");
        Check("view/due: a custom range, both ends in", V(F(new(Due: ["range:2026-11-12..2026-11-16"]))) == "3,4" && V(F(new(Due: ["range:2026-11-12"]))) == "");
        Check("view/due: ticks in one list widen it", V(F(new(Due: ["tomorrow", "none"]))) == "3,5");
        Check("view/time: <=10, <=25, <=50, >=50, none (<=25 is the Quick wins view)", V(F(new(Time: ["le10"]))) == "1" && V(F(new(Time: ["le25"]))) == "1,2" && V(F(new(Time: ["le50"]))) == "1,2,3"
            && V(F(new(Time: ["ge50"]))) == "3,5" && V(F(new(Time: ["none"]))) == "4,6");
        Check("view/time: the built-in views use them", V(TaskView.BuiltIns(now)[1].Config) == "1,2" && V(TaskView.BuiltIns(now)[2].Config) == "3,5" && V(TaskView.BuiltIns(now)[0].Config) == "1,2,3,4,5,6");
        Check("view/filters: different lists narrow it (a task must match each)", V(F(new(Due: ["today"], Time: ["le25"]))) == "2");
        Check("view/untouched: 1 week, 2 weeks, 4 and 8 weeks", V(F(new(Old: ["1w"]))) == "3,5" && V(F(new(Old: ["8w"]))) == "5" && V(F(new(Old: ["4w"]))) == "5" && V(F(new(Old: ["2w"]))) == "5");
        Check("view/highlighted: only highlighted tasks", V(F(new(HighlightedOnly: true))) == "2");
        Check("view/labels: one or more labels, No label alone, or both", V(new(TaskViewFilter.None, Labels: [xLabWork])) == "1,2" && V(new(TaskViewFilter.None, NoLabel: true)) == "4,5,6"
            && V(new(TaskViewFilter.None, Labels: [xLabWork], NoLabel: true)) == "1,2,4,5,6" && V(new(TaskViewFilter.None, Labels: [xLabHome, xLabWork])) == "1,2,3");
        Check("view/tags: match any, match all (case-insensitive)", V(new(TaskViewFilter.None, Tags: ["a", "b"])) == "1,2,3" && V(new(TaskViewFilter.None, Tags: ["a", "B"], Match: "all")) == "2" && V(new(TaskViewFilter.None, Tags: ["A"])) == "1,2");
        Check("view/bins: only these bins", V(new(TaskViewFilter.None, Bins: [TaskBin.Sort])) == "1,4" && V(new(TaskViewFilter.None, Bins: [TaskBin.Sort, TaskBin.Queued])) == "1,4,6");
        Check("view/scope: the Shelf scope leaves Today's bins out", V(TaskViewConfig.Everything, ctx with { Scope = TaskBins.Shelf }) == "1,2,3,4,5");
        Check("view/unknown: an unknown filter value matches nothing; an unknown sort or group falls back to manual and bins",
            V(F(new(Due: ["bogus"]))) == "" && V(F(new(Time: ["huge"]))) == "" && V(F(new(Old: ["xw"]))) == "" && Vo(new(TaskViewFilter.None, Sort: "from-the-future", Group: "sideways")) == "6,1,4,2,3,5");

        // group
        var byBin = TaskViewRules.Apply(vtasks, TaskViewConfig.Everything, ctx with { Scope = TaskBins.Shelf });
        Check("view/group bins: a section per bin in order, tasks in their place order", string.Join("|", byBin.Groups.Select(g => g.Title + ":" + XList(g.Tasks))) == "To sort:1,4|Next:2|Later:3,5");
        var emptyBins = TaskViewRules.Apply(vtasks.Where(t => t.Bin != TaskBin.Next), TaskViewConfig.Everything, ctx with { Scope = TaskBins.Shelf, ShowEmptyBins = true });
        Check("view/group bins: empty bins listed when asked", emptyBins.Groups.Count == 3 && emptyBins.Groups[1].Tasks.Count == 0);
        var byLabel = TaskViewRules.Apply(vtasks, new(TaskViewFilter.None, Group: "label"), ctx);
        Check("view/group label: label order, then No label", string.Join("|", byLabel.Groups.Select(g => g.Title + ":" + XList(g.Tasks))) == "Work:1,2|Home:3|No label:6,4,5");
        var byTag = TaskViewRules.Apply(vtasks, new(TaskViewFilter.None, Group: "tag"), ctx);
        Check("view/group tag: a task sits under each of its tags; No tag last", string.Join("|", byTag.Groups.Select(g => g.Title + ":" + XList(g.Tasks))) == "#a:1,2|#b:2,3|No tag:6,4,5" && byTag.Count == 6);
        var byNone = TaskViewRules.Apply(vtasks, new(TaskViewFilter.None, Group: "none"), ctx);
        Check("view/group none: one list in manual order (bin then place)", byNone.Groups.Count == 1 && XList(byNone.Groups[0].Tasks) == "6,1,4,2,3,5");

        // sort
        Check("view/sort: manual keeps the bin places", Vo(TaskViewConfig.Everything) == "6,1,4,2,3,5");
        Check("view/sort: due soonest first (a date without a time counts from midnight), no due date last", Vo(new(TaskViewFilter.None, Sort: "dueAsc", Group: "none")) == "1,2,6,3,4,5");
        Check("view/sort: due latest first, no due date still last", Vo(new(TaskViewFilter.None, Sort: "dueDesc", Group: "none")) == "4,3,6,2,1,5");
        Check("view/sort: newest and oldest (by when they were made)", Vo(new(TaskViewFilter.None, Sort: "newest", Group: "none")) == "6,5,4,3,2,1" && Vo(new(TaskViewFilter.None, Sort: "oldest", Group: "none")) == "1,2,3,4,5,6");
        Check("view/sort: untouched first = the longest untouched", Vo(new(TaskViewFilter.None, Sort: "untouched", Group: "none")) == "5,3,1,2,4,6");
        Check("view/sort: longest and shortest by time limit, no limit last", Vo(new(TaskViewFilter.None, Sort: "longest", Group: "none")) == "5,3,2,1,6,4" && Vo(new(TaskViewFilter.None, Sort: "shortest", Group: "none")) == "1,2,3,5,6,4");
        var sh1 = Vo(new(TaskViewFilter.None, Sort: "shuffle", Group: "none", Seed: 7));
        var sh1b = Vo(new(TaskViewFilter.None, Sort: "shuffle", Group: "none", Seed: 7));
        var shOther = new[] { 8, 9, 10, 11, 12 }.Select(s => Vo(new(TaskViewFilter.None, Sort: "shuffle", Group: "none", Seed: s))).ToList();
        Check("view/sort: shuffle is the same order for the same seed (stored with the view), another seed reshuffles, nothing is lost",
            sh1 == sh1b && shOther.Any(o => o != sh1) && sh1.Split(',').OrderBy(x => x).SequenceEqual(["1", "2", "3", "4", "5", "6"]));
        Check("view/sort: shuffle stays inside the groups", string.Join("|", TaskViewRules.Apply(vtasks, new(TaskViewFilter.None, Sort: "shuffle", Seed: 3), ctx with { Scope = TaskBins.Shelf }).Groups.Select(g => g.Tasks.Count)) == "2|1|2");
        Check("view/pin: highlighted tasks first in their group when pinned; kept in place when not",
            Vo(new(TaskViewFilter.None, Sort: "oldest", Group: "none", PinHighlights: true)) == "2,1,3,4,5,6" && Vo(new(TaskViewFilter.None, Sort: "oldest", Group: "none")) == "1,2,3,4,5,6");
        Check("view/density and seed round-trip through the synced view", J(new TaskViewConfig(TaskViewFilter.None, Density: "compact", Seed: 9)).Contains("\"seed\":9")
            && JsonSerializer.Deserialize<TaskViewConfig>(J(new TaskViewConfig(TaskViewFilter.None, Density: "compact", Seed: 9)), SyncJson.Options)!.Seed == 9
            && JsonSerializer.Deserialize<TaskViewConfig>(J(TaskViewConfig.Everything), SyncJson.Options)!.Seed is null);
        Check("view/changed: the settings as a signature tell a change", TaskViewRules.Signature(TaskViewConfig.Everything) == TaskViewRules.Signature(TaskViewConfig.Everything with { })
            && TaskViewRules.Signature(TaskViewConfig.Everything) != TaskViewRules.Signature(TaskViewConfig.Everything with { PinHighlights = true }));

        // search through a view
        Check("view/search: words narrow the view, a number finds one task", V(TaskViewConfig.Everything, ctx with { Search = "due today" }) == "2" && V(TaskViewConfig.Everything, ctx with { Search = "104" }) == "4"
            && V(TaskViewConfig.Everything, ctx with { Search = "nothing like this" }) == "");

        // ---- view edits ----
        var vlists = TaskViewEdits.WithBuiltIns(TaskLists.Empty, now);
        Check("views: the three built-ins (Default, Quick wins, Deep work) are made when missing", TaskViewEdits.Live(vlists).Select(v => v.Name).SequenceEqual(["Default", "Quick wins", "Deep work"])
            && ReferenceEquals(TaskViewEdits.WithBuiltIns(vlists, now), vlists));
        var (vsaved, saved) = TaskViewEdits.Save(vlists, "  Launch week  ", "rocket", new TaskViewConfig(TaskViewFilter.None, Group: "tag"), now);
        Check("views: Save adds a view at the end with a cleaned name", saved is { Name: "Launch week", Position: 4 } && TaskViewEdits.Live(vsaved).Count == 4 && TaskViewEdits.CleanName("   ") == "My view" && TaskViewEdits.CleanName(new string('x', 60)).Length == 40);
        var vupd = TaskViewEdits.Update(vsaved, saved!.Id, "Launch", null, new TaskViewConfig(TaskViewFilter.None, Group: "label"), now.AddMinutes(1));
        Check("views: Update changes name and settings and moves the stamp on", TaskViewEdits.Live(vupd).Last() is { Name: "Launch", Icon: "rocket" } u1 && u1.Config.Group == "label" && u1.EditedAt > saved.EditedAt);
        Check("views: a built-in view can be changed but never deleted", ReferenceEquals(TaskViewEdits.Delete(vupd, TaskView.DefaultId, now), vupd) && TaskViewEdits.Live(TaskViewEdits.Update(vupd, TaskView.QuickWinsId, null, null, new TaskViewConfig(new TaskViewFilter(Time: ["le10"])), now)).Count == 4);
        var vdel = TaskViewEdits.Delete(vupd, saved.Id, now.AddMinutes(2));
        Check("views: a deleted view is a tombstone that keeps no name", TaskViewEdits.Live(vdel).Count == 3 && vdel.Views.Single(v => v.Id == saved.Id).View is { DeletedAt: not null, Name: "" });
        var vsync = SharedListMerge.Merge(vupd.Views, vdel.Views, now.AddMinutes(3));
        Check("views: the delete wins the merge over the older version", vsync.Single(v => v.Id == saved.Id).View.DeletedAt is not null);
        var vup1 = TaskViewEdits.Upsert(vdel, G(50), "Old filter", new TaskViewConfig(TaskViewFilter.None, Bins: [TaskBin.Later]), now.AddMinutes(3));
        var vup2 = TaskViewEdits.Upsert(vup1, G(50), "Renamed filter", new TaskViewConfig(TaskViewFilter.None, Bins: [TaskBin.Sort]), now.AddMinutes(4));
        Check("views/old filters: a saved filter becomes a view, a later save of it updates the same view, a deleted one comes back",
            TaskViewEdits.Live(vup1).Last().Id == G(50) && TaskViewEdits.Live(vup2).Count(v => v.Id == G(50)) == 1 && TaskViewEdits.Live(vup2).Last().Name == "Renamed filter"
            && TaskViewEdits.Live(TaskViewEdits.Upsert(TaskViewEdits.Delete(vup2, G(50), now.AddMinutes(5)), G(50), "Back", TaskViewConfig.Everything, now.AddMinutes(5))).Any(v => v.Id == G(50) && v.Name == "Back"));
        var cats = new Dictionary<Guid, string> { [G(1)] = "Work", [G(2)] = "Gone" };
        int unmapped = 0;
        var legacy = LegacyTaskFilterMapper.Config(new LegacyTaskFilter(G(60), "x", ["Later", "Done", "Weird"], [G(1), G(2)], true, "ThisWeek", "DueDescending", "words"), cats, name => name == "Work" ? xLabWork : null, ref unmapped);
        Check("views/old filters: statuses become bins, categories labels, due and sort their new names; search words stay out",
            legacy.Bins!.SequenceEqual([TaskBin.Next, TaskBin.Later, TaskBin.Done]) && legacy.Labels!.SequenceEqual([xLabWork]) && legacy.NoLabel && legacy.Only.Due!.SequenceEqual(["thisWeek"]) && legacy.Sort == "dueDesc" && unmapped == 1);
        var vseed = TaskViewEdits.Reshuffled(vlists, TaskView.DefaultId, 42, now.AddMinutes(1));
        Check("views: a reshuffle stores the new seed in the view (so it syncs)", TaskViewEdits.Live(vseed).First().Config.Seed == 42);
    }
}
