using AccountabiliBuddy.App.ViewModels;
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
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using G = AccountabiliBuddy.Core.Goals;
using GS = AccountabiliBuddy.App.Services.Goals;
using System.Text.Json;

namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>
/// ST2 (screen-time goal source v2, PC): counting from this PC's own activity history per kind, the derived entries it writes (own id only, no
/// churn, no group = none), the sum over the counted devices, the editor (guess, chip, pick list, device picker), and that no app, process or
/// site name leaves the PC. Own temp databases (real SqliteActivityLog), one shared clock.
/// </summary>
internal static class ScreenTimeSourceAppChecks
{
    static readonly Guid IdA = Guid.Parse("a0000000-0000-0000-0000-0000000000a2");
    static readonly Guid IdB = Guid.Parse("b0000000-0000-0000-0000-0000000000b2");
    static readonly Guid IdC = Guid.Parse("c0000000-0000-0000-0000-0000000000c2");

    // Names seeded in the history. "zzsecretapp" and "secret-seen.example.org" are in no rule: they must reach no goal entry and no sync file.
    const string SecretApp = "zzsecretapp";
    const string SecretSite = "secret-seen.example.org";

    public static async Task RunAsync(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("st2/" + name, ok, detail);
        SyncKey key = SyncKey.FromSecret(Enumerable.Range(31, SyncKey.SecretBytes).Select(i => (byte)i).ToArray());
        var clk = new Clock(new DateTimeOffset(2026, 11, 16, 15, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 11, 16, 15, 0, 0))));
        DateOnly today = DateOnly.FromDateTime(clk.Now.LocalDateTime);
        using var a = new GoalHistoryDevice("SA", IdA, clk, key);
        using var b = new GoalHistoryDevice("SB", IdB, clk, key);
        var protector = new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector();
        var logA = new SqliteActivityLog(a.D.Db, protector);
        var logB = new SqliteActivityLog(b.D.Db, protector);

        DateTimeOffset At(int daysAgo, int hour, int minute = 0)
        {
            DateTime local = today.AddDays(-daysAgo).ToDateTime(new TimeOnly(hour, minute));
            return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        }

        async Task Seg(SqliteActivityLog log, string process, string? url, DateTimeOffset start, int minutes)
        {
            await log.RecordSegmentAsync(new ActivitySegment(start, start.AddMinutes(minutes), "m1", process, "title", url, Classification.Unknown, null, false));
        }

        // ---- A's history. Today: chrome 20 min on youtube, 6 on music.youtube, 10 on another site, 5 outside a site; Code 40; Discord 15; the secret app 12 and a secret site 7.
        await Seg(logA, "chrome", "https://www.youtube.com/watch?v=1", At(0, 9), 20);
        await Seg(logA, "chrome", "https://music.youtube.com/x", At(0, 9, 30), 6);
        await Seg(logA, "chrome", "https://news.example.com/a", At(0, 10), 10);
        await Seg(logA, "chrome", null, At(0, 10, 30), 5);
        await Seg(logA, "chrome", "https://" + SecretSite + "/p", At(0, 10, 40), 7);
        await Seg(logA, "Code", null, At(0, 11), 40);
        await Seg(logA, "Discord", null, At(0, 12), 15);
        await Seg(logA, SecretApp, null, At(0, 13), 12);
        // Yesterday: Code 30, chrome on youtube 10. Four days ago: Code 8. Two days ago: nothing logged at all.
        await Seg(logA, "Code", null, At(1, 9), 30);
        await Seg(logA, "chrome", "https://www.youtube.com/watch?v=2", At(1, 10), 10);
        await Seg(logA, "Code", null, At(4, 9), 8);

        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Discord"] = "Chatty", ["youtube.com"] = "YouTube" };
        var deleted = new List<UsageDeletion>();
        Func<string, string> nameFor = name => names.TryGetValue(name, out string? shown) ? shown : name;
        var source = new GS.GoalScreenTimeSource(logA, () => deleted, nameFor, clk);
        DateOnly from = today.AddDays(-6);
        await source.RefreshAsync(from, today);
        Check("source: loaded after a refresh, nothing needed without a goal", source.IsLoaded && source.LoadedFrom == from && source.DaysNeededFrom([], IdA, today) is null);

        G.Goal ScreenGoal(Guid id, string name, IReadOnlyList<G.GoalSourceRule> rules)
            => new(id, GS.GoalDefaults.WorkAreaId, name, "monitor", "#2E7D6B", G.GoalKind.Time, new G.GoalTarget(G.GoalPeriod.Day, 60, G.GoalUnit.Minutes), rules, clk.Now.AddDays(-20), 5, clk.Now.AddDays(-20));
        G.GoalSourceRule Rule(params G.GoalAppMatch[] apps) => new(Guid.NewGuid(), G.GoalSourceType.ScreenTime, ScreenDirection: G.GoalDirection.AtMost, Apps: apps, CreatedOn: IdA);
        double Day(IEnumerable<G.GoalAppMatch> apps, DateOnly day)
        {
            G.Goal goal = ScreenGoal(Guid.NewGuid(), "x", [Rule([.. apps])]);
            return source.ReadingsFor(goal, IdA, from, today, _ => false).FirstOrDefault(reading => reading.Day == day)?.Value ?? -1;
        }

        G.GoalAppMatch Proc(string text) => new(G.GoalAppMatchKind.Process, text);
        G.GoalAppMatch Site(string text) => new(G.GoalAppMatchKind.Website, text);
        G.GoalAppMatch Name(string text) => new(G.GoalAppMatchKind.Name, text);
        G.GoalAppMatch Pkg(string text) => new(G.GoalAppMatchKind.Package, text);

        // ---- counting per kind
        Check("count/process: chrome.exe counts every chrome row (20+6+10+5+7), '.exe' optional and any case",
            Day([Proc("chrome.exe")], today) == 48 && Day([Proc("chrome")], today) == 48 && Day([Proc("CHROME.EXE")], today) == 48, $"{Day([Proc("chrome.exe")], today)}");
        Check("count/website: youtube.com counts its subdomains too (20 + 6), not the other sites; yesterday 10",
            Day([Site("youtube.com")], today) == 26 && Day([Site("www.youtube.com")], today) == 26 && Day([Site("youtube.com")], today.AddDays(-1)) == 10);
        Check("count/website: a domain that only ends alike does not match (outube.com, notyoutube.com)", Day([Site("outube.com")], today) == 0 && Day([Site("notyoutube.com")], today) == 0);
        Check("count/once: chrome.exe + youtube.com is one set of rows (48), not 48 + 26", Day([Proc("chrome.exe"), Site("youtube.com")], today) == 48);
        Check("count/name: the real process name without .exe, any case (Code = 40)", Day([Name("code")], today) == 40);
        Check("count/name: the user's display name counts (Discord shown as Chatty = 15), and so does the real one",
            Day([Name("Chatty")], today) == 15 && Day([Name("Discord")], today) == 15);
        Check("count/name: a renamed site is found by its shown name (YouTube = youtube.com's 20; music.youtube.com has no name of its own)", Day([Name("YouTube")], today) == 20);
        Check("count/name: a name is exact, not a part (Chat, Cod = 0)", Day([Name("Chat")], today) == 0 && Day([Name("Cod")], today) == 0);
        Check("count/package: a phone app id never counts on a PC", Day([Pkg("com.discord.app")], today) == 0 && Day([Pkg("chrome")], today) == 0);
        Check("count/mixed: Code + Chatty + youtube.com = 40 + 15 + 26 = 81", Day([Name("Code"), Name("Chatty"), Site("youtube.com")], today) == 81);
        Check("count/days: yesterday Code 30, four days ago Code 8, two days ago nothing logged = no reading (not a guessed 0), today with no match = a real 0",
            Day([Proc("Code")], today.AddDays(-1)) == 30 && Day([Proc("Code")], today.AddDays(-4)) == 8 && Day([Proc("Code")], today.AddDays(-2)) == -1 && Day([Proc("nothing.exe")], today) == 0);
        Check("count/whole minutes: a sub-minute remainder is dropped", GS.GoalScreenTimeRows.Minutes([Proc("a")], [new AppSiteUsage("a", null, TimeSpan.FromSeconds(119))], nameFor) == 1);

        // Deleted time counts nowhere.
        deleted.Add(new UsageDeletion("Code", null, At(1, 0), At(1, 23, 59)));
        source.Invalidate();
        await source.RefreshAsync(from, today);
        Check("count/deleted: time deleted from History is left out (yesterday's Code 30 -> a real 0 once it is a day with other activity)",
            Day([Proc("Code")], today.AddDays(-1)) == 0 && Day([Proc("Code")], today) == 40);
        deleted.Clear();
        source.Invalidate();
        await source.RefreshAsync(from, today);
        Check("count/restored: restoring it brings the minutes back", Day([Proc("Code")], today.AddDays(-1)) == 30);

        // ---- the goal, its entries and the counting on this PC
        Guid goalId = Guid.Parse("11111111-0000-0000-0000-0000000000a2");
        G.GoalSourceRule rule = Rule(Proc("chrome.exe"));
        await a.D.Goals.AddGoalAsync(ScreenGoal(goalId, "Screen", [rule]));
        await b.Hear(a);
        await a.Hear(b);
        var dataA = new GS.GoalSourceDataService((_, _) => Task.FromResult<IReadOnlyList<SessionRecord>>([]), () => [], _ => null, _ => false, () => false,
            a.D.Store, clk) { DeviceId = () => IdA, ScreenTime = source };
        bool inGroup = false;
        var derivedA = new GS.GoalDerivedValuesService(a.D.Store, dataA, clk) { InGroup = () => inGroup };
        await dataA.ReloadAsync();
        G.Goal goalOnA() => a.D.Store.Lists.Goals.First(goal => goal.Id == goalId);
        Check("goal/counts-without-a-group: this PC's goal counts its own minutes in memory, but nothing is stored or written without a group",
            G.GoalCounting.Day(goalOnA(), dataA.Current, today, today).Value == 48 && await derivedA.RunAsync() == 0
            && !a.D.Store.Lists.Entries.Any(entry => entry.Source == G.GoalEntrySource.ScreenTime));

        inGroup = true;
        int first = await derivedA.RunAsync();
        List<G.GoalEntry> own = a.D.Store.Lists.Entries.Where(entry => entry.GoalId == goalId && entry.Source == G.GoalEntrySource.ScreenTime && entry.IsLive).ToList();
        G.GoalEntry? todayEntry = own.SingleOrDefault(entry => entry.Day == today);
        Check("write/own: one entry per measured day (today 48, yesterday 10, two days back nothing), all marked with this PC under the deterministic id",
            first == own.Count && own.All(entry => entry.DeviceId == IdA && entry.Id == G.GoalDerivedIds.For(goalId, G.GoalEntrySource.ScreenTime, IdA, entry.Day))
            && todayEntry?.Value == 48 && own.Single(entry => entry.Day == today.AddDays(-1)).Value == 10 && !own.Any(entry => entry.Day == today.AddDays(-2)),
            string.Join(",", own.Select(entry => $"{entry.Day}:{entry.Value}")));
        DateTimeOffset stamp = todayEntry!.EditedAt;
        clk.Now += TimeSpan.FromMinutes(6);
        Check("write/no-churn: a second run with the same history writes nothing and moves no stamp",
            await derivedA.RunAsync() == 0 && a.D.Store.Lists.Entries.Single(entry => entry.Id == todayEntry.Id).EditedAt == stamp);
        Check("write/counts-once-stored: the stored own entry and the fresh in-memory reading are one device's value, not added (48)",
            G.GoalCounting.Day(goalOnA(), dataA.Current, today, today).Value == 48);

        await Seg(logA, "chrome", null, At(0, 14), 2);
        await dataA.ReloadAsync();
        clk.Now += TimeSpan.FromMinutes(6);
        int updated = await derivedA.RunAsync();
        Check("write/update-in-place: new time updates the same entry (50) with a later stamp, one entry per day",
            updated == 1 && a.D.Store.Lists.Entries.Count(entry => entry.GoalId == goalId && entry.Source == G.GoalEntrySource.ScreenTime && entry.Day == today) == 1
            && a.D.Store.Lists.Entries.Single(entry => entry.Id == todayEntry.Id) is { Value: 50 } changed && changed.EditedAt > stamp);

        // A deletion of everything that day turns today's own value into a real 0 (not removed).
        deleted.Add(new UsageDeletion("chrome", null, At(0, 0), At(0, 23, 59)));
        source.Invalidate();
        await dataA.ReloadAsync();
        clk.Now += TimeSpan.FromMinutes(6);
        await derivedA.RunAsync();
        Check("write/deleted-day: a day deleted in History becomes a real 0 entry", a.D.Store.Lists.Entries.Single(entry => entry.Id == todayEntry.Id) is { Value: 0, IsLive: true });
        deleted.Clear();
        source.Invalidate();
        await dataA.ReloadAsync();
        clk.Now += TimeSpan.FromMinutes(6);
        await derivedA.RunAsync();

        // Other devices' entries, hand entries: never touched by this PC's writer.
        var foreign = new G.GoalEntry(G.GoalDerivedIds.For(goalId, G.GoalEntrySource.ScreenTime, IdC, today), goalId, today, null, 99, G.GoalEntrySource.ScreenTime, clk.Now, 0, null, IdC);
        var hand = new G.GoalEntry(Guid.NewGuid(), goalId, today.AddDays(-3), null, 20, G.GoalEntrySource.Hand, clk.Now);
        await a.D.Store.ChangeAsync(null, (lists, _) => lists with { Entries = [.. lists.Entries, foreign, hand] });
        clk.Now += TimeSpan.FromMinutes(6);
        await derivedA.RunAsync();
        Check("write/own-ids-only: another device's entry and a hand entry are untouched",
            a.D.Store.Lists.Entries.Single(entry => entry.Id == foreign.Id) == foreign && a.D.Store.Lists.Entries.Single(entry => entry.Id == hand.Id) == hand);

        // ---- summing over the counted devices
        Check("sum/not-counted: a device the rule does not list adds nothing (C's 99 is left out; CreatedOn alone = A)",
            G.GoalCounting.Day(goalOnA(), dataA.Current, today, today).Value == 50);
        async Task SetRule(Func<G.GoalSourceRule, G.GoalSourceRule> change)
        {
            await a.D.Store.ChangeAsync(null, (lists, _) => lists with
            {
                Goals = lists.Goals.Select(goal => goal.Id == goalId ? goal with { Sources = goal.Sources.Select(change).ToList() } : goal).ToList(),
            });
        }

        await SetRule(r => r with { Devices = [IdA, IdB] });
        await b.Hear(a);
        await Seg(logB, "chrome", null, At(0, 9), 25);
        var dataB = new GS.GoalSourceDataService((_, _) => Task.FromResult<IReadOnlyList<SessionRecord>>([]), () => [], _ => null, _ => false, () => false,
            b.D.Store, clk) { DeviceId = () => IdB };
        var sourceB = new GS.GoalScreenTimeSource(logB, () => [], name => name, clk);
        dataB.ScreenTime = sourceB;
        var derivedB = new GS.GoalDerivedValuesService(b.D.Store, dataB, clk);
        await dataB.ReloadAsync();
        await derivedB.RunAsync();
        await a.Hear(b);
        await b.Hear(a);
        await dataB.ReloadAsync();
        await dataA.ReloadAsync();
        G.Goal goalOnB = b.D.Store.Lists.Goals.First(goal => goal.Id == goalId);
        Check("sum/devices: with A and B listed each PC counts its own minutes plus the other's synced value (A 50 + B 25 = 75 on both)",
            G.GoalCounting.Day(goalOnA(), dataA.Current, today, today).Value == 75 && G.GoalCounting.Day(goalOnB, dataB.Current, today, today).Value == 75,
            $"A={G.GoalCounting.Day(goalOnA(), dataA.Current, today, today).Value} B={G.GoalCounting.Day(goalOnB, dataB.Current, today, today).Value}");
        Check("sum/own-entry-only: B wrote only its own entry (its id), none for A's days",
            b.D.Store.Lists.Entries.Where(entry => entry.Source == G.GoalEntrySource.ScreenTime && entry.DeviceId == IdB).All(entry => entry.Id == G.GoalDerivedIds.For(goalId, G.GoalEntrySource.ScreenTime, IdB, entry.Day)));
        await SetRule(r => r with { Devices = [IdB] });
        await dataA.ReloadAsync();
        Check("sum/this-device-unticked: a rule that lists only B makes A count B's 25 alone (its own minutes are not counted)",
            G.GoalCounting.Day(goalOnA(), dataA.Current, today, today).Value == 25, $"{G.GoalCounting.Day(goalOnA(), dataA.Current, today, today).Value}");
        clk.Now += TimeSpan.FromMinutes(6);
        await derivedA.RunAsync();
        Check("write/never-removes: once the goal no longer counts A, A's own entries stay live (counters ignore them); B's and the hand entry stay too",
            a.D.Store.Lists.Entries.Any(entry => entry.GoalId == goalId && entry.Source == G.GoalEntrySource.ScreenTime && entry.DeviceId == IdA && entry.IsLive)
            && a.D.Store.Lists.Entries.Any(entry => entry.Id == hand.Id));
        await SetRule(r => r with { Devices = null, AllDevices = true });
        await dataA.ReloadAsync();
        Check("sum/all-devices: AllDevices counts every device (A 50 + B 25 + C 99 = 174)",
            G.GoalCounting.Day(goalOnA(), dataA.Current, today, today).Value == 174, $"{G.GoalCounting.Day(goalOnA(), dataA.Current, today, today).Value}");
        await SetRule(r => r with { AllDevices = false, Devices = null });

        // ---- privacy: no name leaves the PC
        await SetRule(r => r with { Devices = [IdA, IdB] });
        clk.Now += TimeSpan.FromMinutes(6);
        await derivedA.RunAsync();
        SyncFile file = a.D.File();
        string whole = JsonSerializer.Serialize(file, SyncJson.Options);
        string withoutGoals = JsonSerializer.Serialize(file with { Goals = null }, SyncJson.Options);
        string entriesOnly = JsonSerializer.Serialize(a.D.Store.Lists.Entries, SyncJson.Options);
        string[] seeded = [SecretApp, SecretSite, "youtube", "chatty", "discord", "news.example.com", "music."];
        Check("privacy/entries: no seeded app, process or site name in any goal entry (history-only names are in no sync file at all)",
            seeded.All(name => !entriesOnly.Contains(name, StringComparison.OrdinalIgnoreCase)) && !whole.Contains(SecretApp, StringComparison.OrdinalIgnoreCase)
            && !whole.Contains(SecretSite, StringComparison.OrdinalIgnoreCase),
            string.Join(",", seeded.Where(name => whole.Contains(name, StringComparison.OrdinalIgnoreCase))));
        Check("privacy/file: apart from the goals part (the user's own rule text, sealed like a #tag) the sync file holds none of the matched names either",
            !withoutGoals.Contains("chrome", StringComparison.OrdinalIgnoreCase) && !withoutGoals.Contains("Code", StringComparison.Ordinal) && !withoutGoals.Contains(SecretApp, StringComparison.OrdinalIgnoreCase));
        Check("privacy/entries: a screen-time entry is only goal, day, minutes, source, stamps and the device id (no text field)",
            JsonSerializer.Serialize(a.D.Store.Lists.Entries.First(entry => entry.Source == G.GoalEntrySource.ScreenTime && entry.DeviceId == IdA), SyncJson.Options) is { } json
            && JsonDocument.Parse(json).RootElement.EnumerateObject().Select(property => property.Name).All(name =>
                name is "id" or "goalId" or "day" or "value" or "source" or "editedAt" or "position" or "deviceId" or "deletedAt" or "time"), "");
        string sourceDir = FindSourceDir();
        string[] logging = ["ILogger", "Console.", "Debug.", "Trace.", "File.Append", "File.Write", "logger", "Log("];
        Check("privacy/no-logging: the screen-time source files hold no logging call",
            new[] { "GoalScreenTimeSource.cs", "GoalScreenTimeRows.cs", "GoalScreenTimeSeen.cs", "GoalScreenTimeSeenItem.cs" }
                .All(file => !logging.Any(word => File.ReadAllText(Path.Combine(sourceDir, "Services", "Goals", file)).Contains(word, StringComparison.Ordinal))), sourceDir);

        // ---- S1: a rule of a newer app (a kind this version does not know) is kept unread, and the goal's own entries are never wiped for it
        await SetRule(r => r with { Devices = [IdA, IdB] });
        clk.Now += TimeSpan.FromMinutes(6);
        await derivedA.RunAsync();
        int liveBefore = a.D.Store.Lists.Entries.Count(entry => entry.GoalId == goalId && entry.Source == G.GoalEntrySource.ScreenTime && entry.DeviceId == IdA && entry.IsLive);
        string goalJson = JsonSerializer.Serialize(goalOnA(), SyncJson.Options);
        G.Goal newer = JsonSerializer.Deserialize<G.Goal>(goalJson.Replace("\"ScreenTime\"", "\"FutureCategory\"").Replace("\"screenTime\"", "\"futureCategory\""), SyncJson.Options)!;
        await a.D.Store.ChangeAsync(null, (lists, _) => lists with { Goals = lists.Goals.Select(goal => goal.Id == goalId ? newer : goal).ToList() });
        clk.Now += TimeSpan.FromMinutes(6);
        await dataA.ReloadAsync();
        await derivedA.RunAsync();
        Check("s1/newer-rule: a goal whose screen-time rule is of a kind this version does not know keeps every own entry live (no tombstones)",
            liveBefore > 0 && G.GoalNewerJson.NewerOf(a.D.Store.Lists.Goals.First(goal => goal.Id == goalId).Sources).Count > 0
            && GS.GoalScreenTimeSource.CountedRules(a.D.Store.Lists.Goals.First(goal => goal.Id == goalId), IdA).Count == 0
            && a.D.Store.Lists.Entries.Count(entry => entry.GoalId == goalId && entry.Source == G.GoalEntrySource.ScreenTime && entry.DeviceId == IdA && entry.IsLive) == liveBefore,
            $"before={liveBefore} newer={G.GoalNewerJson.NewerOf(a.D.Store.Lists.Goals.First(goal => goal.Id == goalId).Sources).Count}");
        await a.D.Store.ChangeAsync(null, (lists, _) => lists with { Goals = lists.Goals.Select(goal => goal.Id == goalId ? goalOnA() with { Sources = [rule with { Devices = [IdA, IdB] }] } : goal).ToList() });

        // ---- S5: a goal made today gets no entries for the days before it existed (the older goal's days are read, not this one's)
        Guid youngId = Guid.Parse("11111111-0000-0000-0000-0000000000b2");
        await a.D.Goals.AddGoalAsync(ScreenGoal(youngId, "Young", [Rule(Proc("Code"))]) with { CreatedAt = clk.Now, EditedAt = clk.Now });
        await dataA.ReloadAsync();
        clk.Now += TimeSpan.FromMinutes(6);
        await derivedA.RunAsync();
        List<G.GoalEntry> young = a.D.Store.Lists.Entries.Where(entry => entry.GoalId == youngId && entry.Source == G.GoalEntrySource.ScreenTime && entry.IsLive).ToList();
        Check("s5/first-day: a goal made today is written for today only (40), not for the days before it existed that another goal made this PC read",
            young.Count == 1 && young[0].Day == today && young[0].Value == 40, string.Join(",", young.Select(entry => $"{entry.Day}:{entry.Value}")));

        // ---- N1: a rule with no entries is not counted (the phone's rule); N9: a failed read writes and removes nothing
        G.GoalSourceRule empty = new(Guid.NewGuid(), G.GoalSourceType.ScreenTime, CreatedOn: IdA);
        Check("n1/no-entries: a screen-time rule without entries counts nothing", GS.GoalScreenTimeSource.CountedRules(ScreenGoal(Guid.NewGuid(), "e", [empty]), IdA).Count == 0);
        var failing = new GS.GoalScreenTimeSource(new FailingLog(), () => [], name => name, clk);
        await failing.RefreshAsync(from, today);
        var dataFail = new GS.GoalSourceDataService((_, _) => Task.FromResult<IReadOnlyList<SessionRecord>>([]), () => [], _ => null, _ => false, () => false,
            a.D.Store, clk) { DeviceId = () => IdA, ScreenTime = failing };
        await dataFail.ReloadAsync();
        var derivedFail = new GS.GoalDerivedValuesService(a.D.Store, dataFail, clk);
        clk.Now += TimeSpan.FromMinutes(6);
        int liveNow = a.D.Store.Lists.Entries.Count(entry => entry.Source == G.GoalEntrySource.ScreenTime && entry.IsLive);
        Check("n9/failed-read: a history that can't be read leaves the source unloaded and writes or removes nothing",
            !failing.IsLoaded && await derivedFail.RunAsync() == 0 && a.D.Store.Lists.Entries.Count(entry => entry.Source == G.GoalEntrySource.ScreenTime && entry.IsLive) == liveNow);

        // ---- the editor
        var seen = source.ReadSeen();
        var lookups = new GoalEditorLookups([], [], false, [], false, GroupHasPhone: false, InSyncGroup: false, Seen: seen, SelfDeviceId: IdA, SelfDeviceName: "SA",
            OtherDevices: [new GoalChoice(IdB.ToString(), "SB", Material.Icons.MaterialIconKind.Laptop), new GoalChoice(IdC.ToString(), "Pixel", Material.Icons.MaterialIconKind.Cellphone)], GoalsSyncOn: false);
        var editor = new GoalSourcesEditorViewModel();
        G.Goal blank = ScreenGoal(Guid.NewGuid(), "New", []);
        editor.Load(blank, lookups);
        Check("editor/tile: Screen time is offered with no phone in the group (it is measured on this PC)", editor.Tiles.Any(tile => tile.Type == G.GoalSourceType.ScreenTime));
        Check("editor/tile: the Health Connect tiles still need a phone in the group (NG1)", !editor.Tiles.Any(tile => tile.Type == G.GoalSourceType.HealthSteps));
        editor.Add(G.GoalSourceType.ScreenTime);
        Check("editor/single: one screen-time source per goal (a second add is refused)", !editor.Add(G.GoalSourceType.ScreenTime) && editor.Rows.Count == 1);
        GoalSourceRowViewModel row = editor.Rows[0];
        Check("editor/created-on: a new source is stamped with this PC's id and, ticked as shown, needs an entry", editor.Build(null)[0].CreatedOn == IdA && row.Missing is not null);
        row.AddText = "youtube.com";
        Check("editor/guess: the box shows the guessed kind as you type (youtube.com = Website)", row.GuessText == "Adds as Website");
        Check("editor/pending: text typed but not added is not saved; Save is blocked with a message until it is added or cleared",
            editor.Build(null)[0].Apps is { Count: 0 } && row.Missing == "Press Add to keep the text in the box, or clear it.");
        row.AddEntryCommand.Execute(null);
        row.AddText = "chrome.exe";
        row.AddEntryCommand.Execute(null);
        row.AddText = "Discord";
        row.AddEntryCommand.Execute(null);
        row.AddText = "com.instagram.android";
        row.AddEntryCommand.Execute(null);
        row.AddText = "chrome.exe";
        row.AddEntryCommand.Execute(null);
        Check("editor/list: entries added in order with their guessed kinds, a repeat ignored, the box emptied",
            row.Entries.Select(entry => entry.SelectedKind.Kind + ":" + entry.Text).SequenceEqual(
                ["Website:youtube.com", "Process:chrome.exe", "Name:Discord", "Package:com.instagram.android"]) && row.AddText.Length == 0);
        Check("editor/notes: each entry says where it counts and whether this PC has seen it",
            row.Entries[0].Note == "Counts on PCs only" && row.Entries[1].Note == "Counts on PCs only" && row.Entries[2].Note is null && row.Entries[3].Note == "Counts on phones only",
            string.Join(" | ", row.Entries.Select(entry => entry.Note)));
        row.AddText = "nosuchprogram.exe";
        row.AddEntryCommand.Execute(null);
        row.AddText = "";
        Check("editor/not-seen: an entry this PC has never seen shows 'Not seen on this device yet'",
            row.Entries[4].Note == "Counts on PCs only · Not seen on this device yet");
        row.Entries[2].SelectedKind = GoalAppKindChoice.Of(G.GoalAppMatchKind.Process);
        Check("editor/chip: the chip changes the kind, the note and the saved rule", row.Entries[2].Note!.StartsWith("Counts on PCs only")
            && editor.Build(null)[0].Apps![2] is { Kind: G.GoalAppMatchKind.Process, Text: "Discord" });
        row.Entries[2].SelectedKind = GoalAppKindChoice.Of(G.GoalAppMatchKind.Name);
        row.Entries[4].RemoveCommand.Execute(null);
        Check("editor/remove: the × removes an entry", row.Entries.Count == 4);
        G.GoalSourceRule saved = editor.Build(null)[0];
        Check("editor/save: the rule keeps the four entries, the first text as the older App, and counts this PC only (no list)",
            saved.Apps!.Count == 4 && saved.App == "youtube.com" && saved.Devices is null && !saved.AllDevices && saved.CreatedOn == IdA);

        // The pick list: only this PC's history, not what is already listed, narrowed by the typed text.
        Check("editor/pick: the list offers this PC's programs and sites (30 days), most time first, without the ones already listed",
            row.Picks.Count > 0 && row.Picks[0].Item.Match.Text == "Code" && !row.Picks.Any(pick => pick.Item.Match.Text == "chrome")
            && !row.Picks.Any(pick => pick.Item.Match is { Kind: G.GoalAppMatchKind.Website, Text: "youtube.com" })
            && row.Picks.Any(pick => pick.Item.Match.Text == "Code") && row.Picks.Any(pick => pick.Item.Match.Text == SecretApp),
            string.Join(",", row.Picks.Select(pick => pick.Item.Match.Text)));
        row.AddText = "chat";
        Check("editor/pick-filter: typing narrows the list by shown name (Chatty)", row.Picks.Count == 1 && row.Picks[0].Name == "Chatty" && row.Picks[0].Tooltip == "PC app · Discord");
        row.Picks[0].AddCommand.Execute(null);
        Check("editor/pick-add: a tap adds the process by its real name", row.Entries.Any(entry => entry.SelectedKind.Kind == G.GoalAppMatchKind.Process && entry.Text == "Discord"));
        Check("s2/pick-after-filter: a pick clears the filter, and Save keeps only the pick (no leftover 'chat' entry)",
            row.AddText.Length == 0 && row.Missing is null && !editor.Build(null)[0].Apps!.Any(match => match.Text == "chat"));
        Check("editor/pick-source: the pick list has no item the history lacks", seen.Items.All(item => seen.WasSeen(item.Match)) && !seen.Items.Any(item => item.Name == "nosuchprogram.exe"));

        // The device picker.
        Check("editor/devices: this PC first (ticked), then the group's other devices (watches never listed), greyed without goals sync",
            row.Devices.Select(device => device.Name).SequenceEqual(["SA (this PC)", "SB", "Pixel"]) && row.Devices[0].IsChecked && row.Devices[0].IsEnabled
            && row.Devices.Skip(1).All(device => !device.IsEnabled && !device.IsChecked && device.Note is not null));
        var lookupsOn = lookups with { GoalsSyncOn = true };
        var editorOn = new GoalSourcesEditorViewModel();
        editorOn.Load(blank with { Sources = [saved] }, lookupsOn);
        GoalSourceRowViewModel rowOn = editorOn.Rows[0];
        Check("editor/devices-on: with goals sync on the other devices can be chosen",
            rowOn.Devices.Skip(1).All(device => device.IsEnabled && device.Note is null) && editorOn.Build(null)[0].Devices is null);
        rowOn.Devices[1].IsChecked = true;
        G.GoalSourceRule two = editorOn.Build(null)[0];
        Check("editor/devices-pick: ticking B saves the list [this PC, B]; the creating device stays CreatedOn", two.Devices is { Count: 2 } list && list.Contains(IdA) && list.Contains(IdB) && two.CreatedOn == IdA);
        rowOn.Devices[0].IsChecked = false;
        G.GoalSourceRule onlyB = editorOn.Build(null)[0];
        Check("editor/devices-untick: unticking this PC saves [B] alone", onlyB.Devices is [var single] && single == IdB && editorOn.Problem is null);
        rowOn.Devices[1].IsChecked = false;
        Check("editor/devices-none: no device ticked is a problem to fix before saving", editorOn.Problem == "Tick at least one device to count from.");
        rowOn.Devices[0].IsChecked = true;
        var lookupsOff = lookups with { GoalsSyncOn = false };
        var editorOff = new GoalSourcesEditorViewModel();
        var greyed = new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.ScreenTime, Apps: [Proc("a.exe")], CreatedOn: IdA) { Devices = [IdA, IdB] };
        editorOff.Load(blank with { Sources = [greyed] }, lookupsOff);
        editorOff.Rows[0].Devices[0].IsChecked = false;
        Check("n7/last-device: with goals sync off, unticking this PC while a greyed device stays ticked is a problem (nothing would count)",
            editorOff.Rows[0].Devices[1].IsChecked && !editorOff.Rows[0].Devices[1].IsEnabled && editorOff.Problem == "Tick at least one device to count from.");
        Check("editor/devices-back: only this PC ticked again is the default (no list)", editorOn.Build(null)[0].Devices is null);
        var oldRule = new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.ScreenTime, App: "YouTube");
        var editorOld = new GoalSourcesEditorViewModel();
        editorOld.Load(blank with { Sources = [oldRule] }, lookupsOn);
        Check("editor/old-rule: a rule written before devices (one app text, no device list) opens as one guessed entry, counts everywhere, and an untouched save keeps it so",
            editorOld.Rows[0].Entries.Count == 1 && editorOld.Rows[0].Devices.All(device => device.IsChecked) && editorOld.Build(null)[0] is { Devices: null, AllDevices: false, CreatedOn: null });
        var unknownDevice = new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.ScreenTime, Apps: [Proc("a.exe")], CreatedOn: IdA) { Devices = [IdA, IdC, Guid.Parse("dddddddd-0000-0000-0000-000000000000")] };
        var editorGone = new GoalSourcesEditorViewModel();
        editorGone.Load(blank with { Sources = [unknownDevice] }, lookups with { OtherDevices = [new GoalChoice(IdB.ToString(), "SB")], GoalsSyncOn = true });
        editorGone.Rows[0].Devices[1].IsChecked = true;
        Check("editor/devices-gone: ids of devices that left the group stay in the list (their past days still count)",
            editorGone.Build(null)[0].Devices is { } kept && kept.Contains(IdC) && kept.Contains(Guid.Parse("dddddddd-0000-0000-0000-000000000000")) && kept.Contains(IdB));
        Check("editor/text: 'Measured on your phone' is gone from the screen-time row and tile",
            !editor.Rows[0].Detail.Contains("phone", StringComparison.OrdinalIgnoreCase) && editor.Tiles.First(tile => tile.Type == G.GoalSourceType.ScreenTime).Note == "This PC and your other devices");

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    static string FindSourceDir()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "AccountabiliBuddy.App")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        return dir is null
            ? @"C:\Users\fblz\Documents\Developer\repos\AccountabiliBuddy-tasks-ui\src\AccountabiliBuddy.App"
            : Path.Combine(dir, "src", "AccountabiliBuddy.App");
    }
}


