using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Checks.Shared;

namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>Builders for the goals checks: a fixed UTC−5 zone, today = Wed 11/11/2026, fixed ids.</summary>
internal static class GoalsWorld
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("fixture-0500", TimeSpan.FromHours(-5), "fixture-0500", "fixture-0500");
    public const int ZoneOffsetMinutes = -300;
    public static readonly DateOnly Today = new(2026, 11, 11);
    public static readonly DateTimeOffset Now = At(Today, 18, 0);

    private static int _next = 1000;

    public static Guid Id(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    public static Guid NextId() => Id(++_next);

    public static DateOnly D(int month, int day, int year = 2026) => new(year, month, day);

    public static DateTimeOffset At(DateOnly day, int hour, int minute = 0) => new(day.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.FromHours(-5));

    public static SessionTask Task(string title, string? label = null, params string[] tags)
    {
        return new SessionTask(NextId(), title, null, [],
            CategoryId: label is null ? null : TaskLabel.IdFor(label), Category: label, Labels: tags.Length > 0 ? tags : null);
    }

    public static SyncSession S(DateOnly day, int h1, int m1, int h2, int m2, IReadOnlyList<SessionTask>? tasks = null, string? profile = "Work", bool added = false, int? off = null)
    {
        return new SyncSession(At(day, h1, m1), At(day, h2, m2), added ? null : profile, added, tasks, off);
    }

    public static GoalSourceRule Rule(GoalSourceType type, string? label = null, string? tag = null, double? threshold = null, Guid? calendar = null, bool automatic = true)
    {
        return new GoalSourceRule(NextId(), type, LabelId: label is null ? null : TaskLabel.IdFor(label), Tag: tag,
            CalendarCategoryId: calendar, ThresholdMinutes: threshold, Automatic: automatic);
    }

    public static Goal G(GoalKind kind, GoalTarget target, IReadOnlyList<GoalSourceRule> sources, DateOnly created, bool builtIn = false, IReadOnlyList<GoalPauseStretch>? pauses = null, int id = 500, string name = "Goal")
    {
        return new Goal(Id(id), Id(1), name, "school", "#2E7D6B", kind, target, sources, At(created, 8), 1, At(created, 8),
            BuiltIn: builtIn, Pauses: pauses);
    }

    public static GoalEntry E(Goal goal, DateOnly day, double value, GoalEntrySource source = GoalEntrySource.Hand, TimeOnly? time = null, DateTimeOffset? edited = null)
    {
        return new GoalEntry(NextId(), goal.Id, day, time, value, source, edited ?? At(day, 21), 0);
    }

    public static IReadOnlyList<SessionTask> Spanish() => [Task("Read a chapter", "Spanish", "verbs")];

    public static GoalSourceData Data(IReadOnlyList<IReadOnlyList<SyncSession>> devices, IReadOnlyList<GoalEntry>? entries = null, bool tags = true,
        IReadOnlyDictionary<Guid, IReadOnlyList<LocalWindow>>? calendar = null, DateTimeOffset? now = null)
    {
        List<GoalFocusSession> focus = devices.SelectMany(device => GoalFocusAttribution.FromSynced(device, now ?? Now, Zone)).ToList();
        return new GoalSourceData(focus, entries ?? [], Zone, calendar, tags);
    }

    public static IEnumerable<DateOnly> Range(DateOnly from, DateOnly to)
    {
        for (DateOnly day = from; day <= to; day = day.AddDays(1))
        {
            yield return day;
        }
    }

    /// <summary>Where the goal checks report (the checks were written against a Check(name, ok, detail?) with an optional null detail).</summary>
    public static void Report(string name, bool ok, string? detail = null) => CheckLog.Check(name, ok, detail ?? string.Empty);
}
