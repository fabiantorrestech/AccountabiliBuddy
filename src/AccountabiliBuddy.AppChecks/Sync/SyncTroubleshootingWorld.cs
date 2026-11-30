using AccountabiliBuddy.App.Services.Sync;
using AccountabiliBuddy.App.Services;
using AccountabiliBuddy.AppChecks.Archive;
using AccountabiliBuddy.AppChecks.Calendar;
using AccountabiliBuddy.AppChecks.Goals;
using AccountabiliBuddy.AppChecks.Labels;
using AccountabiliBuddy.AppChecks.Lunch;
using AccountabiliBuddy.AppChecks.Settings;
using AccountabiliBuddy.AppChecks.Shared;
using AccountabiliBuddy.AppChecks.Shell;
using AccountabiliBuddy.AppChecks.Sync;
using AccountabiliBuddy.AppChecks.Tasks;
using AccountabiliBuddy.AppChecks.TodayPage;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Engine;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using GS = AccountabiliBuddy.App.Services.Goals;
using System.Reflection;

namespace AccountabiliBuddy.AppChecks.Sync;

/// <summary>
/// A PC of its own for the SYNC1b checks: a temp database, a clock, the sync coordinator with its goals store (as the real app wires them),
/// the troubleshooting stores, and the folder, Drive and relay services over fakes. No UI thread (the coordinator runs inline), no network.
/// </summary>
internal sealed class SyncTroubleshootingWorld : IDisposable
{
    public required Clock Clock { get; init; }

    public required string Dir { get; init; }

    public required string Folder { get; init; }

    public required LocalDatabase Db { get; init; }

    public required SqliteJsonDocumentStore Docs { get; init; }

    public required ConfigurationService Config { get; init; }

    public required SessionEngine Engine { get; init; }

    public required SessionController Sessions { get; init; }

    public required SyncSettingsService Settings { get; init; }

    public required ReceivedDevicesService Received { get; init; }

    public required SyncIdentityService Identity { get; init; }

    public required SyncCoordinator Coordinator { get; init; }

    public required SyncReceiptsStore Receipts { get; init; }

    public required SyncSendLog SendLog { get; init; }

    public required SyncUnreadableFiles Unreadable { get; init; }

    public required SyncLog Log { get; init; }

    public required SyncKey Key { get; init; }

    public required GS.GoalStore GoalStore { get; init; }

    public required SyncFolderService FolderService { get; init; }

    public required FakeDrive Drive { get; init; }

    public required SyncDriveService DriveService { get; init; }

    public required FakeRelayNetwork Network { get; init; }

    public required SyncRelayService RelayService { get; init; }

    public required SyncTroubleshootService Troubleshoot { get; init; }

    public Guid Self => Identity.DeviceId;

    public int OwnDataChanged { get; set; }

    public int ConfigChanged { get; set; }

    public int GoalsChanged { get; set; }

    public int Clashes { get; set; }

    public string SeededTitle { get; } = "Sync1b secret title " + Guid.NewGuid().ToString("N")[..6];

