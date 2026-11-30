using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using static AccountabiliBuddy.Checks.Goals.GoalDerivedCases;

namespace AccountabiliBuddy.Checks.Goals;

/// <summary>
/// GS1b history cases and fixtures (area "gs1b"): the 90-day window, month of an entry, month writes, what to read, the roller, the roll-up,
/// month removal, the merged-years marker, and the convergence of regular + month + year files in every order.
/// </summary>
internal static class GoalHistoryCases
{
    public static readonly DateTimeOffset MidNov = new(2026, 11, 12, 20, 0, 0, TimeSpan.Zero);

    // ---------------------------------------------------------------- window

    public static (string Name, IReadOnlyList<GoalEntry> Entries, DateTimeOffset Now, IReadOnlyList<Guid> Kept) WindowCase()
    {
        GoalEntry recent = Hand(GoalDerivedCases.H1, GSteps, 1, MidNov.AddDays(-89));
        GoalEntry old = Hand(H2, GSteps, 2, MidNov.AddDays(-91));
        GoalEntry edge = Hand(Old1, GSteps, 3, MidNov.AddDays(-90));
        GoalEntry oldButDeleted = Hand(Old2, GSteps, 4, MidNov.AddDays(-120)) with { DeletedAt = MidNov.AddDays(-10) };
        string rawOld = $$"""{"id":"{{GoalDerivedCases.B1}}","goalId":"{{GSteps}}","day":"2026-01-10","value":2,"source":"Smartwatch","editedAt":"2026-01-10T21:00:00+00:00","position":0}""";
        string rawNew = $$"""{"id":"66666666-0000-0000-0000-000000000202","goalId":"{{GSteps}}","day":"2026-11-10","value":2,"source":"Smartwatch","editedAt":"2026-11-10T21:00:00+00:00","position":0}""";
        string json = Rows([recent, old]).TrimEnd(']') + "," + rawOld + "," + Rows([edge, oldButDeleted]).TrimStart('[').TrimEnd(']') + "," + rawNew + "]";
        IReadOnlyList<GoalEntry> entries = ReadRows(json);
        return ("the last 90 days by stamp (a recent deletion of an old entry counts); a newer item by its own stamp", entries, MidNov,
            [GoalDerivedCases.H1, Old1, Old2]);
    }

    // ---------------------------------------------------------------- month writes

    public sealed record MonthCase(string Name, GoalHistoryMonth? Last, IReadOnlyList<GoalEntry> Held, int Year, int Month, DateTimeOffset Now, Func<GoalHistoryMonth?, bool> Holds);

    public static IEnumerable<MonthCase> MonthCases()
    {
        GoalEntry nov1 = At(GScreen, GoalEntrySource.ScreenTime, Phone, 30, new DateTimeOffset(2026, 11, 5, 21, 0, 0, TimeSpan.Zero), new DateOnly(2026, 11, 5));
        GoalEntry nov2 = Hand(GoalDerivedCases.H1, GSteps, 3, new DateTimeOffset(2026, 11, 6, 9, 0, 0, TimeSpan.FromHours(-5)));
        GoalEntry octLate = Hand(H2, GSteps, 4, new DateTimeOffset(2026, 10, 31, 23, 59, 59, TimeSpan.Zero).AddTicks(9999999));
        GoalEntry octDeletedNov = Hand(Old1, GSteps, 5, new DateTimeOffset(2026, 10, 20, 9, 0, 0, TimeSpan.Zero)) with { DeletedAt = new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.Zero) };
        GoalEntry octOffset = Hand(Old2, GSteps, 6, new DateTimeOffset(2026, 10, 31, 20, 30, 0, TimeSpan.FromHours(-5)));
        GoalEntry[] held = [nov1, nov2, octLate, octDeletedNov, octOffset];

