using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AccountabiliBuddy.App.Services;
using AccountabiliBuddy.App.Services.Tasks;
using AccountabiliBuddy.AppChecks.Shared;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Ports;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;

namespace AccountabiliBuddy.AppChecks.Calendar;

/// <summary>
/// M3.3 / M3.4: task export to Google Calendar (ADR 78): what an event carries (title and times only), which tasks are exported, the diff,
/// then the export service against a fake Google (no real Google, no network) and the picked calendar being the account's.
/// </summary>
internal static class TaskCalendarExportChecks
{
    private static readonly TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("Test-8", TimeSpan.FromHours(-8), "Test", "Test");
    private static readonly DateTimeOffset now = new(2026, 11, 11, 15, 0, 0, TimeSpan.FromHours(-8));
    private static readonly Guid self = G(999);
    private static readonly DateOnly due = new(2026, 11, 13);
    private const TaskDateOnlyEvent Timed = TaskDateOnlyEvent.TimedAtNine;
    private static readonly IReadOnlySet<Guid> None = new HashSet<Guid>();

    public static async Task RunAsync()
    {
        MappingTitleAndTimesOnly();
        MappingAtMostFiveOverrides();
        MappingAllDay();
        MappingAnchor();
        WhichTasksAreExported();
        Diff();
        OtherDevicesTasksForgottenNotDeleted();
        DateWithoutTimeIsNineAm();
        PerTaskDefault();
        await ServiceAgainstFakeGoogleAsync();
        await PickedCalendarIsTheAccountsAsync();
    }

    private static Guid G(int n) => Guid.Parse($"aaaaaaaa-0000-0000-0000-{n:D12}");

    private static TaskItem Task0(int n, string title = "Ship the thing") => new(G(n), title, TaskBin.Queued, n, now, now, now, Calendar: true);

    private static TaskReminder R(int n, string rule, DateTimeOffset? at = null) => new(G(500 + n), rule, at);

    // ---------- Mapping: title and times only ----------
    private static void MappingTitleAndTimesOnly()
    {
        TaskItem timed = Task0(1) with
        {
            DueOn = due, DueAt = new TimeOnly(17, 0), Note = "secret note", Tags = ["tagx"], Steps = [new TaskStep(G(900), "secret step")],
            Reminders = [R(1, TaskReminder.AtStart), R(2, TaskReminder.TenMinutesBefore), R(3, TaskReminder.OneHourBefore), R(4, TaskReminder.DayBeforeAtNine)],
        };
        TaskCalendarEvent? e = TaskCalendarMapping.EventFor(timed, zone, Timed);
        Check("timed: event at the due time, 15 min, not all-day, not an anchor",
            e is { IsAllDay: false, IsAnchor: false } && e.Start == new DateTimeOffset(2026, 11, 13, 17, 0, 0, TimeSpan.FromHours(-8)) && e.End == e.Start!.Value.AddMinutes(15));
        Check("timed: overrides are minutes before the start, ascending (0, 10, 60, 1920)",
            e is not null && e.ReminderMinutes.SequenceEqual([0, 10, 60, 1920]) && e.Dropped == 0, e is null ? "" : string.Join(",", e.ReminderMinutes));
        Check("timed: title is the trimmed title", TaskCalendarMapping.EventFor(timed with { Title = "  Ship  " }, zone, Timed)?.Title == "Ship");

        JsonObject body = GoogleCalendarWriter.EventBody(TaskCalendarMapping.EventId(timed.Id), e!);
        string json = body.ToJsonString();
        Check("event JSON: only id, summary, start, end, reminders, transparency, status",
            body.Select(pair => pair.Key).Order().SequenceEqual(new[] { "end", "id", "reminders", "start", "status", "summary", "transparency" }), json);
        Check("event JSON: no note, step or tag text", !json.Contains("secret") && !json.Contains("tagx"), json);
        Check("event JSON: timed start/end as dateTime with offset", body["start"]!["dateTime"]!.GetValue<string>() == "2026-11-13T17:00:00-08:00"
            && body["end"]!["dateTime"]!.GetValue<string>() == "2026-11-13T17:15:00-08:00", json);
        Check("event JSON: popup overrides, no default reminders", body["reminders"]!["useDefault"]!.GetValue<bool>() == false
            && body["reminders"]!["overrides"]!.AsArray().Count == 4 && body["reminders"]!["overrides"]![0]!["method"]!.GetValue<string>() == "popup");
        Check("event id: Google's base32hex alphabet, fixed per task",
            Regex.IsMatch(TaskCalendarMapping.EventId(timed.Id), "^[a-v0-9]{5,1024}$") && TaskCalendarMapping.EventId(timed.Id) == TaskCalendarMapping.EventId(G(1)));

        string sig = TaskCalendarMapping.Signature(e!);
        Check("signature: note, tags and steps don't change it", TaskCalendarMapping.Signature(TaskCalendarMapping.EventFor(timed with { Note = "other", Tags = null, Steps = null }, zone, Timed)!) == sig);
        Check("signature: the title, the due time and the reminders do",
            TaskCalendarMapping.Signature(TaskCalendarMapping.EventFor(timed with { Title = "Renamed" }, zone, Timed)!) != sig
            && TaskCalendarMapping.Signature(TaskCalendarMapping.EventFor(timed with { DueAt = new TimeOnly(18, 0) }, zone, Timed)!) != sig
            && TaskCalendarMapping.Signature(TaskCalendarMapping.EventFor(timed with { Reminders = [R(1, TaskReminder.AtStart)] }, zone, Timed)!) != sig);
    }

    // ---------- Mapping: at most 5 overrides ----------
    private static void MappingAtMostFiveOverrides()
    {
        var many = Enumerable.Range(1, 7).Select(i => R(i, TaskReminder.Absolute, now.AddDays(2).AddMinutes(-i * 30))).ToList();
        TaskItem t = Task0(2) with { DueOn = new DateOnly(2026, 11, 13), DueAt = new TimeOnly(15, 0), Reminders = many };
        TaskCalendarEvent e = TaskCalendarMapping.EventFor(t, zone, Timed)!;
        Check("overrides: at most 5 (the closest to the start), the rest counted as dropped",
            e.ReminderMinutes.SequenceEqual([30, 60, 90, 120, 150]) && e.Dropped == 2, string.Join(",", e.ReminderMinutes));
        TaskItem far = Task0(3) with { DueOn = new DateOnly(2027, 1, 30), DueAt = new TimeOnly(9, 0), Reminders = [R(1, TaskReminder.Absolute, now)] };
        Check("overrides: more than 4 weeks before is dropped (Google's 40320 limit)", TaskCalendarMapping.EventFor(far, zone, Timed) is { ReminderMinutes.Count: 0, Dropped: 1 });
        TaskItem after = Task0(4) with { DueOn = due, DueAt = new TimeOnly(9, 0), Reminders = [R(1, TaskReminder.Absolute, new DateTimeOffset(2026, 11, 13, 10, 0, 0, TimeSpan.FromHours(-8)))] };
        Check("overrides: a reminder after the start can't be carried", TaskCalendarMapping.EventFor(after, zone, Timed) is { ReminderMinutes.Count: 0, Dropped: 1 });
    }

    // ---------- Mapping: all-day ----------
    private static void MappingAllDay()
    {
        TaskItem day = Task0(5) with { DueOn = due, Reminders = [R(1, TaskReminder.DayBeforeAtNine), R(2, TaskReminder.AtStart)] };
        TaskCalendarEvent e = TaskCalendarMapping.EventFor(day, zone, TaskDateOnlyEvent.AllDay)!;
        Check("all-day (setting All-day event): a due date without a time is an all-day event that day", e is { IsAllDay: true, Start: null, End: null, IsAnchor: false } && e.Day == due);
        Check("all-day: 1 day before at 9 AM = 900 min; at start (9 AM on the day) can't be carried",
            e.ReminderMinutes.SequenceEqual([900]) && e.Dropped == 1, string.Join(",", e.ReminderMinutes));
        JsonObject body = GoogleCalendarWriter.EventBody("abx00", e);
        Check("all-day JSON: start date, end the next day, no dateTime",
            body["start"]!["date"]!.GetValue<string>() == "2026-11-13" && body["end"]!["date"]!.GetValue<string>() == "2026-11-14"
            && body["start"]!.AsObject().Count == 1, body.ToJsonString());
    }