    public static async Task<SyncTroubleshootingWorld> CreateAsync(DateTimeOffset start, bool folderOn = true, bool relayOn = false, bool driveOn = false)
    {
        string dir = DataDirGuard.NewFolder("sync1b");
        GoalSyncWiringChecks.Dirs.Add(dir);
        string folder = DataDirGuard.NewFolder("sync1b-folder");
        Directory.CreateDirectory(folder);
        GoalSyncWiringChecks.Dirs.Add(folder);
        var clock = new Clock(start);
        var db = new LocalDatabase(dir);
        var docs = new SqliteJsonDocumentStore(db, clock);
        var protector = new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector();
        var config = new ConfigurationService(new SqliteProfileStore(db, clock), docs, clock);
        var engine = new SessionEngine(clock);
        var sessions = new SessionController(engine, config, clock);
        var log = new SqliteActivityLog(db, protector);
        var omitted = new OmittedSessionsService(docs);
        var deleted = new DeletedUsageService(docs);
        var privacy = new PrivacySettingsService(docs);
        var sleep = new SleepSettingsService(docs, clock, sessions, () => TimeSpan.FromMinutes(10));
        var dayBar = new DayBarSettingsService(docs);
        var daily = new GoalService(docs);
        daily.LoadBlocking();
        var settings = new SyncSettingsService(docs, protector);
        var received = new ReceivedDevicesService(docs, clock);
        var identity = new SyncIdentityService(docs, protector, received);
        identity.LoadBlocking();
        await identity.CreateGroupAsync();
        var editTimes = new SyncEditTimesService(config, sleep, dayBar, daily, docs, clock);
        editTimes.LoadBlocking();
        var coordinator = new SyncCoordinator(sessions, config, log, omitted, deleted, privacy, sleep, dayBar, daily, docs, settings, identity, received, editTimes)
        {
            RunInline = true,
        };
        coordinator.LoadBlocking();
        var store = new GS.GoalStore(docs, protector, clock);
        GS.GoalsMigration.RunBlocking(db, store, clock, dir);
        var goals = new GS.GoalsService(store, daily, sessions, clock, () => false, () => false, () => TimeSpan.FromMinutes(10));
        store.SelfId = () => identity.DeviceId;
        goals.Self = store.SelfId;
        var goalSync = new GoalListSync(goals, () => identity.DeviceId, clock);
        coordinator.ShareTaskLists = () => true;
        coordinator.GoalParts = goalSync.Decorate;
        coordinator.MergeGoals = goalSync.ReceiveAsync;
        var receipts = new SyncReceiptsStore(docs);
        var sendLog = new SyncSendLog(docs);
        var unreadable = new SyncUnreadableFiles(clock);
        var syncLog = new SyncLog(Path.Combine(dir, "sync.log"), clock);
        coordinator.Receipts = receipts;
        coordinator.SendLog = sendLog;
        coordinator.Unreadable = unreadable;
        coordinator.SyncLogger = syncLog;
        await settings.SaveAsync(new SyncSettings(
            FolderOn: folderOn, FolderPath: folder, RelayOn: relayOn, RelayUrl: relayOn ? "https://relay.example.test:8743/" : null, DriveOn: driveOn, Interval: SyncInterval.FifteenMinutes));
        var folderService = new SyncFolderService(coordinator, settings, identity, received, sessions);
        var drive = new FakeDrive();
        var driveService = new SyncDriveService(coordinator, settings, identity, received, sessions, drive) { IsSignedIn = () => true };
        var network = new FakeRelayNetwork(clock);
        var relayService = new SyncRelayService(coordinator, settings, identity, received, sessions, network);
        // The relay service is not started (no timers, no stream): its access is set the way Restart would.
        Type relayType = typeof(SyncRelayService);
        var access = new RelayAccess(new Uri("https://relay.example.test:8743/"), null, "group-1", "token-1");
        relayType.GetField("_access", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(relayService, access);
        relayType.GetField("_key", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(relayService, identity.Key);
        relayType.GetField("_ownName", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(relayService, SyncFolderService.FileNameFor(identity.Key!.GroupId, identity.DeviceId));
        var troubleshoot = new SyncTroubleshootService(coordinator, identity, settings, received, folderService, driveService, relayService, clock)
        {
            // A fake clock and delay: the pacing is checked against the clock the relay sees, never really waited for.
            PacerFactory = () => new RelayRequestPacer(() => clock.Now, (span, _) =>
            {
                clock.Now += span;
                return Task.CompletedTask;
            }),
        };
        var world = new SyncTroubleshootingWorld
        {
            Clock = clock, Dir = dir, Folder = folder, Db = db, Docs = docs, Config = config, Engine = engine, Sessions = sessions, Settings = settings,
            Received = received, Identity = identity, Coordinator = coordinator, Receipts = receipts, SendLog = sendLog, Unreadable = unreadable, Log = syncLog,
            Key = identity.Key!, GoalStore = store, FolderService = folderService, Drive = drive, DriveService = driveService, Network = network,
            RelayService = relayService, Troubleshoot = troubleshoot,
        };
        coordinator.OwnDataChanged += (_, _) => world.OwnDataChanged++;
        config.Changed += (_, _) => world.ConfigChanged++;
        config.PendingCancelled += (_, _) => world.ConfigChanged++;
        store.Changed += (_, _) => world.GoalsChanged++;
        coordinator.ClashRaised += (_, _) => world.Clashes++;
        return world;
    }

    /// <summary>A phone's file (kind phone, with a goal part) sealed by the group's key; the phone's own clock is <paramref name="at"/>.</summary>
    public (GoalSyncDevice Device, SyncFile File) Phone(string name, Guid id, DateTimeOffset at, string kind = SyncDeviceCard.KindPhone, string version = "0.1.78")
    {
        var device = new GoalSyncDevice(name, id, new Clock(at), Key, kind: kind);
        SyncFile file = device.File();
        file = file with { Device = file.Device with { AppVersion = version, Methods = [SyncDeviceCard.MethodFolder, SyncDeviceCard.MethodRelay], WrittenAt = at } };
        return (device, file);
    }

    public byte[] Seal(SyncFile file) => SyncFileCodec.Seal(file, Key);

    /// <summary>The file name a device's file has in the folder and on the relay.</summary>
    public string NameOf(Guid deviceId) => SyncFolderService.FileNameFor(Key.GroupId, deviceId);

    public Task<SyncFile> BuildAsync() => Coordinator.BuildOwnFileAsync();

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }
}

/// <summary>A relay that lives in memory: the network calls the sync services make, logged by kind, with a gate and a 429 switch for the pacing checks.</summary>
internal sealed class FakeRelayNetwork(Clock clock) : CalendarNetwork(new HttpClientHandler())
{
    public Dictionary<string, (byte[] Bytes, string ETag, DateTimeOffset At)> Files { get; } = [];

    /// <summary>One entry per request: "LIST", "GET name", "PUT name", "DELETE name".</summary>
    public List<string> Log { get; } = [];

    public List<DateTimeOffset> Times { get; } = [];

    public int Deletes { get; private set; }

    /// <summary>When set, a GET for which it answers true is a 429.</summary>
    public Func<int, bool>? TooManyOnGet { get; set; }

    /// <summary>When set, the next GET waits for it (a read held open).</summary>
    public Task? GetGate { get; set; }

    /// <summary>When set, a listing throws it (a failure the screen must survive).</summary>
    public Exception? ListFault { get; set; }

    /// <summary>When set, a GET throws what it returns (for the file name), when not null.</summary>
    public Func<string, Exception?>? GetFault { get; set; }

    private int _gets;

    public override Task<IReadOnlyList<RelayFileInfo>> ListRelayFilesAsync(RelayAccess access, CancellationToken cancellationToken)
    {
        Record("LIST");
        if (ListFault is { } listFault)
        {
            throw listFault;
        }

        return Task.FromResult<IReadOnlyList<RelayFileInfo>>(Files.Select(pair => new RelayFileInfo(pair.Key, pair.Value.ETag, pair.Value.Bytes.Length, pair.Value.At)).ToList());
    }

    public override async Task<RelayDownload?> GetRelayFileAsync(RelayAccess access, string name, CancellationToken cancellationToken)
    {
        Record("GET " + name);
        _gets++;
        if (GetFault?.Invoke(name) is { } getFault)
        {
            throw getFault;
        }

        if (GetGate is { } gate)
        {
            GetGate = null;
            await gate;
        }

        if (TooManyOnGet?.Invoke(_gets) == true)
        {
            throw new HttpRequestException("429", null, System.Net.HttpStatusCode.TooManyRequests);
        }

        return Files.TryGetValue(name, out var file) ? new RelayDownload(file.Bytes, file.ETag) : null;
    }

    public override Task<string> PutRelayFileAsync(RelayAccess access, string name, byte[] sealedBytes, CancellationToken cancellationToken)
    {
        Record("PUT " + name);
        string etag = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(sealedBytes));
        Files[name] = (sealedBytes, etag, clock.Now);
        return Task.FromResult(etag);
    }

    public override Task DeleteRelayFileAsync(RelayAccess access, string name, CancellationToken cancellationToken)
    {
        Record("DELETE " + name);
        Deletes++;
        Files.Remove(name);
        return Task.CompletedTask;
    }

    private void Record(string what)
    {
        Log.Add(what);
        Times.Add(clock.Now);
    }
}

/// <summary>Google Drive's app folder in memory: files by id, duplicates of a name allowed, deletes logged.</summary>
internal sealed class FakeDrive : IDriveFiles
{
    private int _next;

