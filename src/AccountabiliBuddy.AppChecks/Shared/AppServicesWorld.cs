using System.Reflection;
using AccountabiliBuddy.App.Services;
using AccountabiliBuddy.App.Services.Tasks;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Engine;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.AppChecks.Shared;

/// <summary>
/// The App's services over a throwaway database, wired the way most App checks need them: a hand-set clock (2026-11-11 3:00 PM at -08:00), the
/// document store, configuration, the session engine and controller, and the Tasks settings service (with its looser-change wait of 10 minutes).
/// Each check area makes its own world, so no area depends on what another left behind.
/// </summary>
internal sealed class AppServicesWorld
{
    private readonly MethodInfo _applyPending = typeof(TaskSettingsService).GetMethod("ApplyPendingIfReady", BindingFlags.NonPublic | BindingFlags.Instance)!;

    private AppServicesWorld(string dir)
    {
        Dir = dir;
        Clock = new Clock(new DateTimeOffset(2026, 11, 11, 15, 0, 0, TimeSpan.FromHours(-8)));
        Db = new LocalDatabase(dir);
        Store = new SqliteJsonDocumentStore(Db, Clock);
        Config = new ConfigurationService(new SqliteProfileStore(Db, Clock), Store, Clock);
        Engine = new SessionEngine(Clock);
        Sessions = new SessionController(Engine, Config, Clock);
        Wait = TimeSpan.FromMinutes(10);
        Service = new TaskSettingsService(Store, Clock, Sessions, () => Wait);
        Service.LoadBlocking();
        Sessions.StepAwaySetting = () => Service.Current.StepAway;
        Sessions.SideTaskSetting = () => Service.Current.SideTask;
    }

    public string Dir { get; }

    public Clock Clock { get; }

    public LocalDatabase Db { get; }

    public SqliteJsonDocumentStore Store { get; }

    public ConfigurationService Config { get; }

    public SessionEngine Engine { get; }

    public SessionController Sessions { get; }

    public TimeSpan Wait { get; set; }

    public TaskSettingsService Service { get; }

    public static AppServicesWorld Create() => new(DataDirGuard.NewFolder("appdb"));

    /// <summary>Runs the settings service's "apply a waiting change if its wait is over" step (a private method the timer calls).</summary>
    public void ApplyPending() => _applyPending.Invoke(Service, null);

    /// <summary>ProductaBuddy's copy of the Tasks settings as stored.</summary>
    public async Task<TaskSettings> PbAsync() => (await Store.LoadAsync<TaskSettings>(ModeSettings.KeyFor(TaskSettingsService.DocumentKey, GuidanceMode.Companion)))!;
}
