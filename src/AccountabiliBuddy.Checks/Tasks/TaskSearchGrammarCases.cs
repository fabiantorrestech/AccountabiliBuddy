using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// PT1 parity fixtures, area "pt1": the search grammar (words, "@label" prefix with "_" for a space, "#tag" prefix, a task number)
/// = Core TaskSearch.MatchingTaskIds over one world; the phone's TaskSearch.matchingIds must find the same tasks.
/// (view-icons, the other file of the area, is written by the AppChecks program: the PC editor's icon names.)
/// </summary>
internal static class TaskSearchGrammarCases
{
    private const string Area = "pt1";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private static JsonSerializerOptions O => SyncJson.Options;

    private static DateTimeOffset T(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);

    private static string S<TValue>(TValue value) => JsonSerializer.Serialize(value, O);

    private static JsonNode? N<TValue>(TValue value) => JsonNode.Parse(S(value));

    private static Guid Id(int n) => Guid.Parse($"90909090-0000-0000-0000-{n:D12}");

    private static TaskItem P(int n, string title, int? number = null)
    {
        DateTimeOffset at = T("2026-11-10T13:00:00+00:00");
        return new TaskItem(Id(n), title, TaskBin.Next, n, at, at, at) with { Number = number is null ? null : new TaskNumber(number.Value) };
    }

}
