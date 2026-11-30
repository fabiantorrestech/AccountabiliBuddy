using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.Checks.Sync;

/// <summary>
/// SR1-S1 (Core): device roles (ADR 90), the steps switch and the steps class (ADR 91), per-entry screen-time devices (ADR 79 amended).
/// Expectations are stated by hand in the case lists of DeviceRoleCases, never taken from the code under test; the fixture files only record
/// what the code gives.
/// </summary>
internal static class DeviceRoleChecks
{
    public static void Run(Action<string, bool, string> check)
    {
        void Local(string name, bool ok, string detail = "") => check("sr1: " + name, ok, detail);
        Chk Check = Local;
        Merge(Check);
        With(Check);
        Resolve(Check);
        Parts(Check);
        Tracking(Check);
        RuleJson(Check);
        Counting(Check);
        StCounting(Check);
        Writer(Check);
        EntryJson(Check);
        CountsOn(Check);
        Minutes(Check);
        OlderEdit(Check);
        Dup(Check);
        Gate(Check);
        Restore(Check);
        Phones(Check);
        MainChanged(Check);
        FirstValue(Check);
        EntryWord(Check);
        Nowhere(Check);
        Privacy(Check);
    }

    private static string S<T>(T value) => DeviceRoleCases.S(value);

    private static DateTimeOffset Now => DeviceRoleCases.Now;

    // ---------------------------------------------------------------- dr1

    private static void Merge(Chk Check)
    {
        foreach (DeviceRoleCases.MergeCase c in DeviceRoleCases.MergeCases())
        {
            HashSet<Guid> removed = c.Removed.ToHashSet();
            DateTimeOffset now = DeviceRoleCases.At(c.NowSeconds);
            List<SyncDeviceRole>? merged = SyncDeviceRoles.Merge(c.Held, c.Incoming, now, removed);
            Check($"dr1/merge: {c.Name}", S(merged) == S(c.Expected), S(merged));
            List<SyncDeviceRole>? swapped = SyncDeviceRoles.Merge(c.Incoming, c.Held, now, removed);
            if (!c.Name.StartsWith("stamp:", StringComparison.Ordinal) && !c.Name.StartsWith("clock steps", StringComparison.Ordinal))
            {
                Check($"dr1/merge: {c.Name}: the same the other way round", S(swapped) == S(merged), S(swapped));
            }
            List<SyncDeviceRole>? again = SyncDeviceRoles.Merge(merged, c.Incoming, now, removed);
            Check($"dr1/merge: {c.Name}: merging again changes nothing", S(again) == S(merged), S(again));
            Check($"dr1/merge: {c.Name}: merged with itself changes nothing", S(SyncDeviceRoles.Merge(merged, merged, now, removed)) == S(merged));
        }

        // Nothing is stored capped, so a stored stamp never moves on a later merge: a far stamp met again and again changes nothing.
        SyncDeviceRole[] far = [DeviceRoleCases.R(DeviceRoleCases.D1, "main", 86400, DeviceRoleCases.D2)];
        List<SyncDeviceRole>? stored = SyncDeviceRoles.Merge([DeviceRoleCases.R(DeviceRoleCases.D1, "tablet", -60, DeviceRoleCases.D1)], far, Now);
        bool steady = true;
        for (int minutes = 1; minutes <= 600; minutes += 59)
        {
            List<SyncDeviceRole>? again = SyncDeviceRoles.Merge(stored, far, Now.AddMinutes(minutes));
            steady &= S(again) == S(stored);
        }

        Check("dr1/merge: a far stamp met again later never moves a stored stamp (no creep)", steady && stored![0].At == DeviceRoleCases.At(-60), S(stored));
        SyncStepsTracking heldSwitch = DeviceRoleCases.T(true, -60, DeviceRoleCases.D1);
        SyncStepsTracking farSwitch = DeviceRoleCases.T(false, 86400, DeviceRoleCases.D2);
        bool switchSteady = true;
        for (int minutes = 1; minutes <= 600; minutes += 59)
        {
            switchSteady &= S(SyncStepsTracking.Merge(heldSwitch, farSwitch, Now.AddMinutes(minutes))) == S(heldSwitch);
        }

        Check("sr1/tracking: a far stamp met again later never moves the stored switch (no creep)", switchSteady);

        // The merge never touches its inputs.
        SyncDeviceRole[] held = [DeviceRoleCases.R(DeviceRoleCases.D1, "main", 86400, DeviceRoleCases.Pc)];
        SyncDeviceRoles.Merge(held, null, Now);
        Check("dr1/merge: the caller's list is left as it was", held[0].At == DeviceRoleCases.At(86400));
    }

