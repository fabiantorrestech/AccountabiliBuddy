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
/// Title help.
/// </summary>
internal static class TaskTitleHelpChecks
{
    public static void Run()
    {
        TitleHelp();
    }

    // Recovered checks, from "title help".
    private static void TitleHelp()
    {
        var tlabels = xLabels.Select(i => i.Label).ToList();
        string longTitle = "Write the quarterly report for the finance team (include the Q3 numbers and the forecast)";
        var sp = TaskTitleSplitter.Split(longTitle);
        Check("title: 60 characters or fewer never split", TaskTitleSplitter.Split(new string('a', 40) + " (" + new string('b', 18)) is null && TaskTitleSplitter.Split("short title (with brackets)") is null);
        Check("title/split: a bracket clause after about 25 characters splits there; the brackets go",
            sp is { Head: "Write the quarterly report for the finance team", Tail: "include the Q3 numbers and the forecast" } && sp.At == 47);
        var dash = TaskTitleSplitter.Split("Prepare the board slides for Monday. Then send them - to everyone on the list and the assistants");
        Check("title/split: breaks have a priority (a dash clause beats a later or earlier sentence end)", dash is { Head: "Prepare the board slides for Monday. Then send them", Tail: "to everyone on the list and the assistants" });
        var because = TaskTitleSplitter.Split("Reschedule the client review meeting because the client moved the date up to Thursday");
        Check("title/split: a linking phrase when there is nothing stronger", because is { Head: "Reschedule the client review meeting", Tail: "because the client moved the date up to Thursday" });
        Check("title/split: no break in the window, no suggestion", TaskTitleSplitter.Split("Aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa") is null);
        var x_moved = TaskTitleSplitter.Moved(because!.Head + " " + because.Tail, because, -1);
        var movedBack = TaskTitleSplitter.Moved(because.Head + " " + because.Tail, x_moved, 1);
        Check("title/split: the break moves a word left and right (Alt+arrows); at the ends it stays", x_moved.At < because.At && movedBack.At == because.At
            && TaskTitleSplitter.Moved("a b", new TaskTitleSplit("a", "b", 1), -1).At == 1);

        Check("title/marker: Name - , Name: , [Name], (Name), {Name}, <Name>, ⌜Name⌟",
            new[] { "Acme - fix the door", "Acme: fix the door", "[Acme] fix the door", "(Acme) fix the door", "{Acme} fix the door", "<Acme> fix the door", "⌜Acme⌟ fix the door" }
                .All(t => TaskProjectMarkers.Find(t, tlabels) is { Raw: "Acme", Tag: "Acme", LabelId: null, Rest: "fix the door" }));
        Check("title/marker: a known label is matched first (no tag), a number after the name gives the tag", TaskProjectMarkers.Find("work: fix the door", tlabels) is { LabelId: var lab, Tag: null } && lab == xLabWork
            && TaskProjectMarkers.Find("Acme 123 - fix", tlabels) is { Raw: "Acme 123", Tag: "123", LabelId: null } && TaskProjectMarkers.Find("Work 7 - fix", tlabels) is { LabelId: var lab2, Tag: "7" } && lab2 == xLabWork);
        Check("title/marker: a plain title has none; so does a marker with nothing after it", TaskProjectMarkers.Find("Fix the printer", tlabels) is null && TaskProjectMarkers.Find("Acme -", tlabels) is null);
        var custom = new List<ProjectMarkerPattern> { new("⟦", "⟧"), new(string.Empty, "›") };
        Check("title/marker: markers the user taught work too", TaskProjectMarkers.Find("⟦Zed⟧ do it", tlabels, custom) is { Raw: "Zed", Rest: "do it" } && TaskProjectMarkers.Find("Zed › do it", tlabels, custom) is { Raw: "Zed", Rest: "do it" }
            && TaskProjectMarkers.Find("⟦Zed⟧ do it", tlabels) is null);
        Check("title/help: the counter from 50, over the soft limit above 60, never blocks; keep as typed stops suggestions",
            !TaskTitleHelp.Analyze(new string('x', 49), tlabels).ShowCounter && TaskTitleHelp.Analyze(new string('x', 50), tlabels).ShowCounter && !TaskTitleHelp.Analyze(new string('x', 60), tlabels).OverSoftLimit
            && TaskTitleHelp.Analyze(longTitle, tlabels) is { OverSoftLimit: true, Split: not null } && TaskTitleHelp.Analyze("Acme - " + longTitle, tlabels, keepAsTyped: true) is { Marker: null, Split: null, OverSoftLimit: true });
        var typed = TaskTitleHelp.Parse("Buy milk @work #home #Home #x @nobody", tlabels);
        Check("title/parse: @label (known) and #tag leave the title; an unknown @word stays", typed.Title == "Buy milk @nobody" && typed.LabelId == xLabWork && typed.Tags.SequenceEqual(["home", "x"]));
        DateTimeOffset At(int d) => now.AddDays(-d);
        var learned = TaskMarkerLearner.Candidates([("⟦Alpha⟧ one", At(1)), ("⟦Beta⟧ two", At(5)), ("⟦Gamma⟧ three", At(10)), ("⟦Delta⟧ four", At(40)), ("Zed › one", At(1)), ("Zed › two", At(2))], [], now);
        Check("title/learn: 3 titles in 30 days with the same style are offered once; fewer, older and built-in ones are not",
            learned.Count == 1 && learned[0].Pattern == new ProjectMarkerPattern("⟦", "⟧") && learned[0].Count == 3
            && TaskMarkerLearner.Candidates([("[Alpha] one", At(1)), ("[Beta] two", At(1)), ("[Gamma] three", At(1)), ("Acme - x", At(1)), ("Beta - y", At(1)), ("Gamma - z", At(1))], [], now).Count == 0);
        Check("title/learn: a style the user already has is not offered again; a suffix style is learned too",
            TaskMarkerLearner.Candidates([("⟦Alpha⟧ one", At(1)), ("⟦Beta⟧ two", At(2)), ("⟦Gamma⟧ three", At(3))], [new ProjectMarkerPattern("⟦", "⟧")], now).Count == 0
            && TaskMarkerLearner.Candidates([("Zed › one", At(1)), ("Amy › two", At(2)), ("Bob › three", At(3))], [], now) is [{ Pattern: { Open: "", Close: "›" } }]);
    }
}