    // ---------- Mapping: anchor (reminders, no due date) ----------
    private static void MappingAnchor()
    {
        DateTimeOffset a1 = now.AddHours(2), a2 = now.AddDays(1);
        TaskItem anchor = Task0(6) with { Reminders = [R(1, TaskReminder.Absolute, a1), R(2, TaskReminder.Absolute, a2)] };
        TaskCalendarEvent e = TaskCalendarMapping.EventFor(anchor, zone, Timed)!;
        Check("anchor: a timed 15-min event at the last reminder", e is { IsAnchor: true, IsAllDay: false } && e.Start == a2 && e.End == a2.AddMinutes(15));
        Check("anchor: every reminder still rings at its own time (0 and 1320 min before)", e.ReminderMinutes.SequenceEqual([0, 1320]), string.Join(",", e.ReminderMinutes));
        Check("anchor: relative reminders without a due date give no event", TaskCalendarMapping.EventFor(Task0(7) with { Reminders = [R(1, TaskReminder.AtStart)] }, zone, Timed) is null);
        Check("no due date and no reminders: no event", TaskCalendarMapping.EventFor(Task0(8), zone, Timed) is null);
    }

    // ---------- Which tasks are exported ----------
    private static void WhichTasksAreExported()
    {
        TaskItem t = Task0(9) with { DueOn = due };
        Check("exports: switch on, live, open", TaskCalendarMapping.Exports(t, self));
        Check("exports: switch off (no back-fill)", !TaskCalendarMapping.Exports(t with { Calendar = false }, self));
        Check("exports: finished", !TaskCalendarMapping.Exports(t with { DoneAt = now, Bin = TaskBin.Done }, self));
        Check("exports: deleted / archived (tombstone)", !TaskCalendarMapping.Exports(t.Deleted(now), self));
        Check("exports: kept on another device only", !TaskCalendarMapping.Exports(t with { Devices = [G(77)] }, self));
        Check("exports: kept on this device", TaskCalendarMapping.Exports(t with { Devices = [self] }, self));

        var picked = TaskCalendarMapping.Wanted([t, Task0(10) with { Reminders = [R(1, TaskReminder.Absolute, now.AddHours(1))] }], zone, self, "mine@example.com", Timed);
        Check("wanted: picked calendar takes due-dated tasks; the rest stay in AB Reminders",
            picked[G(9)].CalendarKey == "mine@example.com" && picked[G(10)].CalendarKey == TaskCalendarMapping.AppCalendarKey);
        var plain = TaskCalendarMapping.Wanted([t], zone, self, null, Timed);
        Check("wanted: without the option everything goes to AB Reminders", plain[G(9)].CalendarKey == TaskCalendarMapping.AppCalendarKey);
    }

    // ---------- Diff ----------
    private static void Diff()
    {
        TaskCalendarEvent ev = TaskCalendarMapping.EventFor(Task0(11) with { DueOn = due }, zone, Timed)!;
        TaskCalendarWanted W(string sig, string key = "app") => new(key, ev, sig);
        TaskCalendarRecord Rec(string sig, string key = "app") => new(key, "cal-" + key, "abx", sig);
        var wanted = new Dictionary<Guid, TaskCalendarWanted>
        {
            [G(21)] = W("s1"),             // new -> create
            [G(22)] = W("s2"),             // changed -> update
            [G(23)] = W("s3"),             // same -> nothing
            [G(24)] = W("s4", "picked"),   // moved calendar -> delete + create
        };
        var recorded = new Dictionary<Guid, TaskCalendarRecord>
        {
            [G(22)] = Rec("old"),
            [G(23)] = Rec("s3"),
            [G(24)] = Rec("s4"),
            [G(25)] = Rec("s5"),           // no longer wanted -> delete
        };
        var plan = TaskCalendarDiff.Plan(wanted, recorded, None);
        string Describe(TaskCalendarAction a) => $"{a.Kind}:{a.TaskId.ToString()[^2..]}";
        string got = string.Join(" ", plan.Select(Describe));
        Check("diff: deletes, then updates, then creates; unchanged left alone", got == "Delete:24 Delete:25 Update:22 Create:21 Create:24", got);
        Check("diff: a delete carries the recorded event (only recorded events are touched)",
            plan.Where(a => a.Kind == TaskCalendarActionKind.Delete).All(a => a.Recorded is not null && a.Wanted is null));
        Check("diff: nothing wanted, nothing recorded: no writes", TaskCalendarDiff.Plan(new Dictionary<Guid, TaskCalendarWanted>(), new Dictionary<Guid, TaskCalendarRecord>(), None).Count == 0);
        Check("diff: in step: no writes", TaskCalendarDiff.Plan(new Dictionary<Guid, TaskCalendarWanted> { [G(23)] = W("s3") }, new Dictionary<Guid, TaskCalendarRecord> { [G(23)] = Rec("s3") }, None).Count == 0);
    }

    // ---------- Fix round: tasks kept on other devices are forgotten, not deleted (shared event ids) ----------
    private static void OtherDevicesTasksForgottenNotDeleted()
    {
        Guid otherPc = G(77);
        TaskItem t = Task0(60) with { DueOn = due, DueAt = new TimeOnly(12, 0) };
        var rec = new Dictionary<Guid, TaskCalendarRecord> { [G(60)] = new("app", "abcal", TaskCalendarMapping.EventId(G(60)), "s") };
        IReadOnlyList<TaskCalendarAction> PlanFor(TaskItem task, Guid? me) =>
            TaskCalendarDiff.Plan(TaskCalendarMapping.Wanted([task], zone, me, null, Timed), rec, TaskCalendarMapping.KeptElsewhereIds([task], me, zone, Timed));
        Check("shared: task moved to another PC only -> Forget (no DELETE)", PlanFor(t with { Devices = [otherPc] }, self) is [{ Kind: TaskCalendarActionKind.Forget }]);
        Check("shared: this PC not in a group yet (self null) and the task has devices -> Forget", PlanFor(t with { Devices = [self] }, null) is [{ Kind: TaskCalendarActionKind.Forget }]);
        Check("shared: calendar switch off -> Delete", PlanFor(t with { Calendar = false }, self) is [{ Kind: TaskCalendarActionKind.Delete }]);
        Check("shared: finished -> Delete", PlanFor(t with { Bin = TaskBin.Done, DoneAt = now }, self) is [{ Kind: TaskCalendarActionKind.Delete }]);
        Check("shared: deleted (tombstone) -> Delete", PlanFor(t.Deleted(now), self) is [{ Kind: TaskCalendarActionKind.Delete }]);
        Check("shared: gone from the list entirely -> Delete",
            TaskCalendarDiff.Plan(new Dictionary<Guid, TaskCalendarWanted>(), rec, None) is [{ Kind: TaskCalendarActionKind.Delete }]);
        Check("shared: lost its due date and reminders while kept here -> Delete", PlanFor(t with { DueOn = null, DueAt = null }, self) is [{ Kind: TaskCalendarActionKind.Delete }]);
    }

    // ---------- Item 9: a date without a time is a timed 9:00 AM event by default ----------
    private static void DateWithoutTimeIsNineAm()
    {
        TaskItem day = Task0(70) with { DueOn = due, Reminders = [R(1, TaskReminder.AtStart), R(2, TaskReminder.TenMinutesBefore), R(3, TaskReminder.DayBeforeAtNine)] };
        TaskCalendarEvent e = TaskCalendarMapping.EventFor(day, zone, Timed)!;
        DateTimeOffset nine = new(2026, 11, 13, 9, 0, 0, TimeSpan.FromHours(-8));
        Check("date only (default Timed at 9:00 AM): a 15-min timed event at 9:00 AM", e is { IsAllDay: false, IsAnchor: false } && e.Start == nine && e.End == nine.AddMinutes(15));
        Check("date only (default): same-day reminders go on it (0, 10; day before at 9 = 1440), nothing dropped",
            e.ReminderMinutes.SequenceEqual([0, 10, 1440]) && e.Dropped == 0, string.Join(",", e.ReminderMinutes));
        TaskCalendarEvent all = TaskCalendarMapping.EventFor(day, zone, TaskDateOnlyEvent.AllDay)!;
        Check("date only (All-day event): today's behaviour (same-day overrides dropped and counted)", all.IsAllDay && all.ReminderMinutes.SequenceEqual([900]) && all.Dropped == 2);
        Check("date only: switching the setting changes the signature (same key: update in place)",
            TaskCalendarMapping.Signature(e) != TaskCalendarMapping.Signature(all)
            && TaskCalendarMapping.Wanted([day], zone, self, null, Timed)[G(70)].CalendarKey == TaskCalendarMapping.Wanted([day], zone, self, null, TaskDateOnlyEvent.AllDay)[G(70)].CalendarKey);
        Check("settings: an old document reads as Timed at 9:00 AM",
            JsonSerializer.Deserialize<TaskReminderSettings>("{\"volume\":70}", new JsonSerializerOptions(JsonSerializerDefaults.Web))!.DateOnlyEvent == TaskDateOnlyEvent.TimedAtNine);
        Check("google reason: rate limit and missing scope read from Google's error body",
            GoogleErrorReason.FromBody("{\"error\":{\"code\":403,\"errors\":[{\"reason\":\"rateLimitExceeded\"}]}}") == "rateLimitExceeded"
            && GoogleErrorReason.FromBody("not json") is null);
    }

