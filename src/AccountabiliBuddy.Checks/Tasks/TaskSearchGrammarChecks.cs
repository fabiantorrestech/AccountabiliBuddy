using System.Globalization;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Tasks;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>PT1 Core checks: the search grammar (words, "@label", "#tag", a number) through Core TaskSearch; the parity file is TaskSearchGrammarCases.</summary>
internal static class TaskSearchGrammarChecks
{
    public static void Run(Action<string, bool, string> report)
    {
        DateTimeOffset at = DateTimeOffset.Parse("2026-11-10T13:00:00+00:00", CultureInfo.InvariantCulture);
        Guid Id(int n) => Guid.Parse($"90909090-0000-0000-0000-{n:D12}");
        TaskItem P(int n, string title, int number) => new TaskItem(Id(n), title, TaskBin.Next, n, at, at, at) with { Number = new TaskNumber(number) };
        var deep = new TaskLabel(TaskLabel.IdFor("Deep work"), "Deep work", "#14998C", 1, at);
        var ept = new TaskLabel(TaskLabel.IdFor("ePT"), "ePT", "#2F6BEA", 2, at);
        var labels = new List<TaskLabel> { deep, ept };
        var tasks = new List<TaskItem>
        {
            P(1, "Write release notes", 142) with { LabelId = ept.Id, Tags = ["launch"], Steps = [new TaskStep(Id(101), "Draft the notes")] },
            P(2, "Plan the quarter", 143) with { LabelId = deep.Id, Tags = ["launch", "home"], Note = "release plan" },
            P(3, "Nothing special", 144),
        };

        void check(string name, bool ok, string detail = "") => report(name, ok, detail);
        HashSet<Guid>? Ids(string query) => SearchCalls.MatchingTaskIds(tasks, query, labels);
        bool Is(string query, params int[] numbers)
        {
            HashSet<Guid>? found = Ids(query);
            return found is not null && found.SetEquals(numbers.Select(Id));
        }

        check("pt1 search: hint text", TaskSearch.Hint == "Search · @label #tag", TaskSearch.Hint);
        check("pt1 search: a word finds title, note, step", Is("release", 1, 2) && Is("draft", 1));
        check("pt1 search: @label prefix, no case", Is("@EP", 1) && Is("@de", 2));
        check("pt1 search: label with a space is typed with an underscore", Is("@deep_work", 2) && Is("@deep_w", 2) && Is("@Deep_Work", 2));
        check("pt1 search: a space after @deep makes a word, which must be found too", Is("@deep work"));
        check("pt1 search: unknown label finds nothing", Is("@nobody") && Is("@"+"deepest"));
        check("pt1 search: #tag prefix", Is("#lau", 1, 2) && Is("#home", 2));
        check("pt1 search: @ + # + text AND together", Is("@ept #launch notes", 1) && Is("@ept #home") && Is("@deep #launch release", 2));
        check("pt1 search: two labels AND (a task has one label)", Is("@ept @deep"));
        check("pt1 search: an ID wins over words", Is("142", 1) && Is("144", 3));
        check("pt1 search: lone marks narrow nothing", Ids("@") is null && Ids(" # @ ") is null && Ids("  ") is null);
        check("pt1 search: HasCriteria", TaskSearch.HasCriteria("@a") && TaskSearch.HasCriteria("12") && !TaskSearch.HasCriteria("@") && !TaskSearch.HasCriteria(" "));

        IReadOnlyList<TaskSearchHit> hits = TaskSearch.Find(tasks, "@ept", labels);
        check("pt1 search: a label-only query gives a Label hit per task", hits.Count == 1 && hits[0].Match == TaskSearchMatch.Label && hits[0].Task.Id == Id(1));
        hits = TaskSearch.Find(tasks, "#home", labels);
        check("pt1 search: a tag-only query gives a Tag hit", hits.Count == 1 && hits[0].Match == TaskSearchMatch.Tag);
        hits = TaskSearch.Find(tasks, "notes", labels);
        check("pt1 search: text gives the task and the step", hits.Select(hit => hit.Match).SequenceEqual([TaskSearchMatch.Title, TaskSearchMatch.Step]));
        hits = TaskSearch.Find(tasks, "@ept release draft", labels);
        check("pt1 search: words spread over title and a step still find the task (Text)", hits.Count == 1 && hits[0].Match == TaskSearchMatch.Text, string.Join(",", hits.Select(hit => hit.Match)));
        check("pt1 search: Find without labels finds nothing for an @label", TaskSearch.Find(tasks, "@ept").Count == 0);

        // Review fixes: ID words fall back to text, ASCII digits only, one folding, other scripts.
        TaskItem Q(int n, string title) => new TaskItem(Id(n), title, TaskBin.Next, n, at, at, at);
        var hindi = new TaskLabel(TaskLabel.IdFor("\u0939\u093F\u0902\u0926\u0940"), "\u0939\u093F\u0902\u0926\u0940", "#14998C", 3, at);
        var more = new List<TaskItem>(tasks)
        {
            Q(10, "10am standup"), Q(11, "1st draft"), Q(12, "\u039F\u0394\u039F\u03A3 road"), Q(13, "\u0130stanbul"), Q(14, "digits \u0661\u0662\u0663"),
            Q(15, "Gr\u00F6\u00DFe") with { Tags = ["gr\u00F6\u00DFe"] }, Q(16, "Hindi") with { LabelId = hindi.Id },
        };
        var moreLabels = new List<TaskLabel>(labels) { hindi };
        HashSet<Guid>? In(string query) => SearchCalls.MatchingTaskIds(more, query, moreLabels);
        bool Has(string query, params int[] numbers) => In(query) is { } found && found.SetEquals(numbers.Select(Id));
        check("pt1 fix: 10am is a word when no task has number 10", Has("10am", 10) && TaskSearch.Find(more, "10am", moreLabels).Count == 1);
        check("pt1 fix: 1st is a word", Has("1st", 11));
        check("pt1 fix: 142 still goes by number, and a number with a real step too", Has("142", 1) && Has("142a", 1));
        check("pt1 fix: a number whose step doesn't exist falls to text", Has("142z") && Has("143x"));
        check("pt1 fix: go to task stays number-only", TaskSearch.FindByNumber(more, "10am").Count == 0 && TaskSearch.FindByNumber(more, "142").Count == 1);
        check("pt1 fix: Arabic-Indic digits are text, not an ID", !TaskSearch.IsId("\u0661\u0662\u0663") && Has("\u0661\u0662\u0663", 14));
        check("pt1 fix: a label in another script", Has("@\u0939\u093F\u0902", 16) && Has("@\u0939\u093F", 16));
        check("pt1 fix: a tag with sharp s and umlaut", Has("#gr\u00F6\u00DFe", 15) && Has("#GR\u00D6\u00DFE", 15));
        check("pt1 fix: dotted capital I stays itself, plain i misses it", Has("\u0130stanbul", 13) && Has("istanbul"));
        check("pt1 fix: final sigma: capitals fold to small sigma, never to the final form",
            Has("\u039F\u0394\u039F\u03A3", 12) && Has("\u03BF\u03B4\u03BF\u03C3", 12) && Has("\u03BF\u03B4\u03BF\u03C2"));
        check("pt1 fix: Fold is per character", TaskSearch.Fold("\u039F\u0394\u039F\u03A3 \u0130 AB") == "\u03BF\u03B4\u03BF\u03C3 \u0130 ab");

        // The view filter rule goes through the same search.
        var context = new TaskViewContext(at, TimeZoneInfo.Utc, labels, "@deep", null, false);
        TaskViewResult result = TaskViewRules.Apply(tasks, TaskViewConfig.Everything, context);
        check("pt1 search: TaskViewRules.Apply filters by @label", result.Count == 1);
        check("pt1 search: TaskViewRules.Apply with a lone @ shows all", TaskViewRules.Apply(tasks, TaskViewConfig.Everything, context with { Search = "@" }).Count == 3);
    }
}