    private static void With(Chk Check)
    {
        foreach (DeviceRoleCases.WithCase c in DeviceRoleCases.WithCases())
        {
            List<SyncDeviceRole> result = SyncDeviceRoles.With(c.Held, c.Id, c.Role, DeviceRoleCases.At(c.Seconds), c.By);
            Check($"dr1/with: {c.Name}", S(result) == S(c.Expected), S(result));
        }

        // The newest write leaves one main, whatever it meets in the merge.
        SyncDeviceRole[] before = [DeviceRoleCases.R(DeviceRoleCases.D1, "main", 0, DeviceRoleCases.D1)];
        List<SyncDeviceRole> written = SyncDeviceRoles.With(before, DeviceRoleCases.D2, "main", DeviceRoleCases.At(600), DeviceRoleCases.Pc);
        List<SyncDeviceRole>? merged = SyncDeviceRoles.Merge(before, written, Now.AddMinutes(15));
        Check("dr1/with: merged with the old list there is exactly one main", merged!.Count(role => role.Role == "main") == 1 && merged!.Single(role => role.Role == "main").Id == DeviceRoleCases.D2);
    }

    private static void Resolve(Chk Check)
    {
        foreach (DeviceRoleCases.ResolveCase c in DeviceRoleCases.ResolveCases())
        {
            IReadOnlyDictionary<Guid, SyncDeviceRoleKind> effective = SyncDeviceRoles.Effective(c.Entries, c.Android);
            bool ok = effective.Count == c.Expected.Length
                && c.Expected.All(expected => effective.TryGetValue(expected.Id, out SyncDeviceRoleKind kind) && kind.ToString().ToLowerInvariant() == expected.Kind);
            Check($"dr1/resolve: {c.Name}", ok, string.Join(",", effective.Select(pair => pair.Key.ToString()[..4] + "=" + pair.Value)));
            Check($"dr1/resolve: {c.Name}: at most one main", effective.Values.Count(kind => kind == SyncDeviceRoleKind.Main) <= 1);
            IReadOnlyDictionary<Guid, SyncDeviceRoleKind> reversed = SyncDeviceRoles.Effective(c.Entries.Reverse(), c.Android.Reverse());
            Check($"dr1/resolve: {c.Name}: the order of the list changes nothing", reversed.OrderBy(pair => pair.Key).SequenceEqual(effective.OrderBy(pair => pair.Key)));
        }

        // Whatever the merge hands over, no list ever resolves to two mains.
        var random = new Random(7);
        Guid[] ids = [DeviceRoleCases.D1, DeviceRoleCases.D2, DeviceRoleCases.D3, DeviceRoleCases.D4];
        string[] words = ["main", "tablet", "other", "x"];
        bool oneMain = true;
        for (int round = 0; round < 300; round++)
        {
            var entries = new List<SyncDeviceRole>();
            for (int n = random.Next(0, 7); n > 0; n--)
            {
                entries.Add(new SyncDeviceRole(ids[random.Next(ids.Length)], words[random.Next(words.Length)], DeviceRoleCases.At(random.Next(0, 3) * 60), ids[random.Next(ids.Length)]));
            }

            oneMain &= SyncDeviceRoles.Effective(entries, ids).Values.Count(kind => kind == SyncDeviceRoleKind.Main) <= 1;
        }

        Check("dr1/resolve: 300 random lists never give two mains", oneMain);
    }

