using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Ports;
using AccountabiliBuddy.Core.Storage;
using Avalonia.Threading;
using Microsoft.Data.Sqlite;

namespace AccountabiliBuddy.App.Services;

/// <summary>
/// Plays the noise player's last file when chosen headphones connect (any time of day) and pauses it when they
/// disconnect, so it never carries on through the speakers. The watcher runs only while a switch is on. With "Say the headphones'
/// name first" on, it says "Noise on &lt;name&gt;" in them before the noise starts (item 40), only when the noise would really start.
/// </summary>
public sealed class HeadphoneAutoPlayService : IDisposable
{
    private const string DocumentKey = "headphones";
    // Windows moves sound to new headphones a moment after they appear.
    private static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(2);
    // Before saying the name: how often and how long to wait for Windows' sound to reach the headphones.
    private static readonly TimeSpan RouteStep = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan RouteWait = TimeSpan.FromSeconds(3);
    // The noise starts after this even if the name is still being said.
    private static readonly TimeSpan SpeechTimeout = TimeSpan.FromSeconds(4);
    private const string WiredKey = "wired";

    private readonly SqliteJsonDocumentStore _store;
    private readonly IHeadphoneWatcher _watcher;
    private readonly NoisePlayerService _noise;
    private readonly TimeProvider _time;
    private readonly ISpeechAnnouncer _speech;
    // A name being said, by device (Bluetooth id, or "wired"); their going cancels it. UI thread only.
    private readonly Dictionary<string, CancellationTokenSource> _announcing = new(StringComparer.OrdinalIgnoreCase);
    private bool _watching;

    public HeadphoneAutoPlayService(SqliteJsonDocumentStore store, IHeadphoneWatcher watcher, NoisePlayerService noise, TimeProvider time, ISpeechAnnouncer speech)
    {
        _store = store;
        _watcher = watcher;
        _noise = noise;
        _time = time;
        _speech = speech;
        _watcher.Changed += (_, change) => Dispatcher.UIThread.Post(() => _ = HandleAsync(change));
    }

    /// <summary>Today's day plan, for the "during a day plan window" option. Set by the app.</summary>
    public Func<DayPlan>? PlanProvider { get; set; }

    /// <summary>Counted focus on a date (Budget days). Set by the app.</summary>
    public Func<DateOnly, TimeSpan>? FocusedOn { get; set; }

    /// <summary>The night before a date from the sleep settings. Set by the app.</summary>
    public Func<DateOnly, SleepTimes?>? NightFallback { get; set; }

    /// <summary>Work ended early (ADR 65), never a plan window for auto-play. Set by the app.</summary>
    public Func<IReadOnlyList<LocalWindow>>? WorkEnded { get; set; }

    /// <summary>
    /// ADR 96: true when another device already plays on these multipoint headphones and keeps them (<see cref="HeadphoneTakeover"/>), so
    /// auto-play skips. Takes the connecting Bluetooth headphones' address (null for wired). Set by the app.
    /// </summary>
    public Func<string?, bool>? OthersHaveThem { get; set; }

    /// <summary>The plan's categories, for the settings picker.</summary>
    public IReadOnlyList<DayCategory> PlanCategories => (PlanProvider?.Invoke() ?? DayPlan.Default).Categories;

    public HeadphoneSettings Current { get; private set; } = HeadphoneSettings.Default;

    /// <summary>The settings were saved (Settings, or the setup assistant's page).</summary>
    public event EventHandler? Changed;

    /// <summary>ADR 69: "play when headphones connect" is kept per mode. Set by the app before loading; null = one copy.</summary>
    public ModeSettings? Modes { get; init; }

    /// <summary>The mode switched or the compare view changed a value (ADR 69): reads the active mode's copy again.</summary>
    public void ReloadForMode() => LoadBlocking();

