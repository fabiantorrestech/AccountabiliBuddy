using AccountabiliBuddy.App.Services.Sync;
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
using AccountabiliBuddy.Core.Sync;
using G = AccountabiliBuddy.Core.Goals;
using GS = AccountabiliBuddy.App.Services.Goals;
using System.Text;

namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>
/// GS3b review fixes (ADR 79, relay retention and quota, owner 2026-11-13): a fake relay that enforces 64 files, 4 MiB, 30-day expiry, 429 on a
/// new name when full, 120 requests a minute and own files only; simulated years with 1, 3 and 5 devices; the late joiner; the older-app
/// gate; the other review items. Names start with "gs3bfix/". No network.
/// </summary>
internal static class GoalHistoryFilesFixChecks
{
    static readonly Guid G1 = Guid.Parse("33333333-0000-0000-0000-0000000000a1");

    static DateTimeOffset Utc(int year, int month, int day, int hour = 12) => new(year, month, day, hour, 0, 0, TimeSpan.Zero);

    static Guid DevId(int i) => Guid.Parse($"{(char)('a' + i)}0000000-0000-0000-0000-0000000000{i:x2}");

    sealed class Sim
    {
        public required Clock Clock { get; init; }

        public required GoalHistoryBackend Backend { get; init; }

        public required List<GoalHistoryDevice> Devices { get; init; }

        public required List<GoalHistoryFakeStore> Stores { get; init; }

        public int MaxHistory { get; set; }

        public int MaxTotal { get; set; }

        public int GroupFull { get; set; }

        public int MaxRequestsPerPass { get; set; }

        public int Unreadable { get; set; }

        public int Passes { get; set; }

        public int Steps { get; set; }

        public SyncKey Key { get; set; } = null!;

        public string MaxDetail { get; set; } = "";

        public IReadOnlyDictionary<string, G.GoalHistoryFileKey> Candidates { get; set; } = new Dictionary<string, G.GoalHistoryFileKey>();

        public int HistoryFiles => Backend.Files.Count(file => GoalHistoryNames.IsHistoryFile(file.Value.Bytes));