    public Dictionary<string, (string Name, byte[] Bytes, DateTimeOffset At)> Files { get; } = [];

    public List<string> Deleted { get; } = [];

    public string Add(string name, byte[] bytes)
    {
        string id = "id" + ++_next;
        Files[id] = (name, bytes, DateTimeOffset.UnixEpoch.AddSeconds(_next));
        return id;
    }

    public Task<IReadOnlyList<DriveFileInfo>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DriveFileInfo>>(Files.Select(pair => new DriveFileInfo(pair.Key, pair.Value.Name, pair.Value.At, pair.Value.Bytes.Length)).ToList());

    public Task<byte[]> DownloadAsync(string id, CancellationToken cancellationToken) => Task.FromResult(Files[id].Bytes);

    public Task<string> UploadAsync(string name, byte[] content, string? existingId, CancellationToken cancellationToken)
    {
        if (existingId is not null && Files.ContainsKey(existingId))
        {
            Files[existingId] = (name, content, DateTimeOffset.UnixEpoch.AddSeconds(++_next));
            return Task.FromResult(existingId);
        }

        return Task.FromResult(Add(name, content));
    }

    public Task DeleteAsync(string id, CancellationToken cancellationToken)
    {
        Deleted.Add(id);
        Files.Remove(id);
        return Task.CompletedTask;
    }

    public Task<string> UploadBackupAsync(string deviceName, string fileName, byte[] content, CancellationToken cancellationToken) => Task.FromResult("backup");

    public Task<IReadOnlyList<DriveBackupInfo>> ListBackupsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<DriveBackupInfo>>([]);

    public Task UploadSettingsBackupAsync(string kind, string deviceFolder, string fileName, byte[] content, int keep, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<IReadOnlyList<DriveBackupInfo>> ListSettingsBackupsAsync(string kind, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<DriveBackupInfo>>([]);
}
