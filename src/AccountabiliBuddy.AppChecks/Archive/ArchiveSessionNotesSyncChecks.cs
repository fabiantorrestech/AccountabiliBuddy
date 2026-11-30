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
using AccountabiliBuddy.Core.Ports;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Platform.Windows.Security;
using System.Reflection;
using System.Text.Json;

namespace AccountabiliBuddy.AppChecks.Archive;

/// <summary>
/// AR1a (PC, ADR 87): session notes travel between the user's own devices. The store stamps each new note with this device and the running
/// session, a session review shows only this device's notes, edits and deletions made on one device reach the other, a merge that changes
/// nothing writes nothing, notes stored before ADR 87 are stamped once, the sync switch governs them, and they are in no QR file, kept copy
/// or sync log. Temp databases only.
/// </summary>
internal static class ArchiveSessionNotesSyncChecks
{
    private sealed class Device
    {
        public required string Dir { get; init; }
        public required Clock Clock { get; init; }
        public required SqliteJsonDocumentStore Docs { get; init; }
        public required IDataProtector Protector { get; init; }
        public required SessionNotesStore Notes { get; init; }
        public Guid? Id { get; set; }
        public (DateTimeOffset, Guid?)? Session { get; set; }
        public int Raised { get; set; }
        public int Local { get; set; }
        public int SessionLookups { get; set; }
    }

    private static SyncSessionNote Note(int n, string text, int minutes, Guid by, DateTimeOffset now) =>
        new(Guid.Parse($"d0d0d0d0-0000-0000-0000-{n:D12}"), text, now.AddMinutes(minutes), now.AddMinutes(minutes - 10), Guid.Parse("cccccccc-0000-0000-0000-00000000000c"), by, now.AddMinutes(minutes));

    private static Device NewDevice(string name, Guid? id, DateTimeOffset now)
    {
        string dir = DataDirGuard.NewFolder("ar1a-" + name);
        var clock = new Clock(now);
        var db = new LocalDatabase(dir);
        var docs = new SqliteJsonDocumentStore(db, clock);
        var protector = new DpapiDataProtector();
        var notes = new SessionNotesStore(docs, protector, clock);
        var device = new Device { Dir = dir, Clock = clock, Docs = docs, Protector = protector, Notes = notes, Id = id };
        notes.Self = () => device.Id;
        notes.CurrentSession = () => device.Session is { } session ? (session.Item1, session.Item2) : null;
        notes.SessionOf = at =>
        {
            device.SessionLookups++;
            return device.Session is { } session ? (session.Item1, session.Item2) : null;
        };
        notes.Changed += (_, _) => device.Raised++;
        notes.LocalChanged += (_, _) => device.Local++;
        return device;
    }

