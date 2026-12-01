using AccountabiliBuddy.Core.Storage;
using Microsoft.Data.Sqlite;

namespace AccountabiliBuddy.App.Services;

/// <summary>
/// Keeps which devices' batteries show where (Settings → Devices &amp; sync → Batteries): per device in the collapsed overlay,
/// the Ctrl+Alt panel and the app, plus "Always show a device below 20%" and "Hide a device once it's full". Document
/// "batteryVisibility", this PC only. Stored now; the overlay and panel read it. Use from the UI thread only.
/// </summary>
public sealed class BatteryVisibilityService : IBatteryVisibility
{
    private const string DocumentKey = "batteryVisibility";

    private readonly SqliteJsonDocumentStore _store;

    public BatteryVisibilityService(SqliteJsonDocumentStore store)
    {
        _store = store;
    }

    public BatteryVisibilitySettings Current { get; private set; } = new();

    /// <summary>Raised after a change was kept.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// The device's ticked places, except that under 20% it shows everywhere when asked to ("Always show below 20%"), and a full
    /// device leaves the collapsed overlay when asked to ("Hide once it's full").
    /// </summary>
    public bool IsShown(string deviceId, BatterySurface surface, int percent)
    {
        BatteryVisibilitySettings settings = Current;
        if (settings.AlwaysShowBelow20 && percent < 20)
        {
            return true;
        }

        if (settings.HideWhenFull && percent >= 100 && surface == BatterySurface.CollapsedOverlay)
        {
            return false;
        }

        BatteryPlaces places = settings.PlacesOf(deviceId);
        return surface switch
        {
            BatterySurface.CollapsedOverlay => places.CollapsedOverlay,
            BatterySurface.Panel => places.CtrlAltPanel,
            _ => places.InApp,
        };
    }

    public void LoadBlocking()
    {
        try
        {
            Current = Task.Run(() => _store.LoadAsync<BatteryVisibilitySettings>(DocumentKey)).GetAwaiter().GetResult() ?? new BatteryVisibilitySettings();
        }
        catch (Exception ex) when (ex is SqliteException or System.Text.Json.JsonException)
        {
            Current = new BatteryVisibilitySettings();
        }
    }

    public Task SetOptionsAsync(bool alwaysShowBelow20, bool hideWhenFull)
    {
        return SaveAsync(Current with { AlwaysShowBelow20 = alwaysShowBelow20, HideWhenFull = hideWhenFull });
    }

    public Task SetPlacesAsync(string deviceKey, BatteryPlaces places)
    {
        var devices = new Dictionary<string, BatteryPlaces>(Current.Devices ?? []) { [deviceKey] = places };
        return SaveAsync(Current with { Devices = devices });
    }

    private async Task SaveAsync(BatteryVisibilitySettings settings)
    {
        Current = settings;
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            await _store.SaveAsync(DocumentKey, settings);
        }
        catch (Exception ex)
        {
            // Not remembered this time (any failure, as the save is fire-and-forget); the choice holds until the app closes.
            System.Diagnostics.Debug.WriteLine($"batteryVisibility not saved: {ex.GetType().Name}");
        }
    }
}
