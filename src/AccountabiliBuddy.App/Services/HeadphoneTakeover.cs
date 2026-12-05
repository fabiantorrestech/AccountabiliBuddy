using AccountabiliBuddy.App.Services.Remote;
using AccountabiliBuddy.App.Services.Sync;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Ports;
using AccountabiliBuddy.Core.Sync;
using Avalonia.Threading;

namespace AccountabiliBuddy.App.Services;

/// <summary>
/// Multipoint headphones (ADR 96, amends ADR 92), as on the phone (HeadphoneTakeover): headphones connected to this PC and another device
/// at once play on one device only, the one that took them last. This PC's <see cref="Claim"/> (the Bluetooth headphones that are
/// Windows' default output, where the noise player plays, as a keyed hash of their address, and when this PC took them: they connected,
/// or a play started on them) goes in its file's <c>noise.headphone</c>. Whenever the player plays, the claim changes or another device's
/// file arrives:
/// <list type="bullet">
/// <item>another device playing on the same headphones with a newer claim (<see cref="HeadphoneHandover.Beaten"/>) makes this PC pause;</item>
/// <item>one playing on them with an older claim is sent a takeover pause through <see cref="NoiseCommandSender.TakeOver"/>.</item>
/// </list>
/// Auto-play on connect asks <see cref="OthersHaveThem"/> first. Only a real connect or a play that starts takes the headphones: outputs
/// already there at the first look count as taken long ago (<see cref="DateTimeOffset.UnixEpoch"/>), and headphones back within a minute
/// (a Bluetooth blip) keep the time they were taken, so neither can steal them from the device in use. Without the address (Windows
/// doesn't give it) or outside a sync group there is no claim and the player works as before. The addresses stay in memory: never
/// logged or stored. Watches only once this PC is in a sync group. UI thread only.
/// </summary>
public sealed class HeadphoneTakeover : IDisposable
{
    /// <summary>Headphones already connected when this PC first looks: never newer than a real connect elsewhere.</summary>
    private static readonly DateTimeOffset LongAgo = DateTimeOffset.UnixEpoch;

    /// <summary>Headphones back this soon keep the time they were taken.</summary>
    private static readonly TimeSpan ReturnWindow = TimeSpan.FromSeconds(60);

    private readonly IHeadphoneWatcher _watcher;
    private readonly NoisePlayerService _noise;
    private readonly ReceivedDevicesService _received;
    private readonly SyncIdentityService _identity;
    private readonly NoiseCommandSender _sender;
    private readonly TimeProvider _time;

    // The Bluetooth headphones connected now, by address: when this PC took them.
    private readonly Dictionary<string, DateTimeOffset> _taken = new(StringComparer.Ordinal);

    // Headphones gone in the last minute, by address: when they were taken and when they went, so a quick return keeps the old time.
    private readonly Dictionary<string, (DateTimeOffset At, DateTimeOffset GoneAt)> _recentlyGone = new(StringComparer.Ordinal);

    // The address of the Bluetooth headphones that are Windows' default output, as last read; null for anything else.
    private string? _defaultAddress;
    private volatile SyncHeadphone? _claim;
    private bool _watching;
    private bool _firstLookDone;
    private bool _refreshing;
    private bool _refreshAgain;
    private bool _waitingForFirstLook;

    public HeadphoneTakeover(
        IHeadphoneWatcher watcher, NoisePlayerService noise, ReceivedDevicesService received, SyncIdentityService identity,
        NoiseCommandSender sender, TimeProvider time)
    {
        _watcher = watcher;
        _noise = noise;
        _received = received;
        _identity = identity;
        _sender = sender;
        _time = time;
        _noise.Changed += OnNoiseChanged;
        _noise.PlayStarted += OnPlayStarted;
        _received.Changed += OnReceivedChanged;
        _identity.Changed += OnIdentityChanged;
    }

    /// <summary>Raised on the UI thread when <see cref="Claim"/> changed, so this PC's file is written again.</summary>
    public event EventHandler? ClaimChanged;