    // ---------- Per-task default ----------
    private static void PerTaskDefault()
    {
        TaskItem bare = Task0(30) with { Calendar = false };
        TaskItem withReminder = bare with { Reminders = [R(1, TaskReminder.Absolute, now.AddHours(1))] };
        Check("opt-in: first reminder takes the default (Google Calendar)", TaskCalendarOptIn.WithDefault(bare, withReminder, TaskCalendarDestination.GoogleCalendar).Calendar);
        Check("opt-in: first reminder with Nowhere stays off", !TaskCalendarOptIn.WithDefault(bare, withReminder, TaskCalendarDestination.Nowhere).Calendar);
        Check("opt-in: a task that had reminders keeps its switch (no back-fill)",
            !TaskCalendarOptIn.WithDefault(withReminder, withReminder with { DueOn = due }, TaskCalendarDestination.GoogleCalendar).Calendar);
        Check("settings: an old document reads as Google Calendar, no picked calendar",
            JsonSerializer.Deserialize<TaskReminderSettings>("{\"volume\":70}", new JsonSerializerOptions(JsonSerializerDefaults.Web)) is { NewRemindersTo: TaskCalendarDestination.GoogleCalendar, PickedCalendarId: null });
    }

    // ---------- Service against a fake Google ----------
    private static async Task ServiceAgainstFakeGoogleAsync()
    {
        string dir = DataDirGuard.NewFolder("calexport");
        var clock = new Clock(now) { Zone = zone };
        var db = new LocalDatabase(dir);
        var documents = new SqliteJsonDocumentStore(db, clock);
        var protector = new PlainProtector();
        var google = new FakeGoogle();
        var network = new CalendarNetwork(google);
        var endpoints = new GoogleEndpoints(new Uri("https://fake.test/auth"), new Uri("https://fake.test/token"), new Uri("https://fake.test/revoke"), new Uri("https://fake.test/calendar/v3/"));
        var calendars = new CalendarService(documents);
        calendars.LoadBlocking();
        calendars.SaveSettings(new CalendarSettings(5, "client-id", Convert.ToBase64String(protector.Protect("client-secret"))));
        calendars.SaveSource(new CalendarSource("google:1", CalendarSourceKind.Google, "Google · me@example.com", [], Convert.ToBase64String(protector.Protect("refresh-1"))));

        var store = new AccountabiliBuddy.App.Services.Tasks.TaskStore(documents, protector, clock);
        TaskItem opted = Task0(40, "Pay rent") with { DueOn = due, DueAt = new TimeOnly(17, 0), Note = "secret note", Reminders = [R(1, TaskReminder.TenMinutesBefore)] };
        TaskItem notOpted = Task0(41, "Old task") with { DueOn = due, Calendar = false };
        var counts = new TaskMigrationCounts(new Dictionary<string, int>(), new Dictionary<string, int>(), new Dictionary<TaskBin, int>(), 0, 0, 0, 0, 0, 0, 0, 0);
        store.ActivateBlocking(new TaskMigrationResult([new SyncTaskItem(opted, new TaskFieldStamps()), new SyncTaskItem(notOpted, new TaskFieldStamps())], [], [], [], new Dictionary<Guid, string>(), counts),
            new Dictionary<Guid, Guid>());
        var settings = new TaskReminderSettingsService(documents);
        settings.LoadBlocking();
        var export = new TaskCalendarExportService(store, settings, calendars, new GoogleCalendarClient(network, endpoints, clock),
            new GoogleCalendarWriter(network, endpoints), protector, documents, clock, Path.Combine(dir, "tasks-calendar.log"));
        export.LoadBlocking();

        // Existing user: read-only consent only.
        google.Scopes = GoogleCalendarClient.Scope;
        await export.SyncNowAsync();
        Check("service: without the export scope nothing is written and it asks for consent",
            export.NeedsConsent && google.Requests.All(r => r.StartsWith("POST /token")) && export.Records.Count == 0, string.Join(" | ", google.Requests));
        Check("m7t3/allowed: a run without the export scope: not allowed (the assistant's set-up check)", !export.IsAllowed);
        var setupPage = new AccountabiliBuddy.App.ViewModels.TaskExportSetupViewModel(export, settings);
        Check("m7t3/page: Google chosen, not allowed: not set up, says Google needs the OK", !setupPage.IsSetUp && setupPage.IsGoogle && setupPage.HasAccount
            && setupPage.AccountText.Contains("needs your OK"), setupPage.AccountText);
        setupPage.IsNowhere = true;
        await Task.Delay(50);
        Check("m7t3/page: Nowhere picked: saved as Add new reminders to Nowhere, and set up", settings.Current.NewRemindersTo == TaskCalendarDestination.Nowhere && setupPage.IsSetUp);
        setupPage.IsGoogle = true;
        await Task.Delay(50);
        Check("m7t3/page: back to Google: not set up again", settings.Current.NewRemindersTo == TaskCalendarDestination.GoogleCalendar && !setupPage.IsSetUp);

        // Allowed.
        google.Scopes = GoogleCalendarClient.Scope + " " + GoogleCalendarClient.AppCreatedScope;
        google.Requests.Clear();
        var fresh = new TaskCalendarExportService(store, settings, calendars, new GoogleCalendarClient(network, endpoints, clock),
            new GoogleCalendarWriter(network, endpoints), protector, documents, clock, Path.Combine(dir, "tasks-calendar.log"));
        fresh.LoadBlocking();
        export = fresh;
        await export.SyncNowAsync();
        string eventId = TaskCalendarMapping.EventId(G(40));
        Check("service: finds no AB Reminders, makes it, creates the opted-in task's event only",
            google.Requests.SequenceEqual(["POST /token", "GET /calendar/v3/users/me/calendarList", "POST /calendar/v3/calendars", "POST /calendar/v3/calendars/abcal/events"])
            && export.Records.Count == 1 && export.Records[G(40)] is { CalendarId: "abcal" } rec && rec.EventId == eventId && !export.NeedsConsent,
            string.Join(" | ", google.Requests));
        Check("service: the calendar is named AB Reminders", google.Bodies.Any(b => b.Contains("\"summary\":\"AB Reminders\"")));
        Check("m7t3/allowed: a run that saw the consent: allowed, kept in the state document", export.IsAllowed);
        var reread = new TaskCalendarExportService(store, settings, calendars, new GoogleCalendarClient(network, endpoints, clock),
            new GoogleCalendarWriter(network, endpoints), protector, documents, clock, null);
        reread.LoadBlocking();
        Check("m7t3/allowed: read back after a restart", reread.IsAllowed && new AccountabiliBuddy.App.ViewModels.TaskExportSetupViewModel(reread, settings).IsSetUp);
        string sent = google.Bodies.Last();
        Check("service: the event sent carries the title and times, not the note", sent.Contains("Pay rent") && !sent.Contains("secret") && sent.Contains(eventId), sent);
        var probe = new TaskCalendarExportService(store, settings, calendars, new GoogleCalendarClient(network, endpoints, clock),
            new GoogleCalendarWriter(network, endpoints), protector, new SqliteJsonDocumentStore(new LocalDatabase(Path.Combine(dir, "probe")), clock), clock, null);
        probe.LoadBlocking();
        google.Requests.Clear();
        Check("m7rev/allowed: an install that never exported: not known yet", !probe.IsAllowed);
        Check("m7rev/allowed: the page's check asks Google once (a token refresh only) and remembers the OK",
            await probe.CheckAllowedAsync() && probe.IsAllowed && google.Requests.SequenceEqual(["POST /token"]), string.Join(" | ", google.Requests));
        var page10 = new AccountabiliBuddy.App.ViewModels.TaskExportSetupViewModel(probe, settings);
        System.Reflection.FieldInfo changedField = typeof(TaskReminderSettingsService).GetField("Changed", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        int Handlers() => (changedField.GetValue(settings) as Delegate)?.GetInvocationList().Length ?? 0;
        int withPage = Handlers();
        page10.Dispose();
        Check("m7rev/page: Dispose stops following the settings (no leak per assistant opened)", Handlers() == withPage - 1, $"{withPage} -> {Handlers()}");
        Check("service: the reading side leaves AB Reminders out (by its recorded id)", export.IsAppCalendar(new GoogleCalendarEntry("abcal", "AB Reminders", null, false))
            && !export.IsAppCalendar(new GoogleCalendarEntry("me@example.com", "Me", null, true)));
        Check("service: a user's own calendar that is only named AB Reminders is still read", !export.IsAppCalendar(new GoogleCalendarEntry("user-ab", "AB Reminders", null, false)));

        // Nothing changed: no calls.
        google.Requests.Clear();
        await export.SyncNowAsync();
        Check("service: in step: no calls at all", google.Requests.Count == 0, string.Join(" | ", google.Requests));

        // Rename: one PUT.
        await store.ChangeAsync(null, (lists, _, at) => lists with { Tasks = lists.Tasks.Select(i => i.Id == G(40) ? i with { Task = i.Task with { Title = "Pay rent today", EditedAt = at } } : i).ToList() });
        await export.SyncNowAsync();
        Check("service: a new title updates the event (PUT by its id)", google.Requests.SequenceEqual([$"PUT /calendar/v3/calendars/abcal/events/{eventId}"]), string.Join(" | ", google.Requests));

        // Offline: no crash, records kept, a problem shown.
        google.Requests.Clear();
        google.Offline = true;
        await store.ChangeAsync(null, (lists, _, at) => lists with { Tasks = lists.Tasks.Select(i => i.Id == G(40) ? i with { Task = i.Task with { DueAt = new TimeOnly(18, 0), EditedAt = at } } : i).ToList() });
        await export.SyncNowAsync();
        Check("service: offline: no exception, the record stays, a problem is shown", export.Records.ContainsKey(G(40)) && export.Problem is not null, export.Problem ?? "");
        google.Offline = false;
        google.Requests.Clear();
        await export.SyncNowAsync();
        Check("service: back online: the change is written", google.Requests.SequenceEqual([$"PUT /calendar/v3/calendars/abcal/events/{eventId}"]) && export.Problem is null,
            string.Join(" | ", google.Requests));

        // Finished: deleted.
        google.Requests.Clear();
        await store.ChangeAsync(null, (lists, _, at) => lists with { Tasks = lists.Tasks.Select(i => i.Id == G(40) ? i with { Task = i.Task with { Bin = TaskBin.Done, DoneAt = at, EditedAt = at } } : i).ToList() });
        await export.SyncNowAsync();
        Check("service: finishing the task deletes its event and its record", google.Requests.SequenceEqual([$"DELETE /calendar/v3/calendars/abcal/events/{eventId}"]) && export.Records.Count == 0,
            string.Join(" | ", google.Requests));

        // Reopened: the id was used before (Google keeps it as cancelled) -> 409 -> replaced.
        google.Requests.Clear();
        google.ConflictOnInsert = true;
        await store.ChangeAsync(null, (lists, _, at) => lists with { Tasks = lists.Tasks.Select(i => i.Id == G(40) ? i with { Task = i.Task with { Bin = TaskBin.Queued, DoneAt = null, EditedAt = at } } : i).ToList() });
        await export.SyncNowAsync();
        Check("service: an id Google already has (409) is replaced, not duplicated",
            google.Requests.SequenceEqual([$"POST /calendar/v3/calendars/abcal/events", $"PUT /calendar/v3/calendars/abcal/events/{eventId}"]) && export.Records.Count == 1,
            string.Join(" | ", google.Requests));
        google.ConflictOnInsert = false;

        // The user deleted AB Reminders: made again, event written anew.
        google.Requests.Clear();
        google.CalendarGone = true;
        await store.ChangeAsync(null, (lists, _, at) => lists with { Tasks = lists.Tasks.Select(i => i.Id == G(40) ? i with { Task = i.Task with { Title = "Pay rent now", EditedAt = at } } : i).ToList() });
        await export.SyncNowAsync();
        google.CalendarGone = false;
        await export.SyncNowAsync();
        Check("service: AB Reminders deleted by the user: made again and the event written there",
            google.Requests.Contains("POST /calendar/v3/calendars") && export.Records[G(40)].CalendarId == "abcal2", string.Join(" | ", google.Requests));

        // Picked calendar without its consent: stays in AB Reminders.
        google.Requests.Clear();
        await export.SetPickedCalendarAsync("me@example.com");
        await export.SyncNowAsync();
        Check("service: picked calendar without calendar.events: nothing written outside AB Reminders, asks for consent",
            google.Requests.All(r => !r.Contains("me%40example.com") && !r.Contains("me@example.com")) && export.Records[G(40)].CalendarId == "abcal2" && export.Problem is not null
            && export.NeedsConsent,
            string.Join(" | ", google.Requests));

        // With its consent: moved there; option off: deleted there and back to AB Reminders.
        google.Scopes += " " + GoogleCalendarClient.EventsScope;
        var withEvents = new TaskCalendarExportService(store, settings, calendars, new GoogleCalendarClient(network, endpoints, clock),
            new GoogleCalendarWriter(network, endpoints), protector, documents, clock, null);
        withEvents.LoadBlocking();
        google.Requests.Clear();
        await withEvents.SyncNowAsync();
        Check("service: picked calendar with consent: the due-dated task moves there (delete in AB Reminders, create there)",
            google.Requests.Contains($"DELETE /calendar/v3/calendars/abcal2/events/{eventId}") && google.Requests.Contains("POST /calendar/v3/calendars/me%40example.com/events")
            && withEvents.Records[G(40)].CalendarId == "me@example.com", string.Join(" | ", google.Requests));
        google.Requests.Clear();
        await withEvents.SetPickedCalendarAsync(null);
        await withEvents.SyncNowAsync();
        Check("service: option off: the app's event in the picked calendar is deleted, the task back in AB Reminders",
            google.Requests.Contains($"DELETE /calendar/v3/calendars/me%40example.com/events/{eventId}") && withEvents.Records[G(40)].CalendarId == "abcal2",
            string.Join(" | ", google.Requests));

        // ---------- Fix round ----------
        Task Edit(Guid id, Func<TaskItem, TaskItem> change) =>
            store.ChangeAsync(null, (lists, _, at) => lists with { Tasks = lists.Tasks.Select(i => i.Id == id ? i with { Task = change(i.Task) with { EditedAt = at } } : i).ToList() });

        // Item 9: a date without a time -> timed 9:00 AM; switching to All-day updates it in place.
        TaskItem dateOnly = Task0(42, "Dentist") with { DueOn = due, Reminders = [R(9, TaskReminder.AtStart)] };
        await store.ChangeAsync(null, (lists, _, at) => lists with { Tasks = [.. lists.Tasks, new SyncTaskItem(dateOnly, new TaskFieldStamps())] });
        google.Requests.Clear();
        google.Bodies.Clear();
        await withEvents.SyncNowAsync();
        string dateOnlyId = TaskCalendarMapping.EventId(G(42));
        Check("item 9: a date-only task is made as a timed 9:00 AM event with its same-day reminder",
            google.Requests.SequenceEqual(["POST /calendar/v3/calendars/abcal2/events"]) && google.Bodies.Last().Contains("2026-11-13T09:00:00-08:00")
            && google.Bodies.Last().Contains("\"minutes\":0"), string.Join(" | ", google.Requests) + " " + google.Bodies.LastOrDefault());
        google.Requests.Clear();
        google.Bodies.Clear();
        await settings.UpdateAsync(current => current with { DateOnlyEvent = TaskDateOnlyEvent.AllDay });
        await withEvents.SyncNowAsync();
        Check("item 9: switching to All-day event re-exports it in place (PUT, same id, a date)",
            google.Requests.SequenceEqual([$"PUT /calendar/v3/calendars/abcal2/events/{dateOnlyId}"]) && google.Bodies.Last().Contains("\"date\":\"2026-11-13\""),
            string.Join(" | ", google.Requests));
        await settings.UpdateAsync(current => current with { DateOnlyEvent = TaskDateOnlyEvent.TimedAtNine });
        await withEvents.SyncNowAsync();

        // Blocking 1: a task moved to another device only is forgotten, its event left for that device.
        google.Requests.Clear();
        await Edit(G(42), task => task with { Devices = [G(77)] });
        await withEvents.SyncNowAsync();
        Check("blocking 1: task kept on another PC only: no DELETE, no call at all, record dropped",
            google.Requests.Count == 0 && !withEvents.Records.ContainsKey(G(42)) && withEvents.Records.ContainsKey(G(40)), string.Join(" | ", google.Requests));

        // Nit 6: a rate limit 403 waits and retries; nothing is remade.
        google.Requests.Clear();
        google.RateLimitNext = true;
        int madeBefore = google.CalendarsMade;
        await Edit(G(40), task => task with { Title = "Pay rent soon" });
        await withEvents.SyncNowAsync();
        Check("nit 6: rate limit (403 rateLimitExceeded): retry later, 'slow down', AB Reminders kept, nothing made",
            withEvents.Problem?.Contains("slow down") == true && google.CalendarsMade == madeBefore && withEvents.Records[G(40)].CalendarId == "abcal2", withEvents.Problem ?? "");
        await withEvents.SyncNowAsync();
        Check("nit 6: the retry writes it", withEvents.Problem is null && google.Requests.Count(r => r.StartsWith("PUT")) == 2, string.Join(" | ", google.Requests));

        // Blocking 2: a 403 in AB Reminders (not this client's): a fresh one is made, once per backoff cycle.
        google.Requests.Clear();
        google.ForbiddenCalendars.Add("abcal2");
        google.ClaimRefused.Add("abcal2");
        madeBefore = google.CalendarsMade;
        await Edit(G(40), task => task with { Title = "Pay rent later" });
        await withEvents.SyncNowAsync();
        await withEvents.SyncNowAsync();
        Check("blocking 2 / tier 2 (7): 403 in AB Reminders, re-claim refused: forgotten and a new one made, the event written there",
            google.CalendarsMade == madeBefore + 1 && withEvents.Records[G(40)].CalendarId == $"abcal{madeBefore + 1}" && withEvents.Problem is null,
            string.Join(" | ", google.Requests));
        google.Requests.Clear();
        google.ForbidAllApp = true;
        madeBefore = google.CalendarsMade;
        await Edit(G(40), task => task with { Title = "Pay rent whenever" });
        await withEvents.SyncNowAsync();
        await withEvents.SyncNowAsync();
        Check("blocking 2 / nit 4: refused again after remaking: one new calendar, then backoff with a problem (no loop)",
            google.CalendarsMade == madeBefore + 1 && withEvents.Problem?.Contains("refused") == true, $"made {google.CalendarsMade - madeBefore}; {withEvents.Problem}");
        await withEvents.SyncNowAsync();
        Check("blocking 2: at most one new calendar per backoff cycle", google.CalendarsMade == madeBefore + 2, $"made {google.CalendarsMade - madeBefore}");
        google.ForbidAllApp = false;
        await withEvents.SyncNowAsync();
        await withEvents.SyncNowAsync();
        Check("blocking 2: once Google allows it again, written and the problem clears", withEvents.Problem is null && withEvents.Records.ContainsKey(G(40)), withEvents.Problem ?? "");

        // Blocking 2: a found "AB Reminders" is reused only after the claim (PATCH) succeeds.
        await documents.DeleteAsync(TaskCalendarExportService.StateKey);
        google.OwnedAbCalendars.AddRange(["user-ab", "old-ab"]);
        google.ClaimRefused.Add("user-ab");
        google.Requests.Clear();
        madeBefore = google.CalendarsMade;
        var reinstalled = new TaskCalendarExportService(store, settings, calendars, new GoogleCalendarClient(network, endpoints, clock),
            new GoogleCalendarWriter(network, endpoints), protector, documents, clock, null);
        reinstalled.LoadBlocking();
        await reinstalled.SyncNowAsync();
        Check("blocking 2: user's own 'AB Reminders' refused by the claim and skipped; the app's earlier one confirmed and reused",
            google.Requests.Contains("PATCH /calendar/v3/calendars/user-ab") && google.Requests.Contains("PATCH /calendar/v3/calendars/old-ab")
            && google.CalendarsMade == madeBefore && reinstalled.Records[G(40)].CalendarId == "old-ab"
            && !google.Requests.Any(r => r.Contains("/calendars/user-ab/events")), string.Join(" | ", google.Requests));
        await documents.DeleteAsync(TaskCalendarExportService.StateKey);
        google.ClaimRefused.Add("old-ab");
        var reinstalled2 = new TaskCalendarExportService(store, settings, calendars, new GoogleCalendarClient(network, endpoints, clock),
            new GoogleCalendarWriter(network, endpoints), protector, documents, clock, null);
        reinstalled2.LoadBlocking();
        await reinstalled2.SyncNowAsync();
        Check("blocking 2: no candidate passes the claim: a new calendar is made (even with calendar.events granted)",
            google.CalendarsMade == madeBefore + 1 && reinstalled2.Records[G(40)].CalendarId == $"abcal{madeBefore + 1}", string.Join(" | ", google.Requests));
        google.OwnedAbCalendars.Clear();

        // Nit 6: calendar.events taken back while events sit in the picked calendar: they stay recorded, nothing written there.
        await new TaskAccountSettingsService(store).SetPickedCalendarAsync("me@example.com");
        await reinstalled2.SyncNowAsync();
        bool movedThere = reinstalled2.Records[G(40)].CalendarId == "me@example.com";
        google.Scopes = GoogleCalendarClient.Scope + " " + GoogleCalendarClient.AppCreatedScope;
        var revoked = new TaskCalendarExportService(store, settings, calendars, new GoogleCalendarClient(network, endpoints, clock),
            new GoogleCalendarWriter(network, endpoints), protector, documents, clock, null);
        revoked.LoadBlocking();
        google.Requests.Clear();
        await revoked.SetPickedCalendarAsync(null);
        await revoked.SyncNowAsync();
        Check("nit 6: consent taken back, option off: no write to the picked calendar, its record kept for later clean-up, NeedsConsent",
            movedThere && revoked.NeedsConsent && revoked.Records[G(40)].CalendarId == "me@example.com" && !google.Requests.Any(r => r.Contains("me%40example.com")),
            string.Join(" | ", google.Requests));
        google.Scopes += " " + GoogleCalendarClient.EventsScope;
        google.PickedScopeMissing = true;
        await new TaskAccountSettingsService(store).SetPickedCalendarAsync("me@example.com");
        var stale = new TaskCalendarExportService(store, settings, calendars, new GoogleCalendarClient(network, endpoints, clock),
            new GoogleCalendarWriter(network, endpoints), protector, documents, clock, null);
        stale.LoadBlocking();
        await Edit(G(40), task => task with { Title = "Pay rent eventually" });
        await stale.SyncNowAsync();
        Check("nit 6: a 403 insufficientPermissions in the picked calendar: NeedsConsent with the consent text, record kept",
            stale.NeedsConsent && stale.Problem?.Contains("Allow changing") == true && stale.Records[G(40)].CalendarId == "me@example.com", stale.Problem ?? "");
        google.PickedScopeMissing = false;

        // Nit 3: the account disconnected while Google's page was open: not brought back.
        string? allowAnswer = await stale.AllowExportAsync(authorize =>
        {
            Dictionary<string, string> query = authorize.Query.TrimStart('?').Split('&')
                .Select(pair => pair.Split('=', 2)).ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));
            calendars.RemoveSource("google:1");
            _ = Task.Run(async () =>
            {
                using var browser = new HttpClient();
                await browser.GetAsync($"{query["redirect_uri"]}?code=abc&state={Uri.EscapeDataString(query["state"])}");
            });
            return true;
        }, CancellationToken.None);
        Check("nit 3: account disconnected during sign-in: refused, not re-added",
            allowAnswer?.Contains("disconnected") == true && calendars.Sources.All(source => source.Id != "google:1"), allowAnswer ?? "(null)");

