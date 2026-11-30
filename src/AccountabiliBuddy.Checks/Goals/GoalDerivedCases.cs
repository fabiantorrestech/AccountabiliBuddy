using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.Checks.Goals;

/// <summary>
/// GS1b (ADR 79 derived values, compact rows, month/year history files; C# Core) cases and parity fixtures, area "gs1b":
/// <list type="bullet">
/// <item>derived-id: GoalDerivedIds.For (goal, source, device, day) -> id.</item>
/// <item>rows: entries (GS1a object form) -> the goalEntries rows text (SyncGoalEntryListConverter) -> read back to the object form;
/// read-only cases (rows text -> the list read and written again, newer items kept).</item>
/// <item>counting: GoalCounting.Day over a goal, entries, steps, this device's id, synced sessions and calendar windows.</item>
/// <item>writer: GoalDerivedWriter.Changes (held entries, device, readings, covers, now) -> the changes.</item>
/// <item>merge: GoalSyncMerge.Merge cases on derived entries and entry tombstones (both ways, again).</item>
/// <item>window, month-write, to-read, roll-up, may-remove, roller, marked, converge (every order), stale.</item>
/// </list>
/// Times are UTC unless a case says otherwise; days are local (zone offset 0).
/// </summary>
internal static class GoalDerivedCases
{
    public static readonly DateTimeOffset Now = new(2026, 11, 12, 20, 0, 0, TimeSpan.Zero);
    public static readonly DateOnly Day = new(2026, 11, 10);
    public static readonly DateOnly Today = new(2026, 11, 12);
    public static readonly Guid Pc1 = Guid.Parse("11111111-0000-0000-0000-000000000001");
    public static readonly Guid Pc2 = Guid.Parse("22222222-0000-0000-0000-000000000002");
    public static readonly Guid Phone = Guid.Parse("33333333-0000-0000-0000-000000000003");
    public static readonly Guid PhoneB = Guid.Parse("44444444-0000-0000-0000-000000000004");
    public static readonly Guid Removed = Guid.Parse("55555555-0000-0000-0000-000000000005");
    public static readonly Guid Area = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid GSteps = Guid.Parse("99999999-0000-0000-0000-000000000011");
    public static readonly Guid GScreen = Guid.Parse("99999999-0000-0000-0000-000000000012");
    public static readonly Guid GTags = Guid.Parse("99999999-0000-0000-0000-000000000013");
    public static readonly Guid GCal = Guid.Parse("99999999-0000-0000-0000-000000000014");
    public static readonly Guid GBee = Guid.Parse("99999999-0000-0000-0000-000000000016");
    public static readonly Guid GHabit = Guid.Parse("99999999-0000-0000-0000-000000000017");
    public static readonly Guid GOld = Guid.Parse("99999999-0000-0000-0000-000000000018");
    public static readonly Guid Category = Guid.Parse("cccccccc-0000-0000-0000-000000000001");
    public static readonly Guid H1 = Guid.Parse("66666666-0000-0000-0000-000000000101");
    public static readonly Guid H2 = Guid.Parse("66666666-0000-0000-0000-000000000102");
    public static readonly Guid B1 = Guid.Parse("66666666-0000-0000-0000-000000000201");
    public static readonly Guid Old1 = Guid.Parse("66666666-0000-0000-0000-000000000301");
    public static readonly Guid Old2 = Guid.Parse("66666666-0000-0000-0000-000000000302");
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.Utc;

    public static DateTimeOffset T(double minutesAgo) => Now.AddMinutes(-minutesAgo);

    public static string J<T>(T value) => JsonSerializer.Serialize(value, SyncJson.Options);

    // ---------------------------------------------------------------- samples

    public static GoalEntry Derived(Guid goal, GoalEntrySource source, Guid device, double value, DateTimeOffset at, DateOnly? day = null) =>
        new(GoalDerivedIds.For(goal, source, device, day ?? Day), goal, day ?? Day, null, value, source, at, 0, null, device);

    public static GoalEntry Hand(Guid id, Guid goal, double value, DateTimeOffset at, DateOnly? day = null) =>
        new(id, goal, day ?? Day, null, value, GoalEntrySource.Hand, at);