    private static void Parts(Chk Check)
    {
        SyncFile full = DeviceRoleCases.FileOf([DeviceRoleCases.R(DeviceRoleCases.D1, "main", 0, DeviceRoleCases.Pc), DeviceRoleCases.R(DeviceRoleCases.D2, "second-phone", 30, DeviceRoleCases.D2)], DeviceRoleCases.T(true, 0, DeviceRoleCases.D1));
        string text = S(full);
        string at = S(DeviceRoleCases.At(0)).Trim('"');
        string at30 = S(DeviceRoleCases.At(30)).Trim('"');
        string expectedTail = $$""","deviceRoles":[{"id":"{{DeviceRoleCases.D1}}","role":"main","at":"{{at}}","by":"{{DeviceRoleCases.Pc}}"},{"id":"{{DeviceRoleCases.D2}}","role":"second-phone","at":"{{at30}}","by":"{{DeviceRoleCases.D2}}"}],"stepsTracking":{"on":true,"at":"{{at}}","by":"{{DeviceRoleCases.D1}}"}""" + "}";
        Check("dr1/parts: both parts are the last two keys, in order, with the keys id, role, at, by and on, at, by", text.EndsWith(expectedTail, StringComparison.Ordinal), text[^Math.Min(text.Length, 300)..]);
        string none = S(DeviceRoleCases.FileOf(null, null));
        Check("dr1/parts: no parts, no keys", !none.Contains("deviceRoles") && !none.Contains("stepsTracking"));
        Check("dr1/parts: the bytes of a file without the parts are the bytes of the same file before the parts existed", S(DeviceRoleCases.FileOf(null, null) with { DeviceRoles = null }) == none && none.EndsWith("\"documents\":[]}", StringComparison.Ordinal), none[^Math.Min(none.Length, 60)..]);

        SyncFile qr = SyncFileBuilder.ForQr(full, TimeZoneInfo.Utc);
        Check("dr1/parts: a QR file keeps the device roles", S(qr.DeviceRoles) == S(full.DeviceRoles));
        Check("dr1/parts: a QR file drops the steps switch", qr.StepsTracking is null && !S(qr).Contains("stepsTracking"));

        foreach (DeviceRoleCases.LenientCase c in DeviceRoleCases.LenientCases())
        {
            string file = text[..text.IndexOf(",\"deviceRoles\"", StringComparison.Ordinal)] + c.PartsJson + "}";
            SyncFile? read = null;
            string detail = "";
            try
            {
                read = JsonSerializer.Deserialize<SyncFile>(file, SyncJson.Options);
            }
            catch (JsonException ex)
            {
                detail = ex.GetType().Name;
            }

            Check($"dr1/parts: lenient: {c.Name}: the file reads", read is not null, detail);
            Check($"dr1/parts: lenient: {c.Name}: device roles", S(read?.DeviceRoles) == S(c.Roles), S(read?.DeviceRoles));
            Check($"dr1/parts: lenient: {c.Name}: steps switch", S(read?.StepsTracking) == S(c.Tracking), S(read?.StepsTracking));
        }

        // An unknown role word survives a read, a merge and a write.
        string word = $$"""{"id":"{{DeviceRoleCases.D1}}","role":"second-phone","at":"{{at}}","by":"{{DeviceRoleCases.Pc}}"}""";
        List<SyncDeviceRole>? kept = SyncDeviceRoles.Merge(JsonSerializer.Deserialize<List<SyncDeviceRole>>($"[{word}]", SyncJson.Options), null, Now);
        Check("dr1/parts: an unknown role word is written back unchanged", S(kept) == $"[{word}]", S(kept));
    }

    // ---------------------------------------------------------------- sr1