        string log = File.Exists(Path.Combine(dir, "tasks-calendar.log")) ? File.ReadAllText(Path.Combine(dir, "tasks-calendar.log")) : "";
        Check("log: counts and codes only (no titles)", log.Length > 0 && !log.Contains("Pay rent") && !log.Contains("secret"), log);
    }

    // ---------- M3.4: the picked calendar is the account's ----------
    private static async Task PickedCalendarIsTheAccountsAsync()
    {
        string dir2 = DataDirGuard.NewFolder("calexport2");
        Guid pcA = Guid.Parse("11111111-0000-0000-0000-000000000001");
        Guid pcB = Guid.Parse("22222222-0000-0000-0000-000000000002");
        var clock2 = new Clock(now) { Zone = zone };
        var db2 = new LocalDatabase(dir2);
        var documents2 = new SqliteJsonDocumentStore(db2, clock2);
        var protector2 = new PlainProtector();
        var google2 = new FakeGoogle { Scopes = GoogleCalendarClient.Scope + " " + GoogleCalendarClient.AppCreatedScope };
        var network2 = new CalendarNetwork(google2);
        var endpoints2 = new GoogleEndpoints(new Uri("https://fake.test/auth"), new Uri("https://fake.test/token"), new Uri("https://fake.test/revoke"), new Uri("https://fake.test/calendar/v3/"));
        var calendars2 = new CalendarService(documents2);
        calendars2.LoadBlocking();
        calendars2.SaveSettings(new CalendarSettings(5, "client-id", Convert.ToBase64String(protector2.Protect("client-secret"))));
        calendars2.SaveSource(new CalendarSource("google:1", CalendarSourceKind.Google, "Google · me@example.com", [], Convert.ToBase64String(protector2.Protect("refresh-1"))));
        // This is PC B. One due-dated task, one without a due date (reminder only: always AB Reminders).
        var storeB = new AccountabiliBuddy.App.Services.Tasks.TaskStore(documents2, protector2, clock2) { SelfId = () => pcB };
        TaskItem dueTask = Task0(60, "File taxes") with { DueOn = due, DueAt = new TimeOnly(10, 0) };
        TaskItem anchorTask = Task0(61, "Call back") with { Reminders = [R(61, TaskReminder.Absolute, now.AddDays(1))] };
        var counts2 = new TaskMigrationCounts(new Dictionary<string, int>(), new Dictionary<string, int>(), new Dictionary<TaskBin, int>(), 0, 0, 0, 0, 0, 0, 0, 0);
        storeB.ActivateBlocking(new TaskMigrationResult([new SyncTaskItem(dueTask, new TaskFieldStamps()), new SyncTaskItem(anchorTask, new TaskFieldStamps())], [], [], [],
            new Dictionary<Guid, string>(), counts2), new Dictionary<Guid, Guid>());
        var settingsB = new TaskReminderSettingsService(documents2);
        settingsB.LoadBlocking();
        var accountB = new TaskAccountSettingsService(storeB);
        string logB = Path.Combine(dir2, "tasks-calendar.log");
        TaskCalendarExportService NewExport() => new(storeB, settingsB, calendars2, new GoogleCalendarClient(network2, endpoints2, clock2),
            new GoogleCalendarWriter(network2, endpoints2), protector2, documents2, clock2, logB, accountB);

        var exportB = NewExport();
        exportB.LoadBlocking();
        await exportB.SyncNowAsync();
        string dueEvent = TaskCalendarMapping.EventId(G(60));
        Check("M3.4: before any pick both tasks go to AB Reminders", exportB.Records.Count == 2 && exportB.Records.Values.All(r => r.CalendarId == "abcal"));

        // PC A (which has calendar.events) picks a calendar: it reaches B through the sync file's part.
        var fileFromA = new SyncFile(1, new SyncDeviceCard(pcA, "PC A", "pc", "1", now, [], false, new Dictionary<Guid, DateTimeOffset>()), [], [], null, [],
            TaskAccountSettings: new SyncTaskAccountSettings(null, null, "me@example.com", new TaskFieldStamp(now, pcA)));
        await storeB.MergeFileAsync(fileFromA);
        google2.Requests.Clear();
        await exportB.SyncNowAsync();
        Check("M3.4: B without calendar.events, pick made on A: nothing written (only read) in the picked calendar or added to AB Reminders",
            accountB.PickedCalendarId == "me@example.com" && !google2.Requests.Any(r => r.Contains("me%40example.com") && !r.StartsWith("GET")) && !google2.Requests.Any(r => r.StartsWith("POST") && r.Contains("/events")),
            string.Join(" | ", google2.Requests));
        Check("M3.4: B deletes its own AB Reminders event for the due-dated task (no second event); the other task stays",
            google2.Requests.Contains($"DELETE /calendar/v3/calendars/abcal/events/{dueEvent}") && !exportB.Records.ContainsKey(G(60))
            && exportB.Records.TryGetValue(G(61), out TaskCalendarRecord? kept) && kept.CalendarId == "abcal", string.Join(" | ", google2.Requests));
        Check("M3.4: B says why, without asking for consent as if it were its own pick", exportB.Problem?.Contains("another device") == true && !exportB.NeedsConsent, exportB.Problem ?? "");
        google2.Requests.Clear();
        await Edit2(G(60), task => task with { Title = "File taxes today" });
        await exportB.SyncNowAsync();
        Check("M3.4: a later change of the task still adds it nowhere from B", !google2.Requests.Any(r => r.Contains("/events")), string.Join(" | ", google2.Requests));
        string logText = File.ReadAllText(logB);
        Check("M3.4: logged once, counts only", logText.Split('\n').Count(line => line.Contains("picked calendar chosen on another device")) == 1
            && !logText.Contains("taxes") && !logText.Contains("me@example.com"), logText);

        // Consent given on B: it writes the task there too, with the shared id (one event in the picked calendar).
        google2.Scopes += " " + GoogleCalendarClient.EventsScope;
        var withConsent = NewExport();
        withConsent.LoadBlocking();
        google2.Requests.Clear();
        await withConsent.SyncNowAsync();
        Check("M3.4: with its own consent B writes the due-dated task in the picked calendar (the shared event id)",
            google2.Requests.Contains("POST /calendar/v3/calendars/me%40example.com/events") && withConsent.Records[G(60)] is { CalendarId: "me@example.com" } r60 && r60.EventId == dueEvent
            && withConsent.Problem is null, string.Join(" | ", google2.Requests));

        // The account's pick changes (on A): B moves the event it made (delete there, create in the new one).
        await storeB.MergeFileAsync(fileFromA with { TaskAccountSettings = new SyncTaskAccountSettings(null, null, "work@example.com", new TaskFieldStamp(now.AddMinutes(1), pcA)) });
        google2.Requests.Clear();
        await withConsent.SyncNowAsync();
        Check("M3.4: a new account pick moves B's own event (delete in the old calendar, create in the new)",
            google2.Requests.Contains($"DELETE /calendar/v3/calendars/me%40example.com/events/{dueEvent}") && google2.Requests.Contains("POST /calendar/v3/calendars/work%40example.com/events")
            && withConsent.Records[G(60)].CalendarId == "work@example.com", string.Join(" | ", google2.Requests));

        // Picked here, consent taken back: as before (records kept, waits, asks for consent).
        await accountB.SetPickedCalendarAsync("me@example.com");
        google2.Scopes = GoogleCalendarClient.Scope + " " + GoogleCalendarClient.AppCreatedScope;
        var revokedB = NewExport();
        revokedB.LoadBlocking();
        google2.Requests.Clear();
        await revokedB.SyncNowAsync();
        Check("M3.4: pick made on this PC without consent: its event stays where it is, nothing written, NeedsConsent",
            accountB.PickedCalendarBy == pcB && revokedB.NeedsConsent && revokedB.Records[G(60)].CalendarId == "work@example.com" && !google2.Requests.Any(r => r.Contains("/events")),
            string.Join(" | ", google2.Requests));

        // ---------- Round 2 ----------
        var extraDirs = new List<string>();
        async Task<(AccountabiliBuddy.App.Services.Tasks.TaskStore Store, TaskCalendarExportService Export, FakeGoogle Google, Clock Clock, CalendarService Calendars, SqliteJsonDocumentStore Docs)> FreshPc(
            Guid me, string scopes, bool withSecret = true)
        {
            string d = DataDirGuard.NewFolder("calexport-pc");
            extraDirs.Add(d);
            var c = new Clock(now) { Zone = zone };
            var docs = new SqliteJsonDocumentStore(new LocalDatabase(d), c);
            var prot = new PlainProtector();
            var g = new FakeGoogle { Scopes = scopes };
            var net = new CalendarNetwork(g);
            var cals = new CalendarService(docs);
            cals.LoadBlocking();
            cals.SaveSettings(new CalendarSettings(5, "client-id", withSecret ? Convert.ToBase64String(prot.Protect("client-secret")) : null));
            cals.SaveSource(new CalendarSource("google:1", CalendarSourceKind.Google, "Google · me@example.com", [], Convert.ToBase64String(prot.Protect("refresh-1"))));
            var st = new AccountabiliBuddy.App.Services.Tasks.TaskStore(docs, prot, c) { SelfId = () => me };
            st.ActivateBlocking(new TaskMigrationResult([new SyncTaskItem(dueTask, new TaskFieldStamps())], [], [], [], new Dictionary<Guid, string>(), counts2), new Dictionary<Guid, Guid>());
            var rs = new TaskReminderSettingsService(docs);
            rs.LoadBlocking();
            var ex = new TaskCalendarExportService(st, rs, cals, new GoogleCalendarClient(net, endpoints2, c), new GoogleCalendarWriter(net, endpoints2), prot, docs, c, null,
                new TaskAccountSettingsService(st));
            ex.LoadBlocking();
            await ex.SyncNowAsync();
            return (st, ex, g, c, cals, docs);
        }

        string readOnlyAndApp = GoogleCalendarClient.Scope + " " + GoogleCalendarClient.AppCreatedScope;
        SyncFile PickFromA(DateTimeOffset at) => fileFromA with { TaskAccountSettings = new SyncTaskAccountSettings(null, null, "me@example.com", new TaskFieldStamp(at, pcA)) };

        // 5a: a pick only adopted at the upgrade (stamp AdoptedAt, by A) is not "picked elsewhere": B keeps its AB Reminders event.
        var pcC = await FreshPc(pcB, readOnlyAndApp);
        await pcC.Store.MergeFileAsync(PickFromA(SyncTaskAccountSettings.AdoptedAt));
        pcC.Google.Requests.Clear();
        await pcC.Export.SyncNowAsync();
        Check("round 2 (5a): adopted pick from another PC: no DELETE of this PC's AB Reminders event; it waits for consent like its own pick",
            pcC.Export.Records[G(60)].CalendarId == "abcal" && !pcC.Google.Requests.Any(r => r.StartsWith("DELETE")) && pcC.Export.NeedsConsent,
            string.Join(" | ", pcC.Google.Requests));

        // 5b: a real pick from A, but A never wrote the event: B keeps its own until a read shows it in the picked calendar.
        var pcD = await FreshPc(pcB, readOnlyAndApp);
        await pcD.Store.MergeFileAsync(PickFromA(now));
        pcD.Google.MissingEvents.Add("me@example.com");
        pcD.Google.Requests.Clear();
        await pcD.Export.SyncNowAsync();
        Check("round 2 (5b): picked elsewhere, event not in the picked calendar: read first, no DELETE, AB Reminders event kept",
            pcD.Google.Requests.Contains($"GET /calendar/v3/calendars/me%40example.com/events/{dueEvent}") && !pcD.Google.Requests.Any(r => r.StartsWith("DELETE"))
            && pcD.Export.Records[G(60)].CalendarId == "abcal", string.Join(" | ", pcD.Google.Requests));
        pcD.Google.Requests.Clear();
        await pcD.Export.SyncNowAsync();
        await pcD.Export.SyncNowAsync();
        Check("tier 2 (2): within the per-task wait (10 min) no further read is made, however many runs",
            pcD.Google.EventReads == 0 && pcD.Export.Records[G(60)].CalendarId == "abcal", string.Join(" | ", pcD.Google.Requests));
        pcD.Clock.Now = now.AddMinutes(11);
        await pcD.Export.SyncNowAsync();
        Check("tier 2 (2): after 10 min one read again; still missing: the next wait doubles (no read at +25 min)",
            pcD.Google.EventReads == 1, string.Join(" | ", pcD.Google.Requests));
        pcD.Clock.Now = now.AddMinutes(25);
        await pcD.Export.SyncNowAsync();
        bool noReadAt25 = pcD.Google.EventReads == 1;
        pcD.Clock.Now = now.AddMinutes(32);
        pcD.Google.MissingEvents.Clear();
        pcD.Google.Requests.Clear();
        await pcD.Export.SyncNowAsync();
        Check("tier 2 (2): the doubled wait (20 min) holds, then the read finds it", noReadAt25 && pcD.Google.EventReads == 1, string.Join(" | ", pcD.Google.Requests));
        Check("round 2 (5b): once the picked calendar has it, this PC's AB Reminders copy is deleted",
            pcD.Google.Requests.Contains($"DELETE /calendar/v3/calendars/abcal/events/{dueEvent}") && !pcD.Export.Records.ContainsKey(G(60)), string.Join(" | ", pcD.Google.Requests));

        // M3 cleanup 6: while the picked calendar doesn't show the event, the delete is looked at again by itself, a few times per hour at most.
        var pcR = await FreshPc(pcB, readOnlyAndApp);
        await pcR.Store.MergeFileAsync(PickFromA(now));
        pcR.Google.MissingEvents.Add("me@example.com");
        int retriesAfterFirst = pcR.Export.ConfirmRetriesScheduled;
        await pcR.Export.SyncNowAsync();
        Check("cleanup 6: an unconfirmed delete schedules a retry", retriesAfterFirst + 1 <= pcR.Export.ConfirmRetriesScheduled && pcR.Export.ConfirmRetriesScheduled >= 1);
        for (int i = 0; i < 6; i++)
        {
            await pcR.Export.SyncNowAsync();
        }

        Check("cleanup 6: at most 3 per hour", pcR.Export.ConfirmRetriesScheduled == 3, pcR.Export.ConfirmRetriesScheduled.ToString());
        pcR.Google.MissingEvents.Clear();
        pcR.Clock.Now = now.AddMinutes(11);
        await pcR.Export.SyncNowAsync();
        Check("cleanup 6: confirmed -> deleted, no further retry needed", !pcR.Export.Records.ContainsKey(G(60)));

        // 7: "Sync task lists" off: another device's pick is ignored here.
        var pcE = await FreshPc(pcB, readOnlyAndApp);
        pcE.Export.SharesTaskLists = () => false;
        await pcE.Store.MergeFileAsync(PickFromA(now));
        pcE.Google.Requests.Clear();
        await pcE.Export.SyncNowAsync();
        Check("round 2 (7): task lists not shared: the other device's pick is ignored (event stays in AB Reminders, no call)",
            pcE.Google.Requests.Count == 0 && pcE.Export.Records[G(60)].CalendarId == "abcal" && pcE.Export.Problem is null && !pcE.Export.NeedsConsent,
            string.Join(" | ", pcE.Google.Requests));

        // 2: a claim refused as "insufficient scope" means "not ours": a new calendar is made, no write to the found one.
        var pcG = await FreshPcWithOwned(pcB);
        Check("round 2 (2): claim refused with insufficientPermissions: a new AB Reminders is made, the found one never written",
            pcG.Export.Records[G(60)].CalendarId == "abcal" && pcG.Google.Requests.Contains("PATCH /calendar/v3/calendars/foreign-ab")
            && pcG.Google.Requests.Contains("POST /calendar/v3/calendars") && !pcG.Google.Requests.Any(r => r.Contains("foreign-ab/events")),
            string.Join(" | ", pcG.Google.Requests));

        // 3: a PC with no record of AB Reminders hides it by name + the app's description, and still reads a user's same-name calendar.
        var noRecord = await FreshPc(pcB, GoogleCalendarClient.Scope);
        Check("round 2 (3): no record here: the app's calendar is hidden by its description",
            noRecord.Export.IsAppCalendar(new GoogleCalendarEntry("someid", "AB Reminders", null, false, GoogleCalendarWriter.AppCalendarDescription)));
        Check("round 2 (3): no record here: a user's calendar named AB Reminders without it is still read",
            !noRecord.Export.IsAppCalendar(new GoogleCalendarEntry("userid", "AB Reminders", null, false, "my stuff")));

        // 6: choosing the value the account already holds with only the adopted stamp restamps it; a real stamp is left alone.
        var adoptedOnly = TaskAccountSettingsEdits.Adopted(null, null, "me@example.com", pcA);
        var chosen = TaskAccountSettingsEdits.WithPickedCalendar(adoptedOnly, "me@example.com", now, pcB);
        Check("round 2 (6): same value over an adopted stamp is stamped now by this device",
            chosen.PickedCalendarStamp is { } st6 && st6.At == now && st6.By == pcB && chosen.PickedCalendarId == "me@example.com");
        Check("round 2 (6): same value over a real stamp changes nothing", TaskAccountSettingsEdits.WithPickedCalendar(chosen, "me@example.com", now.AddMinutes(5), pcA) == chosen);
        var viewAdopted = TaskAccountSettingsEdits.Adopted(null, G(5), null, pcA);
        Check("round 2 (6): the default view too", TaskAccountSettingsEdits.WithDefaultView(viewAdopted, G(5), now, pcB).DefaultViewStamp?.At == now);

        // Tier 2 (1): the app's task events are never read back as calendar events, in any calendar.
        Check("tier 2 (1): task event ids are recognised (and only those)",
            TaskCalendarMapping.IsTaskEventId(TaskCalendarMapping.EventId(G(60))) && !TaskCalendarMapping.IsTaskEventId("abc")
            && !TaskCalendarMapping.IsTaskEventId(TaskCalendarMapping.EventId(G(60)) + "_20261113T100000Z") && !TaskCalendarMapping.IsTaskEventId("7h3kq1u2l0m5n6o7p8q9r0s1t2u3v4a5b6")
            && !TaskCalendarMapping.IsTaskEventId("AB" + G(60).ToString("N")));
        var reader = await FreshPc(pcB, GoogleCalendarClient.Scope);
        reader.Calendars.SaveSource(new CalendarSource("google:1", CalendarSourceKind.Google, "Google · me@example.com",
            [new CalendarInfo("google:1|me@example.com", "Me", "#2563EB")], reader.Calendars.Sources.First(source => source.Id == "google:1").ProtectedSecret));
        reader.Google.ListedEvents.Add($"{{\"id\":\"{TaskCalendarMapping.EventId(G(60))}\",\"summary\":\"lunch\",\"start\":{{\"dateTime\":\"2026-11-13T12:00:00-08:00\"}},\"end\":{{\"dateTime\":\"2026-11-13T12:15:00-08:00\"}}}}");
        reader.Google.ListedEvents.Add("{\"id\":\"usermeeting1\",\"summary\":\"Standup\",\"start\":{\"dateTime\":\"2026-11-13T09:00:00-08:00\"},\"end\":{\"dateTime\":\"2026-11-13T09:15:00-08:00\"}}");
        var calendarSync = new CalendarSyncService(reader.Calendars, new CalendarNetwork(reader.Google), new GoogleCalendarClient(new CalendarNetwork(reader.Google), endpoints2, reader.Clock),
            new PlainProtector(), reader.Clock);
        await calendarSync.RefreshAllAsync();
        var readIds = reader.Calendars.AllEvents().Select(item => item.Id).ToList();
        Check("tier 2 (1): reading a calendar drops the app's task events (even titled \"lunch\") and keeps the user's",
            readIds.Contains("usermeeting1") && !readIds.Contains(TaskCalendarMapping.EventId(G(60))), string.Join(",", readIds) + " | " + string.Join(" | ", reader.Google.Requests));

        // Tier 2 (6): no client secret: the real cause is shown and no retry is scheduled.
        var noSecret = await FreshPc(pcB, readOnlyAndApp, withSecret: false);
        var retryWait = typeof(TaskCalendarExportService).GetField("_retryWait", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        Check("tier 2 (6): missing client secret: says so, no backoff retry, no call",
            noSecret.Export.Problem?.Contains("client ID and secret are missing") == true && retryWait.GetValue(noSecret.Export) is null && noSecret.Google.Requests.Count == 0,
            (noSecret.Export.Problem ?? "") + " | " + string.Join(" | ", noSecret.Google.Requests));

        // Tier 2 (7): a 403 on an AB Reminders delete keeps the records; a re-claim that succeeds keeps the calendar.
        var pcH = await FreshPc(pcB, readOnlyAndApp);
        pcH.Google.ForbiddenCalendars.Add("abcal");
        await pcH.Store.ChangeAsync(null, (lists, _, at) => lists with { Tasks = lists.Tasks.Select(i => i.Id == G(60) ? i with { Task = i.Task with { Bin = TaskBin.Done, DoneAt = at, EditedAt = at } } : i).ToList() });
        await pcH.Export.SyncNowAsync();
        Check("tier 2 (7): 403 (not scope, not rate limit) on deleting an AB Reminders event: its record and the calendar are kept",
            pcH.Export.Records.ContainsKey(G(60)) && pcH.Export.Problem?.Contains("refused") == true && pcH.Google.CalendarsMade == 1, pcH.Export.Problem ?? "");
        pcH.Google.ForbiddenCalendars.Clear();
        pcH.Google.Requests.Clear();
        await pcH.Export.SyncNowAsync();
        Check("tier 2 (7): next run re-claims it (still the app's), then the delete goes through; no new calendar",
            pcH.Google.Requests.Contains("PATCH /calendar/v3/calendars/abcal") && pcH.Google.Requests.Contains($"DELETE /calendar/v3/calendars/abcal/events/{dueEvent}")
            && !pcH.Export.Records.ContainsKey(G(60)) && pcH.Google.CalendarsMade == 1, string.Join(" | ", pcH.Google.Requests));

        // 4: the reminder documents are classified.
        Check("round 2 (4): reminder settings are a device setting; export, missed and volume restore are state",
            AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.Unclassified(["tasks.reminderSettings", "tasks.calendarExport", "tasks.reminderMissed", "tasks.volumeRestore"]).Count == 0
            && AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.IsDevice("tasks.reminderSettings")
            && new[] { "tasks.calendarExport", "tasks.reminderMissed", "tasks.volumeRestore" }.All(AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.StateKeys.Contains));

        async Task<(AccountabiliBuddy.App.Services.Tasks.TaskStore Store, TaskCalendarExportService Export, FakeGoogle Google)> FreshPcWithOwned(Guid me)
        {
            string d = DataDirGuard.NewFolder("calexport-pc");
            extraDirs.Add(d);
            var c = new Clock(now) { Zone = zone };
            var docs = new SqliteJsonDocumentStore(new LocalDatabase(d), c);
            var prot = new PlainProtector();
            var g = new FakeGoogle { Scopes = readOnlyAndApp + " " + GoogleCalendarClient.EventsScope };
            g.OwnedAbCalendars.Add("foreign-ab");
            g.ClaimMissingScope.Add("foreign-ab");
            var net = new CalendarNetwork(g);
            var cals = new CalendarService(docs);
            cals.LoadBlocking();
            cals.SaveSettings(new CalendarSettings(5, "client-id", Convert.ToBase64String(prot.Protect("client-secret"))));
            cals.SaveSource(new CalendarSource("google:1", CalendarSourceKind.Google, "Google · me@example.com", [], Convert.ToBase64String(prot.Protect("refresh-1"))));
            var st = new AccountabiliBuddy.App.Services.Tasks.TaskStore(docs, prot, c) { SelfId = () => me };
            st.ActivateBlocking(new TaskMigrationResult([new SyncTaskItem(dueTask, new TaskFieldStamps())], [], [], [], new Dictionary<Guid, string>(), counts2), new Dictionary<Guid, Guid>());
            var rs = new TaskReminderSettingsService(docs);
            rs.LoadBlocking();
            var ex = new TaskCalendarExportService(st, rs, cals, new GoogleCalendarClient(net, endpoints2, c), new GoogleCalendarWriter(net, endpoints2), prot, docs, c, null,
                new TaskAccountSettingsService(st));
            ex.LoadBlocking();
            await ex.SyncNowAsync();
            return (st, ex, g);
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (string extra in extraDirs)
        {
            try { Directory.Delete(extra, true); } catch (IOException) { }
        }

        Task Edit2(Guid id, Func<TaskItem, TaskItem> change) =>
            storeB.ChangeAsync(null, (lists, _, at) => lists with { Tasks = lists.Tasks.Select(i => i.Id == id ? i with { Task = change(i.Task) with { EditedAt = at } } : i).ToList() });
    }
}