    public static async Task RunAsync(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("ar1a/pc: " + name, ok, detail);
        DateTimeOffset now = new(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        Guid idA = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a"), idB = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");
        Guid profile = Guid.Parse("cccccccc-0000-0000-0000-00000000000c");
        DateTimeOffset sessionA = now.AddMinutes(-30), sessionB = now.AddMinutes(-20);

        // ---- the store: stamps, session review, convergence ----
        Device a = NewDevice("a", idA, now);
        Device b = NewDevice("b", idB, now);
        a.Session = (sessionA, profile);
        b.Session = (sessionB, profile);
        await a.Notes.AddAsync("  note typed on A  ");
        a.Clock.Now = now.AddMinutes(1);
        b.Clock.Now = now.AddMinutes(1);
        await b.Notes.AddAsync("note typed on B in an overlapping session");
        IReadOnlyList<SyncSessionNote> aFile = a.Notes.ForSync();
        Check("a new note carries this device, the running session's start and profile, and its edit time",
            aFile.Count == 1 && aFile[0].Text == "note typed on A" && aFile[0].By == idA && aFile[0].SessionStart == sessionA && aFile[0].ProfileId == profile && aFile[0].EditedAt == aFile[0].At && aFile[0].DeletedAt is null,
            aFile.Count > 0 ? $"{aFile[0].By} {aFile[0].SessionStart} {aFile[0].ProfileId}" : "none");
        await a.Notes.AddAsync("   ");
        Check("a blank line keeps nothing", a.Notes.All.Count == 1);

        await a.Notes.MergeAsync(b.Notes.ForSync());
        await b.Notes.MergeAsync(aFile);
        Check("each device holds both notes after one exchange", a.Notes.All.Count == 2 && b.Notes.All.Count == 2 && a.Notes.All.Select(n => n.Text).SequenceEqual(b.Notes.All.Select(n => n.Text)),
            string.Join(" / ", a.Notes.All.Select(n => n.Text)));
        Check("a note from the other device is marked with its writer (Archive: from <device>)", a.Notes.All.Any(n => n.By == idB) && a.Notes.All.Any(n => n.By == idA));

        Check("a local add raises the local-change hook once, and receiving the other device's note raised none (receiving never triggers a write)",
            a.Local == 1 && b.Local == 1 && a.Raised >= 2 && b.Raised >= 2, $"a.Local={a.Local} b.Local={b.Local} a.Raised={a.Raised}");
        DateTimeOffset review0 = now.AddMinutes(-60), review1 = now.AddHours(1);
        Check("A's session review shows only A's note, though B's was written in the same hour", a.Notes.Between(review0, review1).SequenceEqual(["note typed on A"]), string.Join("|", a.Notes.Between(review0, review1)));
        Check("B's session review shows only B's note", b.Notes.Between(review0, review1).SequenceEqual(["note typed on B in an overlapping session"]), string.Join("|", b.Notes.Between(review0, review1)));

        // An edit on B reaches A; A's older copy never wins back.
        SessionNote aNoteOnB = b.Notes.All.First(n => n.By == idA);
        b.Clock.Now = now.AddMinutes(2);
        await b.Notes.EditAsync(aNoteOnB.Id, "A's note, fixed on B");
        await a.Notes.MergeAsync(b.Notes.ForSync());
        Check("an edit made on B reaches A", a.Notes.All.Any(n => n.Id == aNoteOnB.Id && n.Text == "A's note, fixed on B"));
        Check("an edit raises the local-change hook on B (once more) and receiving it raises none on A", b.Local == 2 && a.Local == 1, $"b.Local={b.Local} a.Local={a.Local}");
        a.Raised = 0;
        await a.Notes.MergeAsync(b.Notes.ForSync());
        Check("a merge that changes nothing raises nothing", a.Raised == 0);
        b.Raised = 0;
        await b.Notes.MergeAsync(aFile);
        Check("the old file does not undo the edit on B (older edit loses)", b.Notes.All.Any(n => n.Id == aNoteOnB.Id && n.Text == "A's note, fixed on B") && b.Raised == 0);

        // A delete on B reaches A, leaves no text, and the old file never brings the note back.
        b.Clock.Now = now.AddMinutes(3);
        await b.Notes.DeleteAsync(aNoteOnB.Id);
        IReadOnlyList<SyncSessionNote> bFile = b.Notes.ForSync();
        SyncSessionNote? tomb = bFile.FirstOrDefault(n => n.Id == aNoteOnB.Id);
        Check("a delete leaves a tombstone with no text (and no session) in the file", tomb is { DeletedAt: not null, Text: null, SessionStart: null, ProfileId: null });
        await a.Notes.MergeAsync(bFile);
        Check("a delete raises the local-change hook on B and receiving it raises none on A", b.Local == 3 && a.Local == 1, $"b.Local={b.Local} a.Local={a.Local}");
        Check("a delete made on B reaches A", a.Notes.All.All(n => n.Id != aNoteOnB.Id) && a.Notes.All.Count == 1);
        await a.Notes.MergeAsync(aFile);
        Check("the old file does not bring the deleted note back on A", a.Notes.All.All(n => n.Id != aNoteOnB.Id));
        string raw = JsonSerializer.Serialize(await a.Docs.LoadAsync<JsonElement>("capture.notes"));
        Check("the stored list is sealed (no note text in the clear)", !raw.Contains("note typed", StringComparison.Ordinal) && !raw.Contains("fixed on B", StringComparison.Ordinal));

        // Tombstones go after 30 days, notes after 90.
        a.Clock.Now = now.AddDays(31);
        await a.Notes.AddAsync("recent");
        Check("a tombstone 31 days old is still sent (kept the whole 90 days, N1: a restored backup must not revive the note)", a.Notes.ForSync().Any(n => n.DeletedAt is not null));
        a.Clock.Now = now.AddDays(91);
        await a.Notes.AddAsync("later");
        Check("a note 91 days old is no longer kept or sent", a.Notes.All.Select(n => n.Text).SequenceEqual(["recent", "later"]) && a.Notes.ForSync().Count == 2);

        await SessionStartChecksAsync(check, now);

        // ---- a device with no id yet ----
        Device lone = NewDevice("lone", null, now);
        await lone.Notes.AddAsync("before the device has an id");
        Check("no device id: nothing is sent and nothing merges in (a note typed now is the device's own for its review)",
            lone.Notes.ForSync().Count == 0 && lone.Notes.Between(now.AddHours(-1), now.AddHours(1)).SequenceEqual(["before the device has an id"]));
        await lone.Notes.MergeAsync([Note(1, "from nowhere", 0, idB, now)]);
        Check("no device id: a received note is not taken yet", lone.Notes.All.Count == 1);
        lone.Id = idA;
        IReadOnlyList<SyncSessionNote> loneFile = lone.Notes.ForSync();
        Check("once it has an id the note typed before it is stamped with it", loneFile.Count == 1 && loneFile[0].By == idA && loneFile[0].EditedAt == loneFile[0].At);

        // ---- notes stored before ADR 87 (id, text, at only) are stamped once, with the session found in the device's own history ----
        Device legacy = NewDevice("legacy", null, now);
        DateTimeOffset oldSession = now.AddHours(-5);
        legacy.Session = (oldSession, profile);
        string legacyJson = JsonSerializer.Serialize(new[]
        {
            new { id = Guid.Parse("10101010-0000-0000-0000-000000000001"), text = "from last week", at = now.AddHours(-4) },
            new { id = Guid.Parse("10101010-0000-0000-0000-000000000002"), text = "second old note", at = now.AddHours(-3) },
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await legacy.Docs.SaveAsync("capture.notes", new { data = Convert.ToBase64String(legacy.Protector.Protect(legacyJson)) });
        legacy.Notes.LoadBlocking();
        Check("legacy: the old notes read, shown as this device's own before they are stamped",
            legacy.Notes.All.Count == 2 && legacy.Notes.Between(now.AddHours(-6), now).Count == 2 && legacy.Notes.ForSync().Count == 0);
        legacy.Id = idA;
        IReadOnlyList<SyncSessionNote> stamped = legacy.Notes.ForSync();
        Check("legacy: stamped once with this device, an edit time of when each was written and the session found", stamped.Count == 2 && stamped.All(n => n.By == idA && n.EditedAt == n.At && n.SessionStart == oldSession && n.ProfileId == profile),
            string.Join(";", stamped.Select(n => $"{n.By}/{n.EditedAt}/{n.SessionStart}")));
        int lookups = legacy.SessionLookups;
        IReadOnlyList<SyncSessionNote> again = legacy.Notes.ForSync();
        Check("legacy: never stamped again (same stamps, no new lookups, nothing raised)", again.SequenceEqual(stamped) && legacy.SessionLookups == lookups && legacy.Raised == 0);
        await legacy.Notes.WhenSaved;
        var reread = new SessionNotesStore(legacy.Docs, legacy.Protector, legacy.Clock) { Self = () => idA };
        reread.LoadBlocking();
        Check("legacy: the stamps are saved (a restart finds them)", reread.ForSync().SequenceEqual(stamped));

        // A file without the part is a different path from an empty list: it never reaches the store (a merge would stamp the notes stored before ADR 87).
        await AbsentPartChecksAsync(check, now);

        // ---- the coordinator: switch, kept copy, QR, old file, sync log ----
        await CoordinatorChecksAsync(check, now);

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    private static async Task SessionStartChecksAsync(Action<string, bool, string> check, DateTimeOffset now)
    {
        void Check(string name, bool ok, string detail = "") => check("ar1a/pc/session start: " + name, ok, detail);
        string dir = DataDirGuard.NewFolder("ar1a-start");
        var clock = new Clock(now);
        var db = new LocalDatabase(dir);
        var docs = new SqliteJsonDocumentStore(db, clock);
        var protector = new DpapiDataProtector();
        var config = new ConfigurationService(new SqliteProfileStore(db, clock), docs, clock);
        var engine = new SessionEngine(clock);
        var sessions = new SessionController(engine, config, clock);
        var tasks = new SessionTasksService(docs, protector, sessions, clock);
        tasks.LoadBlocking();
        Guid self = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a"), profile = Guid.Parse("cccccccc-0000-0000-0000-00000000000c");
        // The real session source the app wires (not a stub): the running real session's start from the checklist, never the phase's.
        var notes = new SessionNotesStore(docs, protector, clock) { Self = () => self, CurrentSession = SessionNotesStore.RunningSessionOf(sessions, tasks) };

        async Task<DateTimeOffset?> NoteStartAsync(string text)
        {
            await notes.AddAsync(text);
            return notes.ForSync().First(note => note.Text == text).SessionStart;
        }

        Check("outside a session a note carries no session start", await NoteStartAsync("before") is null);

        var pomodoro = new PomodoroSettings(TimeSpan.FromMinutes(25), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), 4);
        DateTimeOffset begun = clock.Now;
        engine.StartPomodoro(profile, pomodoro, planning: TimeSpan.FromMinutes(5));
        for (int i = 0; i < 100 && tasks.Current.SessionStart is null; i++)
        {
            await Task.Delay(20);
        }

        Check("the session's checklist holds the real start", tasks.Current.SessionStart == begun, tasks.Current.SessionStart?.ToString() ?? "none");
        clock.Now = begun.AddMinutes(1);
        Check("a note typed while planning carries the session's start and profile", await NoteStartAsync("during planning") == begun);
        clock.Now = begun.AddMinutes(5);
        engine.EndPlanning();
        Check("planning ended: the phase's start moved", sessions.State.PhaseStartedAt == begun.AddMinutes(5), sessions.State.PhaseStartedAt?.ToString() ?? "none");
        clock.Now = begun.AddMinutes(8);
        Check("a note typed after planning ended still carries the session's own start, not the focus phase's", await NoteStartAsync("after planning") == begun);
        clock.Now = begun.AddMinutes(31);
        engine.Tick();
        Check("the Pomodoro moved to a break: the phase's start moved again", sessions.State.Phase == SessionPhase.ShortBreak && sessions.State.PhaseStartedAt > begun.AddMinutes(5), $"{sessions.State.Phase} {sessions.State.PhaseStartedAt}");
        clock.Now = begun.AddMinutes(33);
        Check("a note typed after a Pomodoro phase change still carries the session's own start", await NoteStartAsync("in the break") == begun);
        clock.Now = begun.AddMinutes(60);
        engine.Tick();
        Check("a note typed in the next focus phase still carries the session's own start", await NoteStartAsync("cycle two") == begun);
        Check("every one of them is for the profile that was running", notes.ForSync().Where(note => note.Text is not null && note.SessionStart is not null).All(note => note.ProfileId == profile));
        Check("and the start is written in UTC", notes.ForSync().Where(note => note.SessionStart is not null).All(note => note.SessionStart!.Value.Offset == TimeSpan.Zero));

        engine.EndSession();
        for (int i = 0; i < 100 && tasks.Current.SessionStart is not null; i++)
        {
            await Task.Delay(20);
        }

        clock.Now = begun.AddMinutes(70);
        Check("after the session a note carries no session start", await NoteStartAsync("after") is null);
        engine.StartTest(profile, TimeSpan.FromMinutes(10));
        await Task.Delay(100);
        clock.Now = begun.AddMinutes(72);
        Check("a test session's note carries no session start (test sessions are never synced or matched)", await NoteStartAsync("in a test") is null);
        engine.EndSession();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    private static async Task AbsentPartChecksAsync(Action<string, bool, string> check, DateTimeOffset now)
    {
        void Check(string name, bool ok, string detail = "") => check("ar1a/pc/absent part: " + name, ok, detail);
        string dir = DataDirGuard.NewFolder("ar1a-absent");
        var clock = new Clock(now);
        var db = new LocalDatabase(dir);
        var docs = new SqliteJsonDocumentStore(db, clock);
        var protector = new DpapiDataProtector();
        var config = new ConfigurationService(new SqliteProfileStore(db, clock), docs, clock);
        var sessions = new SessionController(new SessionEngine(clock), config, clock);
        Guid self = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a"), other = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");
        int lookups = 0;
        var notes = new SessionNotesStore(docs, protector, clock) { Self = () => self, SessionOf = _ => { lookups++; return null; } };
        string legacyJson = JsonSerializer.Serialize(new[] { new { id = Guid.Parse("10101010-0000-0000-0000-000000000001"), text = "stored before ADR 87", at = now.AddHours(-3) } }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await docs.SaveAsync("capture.notes", new { data = Convert.ToBase64String(protector.Protect(legacyJson)) });
        notes.LoadBlocking();
        var tasks = new SessionTasksService(docs, protector, sessions, clock);
        tasks.LoadBlocking();
        var sync = new TaskListSync(
            tasks, new PastSettledStore(docs, clock), new AutoSavedTaskStore(docs, protector, clock), new ReceivedTaskHistoryStore(docs, protector, clock),
            new HandoverOutbox(docs, protector, clock), new KeptPastStore(docs, protector, clock), new LaterStore(docs, protector, clock), new ComebackStore(docs, protector, clock),
            () => self, () => "This PC", clock, notes);
        int raised = 0;
        notes.Changed += (_, _) => raised++;
        var card = new SyncDeviceCard(other, "Home PC", SyncDeviceCard.KindPc, "0.1.133", now, [SyncDeviceCard.MethodDrive], false, new Dictionary<Guid, DateTimeOffset>());
        SyncFile Theirs(IReadOnlyList<SyncSessionNote>? list) => new(SyncFile.CurrentFormatVersion, card, [], [], null, [], SessionNotes: list);

        await sync.ReceiveAsync(Theirs(null));
        Check("a file without the part never reaches the notes store (the notes stored before ADR 87 stay unstamped, no lookup, nothing raised)", lookups == 0 && raised == 0 && notes.All.Count == 1, $"lookups={lookups} raised={raised}");
        await sync.ReceiveAsync(Theirs([]));
        Check("an empty list is a real answer and does reach the store (it stamps the old notes), the contrast with the absent part", lookups == 1, $"lookups={lookups}");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    private static async Task CoordinatorChecksAsync(Action<string, bool, string> check, DateTimeOffset now)
    {
        void Check(string name, bool ok, string detail = "") => check("ar1a/sync: " + name, ok, detail);
        string dir = DataDirGuard.NewFolder("ar1a-sync");
        var clock = new Clock(now);
        var db = new LocalDatabase(dir);
        var docs = new SqliteJsonDocumentStore(db, clock);
        var protector = new DpapiDataProtector();
        var config = new ConfigurationService(new SqliteProfileStore(db, clock), docs, clock);
        var sessions = new SessionController(new SessionEngine(clock), config, clock);
        var log = new SqliteActivityLog(db, protector);
        var sleep = new SleepSettingsService(docs, clock, sessions, () => TimeSpan.FromMinutes(10));
        var dayBar = new DayBarSettingsService(docs);
        var daily = new GoalService(docs);
        daily.LoadBlocking();
        var received = new ReceivedDevicesService(docs, clock);
        var identity = new SyncIdentityService(docs, protector, received);
        identity.LoadBlocking();
        await identity.CreateGroupAsync();
        var editTimes = new SyncEditTimesService(config, sleep, dayBar, daily, docs, clock);
        editTimes.LoadBlocking();
        var coordinator = new SyncCoordinator(sessions, config, log, new OmittedSessionsService(docs), new DeletedUsageService(docs), new PrivacySettingsService(docs), sleep, dayBar, daily, docs, new SyncSettingsService(docs, protector), identity, received, editTimes)
        {
            RunInline = true,
        };
        coordinator.LoadBlocking();
        var syncLog = new SyncLog(Path.Combine(dir, "sync.log"), clock);
        coordinator.SyncLogger = syncLog;
        bool share = true;
        coordinator.ShareTaskLists = () => share;

        var notes = new SessionNotesStore(docs, protector, clock) { Self = () => identity.DeviceId };
        var tasks = new SessionTasksService(docs, protector, sessions, clock);
        tasks.LoadBlocking();
        var taskListSync = new TaskListSync(
            tasks, new PastSettledStore(docs, clock), new AutoSavedTaskStore(docs, protector, clock), new ReceivedTaskHistoryStore(docs, protector, clock),
            new HandoverOutbox(docs, protector, clock), new KeptPastStore(docs, protector, clock), new LaterStore(docs, protector, clock), new ComebackStore(docs, protector, clock),
            () => identity.DeviceId, () => "This PC", clock, notes);
        coordinator.DecorateTaskLists = taskListSync.Decorate;
        coordinator.ReceiveTaskLists = taskListSync.ReceiveAsync;
        // The app's own wiring (App.axaml.cs): a note the user added, edited or deleted here asks for a write; receiving never does.
        int writeRequests = 0;
        notes.LocalChanged += (_, _) => coordinator.NotifyHistoryChanged();
        coordinator.OwnDataChanged += (_, _) => writeRequests++;

        MethodInfo build = typeof(SyncCoordinator).GetMethod("BuildOwnFileOnUiThreadAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        MethodInfo accept = typeof(SyncCoordinator).GetMethod("AcceptOnUiThreadAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Task<SyncFile> Build() => (Task<SyncFile>)build.Invoke(coordinator, null)!;
        Task<string?> Accept(byte[] bytes) => (Task<string?>)accept.Invoke(coordinator, [bytes, SyncDeviceCard.MethodDrive, null])!;
        SyncKey key = identity.Key!;

        Guid other = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");
        var card = new SyncDeviceCard(other, "Home PC", SyncDeviceCard.KindPc, "0.1.133", now, [SyncDeviceCard.MethodDrive], false, new Dictionary<Guid, DateTimeOffset>());
        SyncSessionNote theirs = Note(7, "typed on the home PC", -10, other, now);
        SyncFile Theirs(SyncSessionNote[]? list) => new(SyncFile.CurrentFormatVersion, card with { WrittenAt = clock.GetUtcNow() }, [], [], null, [], SessionNotes: list);

        await notes.AddAsync("typed here");
        Check("a local add asks the sync for a write (OwnDataChanged)", writeRequests == 1, $"requests={writeRequests}");
        SyncFile onFile = await Build();
        Check("switch on: this PC's file carries its notes (this device, with the session)", onFile.SessionNotes is { Count: 1 } own && own[0].Text == "typed here" && own[0].By == identity.DeviceId);

        share = false;
        SyncFile offFile = await Build();
        clock.Now = clock.Now.AddMinutes(1);
        string? offAnswer = await Accept(SyncFileCodec.Seal(Theirs([theirs]), key));
        Check("switch off: no notes in this PC's file and another device's notes are not taken", offFile.SessionNotes is null && notes.All.Count == 1 && offAnswer is null, $"answer={offAnswer} count={notes.All.Count}");

        share = true;
        clock.Now = clock.Now.AddMinutes(1);
        string? onAnswer = await Accept(SyncFileCodec.Seal(Theirs([theirs]), key));
        Check("receiving another device's notes asks for no write", writeRequests == 1, $"requests={writeRequests}");
        Check("switch on: another device's notes are merged", onAnswer is null && notes.All.Count == 2 && notes.All.Any(n => n.Text == "typed on the home PC" && n.By == other), $"answer={onAnswer}");
        Check("a received note never shows in this PC's session review", notes.Between(now.AddHours(-2), now.AddHours(2)).SequenceEqual(["typed here"]));

        // An old file (no part) leaves the notes alone: not read as "delete them all".
        clock.Now = clock.Now.AddMinutes(1);
        string? oldAnswer = await Accept(SyncFileCodec.Seal(Theirs(null), key));
        Check("an old file without the part leaves the notes alone", oldAnswer is null && notes.All.Count == 2, $"answer={oldAnswer} count={notes.All.Count}");
        // An empty list is a real answer, but it holds no tombstones, so it deletes nothing either.
        clock.Now = clock.Now.AddMinutes(1);
        await Accept(SyncFileCodec.Seal(Theirs([]), key));
        Check("a file whose part is an empty list deletes nothing", notes.All.Count == 2);

        // A tombstone from the other device removes the text here.
        clock.Now = clock.Now.AddMinutes(1);
        await Accept(SyncFileCodec.Seal(Theirs([theirs.Deleted(clock.GetUtcNow())]), key));
        Check("a tombstone from the other device removes its note here", notes.All.Count == 1 && notes.All[0].Text == "typed here");

        Check("receiving a deletion asks for no write either", writeRequests == 1, $"requests={writeRequests}");
        await notes.EditAsync(notes.All[0].Id, "typed here, fixed");
        await notes.DeleteAsync(notes.All[0].Id);
        Check("a local edit and a local delete each ask for a write", writeRequests == 3, $"requests={writeRequests}");

        // The receipt: a file whose only task part is notes is taken, not refused, when the task model is not wired (before ADR 76's migration).
        MethodInfo receive = typeof(SyncCoordinator).GetMethod("ReceiveSharedListsAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var onlyNotes = Theirs([theirs]);
        var states = await (Task<IReadOnlyDictionary<string, string>>)receive.Invoke(coordinator, [onlyNotes])!;
        Check("receipt: notes merged without a task model read as taken, not refused", states["tasks"] == SyncReceiptParts.Taken, states["tasks"]);
        var withTasks = await (Task<IReadOnlyDictionary<string, string>>)receive.Invoke(coordinator, [onlyNotes with { Labels = [] }])!;
        Check("receipt: a file with task parts but no task model is still refused for them", withTasks["tasks"] == SyncReceiptParts.Refused, withTasks["tasks"]);

        // The stored copy of the received file, the QR file and the sync log carry no note text.
        string kept = (await docs.LoadAsync<JsonElement>("sync.received")).GetRawText();
        Check("kept copy: the stored copy of a received file has no sessionNotes and no note text", !kept.Contains("sessionNotes", StringComparison.Ordinal) && !kept.Contains("typed on the home PC", StringComparison.Ordinal) && kept.Contains(other.ToString("D"), StringComparison.OrdinalIgnoreCase));
        Check("kept copy: SyncCoordinator.KeptCopy drops the part", SyncCoordinator.KeptCopy(Theirs([theirs]), null).SessionNotes is null);
        SyncFile qr = SyncFileBuilder.ForQr(await Build(), TimeZoneInfo.Local);
        string qrText = JsonSerializer.Serialize(qr, SyncJson.Options);
        Check("qr: this PC's QR file carries no notes", qr.SessionNotes is null && !qrText.Contains("typed here", StringComparison.Ordinal) && !qrText.Contains("sessionNotes", StringComparison.Ordinal));
        string logText = File.Exists(Path.Combine(dir, "sync.log")) ? await File.ReadAllTextAsync(Path.Combine(dir, "sync.log")) : string.Empty;
        Check("the sync log carries no note text", !logText.Contains("typed here", StringComparison.Ordinal) && !logText.Contains("typed on the home PC", StringComparison.Ordinal), logText.Length.ToString());
    }
}