    /// <summary>
    /// This PC's claim on the Bluetooth headphones it plays on, for its file; null without them (the default output isn't Bluetooth
    /// headphones), without their address, or outside a sync group. Worked out on the UI thread at each change, so any thread may read it.
    /// </summary>
    public SyncHeadphone? Claim => _claim;

    /// <summary>Starts watching if this PC is in a sync group (otherwise once it joins one).</summary>
    public void Start() => WatchIfInGroup();

    /// <summary>
    /// True when another device plays on these headphones and keeps them by the rule: auto-play skips. With the connecting headphones'
    /// Bluetooth <paramref name="address"/> the claim is built from when this PC took them, whatever Windows' default output is yet
    /// (after a Bluetooth blip the default output can lag behind); without it, this PC's <see cref="Claim"/>.
    /// </summary>
    public bool OthersHaveThem(string? address)
    {
        SyncHeadphone? own = address is not null && _taken.TryGetValue(address, out DateTimeOffset at) ? ClaimFor(address, at) : Claim;
        return own is not null && HeadphoneHandover.Beaten(_identity.DeviceId, own, OtherFiles(), _time.GetUtcNow());
    }

    public void Dispose()
    {
        _noise.Changed -= OnNoiseChanged;
        _noise.PlayStarted -= OnPlayStarted;
        _received.Changed -= OnReceivedChanged;
        _identity.Changed -= OnIdentityChanged;
        if (_watching)
        {
            _watcher.Changed -= OnHeadphonesChanged;
            _watcher.DefaultOutputChanged -= OnDefaultOutputChanged;
        }
    }

    private void WatchIfInGroup()
    {
        if (_watching || _identity.Key is null)
        {
            return;
        }

        _watching = true;
        _watcher.Changed += OnHeadphonesChanged;
        _watcher.DefaultOutputChanged += OnDefaultOutputChanged;
        _watcher.Start();
        _ = RefreshAsync();
    }

    // Raised on a background thread.
    private void OnHeadphonesChanged(object? sender, HeadphoneEvent change) => Dispatcher.UIThread.Post(() => HeadphonesChanged(change));

