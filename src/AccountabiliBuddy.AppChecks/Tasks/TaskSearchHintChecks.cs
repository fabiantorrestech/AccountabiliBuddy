using AccountabiliBuddy.App.ViewModels;
using AccountabiliBuddy.AppChecks.Archive;
using AccountabiliBuddy.AppChecks.Calendar;
using AccountabiliBuddy.AppChecks.Goals;
using AccountabiliBuddy.AppChecks.Labels;
using AccountabiliBuddy.AppChecks.Lunch;
using AccountabiliBuddy.AppChecks.Settings;
using AccountabiliBuddy.AppChecks.Shared;
using AccountabiliBuddy.AppChecks.Shell;
using AccountabiliBuddy.AppChecks.Sync;
using AccountabiliBuddy.AppChecks.Tasks;
using AccountabiliBuddy.AppChecks.TodayPage;
using AccountabiliBuddy.Core.Tasks;
using Material.Icons;
using System.Reflection;
using System.Text.Json.Nodes;

namespace AccountabiliBuddy.AppChecks.Tasks;

/// <summary>
/// PT1 (PC): the Tasks search box says "Search · @label #tag" (the Core hint), the search the Shelf and the search results run is
/// the Core rule with the labels, and the view editor's icon names (written for the phone's parity check, area "pt1", view-icons).
/// </summary>
internal static class TaskSearchHintChecks
{
    private static readonly string App = RepoPaths.Root + "/src/AccountabiliBuddy.App/";

    public static void Run(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);
        string Read(string relative) => File.ReadAllText(App + relative).Replace("\r\n", "\n");

        string tasksView = Read("Views/TasksView.axaml");
        Check("pt1/pc: the Tasks search box hint is the Core hint", tasksView.Contains($"PlaceholderText=\"{TaskSearch.Hint}\" KeyDown=\"OnSearchKeyDown\"", StringComparison.Ordinal), TaskSearch.Hint);
        Check("pt1/pc: the old bare 'Search' hint is gone from the Shelf box", !tasksView.Contains("PlaceholderText=\"Search\" KeyDown=\"OnSearchKeyDown\"", StringComparison.Ordinal));
        Check("pt1/pc: the hint is 'Search · @label #tag'", TaskSearch.Hint == "Search \u00B7 @label #tag");
        Check("pt1/pc: the search results run the Core rule with the labels",
            Read("Services/Tasks/TaskViewService.cs").Contains("TaskSearch.Find(_store.Lists.Tasks.Select(item => item.Task), query, _store.Lists.Labels.Select(item => item.Label).ToList(), _store.LabelShown, _store.TagShown)", StringComparison.Ordinal));
        Check("pt1/pc: the Shelf's view filter passes the labels to the Core search",
            File.ReadAllText(RepoPaths.Root + "/src/AccountabiliBuddy.Core/Tasks/TaskViewRules.cs").Contains("TaskSearch.MatchingTaskIds(inScope, context.Search, context.SearchFilters ?? TaskSearchFilters.Default, context.SearchContext)", StringComparison.Ordinal));

        // The editor's icon names, as the phone's picker must offer them; the bookmark for none or an unknown name.
        MethodInfo? viewIcon = typeof(ShelfViewModel).GetMethod("ViewIcon", BindingFlags.Static | BindingFlags.NonPublic);
        MaterialIconKind Icon(string? name) => (MaterialIconKind)viewIcon!.Invoke(null, [name])!;
        Check("pt1/pc: ViewIcon found", viewIcon is not null);
        Check("pt1/pc: no icon and an unknown icon are the bookmark", Icon(null) == MaterialIconKind.BookmarkOutline && Icon("no-such-icon") == MaterialIconKind.BookmarkOutline);
        Check("pt1/pc: every editor icon draws as its own kind", ViewEditorViewModel.IconNames.Count == 10
            && ViewEditorViewModel.IconNames.Skip(1).All(name => Icon(name) != MaterialIconKind.BookmarkOutline));

        string folder = Path.Combine(DataDirGuard.Directory, "fixtures", "pt1");
        Directory.CreateDirectory(folder);
        var cases = new JsonArray
        {
            new JsonObject
            {
                ["name"] = "the view editor's icon names, in its order",
                ["input"] = new JsonObject { ["names"] = new JsonArray(ViewEditorViewModel.IconNames.Select(name => (JsonNode)name).ToArray()) },
                ["expected"] = true,
            },
        };
        var file = new JsonObject
        {
            ["area"] = "pt1", ["name"] = "view-icons", ["source"] = "AccountabiliBuddy.App.ViewModels.ViewEditorViewModel.IconNames", ["cases"] = cases,
        };
        File.WriteAllText(Path.Combine(folder, "view-icons.json"), file.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Check("pt1/pc: view-icons fixture written", File.Exists(Path.Combine(folder, "view-icons.json")));
    }
}
