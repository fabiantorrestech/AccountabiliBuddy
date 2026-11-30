using System.Diagnostics;
using System.Text.Json;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using static AccountabiliBuddy.Checks.Goals.GoalDerivedCases;

namespace AccountabiliBuddy.Checks.Goals;

/// <summary>GS1b (ADR 79 derived values, compact rows, month/year history files; C# Core).</summary>
internal static class GoalHistoryChecks
{
    public static void Run(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);
        static bool Throws(Action action)
        {
            try
            {
                action();
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }

        // ---- Model ----
        GoalEntry derived = Derived(GScreen, GoalEntrySource.ScreenTime, Phone, 38, GoalDerivedCases.T(10));
        string objectJson = GoalDerivedCases.J(derived);
        Check("gs1b/model: deviceId is written when set (object form) and read back; a hand entry writes none; FocusLocal reads and writes by name",
            objectJson.Contains("\"deviceId\":\"" + Phone.ToString("D") + "\"", StringComparison.Ordinal)
            && JsonSerializer.Deserialize<GoalEntry>(objectJson, SyncJson.Options) == derived
            && !GoalDerivedCases.J(Hand(GoalDerivedCases.H1, GSteps, 1, GoalDerivedCases.T(5))).Contains("deviceId", StringComparison.Ordinal)
            && GoalDerivedCases.J(derived with { Source = GoalEntrySource.FocusLocal }).Contains("\"source\":\"FocusLocal\"", StringComparison.Ordinal),
            objectJson);
        Check("gs1b/derived id: deterministic, a version 5 id, different for each of goal, source, device and day",
            GoalDerivedIds.For(GScreen, GoalEntrySource.ScreenTime, Phone, Day) == GoalDerivedIds.For(GScreen, GoalEntrySource.ScreenTime, Phone, Day)
            && GoalDerivedIds.For(GScreen, GoalEntrySource.ScreenTime, Phone, Day).ToString("D")[14] == '5'
            && new[]
            {
                GoalDerivedIds.For(GScreen, GoalEntrySource.ScreenTime, Phone, Day), GoalDerivedIds.For(GSteps, GoalEntrySource.ScreenTime, Phone, Day),
                GoalDerivedIds.For(GScreen, GoalEntrySource.HealthConnect, Phone, Day), GoalDerivedIds.For(GScreen, GoalEntrySource.ScreenTime, Pc1, Day),
                GoalDerivedIds.For(GScreen, GoalEntrySource.ScreenTime, Phone, Day.AddDays(1)),
            }.Distinct().Count() == 5);

        // ---- Rows ----
        foreach (RowCase item in RowCases())
        {
            string text = Rows(item.Entries);
            IReadOnlyList<GoalEntry> back = ReadRows(text);
            bool exact = back.Count == item.Entries.Count && back.Zip(item.Entries).All(pair => GoalDerivedCases.J(pair.First) == GoalDerivedCases.J(pair.Second) && pair.First == pair.Second
                && pair.First.EditedAt.Offset == pair.Second.EditedAt.Offset && pair.First.EditedAt.Ticks == pair.Second.EditedAt.Ticks
                && BitConverter.DoubleToInt64Bits(pair.First.Value) == BitConverter.DoubleToInt64Bits(pair.Second.Value)
                && BitConverter.DoubleToInt64Bits(pair.First.Position) == BitConverter.DoubleToInt64Bits(pair.Second.Position));
            Check("gs1b/rows: " + item.Name, item.Holds(text), text);
            Check("gs1b/rows round trip exact (every field, ticks, offset, read again the same text): " + item.Name, exact && Rows(back) == text,
                text + " -> " + ObjectForm(back));
        }

        foreach ((string name, string json, Func<IReadOnlyList<GoalEntry>, string, bool> holds) in ReadCases())
        {
            IReadOnlyList<GoalEntry>? list = ReadRows(json);
            string again = list is null ? "" : Rows(list);
            Check("gs1b/rows read: " + name, holds(list!, again), again);
        }

        GoalEntry derivedRow = Derived(GScreen, GoalEntrySource.ScreenTime, Phone, 38, new DateTimeOffset(2026, 11, 10, 21, 0, 0, TimeSpan.Zero));
        GoalEntry handRow = Hand(GoalDerivedCases.H1, GSteps, 30, new DateTimeOffset(2026, 11, 10, 21, 0, 0, TimeSpan.Zero));
        int derivedBytes = Rows([derivedRow]).Length - 2;
        int handBytes = Rows([handRow]).Length - 2;
        int objectBytes = ObjectForm([derivedRow]).Length - 2;
        Console.WriteLine($"SIZE  gs1b/row: derived row {derivedBytes} B, hand row {handBytes} B, object form {objectBytes} B ({Rows([derivedRow])})");
        Check($"gs1b/rows: a row is smaller than the object form (derived {derivedBytes} B, hand {handBytes} B, object {objectBytes} B)",
            derivedBytes < objectBytes / 2 && handBytes < objectBytes / 2);

        // ---- The sync file: rows in goalEntries, the merged-years marker ----
        SyncFile file = SyncGoalParts.Into(GoalSyncCases.EmptyFile(), GoalSyncCases.L([], [], [derivedRow, handRow])) with
        {
            GoalYearsMerged = [new SyncGoalYearMerged(2025, Pc1, new DateTimeOffset(2026, 2, 3, 9, 0, 0, TimeSpan.Zero))],
        };
        string fileJson = GoalDerivedCases.J(file);
        Check("gs1b/file: goalEntries are written as rows; the marker as goalYearsMerged [{year, rolledBy, rolledAt}]",
            fileJson.Contains("\"goalEntries\":[{\"g\":", StringComparison.Ordinal)
            && fileJson.Contains("\"goalYearsMerged\":[{\"year\":2025,\"rolledBy\":\"" + Pc1.ToString("D") + "\",\"rolledAt\":\"2026-02-03T09:00:00+00:00\"}]", StringComparison.Ordinal), fileJson);
        var key = SyncKey.FromSecret(Enumerable.Range(1, 25).Select(i => (byte)i).ToArray());
        SyncFile? opened = SyncFileCodec.Open(SyncFileCodec.Seal(file, key), key);
        Check("gs1b/file: sealed and opened, the rows and the marker come back the same", opened is not null && GoalDerivedCases.J(opened) == fileJson);
        Check("gs1b/file: a QR file carries no marker", SyncFileBuilder.ForQr(file, TimeZoneInfo.Utc).GoalYearsMerged is null);
        string oddMarker = fileJson.Replace("\"goalYearsMerged\":[", "\"goalYearsMerged\":[{\"year\":\"x\"},", StringComparison.Ordinal);
        Check("gs1b/file: the marker reads leniently (an odd item left out); a file without it reads as none",
            JsonSerializer.Deserialize<SyncFile>(oddMarker, SyncJson.Options) is { GoalYearsMerged.Count: 1 }
            && JsonSerializer.Deserialize<SyncFile>(GoalDerivedCases.J(GoalSyncCases.EmptyFile()), SyncJson.Options) is { GoalYearsMerged: null });
        string gs1aObjectFile = fileJson.Replace(Rows([derivedRow, handRow]), ObjectForm([derivedRow, handRow]), StringComparison.Ordinal);
        Check("gs1b/file: a file written with GS1a's object-form entries still reads (same entries)",
            gs1aObjectFile != fileJson && JsonSerializer.Deserialize<SyncFile>(gs1aObjectFile, SyncJson.Options) is { GoalEntries: [{ } a, { } b] } && a == derivedRow && b == handRow);

        // ---- Counting ----
        foreach (CountCase item in CountCases())
        {
            GoalDayState state;
            try
            {
                state = Count(item);
            }
            catch (Exception ex)
            {
                Check("gs1b/counting: " + item.Name, false, "throws " + ex.Message);
                continue;
            }

            Check("gs1b/counting: " + item.Name, item.Holds(state),
                $"value {state.Value}, minutes {state.Minutes}, hit {state.Hit}, status {state.Status}, short {state.Short}, sources {string.Join("/", state.Sources)}, byHand {state.ByHand}");
        }

        // A PC writes its extras from the same rules counting reads back.
        var ownSessions = GoalFocusAttribution.FromSynced([Session(9, 0, 20, "Spanish", null), Session(10, 0, 15, null, "spanish")], Now, Zone);
        Check("gs1b/derived minutes: the #tag extra is the own sessions' focus with #tags minus without (15 of 35)",
            GoalDerivedMinutes.FocusLocalExtra(TagsGoal(), ownSessions, Day) == 15 && GoalDerivedMinutes.FocusLocalExtra(TagsGoal() with { Sources = [TagsGoal().Sources[1]] }, ownSessions, Day) == 0);
        var calendarData = new GoalSourceData(GoalFocusAttribution.FromSynced([Session(9, 0, 20, "Spanish", null)], Now, Zone), [], Zone, Calendar((9, 0, 40), (13, 0, 10)));
        Check("gs1b/derived minutes: the calendar extra is the calendar beyond every focus window of the goal (20 + 10 = 30)",
            GoalDerivedMinutes.CalendarExtra(CalendarGoal, calendarData, Day) == 30 && GoalDerivedMinutes.CalendarExtra(CalendarGoal, calendarData with { CalendarWindows = null }, Day) == 0);

        // ---- Writer ----
        foreach (WriterCase item in WriterCases())
        {
            IReadOnlyList<GoalEntry> changes = Write(item);
            Check("gs1b/writer: " + item.Name, item.Holds(changes), ObjectForm(changes));
        }

        IReadOnlyList<GoalEntry> nanHeld = [Derived(GScreen, GoalEntrySource.ScreenTime, Phone, 30, GoalDerivedCases.T(600))];
        IReadOnlyList<GoalEntry> nanAgain = GoalDerivedWriter.Changes(nanHeld, Phone,
            [new GoalDerivedReading(GScreen, GoalEntrySource.ScreenTime, Day, double.NaN), new GoalDerivedReading(GScreen, GoalEntrySource.ScreenTime, Day.AddDays(-1), double.PositiveInfinity)], [], Now);
        Check("gs1b/writer: a NaN or infinite reading writes nothing, run after run (no churn, no NaN row)", nanAgain.Count == 0
            && GoalDerivedWriter.Changes(GoalDerivedWriter.Applied(nanHeld, nanAgain), Phone, [new GoalDerivedReading(GScreen, GoalEntrySource.ScreenTime, Day, double.NaN)], [], Now).Count == 0);
        Check("gs1b/writer: Beeminder or hand values are never written as a device's derived value",
            Throws(() => GoalDerivedWriter.Changes([], Pc1, [new GoalDerivedReading(GBee, GoalEntrySource.Beeminder, Day, 1)], [], Now))
            && Throws(() => GoalDerivedWriter.Changes([], Pc1, [], [new GoalDerivedCover(GBee, GoalEntrySource.Hand, Day, Day)], Now)));
        GoalEntry bee = new(GoalDerivedCases.B1, GBee, Day, null, 6, GoalEntrySource.Beeminder, GoalDerivedCases.T(600), 0, null, Pc1);
        Check("gs1b/writer: Beeminder entries change only on a PC with a token (any such PC); hand entries never; another device's derived value never",
            GoalDerivedWriter.MayChange(bee, Pc2, hasBeeminderToken: true) && !GoalDerivedWriter.MayChange(bee, Pc1, hasBeeminderToken: false)
            && !GoalDerivedWriter.MayChange(Hand(GoalDerivedCases.H1, GBee, 1, GoalDerivedCases.T(5)), Pc1, true)
            && GoalDerivedWriter.MayChange(Derived(GScreen, GoalEntrySource.ScreenTime, Pc1, 1, GoalDerivedCases.T(5)), Pc1, false)
            && !GoalDerivedWriter.MayChange(Derived(GScreen, GoalEntrySource.ScreenTime, Pc1, 1, GoalDerivedCases.T(5)), Phone, true));
        IReadOnlyList<GoalEntry> heldList = [Hand(GoalDerivedCases.H1, GScreen, 1, GoalDerivedCases.T(900)), Derived(GScreen, GoalEntrySource.ScreenTime, Phone, 30, GoalDerivedCases.T(600))];
        IReadOnlyList<GoalEntry> applied = GoalDerivedWriter.Applied(heldList,
            GoalDerivedWriter.Changes(heldList, Phone, [new GoalDerivedReading(GScreen, GoalEntrySource.ScreenTime, Day, 31), new GoalDerivedReading(GScreen, GoalEntrySource.ScreenTime, Day.AddDays(-1), 5)], [], Now));
        Check("gs1b/writer: Applied replaces in place and adds new ones at the end",
            applied.Count == 3 && applied[0] == heldList[0] && applied[1] is { Value: 31 } && applied[2] is { Value: 5 });

        // ---- Merge (derived entries, entry tombstones) ----
        foreach (GoalMergeCase item in MergeCases())
        {
            GoalSyncLists first = GoalSyncPartsJson.Read(item.First);
            GoalSyncLists second = GoalSyncPartsJson.Read(item.Second);
            GoalSyncLists merged = GoalSyncMerge.Merge(first, second, item.Now);
            string text = GoalSyncPartsJson.Text(merged);
            GoalSyncLists reread = GoalSyncPartsJson.Read(text);
            string[] again =
            [
                GoalSyncPartsJson.Text(GoalSyncMerge.Merge(reread, first, item.Now)), GoalSyncPartsJson.Text(GoalSyncMerge.Merge(first, reread, item.Now)),
                GoalSyncPartsJson.Text(GoalSyncMerge.Merge(reread, second, item.Now)), GoalSyncPartsJson.Text(GoalSyncMerge.Merge(second, reread, item.Now)),
                GoalSyncPartsJson.Text(GoalSyncMerge.Merge(reread, reread, item.Now)),
            ];
            Check("gs1b/merge: " + item.Name, item.Holds(merged), text);
            Check("gs1b/merge both ways: " + item.Name, GoalSyncPartsJson.Text(GoalSyncMerge.Merge(second, first, item.Now)) == text);
            Check("gs1b/merge again (idempotent, read back): " + item.Name, again.All(other => other == text), again.FirstOrDefault(other => other != text) ?? "");
        }

        NewerDerivedRow(check);
        History(check);
        Size(check);
    }

