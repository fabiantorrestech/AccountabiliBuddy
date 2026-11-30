using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using static AccountabiliBuddy.AppChecks.Goals.GoalsWorld;

namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>
/// R4 milestone review: parity coverage for the Kotlin mirror (android/checks). Records the cases of the fixtures `shape` (all five stored
/// lists, every optional field, tombstones; byte-identical round trip), `numbers`, `into-ab`, `sources`, `label-ids`,
/// `heatmap-grid`, `heatmap-step`, `heatmap-fit` and `strip-cell`, and checks the C# side of each (its own round trip).
/// </summary>
internal static class GoalParityChecks
{
    private static readonly DateTimeOffset Fraction = new DateTimeOffset(2026, 11, 11, 18, 0, 0, TimeSpan.FromHours(-5)).AddTicks(1234567);
    private static readonly DateTimeOffset India = new(2026, 10, 2, 9, 30, 15, TimeSpan.FromMinutes(330));
    private static readonly DateTimeOffset Utc = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Private text with every character System.Text.Json escapes (and a few it doesn't).</summary>
    public const string Awkward = "Why: <a href='x'>link</a> & \"quotes\" + `tick` \\ back · ünïcödé 😀 Ω\n\ttab\r\b\f\u0001\u007f end/";

    public static void Run(Action<string, bool, string?> check)
    {
        Shape(check);
        Numbers(check);
        IntoAccountabiliBuddy(check);
        Sources(check);
        LabelIds();
        Heatmap(check);
        StripCells();
    }

    private static string Text<T>(T value) => JsonSerializer.Serialize(value, SyncJson.Options);

    private static void RoundTrip<T>(Action<string, bool, string?> check, string name, IReadOnlyList<T> list)
    {
        string text = Text(list);
        string again = Text(JsonSerializer.Deserialize<List<T>>(text, SyncJson.Options));
        check($"parity/shape: {name} round-trips byte-identical on the PC", again == text, again);
        GoalFixtures.Add("shape", "Core goal records through SyncJson.Options (the five stored lists)", name,
            new JsonObject { ["json"] = text }, new JsonObject { ["json"] = text });
    }

    private static void Shape(Action<string, bool, string?> check)
    {
        var everyField = new GoalSourceRule(Id(700), GoalSourceType.FocusTag, LabelId: Id(701), Tag: "Verbs & <more>", CalendarCategoryId: Id(702),
            App: "Chrome · ünï", ScreenDirection: GoalDirection.AtMost, BeeminderSlug: "spanish-min", BeeminderDirection: GoalBeeminderDirection.Both,
            ThresholdMinutes: 12.5, Automatic: false);
        var target = new GoalTarget(GoalPeriod.Week, 150.5, GoalUnit.Minutes, GoalDirection.AtMost, 3000, D(12, 31), WeeklyDays: 3, MissesAllowed: 1,
            PendingChange: new GoalPendingChange(120, Fraction, MadeInProductaBuddy: true));
        var second = new GoalTarget(GoalPeriod.TwoWeeks, null, GoalUnit.Count, PendingChange: new GoalPendingChange(null, Utc));
        Goal full = new Goal(Id(710), Id(1), Awkward, "school", "#2E7D6B", GoalKind.Time, target, [everyField, new GoalSourceRule(Id(703), GoalSourceType.Hand)],
            India, 1.25, Fraction, BuiltIn: false, SecondTarget: second, Pauses: [new GoalPauseStretch(D(10, 5), D(10, 9)), new GoalPauseStretch(D(11, 10))],
            ShowOnToday: true, ExtraTiles: new GoalExtraTiles(true, false), Notes: Awkward, DeletedAt: Utc);
        Goal tombstone = new Goal(Id(711), Id(1), string.Empty, "flag", "#000000", GoalKind.Habit, new GoalTarget(GoalPeriod.Day, 1, GoalUnit.YesNo), [],
            Utc, 2, Utc, DeletedAt: Utc);
        Goal deep = new Goal(Goal.DeepWorkId, Id(1), "Deep work", "center_focus_strong", "#2A9D8F", GoalKind.Time,
            new GoalTarget(GoalPeriod.Day, 120, GoalUnit.Minutes), [GoalSources.DeepWorkRule], Now, 0, Now, BuiltIn: true, ShowOnToday: true);
        Goal amount = new Goal(Id(712), Id(2), "Weight", "monitor_weight", "#457B9D", GoalKind.Amount,
            new GoalTarget(GoalPeriod.Day, null, GoalUnit.Lb, GoalDirection.Reach, 175.5, D(3, 1, 2027)), [], Now, 3, Now, ExtraTiles: GoalExtraTiles.None);
        RoundTrip(check, "goals", [full, tombstone, deep, amount]);

        RoundTrip(check, "areas", [
            new GoalArea(Id(1), "Work & <life> · ü", "work", "#457B9D", 0, India),
            new GoalArea(Id(2), string.Empty, "folder", "#FFFFFF", 0.5, Fraction, DeletedAt: Utc),
        ]);

        RoundTrip(check, "entries", [
            new GoalEntry(Id(720), Id(710), D(11, 10), new TimeOnly(8, 15, 30, 500), 0.1, GoalEntrySource.Hand, Fraction, 1.5),
            new GoalEntry(Id(721), Id(710), D(11, 9), null, 1e-5, GoalEntrySource.HealthConnect, India),
            new GoalEntry(Id(722), Id(710), D(11, 8), new TimeOnly(23, 59, 59), 12345678.5, GoalEntrySource.ScreenTime, Utc, 2, DeletedAt: Utc),
            new GoalEntry(Id(723), Id(712), D(11, 7), null, 1e15, GoalEntrySource.Beeminder, Now),
            new GoalEntry(Id(724), Id(712), D(11, 6), null, 1e16, GoalEntrySource.Calendar, Now),
            new GoalEntry(Id(725), Id(712), D(11, 5), null, 123456789012345, GoalEntrySource.Hand, Now),
            new GoalEntry(Id(726), Id(712), D(11, 4), null, -2.5, GoalEntrySource.Hand, Now, -0.75),
            new GoalEntry(Id(727), Id(712), D(11, 3), null, 0, GoalEntrySource.Hand, Now),
        ]);

        RoundTrip(check, "reminders", [
            new GoalReminder(Id(730), Id(710), GoalReminderDays.Weekdays, new TimeOnly(7, 30), 0, Now, Weekdays: [GoalWeekday.Saturday, GoalWeekday.Sunday, GoalWeekday.Wednesday],
                Repeat: false, Reason: Awkward, SkipWhenDone: false, NudgeWhenBehind: true),
            new GoalReminder(Id(731), Id(710), GoalReminderDays.Date, new TimeOnly(21, 0, 5), 1.5, India, Date: D(12, 24), DeletedAt: Utc),
            new GoalReminder(Id(732), Id(712), GoalReminderDays.EveryDay, new TimeOnly(6, 0), 2, Fraction),
        ]);

        RoundTrip(check, "reviews", [
            new GoalReviewRecord(Id(740), D(11, 8), [new GoalReviewDecision(Id(710), GoalReviewChoice.Adjust), new GoalReviewDecision(Id(712), GoalReviewChoice.KeepGoing),
                new GoalReviewDecision(Goal.DeepWorkId, GoalReviewChoice.Pause)], 0, Fraction, SnoozedUntil: India, Notes: Awkward, DeletedAt: Utc),
            new GoalReviewRecord(Id(741), D(11, 1), [], 1, Now),
        ]);
    }

    private static void Numbers(Action<string, bool, string?> check)
    {
        double[] values = [0, 1, -1, 0.1, 0.5, 1.5, 12.5, 2.0 / 3, 95.1219512195122, 245.85365853658539, 1e-4, 1e-5, 1.5e-7, 123456789012345, 999999999999999,
            1e15, 1e16, 1.2345678901234568E+17, 12345678.5, -0.000012, 3000.000001, double.Epsilon, double.MaxValue];
        string text = Text(values);
        check("parity/numbers: the PC's doubles read back the same", JsonSerializer.Deserialize<double[]>(text, SyncJson.Options)!.SequenceEqual(values), text);
        GoalFixtures.Add("numbers", "System.Text.Json doubles (SyncJson.Options)", "doubles as the PC writes them", new JsonObject { ["json"] = text }, new JsonObject { ["json"] = text });
    }

    private static void IntoAccountabiliBuddy(Action<string, bool, string?> check)
    {
        TimeSpan delay = TimeSpan.FromMinutes(10);
        void Case(string name, GoalPendingChange pending, DateTimeOffset now)
        {
            GoalPendingChange result = GoalLowering.IntoAccountabiliBuddy(pending, now, delay);
            GoalFixtures.Add("into-ab", "AccountabiliBuddy.Core.Goals.GoalLowering.IntoAccountabiliBuddy", name,
                new JsonObject { ["pending"] = GoalFixtures.Json(pending), ["now"] = GoalFixtures.Json(now), ["delayMinutes"] = delay.TotalMinutes },
                new JsonObject { ["json"] = Text(result) });
        }

        DateTimeOffset at = At(Today, 14, 4);
        Case("PB-made, not restarted: waits the full delay from now", new GoalPendingChange(90, at, MadeInProductaBuddy: true), at.AddHours(5));
        Case("PB-made, its time later than now + delay: keeps its time", new GoalPendingChange(90, at.AddHours(6), MadeInProductaBuddy: true), at.AddHours(5));
        Case("PB-made Track time only (no amount)", new GoalPendingChange(null, at, MadeInProductaBuddy: true), at);
        Case("AB-made: unchanged, never earlier", new GoalPendingChange(90, at.AddMinutes(10)), at.AddMinutes(1));
        Case("PB-made, another offset than now's", new GoalPendingChange(60, India, MadeInProductaBuddy: true), Utc);
        check("parity/into-ab: a PB-made wait restarts the full delay", GoalLowering.IntoAccountabiliBuddy(new GoalPendingChange(90, at, true), at.AddHours(5), delay)
            is { MadeInProductaBuddy: false } restarted && restarted.AppliesAt == at.AddHours(5) + delay, null);
    }

    private static void Sources(Action<string, bool, string?> check)
    {
        var availability = new JsonObject();
        foreach (GoalSourceType type in Enum.GetValues<GoalSourceType>())
        {
            availability[type.ToString()] = GoalSources.AvailabilityOf(type).ToString();
        }

        GoalFixtures.Add("sources", "AccountabiliBuddy.Core.Goals.GoalSources.AvailabilityOf", "availability of every source type", new JsonObject(), availability);

        var sources = new List<GoalSourceRule> { new(Id(750), GoalSourceType.Hand), new(Id(751), GoalSourceType.FocusLabel, LabelId: Id(752)) };
        (string Name, Guid Id, bool BuiltIn)[] identities = [("a goal", Id(753), false), ("Deep work by its flag", Id(754), true), ("Deep work by its id (flag lost)", Goal.DeepWorkId, false)];
        foreach ((string identity, Guid id, bool builtIn) in identities)
        {
            foreach (GoalKind kind in Enum.GetValues<GoalKind>())
            {
                Goal goal = new Goal(id, Id(1), "Goal", "school", "#2E7D6B", kind, new GoalTarget(GoalPeriod.Day, 1, GoalUnit.Count), sources, Now, 0, Now, BuiltIn: builtIn);
                var allowed = new JsonObject();
                foreach (GoalSourceType type in Enum.GetValues<GoalSourceType>())
                {
                    allowed[type.ToString()] = GoalSources.AllowedFor(goal, type);
                }

                GoalFixtures.Add("sources", "AccountabiliBuddy.Core.Goals.GoalSources.AllowedFor / CountedFor + GoalLowering.CanPauseOrDelete", $"{identity}, {kind}",
                    new JsonObject { ["goal"] = GoalFixtures.Json(goal) },
                    new JsonObject
                    {
                        ["allowedFor"] = allowed,
                        ["canPauseOrDelete"] = GoalLowering.CanPauseOrDelete(goal),
                        ["countedFor"] = new JsonArray(GoalSources.CountedFor(goal).Select(rule => (JsonNode)rule.Id.ToString("D")).ToArray()),
                    });
            }
        }

        check("parity/sources: Deep work by id alone can't be paused", !GoalLowering.CanPauseOrDelete(new Goal(Goal.DeepWorkId, Id(1), "x", "x", "#000000", GoalKind.Time,
            new GoalTarget(GoalPeriod.Day, 1, GoalUnit.Minutes), [], Now, 0, Now)), null);
    }

    private static void LabelIds()
    {
        string[] names = ["Spanish", "  work  ", "WORK", "Straße", "İstanbul", "ıi", "ΣΊΣΥΦΟΣ", "ǅungla", "𐐀𐐁 Deseret", "😀 fun", "Ⅻ roman", "Ａｂｃ", "café", "ﬀ ligature", "K kelvin"];
        foreach (string name in names)
        {
            GoalFixtures.Add("label-ids", "AccountabiliBuddy.Core.Domain.TaskLabel.IdFor", name,
                new JsonObject { ["name"] = name }, new JsonObject { ["id"] = TaskLabel.IdFor(name).ToString("D"), ["lower"] = name.Trim().ToLowerInvariant() });
        }
    }

    private static JsonObject GridJson(GoalHeatmapGrid grid)
    {
        var json = (JsonObject)GoalFixtures.Json(grid)!;
        DateOnly[] probes = [grid.First, grid.RangeStart, grid.End, grid.End.AddDays(1), grid.RangeStart.AddDays(-1), grid.First.AddDays(-8), grid.RangeStart.AddDays(40)];
        json["probes"] = new JsonArray(probes.Select(day => (JsonNode)new JsonObject
        {
            ["day"] = GoalFixtures.Json(day), ["row"] = grid.RowOf(day), ["column"] = grid.ColumnOf(day), ["shows"] = grid.Shows(day),
        }).ToArray());
        json["dayAt"] = new JsonArray(GoalFixtures.Json(grid.DayAt(0, 0)), GoalFixtures.Json(grid.DayAt(6, grid.Columns - 1)), GoalFixtures.Json(grid.DayAt(3, 2)));
        return json;
    }

    private static void Heatmap(Action<string, bool, string?> check)
    {
        DateOnly[] ends = [D(11, 12), D(11, 1), D(3, 31), D(2, 29, 2024), D(1, 1), D(12, 31), D(8, 31)];
        foreach (GoalHeatmapRange range in Enum.GetValues<GoalHeatmapRange>())
        {
            foreach (GoalWeekStart start in Enum.GetValues<GoalWeekStart>())
            {
                foreach (DateOnly end in ends)
                {
                    GoalHeatmapGrid grid = GoalHeatmapGrid.For(range, end, start);
                    GoalFixtures.Add("heatmap-grid", "AccountabiliBuddy.Core.Goals.GoalHeatmapGrid (For, RowOf, ColumnOf, DayAt, Shows, CropOldest)", $"{range} {start} ending {end:yyyy-MM-dd}",
                        new JsonObject { ["range"] = range.ToString(), ["weekStart"] = start.ToString(), ["end"] = GoalFixtures.Json(end) },
                        new JsonObject
                        {
                            ["grid"] = GridJson(grid),
                            ["rangeStartOf"] = GoalFixtures.Json(GoalHeatmapGrid.RangeStartOf(range, end)),
                            ["monthsOf"] = GoalHeatmapGrid.MonthsOf(range),
                            ["crop3"] = GridJson(grid.CropOldest(3)),
                            ["crop500"] = GridJson(grid.CropOldest(500)),
                            ["cropNegative"] = GridJson(grid.CropOldest(-2)),
                        });
                }
            }

            foreach (DateOnly end in ends)
            {
                foreach (int direction in new[] { -1, 1 })
                {
                    DateOnly today = D(11, 12);
                    GoalFixtures.Add("heatmap-step", "AccountabiliBuddy.Core.Goals.GoalHeatmapGrid.Step", $"{range} from {end:yyyy-MM-dd} {(direction < 0 ? "‹" : "›")}",
                        new JsonObject { ["range"] = range.ToString(), ["end"] = GoalFixtures.Json(end), ["direction"] = direction, ["today"] = GoalFixtures.Json(today) },
                        new JsonObject { ["day"] = GoalFixtures.Json(GoalHeatmapGrid.Step(range, end, direction, today)) });
                }
            }
        }

        int[] widths = [-1, 0, 1, 2, 4, 5, 8, 13, 14, 18, 20, 22, 23, 24, 27, 31, 48, 49, 53, 54, 60];
        foreach (GoalHeatmapRange wanted in Enum.GetValues<GoalHeatmapRange>())
        {
            foreach (GoalWeekStart start in Enum.GetValues<GoalWeekStart>())
            {
                var results = new JsonArray();
                foreach (int width in widths)
                {
                    GoalHeatmapFitResult fit = GoalHeatmapFit.Fit(wanted, D(11, 12), start, width);
                    results.Add(new JsonObject
                    {
                        ["columnsThatFit"] = width, ["range"] = fit.Range.ToString(), ["croppedColumns"] = fit.CroppedColumns, ["steppedDown"] = fit.SteppedDown,
                        ["grid"] = GridJson(fit.Grid),
                    });
                }

                GoalFixtures.Add("heatmap-fit", "AccountabiliBuddy.Core.Goals.GoalHeatmapFit.Fit (crop + step down)", $"{wanted} {start} ending 2026-11-12",
                    new JsonObject { ["range"] = wanted.ToString(), ["weekStart"] = start.ToString(), ["end"] = GoalFixtures.Json(D(11, 12)), ["widths"] = new JsonArray(widths.Select(w => (JsonNode)w).ToArray()) },
                    results);
            }
        }

        check("parity/heatmap: a fit never shows fewer than one week", GoalHeatmapFit.Fit(GoalHeatmapRange.OneMonth, D(11, 12), GoalWeekStart.Sunday, -1).Grid.Columns == 1, null);
    }

    private static void StripCells()
    {
        Goal habit = G(GoalKind.Habit, new GoalTarget(GoalPeriod.Day, 1, GoalUnit.YesNo), [Rule(GoalSourceType.FocusLabel, label: "Spanish", threshold: 15), Rule(GoalSourceType.FocusAll, threshold: 40)], D(10, 1), id: 760);
        Goal timeDaily = G(GoalKind.Time, new GoalTarget(GoalPeriod.Day, 60, GoalUnit.Minutes), [Rule(GoalSourceType.FocusAll)], D(10, 1), id: 761);
        Goal atMost = G(GoalKind.Time, new GoalTarget(GoalPeriod.Day, 60, GoalUnit.Minutes, GoalDirection.AtMost), [Rule(GoalSourceType.ScreenTime)], D(10, 1), id: 762);
        Goal weekly = G(GoalKind.Time, new GoalTarget(GoalPeriod.Week, 300, GoalUnit.Minutes), [Rule(GoalSourceType.FocusAll)], D(10, 1), id: 763);
        Goal noThreshold = G(GoalKind.Habit, new GoalTarget(GoalPeriod.Day, 1, GoalUnit.YesNo), [Rule(GoalSourceType.Hand)], D(10, 1), id: 764);
        foreach (Goal goal in new[] { habit, timeDaily, atMost, weekly, noThreshold })
        {
            var states = new JsonArray();
            var cells = new JsonArray();
            foreach (GoalDayStatus status in Enum.GetValues<GoalDayStatus>())
            {
                foreach (bool hit in new[] { false, true })
                {
                    foreach (DateOnly day in new[] { D(11, 10), Today })
                    {
                        foreach ((double value, double minutes) in new[] { (30.0, 8.0), (90.0, 120.0), (0.0, 0.0) })
                        {
                            var state = new GoalDayState(day, value, minutes, value > 0, hit, status, 0, [], false, false);
                            states.Add(new JsonObject
                            {
                                ["day"] = GoalFixtures.Json(day), ["value"] = value, ["minutes"] = minutes, ["hasValue"] = value > 0, ["hit"] = hit, ["status"] = status.ToString(),
                            });
                            cells.Add(GoalFixtures.Json(GoalStrip14.CellOf(goal, state, Today)));
                        }
                    }
                }
            }

            GoalFixtures.Add("strip-cell", "AccountabiliBuddy.Core.Goals.GoalStrip14.CellOf", $"goal {goal.Id.ToString("D")[^3..]} ({goal.Kind}, {goal.Target.Period}, {goal.Target.Direction})",
                new JsonObject { ["goal"] = GoalFixtures.Json(goal), ["today"] = GoalFixtures.Json(Today), ["states"] = states }, cells);
        }
    }
}