    public void LoadBlocking()
    {
        try
        {
            string key = Modes?.ReadKeyBlocking(DocumentKey, HeadphoneSettings.Default) ?? DocumentKey;
            HeadphoneSettings? loaded = Task.Run(() => _store.LoadAsync<HeadphoneSettings>(key)).GetAwaiter().GetResult();
            Current = loaded is null ? HeadphoneSettings.Default : loaded with { Devices = loaded.Devices ?? [] };
        }
        catch (Exception ex) when (ex is SqliteException or System.Text.Json.JsonException)
        {
            Current = HeadphoneSettings.Default;
        }

        WatchIfOn();
    }

    /// <summary>
    /// "Say the headphones' name first" is on in this mode's copy or the other mode's (ADR 69), for the setup entry: a mode switch
    /// doesn't make it pending again. The other copy is read from the store (a copy not made yet counts as off).
    /// </summary>
    public bool AnnouncesNameInEitherMode()
    {
        if (Current.AnnounceName || Modes is null)
        {
            return Current.AnnounceName;
        }

        GuidanceMode other = Modes.Mode == GuidanceMode.Companion ? GuidanceMode.Guarding : GuidanceMode.Companion;
        string key = ModeSettings.KeyFor(DocumentKey, other);
        try
        {
            return Task.Run(() => _store.LoadAsync<HeadphoneSettings>(key)).GetAwaiter().GetResult()?.AnnounceName == true;
        }
        catch (Exception ex) when (ex is SqliteException or System.Text.Json.JsonException)
        {
            return false;
        }
    }

