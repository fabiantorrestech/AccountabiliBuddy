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

/// <summary>R1a (round 2): the title bar's light/dark toggle and theme menu, and the noise volume popover's keys.</summary>
internal static class ThemeAndNoiseVolumeChecks
{
    public static async Task RunAsync()
    {
        AppServicesWorld w = AppServicesWorld.Create();
        var clock = w.Clock;
        string dirR1a = DataDirGuard.NewFolder("r1a-theme");
        var dbR1a = new LocalDatabase(dirR1a);
        var storeR1a = new SqliteJsonDocumentStore(dbR1a, clock);
        // Other documents a real install has: none of them may change when the theme does.
        await storeR1a.SaveAsync("overlay", new Dictionary<string, object> { ["opacity"] = 0.8 });
        await storeR1a.SaveAsync("noise", new Dictionary<string, object> { ["volume"] = 40 });
        await storeR1a.SaveAsync("guidance", new Dictionary<string, object> { ["mode"] = 0 });

        async Task<Dictionary<string, string>> Snapshot()
        {
            var all = new Dictionary<string, string>();
            foreach (string key in await storeR1a.ListKeysAsync())
            {
                all[key] = JsonSerializer.Serialize(await storeR1a.LoadAsync<JsonElement>(key));
            }

            return all;
        }

        Dictionary<string, string> before = await Snapshot();
        var themeR1a = new AccountabiliBuddy.App.Services.Theming.AppTheme(storeR1a, new AccountabiliBuddy.App.Services.Theming.ThemeService(), clock,
            new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector(), new NoLocationProvider());
        themeR1a.LoadBlocking();
        int settingsOpened = 0;
        var toggle = new AccountabiliBuddy.App.ViewModels.ThemeToggleViewModel(themeR1a) { OpenThemeSettings = () => settingsOpened++ };
        // The stored document read as plain JSON (its class is internal): Choice (the LightDarkMode number) and Theme (the name).
        async Task<StoredThemeDocument?> Stored()
        {
            JsonElement document = await storeR1a.LoadAsync<JsonElement>("theme");
            if (document.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            JsonElement? Field(string name) => document.EnumerateObject().Where(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                .Select(property => (JsonElement?)property.Value).FirstOrDefault();
            return new StoredThemeDocument(Field("Choice")?.GetInt32(), Field("Theme") is { ValueKind: JsonValueKind.String } theme ? theme.GetString() : null);
        }

        toggle.IsDarkShown = false;
        Check("r1a/theme: in light the icon is the moon (what a click switches to) with the tooltip",
            toggle.Icon == Material.Icons.MaterialIconKind.MoonWaningCrescent && toggle.ToolTip == "Light / dark · right-click or hold for themes"
            && toggle.AccessibleName.StartsWith("Switch to dark", StringComparison.Ordinal));
        await toggle.ToggleCommand.ExecuteAsync(null);
        Check("r1a/theme: click while light is shown sets Dark and stores Choice 2",
            themeR1a.Mode == AccountabiliBuddy.App.Services.Theming.LightDarkMode.Dark && toggle.IsDark && (await Stored())?.Choice == 2);
        toggle.IsDarkShown = true;
        Check("r1a/theme: in dark the icon is the sun", toggle.Icon == Material.Icons.MaterialIconKind.WhiteBalanceSunny
            && toggle.AccessibleName.StartsWith("Switch to light", StringComparison.Ordinal));
        await toggle.ToggleCommand.ExecuteAsync(null);
        Check("r1a/theme: click while dark is shown sets Light and stores Choice 1",
            themeR1a.Mode == AccountabiliBuddy.App.Services.Theming.LightDarkMode.Light && toggle.IsLight && (await Stored())?.Choice == 1);

        await toggle.SetModeCommand.ExecuteAsync(AccountabiliBuddy.App.Services.Theming.LightDarkMode.System);
        Check("r1a/theme: menu Match Windows = System (Choice 0)",
            themeR1a.Mode == AccountabiliBuddy.App.Services.Theming.LightDarkMode.System && toggle.IsSystem && (await Stored())?.Choice == 0);
        await toggle.SetModeCommand.ExecuteAsync(AccountabiliBuddy.App.Services.Theming.LightDarkMode.SetTime);
        Check("r1a/theme: menu At a set time = SetTime (Choice 3); its default times need no Settings",
            themeR1a.Mode == AccountabiliBuddy.App.Services.Theming.LightDarkMode.SetTime && toggle.IsSetTime && (await Stored())?.Choice == 3 && settingsOpened == 0);
        await toggle.SetModeCommand.ExecuteAsync(AccountabiliBuddy.App.Services.Theming.LightDarkMode.Sunset);
        Check("r1a/theme: menu After sunset with no place = Sunset (Choice 4) and opens Settings › Appearance once",
            themeR1a.Mode == AccountabiliBuddy.App.Services.Theming.LightDarkMode.Sunset && toggle.IsSunset && (await Stored())?.Choice == 4 && settingsOpened == 1);
        await toggle.SetModeCommand.ExecuteAsync(AccountabiliBuddy.App.Services.Theming.LightDarkMode.Dark);
        Check("r1a/theme: menu Dark = Dark (Choice 2)", themeR1a.Mode == AccountabiliBuddy.App.Services.Theming.LightDarkMode.Dark && (await Stored())?.Choice == 2);
        await toggle.SetModeCommand.ExecuteAsync(AccountabiliBuddy.App.Services.Theming.LightDarkMode.Light);
        Check("r1a/theme: menu Light = Light (Choice 1)", themeR1a.Mode == AccountabiliBuddy.App.Services.Theming.LightDarkMode.Light && (await Stored())?.Choice == 1);

        await toggle.SetThemeCommand.ExecuteAsync(AccountabiliBuddy.App.Services.Theming.ThemeName.NightDesk);
        Check("r1a/theme: menu Night Desk = ThemeName.NightDesk, stored, light/dark untouched",
            themeR1a.Theme == AccountabiliBuddy.App.Services.Theming.ThemeName.NightDesk && toggle.IsNightDesk && (await Stored())?.Theme == "NightDesk"
            && (await Stored())?.Choice == 1);
        await toggle.SetThemeCommand.ExecuteAsync(AccountabiliBuddy.App.Services.Theming.ThemeName.Paper);
        Check("r1a/theme: menu Paper = ThemeName.Paper", themeR1a.Theme == AccountabiliBuddy.App.Services.Theming.ThemeName.Paper && toggle.IsPaper
            && !toggle.IsNightDesk && (await Stored())?.Theme == "Paper");
        await toggle.SetThemeCommand.ExecuteAsync(AccountabiliBuddy.App.Services.Theming.ThemeName.Instrument);
        Check("r1a/theme: menu Instrument = ThemeName.Instrument", themeR1a.Theme == AccountabiliBuddy.App.Services.Theming.ThemeName.Instrument
            && toggle.IsInstrument && (await Stored())?.Theme == "Instrument");
        toggle.OpenSettingsCommand.Execute(null);
        Check("r1a/theme: Theme settings… opens Settings › Appearance", settingsOpened == 2);

        await toggle.SetThemeCommand.ExecuteAsync(AccountabiliBuddy.App.Services.Theming.ThemeName.Paper);
        toggle.IsDarkShown = false;
        await toggle.ToggleCommand.ExecuteAsync(null);
        Dictionary<string, string> after = await Snapshot();
        var changed = after.Keys.Union(before.Keys).Where(key => before.GetValueOrDefault(key) != after.GetValueOrDefault(key)).OrderBy(key => key).ToList();
        Check("r1a/theme: every toggle and menu choice wrote only the 'theme' document", changed.SequenceEqual(["theme"]), string.Join(", ", changed));

        var reloaded = new AccountabiliBuddy.App.Services.Theming.AppTheme(storeR1a, new AccountabiliBuddy.App.Services.Theming.ThemeService(), clock,
            new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector(), new NoLocationProvider());
        reloaded.LoadBlocking();
        var toggleReloaded = new AccountabiliBuddy.App.ViewModels.ThemeToggleViewModel(reloaded);
        Check("r1a/theme: the choice survives a restart (Paper, Dark)",
            reloaded.Theme == AccountabiliBuddy.App.Services.Theming.ThemeName.Paper && reloaded.Mode == AccountabiliBuddy.App.Services.Theming.LightDarkMode.Dark
            && toggleReloaded.IsPaper && toggleReloaded.IsDark);

        // Never synced: "theme" is one of this PC's settings (ADR 49, ADR 71), not a synced one, and no sync file part carries it.
        Check("r1a/theme: 'theme' is a device-only document, not a synced one",
            AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.DeviceKeys.Contains("theme")
            && !AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.SyncedKeys.Contains("theme"));
        var seenTypes = new HashSet<Type>();
        var themeFields = new List<string>();
        void Walk(Type type, string path)
        {
            if (!seenTypes.Add(type) || type.Namespace is null || !type.Namespace.StartsWith("AccountabiliBuddy", StringComparison.Ordinal))
            {
                return;
            }

            foreach (System.Reflection.PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                string name = path + "." + property.Name;
                if (property.Name.Contains("Theme", StringComparison.OrdinalIgnoreCase) || property.Name.Contains("LightDark", StringComparison.OrdinalIgnoreCase)
                    || property.Name.Contains("Appearance", StringComparison.OrdinalIgnoreCase))
                {
                    themeFields.Add(name);
                }

                Type propertyType = property.PropertyType;
                Walk(propertyType, name);
                foreach (Type argument in propertyType.IsGenericType ? propertyType.GetGenericArguments() : [])
                {
                    Walk(argument, name);
                }

                if (propertyType.IsArray && propertyType.GetElementType() is Type element)
                {
                    Walk(element, name);
                }
            }
        }

        Walk(typeof(SyncFile), "SyncFile");
        Check("r1a/theme: no field of the sync file (or anything in it) is about the theme or light/dark", themeFields.Count == 0 && seenTypes.Count > 5,
            string.Join(", ", themeFields) + $" ({seenTypes.Count} types walked)");
        Check("r1a/theme: the toggle's view model depends on AppTheme only (nothing sync)",
            typeof(AccountabiliBuddy.App.ViewModels.ThemeToggleViewModel).GetConstructors().Single().GetParameters()
                .Select(parameter => parameter.ParameterType).SequenceEqual([typeof(AccountabiliBuddy.App.Services.Theming.AppTheme)]));
        themeR1a.Dispose();
        reloaded.Dispose();

        // The volume popover's keys (brief §4.2).
        Check("r1a/volume: arrows ±5, Shift+arrows ±1",
            AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.Apply(40, Avalonia.Input.Key.Right, Avalonia.Input.KeyModifiers.None) == 45
            && AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.Apply(40, Avalonia.Input.Key.Up, Avalonia.Input.KeyModifiers.None) == 45
            && AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.Apply(40, Avalonia.Input.Key.Left, Avalonia.Input.KeyModifiers.None) == 35
            && AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.Apply(40, Avalonia.Input.Key.Down, Avalonia.Input.KeyModifiers.None) == 35
            && AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.Apply(40, Avalonia.Input.Key.Right, Avalonia.Input.KeyModifiers.Shift) == 41
            && AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.Apply(40, Avalonia.Input.Key.Left, Avalonia.Input.KeyModifiers.Shift) == 39);
        Check("r1a/volume: Home 0, End 100, Page Up/Down ±10, clamped to 0–100",
            AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.Apply(40, Avalonia.Input.Key.Home, Avalonia.Input.KeyModifiers.None) == 0
            && AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.Apply(40, Avalonia.Input.Key.End, Avalonia.Input.KeyModifiers.None) == 100
            && AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.Apply(40, Avalonia.Input.Key.PageUp, Avalonia.Input.KeyModifiers.None) == 50
            && AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.Apply(40, Avalonia.Input.Key.PageDown, Avalonia.Input.KeyModifiers.None) == 30
            && AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.Apply(98, Avalonia.Input.Key.Right, Avalonia.Input.KeyModifiers.None) == 100
            && AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.Apply(3, Avalonia.Input.Key.Left, Avalonia.Input.KeyModifiers.None) == 0
            && AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.Apply(40, Avalonia.Input.Key.A, Avalonia.Input.KeyModifiers.None) is null);
        Check("r1a/volume: digits (top row and pad) start typing; typed values clamp, nothing typed keeps the old value",
            AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.DigitOf(Avalonia.Input.Key.D7) == 7
            && AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.DigitOf(Avalonia.Input.Key.NumPad0) == 0
            && AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.DigitOf(Avalonia.Input.Key.Right) is null
            && AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.ParseTyped("65") == 65
            && AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.ParseTyped("250") == 100
            && AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.ParseTyped("007") == 7
            && AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.ParseTyped("") is null
            && AccountabiliBuddy.App.ViewModels.NoiseVolumeKeys.ParseTyped("ab") is null);

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(dirR1a, true); } catch (IOException) { }
    }
}
