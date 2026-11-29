using Avalonia.Threading;

namespace AccountabiliBuddy.App.Services;

/// <summary>
/// Raises <see cref="DayTurned"/> on the UI thread when the local date changes (owner 2026-11-29: the page dates turn over at midnight,
/// not on the next task change). It wakes just after midnight, and at least every 15 minutes, so a clock or time zone change or a PC that
/// slept through midnight is caught soon after. Use from the UI thread.
/// </summary>
public sealed class DayTurnWatch
{
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(15);

    // Wakes a moment after midnight, so the new day has surely begun.
    private static readonly TimeSpan PastMidnight = TimeSpan.FromSeconds(1);

    private readonly TimeProvider _time;
    private readonly DispatcherTimer _timer;
    private DateOnly _day;

    public DayTurnWatch(TimeProvider time)
    {
        _time = time;
        _timer = new DispatcherTimer(DispatcherPriority.Background);
        _timer.Tick += (_, _) => Check();
    }

    /// <summary>The new local date, raised once per change.</summary>
    public event EventHandler<DateOnly>? DayTurned;

    public void Start()
    {
        _day = Today(out _);
        Arm();
    }

    private void Check()
    {
        DateOnly today = Today(out _);
        if (today != _day)
        {
            _day = today;
            DayTurned?.Invoke(this, today);
        }

        Arm();
    }

    private void Arm()
    {
        _timer.Stop();
        Today(out DateTime now);
        TimeSpan untilMidnight = now.Date.AddDays(1) - now + PastMidnight;
        _timer.Interval = untilMidnight < LongestWait ? untilMidnight : LongestWait;
        _timer.Start();
    }

    private DateOnly Today(out DateTime now)
    {
        now = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _time.LocalTimeZone).DateTime;
        return DateOnly.FromDateTime(now);
    }
}