    public static Goal GoalOf(Guid id, GoalKind kind, GoalTarget target, params GoalSourceRule[] sources) =>
        new(id, Area, "Goal", "flag", "#2E7D6B", kind, target, sources, new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero), 1,
            new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero));

    public static GoalSourceRule Rule(int n, GoalSourceType type) => new(Guid.Parse($"88888888-0000-0000-0000-{n:D12}"), type);

    public static Goal StepsGoal => GoalOf(GSteps, GoalKind.Amount, new GoalTarget(GoalPeriod.Day, 9000, GoalUnit.Steps), Rule(1, GoalSourceType.HealthSteps));

    public static Goal ScreenGoal(IReadOnlyList<Guid>? devices = null, bool all = false, Guid? createdOn = null, GoalDirection direction = GoalDirection.AtMost) =>
        GoalOf(GScreen, GoalKind.Time, new GoalTarget(GoalPeriod.Day, 60, GoalUnit.Minutes, direction),
            new GoalSourceRule(Guid.Parse("88888888-0000-0000-0000-000000000002"), GoalSourceType.ScreenTime, App: "youtube.com",
                ScreenDirection: direction, Devices: devices, AllDevices: all, CreatedOn: createdOn));

    public static Goal TagsGoal(GoalKind kind = GoalKind.Time, double? threshold = null) =>
        GoalOf(GTags, kind, kind == GoalKind.Habit ? new GoalTarget(GoalPeriod.Day, 1, GoalUnit.Count) : new GoalTarget(GoalPeriod.Day, 30, GoalUnit.Minutes),
            new GoalSourceRule(Guid.Parse("88888888-0000-0000-0000-000000000003"), GoalSourceType.FocusTag, Tag: "spanish", ThresholdMinutes: threshold),
            new GoalSourceRule(Guid.Parse("88888888-0000-0000-0000-000000000004"), GoalSourceType.FocusLabel, LabelId: TaskLabel.IdFor("Spanish")));

    public static Goal CalendarGoal => GoalOf(GCal, GoalKind.Time, new GoalTarget(GoalPeriod.Day, 60, GoalUnit.Minutes),
        new GoalSourceRule(Guid.Parse("88888888-0000-0000-0000-000000000005"), GoalSourceType.CalendarCategory, CalendarCategoryId: Category),
        new GoalSourceRule(Guid.Parse("88888888-0000-0000-0000-000000000006"), GoalSourceType.FocusLabel, LabelId: TaskLabel.IdFor("Spanish")));

    public static Goal BeeGoal => GoalOf(GBee, GoalKind.Amount, new GoalTarget(GoalPeriod.Day, 5, GoalUnit.Count),
        new GoalSourceRule(Guid.Parse("88888888-0000-0000-0000-000000000007"), GoalSourceType.Beeminder, BeeminderSlug: "pushups", BeeminderDirection: GoalBeeminderDirection.Read));

    public static SyncSession Session(int startHour, int startMinute, int minutes, string? label, string? tag, DateOnly? day = null)
    {
        DateTimeOffset start = new((day ?? Day).ToDateTime(new TimeOnly(startHour, startMinute)), TimeSpan.Zero);
        IReadOnlyList<SessionTask>? tasks = label is null && tag is null ? null
            : [new SessionTask(Guid.Parse("77777777-0000-0000-0000-000000000001"), "Read", null, [], label is null ? null : TaskLabel.IdFor(label), label,
                Labels: tag is null ? null : [tag])];
        return new SyncSession(start, start.AddMinutes(minutes), "Work", false, tasks ?? []);
    }

    public static IReadOnlyDictionary<Guid, IReadOnlyList<LocalWindow>> Calendar(params (int Hour, int Minute, int Minutes)[] windows) =>
        new Dictionary<Guid, IReadOnlyList<LocalWindow>>
        {
            [Category] = windows.Select(w => new LocalWindow(Day.ToDateTime(new TimeOnly(w.Hour, w.Minute)), Day.ToDateTime(new TimeOnly(w.Hour, w.Minute)).AddMinutes(w.Minutes))).ToList(),
        };

    // ---------------------------------------------------------------- counting

    public sealed record CountCase(
        string Name, Goal Goal, IReadOnlyList<GoalEntry> Entries, Func<GoalDayState, bool> Holds,
        SyncSteps? Steps = null, Guid? DeviceId = null, IReadOnlyList<IReadOnlyList<SyncSession>>? Devices = null,
        IReadOnlyDictionary<Guid, IReadOnlyList<LocalWindow>>? CalendarWindows = null, bool TagsAvailable = true, DateOnly? On = null);

    public static GoalSourceData DataOf(CountCase item)
    {
        List<GoalFocusSession> focus = (item.Devices ?? []).SelectMany(device => GoalFocusAttribution.FromSynced(device, Now, Zone)).ToList();
        return new GoalSourceData(focus, item.Entries, Zone, item.CalendarWindows, item.TagsAvailable, item.Steps, item.DeviceId);
    }

    public static GoalDayState Count(CountCase item) => GoalCounting.Day(item.Goal, DataOf(item), item.On ?? Day, Today);

    public static IEnumerable<CountCase> CountCases()
    {
        // Health Connect: the highest device value.
        yield return new("steps: two phones measured the same day, the highest counts (never the sum)", StepsGoal,
            [Derived(GSteps, GoalEntrySource.HealthConnect, Phone, 8000, T(600)), Derived(GSteps, GoalEntrySource.HealthConnect, PhoneB, 9500, T(700))],
            day => day.Value == 9500 && day.Hit && day.Status == GoalDayStatus.CountedTickedItself);
        yield return new("steps: an entry written before devices were recorded and a device's entry: the highest", StepsGoal,
            [new GoalEntry(Old1, GSteps, Day, null, 4000, GoalEntrySource.HealthConnect, T(900)), Derived(GSteps, GoalEntrySource.HealthConnect, Phone, 3000, T(600))],
            day => day.Value == 4000 && !day.Hit);
        yield return new("steps: the highest of the Health Connect entries and the synced count (synced 12000 over a measured 5000)", StepsGoal,
            [Derived(GSteps, GoalEntrySource.HealthConnect, Phone, 5000, T(600))],
            day => day.Value == 12000 && day.Hit,
            Steps: new SyncSteps(9000, T(30), [new SyncStepDay(Day, 12000)]));
        yield return new("steps: a second device's real 0 never hides the synced 12000", StepsGoal,
            [Derived(GSteps, GoalEntrySource.HealthConnect, Pc2, 0, T(60))],
            day => day.Value == 12000 && day.Hit,
            Steps: new SyncSteps(9000, T(30), [new SyncStepDay(Day, 12000)]));
        yield return new("steps: a measured value above the synced count wins (13000 over 12000)", StepsGoal,
            [Derived(GSteps, GoalEntrySource.HealthConnect, Phone, 13000, T(600))],
            day => day.Value == 13000,
            Steps: new SyncSteps(9000, T(30), [new SyncStepDay(Day, 12000)]));
        yield return new("steps: a day without an entry reads the phone's synced count", StepsGoal,
            [Derived(GSteps, GoalEntrySource.HealthConnect, Phone, 5000, T(600), Day.AddDays(-1))],
            day => day.Value == 12000 && day.Hit && day.Sources.SequenceEqual([GoalSourceType.HealthSteps]),
            Steps: new SyncSteps(9000, T(30), [new SyncStepDay(Day.AddDays(-1), 3000), new SyncStepDay(Day, 12000)]));
        yield return new("steps: a tombstoned entry doesn't hold the day; the synced count does", StepsGoal,
            [Derived(GSteps, GoalEntrySource.HealthConnect, Phone, 5000, T(600)) with { DeletedAt = T(500) }],
            day => day.Value == 12000,
            Steps: new SyncSteps(9000, T(30), [new SyncStepDay(Day, 12000)]));
        yield return new("steps: a hand value wins over a newer derived reading", StepsGoal,
            [Hand(H1, GSteps, 7000, T(900)), Derived(GSteps, GoalEntrySource.HealthConnect, Phone, 9500, T(10))],
            day => day.Value == 7000 && day.ByHand && !day.Hit);

        // Screen time: the sum over the rule's chosen devices.
        IReadOnlyList<GoalEntry> screen =
        [
            Derived(GScreen, GoalEntrySource.ScreenTime, Pc1, 30, T(600)), Derived(GScreen, GoalEntrySource.ScreenTime, Phone, 20, T(610)),
            Derived(GScreen, GoalEntrySource.ScreenTime, Pc2, 50, T(620)),
        ];
        yield return new("screen time: the chosen devices add up; another device's entry is kept but not counted", ScreenGoal([Pc1, Phone]), screen,
            day => day.Value == 50 && day.Hit && day.Status == GoalDayStatus.CountedTickedItself);
        yield return new("screen time: all devices add up", ScreenGoal(all: true), screen,
            day => day.Value == 100 && !day.Hit && day.Status == GoalDayStatus.NotCounted && day.Short == 40);
        yield return new("screen time: no list = only the device that made the rule", ScreenGoal(createdOn: Pc2), screen,
            day => day.Value == 50 && day.Hit);
        yield return new("screen time: a removed device still in the rule's list counts its past days", ScreenGoal([Pc1, Removed]),
            [Derived(GScreen, GoalEntrySource.ScreenTime, Pc1, 30, T(600)), Derived(GScreen, GoalEntrySource.ScreenTime, Removed, 45, T(9000))],
            day => day.Value == 75 && !day.Hit);
        yield return new("screen time: a real 0 is a value (an at-most day measured as 0 is hit)", ScreenGoal([Phone]),
            [Derived(GScreen, GoalEntrySource.ScreenTime, Phone, 0, T(600))],
            day => day.Value == 0 && day.Hit && day.Sources.SequenceEqual([GoalSourceType.ScreenTime]));
        yield return new("screen time: an entry written before devices were recorded counts (no counted device has a derived entry that day)", ScreenGoal([Phone]),
            [new GoalEntry(Old1, GScreen, Day, null, 25, GoalEntrySource.ScreenTime, T(900)), Derived(GScreen, GoalEntrySource.ScreenTime, Pc1, 30, T(600))],
            day => day.Value == 25);
        yield return new("screen time: an older app's no-device 40 and the phone's derived 40 for the same day: only the derived counts (40, not 80)", ScreenGoal(all: true),
            [new GoalEntry(Old1, GScreen, Day, null, 40, GoalEntrySource.ScreenTime, T(900)), Derived(GScreen, GoalEntrySource.ScreenTime, Phone, 40, T(60))],
            day => day.Value == 40 && day.Hit);

        // #tag extras (FocusLocal): the other PCs' add up, this device's own left out (it counts its own sessions itself).
        IReadOnlyList<IReadOnlyList<SyncSession>> labelOnly = [[Session(9, 0, 20, "Spanish", null)]];
        yield return new("tags: on a PC, the other PC's extra adds to the label focus; its own extra is left out", TagsGoal(),
            [Derived(GTags, GoalEntrySource.FocusLocal, Pc1, 15, T(600)), Derived(GTags, GoalEntrySource.FocusLocal, Pc2, 10, T(600))],
            day => day.Value == 30 && day.Minutes == 30 && day.Hit && day.Sources.Contains(GoalSourceType.FocusTag),
            DeviceId: Pc1, Devices: labelOnly);
        yield return new("tags: on the phone (no #tags of its own), every PC's extra adds up", TagsGoal(),
            [Derived(GTags, GoalEntrySource.FocusLocal, Pc1, 15, T(600)), Derived(GTags, GoalEntrySource.FocusLocal, Pc2, 10, T(600))],
            day => day.Value == 45 && day.Hit,
            DeviceId: Phone, Devices: labelOnly, TagsAvailable: false);
        yield return new("tags: a goal without a switched-on #tag rule ignores the extras",
            TagsGoal() with { Sources = [TagsGoal().Sources[1]] },
            [Derived(GTags, GoalEntrySource.FocusLocal, Pc2, 10, T(600))],
            day => day.Value == 20 && !day.Hit,
            DeviceId: Pc1, Devices: labelOnly);
        yield return new("tags: a habit ticks itself once focus + the other PCs' extras reach the threshold", TagsGoal(GoalKind.Habit, 25),
            [Derived(GTags, GoalEntrySource.FocusLocal, Pc2, 10, T(600))],
            day => day.Hit && day.Status == GoalDayStatus.CountedTickedItself && day.Minutes == 30,
            DeviceId: Pc1, Devices: labelOnly);
        yield return new("tags: a hand untick wins over focus + extras that reached the threshold", TagsGoal(GoalKind.Habit, 25),
            [Derived(GTags, GoalEntrySource.FocusLocal, Pc2, 10, T(600)), Hand(H1, GTags, 0, T(900))],
            day => !day.Hit && day.ByHand && day.Status == GoalDayStatus.Missed,
            DeviceId: Pc1, Devices: labelOnly);

        // Calendar: the PCs' values, the highest, beyond what this device's own calendar already added.
        IReadOnlyList<GoalEntry> calendarValues = [Derived(GCal, GoalEntrySource.Calendar, Pc1, 30, T(600)), Derived(GCal, GoalEntrySource.Calendar, Pc2, 45, T(600))];
        yield return new("calendar: on the phone, the highest PC value adds to the focus (never a sum)", CalendarGoal, calendarValues,
            day => day.Value == 65 && day.Hit && day.Sources.Contains(GoalSourceType.CalendarCategory),
            DeviceId: Phone, Devices: labelOnly, TagsAvailable: false);
        yield return new("calendar: on a PC with its own calendar, the others' highest beyond its own extra (own 20, PC2 45: +25)", CalendarGoal, calendarValues,
            day => day.Value == 65 && day.Minutes == 65,
            DeviceId: Pc1, Devices: labelOnly, CalendarWindows: Calendar((9, 0, 40)));
        yield return new("calendar: a PC whose own calendar adds more than the others' values adds nothing from them", CalendarGoal,
            [Derived(GCal, GoalEntrySource.Calendar, Pc2, 10, T(600))],
            day => day.Value == 40,
            DeviceId: Pc1, Devices: labelOnly, CalendarWindows: Calendar((9, 0, 40)));

        // Beeminder: one writer; legacy readings unchanged.
        yield return new("beeminder: the one entry counts (any PC's id under the same deterministic id)", BeeGoal,
            [new GoalEntry(B1, GBee, Day, null, 6, GoalEntrySource.Beeminder, T(600), 0, null, Pc1)],
            day => day.Value == 6 && day.Hit);
        yield return new("legacy: two readings without devices on a Time goal: the newest per source, as before", ScreenGoal(direction: GoalDirection.AtLeast),
            [new GoalEntry(Old1, GScreen, Day, null, 25, GoalEntrySource.ScreenTime, T(900)), new GoalEntry(Old2, GScreen, Day, null, 35, GoalEntrySource.ScreenTime, T(800))],
            day => day.Value == 35);
    }

    // ---------------------------------------------------------------- writer

    public sealed record WriterCase(
        string Name, IReadOnlyList<GoalEntry> Held, Guid Device, IReadOnlyList<GoalDerivedReading> Readings, IReadOnlyList<GoalDerivedCover> Covered,
        Func<IReadOnlyList<GoalEntry>, bool> Holds);

    public static IReadOnlyList<GoalEntry> Write(WriterCase item) => GoalDerivedWriter.Changes(item.Held, item.Device, item.Readings, item.Covered, Now);

    public static IEnumerable<WriterCase> WriterCases()
    {
        GoalEntry mine = Derived(GScreen, GoalEntrySource.ScreenTime, Phone, 30, T(600));
        GoalEntry theirs = Derived(GScreen, GoalEntrySource.ScreenTime, Pc1, 40, T(600));
        GoalEntry oldNoDevice = new(Old1, GScreen, Day, null, 25, GoalEntrySource.ScreenTime, T(900));
        GoalEntry hand = Hand(H1, GScreen, 10, T(900));
        var cover = new GoalDerivedCover(GScreen, GoalEntrySource.ScreenTime, Day.AddDays(-6), Day);

        yield return new("a new reading makes this device's entry under its deterministic id, marked with its id", [], Phone,
            [new GoalDerivedReading(GScreen, GoalEntrySource.ScreenTime, Day, 30)], [],
            changes => changes is [{ } made] && made.Id == GoalDerivedIds.For(GScreen, GoalEntrySource.ScreenTime, Phone, Day) && made.DeviceId == Phone
                && made.Value == 30 && made.EditedAt == Now && made.IsLive);
        yield return new("the same value again changes nothing", [mine], Phone,
            [new GoalDerivedReading(GScreen, GoalEntrySource.ScreenTime, Day, 30)], [cover], changes => changes.Count == 0);
        yield return new("a changed value updates the entry in place (same id, new edit time)", [mine], Phone,
            [new GoalDerivedReading(GScreen, GoalEntrySource.ScreenTime, Day, 38)], [cover],
            changes => changes is [{ } updated] && updated.Id == mine.Id && updated.Value == 38 && updated.EditedAt == Now);
        yield return new("a fast clock's earlier edit: the update is stamped one tick after it", [mine with { EditedAt = Now.AddMinutes(1) }], Phone,
            [new GoalDerivedReading(GScreen, GoalEntrySource.ScreenTime, Day, 38)], [],
            changes => changes is [{ } updated] && updated.EditedAt == Now.AddMinutes(1).AddTicks(1));
        yield return new("screen time measured as 0 writes a real 0", [], Phone,
            [new GoalDerivedReading(GScreen, GoalEntrySource.ScreenTime, Day, 0)], [],
            changes => changes is [{ Value: 0, IsLive: true }]);
        yield return new("a #tag extra of 0 with no earlier value writes nothing", [], Pc1,
            [new GoalDerivedReading(GTags, GoalEntrySource.FocusLocal, Day, 0)], [], changes => changes.Count == 0);
        yield return new("a #tag extra of 0 over an earlier value updates it to 0", [Derived(GTags, GoalEntrySource.FocusLocal, Pc1, 15, T(600))], Pc1,
            [new GoalDerivedReading(GTags, GoalEntrySource.FocusLocal, Day, 0)], [], changes => changes is [{ Value: 0, IsLive: true }]);
        yield return new("inside the cover, this device's own day the read no longer has becomes a tombstone; others' and hand entries untouched",
            [mine, theirs, oldNoDevice, hand], Phone, [], [cover],
            changes => changes is [{ } gone] && gone.Id == mine.Id && gone.DeletedAt == Now && gone.EditedAt == Now);
        yield return new("another device's entry in the cover is never touched (only the writer removes its own)", [theirs], Phone, [], [cover],
            changes => changes.Count == 0);
        yield return new("a day outside the cover is left alone", [mine], Phone, [],
            [cover with { From = Day.AddDays(1), To = Day.AddDays(3) }], changes => changes.Count == 0);
        yield return new("a reading for a day whose own entry is a tombstone brings it back", [mine with { DeletedAt = T(300), EditedAt = T(300) }], Phone,
            [new GoalDerivedReading(GScreen, GoalEntrySource.ScreenTime, Day, 12)], [],
            changes => changes is [{ } back] && back.IsLive && back.Value == 12 && back.EditedAt == Now);
        yield return new("a later reading of the same goal, source and day replaces an earlier one in the list", [], Phone,
            [new GoalDerivedReading(GScreen, GoalEntrySource.ScreenTime, Day, 10), new GoalDerivedReading(GScreen, GoalEntrySource.ScreenTime, Day, 11)], [],
            changes => changes is [{ Value: 11 }]);
        yield return new("a NaN or infinite reading is skipped: nothing written, the day's own entry kept (not removed by the cover)", [mine], Phone,
            [new GoalDerivedReading(GScreen, GoalEntrySource.ScreenTime, Day, double.NaN), new GoalDerivedReading(GScreen, GoalEntrySource.ScreenTime, Day.AddDays(-1), double.PositiveInfinity)],
            [cover], changes => changes.Count == 0);
        yield return new("a NaN reading after a finite one for the same day: the day is skipped (the last reading counts, and it can't be read)", [], Phone,
            [new GoalDerivedReading(GScreen, GoalEntrySource.ScreenTime, Day, 12), new GoalDerivedReading(GScreen, GoalEntrySource.ScreenTime, Day, double.NegativeInfinity),
             new GoalDerivedReading(GScreen, GoalEntrySource.ScreenTime, Day.AddDays(-1), 7)], [],
            changes => changes is [{ Value: 7 }]);
        yield return new("an entry under another device's id is never the writer's own, even marked with its id",
            [theirs with { DeviceId = Phone }], Phone, [], [cover], changes => changes.Count == 0);
    }

    // ---------------------------------------------------------------- rows

    public sealed record RowCase(string Name, IReadOnlyList<GoalEntry> Entries, Func<string, bool> Holds);

    public static string Rows(IReadOnlyList<GoalEntry> entries) => GoalHistoryRules.RowsText(entries);

    public static IReadOnlyList<GoalEntry> ReadRows(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        // As a sync or history file is opened: read, then cleaned (SyncFileCodec.Open / GoalHistoryCodec: an entry without id or goal id is left out).
        return GoalSyncClean.Entries(SyncGoalEntryListConverter.ReadList(document.RootElement, SyncJson.Options))!;
    }

    public static string ObjectForm(IReadOnlyList<GoalEntry> entries) =>
        GoalNewerJson.WriteList(entries, GoalNewerJson.NewerOf(entries), SyncJson.Options);

    public static IEnumerable<RowCase> RowCases()
    {
        DateTimeOffset precise = new DateTimeOffset(2026, 11, 10, 21, 5, 7, TimeSpan.Zero).AddTicks(1234567);
        yield return new("a hand entry: id, goal, day, value, edit time; hand source left out", [Hand(H1, GSteps, 30, precise)],
            text => text.Contains("\"i\":", StringComparison.Ordinal) && !text.Contains("\"s\":", StringComparison.Ordinal) && text.Contains("\"d\":20261110", StringComparison.Ordinal)
                && text.Contains("\"e\":" + precise.UtcTicks, StringComparison.Ordinal));
        yield return new("a derived value under its deterministic id: no id written", [Derived(GScreen, GoalEntrySource.ScreenTime, Phone, 38, precise)],
            text => !text.Contains("\"i\":", StringComparison.Ordinal) && text.Contains("\"s\":\"st\"", StringComparison.Ordinal) && text.Contains("\"w\":", StringComparison.Ordinal));
        yield return new("a device's entry under an older random id keeps its id",
            [new GoalEntry(Old1, GScreen, Day, null, 38, GoalEntrySource.ScreenTime, precise, 0, null, Phone)],
            text => text.Contains("\"i\":", StringComparison.Ordinal));
        yield return new("a Beeminder entry keeps its id (goal + slug + day, no device in it)",
            [new GoalEntry(B1, GBee, Day, null, 6, GoalEntrySource.Beeminder, precise, 0, null, Pc1)],
            text => text.Contains("\"i\":", StringComparison.Ordinal) && text.Contains("\"s\":\"bm\"", StringComparison.Ordinal));
        yield return new("time of day with tick precision, a position, a negative fractional value",
            [new GoalEntry(H2, GOld, Day, new TimeOnly(7, 30, 15).Add(TimeSpan.FromTicks(1234567)), -1.25, GoalEntrySource.Hand, precise, 2.5)],
            text => text.Contains("\"t\":", StringComparison.Ordinal) && text.Contains("\"p\":2.5", StringComparison.Ordinal) && text.Contains("\"v\":-1.25", StringComparison.Ordinal));
        yield return new("a tombstone: deletion time as ticks, and a real 0 value left out",
            [Derived(GScreen, GoalEntrySource.ScreenTime, Pc1, 0, precise) with { DeletedAt = precise.AddMinutes(5) }],
            text => text.Contains("\"x\":" + precise.AddMinutes(5).UtcTicks, StringComparison.Ordinal) && !text.Contains("\"v\":", StringComparison.Ordinal));
        yield return new("a phone's local offset is kept as minutes (UTC ticks + o)",
            [Derived(GSteps, GoalEntrySource.HealthConnect, Phone, 8000, precise.ToOffset(TimeSpan.FromHours(-5)))],
            text => text.Contains("\"o\":-300", StringComparison.Ordinal) && text.Contains("\"e\":" + precise.UtcTicks, StringComparison.Ordinal));
        yield return new("the #tag extra and calendar codes",
            [Derived(GTags, GoalEntrySource.FocusLocal, Pc1, 15, precise), Derived(GCal, GoalEntrySource.Calendar, Pc2, 45, precise)],
            text => text.Contains("\"s\":\"fl\"", StringComparison.Ordinal) && text.Contains("\"s\":\"ca\"", StringComparison.Ordinal));
        yield return new("edit and deletion times with different offsets: the object form (exact)",
            [Hand(H1, GSteps, 1, precise.ToOffset(TimeSpan.FromHours(2))) with { DeletedAt = precise.AddHours(1).ToOffset(TimeSpan.FromHours(-5)) }],
            text => text.Contains("\"goalId\":", StringComparison.Ordinal) && !text.Contains("\"g\":", StringComparison.Ordinal));
        yield return new("an entry with unknown fields: the object form, its fields kept",
            [Hand(H1, GSteps, 1, precise) with { Extra = new GoalUnknownFields { ["mood"] = JsonDocument.Parse("\"calm\"").RootElement.Clone() } }],
            text => text.Contains("\"goalId\":", StringComparison.Ordinal) && text.Contains("\"mood\":\"calm\"", StringComparison.Ordinal));
        yield return new("a negative zero value and position: written -0, read back as -0.0 (bit for bit); a positive zero left out",
            [Hand(H1, GOld, -0.0, precise) with { Position = -0.0 }, Hand(H2, GOld, 0.0, precise)],
            text => text.Contains("\"v\":-0,", StringComparison.Ordinal) && text.Contains("\"p\":-0}", StringComparison.Ordinal)
                && text.Split("},{")[1].Contains("\"v\"", StringComparison.Ordinal) == false);
        yield return new("several entries keep their order; values like 0.1 and 123456.789 read back exactly",
            [Hand(H2, GOld, 0.1, precise), Hand(H1, GOld, 123456.789, precise.AddTicks(1)), Derived(GSteps, GoalEntrySource.HealthConnect, PhoneB, 1e-7, precise)],
            text => text.IndexOf("\"v\":0.1", StringComparison.Ordinal) < text.IndexOf("\"v\":123456.789", StringComparison.Ordinal));
    }

    /// <summary>Rows text (as a newer or odd writer wrote it) -> the list read, then written again.</summary>
    public static IEnumerable<(string Name, string Json, Func<IReadOnlyList<GoalEntry>, string, bool> Holds)> ReadCases()
    {
        string goal = GoalEntryRows.GuidText(GSteps);
        string device = GoalEntryRows.GuidText(Phone);
        string id = GoalEntryRows.GuidText(H1);
        yield return ("an unknown source code: kept as written at its place, written back",
            $$"""[{"i":"{{id}}","g":"{{goal}}","d":20261110,"v":3,"s":"zz","e":638985000000000000},{"i":"{{GoalEntryRows.GuidText(H2)}}","g":"{{goal}}","d":20261110,"v":4,"e":638985000000000000}]""",
            (list, again) => list.Count == 1 && GoalNewerJson.NewerOf(list) is [{ Index: 0 }] && again.Contains("\"s\":\"zz\"", StringComparison.Ordinal)
                && again.IndexOf("\"zz\"", StringComparison.Ordinal) < again.IndexOf("\"v\":4", StringComparison.Ordinal));
        yield return ("an unknown row field: kept as written",
            $$"""[{"i":"{{id}}","g":"{{goal}}","d":20261110,"v":3,"e":638985000000000000,"q":1}]""",
            (list, again) => list.Count == 0 && GoalNewerJson.NewerOf(list).Count == 1 && again.Contains("\"q\":1", StringComparison.Ordinal));
        yield return ("damaged rows are left out: a day that doesn't exist, no edit time, no goal, a derived row without device or id, a bad id",
            $$"""[{"i":"{{id}}","g":"{{goal}}","d":20261332,"e":638985000000000000},{"i":"{{id}}","g":"{{goal}}","d":20261110},{"i":"{{id}}","d":20261110,"e":638985000000000000},{"g":"{{goal}}","d":20261110,"s":"st","e":638985000000000000},{"i":"abc","g":"{{goal}}","d":20261110,"e":638985000000000000},{"i":"{{id}}","g":"{{goal}}","d":20261110,"e":1.5}]""",
            (list, again) => list.Count == 0 && GoalNewerJson.NewerOf(list).Count == 0 && again == "[]");
        yield return ("the GS1a object form and rows in one list both read; written back as rows",
            $$"""[{"id":"{{H2}}","goalId":"{{GSteps}}","day":"2026-11-10","value":2,"source":"Hand","editedAt":"2026-11-10T21:00:00+00:00","position":0},{"g":"{{goal}}","d":20261110,"v":8000,"s":"hc","w":"{{device}}","e":638985000000000000}]""",
            (list, again) => list.Count == 2 && list[1].Id == GoalDerivedIds.For(GSteps, GoalEntrySource.HealthConnect, Phone, Day) && list[1].DeviceId == Phone
                && !again.Contains("goalId", StringComparison.Ordinal));
        yield return ("a newer object-form entry (unknown source) is kept as written",
            $$"""[{"id":"{{H2}}","goalId":"{{GSteps}}","day":"2026-11-10","value":2,"source":"Smartwatch","editedAt":"2026-11-10T21:00:00+00:00","position":0}]""",
            (list, again) => list.Count == 0 && GoalNewerJson.NewerOf(list).Count == 1 && again.Contains("Smartwatch", StringComparison.Ordinal));
        yield return ("a newer derived row without i (an unknown field): kept as written, written back",
            $$"""[{"g":"{{goal}}","d":20261110,"v":100,"s":"hc","w":"{{device}}","e":638985000000000000,"z":1}]""",
            (list, again) => list.Count == 0 && GoalNewerJson.NewerOf(list) is [{ } kept]
                && GoalRawItem.TryRead(kept.Json)?.Id == GoalDerivedIds.For(GSteps, GoalEntrySource.HealthConnect, Phone, Day) && again.Contains("\"z\":1", StringComparison.Ordinal));
        yield return ("not an array: none", "{\"g\":1}", (list, again) => list is null);
    }

    // ---------------------------------------------------------------- a newer app's derived row without "i"

    public sealed record NewerRowCase(string V1, string V2, DateTimeOffset Now, int Year, int Month, GoalSyncLists Lists);

    public static NewerRowCase NewerDerivedRowCase()
    {
        string g = GoalEntryRows.GuidText(GSteps), w = GoalEntryRows.GuidText(Phone);
        DateTimeOffset old = Now.AddDays(-200);
        string Row(double v, DateTimeOffset at) => "[{\"g\":\"" + g + "\",\"d\":20261110,\"v\":" + v + ",\"s\":\"hc\",\"w\":\"" + w + "\",\"e\":" + at.UtcTicks + ",\"z\":1}]";
        GoalSyncLists lists = GoalSyncCases.L([GoalSyncCases.Learning(T(900000))], [GoalSyncCases.Spanish(T(900000), Pc1) with { Id = GSteps }]);
        return new NewerRowCase(Row(100, old), Row(200, old.AddDays(1)), Now, old.UtcDateTime.Year, old.UtcDateTime.Month, lists);
    }

    // ---------------------------------------------------------------- merge (derived entries, entry tombstones)

    public static string P(params GoalEntry[] entries) => GoalSyncPartsJson.Text(GoalSyncCases.L([GoalSyncCases.Learning(T(9000))], [GoalSyncCases.Spanish(T(9000), Pc1) with { Id = GScreen }], entries));

    public static IEnumerable<GoalMergeCase> MergeCases()
    {
        GoalEntry mine = Derived(GScreen, GoalEntrySource.ScreenTime, Phone, 30, T(600));
        GoalEntry newer = mine with { Value = 41, EditedAt = T(100) };
        yield return new("gs1b: a derived value updated in place: the newer reading wins on both devices",
            P(mine), P(newer), Now, merged => merged.Entries is [{ Value: 41 }]);
        yield return new("gs1b: an echo of my own older value never replaces my newer one",
            P(newer), P(mine), Now, merged => merged.Entries is [{ Value: 41 }] && merged.Entries[0].EditedAt == T(100));
        GoalEntry pcValue = Derived(GScreen, GoalEntrySource.ScreenTime, Pc1, 20, T(50));
        yield return new("gs1b: another device's value has its own id: both kept, neither overwrites the other",
            P(mine), P(pcValue), Now, merged => merged.Entries.Count == 2 && merged.Entries.Any(entry => entry.DeviceId == Phone && entry.Value == 30)
                && merged.Entries.Any(entry => entry.DeviceId == Pc1 && entry.Value == 20));
        GoalEntry oldTombstone = mine with { EditedAt = T(60 * 24 * 200), DeletedAt = T(60 * 24 * 200) };
        GoalEntry staleLive = mine with { EditedAt = T(60 * 24 * 300) };
        yield return new("gs1b: an entry tombstone 200 days old is kept for good and still beats an older live copy (a stale file)",
            P(oldTombstone), P(staleLive), Now, merged => merged.Entries is [{ IsLive: false }]);
        GoalEntry handEntry = Hand(H1, GScreen, 5, T(700));
        yield return new("gs1b: a hand entry and derived values of the same day all stay (counting decides)",
            P(handEntry, mine), P(pcValue), Now, merged => merged.Entries.Count == 3);
        yield return new("gs1b: a derived value from a fast clock is clamped to now + 2 minutes",
            P(mine with { EditedAt = Now.AddHours(1) }), P(mine), Now, merged => merged.Entries is [{ } clamped] && clamped.EditedAt == Now.AddMinutes(2));
    }

    // ---------------------------------------------------------------- history

    public static GoalEntry At(Guid goal, GoalEntrySource source, Guid device, double value, DateTimeOffset at, DateOnly day) =>
        new(GoalDerivedIds.For(goal, source, device, day), goal, day, null, value, source, at, 0, null, device);

    public static GoalHistoryMonth Month(Guid device, int year, int month, DateTimeOffset writtenAt, params GoalEntry[] entries) =>
        new(GoalHistoryMonth.CurrentFormatVersion, device, year, month, writtenAt, entries.OrderBy(entry => entry.Id.ToString("D"), StringComparer.Ordinal).ToList());

    public static JsonNode? Node<T>(T value) => JsonSerializer.SerializeToNode(value, SyncJson.Options);

    // Fixture input only: NaN and infinities as the strings "NaN", "Infinity", "-Infinity" (no app file ever holds them).
    public static readonly JsonSerializerOptions NamedFloats = new(SyncJson.Options) { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

}
