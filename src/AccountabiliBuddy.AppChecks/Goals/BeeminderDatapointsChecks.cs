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

namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>BM1 (ADR 84): Beeminder datapoints count toward goals (own temp database; a stub HTTP handler, never the network), and the BM1 review fixes.</summary>
internal static class BeeminderDatapointsChecks
{
    public static async Task RunAsync()
    {
        AppServicesWorld w = AppServicesWorld.Create();
        var wait = w.Wait;
        var service = w.Service;
        var bmProtector = new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector();
        string bmDir = DataDirGuard.NewFolder("bm1");
        DateTime bmLocal = new(2026, 11, 12, 10, 30, 0);
        var bmClock = new Clock(new DateTimeOffset(bmLocal, TimeZoneInfo.Local.GetUtcOffset(bmLocal)));
        var bmDb = new LocalDatabase(bmDir);
        var bmDocs = new SqliteJsonDocumentStore(bmDb, bmClock);
        var bmStore = new GS.GoalStore(bmDocs, bmProtector, bmClock);
        GS.GoalsMigration.RunBlocking(bmDb, bmStore, bmClock, bmDir);
        DateOnly bmToday = DateOnly.FromDateTime(bmLocal);
        const string BmToken = "tok-SECRET-123";
        var bmHandler = new BeeminderStubHandler();
        var bmNetwork = new CalendarNetwork(bmHandler);
        var bmService = new AccountabiliBuddy.App.Services.Beeminder.BeeminderService(bmNetwork, bmDocs, bmProtector, bmClock);
        bmService.LoadBlocking();
        var bmPoints = new AccountabiliBuddy.App.Services.Beeminder.BeeminderDatapointsService(bmNetwork, bmStore, bmService, bmClock);

        // URL shape and slug validation (CalendarNetwork).
        using (await bmNetwork.GetBeeminderDatapointsAsync(BmToken, "weight-2_x", 300, CancellationToken.None)) { }
        string shaped = bmHandler.Urls.Last();
        bmHandler.Urls.Clear();
        int refused = 0;
        foreach (string bad in new[] { "", "a b", "../x", "w/eight", "w?x=1", "\u00fc" })
        {
            try { using JsonDocument none = await bmNetwork.GetBeeminderDatapointsAsync(BmToken, bad, 10, CancellationToken.None); }
            catch (ArgumentException) { refused++; }
        }

        Check("bm1/url: one GET to www.beeminder.com/api/v1/users/me/goals/<slug>/datapoints.json with sort=daystamp, count and the token; a bad slug is refused before any request",
            shaped.StartsWith("GET https://www.beeminder.com/api/v1/users/me/goals/weight-2_x/datapoints.json?sort=daystamp&count=300&auth_token=", StringComparison.Ordinal)
            && shaped.EndsWith(BmToken, StringComparison.Ordinal) && refused == 6 && bmHandler.Urls.Count == 0);
        Check("bm1/url: slug rule is letters, digits, _ and -",
            AccountabiliBuddy.App.Services.Beeminder.BeeminderEntries.IsValidSlug("a-b_C9") && !AccountabiliBuddy.App.Services.Beeminder.BeeminderEntries.IsValidSlug("a b")
            && !AccountabiliBuddy.App.Services.Beeminder.BeeminderEntries.IsValidSlug(""));

        // Parser: day, value, id; comments dropped.
        using JsonDocument parsed = JsonDocument.Parse("[{\"id\":\"p1\",\"daystamp\":\"20261112\",\"value\":9.5,\"timestamp\":100,\"comment\":\"secret comment\",\"requestid\":\"r\"},"
            + "{\"id\":\"p2\",\"daystamp\":\"bad\",\"value\":1},{\"id\":\"p3\",\"daystamp\":\"20261111\",\"value\":\"2\"},{\"id\":\"p4\",\"daystamp\":\"20261110\"}]");
        var parsedPoints = AccountabiliBuddy.App.Services.Beeminder.BeeminderDatapointsParser.Parse(parsed.RootElement);
        Check("bm1/parse: keeps day, value and id; skips a bad day or a missing value; the comment is nowhere in what is kept",
            parsedPoints.Count == 2 && parsedPoints[0] is { Id: "p1", Value: 9.5 } && parsedPoints[0].Day == new DateOnly(2026, 11, 12)
            && parsedPoints[1] is { Id: "p3", Value: 2 } && !string.Join("|", parsedPoints.Select(point => point.ToString())).Contains("secret", StringComparison.Ordinal)
            && typeof(AccountabiliBuddy.App.Services.Beeminder.BeeminderDatapoint).GetProperties().Select(property => property.Name).Order().SequenceEqual(["Day", "Id", "Order", "Value"]));

        // aggday.
        var day12 = new[]
        {
            new AccountabiliBuddy.App.Services.Beeminder.BeeminderDatapoint("b", new DateOnly(2026, 11, 12), 5, 200),
            new AccountabiliBuddy.App.Services.Beeminder.BeeminderDatapoint("a", new DateOnly(2026, 11, 12), 9, 100),
            new AccountabiliBuddy.App.Services.Beeminder.BeeminderDatapoint("c", new DateOnly(2026, 11, 12), 1, 300),
        };
        double AggOf(string? rule) => AccountabiliBuddy.App.Services.Beeminder.BeeminderDayValue.Of(rule, day12);
        Check("bm1/aggday: sum 15, last 1, first 9, min 1, max 9, count 3, mean 5, median 5; unknown or missing = sum",
            AggOf("sum") == 15 && AggOf("last") == 1 && AggOf("first") == 9 && AggOf("min") == 1 && AggOf("max") == 9 && AggOf("count") == 3
            && AggOf("mean") == 5 && AggOf("median") == 5 && AggOf("jolly") == 15 && AggOf(null) == 15 && AggOf("") == 15);

        var dupDay = new[]
        {
            new AccountabiliBuddy.App.Services.Beeminder.BeeminderDatapoint("a", new DateOnly(2026, 11, 12), 2, 1),
            new AccountabiliBuddy.App.Services.Beeminder.BeeminderDatapoint("b", new DateOnly(2026, 11, 12), 2, 2),
            new AccountabiliBuddy.App.Services.Beeminder.BeeminderDatapoint("c", new DateOnly(2026, 11, 12), 5, 3),
        };
        double DupOf(string rule) => AccountabiliBuddy.App.Services.Beeminder.BeeminderDayValue.Of(rule, dupDay);
        var zeroDay = new[] { new AccountabiliBuddy.App.Services.Beeminder.BeeminderDatapoint("z", new DateOnly(2026, 11, 12), 0, 1) };
        Check("bm1fix/aggday: mean = mean of UNIQUE values (3.5), truemean = plain mean (3), uniqmean 3.5, binary 1, nonzero 1 (0 for only a zero), cap1 1, count 3, unknown = sum",
            DupOf("mean") == 3.5 && DupOf("truemean") == 3 && DupOf("uniqmean") == 3.5 && DupOf("binary") == 1 && DupOf("nonzero") == 1 && DupOf("cap1") == 1
            && DupOf("count") == 3 && DupOf("whatever") == 9
            && AccountabiliBuddy.App.Services.Beeminder.BeeminderDayValue.Of("nonzero", zeroDay) == 0 && AccountabiliBuddy.App.Services.Beeminder.BeeminderDayValue.Of("binary", zeroDay) == 1
            && AccountabiliBuddy.App.Services.Beeminder.BeeminderDayValue.Of("cap1", [new AccountabiliBuddy.App.Services.Beeminder.BeeminderDatapoint("q", new DateOnly(2026, 11, 12), 0.25, 1)]) == 0.25);
        Check("bm1fix/slug: a slug with a trailing newline is refused ($ allowed one before the end)",
            !AccountabiliBuddy.App.Services.Beeminder.BeeminderEntries.IsValidSlug("weight\n") && AccountabiliBuddy.App.Services.Beeminder.BeeminderEntries.IsValidSlug("weight"));

        // Goals: A reads (Amount), B sends, C reads but off, D hand only. Deep work is Deep work.
        DateTimeOffset bmNow = bmClock.Now;
        G.Goal MakeGoal(string name, params G.GoalSourceRule[] rules) => new(Guid.NewGuid(), GS.GoalDefaults.WorkAreaId, name, "school", "#AA3377", G.GoalKind.Amount,
            new G.GoalTarget(G.GoalPeriod.Day, 100, G.GoalUnit.Count), rules, bmNow, 1, bmNow);
        G.GoalSourceRule BeeRule(string slug, G.GoalBeeminderDirection direction, bool automatic = true) =>
            new(Guid.NewGuid(), G.GoalSourceType.Beeminder, BeeminderSlug: slug, BeeminderDirection: direction, Automatic: automatic);
        G.Goal goalA = MakeGoal("Weight", BeeRule("weight", G.GoalBeeminderDirection.Read), new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.Hand));
        G.Goal goalB = MakeGoal("Sender", BeeRule("sender", G.GoalBeeminderDirection.Send));
        G.Goal goalC = MakeGoal("Off", BeeRule("offgoal", G.GoalBeeminderDirection.Read, automatic: false));
        G.Goal goalD = MakeGoal("Hand", new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.Hand));
        await bmStore.ChangeAsync(null, (lists, _) => lists with { Goals = [.. lists.Goals, goalA, goalB, goalC, goalD] });
        await bmPoints.ReconcileAsync();
        List<G.GoalEntry> BmEntries(Guid goalId) => bmStore.Lists.Entries.Where(entry => entry.GoalId == goalId && entry.Source == G.GoalEntrySource.Beeminder && entry.IsLive).ToList();
        G.GoalDayState DayOf(G.Goal goal, DateOnly day) =>
            G.GoalCounting.Day(bmStore.Lists.Goals.First(item => item.Id == goal.Id), new G.GoalSourceData([], bmStore.Lists.Entries, TimeZoneInfo.Local), day, bmToday);
        double DayValue(G.Goal goal, DateOnly day) => DayOf(goal, day).Value;

        // No token: nothing is asked.
        var noToken = await bmService.RefreshAsync();
        Check("bm1/token: without a token no call is made (goals or datapoints)",
            noToken == AccountabiliBuddy.App.Services.Beeminder.BeeminderRefresh.NoToken && bmHandler.Urls.Count == 0 && BmEntries(goalA.Id).Count == 0);

        // First read.
        long lose = bmNow.AddDays(2).ToUnixTimeSeconds();
        bmHandler.GoalsJson = $"[{{\"slug\":\"weight\",\"title\":\"Weight\",\"losedate\":{lose},\"safebuf\":3,\"aggday\":\"max\",\"limsum\":\"+1 in 1 day\"}},"
            + $"{{\"slug\":\"sender\",\"title\":\"Sender\",\"losedate\":{lose},\"safebuf\":1}},{{\"slug\":\"offgoal\",\"title\":\"Off\",\"losedate\":{lose},\"safebuf\":1}},"
            + $"{{\"slug\":\"unlinked\",\"title\":\"Unlinked\",\"losedate\":{lose},\"safebuf\":1}}]";
        bmHandler.Datapoints["weight"] = "[{\"id\":\"p1\",\"daystamp\":\"20261112\",\"value\":73.25,\"timestamp\":100,\"comment\":\"private words\"},"
            + "{\"id\":\"p2\",\"daystamp\":\"20261112\",\"value\":72.5,\"timestamp\":200},{\"id\":\"p3\",\"daystamp\":\"20261111\",\"value\":74,\"timestamp\":50},"
            + "{\"id\":\"p4\",\"daystamp\":\"20260801\",\"value\":99,\"timestamp\":1}]";
        string? saved = await bmService.SaveTokenAsync(BmToken);
        List<G.GoalEntry> firstEntries = BmEntries(goalA.Id);
        Check("bm1/fetch: saving a token reads the goals, then only the linked Read goal's datapoints (not Send, not switched off, not unlinked, not hand-only)",
            saved is null && bmHandler.Urls.Count == 2 && bmHandler.Urls[0].Contains("/goals.json?", StringComparison.Ordinal)
            && bmHandler.Urls[1].Contains("/goals/weight/datapoints.json?sort=daystamp&count=300", StringComparison.Ordinal)
            && BmEntries(goalB.Id).Count == 0 && BmEntries(goalC.Id).Count == 0 && BmEntries(goalD.Id).Count == 0);
        Check("bm1/entries: a day per goal with the goal's aggday (max): today 73.25, yesterday 74; the 99-day-old point is beyond about 90 days and is left out; source Beeminder",
            firstEntries.Count == 2 && firstEntries.All(entry => entry.Source == G.GoalEntrySource.Beeminder && entry.Time is null)
            && DayValue(goalA, bmToday) == 73.25 && DayValue(goalA, bmToday.AddDays(-1)) == 74 && !firstEntries.Any(entry => entry.Day == new DateOnly(2026, 8, 1)));
        Check("bm1/entries: the goal counts the Beeminder value as a reading, not as a hand value", DayOf(goalA, bmToday) is { HasValue: true, ByHand: false });
        Check("bm1/ui: after a read it is not Failed and has a read time", bmPoints is { Failed: false, LastReadAt: not null });

        // Sealed at rest, nothing readable.
        string rawEntries = (await bmDocs.LoadAsync<JsonElement>(GS.GoalStore.EntriesKey)).GetRawText();
        Check("bm1/sealed: the entries document holds no value, day, comment or token in plain text", !rawEntries.Contains("73.25", StringComparison.Ordinal)
            && !rawEntries.Contains("20261112", StringComparison.Ordinal) && !rawEntries.Contains(BmToken, StringComparison.Ordinal) && !rawEntries.Contains("private words", StringComparison.Ordinal));

        // Stable ids, update in place.
        Guid idToday = firstEntries.First(entry => entry.Day == bmToday).Id;
        bmHandler.Urls.Clear();
        bmClock.Now += TimeSpan.FromMinutes(31);
        bmHandler.Datapoints["weight"] = "[{\"id\":\"p1\",\"daystamp\":\"20261112\",\"value\":71,\"timestamp\":100},{\"id\":\"p3\",\"daystamp\":\"20261111\",\"value\":60,\"timestamp\":50},"
            + "{\"id\":\"p5\",\"daystamp\":\"20261109\",\"value\":10,\"timestamp\":10}]";
        await bmService.RefreshAsync(userAsked: true);
        List<G.GoalEntry> secondEntries = BmEntries(goalA.Id);
        Check("bm1fix/window: a later read asks for fewer (count=100), updates today in place (same id, one entry per day) and re-reads the trailing 14 days: an edited yesterday (60) and a back-filled day 3 days ago (10) land",
            bmHandler.Urls.Count == 2 && bmHandler.Urls[1].Contains("count=100", StringComparison.Ordinal)
            && secondEntries.Count == 3 && secondEntries.First(entry => entry.Day == bmToday).Id == idToday && DayValue(goalA, bmToday) == 71
            && DayValue(goalA, new DateOnly(2026, 11, 9)) == 10 && DayValue(goalA, bmToday.AddDays(-1)) == 60);
        Check("bm1/ids: the id is the same for the same goal, link and day, and differs by day, goal and slug",
            AccountabiliBuddy.App.Services.Beeminder.BeeminderEntries.IdFor(goalA.Id, "weight", bmToday) == idToday
            && AccountabiliBuddy.App.Services.Beeminder.BeeminderEntries.IdFor(goalA.Id, "weight", bmToday.AddDays(1)) != idToday
            && AccountabiliBuddy.App.Services.Beeminder.BeeminderEntries.IdFor(goalB.Id, "weight", bmToday) != idToday
            && AccountabiliBuddy.App.Services.Beeminder.BeeminderEntries.IdFor(goalA.Id, "other", bmToday) != idToday);

        // Hand wins.
        await bmStore.ChangeAsync(null, (lists, at) => lists with { Entries = [.. lists.Entries, new G.GoalEntry(Guid.NewGuid(), goalA.Id, bmToday, null, 80, G.GoalEntrySource.Hand, at.AddMinutes(1))] });
        bmClock.Now += TimeSpan.FromMinutes(31);
        bmHandler.Datapoints["weight"] = "[{\"id\":\"p1\",\"daystamp\":\"20261112\",\"value\":70,\"timestamp\":100}]";
        await bmService.RefreshAsync(userAsked: true);
        Check("bm1/hand: a value typed by hand wins over Beeminder's reading (the reading still updates underneath)",
            DayValue(goalA, bmToday) == 80 && BmEntries(goalA.Id).First(entry => entry.Day == bmToday).Value == 70 && DayOf(goalA, bmToday).ByHand);

        // Failure keeps the last values, quietly.
        DateTimeOffset? lastRead = bmPoints.LastReadAt;
        bmClock.Now += TimeSpan.FromMinutes(31);
        bmHandler.FailDatapoints = true;
        await bmService.RefreshAsync(userAsked: true);
        Check("bm1/failure: a failed datapoint read is quiet (no exception), keeps the last values, flags Failed and keeps the old read time",
            bmPoints.Failed && bmPoints.LastReadAt == lastRead && BmEntries(goalA.Id).First(entry => entry.Day == bmToday).Value == 70);
        string failText = string.Empty;
        try { using JsonDocument none = await bmNetwork.GetBeeminderDatapointsAsync(BmToken, "weight", 10, CancellationToken.None); }
        catch (HttpRequestException ex) { failText = ex.Message; }
        Check("bm1/logs: a failure's message carries the status only: no token, no address, no value", failText.Length > 0 && !failText.Contains(BmToken, StringComparison.Ordinal)
            && !failText.Contains("beeminder.com", StringComparison.Ordinal) && !failText.Contains("70", StringComparison.Ordinal));
        bmHandler.FailDatapoints = false;
        bmClock.Now += TimeSpan.FromMinutes(31);
        await bmService.RefreshAsync(userAsked: true);
        Check("bm1/failure: the next read that works clears Failed", !bmPoints.Failed && bmPoints.LastReadAt > lastRead);

        // 429 pauses.
        bmHandler.RateLimit = true;
        bmClock.Now += TimeSpan.FromMinutes(31);
        await bmService.RefreshAsync(userAsked: true);
        int afterLimit = bmHandler.Urls.Count;
        bmHandler.RateLimit = false;
        bmClock.Now += TimeSpan.FromMinutes(5);
        await bmService.RefreshAsync(userAsked: true);
        Check("bm1/failure: Beeminder's 'too many requests' pauses the datapoint calls for a while (none five minutes later)",
            bmPoints.Failed && bmHandler.Urls.Skip(afterLimit).All(url => !url.Contains("/datapoints.json", StringComparison.Ordinal)));
        bmClock.Now += TimeSpan.FromMinutes(40);
        await bmService.RefreshAsync(userAsked: true);
        Check("bm1/failure: after the pause it reads again", !bmPoints.Failed);

        // Unlink / direction / off / token / delete.
        async Task Settle(Func<bool> done)
        {
            for (int i = 0; i < 100 && !done(); i++) { await Task.Delay(20); }
        }

        G.GoalSourceRule beeA = bmStore.Lists.Goals.First(item => item.Id == goalA.Id).Sources.First(rule => rule.Type == G.GoalSourceType.Beeminder);
        Task SetDirection(G.GoalBeeminderDirection direction) => bmStore.ChangeAsync(null, (lists, at) => lists with { Goals = lists.Goals.Select(item => item.Id == goalA.Id
            ? item with { Sources = item.Sources.Select(rule => rule.Id == beeA.Id ? rule with { BeeminderDirection = direction } : rule).ToList() } : item).ToList() });
        await SetDirection(G.GoalBeeminderDirection.Send);
        await Settle(() => BmEntries(goalA.Id).Count == 0);
        int urlsBefore = bmHandler.Urls.Count;
        bmClock.Now += TimeSpan.FromMinutes(31);
        await bmService.RefreshAsync(userAsked: true);
        Check("bm1/direction: setting the direction away from Read removes that goal's Beeminder entries (the hand entry stays) and no datapoint call follows",
            BmEntries(goalA.Id).Count == 0 && DayValue(goalA, bmToday) == 80 && bmHandler.Urls.Skip(urlsBefore).All(url => !url.Contains("/datapoints.json", StringComparison.Ordinal)));

        await SetDirection(G.GoalBeeminderDirection.Read);
        await Settle(() => BmEntries(goalA.Id).Count > 0);
        Check("bm1/direction: back to Read, the goal is read at once (a newly linked goal does not wait half an hour)", BmEntries(goalA.Id).Count > 0);

        await bmStore.ChangeAsync(null, (lists, at) => lists with { Goals = lists.Goals.Select(item => item.Id == goalA.Id ? item with { Sources = item.Sources.Where(rule => rule.Id != beeA.Id).ToList() } : item).ToList() });
        await Settle(() => BmEntries(goalA.Id).Count == 0);
        Check("bm1/unlink: removing the source removes the goal's Beeminder entries", BmEntries(goalA.Id).Count == 0);

        bmClock.Now += TimeSpan.FromMinutes(6); // the five-minute pause between "newly linked" reads
        await bmStore.ChangeAsync(null, (lists, at) => lists with { Goals = lists.Goals.Select(item => item.Id == goalA.Id ? item with { Sources = [.. item.Sources, beeA with { BeeminderDirection = G.GoalBeeminderDirection.Read }] } : item).ToList() });
        await Settle(() => BmEntries(goalA.Id).Count > 0);
        bool relinked = BmEntries(goalA.Id).Count > 0;
        await bmService.RemoveAsync();
        await Task.Delay(300);
        urlsBefore = bmHandler.Urls.Count;
        var afterRemove = await bmService.RefreshAsync(userAsked: true);
        Check("bm1/token (GS3a): removing the token stops all calls and removes this PC's own Beeminder entries (ADR 84; another PC's stay, see gs3a/beeminder)", relinked && BmEntries(goalA.Id).Count == 0
            && afterRemove == AccountabiliBuddy.App.Services.Beeminder.BeeminderRefresh.NoToken && bmHandler.Urls.Count == urlsBefore,
            $"relinked={relinked} entries={BmEntries(goalA.Id).Count} after={afterRemove} urls={bmHandler.Urls.Count}/{urlsBefore} day={DayValue(goalA, bmToday)}");

        // Deep work, sync, guards.
        G.Goal deep = bmStore.Lists.Goals.First(item => item.Id == G.Goal.DeepWorkId);
        G.Goal deepWithBee = deep with { Sources = [BeeRule("weight", G.GoalBeeminderDirection.Read)] };
        Check("bm1/deepwork: Deep work refuses a Beeminder source and never gets a link; Send / off / hand goals have none either",
            !G.GoalSources.AllowedFor(deep, G.GoalSourceType.Beeminder) && AccountabiliBuddy.App.Services.Beeminder.BeeminderEntries.LinksOf([deepWithBee]).Count == 0
            && AccountabiliBuddy.App.Services.Beeminder.BeeminderEntries.LinksOf([goalB, goalC, goalD]).Count == 0);
        Check("bm1/sync: the ADR 43 summary is unchanged (title, needed, safe days, deadline only); without a token there is none",
            typeof(AccountabiliBuddy.Core.Sync.SyncBeeminderGoal).GetProperties().Select(property => property.Name).Order().SequenceEqual(["DueAt", "Needed", "SafeDays", "Title"])
            && bmService.SyncSummary() is null);
        string bmSrc = RepoPaths.Root + "/src";
        var bmUsers = Directory.EnumerateFiles(bmSrc, "*.cs", SearchOption.AllDirectories).Where(path => !path.Contains("\\obj\\", StringComparison.Ordinal) && !path.Contains("\\bin\\", StringComparison.Ordinal))
            .Where(path => !path.Contains("AccountabiliBuddy.AppChecks", StringComparison.Ordinal) && !path.Contains("AccountabiliBuddy.Checks", StringComparison.Ordinal))
            .Where(path => File.ReadAllText(path).Contains("BeeminderDatapointsService", StringComparison.Ordinal) || File.ReadAllText(path).Contains("BeeminderEntries", StringComparison.Ordinal))
            .Select(path => Path.GetFileName(path)).Order().ToList();
        Check("bm1/guards: only the Beeminder services (R8.2: the link texts use only FindGoal), CalendarNetwork (slug check) and the composition root know the datapoint code: no guard, unlock, focusDay, Stats or sync code",
            bmUsers.SequenceEqual(["App.axaml.cs", "BeeminderDatapointsService.cs", "BeeminderEntries.cs", "BeeminderLinkTexts.cs", "CalendarNetwork.cs", "GoalsViewModel.cs"]), string.Join(",", bmUsers));
        string netSrc = File.ReadAllText(bmSrc + "/AccountabiliBuddy.App/Services/CalendarNetwork.cs");
        string svcSrc = File.ReadAllText(bmSrc + "/AccountabiliBuddy.App/Services/Beeminder/BeeminderDatapointsService.cs");
        Check("bm1/logs: the datapoint code never logs (no Log, Console, Debug or Trace call in the service, parser or the new network method)",
            !svcSrc.Contains("Log", StringComparison.Ordinal) && !svcSrc.Contains("Console.", StringComparison.Ordinal) && !svcSrc.Contains("Debug.", StringComparison.Ordinal)
            && !File.ReadAllText(bmSrc + "/AccountabiliBuddy.App/Services/Beeminder/BeeminderDatapointsParser.cs").Contains("Log", StringComparison.Ordinal)
            && !netSrc[netSrc.IndexOf("GetBeeminderDatapointsAsync", StringComparison.Ordinal)..][..1200].Contains("Log(", StringComparison.Ordinal));
        string hardRules = File.ReadAllText(RepoPaths.Root + "/doc/hard-rules.md");
        string claudeMd = File.ReadAllText(RepoPaths.Root + "/CLAUDE.md");
        Check("bm1/docs: CLAUDE.md and hard-rules.md name ADR 84 next to 43 in their Local only lines, and hard-rules has a BM1 goals bullet",
            claudeMd.Contains("Beeminder goal and datapoint reads (ADR 43, 84)", StringComparison.Ordinal) && hardRules.Contains("Beeminder goal and datapoint reads with the personal auth token", StringComparison.Ordinal)
            && hardRules.Contains("**Beeminder datapoints count toward goals (BM1, ADR 84).**", StringComparison.Ordinal));

        // ---- BM1 review fixes (paging, goal matching, failure isolation, kick) ----
        string BmGoalsJson(params (string Slug, string Title)[] list) => "[" + string.Join(",", list.Select(item =>
            $"{{\"slug\":\"{item.Slug}\",\"title\":\"{item.Title}\",\"losedate\":{lose},\"safebuf\":1,\"aggday\":\"sum\"}}")) + "]";
        string BmPoints(int perDay, int total, DateOnly from, int skip = 0) => "[" + string.Join(",", Enumerable.Range(skip, total - skip).Select(i =>
            $"{{\"id\":\"{from:yyyyMMdd}-{i}\",\"daystamp\":\"{from.AddDays(-(i / perDay)):yyyyMMdd}\",\"value\":1,\"timestamp\":{1000 - i}}}")) + "]";
        string Query(string url, string name) => url.Split('?')[1].Split('&').FirstOrDefault(part => part.StartsWith(name + "=", StringComparison.Ordinal))?.Split('=')[1] ?? string.Empty;
        G.Goal MakeGoal2(string name, params G.GoalSourceRule[] rules) => MakeGoal(name, rules);
        Task LinkOnly(params G.Goal[] goals) => bmStore.ChangeAsync(null, (lists, _) => lists with { Goals = [.. lists.Goals.Where(item => item.Id == G.Goal.DeepWorkId), .. goals] });
        List<G.GoalEntry> EntriesOf(Guid id) => bmStore.Lists.Entries.Where(entry => entry.GoalId == id && entry.Source == G.GoalEntrySource.Beeminder && entry.IsLive).ToList();

        // Paging: 40 datapoints a day, 300 a page: the first page and four more cover 37 days and a half; the half day is neither stored nor deleted.
        G.Goal dense = MakeGoal2("Dense", BeeRule("dense", G.GoalBeeminderDirection.Read));
        await LinkOnly(dense);
        bmHandler.GoalsJson = BmGoalsJson(("dense", "Dense"));
        bmHandler.DatapointsFor = url => url.Contains("/goals/dense/", StringComparison.Ordinal)
            ? (Query(url, "page") is { Length: > 0 } page
                ? BmPoints(40, 5000, bmToday, (int.Parse(page) - 1) * int.Parse(Query(url, "per")))[..0] + "[" + string.Join(",", Enumerable.Range((int.Parse(page) - 1) * 300, 300).Select(i => $"{{\"id\":\"d{i}\",\"daystamp\":\"{bmToday.AddDays(-(i / 40)):yyyyMMdd}\",\"value\":1,\"timestamp\":{9000 - i}}}")) + "]"
                : "[" + string.Join(",", Enumerable.Range(0, 300).Select(i => $"{{\"id\":\"d{i}\",\"daystamp\":\"{bmToday.AddDays(-(i / 40)):yyyyMMdd}\",\"value\":1,\"timestamp\":{9000 - i}}}")) + "]")
            : null;
        bmHandler.Urls.Clear();
        bmClock.Now += TimeSpan.FromMinutes(31);
        string? savedAgain = await bmService.SaveTokenAsync(BmToken);
        List<G.GoalEntry> denseEntries = EntriesOf(dense.Id);
        List<string> denseCalls = bmHandler.Urls.Where(url => url.Contains("/datapoints.json", StringComparison.Ordinal)).ToList();
        Check("bm1fix/paging: a full page that does not reach back far enough reads further pages (count=300, then page=2..5 per=300), at most 5 calls a goal and round",
            savedAgain is null && denseCalls.Count == 5 && denseCalls[0].Contains("count=300", StringComparison.Ordinal)
            && denseCalls[1].Contains("page=2&per=300", StringComparison.Ordinal) && denseCalls[4].Contains("page=5&per=300", StringComparison.Ordinal));
        Check("bm1fix/paging: the day the last page cut is not stored: 37 whole days of 40 (sum 40 each), none of day 37",
            denseEntries.Count == 37 && denseEntries.All(entry => entry.Value == 40) && !denseEntries.Any(entry => entry.Day == bmToday.AddDays(-37)));

        // Days outside the window actually covered are never deleted: an older stored day and the cut day survive, a day inside the window the read lacks goes.
        DateOnly oldDay = bmToday.AddDays(-60);
        DateOnly cutDay = bmToday.AddDays(-37);
        var denseLink = new AccountabiliBuddy.App.Services.Beeminder.BeeminderLink(dense.Id, "dense");
        await bmStore.ChangeAsync(null, (lists, at) => lists with { Entries = [.. lists.Entries,
            new G.GoalEntry(AccountabiliBuddy.App.Services.Beeminder.BeeminderEntries.IdFor(dense.Id, "dense", oldDay), dense.Id, oldDay, null, 123, G.GoalEntrySource.Beeminder, at),
            new G.GoalEntry(AccountabiliBuddy.App.Services.Beeminder.BeeminderEntries.IdFor(dense.Id, "dense", cutDay), dense.Id, cutDay, null, 7, G.GoalEntrySource.Beeminder, at)] });
        GS.GoalLists applied = AccountabiliBuddy.App.Services.Beeminder.BeeminderEntries.Apply(bmStore.Lists, denseLink, bmToday.AddDays(-10), new Dictionary<DateOnly, double> { [bmToday] = 40 }, Guid.Empty, bmNow);
        List<G.GoalEntry> afterApply = applied.Entries.Where(entry => entry.GoalId == dense.Id).ToList();
        Check("bm1fix/apply: Apply deletes stored days only inside the covered window (day -5 goes; days -37 and -60 stay)",
            !afterApply.Any(entry => entry.Day == bmToday.AddDays(-5) && entry.IsLive) && afterApply.Any(entry => entry.Day == oldDay && entry.Value == 123) && afterApply.Any(entry => entry.Day == cutDay && entry.Value == 7)
            && afterApply.Any(entry => entry.Day == bmToday.AddDays(-10) == false && entry.Day == bmToday));
        // A real later read of the same goal (500 points: 12 days and a half) leaves those days alone too.
        bmClock.Now += TimeSpan.FromMinutes(31);
        bmHandler.Urls.Clear();
        await bmService.RefreshAsync(userAsked: true);
        List<G.GoalEntry> denseAfter = EntriesOf(dense.Id);
        Check("bm1fix/paging: a later read stops paging once the 14-day window is covered (3 calls here) and keeps the days it did not cover (-37, -60)",
            bmHandler.Urls.Count(url => url.Contains("/datapoints.json", StringComparison.Ordinal)) == 3 && denseAfter.Any(entry => entry.Day == oldDay && entry.Value == 123)
            && denseAfter.Any(entry => entry.Day == bmToday.AddDays(-20)) && denseAfter.Any(entry => entry.Day == cutDay && entry.Value == 7),
            $"calls={bmHandler.Urls.Count(url => url.Contains("/datapoints.json", StringComparison.Ordinal))} old={denseAfter.Any(entry => entry.Day == oldDay && entry.Value == 123)} d20={denseAfter.Any(entry => entry.Day == bmToday.AddDays(-20))} cut={denseAfter.Any(entry => entry.Day == cutDay && entry.Value == 7)} n={denseAfter.Count} failed={bmPoints.Failed} urls={string.Join(" | ", bmHandler.Urls.Select(u => u[^60..]))}");

        // Goal matching: slug first; a title only when exactly one goal has it; a title two goals share is skipped.
        bmHandler.DatapointsFor = null;
        G.Goal bySlug = MakeGoal2("BySlug", BeeRule("swim-1", G.GoalBeeminderDirection.Read));
        G.Goal byOneTitle = MakeGoal2("ByTitle", BeeRule("Swim title", G.GoalBeeminderDirection.Read));
        G.Goal byTwoTitles = MakeGoal2("ByTwo", BeeRule("Run", G.GoalBeeminderDirection.Read));
        await LinkOnly(bySlug, byOneTitle, byTwoTitles);
        bmHandler.GoalsJson = BmGoalsJson(("swim-1", "Swim title"), ("run-a", "Run"), ("run-b", "Run"), ("Run", "Other"));
        bmHandler.Datapoints["swim-1"] = "[{\"id\":\"s1\",\"daystamp\":\"20261112\",\"value\":3,\"timestamp\":1}]";
        bmHandler.Datapoints["run-a"] = "[{\"id\":\"r1\",\"daystamp\":\"20261112\",\"value\":9,\"timestamp\":1}]";
        bmHandler.Datapoints["run-b"] = "[{\"id\":\"r2\",\"daystamp\":\"20261112\",\"value\":8,\"timestamp\":1}]";
        bmHandler.Urls.Clear();
        bmClock.Now += TimeSpan.FromMinutes(31);
        await bmService.RefreshAsync(userAsked: true);
        List<string> matchCalls = bmHandler.Urls.Where(url => url.Contains("/datapoints.json", StringComparison.Ordinal)).ToList();
        Check("bm1fix/match: a slug is matched first (swim-1); a unique title falls back to its goal; 'Run' is the slug of 'Other' so the slug wins and run-a / run-b are never read for it",
            matchCalls.Count(url => url.Contains("/goals/swim-1/", StringComparison.Ordinal)) == 2 && !matchCalls.Any(url => url.Contains("/goals/run-a/", StringComparison.Ordinal) || url.Contains("/goals/run-b/", StringComparison.Ordinal)));
        var goalList = new[]
        {
            new AccountabiliBuddy.App.Services.Beeminder.BeeminderGoal("Run", "", 1, bmNow, "run-a"),
            new AccountabiliBuddy.App.Services.Beeminder.BeeminderGoal("Run", "", 1, bmNow, "run-b"),
            new AccountabiliBuddy.App.Services.Beeminder.BeeminderGoal("Swim", "", 1, bmNow, "swim"),
        };
        var found = AccountabiliBuddy.App.Services.Beeminder.BeeminderDatapointsService.FindGoal(goalList, "Run");
        var foundSwim = AccountabiliBuddy.App.Services.Beeminder.BeeminderDatapointsService.FindGoal(goalList, "Swim");
        var foundSlug = AccountabiliBuddy.App.Services.Beeminder.BeeminderDatapointsService.FindGoal(goalList, "run-b");
        Check("bm1fix/match: two goals titled 'Run' = ambiguous (no goal); one titled 'Swim' = that goal; a slug = its goal",
            found is { Goal: null, Ambiguous: true } && foundSwim.Goal?.Slug == "swim" && !foundSwim.Ambiguous && foundSlug.Goal?.Slug == "run-b");
        var swimChoices = new[] { new AccountabiliBuddy.App.ViewModels.GoalChoice("run-a", "Run"), new AccountabiliBuddy.App.ViewModels.GoalChoice("run-b", "Run"), new AccountabiliBuddy.App.ViewModels.GoalChoice("swim", "Swim") };
        AccountabiliBuddy.App.ViewModels.GoalSourceRowViewModel RowFor(string key, string? problem) => new(
            new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.Beeminder, BeeminderSlug: key, BeeminderDirection: G.GoalBeeminderDirection.Read),
            new AccountabiliBuddy.App.ViewModels.GoalEditorLookups([], [], true, swimChoices, false, "Read 2:05 PM", problem), false, _ => { }, () => { });
        var ambiguousRow = RowFor("Run", "Couldn't reach Beeminder · keeps the last values");
        var titleRow = RowFor("Swim", null);
        Check("bm1fix/row: a title two goals share shows 'Pick the Beeminder goal again' (with the failure line); a unique title picks its goal; the read time stays",
            ambiguousRow.BeeminderProblemText!.Contains("Pick the Beeminder goal again", StringComparison.Ordinal) && ambiguousRow.BeeminderProblemText.Contains("Couldn't reach", StringComparison.Ordinal)
            && ambiguousRow.BeeminderReadText == "Read 2:05 PM" && titleRow.SelectedBeeminder?.Key == "swim" && titleRow.BeeminderProblemText is null);

        // One failing goal does not starve the rest: a 404 skips that goal, a 500 or a network error stops the round.
        G.Goal failing = MakeGoal2("Failing", BeeRule("gone", G.GoalBeeminderDirection.Read));
        G.Goal healthy = MakeGoal2("Healthy", BeeRule("healthy", G.GoalBeeminderDirection.Read));
        await LinkOnly(failing, healthy);
        bmHandler.GoalsJson = BmGoalsJson(("gone", "Gone"), ("healthy", "Healthy"));
        bmHandler.Datapoints["healthy"] = "[{\"id\":\"h1\",\"daystamp\":\"20261112\",\"value\":4,\"timestamp\":1}]";
        bmHandler.SlugStatus["gone"] = System.Net.HttpStatusCode.NotFound;
        bmHandler.Urls.Clear();
        bmClock.Now += TimeSpan.FromMinutes(31);
        await bmService.RefreshAsync(userAsked: true);
        Check("bm1fix/isolation: a 404 on the first goal is skipped (flagged Failed) and the next goal is still read",
            bmPoints.Failed && EntriesOf(healthy.Id).Count == 1 && bmHandler.Urls.Count(url => url.Contains("/goals/healthy/datapoints.json", StringComparison.Ordinal)) == 1);
        bmHandler.SlugStatus["gone"] = System.Net.HttpStatusCode.BadGateway;
        await bmStore.ChangeAsync(null, (lists, _) => lists with { Entries = lists.Entries.Where(entry => entry.GoalId != healthy.Id).ToList() });
        bmHandler.Urls.Clear();
        bmClock.Now += TimeSpan.FromMinutes(31);
        await bmService.RefreshAsync(userAsked: true);
        Check("bm1fix/isolation: a 5xx stops the round (the second goal is not asked)",
            bmPoints.Failed && EntriesOf(healthy.Id).Count == 0 && !bmHandler.Urls.Any(url => url.Contains("/goals/healthy/datapoints.json", StringComparison.Ordinal)));
        bmHandler.SlugStatus.Clear();

        // The kick for a newly linked goal: five-minute minimum, and a kick that finds a read under way is kept.
        G.Goal kickA = MakeGoal2("KickA", BeeRule("kicka", G.GoalBeeminderDirection.Read));
        G.Goal kickB = MakeGoal2("KickB", BeeRule("kickb", G.GoalBeeminderDirection.Read));
        await LinkOnly(kickA);
        bmHandler.GoalsJson = BmGoalsJson(("kicka", "KickA"), ("kickb", "KickB"));
        bmHandler.Datapoints["kicka"] = "[{\"id\":\"ka\",\"daystamp\":\"20261112\",\"value\":1,\"timestamp\":1}]";
        bmHandler.Datapoints["kickb"] = "[{\"id\":\"kb\",\"daystamp\":\"20261112\",\"value\":2,\"timestamp\":1}]";
        bmClock.Now += TimeSpan.FromMinutes(31);
        await Settle(() => EntriesOf(kickA.Id).Count > 0);
        // Hold the datapoint call of kicka: the round runs, kickb is linked meanwhile, the kick finds the goals read busy and must not be lost.
        bmClock.Now += TimeSpan.FromMinutes(6);
        bmHandler.Gate = new TaskCompletionSource();
        bmHandler.GateSlug = "kicka";
        bmHandler.Entered = new TaskCompletionSource();
        Task<AccountabiliBuddy.App.Services.Beeminder.BeeminderRefresh> running = bmService.RefreshAsync(userAsked: true);
        await Task.WhenAny(bmHandler.Entered.Task, Task.Delay(5000));
        await LinkOnly(kickA, kickB);
        await Task.Delay(300);
        Check("bm1fix/kick: while a read is under way the new link is not read yet and nothing hammers (no kickb call)",
            !bmHandler.Urls.Any(url => url.Contains("/goals/kickb/", StringComparison.Ordinal)));
        bmHandler.Gate.SetResult();
        await running;
        await Settle(() => EntriesOf(kickB.Id).Count > 0 && bmHandler.Urls.Any(url => url.Contains("/goals/kickb/", StringComparison.Ordinal)) || true);
        for (int i = 0; i < 300 && EntriesOf(kickB.Id).Count == 0; i++) { await Task.Delay(100); } // the retry waits about 10 s
        Check("bm1fix/kick: the kick that found a read under way is retried and the new link is read (not lost)", EntriesOf(kickB.Id).Count == 1);
        // Two new links inside five minutes: the second waits for the minimum (no read at once).
        G.Goal kickC = MakeGoal2("KickC", BeeRule("kickc", G.GoalBeeminderDirection.Read));
        bmHandler.GoalsJson = BmGoalsJson(("kicka", "KickA"), ("kickb", "KickB"), ("kickc", "KickC"));
        bmHandler.Datapoints["kickc"] = "[{\"id\":\"kc\",\"daystamp\":\"20261112\",\"value\":3,\"timestamp\":1}]";
        bmHandler.Urls.Clear();
        bmClock.Now += TimeSpan.FromMinutes(1);
        await LinkOnly(kickA, kickB, kickC);
        await Task.Delay(500);
        Check("bm1fix/kick: a new link one minute after the last kick does not read at once (five-minute minimum)",
            EntriesOf(kickC.Id).Count == 0 && !bmHandler.Urls.Any(url => url.Contains("/goals/kickc/", StringComparison.Ordinal)));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(bmDir, true); } catch (IOException) { }
    }
}
