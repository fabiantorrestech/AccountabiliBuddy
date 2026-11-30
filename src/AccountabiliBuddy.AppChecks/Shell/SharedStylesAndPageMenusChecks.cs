using System.Reflection;
using System.Text.Json;
using AccountabiliBuddy.App.Services;
using AccountabiliBuddy.App.Services.Tasks;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Engine;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using AccountabiliBuddy.AppChecks.Shared;
using G = AccountabiliBuddy.Core.Goals;
using GS = AccountabiliBuddy.App.Services.Goals;
using static AccountabiliBuddy.Checks.Shared.CheckLog;

namespace AccountabiliBuddy.AppChecks.Shell;

/// <summary>Round 2 R1b: shared styles, page Options menus, row menus without shortcut letters (plan R1.3-R1.5, 3b.10).</summary>
internal static class SharedStylesAndPageMenusChecks
{
    public static async Task RunAsync()
    {
        AppServicesWorld w = AppServicesWorld.Create();
        string appDir = RepoPaths.Root + "/src/AccountabiliBuddy.App";
        var axaml = Directory.GetFiles(appDir, "*.axaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) && !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .ToList();
        System.Xml.Linq.XNamespace avalonia = "https://github.com/avaloniaui";
        var styles = new List<(string File, string Selector, Dictionary<string, string> Setters)>();
        var hoverOnlyOutsideHost = new List<string>();
        foreach (string path in axaml)
        {
            var doc = System.Xml.Linq.XDocument.Load(path);
            foreach (var style in doc.Descendants(avalonia + "Style"))
            {
                string? selector = (string?)style.Attribute("Selector");
                if (selector is null)
                {
                    continue;
                }

                var setters = style.Elements(avalonia + "Setter")
                    .Where(setter => setter.Attribute("Property") is not null && setter.Attribute("Value") is not null)
                    .GroupBy(setter => (string)setter.Attribute("Property")!)
                    .ToDictionary(group => group.Key, group => (string)group.Last().Attribute("Value")!);
                styles.Add((Path.GetFileName(path), selector.Trim(), setters));
            }

            // Every element marked abHoverOnly sits inside an abHoverHost of the same view (so its hover / focus rules apply).
            foreach (var element in doc.Descendants())
            {
                string classes = (string?)element.Attribute("Classes") ?? string.Empty;
                if (!classes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("abHoverOnly"))
                {
                    continue;
                }

                bool hosted = element.Ancestors().Any(ancestor => ((string?)ancestor.Attribute("Classes") ?? string.Empty)
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("abHoverHost"));
                if (!hosted)
                {
                    hoverOnlyOutsideHost.Add(Path.GetFileName(path) + ": " + element.Name.LocalName);
                }
            }
        }

        // A hover-only rule: ":pointerover" on a host, revealing a hover-only control inside it (Opacity / IsVisible / IsHitTestVisible).
        static bool Reveals(Dictionary<string, string> setters) =>
            setters.Keys.Any(property => property is "Opacity" or "IsVisible" or "IsHitTestVisible");
        var hoverRules = styles
            .Where(style => style.Selector.Contains(":pointerover ", StringComparison.Ordinal)
                && (style.Selector.Contains(".abHoverOnly", StringComparison.Ordinal) || style.Selector.Contains(".onHover", StringComparison.Ordinal))
                && Reveals(style.Setters))
            .ToList();
        var missingTwins = hoverRules
            .Where(rule => !styles.Any(other => other.File == rule.File
                && other.Selector == rule.Selector.Replace(":pointerover ", ":focus-within ", StringComparison.Ordinal)
                && rule.Setters.All(setter => other.Setters.TryGetValue(setter.Key, out string? value) && value == setter.Value)))
            .Select(rule => rule.File + ": " + rule.Selector)
            .ToList();
        Check($"r1b/styles: every hover-only rule ({hoverRules.Count} found) has a :focus-within twin that shows the same thing",
            hoverRules.Count >= 2 && missingTwins.Count == 0, string.Join("; ", missingTwins));
        Check("r1b/styles: the shared hover-only rule is in AbStyles (abHoverHost / abHoverOnly)",
            hoverRules.Any(rule => rule.File == "AbStyles.axaml" && rule.Selector.Contains(".abHoverOnly", StringComparison.Ordinal)));
        Check("r1b/styles: every abHoverOnly control sits inside an abHoverHost", hoverOnlyOutsideHost.Count == 0, string.Join("; ", hoverOnlyOutsideHost));

        // New tokens: in all three themes, light and dark.
        string[] newTokens = ["Ab.SectionBlock", "Ab.RowHover", "Ab.AmberInk", "Ab.AmberFill", "Ab.AmberLine", "Ab.DragCancel", "Ab.DragCancelFill"];
        var missingTokens = new List<string>();
        foreach (string theme in new[] { "Instrument", "NightDesk", "Paper" })
        {
            var doc = System.Xml.Linq.XDocument.Load(Path.Combine(appDir, "Themes", theme + ".axaml"));
            System.Xml.Linq.XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            foreach (var mode in doc.Descendants(avalonia + "ResourceDictionary").Where(dict => (string?)dict.Attribute(x + "Key") is "Light" or "Dark"))
            {
                var keys = mode.Elements().Select(element => (string?)element.Attribute(x + "Key")).ToHashSet();
                foreach (string token in newTokens)
                {
                    if (!keys.Contains(token) || !keys.Contains(token + "Color"))
                    {
                        missingTokens.Add($"{theme}/{(string?)mode.Attribute(x + "Key")}: {token}");
                    }
                }
            }
        }

        Check("r1b/tokens: the round 2 tokens (section block, row hover, amber pill, drag cancel) are in all three themes, light and dark",
            missingTokens.Count == 0, string.Join("; ", missingTokens));

        // No shortcut letters in menus: an entry has a value (shown) and a shortcut (never shown); the menu builder never reads the shortcut.
        var entryType = typeof(AccountabiliBuddy.App.ViewModels.TaskMenuEntry);
        Check("r1b/menus: TaskMenuEntry has no Hint (keys and values are split into Shortcut and Value)",
            entryType.GetProperty("Hint") is null && entryType.GetProperty("Shortcut") is not null && entryType.GetProperty("Value") is not null);
        string menusSource = string.Join("\n", File.ReadAllLines(Path.Combine(appDir, "Views", "TaskMenus.cs"))
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        Check("r1b/menus: the menu builder (Views/TaskMenus.cs) never draws an entry's Shortcut",
            !menusSource.Contains(".Shortcut", StringComparison.Ordinal) && menusSource.Contains("entry.Value", StringComparison.Ordinal));
        var keyLiteral = new System.Text.RegularExpressions.Regex("Value:\\s*\"(F\\d+|Del|H|Ctrl\\+[^\"]*|Shift\\+[^\"]*)\"");
        var keyValues = Directory.GetFiles(Path.Combine(appDir, "ViewModels"), "*.cs")
            .Where(path => keyLiteral.IsMatch(File.ReadAllText(path)))
            .Select(Path.GetFileName)
            .ToList();
        Check("r1b/menus: no menu entry in ViewModels gives a key as its shown value", keyValues.Count == 0, string.Join(", ", keyValues));
        string shortcutsSource = File.ReadAllText(Path.Combine(appDir, "Services", "TaskShortcuts.cs"));
        Check("r1b/menus: F2 / Del / H still run their entries, found by Shortcut", shortcutsSource.Contains("item.Id == id && item.Command is not null", StringComparison.Ordinal));

        // Options: each page's menu ends with its settings row, which opens the right Settings section.
        var opened = new List<AccountabiliBuddy.App.ViewModels.SettingsSection>();
        var noop = new CommunityToolkit.Mvvm.Input.RelayCommand(() => { });
        var tasksOptions = AccountabiliBuddy.App.ViewModels.PageOptionsMenus.Tasks(
            new AccountabiliBuddy.App.ViewModels.TasksOptionsState(
                false, noop, noop, [new AccountabiliBuddy.App.ViewModels.TaskMenuEntry("Your order", noop, IsChecked: true)], "Your order",
                AccountabiliBuddy.App.Services.Tasks.TaskLabelStyle.UnderTask, null, false, null,
                [new AccountabiliBuddy.App.ViewModels.TaskMenuEntry("Saved views", IsHeading: true)], "★ Default", false, noop, false, null, false, null),
            opened.Add);
        var todayOptions = AccountabiliBuddy.App.ViewModels.PageOptionsMenus.Today(true, noop, false, noop, opened.Add, _ => { });
        tasksOptions[^1].Command?.Execute(null);
        todayOptions[^1].Command?.Execute(null);
        Check("r1b/options: Tasks Options ends with 'Tasks settings ›' and opens Settings › Tasks",
            tasksOptions[^1] is { Header: "Tasks settings", OpensMore: true, IsSeparator: false } && opened.Count > 0 && opened[0] == AccountabiliBuddy.App.ViewModels.SettingsSection.Tasks);
        Check("r1b/options: Today Options ends with 'Today settings ›' and opens Settings › Today (R2 built it; Q290)",
            todayOptions[^1] is { Header: "Today settings", OpensMore: true, IsSeparator: false } && opened.Count > 1 && opened[1] == AccountabiliBuddy.App.ViewModels.SettingsSection.Today);
        Check("r1b/options: Tasks Options keeps Comfortable / Compact (moved from the header; \"Normal\" is \"Comfortable\" since 556a8582) with the current one ticked",
            tasksOptions.First(entry => entry.Header == "Rows").Segments is { } rowChoices
            && rowChoices.Any(entry => entry is { Header: "Comfortable", IsChecked: true }) && rowChoices.Any(entry => entry is { Header: "Compact", IsChecked: false }));
        string tasksView = File.ReadAllText(Path.Combine(appDir, "Views", "TasksView.axaml"));
        string todayView = File.ReadAllText(Path.Combine(appDir, "Views", "TodayView.axaml"));
        Check("r1b/header: Tasks and Today use the shared PageHeader; no gear (Cog) in their headers",
            tasksView.Contains("<controls:PageHeader", StringComparison.Ordinal) && todayView.Contains("<controls:PageHeader", StringComparison.Ordinal)
            && !File.ReadAllText(Path.Combine(appDir, "Controls", "PageHeader.axaml")).Contains("Cog", StringComparison.Ordinal));
        Check("r1b/icons: the sliders (tune) icon means Options only (ADR 32): the page header and the Stats Options button",
            axaml.Where(path => File.ReadAllText(path).Contains("Kind=\"Tune", StringComparison.Ordinal)).Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal).SequenceEqual(["PageHeader.axaml", "StatsView.axaml"]));
    }
}
