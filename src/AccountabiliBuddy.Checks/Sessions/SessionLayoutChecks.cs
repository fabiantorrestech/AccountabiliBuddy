using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;

namespace AccountabiliBuddy.Checks.Sessions;

/// <summary>
/// The session layout: used tasks with "End and mark the rest unfinished", grouped steps, the swap's order rule.
/// </summary>
internal static class SessionLayoutChecks
{
    public static void Run()
    {
        SessionLayout();
    }

    // Recovered checks, from "M5 task 4 (session layout): used tasks with "End and mark the rest unfinished", Grouped steps, the swap's order rule".
    private static void SessionLayout()
    {
        var a = new SessionSubtask(G(9401), "a", now);
        var b = new SessionSubtask(G(9402), "b", null);
        var q4c = new SessionSubtask(G(9403), "c", now);
        var d = new SessionSubtask(G(9404), "d", null);
        var e = new SessionSubtask(G(9405), "e", null);
        var f = new SessionSubtask(G(9406), "f", null);
        var g = new SessionSubtask(G(9407), "g", null);
        SessionTask openTask = new(G(9410), "open", null, []);
        SessionTask doneTask = new(G(9411), "done", now, []);
        SessionTask other = new(G(9412), "other", null, []);
        SessionChecklist ended = new SessionChecklist(now.AddHours(-1), true, [openTask, doneTask]);
        SessionChecklist endedToQueued = ended with { UnfinishedToQueued = true };

        HashSet<Guid> q4plain = SessionConsumed.Ids([ended], null);
        Check("m5/end: a plain end uses every task of its record (open and done)", q4plain.SetEquals([G(9410), G(9411)]));
        HashSet<Guid> toQueued = SessionConsumed.Ids([endedToQueued], null);
        Check("m5/end: 'mark the rest unfinished' leaves its open tasks unused (they are in Queued), the done ones stay used",
            toQueued.SetEquals([G(9411)]));
        SessionChecklist q4later = new SessionChecklist(now.AddMinutes(-10), true, [openTask]);
        Check("m5/end: a later session that takes the returned task uses it again",
            SessionConsumed.Ids([endedToQueued, q4later], null).Contains(G(9410)));
        SessionChecklist running = new SessionChecklist(null, false, [other]).Started(now);
        Check("m5/end: the running checklist's tasks are used; a draft's are not",
            SessionConsumed.Ids([], running).SetEquals([G(9412)]) && SessionConsumed.Ids([], new SessionChecklist(null, false, [other])).Count == 0);
        Check("m5/end: a running checklist ending with the outcome (its record being written) keeps its open tasks unused too",
            SessionConsumed.Ids([], running with { UnfinishedToQueued = true }).Count == 0
            && SessionConsumed.Ids([], new SessionChecklist(null, false, [other, doneTask]).Started(now) with { UnfinishedToQueued = true }).SetEquals([G(9411)]));
        SessionChecklist recorded = SessionConsumed.Recorded(endedToQueued);
        Check("m5rev/end: the record of an end with the outcome leaves the returned open tasks out and counts them as taken off open",
            recorded.Tasks.Select(t => t.Id).SequenceEqual([G(9411)]) && recorded.DroppedOpen == ended.DroppedOpen + 1 && !recorded.AllDone && recorded.UnfinishedToQueued);
        SessionChecklist recordedPlain = SessionConsumed.Recorded(ended);
        Check("m5rev/end (#51, ADR 95): a plain end's record also leaves its open tasks out (they went back to Next), counts them as taken off open and keeps them apart for goals",
            recordedPlain.Tasks.Select(t => t.Id).SequenceEqual([G(9411)]) && recordedPlain.DroppedOpen == ended.DroppedOpen + 1 && !recordedPlain.AllDone
            && recordedPlain.ReturnedOpen is { Count: 1 } kept && kept[0].Id == G(9410));
        SessionChecklist doneOnly = new SessionChecklist(now.AddHours(-1), true, [doneTask]);
        Check("m5rev/end (#51): with nothing open, a plain end's record is the checklist as it was",
            ReferenceEquals(SessionConsumed.Recorded(doneOnly), doneOnly));
        Check("m5rev/end: with the outcome but nothing open, the record is as it was (still 'all done')",
            SessionConsumed.Recorded(new SessionChecklist(now.AddHours(-1), true, [doneTask]) with { UnfinishedToQueued = true }) is { AllDone: true, DroppedOpen: 0 });
        Check("m5/end (#51, ADR 95): only the open tasks go back, after any end: to Queued with the outcome, to Next otherwise",
            SessionConsumed.Returned(endedToQueued).Select(t => t.Id).SequenceEqual([G(9410)]) && SessionConsumed.Returned(ended).Select(t => t.Id).SequenceEqual([G(9410)])
            && SessionConsumed.ReturnBin(endedToQueued) == TaskBin.Queued && SessionConsumed.ReturnBin(ended) == TaskBin.Next);
        string json = JsonSerializer.Serialize(endedToQueued, SyncJson.Options);
        SessionChecklist? q4back = JsonSerializer.Deserialize<SessionChecklist>(json, SyncJson.Options);
        string q4plainJson = JsonSerializer.Serialize(ended, SyncJson.Options);
        Check("m5/end: the outcome is kept with the record; a plain record doesn't write it",
            q4back is { UnfinishedToQueued: true } && !q4plainJson.Contains("unfinishedToQueued", StringComparison.OrdinalIgnoreCase)
            && JsonSerializer.Deserialize<SessionChecklist>(q4plainJson, SyncJson.Options) is { UnfinishedToQueued: false }, json);
        Check("m5/end: a waiting end keeps the outcome only when asked (default: a plain end)",
            new ArmedEnd(G(9420), ArmedEndKind.EndSession, now, now.AddMinutes(1), string.Empty).UnfinishedToQueued == false);

        // Grouped: "done (a–b, d)", skipped, upcoming.
        SessionTask steps7 = new(G(9430), "seven", null, [a, b with { DoneAt = now }, q4c with { DoneAt = null }, d with { DoneAt = now }, e, f, g]);
        Check("m5/grouped: done letters: a run joined with an en dash, single ones by commas",
            SessionStepGroups.DoneLetters(steps7) == "a–b, d", SessionStepGroups.DoneLetters(steps7));
        Check("m5/grouped: none done reads empty; three in a row 'a–c'",
            SessionStepGroups.DoneLetters(new SessionTask(G(9431), "x", null, [b, d])) == string.Empty
            && SessionStepGroups.DoneLetters(new SessionTask(G(9432), "y", null, [a, a with { Id = G(9433) }, q4c])) == "a–c");
        IReadOnlySet<Guid> skipped = SessionStepGroups.Skipped(steps7, [G(9406)]);
        Check("m5/grouped: open steps before a focused or done one are 'skipped' (c, e before focused f)",
            skipped.SetEquals([G(9403), G(9405)]), string.Join(",", skipped));
        Check("m5/grouped: upcoming = open, not focused, not skipped (g after f)",
            SessionStepGroups.Upcoming(steps7, [G(9406)]).Select(s => s.Id).SequenceEqual([G(9407)]));
        Check("m5/grouped: nothing focused or done: nothing skipped, all upcoming",
            SessionStepGroups.Skipped(new SessionTask(G(9434), "z", null, [b, d, e]), []).Count == 0
            && SessionStepGroups.Upcoming(new SessionTask(G(9434), "z", null, [b, d, e]), []).Count == 3);

        // The swap's order rule: the newcomer takes the swapped place's number.
        SessionTask q4t1 = new(G(9441), "t1", null, []);
        SessionTask q4t2 = new(G(9442), "t2", null, []);
        SessionTask q4t3 = new(G(9443), "t3", null, []);
        SessionTask incoming = new(G(9444), "new", null, []);
        SessionChecklist three = new SessionChecklist(null, false, [q4t1, q4t2, q4t3]).Started(now) with { ActionCap = 3 };
        SessionSlot middle = SessionActions.Slots(three)[1];
        Guid? follower = SessionActions.FollowerOf(three, middle);
        (SessionChecklist swapped, Guid? leaving) = SessionActions.SwapOut(three, middle);
        SessionChecklist q4added = swapped.AddTask(incoming);
        SessionChecklist placed = SessionActions.PlacedBefore(q4added, incoming.Id, follower);
        Check("m5/swap: swapping place 2 out, the newcomer becomes 2",
            leaving == G(9442) && follower == G(9443) && SessionActions.Slots(placed).Single(s => s.TaskId == incoming.Id).Number == 2
            && placed.Tasks.Select(t => t.Id).SequenceEqual([G(9441), G(9444), G(9443)]));
        SessionSlot last = SessionActions.Slots(three)[2];
        Check("m5/swap: the last place has no follower; the newcomer stays last (its number)",
            SessionActions.FollowerOf(three, last) is null && SessionActions.PlacedBefore(q4added, incoming.Id, null).Tasks[^1].Id == incoming.Id);
        SessionTask labelled = incoming with { CategoryId = G(9450) };
        SessionChecklist withLabel = swapped.AddTask(labelled);
        Check("m5/swap: placing keeps the newcomer's label (a drag would take its neighbour's)",
            SessionActions.PlacedBefore(withLabel, labelled.Id, G(9443)).Tasks.Single(t => t.Id == labelled.Id).CategoryId == G(9450));
        Check("m5/swap: placing changes nothing else (focus, cap, start)",
            SessionActions.PlacedBefore(q4added, incoming.Id, follower) is { ActionCap: 3 } p && p.SessionStart == q4added.SessionStart && p.DroppedOpen == q4added.DroppedOpen);
        Check("m5/swap: a task swapped out counts as taken off open (ADR 25: never 'all done' by swapping)",
            swapped.DroppedOpen == three.DroppedOpen + 1 && !swapped.AllDone);
    }
}
