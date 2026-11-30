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
/// Task search by number and by words.
/// </summary>
internal static class TaskSearchChecks
{
    public static void Run()
    {
        Search();
    }

    // Recovered checks, from "search".
    private static void Search()
    {
        var sl = new List<TaskItem>
        {
            XT(1, "Draft the quarterly report", TaskBin.Sort, 1, 142, edit: t => t with { Steps = [new TaskStep(G(3001), "outline"), new TaskStep(G(3002), "write the draft"), new TaskStep(G(3003), "review")], Tags = ["finance"], Note = "ask Sam" }).Task,
            XT(2, "Buy milk", TaskBin.Sort, 2, 143, edit: t => t with { Tags = ["home"], FormerNumbers = [90] }).Task,
            XT(3, "Call the bank about 142", TaskBin.Next, 1, 144).Task,
            XT(4, "Temp numbered", TaskBin.Next, 2, 7, edit: t => t with { Number = new TaskNumber(7, Temporary: true) }).Task,
            XT(5, "gone", TaskBin.Next, 3, 145).Deleted(now).Task,
        };
        string S(string q) => string.Join(",", TaskSearch.Find(sl, q).Select(h => int.Parse(h.Task.Id.ToString("D")[^12..]) + (h.StepIndex is int i ? "." + TaskStepLetters.Of(i) : "")));
        Check("search/id: 142 finds the task with that number (and not the title that mentions 142)", S("142") == "1");
        Check("search/id: 142b finds its second step, 142a the first, 142d none, 142zz none", S("142b") == "1.b" && S("142a") == "1.a" && S("142d") == "" && S("142zz") == "");
        Check("search/id: a former temporary number still finds the task; a temporary one too", S("90") == "2" && S("7") == "4");
        Check("search/id: no task for an unused number; deleted tasks never match", S("999") == "" && S("145") == "");
        Check("search/id: the hit says what matched", TaskSearch.Find(sl, "142b")[0] is { Match: TaskSearchMatch.Id, Step.Title: "write the draft", StepIndex: 1 } && TaskSearch.Find(sl, "143")[0].Step is null);
        Check("search/text: title, step, note and tag words, any case, steps come back as steps", S("DRAFT") == "1,1.b" && S("outline") == "1.a" && S("sam") == "1" && S("#home") == "2" && S("finance") == "1");
        Check("search/text: a title that mentions a number is found by words", S("about 142") == "3" && S("bank") == "3");
        Check("search/text: blank or no match gives nothing; ids of a search feed a view", S("") == "" && S("zzz") == "" && SearchCalls.MatchingTaskIds(sl, "draft")!.Count == 1);
    }
}