        yield return new("no file yet: the month's entries by UTC stamp (a deletion in it, a -05:00 evening that is UTC November), by id; another month's left out",
            null, held, 2026, 11, MidNov,
            file => file is { WrittenAt: var at, DeviceId: var device } && at == MidNov && device == Phone
                && file.Entries.Select(entry => entry.Id).SequenceEqual(new[] { nov1.Id, octDeletedNov.Id, octOffset.Id, nov2.Id }.OrderBy(id => id.ToString("D"), StringComparer.Ordinal)));
        yield return new("no file and nothing in the month: nothing to write", null, [octLate], 2026, 11, MidNov, file => file is null);
        GoalHistoryMonth written = Month(Phone, 2026, 11, MidNov.AddHours(-3), nov1);
        yield return new("changed, but written 3 hours ago: waits (at most once a day)", written, held, 2026, 11, MidNov, file => file is null);
        GoalHistoryMonth yesterday = written with { WrittenAt = MidNov.AddHours(-25) };
        yield return new("changed and written 25 hours ago: rewritten", yesterday, held, 2026, 11, MidNov, file => file is { Entries.Count: 4 } && file.WrittenAt == MidNov);
        GoalHistoryMonth same = Month(Phone, 2026, 11, MidNov.AddHours(-25), nov1, nov2, octDeletedNov, octOffset);
        yield return new("unchanged: nothing to write", same, held, 2026, 11, MidNov, file => file is null);
        DateTimeOffset justAfter = new(2026, 11, 1, 0, 30, 0, TimeSpan.Zero);
        GoalHistoryMonth octWritten = Month(Phone, 2026, 10, new DateTimeOffset(2026, 10, 31, 23, 0, 0, TimeSpan.Zero));
        yield return new("the month before, last written before it ended: one closing write even within the day", octWritten, held, 2026, 10, justAfter,
            file => file is { Entries: [{ } only] } && only.Id == octLate.Id && file.WrittenAt == justAfter);
        GoalHistoryMonth octClosed = octWritten with { WrittenAt = justAfter, Entries = [octLate] };
        yield return new("the month before, closed: a late received entry is written again at most daily", octClosed,
            [.. held, Hand(GoalDerivedCases.B1, GSteps, 9, new DateTimeOffset(2026, 10, 31, 22, 0, 0, TimeSpan.Zero))], 2026, 10, justAfter.AddHours(2), file => file is null);
        yield return new("two months back with nothing held in it: nothing to write", null, held, 2026, 9, MidNov, file => file is null);
        DateTimeOffset dec15 = new(2026, 12, 15, 8, 0, 0, TimeSpan.Zero);
        GoalEntry decEarly = At(GSteps, GoalEntrySource.HealthConnect, Phone, 5000, dec15.AddHours(-1), new DateOnly(2026, 12, 14));
        GoalEntry decLate = At(GSteps, GoalEntrySource.HealthConnect, Phone, 7000, dec15.AddHours(12), new DateOnly(2026, 12, 15));
        GoalHistoryMonth decWritten = Month(Phone, 2026, 12, dec15, decEarly);
        DateTimeOffset feb2 = new(2027, 2, 2, 8, 0, 0, TimeSpan.Zero);
        yield return new("offline across the month's end: back on 2 February, December (closed) is written with the 15 December entry", decWritten, [decEarly, decLate], 2026, 12, feb2,
            file => file is { Entries.Count: 2 } && file.WrittenAt == feb2 && file.Entries.Any(entry => entry.Id == decLate.Id));
        yield return new("a closed month rewritten: still at most once a day", decWritten with { WrittenAt = feb2 }, [decEarly, decLate], 2026, 12, feb2.AddHours(4), file => file is null);
        GoalEntry june = At(GSteps, GoalEntrySource.HealthConnect, Phone, 1, new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero), new DateOnly(2026, 6, 1));
        yield return new("the first run with older history: a June entry's month is written in November", null, [june, nov1], 2026, 6, MidNov,
            file => file is { Entries: [{ } only], Month: 6 } && only.Id == june.Id);
        yield return new("a fast clock's earlier write: the new version one tick after it", yesterday with { WrittenAt = MidNov.AddDays(2) }, held, 2026, 11, MidNov.AddDays(3).AddHours(1),
            file => file is not null && file.WrittenAt == MidNov.AddDays(3).AddHours(1));
    }

    // ---------------------------------------------------------------- what to read

    public sealed record ReadCase(string Name, IReadOnlyList<GoalHistoryListing> Listing, IReadOnlyDictionary<GoalHistoryFileKey, DateTimeOffset> LastRead,
        IReadOnlyDictionary<Guid, DateTimeOffset> LastMerge, Guid Self, bool NewToGroup, IReadOnlyList<GoalHistoryFileKey> Expected, IReadOnlySet<Guid>? Removed = null)
    {
        public IReadOnlySet<Guid> RemovedSet => Removed ?? new HashSet<Guid>();
    }

    public static IEnumerable<ReadCase> ReadCases()
    {
        GoalHistoryFileKey year = GoalHistoryFileKey.ForYear(2025, Pc1);
        GoalHistoryFileKey pcOct = GoalHistoryFileKey.ForMonth(Pc1, 2026, 10);
        GoalHistoryFileKey phoneOct = GoalHistoryFileKey.ForMonth(Phone, 2026, 10);
        GoalHistoryFileKey phoneNov = GoalHistoryFileKey.ForMonth(Phone, 2026, 11);
        GoalHistoryFileKey pc2Nov = GoalHistoryFileKey.ForMonth(Pc2, 2026, 11);
        DateTimeOffset v1 = MidNov.AddDays(-5);
        List<GoalHistoryListing> listing = [new(pc2Nov, v1), new(phoneNov, v1), new(pcOct, v1), new(year, v1), new(phoneOct, v1)];
        Dictionary<GoalHistoryFileKey, DateTimeOffset> allRead = listing.ToDictionary(file => file.Key, file => file.ModifiedAt);
        var recent = new Dictionary<Guid, DateTimeOffset> { [Phone] = MidNov.AddDays(-1), [Pc2] = MidNov.AddDays(-2) };

        yield return new("new to the group: every file, its own too, years first", listing, new Dictionary<GoalHistoryFileKey, DateTimeOffset>(), recent, Pc1, true,
            [year, pcOct, phoneOct, pc2Nov, phoneNov]);
        yield return new("everything read at these versions, every device merged lately: nothing", listing, allRead, recent, Pc1, false, []);
        List<GoalHistoryListing> changed = listing.Select(file => file.Key == phoneNov ? file with { ModifiedAt = MidNov } : file).ToList();
        yield return new("one file changed since it was read: only it", changed, allRead, recent, Pc1, false, [phoneNov]);
        yield return new("a device last merged 100 days ago: all its month files and every year file", listing, allRead,
            new Dictionary<Guid, DateTimeOffset> { [Phone] = MidNov.AddDays(-1), [Pc2] = MidNov.AddDays(-100) }, Pc1, false, [year, pc2Nov]);
        yield return new("a device never merged here: the same as one merged long ago", listing, allRead,
            new Dictionary<Guid, DateTimeOffset> { [Phone] = MidNov.AddDays(-1) }, Pc1, false, [year, pc2Nov]);
        List<GoalHistoryListing> ownChanged = listing.Select(file => file.Key == pcOct ? file with { ModifiedAt = MidNov } : file).ToList();
        yield return new("its own month file changed: not read (it wrote it)", ownChanged, allRead, recent, Pc1, false, []);
        yield return new("a file never read: read", listing.Append(new GoalHistoryListing(GoalHistoryFileKey.ForMonth(Phone, 2026, 9), v1)).ToList(), allRead, recent, Pc1, false,
            [GoalHistoryFileKey.ForMonth(Phone, 2026, 9)]);
        IReadOnlyDictionary<Guid, DateTimeOffset> forgotten = GoalHistoryRules.ForgetRemoved(
            new Dictionary<Guid, DateTimeOffset> { [Phone] = MidNov.AddDays(-1), [Pc2] = MidNov.AddDays(-100) }, [Pc2]);
        yield return new("a removed device (forgotten from lastMergeFrom): never stale, so neither its files nor the year files are read again", listing, allRead,
            forgotten, Pc1, false, [], new HashSet<Guid> { Pc2 });
        List<GoalHistoryListing> removedChanged = listing.Select(file => file.Key == pc2Nov ? file with { ModifiedAt = MidNov } : file).ToList();
        yield return new("a removed device's file that changed: read (only then)", removedChanged, allRead, forgotten, Pc1, false, [pc2Nov], new HashSet<Guid> { Pc2 });
        GoalHistoryFileKey year2 = GoalHistoryFileKey.ForYear(2025, Pc2);
        yield return new("a second PC's year file of the same year is another file: read when new, after the first by rolling PC id",
            listing.Append(new GoalHistoryListing(year2, v1)).ToList(), allRead, recent, Pc1, false, [year2]);
    }

    // ---------------------------------------------------------------- roll-up, removal, marker

    public static readonly DateTimeOffset Feb = new(2027, 2, 3, 9, 0, 0, TimeSpan.Zero);

    public static GoalEntry Y(Guid goal, Guid device, double value, int month, int dayOfMonth) =>
        At(goal, GoalEntrySource.ScreenTime, device, value, new DateTimeOffset(2026, month, dayOfMonth, 21, 0, 0, TimeSpan.Zero), new DateOnly(2026, month, dayOfMonth));

    public sealed record RollCase(string Name, GoalHistoryYear? Existing, IReadOnlyList<GoalHistoryMonth> Months, DateTimeOffset Now, Func<GoalHistoryYear?, bool> Holds,
        IReadOnlyList<GoalHistoryListing>? Listing = null)
    {
        public IReadOnlyList<GoalHistoryListing> ListingOrNone => Listing ?? [];
    }

    public static IEnumerable<RollCase> RollCases()
    {
        GoalHistoryMonth pcMar = Month(Pc1, 2026, 3, new DateTimeOffset(2026, 4, 1, 1, 0, 0, TimeSpan.Zero), Y(GScreen, Pc1, 10, 3, 5), Y(GScreen, Pc1, 11, 3, 6));
        GoalHistoryMonth phoneMar = Month(Phone, 2026, 3, new DateTimeOffset(2026, 4, 1, 2, 0, 0, TimeSpan.Zero), Y(GScreen, Phone, 20, 3, 5), Y(GScreen, Pc1, 10, 3, 5));
        GoalHistoryMonth pc2Dec = Month(Pc2, 2026, 12, new DateTimeOffset(2027, 1, 2, 2, 0, 0, TimeSpan.Zero), Y(GScreen, Pc2, 30, 12, 30));
        GoalHistoryMonth otherYear = Month(Pc2, 2027, 1, new DateTimeOffset(2027, 1, 20, 2, 0, 0, TimeSpan.Zero), At(GScreen, GoalEntrySource.ScreenTime, Pc2, 1,
            new DateTimeOffset(2027, 1, 10, 21, 0, 0, TimeSpan.Zero), new DateOnly(2027, 1, 10)));

        yield return new("not due before 1 February of the next year (January may still write December)", null, [pcMar], new DateTimeOffset(2027, 1, 31, 23, 0, 0, TimeSpan.Zero),
            year => year is null);
        GoalHistoryYear first = GoalHistoryRules.RollUp(null, [pcMar, phoneMar, pc2Dec, otherYear], 2026, Pc1, [], Feb)!;
        yield return new("due: every device's month files of the year, entries once by id, the months listed; another year's left out", null, [pcMar, phoneMar, pc2Dec, otherYear], Feb,
            year => year is { Year: 2026, Entries.Count: 4, Months.Count: 3 } && year.RolledBy == Pc1 && year.RolledAt == Feb);
        yield return new("nothing new since the last roll-up: nothing to write", first, [pcMar, phoneMar, pc2Dec], Feb.AddDays(1), year => year is null);
        GoalEntry changed = Y(GScreen, Pc1, 12, 3, 6) with { EditedAt = new DateTimeOffset(2026, 3, 30, 21, 0, 0, TimeSpan.Zero) };
        GoalHistoryMonth pcMarAgain = Month(Pc1, 2026, 3, new DateTimeOffset(2026, 4, 2, 1, 0, 0, TimeSpan.Zero), Y(GScreen, Pc1, 10, 3, 5), changed);
        GoalHistoryYear trimmed = first with { Months = first.Months.Where(piece => piece.DeviceId != Pc2).ToList() };
        yield return new("a later roll-up only adds: a newer month version and a removed month file's entries stay, the newer entry version wins, later time",
            first with { Entries = [.. first.Entries, Y(GOld, Removed, 7, 6, 1)] }, [pcMarAgain], Feb.AddDays(1),
            year => year is not null && year.Entries.Count == 5 && year.Entries.Single(entry => entry.Id == changed.Id).Value == 12
                && year.Entries.Any(entry => entry.DeviceId == Removed) && year.Months.Single(piece => piece.DeviceId == Pc1).WrittenAt == pcMarAgain.WrittenAt
                && year.Months.Count == 3 && year.RolledAt == Feb.AddDays(1));
        yield return new("a fast clock's earlier roll-up: the new version one tick after it", first with { RolledAt = Feb.AddDays(5) }, [pcMarAgain], Feb.AddDays(1),
            year => year is not null && year.RolledAt == Feb.AddDays(5).AddTicks(1));
        _ = trimmed;
        yield return new("no year file read, but one of that year is listed (another PC rolled it): nothing (read it first; a roll-up only adds)", null, [pcMar, phoneMar], Feb,
            year => year is null, [new GoalHistoryListing(GoalHistoryFileKey.ForYear(2026, Pc2), Feb.AddDays(-1))]);
        yield return new("only another year's file listed: rolls", null, [pcMar, phoneMar], Feb,
            year => year is { Entries.Count: 3 }, [new GoalHistoryListing(GoalHistoryFileKey.ForYear(2025, Pc2), Feb.AddDays(-1))]);
        GoalHistoryYear byPc2 = first with { RolledBy = Pc2 };
        yield return new("on top of another PC's year file: this PC's own file (its key), every entry of it kept", byPc2, [pcMarAgain], Feb.AddDays(1),
            year => year is not null && year.RolledBy == Pc1 && year.Key == GoalHistoryFileKey.ForYear(2026, Pc1) && year.Key != byPc2.Key
                && byPc2.Entries.All(old => year.Entries.Any(entry => entry.Id == old.Id)),
            [new GoalHistoryListing(byPc2.Key, byPc2.RolledAt)]);
    }

    public sealed record RemoveCase(string Name, GoalHistoryFileKey Key, DateTimeOffset WrittenAt, GoalHistoryYear? Year, IReadOnlyList<GoalHistoryDevice> Devices, DateTimeOffset Now, bool Expected);

    public static IEnumerable<RemoveCase> RemoveCases()
    {
        GoalHistoryMonth pcMar = Month(Pc1, 2026, 3, new DateTimeOffset(2026, 4, 1, 1, 0, 0, TimeSpan.Zero), Y(GScreen, Pc1, 10, 3, 5));
        GoalHistoryYear year = GoalHistoryRules.RollUp(null, [pcMar], 2026, Pc1, [], Feb)!;
        SyncGoalYearMerged merged = new(2026, Pc1, Feb);
        GoalHistoryDevice pc = new(Pc1, true, [merged]);
        GoalHistoryDevice phone = new(Phone, false, [new SyncGoalYearMerged(2025, Pc1, Feb.AddYears(-1)), merged]);
        DateTimeOffset later = Feb.AddDays(3);
        yield return new("held in the year file and every active device merged that version: may go", pcMar.Key, pcMar.WrittenAt, year, [pc, phone], later, true);
        yield return new("one device merged an older version of the year: stays", pcMar.Key, pcMar.WrittenAt, year,
            [pc, phone with { YearsMerged = [new SyncGoalYearMerged(2026, Pc1, Feb.AddTicks(-1))] }], later, false);
        yield return new("one device merged another PC's year file of that year (a later version even): stays", pcMar.Key, pcMar.WrittenAt, year,
            [pc, phone with { YearsMerged = [new SyncGoalYearMerged(2026, Pc2, Feb.AddDays(1))] }], later, false);
        yield return new("a marker item without a rolling PC (read as the empty id): matches nothing, stays", pcMar.Key, pcMar.WrittenAt, year,
            [pc, phone with { YearsMerged = [new SyncGoalYearMerged(2026, Guid.Empty, Feb.AddDays(1))] }], later, false);
        GoalGroupDevice[] group =
        [
            new(Pc1, true, false, null, [merged]),
            new(Phone, false, false, later.AddDays(-100), null),
            new(Pc2, true, true, later.AddDays(-1), null),
        ];
        yield return new("active devices only: a phone with no marker whose regular file was last merged 100 days ago and a removed PC never hold it back",
            pcMar.Key, pcMar.WrittenAt, year, GoalHistoryRules.ActiveDevices(group, Pc1, later), later, true);
        yield return new("the same phone merged 10 days ago is active: its missing marker holds it back", pcMar.Key, pcMar.WrittenAt, year,
            GoalHistoryRules.ActiveDevices([group[0], group[1] with { LastRegularMerge = later.AddDays(-10) }, group[2]], Pc1, later), later, false);
        yield return new("one device sent no marker: stays", pcMar.Key, pcMar.WrittenAt, year, [pc, phone with { YearsMerged = null }], later, false);
        yield return new("the month file was written again after the roll-up took it: stays", pcMar.Key, pcMar.WrittenAt.AddDays(1), year, [pc, phone], later, false);
        yield return new("a month the year file doesn't hold: stays", GoalHistoryFileKey.ForMonth(Phone, 2026, 3), pcMar.WrittenAt, year, [pc, phone], later, false);
        yield return new("another year's file: stays", GoalHistoryFileKey.ForMonth(Pc1, 2025, 3), pcMar.WrittenAt, year, [pc, phone], later, false);
        yield return new("no year file yet: stays", pcMar.Key, pcMar.WrittenAt, null, [pc, phone], later, false);
    }

    // ---------------------------------------------------------------- active devices

    public sealed record ActiveCase(string Name, IReadOnlyList<GoalGroupDevice> Group, Guid Self, DateTimeOffset Now, IReadOnlyList<Guid> Expected);

    public static IEnumerable<ActiveCase> ActiveCases()
    {
        DateTimeOffset now = MidNov;
        yield return new("this device always (never merged its own file); devices merged within 90 days; not one merged 90 days + 1 tick ago, never, or removed",
            [
                new(Pc2, true, false, now.AddDays(-90), null), new(Phone, false, false, now.AddDays(-90).AddTicks(-1), null),
                new(PhoneB, false, false, null, null), new(Removed, true, true, now.AddDays(-1), null), new(Pc1, true, false, null, null),
            ], Pc1, now, [Pc1, Pc2]);
        yield return new("this device removed: not active", [new(Pc1, true, true, null, null), new(Phone, false, false, now.AddDays(-1), null)], Pc1, now, [Phone]);
        yield return new("ordered by id text; a device listed twice once", [new(Phone, false, false, now, null), new(Pc2, true, false, now, null), new(Phone, false, false, now, null)],
            Pc1, now, [Pc2, Phone]);
    }

    // ---------------------------------------------------------------- convergence

    public static readonly Guid Gx = Guid.Parse("99999999-0000-0000-0000-000000000099");

    public static readonly Guid Gy = Guid.Parse("99999999-0000-0000-0000-000000000098");

    public sealed record Converge(string Name, GoalSyncLists Held, GoalSyncLists Regular, IReadOnlyList<GoalHistoryRows> Months, GoalHistoryRows Year, DateTimeOffset Now);

    public static GoalHistoryRows FileOf(GoalHistoryFileKey key, DateTimeOffset at, IReadOnlyList<GoalEntry> entries) => new(new GoalHistoryListing(key, at), entries);

    public static Converge ConvergeCase()
    {
        DateTimeOffset now = MidNov;
        Goal screen = GoalSyncCases.Spanish(now.AddDays(-400), Pc1) with { Id = GScreen };
        Goal steps = GoalSyncCases.Spanish(now.AddDays(-400), Pc1) with { Id = GSteps, Name = "Steps" };
        Goal fresh = GoalSyncCases.Spanish(now.AddDays(-3), Phone) with { Id = Gx, Name = "New" };
        Goal brought = GoalSyncCases.Spanish(now.AddDays(-700), Pc2) with { Id = Gy, Name = "Brought" };
        GoalEntry broughtOld = At(Gy, GoalEntrySource.ScreenTime, Pc2, 44, new DateTimeOffset(2025, 3, 3, 21, 0, 0, TimeSpan.Zero), new DateOnly(2025, 3, 3));
        GoalArea area = GoalSyncCases.Learning(now.AddDays(-400));
        DateOnly yearDay = new(2025, 6, 1);
        GoalEntry oldValue = At(GScreen, GoalEntrySource.ScreenTime, Phone, 10, new DateTimeOffset(2025, 6, 1, 21, 0, 0, TimeSpan.Zero), yearDay);
        GoalEntry oldValueRemovedLater = oldValue with { EditedAt = new DateTimeOffset(2026, 10, 3, 9, 0, 0, TimeSpan.Zero), DeletedAt = new DateTimeOffset(2026, 10, 3, 9, 0, 0, TimeSpan.Zero) };
        GoalEntry deadLongAgo = Hand(GoalDerivedCases.H1, GSteps, 1, new DateTimeOffset(2025, 3, 1, 9, 0, 0, TimeSpan.Zero), new DateOnly(2025, 3, 1)) with { DeletedAt = new DateTimeOffset(2025, 4, 1, 9, 0, 0, TimeSpan.Zero) };
        GoalEntry deadLongAgoStaleLive = deadLongAgo with { DeletedAt = null };
        GoalEntry octValue = At(GSteps, GoalEntrySource.HealthConnect, Phone, 8000, new DateTimeOffset(2026, 10, 9, 21, 0, 0, TimeSpan.Zero), new DateOnly(2026, 10, 9));
        GoalEntry octValueNewer = octValue with { Value = 8100, EditedAt = new DateTimeOffset(2026, 11, 10, 9, 0, 0, TimeSpan.Zero) };
        GoalEntry pcNov = At(GScreen, GoalEntrySource.ScreenTime, Pc2, 33, new DateTimeOffset(2026, 11, 9, 21, 0, 0, TimeSpan.Zero), new DateOnly(2026, 11, 9));
        GoalEntry unknownGoal = Hand(H2, Guid.Parse("99999999-0000-0000-0000-000000000077"), 1, new DateTimeOffset(2026, 10, 9, 9, 0, 0, TimeSpan.Zero));
        GoalEntry freshEntry = Hand(Old1, Gx, 2, now.AddDays(-2));

        GoalSyncLists held = GoalSyncCases.L([area], [screen, steps], [deadLongAgo]);
        GoalSyncLists regular = GoalSyncWindow.Apply(GoalSyncCases.L([area], [screen, steps, fresh, brought], [octValueNewer, pcNov, freshEntry, oldValueRemovedLater, broughtOld]), now);
        IReadOnlyList<GoalEntry> phoneOct = [octValue, oldValueRemovedLater, unknownGoal];
        IReadOnlyList<GoalEntry> pc2Nov = [pcNov];
        IReadOnlyList<GoalEntry> pc2OldMarch = [broughtOld];
        IReadOnlyList<GoalEntry> year = GoalHistoryRules.MergeEntries([[oldValue, deadLongAgoStaleLive]], now);
        return new Converge("held + regular file + three month files + a year file, every order, one at a time, then the next sync reads again the files not recorded as read; "
            + "a stale year file never revives the old tombstone; a goal only the regular file brings gets its old month rows in every order",
            held, regular,
            [
                FileOf(GoalHistoryFileKey.ForMonth(Phone, 2026, 10), now.AddDays(-20), phoneOct), FileOf(GoalHistoryFileKey.ForMonth(Pc2, 2026, 11), now.AddDays(-2), pc2Nov),
                FileOf(GoalHistoryFileKey.ForMonth(Pc2, 2025, 3), new DateTimeOffset(2025, 4, 1, 1, 0, 0, TimeSpan.Zero), pc2OldMarch),
            ],
            FileOf(GoalHistoryFileKey.ForYear(2025, Pc1), new DateTimeOffset(2026, 2, 2, 0, 0, 0, TimeSpan.Zero), year), now);
    }

    /// <summary>
    /// Every order of the inputs applied one at a time (regular as the goals part, the rest as history), then the next sync: every history
    /// file not recorded as read (<see cref="GoalHistoryMerged.Read"/>) read again in one call; as JSON texts. Last: all at once.
    /// </summary>
    public static List<string> ConvergeOrders(Converge item)
    {
        var inputs = new List<(GoalSyncLists? File, GoalHistoryRows? Rows)> { (item.Regular, null) };
        inputs.AddRange(item.Months.Select(month => ((GoalSyncLists?)null, (GoalHistoryRows?)month)));
        inputs.Add((null, item.Year));
        var results = new List<string>();
        foreach (int[] order in Permutations(Enumerable.Range(0, inputs.Count).ToArray()))
        {
            results.Add(GoalSyncCases.J(ConvergeOne(item, order.Select(index => inputs[index]).ToList()).Lists));
        }

        // All at once (the regular file and every history file in one call).
        results.Add(GoalSyncCases.J(GoalHistoryRules.Merge(item.Held, item.Regular, [.. item.Months, item.Year], item.Now).Lists));
        return results;
    }

    /// <summary>The inputs one at a time, recording what each merge says was read, then the next sync re-reading the rest; the unread files left.</summary>
    public static (GoalSyncLists Lists, IReadOnlyList<GoalHistoryListing> StillUnread) ConvergeOne(Converge item, IReadOnlyList<(GoalSyncLists? File, GoalHistoryRows? Rows)> inputs)
    {
        GoalSyncLists state = item.Held;
        var unread = new List<GoalHistoryRows>();
        foreach ((GoalSyncLists? file, GoalHistoryRows? rows) in inputs)
        {
            GoalHistoryMerged merged = GoalHistoryRules.Merge(state, file, rows is null ? [] : [rows], item.Now);
            state = merged.Lists;
            if (rows is not null && !merged.Read.Contains(rows.File))
            {
                unread.Add(rows);
            }
        }

        if (unread.Count == 0)
        {
            return (state, []);
        }

        GoalHistoryMerged again = GoalHistoryRules.Merge(state, null, unread, item.Now);
        return (again.Lists, unread.Select(rows => rows.File).Where(file => !again.Read.Contains(file)).ToList());
    }

    public sealed record OrphanCase(string Name, GoalSyncLists Held, GoalSyncLists Regular, GoalHistoryRows Rows, DateTimeOffset Now);

    public static IEnumerable<OrphanCase> OrphanCases()
    {
        DateTimeOffset now = MidNov;
        Goal steps = GoalSyncCases.Spanish(now.AddDays(-400), Pc1) with { Id = GSteps, Name = "Steps" };
        GoalEntry june = At(GSteps, GoalEntrySource.HealthConnect, Phone, 1, new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero), new DateOnly(2026, 6, 1));
        GoalSyncLists regular = GoalSyncWindow.Apply(GoalSyncCases.L([GoalSyncCases.Learning(now.AddDays(-400))], [steps], [june]), now);
        yield return new("a new device: a June month file (outside the regular file's 90 days) read before the regular file that brings its goal",
            GoalSyncLists.Empty, regular, FileOf(GoalHistoryFileKey.ForMonth(Phone, 2026, 6), new DateTimeOffset(2026, 6, 2, 0, 0, 0, TimeSpan.Zero), [june]), now);
    }

    public static (GoalHistoryMerged RowsFirst, GoalHistoryMerged GoalsAfter, GoalHistoryMerged Reread, GoalHistoryMerged GoalsFirst) OrphanRun(OrphanCase item)
    {
        GoalHistoryMerged rowsFirst = GoalHistoryRules.Merge(item.Held, null, [item.Rows], item.Now);
        GoalHistoryMerged goalsAfter = GoalHistoryRules.Merge(rowsFirst.Lists, item.Regular, [], item.Now);
        GoalHistoryMerged reread = GoalHistoryRules.Merge(goalsAfter.Lists, null, [item.Rows], item.Now);
        GoalHistoryMerged goalsFirst = GoalHistoryRules.Merge(GoalHistoryRules.Merge(item.Held, item.Regular, [], item.Now).Lists, null, [item.Rows], item.Now);
        return (rowsFirst, goalsAfter, reread, goalsFirst);
    }

    public static IEnumerable<int[]> Permutations(int[] items)
    {
        if (items.Length <= 1)
        {
            yield return items;
            yield break;
        }

        for (int i = 0; i < items.Length; i++)
        {
            int[] rest = items.Where((_, index) => index != i).ToArray();
            foreach (int[] tail in Permutations(rest))
            {
                yield return [items[i], .. tail];
            }
        }
    }

    // ---------------------------------------------------------------- fixtures

    public static IEnumerable<(string Name, GoalHistoryDevice[] Devices)> RollerCases()
    {
        Guid upperA = Guid.Parse("a0000000-0000-0000-0000-000000000001");
        Guid lowB = Guid.Parse("0b000000-0000-0000-0000-000000000002");
        yield return ("the lowest PC id; a phone with a lower id doesn't roll",
            [new(Pc2, true, null), new(Pc1, true, null), new(Guid.Parse("00000000-0000-0000-0000-0000000000aa"), false, null)]);
        yield return ("compared as D text, ordinal (not Guid order: a0... sorts after 0b...)", [new(upperA, true, null), new(lowB, true, null)]);
        yield return ("no PC: nobody rolls", [new(Phone, false, null)]);
    }
}