    // Raised on a background thread: e.g. Windows moved the sound to headphones that just connected.
    private void OnDefaultOutputChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => _ = RefreshAsync());

    private void OnNoiseChanged(object? sender, EventArgs e) => Check();

    private void OnReceivedChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Check);

    private void OnIdentityChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        // Joined a group, or a new key (ADR 54): the id changes with the key.
        WatchIfInGroup();
        ClaimMayHaveChanged();
    });

    // A real connect takes the headphones now (or keeps the time they were taken, back within a minute); a disconnect is read again,
    // since one of a headset's outputs can go while another stays.
    private void HeadphonesChanged(HeadphoneEvent change)
    {
        if (change.Connected && change.Address is string address && _firstLookDone)
        {
            Connected(address);
        }

        _ = RefreshAsync();
    }

    // A play started (the user's, auto-play's or another device's command): it takes the headphones it plays on from now on.
    private void OnPlayStarted(object? sender, EventArgs e)
    {
        if (_defaultAddress is string address && _taken.ContainsKey(address))
        {
            _taken[address] = _time.GetUtcNow();
            ClaimMayHaveChanged();
        }
    }

    // Reads which headphones are connected and which is the default output. Ones this PC didn't know count as just connected, except at
    // the first look (taken long ago); ones gone are remembered for a minute. A call while reading runs again right after.
    // Until the watcher's first look is complete (the paired devices can take longer than its few seconds' wait), nothing is applied, so
    // headphones already there never count as just connected; once it completes, what it found counts as taken long ago.
    private async Task RefreshAsync()
    {
        if (_refreshing)
        {
            _refreshAgain = true;
            return;
        }

        _refreshing = true;
        try
        {
            do
            {
                _refreshAgain = false;
                // Read before the outputs, so a look that completes meanwhile is read again rather than trusted.
                bool lookComplete = _watcher.FirstLook.IsCompleted;
                IReadOnlyList<string> connected = await _watcher.ConnectedBluetoothAddressesAsync();
                string? defaultAddress = await _watcher.DefaultOutputBluetoothAddressAsync();
                if (lookComplete || _firstLookDone)
                {
                    Apply(connected, defaultAddress);
                }
                else if (_watcher.FirstLook.IsCompleted)
                {
                    _refreshAgain = true;
                }
                else
                {
                    WaitForFirstLook();
                }
            }
            while (_refreshAgain);
        }
        catch (Exception ex)
        {
            // Bluetooth or the audio service unavailable: keep what is known. Never the addresses in the log.
            System.Diagnostics.Debug.WriteLine($"headphone takeover: outputs not read ({ex.GetType().Name})");
        }
        finally
        {
            _refreshing = false;
        }
    }

    // Reads again once the watcher's first look completes (once).
    private void WaitForFirstLook()
    {
        if (_waitingForFirstLook)
        {
            return;
        }

        _waitingForFirstLook = true;
        _watcher.FirstLook.ContinueWith(
            _ => Dispatcher.UIThread.Post(() => _ = RefreshAsync()), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private void Apply(IReadOnlyList<string> connected, string? defaultAddress)
    {
        DateTimeOffset now = _time.GetUtcNow();
        var present = connected.ToHashSet(StringComparer.Ordinal);
        foreach (string gone in _taken.Keys.Where(address => !present.Contains(address)).ToList())
        {
            _recentlyGone[gone] = (_taken[gone], now);
            _taken.Remove(gone);
        }

        foreach (string address in present.Where(address => !_taken.ContainsKey(address)))
        {
            if (_firstLookDone)
            {
                Connected(address);
            }
            else
            {
                _taken[address] = LongAgo;
            }
        }

        _firstLookDone = true;
        _defaultAddress = defaultAddress;
        ClaimMayHaveChanged();
    }

    // Headphones at [address] connected now: taken now, unless still here or back within a minute.
    private void Connected(string address)
    {
        DateTimeOffset now = _time.GetUtcNow();
        foreach (string old in _recentlyGone.Where(pair => now - pair.Value.GoneAt > ReturnWindow).Select(pair => pair.Key).ToList())
        {
            _recentlyGone.Remove(old);
        }

        if (_taken.ContainsKey(address))
        {
            return;
        }

        _taken[address] = _recentlyGone.Remove(address, out var gone) ? gone.At : now;
        ClaimMayHaveChanged();
    }

    private void ClaimMayHaveChanged()
    {
        SyncHeadphone? claim = WorkOutClaim();
        if (claim == _claim)
        {
            return;
        }

        _claim = claim;
        ClaimChanged?.Invoke(this, EventArgs.Empty);
        Check();
    }

    // The default output's headphones, if this PC knows when it took them, hashed with the group's key (ADR 96).
    private SyncHeadphone? WorkOutClaim()
    {
        if (_defaultAddress is not string address || !_taken.TryGetValue(address, out DateTimeOffset at))
        {
            return null;
        }

        return ClaimFor(address, at);
    }

    private SyncHeadphone? ClaimFor(string address, DateTimeOffset at)
    {
        SyncKey? key = _identity.Key;
        return key is not null && SyncHeadphoneId.Of(key.Key, address) is string id ? new SyncHeadphone(id, at) : null;
    }

    // Only while playing: a newer claim elsewhere pauses this PC; an older one playing elsewhere is asked to pause.
    private void Check()
    {
        SyncHeadphone? own = Claim;
        // A start not announced yet is left alone: its PlayStarted re-stamps the claim first.
        if (own is null || !_noise.IsPlayingAnnounced)
        {
            return;
        }

        Guid self = _identity.DeviceId;
        DateTimeOffset now = _time.GetUtcNow();
        IReadOnlyList<SyncFile> files = OtherFiles();
        if (HeadphoneHandover.Beaten(self, own, files, now))
        {
            _noise.PauseNow();
            return;
        }

        foreach (Guid loser in HeadphoneHandover.Losers(self, own, files, now))
        {
            _sender.TakeOver(loser, own);
        }
    }

    private IReadOnlyList<SyncFile> OtherFiles() => _received.Active.Select(device => device.File).ToList();
}
