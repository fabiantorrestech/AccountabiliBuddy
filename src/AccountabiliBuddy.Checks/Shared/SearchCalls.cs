using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Tasks;

namespace AccountabiliBuddy.Checks.Shared;

/// <summary>
/// The checks were written against TaskSearch.MatchingTaskIds(tasks, query, labels, labelShown, tagShown). Since the search filters
/// (Tasks redesign item 7) it takes filters and a context; with the default filters (look in everything, every bin, any time) the call
/// means what it meant before, so the checks go through here unchanged.
/// </summary>
internal static class SearchCalls
{
    public static HashSet<Guid>? MatchingTaskIds(
        IEnumerable<TaskItem> tasks, string query, IReadOnlyList<TaskLabel>? labels = null, Func<TaskLabel, bool>? labelShown = null, Func<string, bool>? tagShown = null)
    {
        var context = new TaskSearchContext(labels ?? [], null, labelShown, tagShown, DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc, DayOfWeek.Monday);
        return TaskSearch.MatchingTaskIds(tasks, query, TaskSearchFilters.Default, context);
    }
}
