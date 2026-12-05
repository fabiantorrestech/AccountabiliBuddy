using AccountabiliBuddy.Core.Engine;
using Avalonia.Threading;

namespace AccountabiliBuddy.App.Services;

/// <summary>
/// Anchors the <see cref="TrustedClock"/> to network time (ADR 70): asks the time servers through <see cref="CalendarNetwork"/> at
/// start, every 6 hours and when the PC wakes, and takes their time as the truth when it differs from the trusted time by more than
/// the clock's jump tolerance. With no answer, the trusted clock works as before. Use from the UI thread only.
/// </summary>
public sealed class NetworkTimeService : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    private readonly TrustedClock _clock;
    private readonly CalendarNetwork _network;
    private readonly DispatcherTimer _timer;
    private bool _asking;

    public NetworkTimeService(TrustedClock clock, CalendarNetwork network)
    {
        _clock = clock;
        _network = network;
        _timer = new DispatcherTimer { Interval = Interval };
        _timer.Tick += (_, _) => _ = CheckAsync();
    }

    /// <summary>The last answer: network time minus the trusted time when it was asked; null before any answer.</summary>
    public TimeSpan? LastOffset { get; private set; }

    /// <summary>When a server last answered; null before any answer.</summary>
    public DateTimeOffset? LastAnsweredAt { get; private set; }

    public void Start()
    {
        _timer.Start();
        _ = CheckAsync();
    }

    /// <summary>Asks now (start, the 6-hour timer, waking from sleep); a check already running is not doubled.</summary>
    public async Task CheckAsync()
    {
        if (_asking)
        {
            return;
        }

        _asking = true;
        try
        {
            TimeSpan? offset = await _network.QueryNetworkTimeOffsetAsync(_clock.GetUtcNow, CancellationToken.None);
            Take(offset);
        }
        finally
        {
            _asking = false;
        }
    }

    /// <summary>
    /// Asks once and waits at most <paramref name="limit"/> for the answer: at launch, before a saved session is judged for the time
    /// the PC was off, so a Windows clock moved forward before a restart can't close it. With no answer in time (offline), the
    /// trusted clock stays as it is.
    /// </summary>
    public void CheckBlocking(TimeSpan limit)
    {
        TimeSpan? offset;
        using var cancel = new CancellationTokenSource(limit);
        try
        {
            offset = Task.Run(() => _network.QueryNetworkTimeOffsetAsync(_clock.GetUtcNow, cancel.Token)).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            // Any failure (cancelled, offline, a bad answer at the moment of cancelling) leaves the trusted clock as it is; this runs at
            // launch, so nothing may escape.
            return;
        }

        Take(offset);
    }

    private void Take(TimeSpan? offset)
    {
        if (offset is TimeSpan found)
        {
            LastOffset = found;
            LastAnsweredAt = _clock.GetUtcNow() + found;
            _clock.CorrectTo(_clock.GetUtcNow() + found);
        }
    }

    public void Dispose() => _timer.Stop();
}