/// <summary>An activity log that can't be read (a failed read), for the screen-time source.</summary>
internal sealed class FailingLog : AccountabiliBuddy.Core.Ports.IActivityLog
{
    public event EventHandler? AllDeleted { add { } remove { } }

    static Microsoft.Data.Sqlite.SqliteException Fail() => new("unreadable", 1);

    public Task<IReadOnlyList<AppSiteUsage>> GetAppsAndSitesAsync(DateTimeOffset from, DateTimeOffset to, IReadOnlyList<UsageDeletion>? deleted = null, CancellationToken cancellationToken = default) => throw Fail();

    public Task<UsageSummary> GetSummaryAsync(DateTimeOffset from, DateTimeOffset to, IReadOnlyList<TimeRange>? leaveOut = null, IReadOnlyList<UsageDeletion>? deleted = null, CancellationToken cancellationToken = default) => throw Fail();

    public Task RecordSegmentAsync(ActivitySegment segment, CancellationToken cancellationToken = default) => throw Fail();

    public Task RecordLabelAsync(ActivityLabel label, CancellationToken cancellationToken = default) => throw Fail();

    public Task RecordSessionEventAsync(SessionEvent sessionEvent, CancellationToken cancellationToken = default) => throw Fail();

    public Task<IReadOnlyList<DriftStretch>> GetDriftAsync(DateTimeOffset from, DateTimeOffset to, IReadOnlyList<TimeRange>? leaveOut = null, IReadOnlyList<UsageDeletion>? deleted = null, CancellationToken cancellationToken = default) => throw Fail();

    public Task AddSessionAsync(DateTimeOffset start, DateTimeOffset end, string? note, CancellationToken cancellationToken = default) => throw Fail();

    public Task ReplaceAddedSessionAsync(DateTimeOffset oldStart, DateTimeOffset start, DateTimeOffset end, string? note, CancellationToken cancellationToken = default) => throw Fail();

    public Task DeleteAddedSessionAsync(DateTimeOffset start, CancellationToken cancellationToken = default) => throw Fail();

    public Task<IReadOnlyList<SessionEvent>> GetSessionEventsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) => throw Fail();

    public Task<long> CountEntriesAsync(CancellationToken cancellationToken = default) => throw Fail();

    public Task DeleteOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default) => throw Fail();

    public Task DeleteAllAsync(CancellationToken cancellationToken = default) => throw Fail();
}
