using AccountabiliBuddy.App.Services.Beeminder;
using AccountabiliBuddy.App.Services;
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
using AccountabiliBuddy.Core.Engine;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using G = AccountabiliBuddy.Core.Goals;
using GS = AccountabiliBuddy.App.Services.Goals;
using MI = Material.Icons.MaterialIconKind;
using System.Diagnostics.Tracing;
using System.Net.Sockets;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>
/// R8 (PC): R8.2 the Beeminder read link's chip and road (cached goals only, nothing stored from a datapoint) on the Goals row and detail, and R8.3 the
/// greyed "Coming soon…" tiles: unclickable, no connection (a process-wide network event listener, a source scan of every HttpRequestMessage / HttpClient
/// / CalendarNetwork user, and a reflection scan of the tile, editor and lookups types). Names start with "r8/".
/// </summary>
internal static class BeeminderChipAndRoadChecks
{
    delegate void Chk(string name, bool ok, string? detail = "");

    private static readonly string SrcRoot = RepoPaths.Root + "/src/";
    private static readonly string AppRoot = SrcRoot + "AccountabiliBuddy.App/";

    public static async Task RunAsync(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string? detail = "") => check("r8/" + name, ok, detail ?? string.Empty);
        Parser(Check);
        FixRound(Check);
        Texts(Check);
        await PageAsync(Check);
        await SoonTilesAsync(Check);
        NetworkScans(Check);
    }

    // ---- R8.2: goals.json -> the cached goal ----
    private static void Parser(Chk Check)
    {
        DateTimeOffset now = new(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
        const string json = """
            [
              {"slug":"reading","title":"Read","losedate":1794000000,"safebuf":3,"limsum":"+2 within 3 days","rate":3,"runits":"w","gunits":"pages","aggday":"sum"},
              {"slug":"strlen","losedate":1794000000,"safebuf":1,"rate":"1.5","runits":"d"},
              {"slug":"nounit","losedate":1794000000,"safebuf":1,"rate":2,"runits":"x"},
              {"slug":"norate","losedate":1794000000,"safebuf":1,"runits":"d"}
            ]
            """;
        using JsonDocument doc = JsonDocument.Parse(json);
        IReadOnlyList<BeeminderGoal> goals = BeeminderGoalsParser.Parse(doc.RootElement, now);
        BeeminderGoal Of(string slug) => goals.First(goal => goal.Slug == slug);
        Check("parser: rate, its unit and the goal's units are kept from goals.json", Of("reading") is { Rate: 3, RateUnit: "w", Units: "pages" }, string.Join("|", goals.Select(goal => $"{goal.Slug}:{goal.Rate}:{goal.RateUnit}")));
        Check("parser: a text rate is read; a missing rate is null", Of("strlen").Rate == 1.5 && Of("norate").Rate is null);
        Check("parser: the road line is Road · amount units a unit, then what's needed", BeeminderLinkTexts.RoadLine(Of("reading")) == "Road ends at 3 pages a week · +2 within 3 days", BeeminderLinkTexts.RoadLine(Of("reading")));
        Check("parser: without units the line has none; a half rate keeps its decimals", BeeminderLinkTexts.RoadLine(Of("strlen")) == "Road ends at 1.5 a day", BeeminderLinkTexts.RoadLine(Of("strlen")));
        Check("parser: an unknown rate unit or no rate gives no road line (nothing guessed)", BeeminderLinkTexts.RoadLine(Of("nounit")) is null && BeeminderLinkTexts.RoadLine(Of("norate")) is null);
        BeeminderGoal? old = JsonSerializer.Deserialize<BeeminderGoal>("{\"Title\":\"T\",\"Needed\":\"\",\"SafeDays\":2,\"DueAt\":\"2026-11-15T00:00:00+00:00\",\"Slug\":\"s\",\"AggDay\":\"sum\"}");
        Check("parser: an answer stored before R8.2 still loads, with no road", old is { Slug: "s", Rate: null, RateUnit: "", Units: "" } && BeeminderLinkTexts.RoadLine(old) is null);
        Check("parser: the sync file's summary is unchanged (no rate, no units, no slug leaves the PC)",
            typeof(SyncBeeminderGoal).GetProperties().Select(property => property.Name).Order().SequenceEqual(["DueAt", "Needed", "SafeDays", "Title"]));
        Check("parser: only a day's number and its id are kept from a datapoint (no comment field exists), and the new text code never reads one",
            typeof(BeeminderDatapoint).GetProperties().Select(property => property.Name).Order().SequenceEqual(["Day", "Id", "Order", "Value"])
            && !Regex.IsMatch(File.ReadAllText(AppRoot + "Services/Beeminder/BeeminderLinkTexts.cs"), @"\.(GetProperty|TryGetProperty)\(""comment"));
    }

    // ---- R8 fix round: odd numbers, hour, negative / tiny rates ----
    private static void FixRound(Chk Check)
    {
        DateTimeOffset now = new(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
        const string json = """
            [
              {"slug":"nan","losedate":1794000000,"safebuf":1,"rate":"NaN","runits":"d"},
              {"slug":"inf","losedate":1794000000,"safebuf":1,"rate":"Infinity","runits":"d"},
              {"slug":"big","losedate":1794000000,"safebuf":"1e999","rate":"1e999","runits":"d"},
              {"slug":"hour","losedate":1794000000,"safebuf":1,"rate":3,"runits":"h"},
              {"slug":"neg","losedate":1794000000,"safebuf":1,"rate":-3,"runits":"w","gunits":"lb"},
              {"slug":"tiny","losedate":1794000000,"safebuf":1,"rate":0.001,"runits":"d"}
            ]
            """;
        using JsonDocument doc = JsonDocument.Parse(json);
        IReadOnlyList<BeeminderGoal> goals = BeeminderGoalsParser.Parse(doc.RootElement, now);
        BeeminderGoal Of(string slug) => goals.First(goal => goal.Slug == slug);
        Check("s1: NaN, Infinity and 1e999 are no rate (the road line is left out)", Of("nan").Rate is null && Of("inf").Rate is null && Of("big").Rate is null
            && BeeminderLinkTexts.RoadLine(Of("nan")) is null && BeeminderLinkTexts.RoadLine(Of("big")) is null);
        Check("s1: the kept answer still serializes (a non-finite number would throw)", JsonSerializer.Serialize(goals, new JsonSerializerOptions(JsonSerializerDefaults.Web)).Length > 0);
        Check("s1: a non-finite safebuf falls back to the days left, not a crash", Math.Abs(Of("big").SafeDays) < 100000);
        Check("nit: an hour is 'an hour'", BeeminderLinkTexts.RoadLine(Of("hour")) == "Road ends at 3 an hour", BeeminderLinkTexts.RoadLine(Of("hour")));
        Check("nit: a negative rate reads by its size and a tiny one as under 0.01", BeeminderLinkTexts.RoadLine(Of("neg")) == "Road ends at 3 lb a week" && BeeminderLinkTexts.RoadLine(Of("tiny")) == "Road ends at under 0.01 a day",
            BeeminderLinkTexts.RoadLine(Of("neg")) + " | " + BeeminderLinkTexts.RoadLine(Of("tiny")));
    }

    // ---- R8.2: the words ----
    private static void Texts(Chk Check)
    {
        TimeZoneInfo zone = TimeZoneInfo.Utc;
        DateTimeOffset now = new(2026, 11, 14, 10, 0, 0, TimeSpan.Zero);
        BeeminderGoal Make(string slug, string title, int safe, DateTimeOffset due, double? rate = null, string unit = "") =>
            new(title, "+1 within 2 days", safe, due, slug, "sum", rate, unit, "");
        BeeminderGoal reading = Make("reading", "Read", 3, now.AddDays(3), 2, "d");
        BeeminderLinkInfo chip = BeeminderLinkTexts.For("reading", [reading], now, zone);
        Check("chip: slug and safe days, like the board (Beeminder · slug · N safe days)", chip.Chip == "Beeminder · reading · 3 safe days" && !chip.IsDueToday, chip.Chip);
        Check("chip: one safe day is singular", BeeminderLinkTexts.For("reading", [reading with { SafeDays = 1 }], now, zone).Chip == "Beeminder · reading · 1 safe day");
        Check("chip: the row's chip drops the slug (so the safe days fit the narrowest list); a goal not in the list is just Beeminder", chip.RowChip == "Beeminder · 3 safe days" && BeeminderLinkTexts.For("gone", [reading], now, zone).RowChip == "Beeminder", chip.RowChip);
        BeeminderLinkInfo due = BeeminderLinkTexts.For("reading", [reading with { SafeDays = 0, DueAt = now.AddHours(4) }], now, zone);
        Check("chip: no buffer or a deadline today reads due today and is amber", due.Chip == "Beeminder · reading · due today" && due.IsDueToday, due.Chip);
        Check("chip: a deadline today is due today even with safe days left from an older read",
            BeeminderLinkTexts.For("reading", [reading with { SafeDays = 2, DueAt = now.AddHours(1) }], now, zone).IsDueToday);
        Check("chip: the road is the pace line when the cached goal has it, and absent when it has none", chip.Road == "Road ends at 2 a day · +1 within 2 days" && BeeminderLinkTexts.For("reading", [reading with { Rate = null }], now, zone).Road is null, chip.Road);
        BeeminderLinkInfo byTitle = BeeminderLinkTexts.For("Read", [reading], now, zone);
        Check("chip: a link made before ADR 84 (its title) finds the goal when the title is unique", byTitle.Chip == "Beeminder · reading · 3 safe days", byTitle.Chip);
        BeeminderLinkInfo ambiguous = BeeminderLinkTexts.For("Read", [reading, reading with { Slug = "other" }], now, zone);
        Check("chip: a title that fits two goals is not guessed (key only, no road)", ambiguous.Chip == "Beeminder · Read" && ambiguous.Road is null, ambiguous.Chip);
        BeeminderLinkInfo missing = BeeminderLinkTexts.For("gone", [reading], now, zone);
        Check("chip: a goal not in the cached list still shows its slug, nothing else", missing.Chip == "Beeminder · gone" && missing.Road is null && !missing.IsDueToday, missing.Chip);
        Check("chip: Today's Beeminder row says the same safe-days words (one source of text)",
            new BeeminderGoalRowViewModel(reading, now, zone).SafeText == "3 safe days" && new BeeminderGoalRowViewModel(reading with { SafeDays = 0 }, now, zone).SafeText == "Due today");
    }

    // ---- R8.2: the Goals page ----
    private static async Task PageAsync(Chk Check)
    {
        var protector = new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector();
        string dir = DataDirGuard.NewFolder("r8");
        DateTime local = new(2026, 11, 14, 10, 30, 0);
        var clock = new Clock(new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)));
        var db = new LocalDatabase(dir);
        var docs = new SqliteJsonDocumentStore(db, clock);
        var config = new ConfigurationService(new SqliteProfileStore(db, clock), docs, clock);
        var sessions = new SessionController(new SessionEngine(clock), config, clock);
        var daily = new GoalService(docs);
        daily.LoadBlocking();
        var store = new GS.GoalStore(docs, protector, clock);
        GS.GoalsMigration.RunBlocking(db, store, clock, dir);
        var goals = new GS.GoalsService(store, daily, sessions, clock, () => false, () => false, () => TimeSpan.FromMinutes(10));
        var data = new GS.GoalSourceDataService((_, _) => Task.FromResult<IReadOnlyList<SessionRecord>>([]), () => [[]], _ => null, _ => false, () => false, store, clock);
        await data.ReloadAsync();
        DateTimeOffset at = clock.GetUtcNow();
        async Task<Guid> Add(string name, params G.GoalSourceRule[] rules)
        {
            Guid id = Guid.NewGuid();
            await goals.AddGoalAsync(new G.Goal(id, GS.GoalDefaults.WorkAreaId, name, "menu_book", "#2E7D6B", G.GoalKind.Amount, new G.GoalTarget(G.GoalPeriod.Day, 10, G.GoalUnit.Count), rules, at.AddDays(-5), 9, at));
            return id;
        }

        G.GoalSourceRule Bee(string slug, G.GoalBeeminderDirection direction, bool automatic = true) =>
            new(Guid.NewGuid(), G.GoalSourceType.Beeminder, BeeminderSlug: slug, BeeminderDirection: direction, Automatic: automatic);
        Guid linked = await Add("Linked", Bee("reading", G.GoalBeeminderDirection.Read));
        Guid sender = await Add("Sender", Bee("reading", G.GoalBeeminderDirection.Send));
        Guid off = await Add("Off", Bee("reading", G.GoalBeeminderDirection.Read, automatic: false));
        Guid plain = await Add("Plain", new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.Hand));
        var asked = new List<string>();
        BeeminderGoal reading = new("Read", "+2 within 3 days", 3, clock.GetUtcNow().AddDays(3), "reading", "sum", 3, "w", "pages");
        IReadOnlyList<BeeminderGoal> cached = [reading];
        var page = new GoalsViewModel(goals, data, () => false)
        {
            BeeminderLinkFor = key =>
            {
                asked.Add(key);
                return BeeminderLinkTexts.For(key, cached, clock.GetUtcNow(), TimeZoneInfo.Local);
            },
        };
        page.SetShown(true);
        GoalRowViewModel Row(Guid id) => page.List.Rows[id];
        Check("page: a goal with a switched-on Beeminder Read link shows the chip on its row (safe days; the slug is the tooltip)",
            Row(linked).BeeminderChip == "Beeminder · 3 safe days" && Row(linked).BeeminderChipTip == "Beeminder · reading · 3 safe days" && Row(linked).HasBeeminderChip, Row(linked).BeeminderChip);
        Check("page: Send, a switched-off link and a goal with no Beeminder source show no chip",
            !Row(sender).HasBeeminderChip && !Row(off).HasBeeminderChip && !Row(plain).HasBeeminderChip);
        Check("page: the cached list is asked only for the Read link's key (nothing else is looked up, nothing fetched)", asked.Count > 0 && asked.All(key => key == "reading") && asked.Count <= 2, string.Join(",", asked));
        page.Select(linked);
        Check("page: the detail shows the chip and the road as the pace line", page.Detail.BeeminderChip == "Beeminder · reading · 3 safe days" && page.Detail.HasBeeminderChip
            && page.Detail.BeeminderRoad == "Road ends at 3 pages a week · +2 within 3 days" && page.Detail.HasBeeminderRoad, page.Detail.BeeminderRoad);
        page.Select(plain);
        Check("page: a goal without a link shows neither chip nor road in the detail", !page.Detail.HasBeeminderChip && !page.Detail.HasBeeminderRoad);
        page.Select(linked);
        cached = [reading with { Rate = null, SafeDays = 0, DueAt = clock.GetUtcNow() }];
        page.MarkChanged();
        Check("page: a new read redraws it: due today (amber), and no road when the new answer has none",
            Row(linked).BeeminderChip == "Beeminder · due today" && Row(linked).IsBeeminderDueToday && page.Detail.BeeminderRoad is null && !page.Detail.HasBeeminderRoad, Row(linked).BeeminderChip);
        page.BeeminderLinkFor = _ => null;
        page.MarkChanged();
        Check("page: without a token (no list) the chip and the road go", !Row(linked).HasBeeminderChip && !page.Detail.HasBeeminderChip && page.Detail.BeeminderRoad is null);
        page.BeeminderLinkFor = null;
        page.MarkChanged();
        Check("page: with no hook at all nothing shows and nothing breaks", !Row(linked).HasBeeminderChip);
        string list = File.ReadAllText(AppRoot + "Views/GoalListView.axaml");
        string detail = File.ReadAllText(AppRoot + "Views/GoalDetailView.axaml");
        Check("scan/axaml: the row chip trims inside its line and the detail wraps chip and road (nothing fixed-width)",
            list.Contains("Text=\"{Binding BeeminderChip}\" TextTrimming=\"CharacterEllipsis\"") && detail.Contains("x:Name=\"BeeminderLine\"") && detail.Contains("x:Name=\"BeeminderRoadText\""));
        Check("scan/no-fetch: the new Beeminder text code uses no network type",
            !Regex.IsMatch(File.ReadAllText(AppRoot + "Services/Beeminder/BeeminderLinkTexts.cs") + File.ReadAllText(AppRoot + "Services/Beeminder/BeeminderLinkInfo.cs"), @"CalendarNetwork|HttpClient|HttpRequestMessage"));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    // ---- R8.3: the greyed tiles ----
    private static GoalEditorLookups Lookups() => new([], [], true, [new GoalChoice("reading", "Read", Note: "+2 · 3 safe days")], false);

    private static async Task SoonTilesAsync(Chk Check)
    {
        var goal = new G.Goal(Guid.NewGuid(), GS.GoalDefaults.WorkAreaId, "g", "monitor", "#2E7D6B", G.GoalKind.Amount, new G.GoalTarget(G.GoalPeriod.Day, 5, G.GoalUnit.Count), [],
            DateTimeOffset.Parse("2026-11-01T00:00:00Z"), 5, DateTimeOffset.Parse("2026-11-01T00:00:00Z"));
        using var control = new NetListener();
        await ControlRequestAsync();
        Check("soon/control: the listener does see a real HTTP request to a loopback port (so silence below means something)", control.Count > 0, control.Count.ToString());
        using var net = new NetListener();
        var editor = new GoalSourcesEditorViewModel();
        editor.Load(goal, Lookups());
        string[] expected = ["garmin", "focusmate", "toggl", "rescueTime", "github", "strava", "webhook", "csv"];
        Check("soon: the eight placeholders are there, in order", editor.SoonTiles.Select(tile => tile.Key).SequenceEqual(expected), string.Join(",", editor.SoonTiles.Select(tile => tile.Key)));
        int rowsBefore = editor.Rows.Count;
        int before = net.Count;
        foreach (GoalSourceTileViewModel tile in editor.SoonTiles)
        {
            tile.AddCommand.Execute(null);
            tile.AddCommand.Execute(tile);
        }

        Check("soon: every placeholder is inert: no add action, cannot execute, says Coming soon… and Not available yet",
            editor.SoonTiles.All(tile => tile.IsComingSoon && !tile.CanAdd && !tile.AddCommand.CanExecute(null) && tile.ButtonText == "Coming soon…" && tile.Tooltip == "Not available yet" && tile.Type is null),
            string.Join("|", editor.SoonTiles.Select(tile => tile.ButtonText + "/" + tile.Tooltip)));
        Check("soon: pressing them adds no source row and changes nothing", editor.Rows.Count == rowsBefore);
        Check("soon: loading the editor and pressing them made no network event at all", net.Count == before, string.Join(",", net.Seen.Take(5)));
        editor.SoonTiles.First().IsLocked = false;
        Check("soon: even unlocked and not added, a placeholder stays unavailable", !editor.SoonTiles.First().CanAdd);
        string dialog = File.ReadAllText(AppRoot + "Views/GoalEditorDialog.axaml");
        int start = dialog.IndexOf("ItemsSource=\"{Binding SoonTiles}\"", StringComparison.Ordinal);
        int end = dialog.IndexOf("</ItemsControl>", start, StringComparison.Ordinal);
        string template = start >= 0 && end > start ? dialog[start..end] : "?";
        Check("soon/axaml: the placeholder template is a plain Border: no button, command, click, tap, key or pointer handler",
            template.Contains("<Border Classes=\"tile soon\"") && !Regex.IsMatch(template, @"<Button|Command=|Click=|Tapped|PointerPressed|KeyDown|Focusable=""True""|IsTabStop=""True""") && template.Contains("Text=\"Coming soon…\""));
        Check("soon/axaml: the Beeminder Send and Both pills are plain Borders marked Coming soon (Read is the only direction)",
            Regex.Matches(dialog, @"<Border Classes=""pill"" Opacity=""0.45"" ToolTip.Tip=""Coming soon""><TextBlock Text=""(Send|Both)"" /></Border>").Count == 2);
        string tileSource = File.ReadAllText(AppRoot + "ViewModels/GoalSourceTileViewModel.cs");
        Check("soon: a tile is greyed exactly when it has no add action, and the add runs only when CanAdd", tileSource.Contains("IsComingSoon => _add is null") && tileSource.Contains("if (CanAdd)"));
        Check("soon: the weight source is Coming soon in Core (ADR 81 is Proposed), and no weight tile is offered",
            G.GoalSources.AvailabilityOf(G.GoalSourceType.HealthWeight) == G.GoalSourceAvailability.ComingSoon
            && editor.Tiles.All(tile => tile.Type != G.GoalSourceType.HealthWeight) && editor.SoonTiles.All(tile => tile.Type != G.GoalSourceType.HealthWeight));
    }

    private static async Task ControlRequestAsync()
    {
        var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        int port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        Task server = Task.Run(async () =>
        {
            using TcpClient client = await tcp.AcceptTcpClientAsync();
            using NetworkStream stream = client.GetStream();
            var buffer = new byte[4096];
            _ = await stream.ReadAsync(buffer);
            byte[] reply = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok");
            await stream.WriteAsync(reply);
        });
        using var http = new HttpClient();
        using HttpResponseMessage response = await http.GetAsync($"http://127.0.0.1:{port}/");
        await server;
        tcp.Stop();
        await Task.Delay(50);
    }

    // ---- R8.3: no path builds a request for them ----
    private static void NetworkScans(Chk Check)
    {
        string[] allSources = Directory.EnumerateFiles(SrcRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains("/obj/") && !path.Contains("\\obj\\") && !path.Contains("/bin/") && !path.Contains("\\bin\\"))
            .Where(path => !path.Contains("AccountabiliBuddy.AppChecks") && !path.Contains("AccountabiliBuddy.Checks"))
            .ToArray();
        string[] requesters = allSources.Where(path => Regex.IsMatch(File.ReadAllText(path), @"\bHttpRequestMessage\b|\bHttpClient\b|\bWebRequest\b|\bWebClient\b"))
            .Select(path => Path.GetFileName(path)).Order().ToArray();
        Check("net/allowlist: only CalendarNetwork builds an HttpRequestMessage or uses an HttpClient anywhere in src", requesters.SequenceEqual(["CalendarNetwork.cs"]), string.Join(",", requesters));
        string[] networkUsers = allSources.Where(path => Regex.IsMatch(File.ReadAllText(path), @"\bCalendarNetwork\b") && Path.GetFileName(path) != "CalendarNetwork.cs")
            .Select(path => Path.GetFileName(path)).ToArray();
        string[] placeholderFiles =
        [
            "GoalSourceTileViewModel.cs", "GoalSourcesEditorViewModel.cs", "GoalSourceRowViewModel.cs", "GoalEditorLookups.cs", "GoalEditorViewModel.cs", "GoalSourceIcons.cs",
            "GoalChoice.cs", "GoalSources.cs", "GoalSourceAvailability.cs", "GoalSourceType.cs", "GoalSourceRule.cs", "GoalBeeminderDirection.cs",
        ];
        string[] touching = networkUsers.Intersect(placeholderFiles).ToArray();
        Check("net/users: no file of the goal-source editor, its tiles, its lookups or the source rules mentions CalendarNetwork", touching.Length == 0, string.Join(",", touching));
        Check("net/users: the files that use CalendarNetwork are services and wiring, none a tile, an editor or a view model of the goal sources",
            networkUsers.All(file => !file.StartsWith("GoalSource") && !file.StartsWith("GoalEditor") && !file.EndsWith("TileViewModel.cs")), string.Join(",", networkUsers.Order()));
        Type[] guarded = [typeof(GoalSourceTileViewModel), typeof(GoalSourcesEditorViewModel), typeof(GoalSourceRowViewModel), typeof(GoalEditorLookups), typeof(GoalEditorViewModel)];
        const System.Reflection.BindingFlags All = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        bool typed = guarded.SelectMany(type => type.GetConstructors(All).SelectMany(ctor => ctor.GetParameters().Select(parameter => parameter.ParameterType))
                .Concat(type.GetFields(All).Select(field => field.FieldType))
                .Concat(type.GetProperties(All).Select(property => property.PropertyType)))
            .Any(member => typeof(CalendarNetwork).IsAssignableFrom(member) || typeof(HttpMessageHandler).IsAssignableFrom(member) || member == typeof(HttpClient));
        Check("net/types: the tile, editor, row and lookups types hold no CalendarNetwork, HttpClient or handler (constructor, field or property)", !typed);
        string[] mentioning = placeholderFiles.SelectMany(file => allSources.Where(path => Path.GetFileName(path) == file))
            .Where(path => Regex.IsMatch(File.ReadAllText(path), @"https?://|new Uri\(|HttpClient|HttpRequestMessage|CalendarNetwork|OpenInBrowser|Process\.Start")).Select(path => Path.GetFileName(path)).ToArray();
        Check("net/text: those files hold no address, no Uri, no browser launch and no process start", mentioning.Length == 0, string.Join(",", mentioning));
    }

    /// <summary>Counts every event the .NET networking event sources raise while it is alive (HTTP, sockets, name resolution).</summary>
    private sealed class NetListener : EventListener
    {
        private int _count;
        private readonly List<string> _seen = [];

        public int Count => Volatile.Read(ref _count);

        public IReadOnlyList<string> Seen
        {
            get
            {
                lock (_seen)
                {
                    return _seen.ToList();
                }
            }
        }

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name is "System.Net.Http" or "System.Net.Sockets" or "System.Net.NameResolution" or "System.Net.Security")
            {
                EnableEvents(source, EventLevel.Verbose, EventKeywords.All);
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs data)
        {
            Interlocked.Increment(ref _count);
            lock (_seen)
            {
                _seen.Add(data.EventSource.Name + ":" + data.EventName);
            }
        }
    }
}
