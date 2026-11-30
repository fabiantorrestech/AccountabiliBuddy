using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.AppChecks.Goals.GoalsWorld;

namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>
/// GS5a (ADR 76 amended): the goal sources "a task carries this goal" and "milestone tasks" in the goal maths, each expected value stated
/// by hand: the focus of sessions whose checklist holds a task that carries the goal counts once (also beside a label rule), an off rule or
/// another goal's task counts nothing, a milestone counts each finished linked task on its local day, and the links are read off the task
/// list (open, finished in History, never a tombstone; a goal that no longer exists keeps its tasks). Also records
/// the counting and links cases of the gs5a fixtures for the phone's twin (GS5b); the fixture writer (P0.3) writes them.
/// </summary>
internal static class GoalTaskLinkMathsChecks
{
    private static GoalSourceData WithLinks(GoalSourceData data, params GoalTaskLink[] links) => data with { TaskLinks = links };

    public static void Run(Action<string, bool, string?> check)
    {
        void Check(string name, bool ok, string? detail = null) => check("gs5a: " + name, ok, detail);
        var counting = new JsonArray();

        // ---- availability
        Check("sources: a task carries this goal and milestone tasks count on every device (GS5b: the phone links and counts them)",
            GoalSources.AvailabilityOf(GoalSourceType.GoalField) == GoalSourceAvailability.Everywhere && GoalSources.AvailabilityOf(GoalSourceType.MilestoneTasks) == GoalSourceAvailability.Everywhere);
        Check("sources: weight stays Coming soon", GoalSources.AvailabilityOf(GoalSourceType.HealthWeight) == GoalSourceAvailability.ComingSoon);
        Goal plainGoal = G(GoalKind.Time, new GoalTarget(GoalPeriod.Day, 15, GoalUnit.Minutes), [Rule(GoalSourceType.Hand)], D(10, 1), id: 800);
        Goal deepWork = G(GoalKind.Time, new GoalTarget(GoalPeriod.Day, 60, GoalUnit.Minutes), [GoalSources.DeepWorkRule], D(10, 1), builtIn: true, id: 801);
        Check("sources: a goal may add either source, Deep work may not", GoalSources.AllowedFor(plainGoal, GoalSourceType.GoalField) && GoalSources.AllowedFor(plainGoal, GoalSourceType.MilestoneTasks)
            && !GoalSources.AllowedFor(deepWork, GoalSourceType.GoalField) && !GoalSources.AllowedFor(deepWork, GoalSourceType.MilestoneTasks));

        // ---- focus: a task carries this goal
        SessionTask linked = Task("Read chapter 3");
        SessionTask other = Task("Email");
        SessionTask labelled = Task("Conjugate", "Spanish");
        Goal goal = G(GoalKind.Time, new GoalTarget(GoalPeriod.Day, 15, GoalUnit.Minutes), [Rule(GoalSourceType.GoalField)], D(10, 1), id: 810, name: "Piano");
        GoalTaskLink link(SessionTask task, Goal of) => new(task.Id, of.Id, task.Title, null);

        void Case(string name, Goal subject, IReadOnlyList<IReadOnlyList<SyncSession>> devices, IReadOnlyList<GoalTaskLink> links, double minutes, string[] sources)
        {
            GoalSourceData data = WithLinks(Data(devices), links.ToArray());
            GoalDayState state = GoalCounting.Day(subject, data, Today, Today);
            string got = $"{state.Minutes} min, {string.Join(",", state.Sources)}";
            Check("focus: " + name, state.Minutes == minutes && state.Sources.Select(source => source.ToString()).SequenceEqual(sources), got);
            counting.Add(new JsonObject
            {
                ["name"] = name,
                ["input"] = new JsonObject
                {
                    ["zoneOffsetMinutes"] = ZoneOffsetMinutes, ["now"] = GoalFixtures.Json(Now), ["today"] = GoalFixtures.Json(Today), ["goal"] = GoalFixtures.Json(subject),
                    ["devices"] = new JsonArray(devices.Select(device => GoalFixtures.Json(device)).ToArray()),
                    ["links"] = new JsonArray(links.Select(item => new JsonObject
                        { ["taskId"] = item.TaskId.ToString("D"), ["goalId"] = item.GoalId.ToString("D"), ["title"] = item.Title, ["doneAt"] = item.DoneAt is null ? null : GoalFixtures.Json(item.DoneAt) }).ToArray<JsonNode?>()),
                },
                ["expected"] = new JsonObject { ["minutes"] = state.Minutes, ["value"] = state.Value, ["sources"] = GoalFixtures.Json(state.Sources), ["hit"] = state.Hit },
            });
        }

        SyncSession withLinked = S(Today, 10, 0, 10, 30, [linked, other]);
        Case("the focus of a session whose checklist holds a linked task counts (30 min)", goal, [[withLinked]], [link(linked, goal)], 30, ["GoalField"]);
        Case("a session with only other tasks counts nothing", goal, [[S(Today, 11, 0, 11, 20, [other])]], [link(linked, goal)], 0, []);
        Case("a task linked to another goal counts nothing here", goal, [[withLinked]], [link(linked, G(GoalKind.Time, new GoalTarget(GoalPeriod.Day, 15, GoalUnit.Minutes), [], D(10, 1), id: 811))], 0, []);
        Case("no links at all: nothing counts", goal, [[withLinked]], [], 0, []);
        Case("a session with no checklist counts nothing", goal, [[S(Today, 9, 0, 9, 30, null)]], [link(linked, goal)], 0, []);
        Case("another device's session counts too, overlapping minutes once (10:00-10:30 and 10:20-10:40: 40 min)", goal,
            [[withLinked], [S(Today, 10, 20, 10, 40, [linked])]], [link(linked, goal)], 40, ["GoalField"]);
        Goal off = G(GoalKind.Time, new GoalTarget(GoalPeriod.Day, 15, GoalUnit.Minutes), [Rule(GoalSourceType.GoalField, automatic: false)], D(10, 1), id: 812);
        Case("a switched-off source counts nothing", off, [[withLinked]], [link(linked, off)], 0, []);

        Goal both = G(GoalKind.Time, new GoalTarget(GoalPeriod.Day, 15, GoalUnit.Minutes), [Rule(GoalSourceType.FocusLabel, label: "Spanish"), Rule(GoalSourceType.GoalField)], D(10, 1), id: 813, name: "Spanish");
        Case("a minute that matches both the label rule and the link counts once (30 min, not 60)", both,
            [[S(Today, 10, 0, 10, 30, [labelled])]], [link(labelled, both)], 30, ["FocusLabel", "GoalField"]);

        Goal deepLinked = deepWork;
        Case("Deep work counts all focus whatever links say (a linked task changes nothing)", deepLinked, [[S(Today, 10, 0, 10, 30, [linked])]], [link(linked, deepLinked)], 30, ["FocusAll"]);

        Goal habit = G(GoalKind.Habit, new GoalTarget(GoalPeriod.Day, 1, GoalUnit.YesNo), [Rule(GoalSourceType.GoalField, threshold: 20)], D(10, 1), id: 814);
        Case("a habit ticks itself once the linked tasks' focus reaches its threshold (30 of 20 min)", habit, [[withLinked]], [link(linked, habit)], 30, ["GoalField"]);

        // The link as it is now: a task whose link was cleared no longer counts its old sessions (documented).
        Case("a link cleared since: the old session no longer counts for the goal (the link as it is now)", goal, [[withLinked]], [], 0, []);

        // A deleted goal's tasks keep their id; the same goal restored counts them again.
        Guid deletedGoalId = Id(899);
        TaskItem keeper = new(Guid.NewGuid(), "Linked to a deleted goal", TaskBin.Queued, 1, Now, Now, Now, GoalId: deletedGoalId);
        IReadOnlyList<GoalTaskLink> kept = GoalTaskLinks.From(new TaskLists([new SyncTaskItem(keeper, TaskFieldStamps.None)], [], [], []));
        Check("links: a task keeps the id of a goal that no longer exists (nothing clears it)", kept.Count == 1 && kept[0].GoalId == deletedGoalId && kept[0].TaskId == keeper.Id);
        GoalSourceData ghost = WithLinks(Data([[withLinked]]), kept.ToArray());
        Check("links: and no live goal counts it", GoalCounting.Day(goal, ghost, Today, Today).Minutes == 0 && ghost.TaskIdsOf(goal.Id).Count == 0 && ghost.TaskIdsOf(deletedGoalId).Count == 1);

        // ---- milestone tasks
        Goal milestone = G(GoalKind.Milestone, new GoalTarget(GoalPeriod.Day, null, GoalUnit.Count, GoalDirection.AtLeast, 4), [Rule(GoalSourceType.MilestoneTasks)], D(10, 1), id: 820, name: "Launch");
        DateOnly yesterday = Today.AddDays(-1);
        GoalTaskLink done(string title, DateTimeOffset at, Goal of) => new(Guid.NewGuid(), of.Id, title, at);
        GoalTaskLink[] links =
        [
            done("a", At(yesterday, 9), milestone), done("b", At(yesterday, 23, 30), milestone), done("c", At(Today, 0, 10), milestone),
            new(Guid.NewGuid(), milestone.Id, "open", null), done("other goal", At(Today, 9), goal),
        ];
        GoalSourceData milestoneData = WithLinks(Data([]), links);
        GoalDayState yesterdayState = GoalCounting.Day(milestone, milestoneData, yesterday, Today);
        GoalDayState todayState = GoalCounting.Day(milestone, milestoneData, Today, Today);
        Check("milestone: two tasks finished yesterday (9 AM, 11:30 PM local) count 2 that day", yesterdayState.Value == 2 && yesterdayState.Sources.Contains(GoalSourceType.MilestoneTasks), $"{yesterdayState.Value}");
        Check("milestone: one finished at 12:10 AM today counts 1 today; the open and the other goal's count nothing", todayState.Value == 1, $"{todayState.Value}");
        GoalTargetProgress? progress = GoalStatus.Target(milestone, milestoneData, Today);
        Check("milestone: the target shows 3 of 4", progress is { Current: 3, Target: 4, Met: false }, $"{progress?.Current}/{progress?.Target}");

        // GS5b review N6: the phone writes doneAt in UTC; the local day is still the one the finish fell on (04:30Z = 11:30 PM the day before at -05:00).
        var utcStart = new DateTimeOffset(Today.Year, Today.Month, Today.Day, 4, 30, 0, TimeSpan.Zero);
        GoalTaskLink[] utcLinks = [done("utc a", utcStart, milestone), done("utc b", utcStart.AddHours(1.5), milestone), done("utc c", utcStart.AddHours(20), milestone)];
        GoalSourceData utcData = WithLinks(Data([]), utcLinks);
        GoalDayState utcYesterday = GoalCounting.Day(milestone, utcData, yesterday, Today);
        GoalDayState utcToday = GoalCounting.Day(milestone, utcData, Today, Today);
        Check("milestone: a UTC doneAt counts on its local day (04:30Z is yesterday 11:30 PM, 06:00Z is today 1 AM, 00:30Z tomorrow's is today 7:30 PM)", utcYesterday.Value == 1 && utcToday.Value == 2, $"{utcYesterday.Value} {utcToday.Value}");
        counting.Add(new JsonObject
        {
            ["name"] = "milestone: a finish written in UTC counts on its local day (04:30Z = 11:30 PM the day before)",
            ["input"] = new JsonObject
            {
                ["zoneOffsetMinutes"] = ZoneOffsetMinutes, ["now"] = GoalFixtures.Json(Now), ["today"] = GoalFixtures.Json(Today), ["goal"] = GoalFixtures.Json(milestone),
                ["devices"] = new JsonArray(),
                ["links"] = new JsonArray(utcLinks.Select(item => new JsonObject
                    { ["taskId"] = item.TaskId.ToString("D"), ["goalId"] = item.GoalId.ToString("D"), ["title"] = item.Title, ["doneAt"] = GoalFixtures.Json(item.DoneAt) }).ToArray<JsonNode?>()),
                ["days"] = new JsonArray(GoalFixtures.Json(yesterday), GoalFixtures.Json(Today)),
            },
            ["expected"] = new JsonObject
            {
                ["values"] = new JsonArray(utcYesterday.Value, utcToday.Value),
                ["target"] = new JsonObject { ["current"] = GoalStatus.Target(milestone, utcData, Today)!.Current, ["target"] = GoalStatus.Target(milestone, utcData, Today)!.Target },
            },
        });

        GoalEntry hand = E(milestone, Today, 2);
        GoalSourceData withHand = Data([], [hand]) with { TaskLinks = links };
        Check("milestone: a hand entry adds to the finished tasks (1 + 2 today)", GoalCounting.Day(milestone, withHand, Today, Today).Value == 3);
        Goal noRule = G(GoalKind.Milestone, new GoalTarget(GoalPeriod.Day, 4, GoalUnit.Count), [Rule(GoalSourceType.Hand)], D(10, 1), id: 821);
        Check("milestone: no milestone-tasks rule, linked tasks count nothing", GoalCounting.Day(noRule, WithLinks(Data([]), links.Select(item => item with { GoalId = noRule.Id }).ToArray()), yesterday, Today).Value == 0);
        Goal offRule = G(GoalKind.Milestone, new GoalTarget(GoalPeriod.Day, 4, GoalUnit.Count), [Rule(GoalSourceType.MilestoneTasks, automatic: false)], D(10, 1), id: 822);
        Check("milestone: a switched-off rule counts nothing", GoalCounting.Day(offRule, WithLinks(Data([]), links.Select(item => item with { GoalId = offRule.Id }).ToArray()), yesterday, Today).Value == 0);
        Goal timeWithMilestoneRule = G(GoalKind.Time, new GoalTarget(GoalPeriod.Day, 15, GoalUnit.Minutes), [Rule(GoalSourceType.MilestoneTasks)], D(10, 1), id: 823);
        Check("milestone: only a milestone goal counts finished tasks (a time goal with the rule counts no focus from it)",
            GoalCounting.Day(timeWithMilestoneRule, WithLinks(Data([[withLinked]]), links.Select(item => item with { GoalId = timeWithMilestoneRule.Id }).ToArray()), yesterday, Today).Value == 0);

        counting.Add(new JsonObject
        {
            ["name"] = "milestone: finished tasks count one each on their local day; open and other goals' tasks never",
            ["input"] = new JsonObject
            {
                ["zoneOffsetMinutes"] = ZoneOffsetMinutes, ["now"] = GoalFixtures.Json(Now), ["today"] = GoalFixtures.Json(Today), ["goal"] = GoalFixtures.Json(milestone),
                ["devices"] = new JsonArray(),
                ["links"] = new JsonArray(links.Select(item => new JsonObject
                    { ["taskId"] = item.TaskId.ToString("D"), ["goalId"] = item.GoalId.ToString("D"), ["title"] = item.Title, ["doneAt"] = item.DoneAt is null ? null : GoalFixtures.Json(item.DoneAt) }).ToArray<JsonNode?>()),
                ["days"] = new JsonArray(GoalFixtures.Json(yesterday), GoalFixtures.Json(Today)),
            },
            ["expected"] = new JsonObject
            {
                ["values"] = new JsonArray(yesterdayState.Value, todayState.Value),
                ["target"] = new JsonObject { ["current"] = progress!.Current, ["target"] = progress.Target },
            },
        });

        // ---- S1 (review, closed by GS5b): a goal with a #tag source and "a task carries this goal", and a session whose task has the tag AND the link.
        // The PC counts the link itself (30); its #tag extra for the phone is "tag minutes beyond labels and links" = 0. The phone counts the link from its
        // own task list (GS5b), so it shows the PC's 30; a phone without the links would show 0 (it showed 30 through the tag extra before GS5a).
        Goal tagAndLink = G(GoalKind.Time, new GoalTarget(GoalPeriod.Day, 15, GoalUnit.Minutes), [Rule(GoalSourceType.FocusTag, tag: "spanish"), Rule(GoalSourceType.GoalField)], D(10, 1), id: 830);
        SessionTask taggedAndLinked = Task("Read", null, "spanish");
        IReadOnlyList<IReadOnlyList<SyncSession>> pcDevices = [[S(Today, 10, 0, 10, 30, [taggedAndLinked])]];
        GoalSourceData pcCounts = WithLinks(Data(pcDevices), link(taggedAndLinked, tagAndLink));
        List<GoalFocusSession> ownSessions = pcDevices.SelectMany(device => GoalFocusAttribution.FromSynced(device, Now, Zone)).ToList();
        double extra = GoalDerivedMinutes.FocusLocalExtra(tagAndLink, ownSessions, Today, pcCounts.TaskIdsOf(tagAndLink.Id));
        GoalSourceData phoneData = Data(pcDevices, [E(tagAndLink, Today, extra, GoalEntrySource.FocusLocal)], tags: false);
        double phoneWithLinks = GoalCounting.Day(tagAndLink, WithLinks(phoneData, link(taggedAndLinked, tagAndLink)), Today, Today).Minutes;
        double phoneWithout = GoalCounting.Day(tagAndLink, phoneData, Today, Today).Minutes;
        Check("S1 closed (GS5b): tag + link goal: the PC counts 30, its #tag extra is 0, a phone that counts the link shows the same 30 (without links it would show 0)",
            GoalCounting.Day(tagAndLink, pcCounts, Today, Today).Minutes == 30 && extra == 0 && phoneWithLinks == 30 && phoneWithout == 0, $"{GoalCounting.Day(tagAndLink, pcCounts, Today, Today).Minutes} {extra} {phoneWithLinks} {phoneWithout}");

        // ---- the links off the task list
        DateTimeOffset at = Now;
        Guid g1 = Id(901), g2 = Id(902);
        TaskItem open = new(Id(31), "open", TaskBin.Queued, 1, at, at, at, GoalId: g1);
        TaskItem finished = new(Id(32), "finished", TaskBin.Done, 2, at, at, at, DoneAt: at.AddHours(-3), GoalId: g1);
        TaskItem none = new(Id(33), "no link", TaskBin.Queued, 3, at, at, at);
        TaskItem tombstone = new TaskItem(Id(34), "gone", TaskBin.Queued, 4, at, at, at, GoalId: g2).Deleted(at);
        TaskItem inHistory = new(Id(35), "old finished", TaskBin.Done, 5, at, at, at, PrevBin: TaskBin.Later, DoneAt: at.AddDays(-5), GoalId: g2);
        var entry = new SyncTaskLogItem(new TaskHistoryEntry(inHistory.Id, TaskHistoryKind.Finished, at.AddDays(-5), inHistory, at.AddDays(-5)));
        var deletedEntry = new SyncTaskLogItem(new TaskHistoryEntry(Id(36), TaskHistoryKind.Deleted, at, inHistory with { Id = Id(36), DoneAt = null }, at));
        var duplicate = new SyncTaskLogItem(new TaskHistoryEntry(finished.Id, TaskHistoryKind.Finished, at.AddHours(-3), finished, at));
        var lists = new TaskLists(
            new[] { open, finished, none, tombstone }.Select(task => new SyncTaskItem(task, TaskFieldStamps.None)).ToList(), [], [], [entry, deletedEntry, duplicate]);
        IReadOnlyList<GoalTaskLink> read = GoalTaskLinks.From(lists);
        Check("links: open and finished tasks with a goal, the History entry of a finished one, once each; no tombstone, no unlinked task, no deleted entry",
            read.Count == 3 && read.Any(item => item.TaskId == open.Id && item.GoalId == g1 && !item.IsDone) && read.Any(item => item.TaskId == finished.Id && item.IsDone)
            && read.Any(item => item.TaskId == inHistory.Id && item.GoalId == g2 && item.DoneAt == at.AddDays(-5)), string.Join(";", read.Select(item => item.Title)));
        var linksFile = new JsonArray();
        linksFile.Add(new JsonObject
        {
            ["name"] = "links off the task list",
            ["input"] = new JsonObject { ["tasks"] = GoalFixtures.Json(lists.Tasks), ["log"] = GoalFixtures.Json(lists.Log) },
            ["expected"] = GoalFixtures.Json(read),
        });

        Write("counting", "AccountabiliBuddy.Core.Goals.GoalCounting.Day / GoalStatus.Target with GoalSourceData.TaskLinks", counting);
        Write("links", "AccountabiliBuddy.Core.Goals.GoalTaskLinks.From", linksFile);
    }

    private static void Write(string name, string source, JsonArray cases) => GoalFixtures.AddFile("gs5a", name, source, cases);
}