    public async Task SaveAsync(HeadphoneSettings settings)
    {
        Current = settings;
        WatchIfOn();
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            await _store.SaveAsync(Modes?.Key(DocumentKey) ?? DocumentKey, settings);
        }
        catch (SqliteException)
        {
            // Applies for now; written with the next change.
        }
    }

    public Task<IReadOnlyList<BluetoothAudioDevice>> ListBluetoothAsync() => _watcher.ListBluetoothAudioAsync();

    /// <summary>Whether this PC has an installed voice to say the name with (for Settings' note).</summary>
    public Task<bool> HasOfflineVoiceAsync() => _speech.HasOfflineVoiceAsync();

    public void Dispose()
    {
        foreach (CancellationTokenSource announcing in _announcing.Values)
        {
            announcing.Cancel();
        }

        _announcing.Clear();
        _watcher.Dispose();
    }

    private void WatchIfOn()
    {
        if (!_watching && Current.IsOn)
        {
            _watching = true;
            _watcher.Start();
        }
    }

    private async Task HandleAsync(HeadphoneEvent change)
    {
        bool chosen = change.IsBluetooth
            ? Current.Bluetooth && Current.Devices.Any(device => device.Id == change.DeviceId)
            : Current.Wired;
        if (!chosen)
        {
            return;
        }

        if (change.Connected)
        {
            await ConnectedAsync(change);
        }
        else
        {
            // Their name stops being said, and the noise never starts after it.
            if (_announcing.Remove(KeyOf(change), out CancellationTokenSource? announcing))
            {
                announcing.Cancel();
            }

            _noise.PauseNow();
        }
    }

    // Auto-play on connect. Registered before the settle wait, so headphones that go meanwhile cancel it (the noise never starts after).
    // With "Say the headphones' name first": once Windows' sound goes to them, says "Noise on <name>" (at most SpeechTimeout), then plays
    // unless they went, another device took them (ADR 96) or the schedule ended meanwhile. When the sound never reaches them, nothing is
    // said and the noise player decides as before (its lock refuses without headphones).
    private async Task ConnectedAsync(HeadphoneEvent change)
    {
        if (!SchedulePermitsNow())
        {
            return;
        }

        string key = KeyOf(change);
        if (_announcing.Remove(key, out CancellationTokenSource? older))
        {
            older.Cancel();
        }

        var connecting = new CancellationTokenSource();
        _announcing[key] = connecting;
        CancellationToken gone = connecting.Token;
        try
        {
            await Task.Delay(SettleDelay);
            // Checked once settled, so a file that came meanwhile counts (ADR 96).
            if (gone.IsCancellationRequested || OthersHave(change))
            {
                return;
            }

            if (Current.AnnounceName && !_noise.IsPlaying && _noise.HasFiles)
            {
                await SayNameAsync(change, gone);
                if (gone.IsCancellationRequested || OthersHave(change) || !SchedulePermitsNow())
                {
                    return;
                }
            }

            // The noise player's headphone lock still applies inside PlayNow.
            _noise.PlayNow();
        }
        finally
        {
            // Each connect disposes its own source (cancelling one elsewhere never disposes it).
            if (_announcing.TryGetValue(key, out CancellationTokenSource? current) && ReferenceEquals(current, connecting))
            {
                _announcing.Remove(key);
            }

            connecting.Dispose();
        }
    }

    // Says "Noise on <name>" once the sound reaches the headphones, unless another device keeps them by then (the route can lag the
    // claim after a Bluetooth blip, so it is asked again here).
    private async Task SayNameAsync(HeadphoneEvent change, CancellationToken gone)
    {
        try
        {
            if (await WaitForRouteAsync(change, gone) && !OthersHave(change))
            {
                using var said = CancellationTokenSource.CreateLinkedTokenSource(gone);
                said.CancelAfter(SpeechTimeout);
                await _speech.SayAsync($"Noise on {SpokenName(change)}", said.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Went while waiting, or the name took too long.
        }
    }

    private bool OthersHave(HeadphoneEvent change) => OthersHaveThem?.Invoke(change.IsBluetooth ? change.Address : null) == true;

    // True once Windows' default output is headphones (for Bluetooth, these ones when Windows gives both addresses); false after RouteWait.
    private async Task<bool> WaitForRouteAsync(HeadphoneEvent change, CancellationToken gone)
    {
        TimeSpan waited = TimeSpan.Zero;
        while (true)
        {
            gone.ThrowIfCancellationRequested();
            if (await RoutedToAsync(change))
            {
                return true;
            }

            if (waited >= RouteWait)
            {
                return false;
            }

            await Task.Delay(RouteStep, gone);
            waited += RouteStep;
        }
    }

    private async Task<bool> RoutedToAsync(HeadphoneEvent change)
    {
        if (!await _watcher.IsDefaultOutputHeadphonesAsync())
        {
            return false;
        }

        if (!change.IsBluetooth || change.Address is null)
        {
            return true;
        }

        string? defaultAddress = await _watcher.DefaultOutputBluetoothAddressAsync();
        return defaultAddress is null || string.Equals(defaultAddress, change.Address, StringComparison.OrdinalIgnoreCase);
    }

    // The nickname, else the chosen device's name, else the output's; wired ones are "wired headphones".
    private string SpokenName(HeadphoneEvent change)
    {
        if (!change.IsBluetooth || change.DeviceId is null)
        {
            return HeadphoneSettings.WiredName;
        }

        string nickname = Current.NicknameFor(change.DeviceId);
        if (nickname.Length > 0)
        {
            return nickname;
        }

        string? chosen = Current.Devices.FirstOrDefault(device => device.Id == change.DeviceId)?.Name;
        return !string.IsNullOrWhiteSpace(chosen) ? chosen.Trim()
            : !string.IsNullOrWhiteSpace(change.Name) ? change.Name.Trim()
            : "headphones";
    }

    private static string KeyOf(HeadphoneEvent change) => change.IsBluetooth && change.DeviceId is not null ? change.DeviceId : WiredKey;

    private bool SchedulePermitsNow()
    {
        DayPlan plan = PlanProvider?.Invoke() ?? DayPlan.Default;
        // The app's time (trusted clock, its time zone), never the system's DateTime.Now.
        DateTime now = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _time.LocalTimeZone).DateTime;
        return HeadphoneSchedule.AllowsNow(Current, plan, now, FocusedOn, NightFallback, WorkEnded?.Invoke());
    }
}