    // A newer app's derived row without "i" (an unknown field): its id rebuilt from g/s/w/d, so it windows, files and merges by id (item 5).
    private static void NewerDerivedRow(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);
        GoalDerivedCases.NewerRowCase item = GoalDerivedCases.NewerDerivedRowCase();
        IReadOnlyList<GoalEntry> v1 = ReadRows(item.V1);
        IReadOnlyList<GoalEntry> v2 = ReadRows(item.V2);
        GoalRawItem? raw = GoalRawItem.TryRead(GoalNewerJson.NewerOf(v1).Single().Json);
        Check("gs1b/newer derived row: kept as written, its id rebuilt from goal, source, device and day",
            v1.Count == 0 && raw is not null && raw.Id == GoalDerivedIds.For(GSteps, GoalEntrySource.HealthConnect, Phone, Day), raw?.Id.ToString() ?? "null");
        Check("gs1b/newer derived row: windowed by its stamp (200 days old: not in the regular file)", Rows(GoalSyncWindow.Recent(v1, item.Now)) == "[]");
        Check("gs1b/newer derived row: in its month file", GoalNewerJson.NewerOf(GoalHistoryRules.MonthContent(v1, item.Year, item.Month)).Count == 1
            && GoalHistoryRules.MonthsOf(v1).SequenceEqual([(item.Year, item.Month)]));
        IReadOnlyList<GoalEntry> unioned = GoalHistoryRules.MergeEntries([v1, v2], item.Now);
        Check("gs1b/newer derived row: two versions merge by id, the newer wins (history and goal merge, both ways)",
            GoalNewerJson.NewerOf(unioned) is [{ } one] && one.Json.GetProperty("v").GetDouble() == 200
            && Rows(GoalHistoryRules.MergeEntries([v2, v1], item.Now)) == Rows(unioned)
            && GoalNewerJson.NewerOf(GoalSyncMerge.Merge(item.Lists with { Entries = v1 }, item.Lists with { Entries = v2 }, item.Now).Entries).Count == 1
            && GoalSyncCases.J(GoalSyncMerge.Merge(item.Lists with { Entries = v1 }, item.Lists with { Entries = v2 }, item.Now))
                == GoalSyncCases.J(GoalSyncMerge.Merge(item.Lists with { Entries = v2 }, item.Lists with { Entries = v1 }, item.Now)), Rows(unioned));
    }

    private static void History(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);

        // ---- Window ----
        (string windowName, IReadOnlyList<GoalEntry> windowEntries, DateTimeOffset windowNow, IReadOnlyList<Guid> kept) = GoalHistoryCases.WindowCase();
        IReadOnlyList<GoalEntry> recent = GoalSyncWindow.Recent(windowEntries, windowNow);
        string recentRows = Rows(recent);
        Check("gs1b/window: " + windowName, recent.Select(entry => entry.Id).SequenceEqual(kept) && GoalNewerJson.NewerOf(recent) is [{ } newerKept]
            && newerKept.Json.GetProperty("editedAt").GetString()!.StartsWith("2026-11-10", StringComparison.Ordinal)
            && recentRows.IndexOf("Smartwatch", StringComparison.Ordinal) > recentRows.LastIndexOf("\"g\"", StringComparison.Ordinal), recentRows);
        Check("gs1b/window: the other parts travel whole; only entries are windowed",
            GoalSyncWindow.Apply(GoalSyncCases.L([GoalSyncCases.Learning(windowNow.AddDays(-400))], [], windowEntries), windowNow) is { Areas.Count: 1, Entries.Count: 3 });

        // ---- Month of, month writes ----
        Check("gs1b/month of: the UTC month of the stamp (a -05:00 evening on 31 October is November; a deletion moves it)",
            GoalHistoryRules.MonthOf(Hand(GoalDerivedCases.H1, GSteps, 1, new DateTimeOffset(2026, 10, 31, 20, 30, 0, TimeSpan.FromHours(-5)))) == (2026, 11)
            && GoalHistoryRules.MonthOf(Hand(GoalDerivedCases.H1, GSteps, 1, new DateTimeOffset(2026, 10, 31, 23, 59, 59, TimeSpan.Zero))) == (2026, 10)
            && GoalHistoryRules.MonthOf(Hand(GoalDerivedCases.H1, GSteps, 1, new DateTimeOffset(2026, 10, 3, 1, 0, 0, TimeSpan.Zero)) with { DeletedAt = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero) }) == (2026, 12));
        foreach (GoalHistoryCases.MonthCase item in GoalHistoryCases.MonthCases())
        {
            GoalHistoryMonth? fileOut = GoalHistoryRules.MonthToWrite(item.Last, item.Held, Phone, item.Year, item.Month, item.Now);
            Check("gs1b/month write: " + item.Name, item.Holds(fileOut), fileOut is null ? "null" : GoalDerivedCases.J(fileOut));
        }

        // ---- What to read ----
        foreach (GoalHistoryCases.ReadCase item in GoalHistoryCases.ReadCases())
        {
            List<GoalHistoryFileKey> read = GoalHistoryRules.ToRead(item.Listing, item.LastRead, item.LastMerge, item.RemovedSet, item.Self, item.NewToGroup, GoalHistoryCases.MidNov).Select(file => file.Key).ToList();
            Check("gs1b/to read: " + item.Name, read.SequenceEqual(item.Expected), GoalDerivedCases.J(read));
        }

        // ---- Roller, roll-up, removal, marker ----
        List<(string Name, GoalHistoryDevice[] Devices)> rollers = GoalHistoryCases.RollerCases().ToList();
        Check("gs1b/roller: " + rollers[0].Name, GoalHistoryRules.Roller(rollers[0].Devices) == Pc1);
        Check("gs1b/roller: " + rollers[1].Name, GoalHistoryRules.Roller(rollers[1].Devices) == Guid.Parse("0b000000-0000-0000-0000-000000000002"));
        Check("gs1b/roller: " + rollers[2].Name, GoalHistoryRules.Roller(rollers[2].Devices) is null);
        foreach (GoalHistoryCases.RollCase item in GoalHistoryCases.RollCases())
        {
            GoalHistoryYear? year = GoalHistoryRules.RollUp(item.Existing, item.Months, 2026, Pc1, item.ListingOrNone, item.Now);
            bool addsOnly = item.Existing is null || year is null || item.Existing.Entries.All(old => year.Entries.Any(entry => entry.Id == old.Id));
            Check("gs1b/roll-up: " + item.Name, item.Holds(year) && addsOnly, year is null ? "null" : GoalDerivedCases.J(year));
        }

        // Every multi-input history rule gives one result in every order of its inputs.
        foreach (GoalHistoryCases.RollCase item in GoalHistoryCases.RollCases().Where(item => item.Months.Count > 1))
        {
            List<string> rolls = GoalHistoryCases.Permutations(Enumerable.Range(0, item.Months.Count).ToArray())
                .Select(order => GoalHistoryRules.RollUp(item.Existing, order.Select(index => item.Months[index]).ToList(), 2026, Pc1, item.ListingOrNone, item.Now))
                .Select(year => year is null ? "null" : GoalDerivedCases.J(year)).Distinct(StringComparer.Ordinal).ToList();
            Check("gs1b/roll-up every order of the month files: " + item.Name, rolls.Count == 1, string.Join("\n", rolls));
        }

        foreach (GoalHistoryCases.ReadCase item in GoalHistoryCases.ReadCases())
        {
            List<string> reads = GoalHistoryCases.Permutations(Enumerable.Range(0, item.Listing.Count).ToArray())
                .Select(order => GoalDerivedCases.J(GoalHistoryRules.ToRead(order.Select(index => item.Listing[index]).ToList(), item.LastRead, item.LastMerge, item.RemovedSet, item.Self, item.NewToGroup, GoalHistoryCases.MidNov)))
                .Distinct(StringComparer.Ordinal).ToList();
            Check("gs1b/to read every listing order: " + item.Name, reads.Count == 1, string.Join("\n", reads));
        }

        GoalHistoryCases.Converge mergeInputs = GoalHistoryCases.ConvergeCase();
        List<IReadOnlyList<GoalEntry>> rowLists = [.. mergeInputs.Months.Select(month => month.Entries), mergeInputs.Year.Entries, mergeInputs.Regular.Entries];
        List<string> unions = GoalHistoryCases.Permutations(Enumerable.Range(0, rowLists.Count).ToArray())
            .Select(order => Rows(GoalHistoryRules.MergeEntries(order.Select(index => rowLists[index]), mergeInputs.Now))).Distinct(StringComparer.Ordinal).ToList();
        Check("gs1b/merge entries every order (the roll-up's union), and again with itself", unions.Count == 1
            && Rows(GoalHistoryRules.MergeEntries([ReadRows(unions[0]), ReadRows(unions[0])], mergeInputs.Now)) == unions[0], string.Join("\n", unions));
        IReadOnlyList<GoalEntry> windowRows = GoalHistoryCases.WindowCase().Entries;
        Check("gs1b/month content: every entry lands in exactly one month (the months' union is the whole list)",
            windowRows.Concat(GoalHistoryCases.MonthCases().First().Held).GroupBy(GoalHistoryRules.MonthOf)
                .Sum(group => GoalHistoryRules.MonthContent(windowRows.Concat(GoalHistoryCases.MonthCases().First().Held).ToList(), group.Key.Year, group.Key.Month).Count)
            == windowRows.Count + GoalHistoryCases.MonthCases().First().Held.Count);

        foreach (GoalHistoryCases.RemoveCase item in GoalHistoryCases.RemoveCases())
        {
            Check("gs1b/may remove: " + item.Name, GoalHistoryRules.MayRemoveMonth(item.Key, item.WrittenAt, item.Year, item.Devices, item.Now) == item.Expected);
        }

        foreach (GoalHistoryCases.ActiveCase item in GoalHistoryCases.ActiveCases())
        {
            IReadOnlyList<GoalHistoryDevice> active = GoalHistoryRules.ActiveDevices(item.Group, item.Self, item.Now);
            Check("gs1b/active devices: " + item.Name, active.Select(device => device.Id).SequenceEqual(item.Expected), GoalDerivedCases.J(active));
        }

        GoalHistoryYear rolled = GoalHistoryRules.RollUp(null, [Month(Pc1, 2026, 3, new DateTimeOffset(2026, 4, 1, 1, 0, 0, TimeSpan.Zero), GoalHistoryCases.Y(GScreen, Pc1, 10, 3, 5))], 2026, Pc1, [], GoalHistoryCases.Feb)!;
        IReadOnlyList<SyncGoalYearMerged> marked = GoalHistoryRules.Marked(
            [new SyncGoalYearMerged(2026, Pc1, GoalHistoryCases.Feb.AddDays(1)), new SyncGoalYearMerged(2024, Pc1, GoalHistoryCases.Feb), new SyncGoalYearMerged(2026, Pc2, GoalHistoryCases.Feb.AddDays(-3)),
             new SyncGoalYearMerged(2023, Guid.Empty, GoalHistoryCases.Feb)], rolled);
        Check("gs1b/marker: merging a year file marks its (year, rolling PC) version; a newer mark already held stays; another PC's file of the year is its own item; no rolling PC dropped",
            marked.SequenceEqual([new SyncGoalYearMerged(2024, Pc1, GoalHistoryCases.Feb), new SyncGoalYearMerged(2026, Pc1, GoalHistoryCases.Feb.AddDays(1)), new SyncGoalYearMerged(2026, Pc2, GoalHistoryCases.Feb.AddDays(-3))])
            && GoalHistoryRules.Marked(null, rolled).SequenceEqual([new SyncGoalYearMerged(2026, Pc1, GoalHistoryCases.Feb)]), GoalDerivedCases.J(marked));
        Check("gs1b/year key: a year file is keyed by year and rolling PC (two PCs' files of one year never share a name)",
            rolled.Key == GoalHistoryFileKey.ForYear(2026, Pc1) && (rolled with { RolledBy = Pc2 }).Key != rolled.Key && rolled.Key.DeviceId == Pc1);
        Check("gs1b/marker: an item without rolledBy reads as the empty id (matches no year file)",
            JsonSerializer.Deserialize<SyncGoalYearMerged>("{\"year\":2026,\"rolledAt\":\"2027-02-01T09:00:00+00:00\"}", SyncJson.Options) is { RolledBy: var none } && none == Guid.Empty);

        // ---- Codec ----
        var key = SyncKey.FromSecret(Enumerable.Range(1, 25).Select(i => (byte)i).ToArray());
        GoalHistoryMonth month = Month(Phone, 2026, 11, GoalHistoryCases.MidNov, Derived(GScreen, GoalEntrySource.ScreenTime, Phone, 38, GoalDerivedCases.T(10)), Hand(GoalDerivedCases.H1, GSteps, 1, GoalDerivedCases.T(20)));
        byte[] sealedMonth = GoalHistoryCodec.Seal(month, key);
        byte[] sealedYear = GoalHistoryCodec.Seal(rolled, key);
        Check("gs1b/codec: month and year files seal (ABM1 / ABY1) and open the same; neither opens as the other or as a sync file; another key opens nothing",
            GoalHistoryCodec.OpenMonth(sealedMonth, key) is { } openedMonth && GoalDerivedCases.J(openedMonth) == GoalDerivedCases.J(month)
            && GoalHistoryCodec.OpenYear(sealedYear, key) is { } openedYear && GoalDerivedCases.J(openedYear) == GoalDerivedCases.J(rolled)
            && GoalHistoryCodec.OpenYear(sealedMonth, key) is null && GoalHistoryCodec.OpenMonth(sealedYear, key) is null && SyncFileCodec.Open(sealedMonth, key) is null
            && GoalHistoryCodec.OpenMonth(sealedMonth, SyncKey.FromSecret(Enumerable.Range(2, 25).Select(i => (byte)i).ToArray())) is null
            && sealedMonth.Take(4).SequenceEqual("ABM1"u8.ToArray()) && sealedYear.Take(4).SequenceEqual("ABY1"u8.ToArray())
            && GoalHistoryCodec.SealedLength(month) == sealedMonth.Length);
        Check("gs1b/codec: a newer format version is refused",
            GoalHistoryCodec.OpenMonth(GoalHistoryCodec.Seal(month with { FormatVersion = 2 }, key), key) is null);
        string monthJson = GoalDerivedCases.J(month);
        Check("gs1b/codec: a month file's JSON is {formatVersion, deviceId, year, month, writtenAt, entries as rows}",
            monthJson.StartsWith("{\"formatVersion\":1,\"deviceId\":\"" + Phone.ToString("D") + "\",\"year\":2026,\"month\":11,\"writtenAt\":", StringComparison.Ordinal)
            && monthJson.Contains("\"entries\":[{", StringComparison.Ordinal) && GoalDerivedCases.J(rolled).Contains("\"months\":[{\"deviceId\":", StringComparison.Ordinal), monthJson);

        // ---- Convergence and stale files ----
        GoalHistoryCases.Converge converge = GoalHistoryCases.ConvergeCase();
        List<string> orders = GoalHistoryCases.ConvergeOrders(converge);
        GoalSyncLists result = GoalSyncPartsJson.Read(orders[0]);
        Check($"gs1b/converge: {converge.Name} ({orders.Count - 1} orders + all at once give one result)",
            orders.Distinct(StringComparer.Ordinal).Count() == 1, string.Join("\n", orders.Distinct(StringComparer.Ordinal).Take(3)));
        Check("gs1b/converge: the result: the newer October value, the removed old value and the long-dead entry stay removed, an unknown goal's row dropped, the new goal's entry kept, the brought goal's 2025 row kept",
            result.Entries.Count == 6 && result.Entries.Single(entry => entry.GoalId == GSteps && entry.Source == GoalEntrySource.HealthConnect).Value == 8100
            && result.Entries.Count(entry => !entry.IsLive) == 2 && result.Entries.Single(entry => entry.Id == GoalDerivedCases.H1).IsLive == false
            && !result.Entries.Any(entry => entry.Id == H2) && result.Entries.Any(entry => entry.GoalId == GoalHistoryCases.Gx)
            && result.Entries.Any(entry => entry.GoalId == GoalHistoryCases.Gy && entry.Value == 44), orders[0]);
        GoalSyncLists againAll = result;
        foreach (GoalHistoryRows rows in converge.Months.Append(converge.Year))
        {
            againAll = GoalHistoryRules.Merge(againAll, null, [rows], converge.Now).Lists;
        }

        againAll = GoalHistoryRules.Merge(againAll, converge.Regular, [], converge.Now).Lists;
        Check("gs1b/converge again: merging every input once more changes nothing", GoalSyncCases.J(againAll) == orders[0]);
        GoalHistoryMerged allAtOnce = GoalHistoryRules.Merge(converge.Held, converge.Regular, [.. converge.Months, converge.Year], converge.Now);
        Check("gs1b/converge: read files are every file but the one holding an unknown goal's row (it stays unread, read again next time)",
            allAtOnce.Read.Count == 3 && !allAtOnce.Read.Contains(converge.Months[0].File) && allAtOnce.Dropped is [{ } orphanRow] && orphanRow.Id == H2,
            GoalDerivedCases.J(allAtOnce.Read));

        // Rows before their goal (the GS1b review's item 2): both orders give the same lists once the unread file is read again.
        foreach (GoalHistoryCases.OrphanCase item in GoalHistoryCases.OrphanCases())
        {
            (GoalHistoryMerged rowsFirst, GoalHistoryMerged goalsAfter, GoalHistoryMerged reread, GoalHistoryMerged goalsFirst) = GoalHistoryCases.OrphanRun(item);
            Check("gs1b/history before goal: " + item.Name + ": rows first are dropped, the file is NOT recorded as read, the device stays new to the group",
                rowsFirst.Read.Count == 0 && rowsFirst.Dropped.Count == 1 && rowsFirst.Lists.Entries.Count == 0 && GoalHistoryRules.StillNewToGroup(true, rowsFirst)
                && !GoalHistoryRules.StillNewToGroup(true, goalsAfter), GoalDerivedCases.J(rowsFirst.Read));
            Check("gs1b/history before goal: " + item.Name + ": read again after the regular file = regular first then rows (both orders converge), now recorded",
                reread.Read.Count == 1 && reread.Dropped.Count == 0 && reread.Lists.Entries.Count == 1
                && GoalSyncCases.J(reread.Lists) == GoalSyncCases.J(goalsFirst.Lists) && goalsFirst.Read.Count == 1, GoalSyncCases.J(reread.Lists));
        }

        (GoalSyncLists _, IReadOnlyList<GoalHistoryListing> leftUnread) = GoalHistoryCases.ConvergeOne(converge,
            [(null, converge.Months[2]), (null, converge.Months[0]), (converge.Regular, null), (null, converge.Months[1]), (null, converge.Year)]);
        Check("gs1b/converge: after the next sync only the file with the unknown goal's row is still unread",
            leftUnread.SequenceEqual([converge.Months[0].File]), GoalDerivedCases.J(leftUnread));

        // A stale month file after the tombstone was merged long ago (tombstones kept for good): never revives.
        GoalEntry live = Hand(GoalDerivedCases.H1, GSteps, 1, GoalHistoryCases.MidNov.AddDays(-300));
        GoalEntry tomb = live with { EditedAt = GoalHistoryCases.MidNov.AddDays(-200), DeletedAt = GoalHistoryCases.MidNov.AddDays(-200) };
        GoalSyncLists store = GoalSyncCases.L([GoalSyncCases.Learning(GoalHistoryCases.MidNov.AddDays(-400))], [GoalSyncCases.Spanish(GoalHistoryCases.MidNov.AddDays(-400), Pc1) with { Id = GSteps }]);
        GoalHistoryListing staleFile = new(GoalHistoryFileKey.ForMonth(Phone, 2026, 1), GoalHistoryCases.MidNov.AddDays(-300));
        GoalSyncLists afterTomb = GoalHistoryRules.Merge(store, null, [new GoalHistoryRows(staleFile, [tomb])], GoalHistoryCases.MidNov.AddDays(-150)).Lists;
        GoalSyncLists afterStale = GoalHistoryRules.Merge(afterTomb, null, [new GoalHistoryRows(staleFile, [live])], GoalHistoryCases.MidNov).Lists;
        Check("gs1b/stale: a removed entry's tombstone, merged 150 days ago, is still held and a stale month file's live copy loses to it",
            afterTomb.Entries is [{ IsLive: false }] && afterStale.Entries is [{ IsLive: false }], GoalSyncCases.J(afterStale));
    }

    // 3 years x 20 goals x 3 devices: derived rows (and some hand rows) as the regular file (90 days), a month file and a year file.
    private static void Size(Action<string, bool, string> check)
    {
        Guid[] devices = [Pc1, Phone, Pc2];
        GoalEntrySource[] sources = [GoalEntrySource.ScreenTime, GoalEntrySource.HealthConnect, GoalEntrySource.ScreenTime];
        var random = new Random(79);
        var entries = new List<GoalEntry>();
        var goals = new List<Goal>();
        DateOnly today = DateOnly.FromDateTime(GoalHistoryCases.MidNov.UtcDateTime);
        DateOnly start = today.AddDays(-3 * 365);
        for (int g = 0; g < 20; g++)
        {
            Guid goalId = new($"99999999-0000-0000-0000-{g + 100:D12}");
            goals.Add(GoalSyncCases.Spanish(GoalHistoryCases.MidNov.AddDays(-1200), Pc1) with { Id = goalId, Name = $"Goal {g}" });
            for (int day = 0; day < 3 * 365; day++)
            {
                DateOnly date = start.AddDays(day);
                for (int d = 0; d < devices.Length; d++)
                {
                    DateTimeOffset at = new DateTimeOffset(date.ToDateTime(new TimeOnly(21, 0)), TimeSpan.Zero).AddTicks(random.Next());
                    entries.Add(g % 5 == 0 && d == 0
                        ? new GoalEntry(Guid.NewGuid(), goalId, date, null, random.Next(0, 3), GoalEntrySource.Hand, at)
                        : new GoalEntry(GoalDerivedIds.For(goalId, sources[d], devices[d], date), goalId, date, null, random.Next(0, 200), sources[d], at, 0, null, devices[d]));
                }
            }
        }

        static double Mb(long bytes) => bytes / 1024.0 / 1024.0;
        var stopwatch = Stopwatch.StartNew();
        GoalSyncLists lists = GoalSyncCases.L([GoalSyncCases.Learning(GoalHistoryCases.MidNov.AddDays(-1200))], goals, entries);
        SyncFile all = SyncGoalParts.Into(GoalSyncCases.EmptyFile(), lists);
        long allJson = JsonSerializer.SerializeToUtf8Bytes(all, SyncJson.Options).Length;
        long allSealed = SyncFileCodec.SealedLength(all);
        SyncFile windowed = SyncGoalParts.Into(GoalSyncCases.EmptyFile(), GoalSyncWindow.Apply(lists, GoalHistoryCases.MidNov));
        long windowJson = JsonSerializer.SerializeToUtf8Bytes(windowed, SyncJson.Options).Length;
        long windowSealed = SyncFileCodec.SealedLength(windowed);
        double fileMs = stopwatch.Elapsed.TotalMilliseconds;

        stopwatch.Restart();
        (int year, int monthNumber) = GoalHistoryRules.OpenMonths(GoalHistoryCases.MidNov)[0];
        GoalHistoryMonth month = GoalHistoryRules.MonthToWrite(null, entries, Pc1, year, monthNumber, GoalHistoryCases.MidNov)!;
        long monthJson = JsonSerializer.SerializeToUtf8Bytes(month, SyncJson.Options).Length;
        long monthSealed = GoalHistoryCodec.SealedLength(month);
        int lastFullYear = today.Year - 1;
        List<GoalHistoryMonth> months = Enumerable.Range(1, 12)
            .Select(m => new GoalHistoryMonth(1, Pc1, lastFullYear, m, new DateTimeOffset(lastFullYear, m, 28, 0, 0, 0, TimeSpan.Zero), GoalHistoryRules.MonthContent(entries, lastFullYear, m)))
            .ToList();
        GoalHistoryYear yearFile = GoalHistoryRules.RollUp(null, months, lastFullYear, Pc1, [], new DateTimeOffset(lastFullYear + 1, 2, 2, 0, 0, 0, TimeSpan.Zero))!;
        long yearJson = JsonSerializer.SerializeToUtf8Bytes(yearFile, SyncJson.Options).Length;
        long yearSealed = GoalHistoryCodec.SealedLength(yearFile);
        double historyMs = stopwatch.Elapsed.TotalMilliseconds;

        const long Guard = 16L * 1024 * 1024;
        const long Relay = 4L * 1024 * 1024;
        string line = $"entries {entries.Count}; all entries as rows: JSON {Mb(allJson):F2} MB, sealed {Mb(allSealed):F2} MB (GS1a objects: 12.65 / 1.86 MB); "
            + $"regular file (90 days, {windowed.GoalEntries!.Count} entries): JSON {Mb(windowJson):F2} MB, sealed {Mb(windowSealed):F3} MB; "
            + $"month file ({month.Entries.Count} entries): JSON {Mb(monthJson):F3} MB, sealed {Mb(monthSealed):F3} MB; "
            + $"year file ({yearFile.Entries.Count} entries): JSON {Mb(yearJson):F2} MB, sealed {Mb(yearSealed):F3} MB; "
            + $"guard 16 MB unpacked, relay 4 MiB sealed; build {fileMs:F0} ms, history {historyMs:F0} ms";
        Console.WriteLine("SIZE  gs1b/size: " + line);
        check("gs1b/size: every file far below the 16 MB guard (unpacked) and the relay's 4 MiB (sealed); " + line,
            windowJson < Guard / 8 && monthJson < Guard / 8 && yearJson < Guard / 2 && windowSealed < Relay / 8 && monthSealed < Relay / 8 && yearSealed < Relay / 2
            && windowed.GoalEntries.Count == 90 * 60 && month.Entries.Count == 31 * 60, line);
    }
}