    private static void Tracking(Chk Check)
    {
        foreach (DeviceRoleCases.TrackingCase c in DeviceRoleCases.TrackingCases())
        {
            DateTimeOffset now = DeviceRoleCases.At(c.NowSeconds);
            SyncStepsTracking? merged = SyncStepsTracking.Merge(c.Held, c.Incoming, now);
            Check($"sr1/tracking: {c.Name}", S(merged) == S(c.Expected), S(merged));
            if (!c.Name.StartsWith("stamp:", StringComparison.Ordinal) && !c.Name.StartsWith("clock steps", StringComparison.Ordinal))
            {
                Check($"sr1/tracking: {c.Name}: the same the other way round", S(SyncStepsTracking.Merge(c.Incoming, c.Held, now)) == S(merged));
            }
            Check($"sr1/tracking: {c.Name}: merging again changes nothing", S(SyncStepsTracking.Merge(merged, c.Incoming, now)) == S(merged));
        }

        SyncStepsTracking? upgraded = SyncStepsTracking.ForUpgrade(true, DeviceRoleCases.D1);
        Check("sr1/tracking: an upgraded device whose switch is on stamps it 2000-01-01T00:00:00Z",
            upgraded is { On: true } && upgraded.At == new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero) && upgraded.By == DeviceRoleCases.D1, S(upgraded));
        Check("sr1/tracking: an off or fresh switch sends nothing", SyncStepsTracking.ForUpgrade(false, DeviceRoleCases.D1) is null);
        Check("sr1/tracking: the bytes are on, at, by", S(DeviceRoleCases.T(true, 0, DeviceRoleCases.D1)) == $$"""{"on":true,"at":"{{S(DeviceRoleCases.At(0)).Trim('"')}}","by":"{{DeviceRoleCases.D1}}"}""");
    }

    private static string Through(string list)
    {
        (List<GoalSourceRule> known, List<GoalNewerItem> newer) = GoalNewerJson.ReadList<GoalSourceRule>(list, SyncJson.Options);
        return GoalNewerJson.WriteList(known, newer, SyncJson.Options);
    }

    private sealed record OlderRule(Guid Id, GoalSourceType Type)
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; init; }
    }

    private static void RuleJson(Chk Check)
    {
        foreach (DeviceRoleCases.RuleJsonCase c in DeviceRoleCases.RuleJsonCases())
        {
            string text = Through(c.Input);
            Check($"sr1/rule-json: {c.Name}: bytes", !c.Same || text == c.Input, text);
            Check($"sr1/rule-json: {c.Name}: expected key", c.Contains is null || text.Contains(c.Contains, StringComparison.Ordinal), text);
            Check($"sr1/rule-json: {c.Name}: newer items", GoalNewerJson.ReadList<GoalSourceRule>(c.Input, SyncJson.Options).Newer.Count == c.NewerCount);
        }

        // The key is never written for all steps, and is written after createdOn.
        GoalSourceRule all = new(DeviceRoleCases.Rule1, GoalSourceType.HealthSteps);
        Check("sr1/rule-json: a rule with no steps class has no key", !S(all).Contains("stepsFrom"), S(all));
        GoalSourceRule watch = new(DeviceRoleCases.Rule1, GoalSourceType.HealthSteps, CreatedOn: DeviceRoleCases.D1, StepsFrom: GoalStepsFrom.Watch);
        Check("sr1/rule-json: stepsFrom comes after createdOn", S(watch).EndsWith($"\"createdOn\":\"{DeviceRoleCases.D1}\",\"stepsFrom\":\"Watch\"}}", StringComparison.Ordinal), S(watch));

        // An older app reads the rule with no typed field: the class waits in its Extra and goes back out in place.
        string newText = S(watch);
        OlderRule? older = JsonSerializer.Deserialize<OlderRule>(newText, SyncJson.Options);
        Check("sr1/rule-json: an older reader keeps stepsFrom in its Extra", older?.Extra is { } extra && extra.TryGetValue("stepsFrom", out JsonElement word) && word.GetString() == "Watch");
        Check("sr1/rule-json: and writes it back after its own fields", JsonSerializer.Serialize(older, SyncJson.Options).EndsWith(",\"stepsFrom\":\"Watch\"}", StringComparison.Ordinal), JsonSerializer.Serialize(older, SyncJson.Options));

        // An unknown value is a newer item, never a thrown-away rule.
        Check("sr1/rule-json: an unknown class is a newer value, not damage", ThrowsNewer($"{{\"id\":\"{DeviceRoleCases.Rule1}\",\"type\":\"HealthSteps\",\"stepsFrom\":\"Ring\"}}"));
    }

    private static bool ThrowsNewer(string rule)
    {
        try
        {
            JsonSerializer.Deserialize<GoalSourceRule>(rule, SyncJson.Options);
            return false;
        }
        catch (GoalNewerValueException)
        {
            return true;
        }
    }

    private static void StCounting(Chk Check)
    {
        foreach (DeviceRoleCases.StCountingCase c in DeviceRoleCases.StCountingCases())
        {
            var data = new GoalSourceData([], c.Stored, TimeZoneInfo.Utc, null, true, null, null);
            GoalDayState day = GoalCounting.Day(DeviceRoleCases.StCountingGoalRead(c), data, DeviceRoleCases.Day, DeviceRoleCases.Today);
            bool ok = c.ExpectedValue is double expected ? day.HasValue && day.Value == expected : !day.HasValue;
            Check($"st4/counting: {c.Name}", ok, $"{day.HasValue}/{day.Value}");
            if (c.OnlyAppInJson)
            {
                // The reader's older-read path: only "app" in the JSON gives one guessed entry (so the rule has an entry list), no "apps" key was read.
                GoalSourceRule read = DeviceRoleCases.StCountingGoalRead(c).Sources[0];
                Check($"st4/counting: {c.Name}: the older app text is read as one entry", read.Apps is { Count: 1 } && !DeviceRoleCases.StCountingGoalJson(c)!["sources"]![0]!.AsObject().ContainsKey("apps"));
            }
        }
    }

    private static void Counting(Chk Check)
    {
        foreach (DeviceRoleCases.CountingCase c in DeviceRoleCases.CountingCases())
        {
            Goal goal = DeviceRoleCases.StepsGoalFrom(c.From, c.Automatic);
            var data = new GoalSourceData([], c.Entries, TimeZoneInfo.Utc, null, true, c.Steps, null);
            GoalDayState day = GoalCounting.Day(goal, data, c.OnDay ?? DeviceRoleCases.Day, DeviceRoleCases.Today);
            bool ok = c.ExpectedValue is double expected ? day.HasValue && day.Value == expected : !day.HasValue;
            Check($"sr1/counting: {c.Name}", ok, $"{day.HasValue}/{day.Value}");
            foreach (int shift in DeviceRoleCases.TodayShifts)
            {
                GoalDayState later = GoalCounting.Day(goal, data, c.OnDay ?? DeviceRoleCases.Day, DeviceRoleCases.Today.AddDays(shift));
                Check($"sr1/counting: {c.Name}: the same on a today {shift} days later", later.HasValue == day.HasValue && later.Value == day.Value, $"{later.HasValue}/{later.Value}");
            }
        }
    }

    private static void Writer(Chk Check)
    {
        foreach (DeviceRoleCases.WriterCase c in DeviceRoleCases.WriterCases())
        {
            IReadOnlyList<GoalEntry> changes = GoalDerivedWriter.Changes(c.Held, GoalDerivedCases.Phone, c.Readings, c.Cover, GoalDerivedCases.Now);
            Check($"sr1/writer: {c.Name}: changes", changes.Count == c.ExpectedChanges, changes.Count.ToString());
            if (c.CheckWord && changes.Count == 1)
            {
                Check($"sr1/writer: {c.Name}: word", changes[0].StepsFrom == c.ExpectedWord, changes[0].StepsFrom?.ToString() ?? "null");
                Check($"sr1/writer: {c.Name}: json", S(changes[0]).Contains("\"stepsFrom\"") == (c.ExpectedWord is not null), S(changes[0]));
            }
        }

        // The word is one class word in the entry, last before unknown fields.
        GoalEntry entry = DeviceRoleCases.HC(GoalDerivedCases.Phone, 5200, GoalStepsFrom.Phone);
        Check("sr1/writer: the entry's word comes after deviceId", S(entry).EndsWith($"\"deviceId\":\"{GoalDerivedCases.Phone}\",\"stepsFrom\":\"Phone\"}}", StringComparison.Ordinal), S(entry));
        Check("sr1/writer: an entry with no word has no key", !S(DeviceRoleCases.HC(GoalDerivedCases.Phone, 5200, null)).Contains("stepsFrom"));
        GoalEntry? read = JsonSerializer.Deserialize<GoalEntry>(S(entry), SyncJson.Options);
        Check("sr1/writer: the word reads back", read?.StepsFrom == GoalStepsFrom.Phone);
    }

    // ---------------------------------------------------------------- st4

    private static void EntryJson(Chk Check)
    {
        foreach (DeviceRoleCases.EntryJsonCase c in DeviceRoleCases.EntryJsonCases())
        {
            string text = S(JsonSerializer.Deserialize<GoalAppMatch>(c.Input, SyncJson.Options));
            Check($"st4/entry-json: {c.Name}", text == c.ExpectedKeys, text);
        }

        Check("st4/entry-json: devices null is never written", !S(new GoalAppMatch(GoalAppMatchKind.Package, "a")).Contains("devices"));
    }

    private static void CountsOn(Chk Check)
    {
        foreach (DeviceRoleCases.CountsOnCase c in DeviceRoleCases.CountsOnCases())
        {
            GoalAppMatch match = new(GoalAppMatchKind.Package, "com.x") { Devices = c.EntryDevices };
            GoalSourceRule rule = new(DeviceRoleCases.Rule2, GoalSourceType.ScreenTime, Apps: [match], Devices: c.RuleDevices, AllDevices: c.AllDevices, CreatedOn: c.CreatedOn);
            foreach ((Guid device, bool counts) in c.Expected)
            {
                Check($"st4/counts-on: {c.Name}: {device.ToString()[..4]}", GoalAppMatching.CountsOn(rule, match, device) == counts);
            }
        }

        GoalAppMatch narrow = new(GoalAppMatchKind.Package, "a") { Devices = [DeviceRoleCases.D1] };
        Check("st4/counts-on: nowhere warning: a list with no counted device", GoalAppMatching.CountsNowhere(narrow, [DeviceRoleCases.D2, DeviceRoleCases.D3]));
        Check("st4/counts-on: nowhere warning: a list with one counted device", !GoalAppMatching.CountsNowhere(narrow, [DeviceRoleCases.D1, DeviceRoleCases.D3]));
        Check("st4/counts-on: nowhere warning: no list is everywhere", !GoalAppMatching.CountsNowhere(new GoalAppMatch(GoalAppMatchKind.Package, "a"), [DeviceRoleCases.D2]));
        Check("st4/counts-on: nowhere warning: an empty list is nowhere", GoalAppMatching.CountsNowhere(new GoalAppMatch(GoalAppMatchKind.Package, "a") { Devices = [] }, [DeviceRoleCases.D2]));
    }

    private static void Minutes(Chk Check)
    {
        foreach (DeviceRoleCases.MinutesCase c in DeviceRoleCases.MinutesCases())
        {
            GoalSourceRule rule = new(DeviceRoleCases.Rule2, GoalSourceType.ScreenTime, Apps: c.Entries, AllDevices: true);
            double minutes = GoalAppMatching.MinutesFor(rule, DeviceRoleCases.Rows(), c.Platform, c.Device);
            Check($"st4/minutes: {c.Name}", minutes == c.Expected, minutes.ToString());
        }

        // The older overload (no device) is unchanged: every entry counts.
        GoalSourceRule both = new(DeviceRoleCases.Rule2, GoalSourceType.ScreenTime, Apps: [new GoalAppMatch(GoalAppMatchKind.Package, "com.google.android.youtube") { Devices = [DeviceRoleCases.D1] }], AllDevices: true);
        Check("st4/minutes: the overload with no device ignores entry devices (as before)", GoalAppMatching.MinutesFor(both, DeviceRoleCases.Rows(), GoalAppPlatform.Phone) == 30);
    }

    private static void OlderEdit(Chk Check)
    {
        foreach (DeviceRoleCases.OlderEditCase c in DeviceRoleCases.OlderEditCases())
        {
            string kept = DeviceRoleCases.OlderEditResult(c);
            string expected = DeviceRoleCases.NewAppWrites(c.Expected);
            Check($"st4/older-edit: {c.Name}", kept == expected, kept);
        }
    }

    private static void Dup(Chk Check)
    {
        foreach (DeviceRoleCases.DupCase c in DeviceRoleCases.DupCases())
        {
            IReadOnlyList<GoalAppMatch> result = GoalAppMatching.OneEntryPerKindAndText(c.Input);
            Check($"st4/dup-entry: {c.Name}", S(result) == S(c.Expected), S(result));
            Check($"st4/dup-entry: {c.Name}: same list when nothing to merge", ReferenceEquals(result, c.Input) == c.SameList);
            Check($"st4/dup-entry: {c.Name}: one entry per kind and text after", result.Select(entry => (entry.Kind, entry.Text)).Distinct().Count() == result.Count);
        }

        // After merging, an older app's Keep gives no twin another twin's list.
        GoalAppMatch[] twins = [new(GoalAppMatchKind.Package, "com.a") { Devices = [DeviceRoleCases.D1] }, new(GoalAppMatchKind.Package, "com.a") { Devices = [DeviceRoleCases.D2] }];
        IReadOnlyList<GoalAppMatch> joined = GoalAppMatching.OneEntryPerKindAndText(twins);
        Check("st4/dup-entry: the merged entry holds both devices", joined.Count == 1 && joined[0].Devices!.SequenceEqual([DeviceRoleCases.D1, DeviceRoleCases.D2]));
    }

    private static void Gate(Chk Check)
    {
        foreach (DeviceRoleCases.GateCase c in DeviceRoleCases.GateCases())
        {
            SyncDeviceRoleGateState state = SyncDeviceRoleGate.Evaluate(DeviceRoleCases.At(c.ChangeSeconds), c.Puts.ToDictionary(put => put.Method, put => DeviceRoleCases.At(put.Seconds)), c.MethodsInUse);
            Check($"dr1/gate: {c.Name}", DeviceRoleCases.GateWord(state) == c.Expected, state.ToString());
        }

        // Instants, not offsets.
        SyncDeviceRoleGateState sameInstant = SyncDeviceRoleGate.Evaluate(DeviceRoleCases.At(0), new Dictionary<string, DateTimeOffset> { ["drive"] = DeviceRoleCases.At(0).ToUniversalTime() }, ["drive"]);
        Check("dr1/gate: the same instant in another offset opens it", sameInstant == SyncDeviceRoleGateState.Open);
    }

    private static void Restore(Chk Check)
    {
        foreach (DeviceRoleCases.RestoreCase c in DeviceRoleCases.RestoreCases())
        {
            List<SyncDeviceRole> restored = SyncDeviceRoles.Restore(c.Held, c.Previous, DeviceRoleCases.At(c.Seconds), c.By);
            Check($"dr1/restore: {c.Name}", S(restored) == S(c.Expected), S(restored));

            // Whatever the held list holds, merging the restore in puts every device back to the role it had before the change.
            DateTimeOffset later = Now.AddHours(1);
            List<SyncDeviceRole>? merged = SyncDeviceRoles.Merge(c.Held, restored, later);
            IReadOnlyDictionary<Guid, SyncDeviceRoleKind> after = SyncDeviceRoles.Effective(merged, c.Android);
            IReadOnlyDictionary<Guid, SyncDeviceRoleKind> before = SyncDeviceRoles.Effective(c.Previous, c.Android);
            Check($"dr1/restore: {c.Name}: every device resolves as before the change", before.OrderBy(pair => pair.Key).SequenceEqual(after.OrderBy(pair => pair.Key)));
        }
    }

    private static void Phones(Chk Check)
    {
        foreach (DeviceRoleCases.ThePhonesCase c in DeviceRoleCases.ThePhonesCases())
        {
            IReadOnlySet<Guid> phones = SyncDeviceRoles.ThePhones(SyncDeviceRoles.Effective(c.Entries, c.Android));
            Check($"dr1/the-phones: {c.Name}", phones.SetEquals(c.Expected), string.Join(",", phones.Select(id => id.ToString()[..4])));
        }

        foreach (DeviceRoleCases.PhonesChangedCase c in DeviceRoleCases.PhonesChangedCases())
        {
            bool changed = SyncDeviceRoles.PhonesChanged(SyncDeviceRoles.Effective(c.Before, c.BeforeAndroid), SyncDeviceRoles.Effective(c.After, c.AfterAndroid));
            Check($"dr1/phones-changed: {c.Name}", changed == c.Expected);
        }
    }

    private static void MainChanged(Chk Check)
    {
        foreach (DeviceRoleCases.MainChangedCase c in DeviceRoleCases.MainChangedCases())
        {
            bool changed = SyncDeviceRoles.MainChanged(SyncDeviceRoles.Effective(c.Before, c.BeforeAndroid), SyncDeviceRoles.Effective(c.After, c.AfterAndroid));
            Check($"dr1/main-changed: {c.Name}", changed == c.Expected);
        }
    }

    private static void FirstValue(Chk Check)
    {
        foreach (DeviceRoleCases.FirstValueCase c in DeviceRoleCases.FirstValueCases())
        {
            var data = new GoalSourceData([], c.Entries, TimeZoneInfo.Utc, null, true, null, null);
            double? first = GoalCounting.FirstValue(DeviceRoleCases.StepsGoalFrom(c.From), data);
            Check($"sr1/first-value: {c.Name}", first == c.ExpectedFirst, first?.ToString() ?? "null");
        }
    }

    private static void EntryWord(Chk Check)
    {
        foreach (DeviceRoleCases.EntryWordCase c in DeviceRoleCases.EntryWordCases())
        {
            string input = $"[{DeviceRoleCases.EntryText(c.StepsFromJson)}]";
            (List<GoalEntry> known, List<GoalNewerItem> newer) = GoalNewerJson.ReadList<GoalEntry>(input, SyncJson.Options);
            string text = GoalNewerJson.WriteList(known, newer, SyncJson.Options);
            Check($"sr1/entry-json: {c.Name}: newer items", newer.Count == c.NewerCount);
            Check($"sr1/entry-json: {c.Name}: word", known.FirstOrDefault()?.StepsFrom?.ToString() == c.Word);
            Check($"sr1/entry-json: {c.Name}: bytes", text == input, text);
        }
    }

    private static void Nowhere(Chk Check)
    {
        foreach (DeviceRoleCases.NowhereCase c in DeviceRoleCases.NowhereCases())
        {
            Check($"st4/nowhere: {c.Name}", GoalAppMatching.CountsNowhere(new GoalAppMatch(GoalAppMatchKind.Package, "a") { Devices = c.EntryDevices }, c.Counted) == c.Expected);
        }
    }

    // ---------------------------------------------------------------- privacy

    private static void Privacy(Chk Check)
    {
        // The new sync parts hold ids, words and times: the written file text has nothing else in them.
        SyncFile file = DeviceRoleCases.FileOf([DeviceRoleCases.R(DeviceRoleCases.D1, "main", 0, DeviceRoleCases.Pc)], DeviceRoleCases.T(true, 0, DeviceRoleCases.D1));
        JsonNode? root = JsonNode.Parse(S(file));
        JsonObject roles = root!["deviceRoles"]![0]!.AsObject();
        JsonObject tracking = root["stepsTracking"]!.AsObject();
        Check("privacy: a role entry has only id, role, at and by", roles.Select(pair => pair.Key).SequenceEqual(["id", "role", "at", "by"]));
        Check("privacy: the steps switch has only on, at and by", tracking.Select(pair => pair.Key).SequenceEqual(["on", "at", "by"]));
        Check("privacy: the entry's class word is one of two words", Enum.GetNames<GoalStepsFrom>().OrderBy(name => name).SequenceEqual(["Phone", "Watch"]));
    }

}