        public async Task Step(SyncKey key, int days, bool addEntries, bool exchange)
        {
            Clock.Now += TimeSpan.FromDays(days);
            Steps++;
            if (exchange)
            {
                for (int i = 1; i < Devices.Count; i++)
                {
                    await Devices[i].Hear(Devices[0]);
                    await Devices[0].Hear(Devices[i]);
                }
            }

            for (int i = 0; i < Devices.Count; i++)
            {
                GoalHistoryDevice device = Devices[i];
                if (addEntries)
                {
                    await device.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), G1, DateOnly.FromDateTime(Clock.Now.UtcDateTime), null, 1, G.GoalEntrySource.Hand, Clock.Now));
                }
            }

            for (int i = 0; i < Devices.Count; i++)
            {
                GoalHistoryDevice device = Devices[i];
                Clock.Now += TimeSpan.FromMinutes(2);
                foreach (GoalHistoryDevice other in Devices.Where(o => o != device))
                {
                    device.Known[other.Id] = (true, Clock.Now);
                }

                Backend.Files[$"{(char)('0' + i)}ffffffffffff.absync"] = ([1, 2, 3], Clock.Now); // this device's sync file
                int before = Stores[i].Requests;
                GoalHistoryRun run = await device.History.RunAsync(Stores[i], CancellationToken.None);
                Passes++;
                GroupFull += run.GroupFull;
                Unreadable += run.Unreadable;
                MaxRequestsPerPass = Math.Max(MaxRequestsPerPass, Stores[i].Requests - before);
                if (HistoryFiles > MaxHistory)
                {
                    MaxDetail = Clock.Now.ToString("yyyy-MM-dd") + " " + string.Join(" ", Backend.Files.Select(f => G.GoalHistoryCodec.OpenMonth(f.Value.Bytes, Key) is { } m ? $"M{m.DeviceId.ToString()[0]}{m.Year % 100}{m.Month:D2}" : G.GoalHistoryCodec.OpenYear(f.Value.Bytes, Key) is { } y ? $"Y{y.Year}" : "-").Order());
                }

                MaxHistory = Math.Max(MaxHistory, HistoryFiles);
                MaxTotal = Math.Max(MaxTotal, Backend.Files.Count);
            }
        }
    }

    static Sim MakeSim(Func<string, Guid, Clock, GoalHistoryDevice> make, SyncKey key, int n, bool oneBlocks)
    {
        var clock = new Clock(Utc(2026, 1, 5));
        var backend = new GoalHistoryBackend(clock) { EnforceRate = true };
        var ids = Enumerable.Range(0, n).Select(DevId).ToList();
        var candidates = GoalHistoryNames.Candidates(key.GroupId, ".absync", ids.Append(Guid.Parse("00000000-0000-0000-0000-0000000000f0")).Append(Guid.Parse("f0000000-0000-0000-0000-0000000000f1")), 2045);
        backend.OwnerOf = name => candidates.TryGetValue(name, out G.GoalHistoryFileKey? fileKey) ? fileKey.DeviceId : null;
        backend.PutAudit = name => candidates.TryGetValue(name, out G.GoalHistoryFileKey? fileKey) && fileKey.Kind == G.GoalHistoryFileKind.Month
            && fileKey.DeviceId != DevId(0) && !G.GoalHistoryRules.IsOpen(fileKey.Year, fileKey.Month!.Value, clock.Now);
        var devices = ids.Select((id, i) => make($"S{n}{i}", id, clock)).ToList();
        if (oneBlocks && n > 1)
        {
            // An app that sends goal parts but never says which year files it merged (a phone before it learns the marker): it holds the
            // roller's finished months back for good.
            devices[^1].D.Sync.YearsMerged = () => null;
        }

        var stores = devices.Select(d => new GoalHistoryFakeStore(backend, relay: true, d.Id)).ToList();
        return new Sim { Clock = clock, Backend = backend, Devices = devices, Stores = stores, Candidates = candidates, Key = key };
    }

    public static async Task RunAsync(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") { Console.Error.WriteLine("mark " + name[..Math.Min(70, name.Length)]); check(name, ok, detail); }
        SyncKey key = SyncKey.FromSecret(Enumerable.Range(31, SyncKey.SecretBytes).Select(i => (byte)i).ToArray());
        var devices = new List<GoalHistoryDevice>();
        GoalHistoryDevice Make(string name, Guid id, Clock clock) { var d = new GoalHistoryDevice(name, id, clock, key); devices.Add(d); return d; }

        // ================================================================ simulated years: 1, 3, 5 devices, steady state on the relay
        async Task<Sim> Simulate(int n, int years, bool oneBlocks)
        {
            Sim sim = MakeSim(Make, key, n, oneBlocks);
            await sim.Devices[0].D.Goals.AddGoalAsync(GoalSyncDevice.Habit(G1, GS.GoalDefaults.WorkAreaId, "Run", sim.Clock.Now));
            for (int i = 1; i < n; i++)
            {
                await sim.Devices[i].Hear(sim.Devices[0]);
                await sim.Devices[0].Hear(sim.Devices[i]);
            }

            int steps = years * 73; // 5-day steps: the 25-day re-put always comes before the relay's 30 days
            for (int step = 1; step <= steps; step++)
            {
                await sim.Step(key, 5, addEntries: step % 3 == 0, exchange: step % 6 == 0);
            }

            return sim;
        }

        var results = new Dictionary<string, Sim>();
        string? only = Environment.GetEnvironmentVariable("GS3BFIX_SIMS");
        foreach ((string label, int n, bool blocks) in new[] { ("1 device", 1, false), ("3 devices", 3, false), ("5 devices", 5, false), ("5 devices, one never says it merged a year", 5, true) })
        {
            if (only is not null && !only.Split(',').Contains(label[..1] + (blocks ? "b" : "")))
            {
                continue;
            }

            Console.Error.WriteLine($"mark sim {label}");
            Sim sim = await Simulate(n, 10, blocks);
            results[label] = sim;
            Check($"gs3bfix/steady {label}: over 10 simulated years the relay holds at most 48 history files (together with the sync files at most 64), never a 429, own files only, at most 40 requests a pass, nothing over 120 a minute",
                sim.MaxHistory <= 48 && sim.MaxTotal <= 64 && sim.Backend.Rejected429 == 0 && sim.GroupFull == 0 && sim.Backend.NotOwnFiles == 0 && sim.MaxRequestsPerPass <= 40 && sim.Backend.RateRejected == 0,
                $"maxHistory={sim.MaxHistory} maxTotal={sim.MaxTotal} 429={sim.Backend.Rejected429} groupFull={sim.GroupFull} notOwn={sim.Backend.NotOwnFiles} maxReq={sim.MaxRequestsPerPass} rate={sim.Backend.RateRejected} unreadable={sim.Unreadable} at={sim.MaxDetail.Length}c state=[{string.Join(";", sim.Devices.Select(d => { var t = d.State.Value.Transport("relay"); return $"w{t.Written.Count} r{t.Removed.Count} y{t.Years.Count} mk{d.State.Value.OwnMarker.Count}"; }))}]");
            if (!blocks)
            {
                Check($"gs3bfix/retention {label}: on the relay only the roller keeps finished month files; the other devices never put a month that is no longer open (the file lingers at most 30 days, as the relay expires it)",
                    sim.Backend.PutViolations == 0, $"violations={sim.Backend.PutViolations}");
            }
        }

        if (results.ContainsKey("5 devices, one never says it merged a year"))
        {
            Sim sim = results["5 devices, one never says it merged a year"];
            var rollerMonths = sim.Backend.Files.Select(file => G.GoalHistoryCodec.OpenMonth(file.Value.Bytes, key)).OfType<G.GoalHistoryMonth>().Where(month => month.DeviceId == DevId(0)).ToList();
            int yearFiles = sim.Backend.Files.Count(file => G.GoalHistoryCodec.OpenYear(file.Value.Bytes, key) is not null);
            int quota = G.GoalHistoryRules.RelayQuota(yearFiles, 5);
            Check("gs3bfix/quota: with removal blocked for good the roller's finished months pile up, and its relay files stay within floor((64 - 16 - yearFiles) / devices), newest months first",
                rollerMonths.Count > 0 && rollerMonths.Count <= G.GoalHistoryRules.RelayQuota(yearFiles - 1, 5) && rollerMonths.Max(month => month.Year * 12 + month.Month) >= 2035 * 12 + 12
                && G.GoalHistoryRules.MonthsOf(sim.Devices[0].D.Store.Lists.Entries).Count > quota, $"rollerFiles={rollerMonths.Count} quota={quota} yearFiles={yearFiles}");
        }

        // ---- a late joiner: a device with no files joins a group with 3 years of history on the relay
        {
            var clk = new Clock(Utc(2026, 1, 5));
            var backend = new GoalHistoryBackend(clk) { EnforceRate = true };
            Guid lowId = Guid.Parse("00000000-0000-0000-0000-0000000000f0");
            Guid highId = Guid.Parse("f0000000-0000-0000-0000-0000000000f1");
            var candidates = GoalHistoryNames.Candidates(key.GroupId, ".absync", Enumerable.Range(0, 3).Select(DevId).Append(lowId).Append(highId), 2045);
            backend.OwnerOf = name => candidates.TryGetValue(name, out G.GoalHistoryFileKey? fileKey) ? fileKey.DeviceId : null;
            var team = Enumerable.Range(0, 3).Select(i => Make($"J{i}", DevId(i), clk)).ToList();
            var stores = team.Select(d => new GoalHistoryFakeStore(backend, true, d.Id)).ToList();
            var sim = new Sim { Clock = clk, Backend = backend, Devices = team, Stores = stores, Key = key };
            await team[0].D.Goals.AddGoalAsync(GoalSyncDevice.Habit(G1, GS.GoalDefaults.WorkAreaId, "Run", clk.Now));
            for (int i = 1; i < 3; i++) { await team[i].Hear(team[0]); await team[0].Hear(team[i]); }
            for (int step = 1; step <= 4 * 73; step++)
            {
                await sim.Step(key, 5, addEntries: step % 3 == 0, exchange: step % 6 == 0);
            }

            // The joiner with the lowest id becomes the roller: its first runs put the newest months only, at most its quota.
            GoalHistoryDevice low = Make("JL", lowId, clk);
            var lowStore = new GoalHistoryFakeStore(backend, true, lowId);
            foreach (GoalHistoryDevice other in team) { await low.Hear(other); }
            for (int pass = 0; pass < 8; pass++)
            {
                clk.Now += TimeSpan.FromMinutes(3);
                await low.History.RunAsync(lowStore, CancellationToken.None);
            }

            int years = backend.Files.Count(file => G.GoalHistoryCodec.OpenYear(file.Value.Bytes, key) is not null);
            var lowMonths = backend.Files.Select(file => G.GoalHistoryCodec.OpenMonth(file.Value.Bytes, key)).OfType<G.GoalHistoryMonth>().Where(month => month.DeviceId == lowId)
                .Select(month => (month.Year, month.Month)).OrderByDescending(m => m).ToList();
            var heldMonths = G.GoalHistoryRules.MonthsOf(low.D.Store.Lists.Entries).OrderByDescending(m => m).ToList();
            int quota = G.GoalHistoryRules.RelayQuota(years, 4);
            Check("gs3bfix/late-joiner: a joiner that becomes the roller and holds 3 years of months puts, on its first runs, only its quota of the NEWEST months and no more than 48 history files exist",
                lowMonths.Count > 0 && lowMonths.Count <= quota && lowMonths.SequenceEqual(heldMonths.Take(lowMonths.Count)) && heldMonths.Count > quota
                && backend.Files.Count(file => GoalHistoryNames.IsHistoryFile(file.Value.Bytes)) <= 48 && backend.Rejected429 == 0 && backend.NotOwnFiles == 0,
                $"put={lowMonths.Count} quota={quota} held={heldMonths.Count} history={backend.Files.Count(file => GoalHistoryNames.IsHistoryFile(file.Value.Bytes))} 429={backend.Rejected429}");

            // A joiner that is not the roller keeps only its open months on the relay however much it holds.
            GoalHistoryDevice high = Make("JH", highId, clk);
            var highStore = new GoalHistoryFakeStore(backend, true, highId);
            foreach (GoalHistoryDevice other in team) { await high.Hear(other); }
            await high.Hear(low);
            for (int pass = 0; pass < 8; pass++)
            {
                clk.Now += TimeSpan.FromMinutes(3);
                await high.History.RunAsync(highStore, CancellationToken.None);
            }

            int highFiles = backend.Files.Select(file => G.GoalHistoryCodec.OpenMonth(file.Value.Bytes, key)).OfType<G.GoalHistoryMonth>().Count(month => month.DeviceId == highId);
            Check("gs3bfix/late-joiner: a joiner that is not the roller puts at most its two open months however much history it holds",
                highFiles <= 2 && G.GoalHistoryRules.MonthsOf(high.D.Store.Lists.Entries).Count > 10, $"files={highFiles}");
        }

        // ================================================================ 429 ends the pass
        {
            var clk = new Clock(Utc(2026, 11, 20));
            var backend = new GoalHistoryBackend(clk);
            for (int i = 0; i < 58; i++) { backend.Files[$"{i:x12}.absync"] = ([1, 2, 3], clk.Now); }
            backend.SnapshotListing = true; // the device lists 58; five more arrive (another device) before it puts
            for (int i = 58; i < 64; i++) { backend.Files[$"{i:x12}.absync"] = ([1, 2, 3], clk.Now); }
            GoalHistoryDevice d = Make("QA", DevId(0), clk);
            await d.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(G1, GS.GoalDefaults.WorkAreaId, "Run", clk.Now));
            foreach (int month in new[] { 9, 10, 11 })
            {
                await d.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), G1, new DateOnly(2026, month, 3), null, 1, G.GoalEntrySource.Hand, Utc(2026, month, 3)));
            }

            var store = new GoalHistoryFakeStore(backend, true, d.Id);
            GoalHistoryRun full = await d.History.RunAsync(store, CancellationToken.None);
            backend.SnapshotListing = false;
            Check("gs3bfix/429: a 429 on a history put means the group is full: the pass ends at once (one try, no retry, no second month), nothing is half written, and the log line holds counts only",
                backend.Rejected429 == 1 && full.GroupFull == 1 && full.Written == 0 && d.State.Value.Transport("relay").Written.Count == 0
                && d.Log.Last().StartsWith("goal history relay: ", StringComparison.Ordinal) && d.Log.Last().Contains("groupFull=1", StringComparison.Ordinal),
                $"429={backend.Rejected429} groupFull={full.GroupFull} written={full.Written}");
        }

        // ================================================================ requests per pass are capped at 40
        {
            var clk = new Clock(Utc(2026, 11, 20));
            var backend = new GoalHistoryBackend(clk);
            var store = new GoalHistoryFakeStore(backend, true, null);
            GoalHistoryDevice c = Make("CA", DevId(0), clk);
            GoalHistoryDevice peer = Make("CB", DevId(1), clk);
            await c.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(G1, GS.GoalDefaults.WorkAreaId, "Run", clk.Now));
            await peer.Hear(c);
            // 55 month files of 55 other devices' (phantom ids), each with one entry of the goal
            var phantoms = Enumerable.Range(0, 55).Select(i => Guid.Parse($"c{i:x7}-0000-0000-0000-000000000000")).ToList();
            foreach (Guid phantom in phantoms)
            {
                c.Known[phantom] = (true, clk.Now);
                await WriteMonth(store, key, phantom, 2026, 6, Utc(2026, 6, 20),
                    [new G.GoalEntry(Guid.NewGuid(), G1, new DateOnly(2026, 6, 20), null, 1, G.GoalEntrySource.Hand, Utc(2026, 6, 20))]);
            }

            await c.Hear(peer);
            store.ResetRequests();
            int requestsBefore = store.Requests;
            GoalHistoryRun first = await c.History.RunAsync(store, CancellationToken.None);
            int firstRequests = store.Requests - requestsBefore;
            GoalHistoryRun second = await c.History.RunAsync(store, CancellationToken.None);
            GoalHistoryRun third = await c.History.RunAsync(store, CancellationToken.None);
            Check("gs3bfix/cap: a pass makes at most 40 requests (the rest waits for the next pass); the reads add up to all 55 files",
                first.Capped && firstRequests <= 40 && first.Read + second.Read + third.Read >= 55 && c.D.Store.Lists.Entries.Count(entry => entry.IsLive) >= 55,
                $"first={firstRequests} read={first.Read}/{second.Read}/{third.Read}");
        }

        // ================================================================ the older-app gate (relay only)
        {
            var clk = new Clock(Utc(2026, 11, 20));
            var backend = new GoalHistoryBackend(clk);
            var relay = new GoalHistoryFakeStore(backend, true, DevId(0));
            var drive = new GoalHistoryFakeStore(new GoalHistoryBackend(clk), false);
            GoalHistoryDevice a = Make("GA", DevId(0), clk);
            GoalHistoryDevice b = Make("GB", DevId(1), clk);
            await a.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(G1, GS.GoalDefaults.WorkAreaId, "Run", clk.Now));
            await b.Hear(a);
            await a.Hear(b);
            a.Versions[DevId(1)] = "0.1.133";
            await a.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), G1, new DateOnly(2026, 11, 20), null, 1, G.GoalEntrySource.Hand, clk.Now));
            GoalHistoryRun held = await a.History.RunAsync(relay, CancellationToken.None);
            GoalHistoryRun onDrive = await a.History.RunAsync(drive, CancellationToken.None);
            a.Versions[DevId(1)] = "";
            GoalHistoryRun unknown = await a.History.RunAsync(relay, CancellationToken.None);
            int filesWhileHeld = backend.Files.Count;
            a.Versions[DevId(1)] = "0.1.134";
            GoalHistoryRun open = await a.History.RunAsync(relay, CancellationToken.None);
            Check("gs3bfix/gate: nothing is put on the relay while a device of the group is on an app before the first one that knows history files (or its version is unknown); Drive is unaffected; it goes out once every device is up to date",
                held.Written == 0 && held.Gated >= 1 && unknown.Written == 0 && filesWhileHeld == 0 && backend.Files.Count == 1 && onDrive.Written == 1 && open.Written == 1,
                $"held={held.Written}/{held.Gated} unknown={unknown.Written} files={backend.Files.Count} drive={onDrive.Written} open={open.Written}");
        }

        // ================================================================ a month is put again as the very same bytes
        {
            var clk = new Clock(Utc(2026, 11, 20));
            var backend = new GoalHistoryBackend(clk);
            var s1 = new GoalHistoryFakeStore(backend, true, DevId(0));
            var s2 = new GoalHistoryFakeStore(backend, true, DevId(1));
            GoalHistoryDevice a = Make("MA", DevId(0), clk);
            GoalHistoryDevice b = Make("MB", DevId(1), clk);
            await a.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(G1, GS.GoalDefaults.WorkAreaId, "Run", clk.Now));
            await b.Hear(a);
            await a.Hear(b);
            await a.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), G1, new DateOnly(2026, 11, 20), null, 1, G.GoalEntrySource.Hand, clk.Now));
            await a.History.RunAsync(s1, CancellationToken.None);
            await b.History.RunAsync(s2, CancellationToken.None);
            string name = backend.Files.Keys.Single(n => GoalHistoryNames.IsHistoryFile(backend.Files[n].Bytes) && G.GoalHistoryCodec.OpenMonth(backend.Files[n].Bytes, key) is { } m && m.DeviceId == DevId(0));
            byte[] before = backend.Files[name].Bytes;
            int getsBefore = backend.Gets.GetValueOrDefault(name);
            clk.Now = Utc(2026, 12, 18);
            GoalHistoryRun again = await a.History.RunAsync(s1, CancellationToken.None);
            int getsAfterPut = backend.Gets.GetValueOrDefault(name);
            await b.History.RunAsync(s2, CancellationToken.None);
            Check("gs3bfix/reput-month: after 25 days an own month is put again as the same bytes (get, put): the relay time moves, the etag does not, and another reader does not download it again",
                again.Reuploaded == 1 && backend.Files[name].Bytes.SequenceEqual(before) && backend.Files[name].At == clk.Now && backend.Gets.GetValueOrDefault(name) == getsAfterPut && getsAfterPut == getsBefore + 1,
                $"reuploaded={again.Reuploaded} gets={getsBefore}/{getsAfterPut}/{backend.Gets.GetValueOrDefault(name)}");
        }

        // ================================================================ BLOCKER 2: the late joiner and a year file of a long-gone goal
        {
            var clk = new Clock(Utc(2027, 3, 1));
            var backend = new GoalHistoryBackend(clk);
            var store = new GoalHistoryFakeStore(backend, false);
            GoalHistoryDevice a = Make("LA", DevId(0), clk);
            GoalHistoryDevice b = Make("LB", DevId(1), clk);
            GoalHistoryDevice c = Make("LC", DevId(2), clk);
            await a.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(G1, GS.GoalDefaults.WorkAreaId, "Run", clk.Now));
            await b.Hear(a);
            await a.Hear(b);
            Guid oldGoal = Guid.Parse("33333333-0000-0000-0000-0000000000b1");
            Guid newGoal = Guid.Parse("33333333-0000-0000-0000-0000000000b2");
            var rows = new List<G.GoalEntry>
            {
                new(Guid.NewGuid(), G1, new DateOnly(2026, 12, 5), null, 1, G.GoalEntrySource.Hand, Utc(2026, 12, 5)),
                new(Guid.NewGuid(), oldGoal, new DateOnly(2026, 12, 6), null, 1, G.GoalEntrySource.Hand, Utc(2026, 12, 6)),
                new(Guid.NewGuid(), oldGoal, new DateOnly(2026, 12, 7), null, 2, G.GoalEntrySource.Hand, Utc(2026, 12, 7)),
            };
            var year = new G.GoalHistoryYear(G.GoalHistoryYear.CurrentFormatVersion, 2026, DevId(0), Utc(2027, 2, 2), [new G.GoalHistoryPiece(DevId(0), 12, Utc(2026, 12, 30))],
                rows.OrderBy(e => e.Id.ToString("D"), StringComparer.Ordinal).ToList());
            await store.PutAsync(GoalHistoryNames.NameFor(key.GroupId, year.Key, ".abgh"), G.GoalHistoryCodec.Seal(year, key), CancellationToken.None);
            // A recent row of a goal nobody has (a goal that may still arrive): never freed.
            await WriteMonth(store, key, DevId(0), 2027, 2, Utc(2027, 2, 25),
                [new G.GoalEntry(Guid.NewGuid(), newGoal, new DateOnly(2027, 2, 25), null, 1, G.GoalEntrySource.Hand, Utc(2027, 2, 25))]);
            await c.Hear(a);
            await c.Hear(b);
            GoalHistoryRun firstRun = await c.History.RunAsync(store, CancellationToken.None);
            Check("gs3bfix/late-joiner-marker: before every active device's regular file has merged after the first drop, the year file with a goal nobody has stays unread and unmarked",
                c.History.Marker is null && c.State.Value.FirstDropAt is not null && !c.History.PrunedGoals.Contains(oldGoal), $"read={firstRun.Read}");
            clk.Now += TimeSpan.FromHours(1);
            await c.Hear(a);
            await c.Hear(b);
            await c.History.RunAsync(store, CancellationToken.None);
            GoalHistoryRun settled = await c.History.RunAsync(store, CancellationToken.None);
            string yearKey = GoalHistoryNames.KeyText(year.Key);
            Check("gs3bfix/late-joiner-marker: once every active device's file merged after the first drop, rows of a goal all older than 30 days count as pruned: the year file is read, marked (goalYearsMerged goes out), and not downloaded again",
                c.History.PrunedGoals.Contains(oldGoal) && c.History.Marker is { Count: 1 } marker && marker[0].Year == 2026 && marker[0].RolledBy == DevId(0)
                && c.State.Value.Transport("drive").Read.ContainsKey(yearKey) && c.D.File().GoalYearsMerged is { Count: 1 }
                && c.D.Store.Lists.Entries.Any(entry => entry.GoalId == G1) && settled.Read == 0, $"pruned={c.History.PrunedGoals.Count}");
            Check("gs3bfix/late-joiner-marker: a recent row of an unknown goal is never freed (the month file with it stays unread, its goal is not pruned)",
                !c.History.PrunedGoals.Contains(newGoal) && !c.State.Value.Transport("drive").Read.ContainsKey(GoalHistoryNames.KeyText(G.GoalHistoryFileKey.ForMonth(DevId(0), 2027, 2))));
        }

        // ================================================================ Drive: stale names, leaving
        {
            var clk = new Clock(Utc(2026, 11, 23));
            var backend = new GoalHistoryBackend(clk);
            var store = new GoalHistoryFakeStore(backend, false);
            GoalHistoryDevice l = Make("DA", DevId(0), clk);
            await l.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(G1, GS.GoalDefaults.WorkAreaId, "Run", clk.Now));
            await l.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), G1, new DateOnly(2026, 11, 23), null, 1, G.GoalEntrySource.Hand, clk.Now));
            await l.History.RunAsync(store, CancellationToken.None);
            string old = backend.Files.Keys.Single();
            store.ForgetListing(); // like a Drive store of a new run: it knows an id only from a listing
            l.Key = SyncKey.FromSecret(Enumerable.Range(99, SyncKey.SecretBytes).Select(i => (byte)i).ToArray());
            store.FailList = true;
            try { await l.History.RunAsync(store, CancellationToken.None); } catch (HttpRequestException) { }
            store.FailList = false;
            var reloaded = new GoalHistoryStateStore(l.D.Docs, new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector());
            reloaded.LoadBlocking();
            Check("gs3bfix/drive-stale: the files of an old key are remembered in the saved state when the key changes (a pass that fails after that keeps them)",
                reloaded.Value.StaleNames.TryGetValue("drive", out List<string>? names) && names.Contains(old) && backend.Files.ContainsKey(old));
            store.ForgetListing();
            await l.History.RunAsync(store, CancellationToken.None);
            Check("gs3bfix/drive-stale: the next pass lists first and then deletes them (a Drive store deletes by the id the listing gave); the new key's file is written; nothing is left in the state",
                !backend.Files.ContainsKey(old) && backend.Files.Count == 1 && !l.State.Value.StaleNames.ContainsKey("drive"));

            GoalHistoryDevice gone = Make("DB", DevId(1), clk);
            await gone.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(G1, GS.GoalDefaults.WorkAreaId, "Run", clk.Now));
            await gone.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), G1, new DateOnly(2026, 11, 23), null, 1, G.GoalEntrySource.Hand, clk.Now));
            var folder = new GoalHistoryFakeStore(new GoalHistoryBackend(clk), false);
            await gone.History.RunAsync(folder, CancellationToken.None);
            int put = gone.History.OwnNames("drive").Count;
            gone.Key = null;
            folder.ForgetListing();
            GoalHistoryRun ignored = await gone.History.RunAsync(folder, CancellationToken.None);
            await gone.History.LeaveAsync(folder, CancellationToken.None);
            Check("gs3bfix/drive-leave: leaving the group deletes this PC's own history files on Drive and forgets them; a pass with no key does nothing",
                put == 1 && !ignored.Ran && gone.History.OwnNames("drive").Count == 0 && folderFiles(folder) == 0);
        }

        // ================================================================ a year file that vanished: own months are put again and rolled again
        {
            var clk = new Clock(Utc(2026, 11, 20));
            var backend = new GoalHistoryBackend(clk);
            var s1 = new GoalHistoryFakeStore(backend, true, DevId(0));
            var s2 = new GoalHistoryFakeStore(backend, true, DevId(1));
            GoalHistoryDevice y1 = Make("VA", DevId(0), clk);
            GoalHistoryDevice y2 = Make("VB", DevId(1), clk);
            await y1.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(G1, GS.GoalDefaults.WorkAreaId, "Run", clk.Now));
            await y2.Hear(y1);
            await y1.Hear(y2);
            await y1.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), G1, new DateOnly(2026, 11, 20), null, 1, G.GoalEntrySource.Hand, clk.Now));
            await y1.History.RunAsync(s1, CancellationToken.None);
            await y2.History.RunAsync(s2, CancellationToken.None);
            clk.Now = Utc(2026, 12, 15);
            await y1.History.RunAsync(s1, CancellationToken.None);
            clk.Now = Utc(2027, 1, 10);
            await y1.History.RunAsync(s1, CancellationToken.None);
            clk.Now = Utc(2027, 2, 3);
            await y2.History.RunAsync(s2, CancellationToken.None);
            await y1.History.RunAsync(s1, CancellationToken.None);
            await y2.History.RunAsync(s2, CancellationToken.None);
            await y1.Hear(y2);
            await y2.Hear(y1);
            await y1.History.RunAsync(s1, CancellationToken.None);
            await y1.History.RunAsync(s1, CancellationToken.None);
            bool rolledAndRemoved = y1.State.Value.Transport("relay").Removed.Count >= 1 && backend.Files.Values.Any(f => G.GoalHistoryCodec.OpenYear(f.Bytes, key) is not null);
            // The roller is away for 45 days: everything it put expires, the year file included.
            clk.Now = Utc(2027, 3, 20);
            await y1.History.RunAsync(s1, CancellationToken.None);
            await y1.History.RunAsync(s1, CancellationToken.None);
            await y1.History.RunAsync(s1, CancellationToken.None);
            var restored = backend.Files.Values.Select(f => G.GoalHistoryCodec.OpenYear(f.Bytes, key)).OfType<G.GoalHistoryYear>().ToList();
            Check("gs3bfix/vanished-year: a year file that expired on the relay (its roller was away for over 30 days) is rolled again: the months it had removed are put again first",
                rolledAndRemoved && restored.Count == 1 && restored[0].Months.Any(piece => piece.DeviceId == DevId(0) && piece.Month == 11), $"rolledAndRemoved={rolledAndRemoved} years={restored.Count} files={backend.Files.Count} log={string.Join(" | ", y1.Log.TakeLast(4))}");
        }

        // ================================================================ new to the group, unreadable files
        {
            var clk = new Clock(Utc(2026, 11, 20));
            var backend = new GoalHistoryBackend(clk);
            var store = new GoalHistoryFakeStore(backend, false);
            GoalHistoryDevice a = Make("NA", DevId(0), clk);
            GoalHistoryDevice c = Make("NC", DevId(2), clk);
            await a.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(G1, GS.GoalDefaults.WorkAreaId, "Run", clk.Now));
            Guid mine = Guid.NewGuid();
            // C's own month file from before it was reinstalled, a damaged file of another device, and a file with a goal not arrived yet.
            await WriteMonth(store, key, DevId(2), 2026, 8, Utc(2026, 8, 9), [new G.GoalEntry(mine, G1, new DateOnly(2026, 8, 9), null, 1, G.GoalEntrySource.Hand, Utc(2026, 8, 9))]);
            string broken = GoalHistoryNames.NameFor(key.GroupId, G.GoalHistoryFileKey.ForMonth(DevId(3), 2026, 9), ".abgh");
            await store.PutAsync(broken, Encoding.ASCII.GetBytes("ABM1 not a real file"), CancellationToken.None);
            Guid unseen = Guid.Parse("33333333-0000-0000-0000-0000000000c9");
            await WriteMonth(store, key, DevId(4), 2026, 10, Utc(2026, 10, 9), [new G.GoalEntry(Guid.NewGuid(), unseen, new DateOnly(2026, 10, 9), null, 1, G.GoalEntrySource.Hand, Utc(2026, 10, 9))]);
            c.Known[DevId(3)] = (true, clk.Now);
            c.Known[DevId(4)] = (true, clk.Now);
            GoalHistoryRun beforeGoals = await c.History.RunAsync(store, CancellationToken.None);
            int getsBeforeGoals = backend.Gets.Values.Sum();
            await c.Hear(a);
            GoalHistoryRun waiting = await c.History.RunAsync(store, CancellationToken.None);
            bool stillNew = c.State.Value.Transport("drive").NewToGroup;
            await c.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(unseen, GS.GoalDefaults.WorkAreaId, "Arrives later", clk.Now));
            clk.Now += TimeSpan.FromMinutes(5);
            GoalHistoryRun done = await c.History.RunAsync(store, CancellationToken.None);
            Check("gs3bfix/new-to-group: nothing is downloaded before a regular goals part has merged; a device new to the group reads its own old month file; it stays new while a file waits for its goal, and stops being new once every file is read or left out (an unreadable one is logged and skipped)",
                getsBeforeGoals == 0 && beforeGoals.Read == 0 && waiting.Unreadable == 1 && stillNew && !c.State.Value.Transport("drive").NewToGroup
                && c.D.Store.Lists.Entries.Any(entry => entry.Id == mine) && done.Read >= 1, $"before={getsBeforeGoals} waiting={waiting.Read}/{waiting.Unreadable} stillNew={stillNew} done={done.Read}");
        }

        // ================================================================ derived values need a group, not only a device id
        {
            var clk = new Clock(new DateTimeOffset(2026, 11, 16, 15, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 11, 16, 15, 0, 0))));
            GoalHistoryDevice a = Make("DV", DevId(0), clk);
            DateOnly today = DateOnly.FromDateTime(clk.Now.LocalDateTime);
            DateTimeOffset At(int hour, int minute = 0) { DateTime local = today.ToDateTime(new TimeOnly(hour, minute)); return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)); }
            Guid tagGoal = Guid.Parse("11111111-0000-0000-0000-0000000000d1");
            await a.D.Goals.AddGoalAsync(new G.Goal(tagGoal, GS.GoalDefaults.WorkAreaId, "Tag goal", "timer", "#2E7D6B", G.GoalKind.Time,
                new G.GoalTarget(G.GoalPeriod.Day, 60, G.GoalUnit.Minutes), [new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.FocusTag, Tag: "deep")], clk.Now, 5, clk.Now));
            var records = new List<SessionRecord> { new(At(10), SessionMode.Added, null, At(10, 45), null, null) };
            var tasks = new Dictionary<DateTimeOffset, IReadOnlyList<SessionTask>> { [At(10)] = [new SessionTask(Guid.NewGuid(), "Write", null, [], Labels: ["deep"])] };
            var data = new GS.GoalSourceDataService((_, _) => Task.FromResult<IReadOnlyList<SessionRecord>>(records.ToList()), () => [], start => tasks.GetValueOrDefault(start),
                _ => false, () => false, a.D.Store, clk) { DeviceId = () => DevId(0) };
            await data.ReloadAsync();
            bool inGroup = false;
            var service = new GS.GoalDerivedValuesService(a.D.Store, data, clk) { InGroup = () => inGroup };
            int outside = await service.RunAsync();
            inGroup = true;
            int inside = await service.RunAsync();
            Check("gs3bfix/derived-group: a PC with a device id but no group key writes no derived value; the same PC in a group does",
                outside == 0 && inside == 1 && a.D.Store.Lists.Entries.Any(entry => entry.Source == G.GoalEntrySource.FocusLocal), $"outside={outside} inside={inside}");
        }

        foreach (GoalHistoryDevice device in devices)
        {
            device.Dispose();
        }

        static int folderFiles(GoalHistoryFakeStore folder) => folder.FileCount;
    }

    static async Task WriteMonth(GoalHistoryFakeStore store, SyncKey key, Guid device, int year, int month, DateTimeOffset writtenAt, IReadOnlyList<G.GoalEntry> entries)
    {
        var file = new G.GoalHistoryMonth(G.GoalHistoryMonth.CurrentFormatVersion, device, year, month, writtenAt, entries);
        await store.PutAsync(GoalHistoryNames.NameFor(key.GroupId, file.Key, store.Extension), G.GoalHistoryCodec.Seal(file, key), CancellationToken.None);
    }
}
