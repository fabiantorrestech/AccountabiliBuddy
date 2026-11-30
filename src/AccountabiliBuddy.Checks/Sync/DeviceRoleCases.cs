using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.Checks.Sync;

/// <summary>
/// SR1-S1 parity fixtures, area "sr1" (ADR 90 device roles, ADR 91 steps switch and steps source, ADR 79 amended for per-entry devices). The
/// Kotlin twins (S2) read these files. Every case list below holds hand-stated expectations that DeviceRoleChecks tests against the real code; the
/// files record what the C# code gives (input and expected), as the other round-2 fixtures do. Times are seconds from the fixed Now.
/// Files (all in <c>round2-fixtures/sr1/</c>): dr1-merge, dr1-with, dr1-resolve, dr1-parts, sr1-tracking, sr1-rule-json, sr1-counting,
/// sr1-writer, st4-entry-json, st4-counts-on, st4-minutes, st4-older-edit, st4-dup-entry.
/// </summary>
internal static class DeviceRoleCases
{
    public const string Area = "sr1";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static readonly DateTimeOffset Now = new(2026, 11, 16, 15, 0, 0, TimeSpan.FromHours(-5));

    public static Guid Id(char c) => Guid.Parse($"{new string(c, 8)}-0000-0000-0000-00000000000{c}");

    public static readonly Guid D1 = Id('1');
    public static readonly Guid D2 = Id('2');
    public static readonly Guid D3 = Id('3');
    public static readonly Guid D4 = Id('4');
    public static readonly Guid Pc = Id('e');

    public static DateTimeOffset At(int seconds) => Now.AddSeconds(seconds);

    public static string S<T>(T value) => JsonSerializer.Serialize(value, SyncJson.Options);

    public static JsonNode? N<T>(T value) => JsonNode.Parse(S(value));

    public static SyncDeviceRole R(Guid id, string role, int seconds, Guid by) => new(id, role, At(seconds), by);

    // ---------------------------------------------------------------- dr1: merge

    /// <param name="Expected">The merged list in id order; null = the part is not written.</param>
    public sealed record MergeCase(string Name, SyncDeviceRole[]? Held, SyncDeviceRole[]? Incoming, Guid[] Removed, SyncDeviceRole[]? Expected, int NowSeconds = 0);

    public static IReadOnlyList<MergeCase> MergeCases()
    {
        int day = 86400;
        return
        [
            new("newer incoming wins", [R(D1, "main", -300, Pc)], [R(D1, "tablet", -60, D1)], [], [R(D1, "tablet", -60, D1)]),
            new("older incoming loses", [R(D1, "tablet", -60, D1)], [R(D1, "main", -300, Pc)], [], [R(D1, "tablet", -60, D1)]),
            new("tie: the higher by wins", [R(D1, "main", 0, D1)], [R(D1, "tablet", 0, Pc)], [], [R(D1, "tablet", 0, Pc)]),
            new("tie, same by: the higher role word wins (tablet over main)", [R(D1, "main", 0, Pc)], [R(D1, "tablet", 0, Pc)], [], [R(D1, "tablet", 0, Pc)]),
            new("tie, same by: other over main", [R(D1, "main", 0, Pc)], [R(D1, "other", 0, Pc)], [], [R(D1, "other", 0, Pc)]),
            new("tie, same by: tablet over other", [R(D1, "other", 0, Pc)], [R(D1, "tablet", 0, Pc)], [], [R(D1, "tablet", 0, Pc)]),
            new("devices keep their own entries, in id order", [R(D2, "other", 0, Pc)], [R(D1, "tablet", 0, Pc)], [], [R(D1, "tablet", 0, Pc), R(D2, "other", 0, Pc)]),
            new("a missing entry deletes nothing", [R(D1, "main", 0, Pc), R(D2, "tablet", 0, Pc)], [R(D1, "other", 60, Pc)], [], [R(D1, "other", 60, Pc), R(D2, "tablet", 0, Pc)]),
            new("no list on either side is no part", null, null, [], null),
            new("empty lists are no part", [], [], [], null),
            new("no held list takes the incoming one", null, [R(D3, "main", 0, Pc)], [], [R(D3, "main", 0, Pc)]),
            new("removed devices are dropped from both sides", [R(D1, "main", 0, Pc), R(D3, "other", 0, Pc)], [R(D2, "tablet", 0, Pc)], [D1], [R(D2, "tablet", 0, Pc), R(D3, "other", 0, Pc)]),
            new("only removed devices left is no part", [R(D1, "main", 0, Pc)], null, [D1], null),
            new("damaged entries are skipped (no id, no role word)", [new SyncDeviceRole(Guid.Empty, "main", At(0), Pc), new SyncDeviceRole(D2, "", At(0), Pc)], [R(D1, "tablet", 0, Pc)], [], [R(D1, "tablet", 0, Pc)]),
            new("an entry with no time or no writer is skipped", [new SyncDeviceRole(D2, "main", default, Pc), new SyncDeviceRole(D3, "main", At(0), Guid.Empty)], [R(D1, "tablet", 0, Pc)], [], [R(D1, "tablet", 0, Pc)]),
            new("a role word that is not 1 to 32 letters and hyphens is skipped", [R(D2, "Main", 0, Pc), R(D3, "my phone", 0, Pc), R(D4, new string('a', 33), 0, Pc)], [R(D1, "a-b", 0, Pc)], [], [R(D1, "a-b", 0, Pc)]),
            new("an unknown role word is kept unchanged", [R(D1, "second-phone", 0, Pc)], null, [], [R(D1, "second-phone", 0, Pc)]),
            new("a word of 32 letters is kept", [R(D1, new string('a', 32), 0, Pc)], null, [], [R(D1, new string('a', 32), 0, Pc)]),
            new("stamp: a stamp a day ahead is ignored", null, [R(D1, "main", day, D2)], [], null),
            new("stamp: exactly 2 minutes ahead is kept as it is", null, [R(D1, "main", 120, D2)], [], [R(D1, "main", 120, D2)]),
            new("stamp: 2 minutes and 1 second ahead is ignored", null, [R(D1, "main", 121, D2)], [], null),
            new("stamp: a held stamp that far ahead is never dropped (only incoming entries are filtered)", [R(D1, "main", day, D2)], null, [], [R(D1, "main", day, D2)]),
            new("stamp: a held far stamp still beats an older honest incoming change", [R(D1, "main", day, D2)], [R(D1, "tablet", -60, D1)], [], [R(D1, "main", day, D2)]),
            new("clock steps back an hour: nothing held is lost", [R(D1, "main", 3600, D2), R(D2, "tablet", 3500, D1)], [R(D3, "other", -10, Pc)], [], [R(D1, "main", 3600, D2), R(D2, "tablet", 3500, D1), R(D3, "other", -10, Pc)]),
            new("clock steps back an hour: an incoming honest entry for another device still joins", [R(D1, "main", 3600, D2)], [R(D2, "tablet", -10, D1)], [], [R(D1, "main", 3600, D2), R(D2, "tablet", -10, D1)]),
            new("stamp: once the receiver's time catches up the entry counts, with its own time", null, [R(D1, "main", day, D2)], [], [R(D1, "main", day, D2)], NowSeconds: day),
            new("stamp: a far stamp changes nothing already held", [R(D1, "tablet", -60, D1)], [R(D1, "main", day, D2)], [], [R(D1, "tablet", -60, D1)]),
            new("instants, not offsets: the same instant in another offset is a tie (higher role word wins)", [R(D1, "main", 0, Pc)], [new SyncDeviceRole(D1, "tablet", At(0).ToUniversalTime(), Pc)], [], [new SyncDeviceRole(D1, "tablet", At(0).ToUniversalTime(), Pc)]),
            new("instants, not offsets: an instant 1 second later in an earlier offset wins", [R(D1, "main", 0, Pc)], [new SyncDeviceRole(D1, "other", At(1).ToOffset(TimeSpan.FromHours(9)), D2)], [], [new SyncDeviceRole(D1, "other", At(1).ToOffset(TimeSpan.FromHours(9)), D2)]),
        ];
    }

    // ---------------------------------------------------------------- dr1: with (setting a role)

    public sealed record WithCase(string Name, SyncDeviceRole[] Held, Guid Id, string Role, int Seconds, Guid By, SyncDeviceRole[] Expected);

    public static IReadOnlyList<WithCase> WithCases() =>
    [
        new("first role", [], D1, "main", 10, D1, [R(D1, "main", 10, D1)]),
        new("a new main writes the previous main as other with the same stamp", [R(D1, "main", 0, D1)], D2, "main", 600, Pc, [R(D1, "other", 600, Pc), R(D2, "main", 600, Pc)]),
        new("a tablet leaves the main alone", [R(D1, "main", 0, D1)], D2, "tablet", 600, Pc, [R(D1, "main", 0, D1), R(D2, "tablet", 600, Pc)]),
        new("the same device again replaces its entry", [R(D1, "main", 0, D1), R(D2, "other", 0, D1)], D1, "tablet", 600, D1, [R(D1, "tablet", 600, D1), R(D2, "other", 0, D1)]),
        new("every other main goes, not only one", [R(D1, "main", 0, D1), R(D2, "main", 0, D2), R(D3, "tablet", 0, D3)], D4, "main", 600, Pc,
            [R(D1, "other", 600, Pc), R(D2, "other", 600, Pc), R(D3, "tablet", 0, D3), R(D4, "main", 600, Pc)]),
        new("other does not demote a main", [R(D1, "main", 0, D1)], D2, "other", 600, Pc, [R(D1, "main", 0, D1), R(D2, "other", 600, Pc)]),
        new("an older at than the held main still wins (one tick past it, on every entry it writes)", [R(D1, "main", 10, Pc)], D2, "main", 0, D3,
            [new SyncDeviceRole(D1, "other", At(10).AddTicks(1), D3), new SyncDeviceRole(D2, "main", At(10).AddTicks(1), D3)]),
        new("an older at than the device's own held entry is moved past it", [R(D1, "tablet", 30, Pc)], D1, "main", 0, D1, [new SyncDeviceRole(D1, "main", At(30).AddTicks(1), D1)]),
        new("a stamp later than every held entry is used as given", [R(D1, "main", 10, Pc)], D2, "main", 20, D3, [R(D1, "other", 20, D3), R(D2, "main", 20, D3)]),
        new("cancel: the previous main set back wins over the change it cancels", [R(D1, "other", 600, Pc), R(D2, "main", 600, Pc)], D1, "main", 700, Pc, [R(D1, "main", 700, Pc), R(D2, "other", 700, Pc)]),
    ];

    // ---------------------------------------------------------------- dr1: restore (Cancel)

    public sealed record RestoreCase(string Name, SyncDeviceRole[] Held, SyncDeviceRole[] Previous, int Seconds, Guid By, SyncDeviceRole[] Expected, Guid[] Android);

    public static IReadOnlyList<RestoreCase> RestoreCases() =>
    [
        new("cancel a first main: the device goes back to no entry", [R(D1, "main", 600, Pc)], [], 700, Pc, [R(D1, "none", 700, Pc)], [D1, D2]),
        new("cancel Y main where Y was a tablet and X the main", [R(D1, "other", 600, Pc), R(D2, "main", 600, Pc)], [R(D1, "main", 0, Pc), R(D2, "tablet", 0, Pc)], 700, Pc,
            [R(D1, "main", 700, Pc), R(D2, "tablet", 700, Pc)], [D1, D2]),
        new("cancel moves past a newer held entry", [R(D1, "main", 600, Pc)], [], 0, Pc, [new SyncDeviceRole(D1, "none", At(600).AddTicks(1), Pc)], [D1]),
        new("untouched entries are copied", [R(D1, "main", 600, Pc), R(D3, "other", 5, D3)], [R(D3, "other", 5, D3)], 700, Pc, [R(D1, "none", 700, Pc), R(D3, "other", 5, D3)], [D1, D3]),
        new("cancel tablet to other", [R(D1, "other", 600, Pc)], [R(D1, "tablet", 0, Pc)], 700, Pc, [R(D1, "tablet", 700, Pc)], [D1]),
        new("cancel when nothing was changed writes nothing new", [R(D1, "main", 0, Pc)], [R(D1, "main", 0, Pc)], 700, Pc, [R(D1, "main", 0, Pc)], [D1]),
        new("cancel a main while another device keeps its role: that entry is copied as held", [R(D1, "main", 600, Pc), R(D2, "other", 600, Pc)], [R(D2, "other", 0, Pc)], 700, Pc, [R(D1, "none", 700, Pc), R(D2, "other", 600, Pc)], [D1, D2]),
    ];

    // ---------------------------------------------------------------- dr1: the phones, phones changed

    public sealed record ThePhonesCase(string Name, SyncDeviceRole[] Entries, Guid[] Android, Guid[] Expected);

    public static IReadOnlyList<ThePhonesCase> ThePhonesCases() =>
    [
        new("no roles: every Android device", [], [D1, D2], [D1, D2]),
        new("a main: only the main", [R(D1, "main", 0, Pc)], [D1, D2, D3], [D1]),
        new("no main, a tablet and another: only the unassigned", [R(D1, "tablet", 0, Pc), R(D2, "other", 0, Pc)], [D1, D2, D3], [D3]),
        new("a none entry is unassigned", [R(D1, "none", 0, Pc)], [D1, D2], [D1, D2]),
        new("the main left: every unassigned device again", [R(D1, "main", 0, Pc)], [D2, D3], [D2, D3]),
        new("all tablets: nobody", [R(D1, "tablet", 0, Pc)], [D1], []),
        new("two mains: the winner only", [R(D1, "main", 0, Pc), R(D2, "main", 60, Pc)], [D1, D2], [D2]),
    ];

    public sealed record PhonesChangedCase(string Name, SyncDeviceRole[] Before, Guid[] BeforeAndroid, SyncDeviceRole[] After, Guid[] AfterAndroid, bool Expected);

    public static IReadOnlyList<PhonesChangedCase> PhonesChangedCases()
    {
        SyncDeviceRole[] mainD1 = [R(D1, "main", 0, Pc)];
        return
        [
            new("no main: an unassigned phone becomes a tablet", [], [D1, D2], [R(D2, "tablet", 60, Pc)], [D1, D2], true),
            new("a single phone becomes other", [], [D1], [R(D1, "other", 60, Pc)], [D1], true),
            new("a single phone becomes a tablet", [], [D1], [R(D1, "tablet", 60, Pc)], [D1], true),
            new("with a main set, a tablet becomes other: no change", [R(D1, "main", 0, Pc), R(D2, "tablet", 0, Pc)], [D1, D2], [R(D1, "main", 0, Pc), R(D2, "other", 60, Pc)], [D1, D2], false),
            new("with a main set, an unassigned device becomes a tablet: no change", mainD1, [D1, D2], [R(D1, "main", 0, Pc), R(D2, "tablet", 60, Pc)], [D1, D2], false),
            new("a first main is set (the others leave the phones)", [], [D1, D2], mainD1, [D1, D2], true),
            new("the main moves", mainD1, [D1, D2], [R(D1, "other", 60, Pc), R(D2, "main", 60, Pc)], [D1, D2], true),
            new("the main becomes a tablet: every unassigned device is the phones again", mainD1, [D1, D2], [R(D1, "tablet", 60, Pc)], [D1, D2], true),
            new("the main leaves", mainD1, [D1, D2], mainD1, [D2], true),
            new("the winning main is removed and an older main is revived", [R(D1, "main", 60, Pc), R(D2, "main", 0, Pc)], [D1, D2], [R(D2, "main", 0, Pc)], [D2], true),
            new("an unassigned device leaves a group with no main", [], [D1, D2], [], [D1], true),
            new("a new device joins a group with no roles: no change", [], [D1], [], [D1, D2], false),
            new("a new device joins a group with a main: no change", mainD1, [D1], mainD1, [D1, D3], false),
            new("no main: a tablet becomes other, the phones stay the same", [R(D2, "tablet", 0, Pc)], [D1, D2], [R(D2, "other", 60, Pc)], [D1, D2], false),
            new("no main: a tablet goes back to none: it joins the phones", [R(D2, "tablet", 0, Pc)], [D1, D2], [R(D2, "none", 60, Pc)], [D1, D2], true),
            new("a cancelled first main goes back to none", [R(D1, "main", 0, Pc)], [D1, D2], [R(D1, "none", 60, Pc)], [D1, D2], true),
        ];
    }

    // ---------------------------------------------------------------- dr1: resolve

    /// <param name="Expected">Device to its effective word: main, tablet, other or unassigned.</param>
    public sealed record ResolveCase(string Name, SyncDeviceRole[] Entries, Guid[] Android, (Guid Id, string Kind)[] Expected);

    public static IReadOnlyList<ResolveCase> ResolveCases() =>
    [
        new("no entries: every Android device is unassigned", [], [D1, D2], [(D1, "unassigned"), (D2, "unassigned")]),
        new("one main: the others are other", [R(D1, "main", 0, Pc)], [D1, D2, D3], [(D1, "main"), (D2, "other"), (D3, "other")]),
        new("two mains: the newest wins, the other main is other", [R(D1, "main", 0, Pc), R(D2, "main", 300, Pc)], [D1, D2], [(D1, "other"), (D2, "main")]),
        new("two mains, the older is listed last", [R(D2, "main", 300, Pc), R(D1, "main", 0, Pc)], [D1, D2], [(D1, "other"), (D2, "main")]),
        new("a main that left: no winning main, unassigned", [R(D1, "main", 0, Pc)], [D2, D3], [(D2, "unassigned"), (D3, "unassigned")]),
        new("a main that left: the next main among the active ones wins", [R(D1, "main", 300, Pc), R(D2, "main", 0, Pc)], [D2, D3], [(D2, "main"), (D3, "other")]),
        new("a removed main with a tablet: the tablet stays a tablet, the rest unassigned", [R(D1, "main", 0, Pc), R(D2, "tablet", 0, Pc)], [D2, D3], [(D2, "tablet"), (D3, "unassigned")]),
        new("an unknown role word behaves as other", [R(D1, "second-phone", 0, Pc)], [D1, D2], [(D1, "other"), (D2, "unassigned")]),
        new("a device that joins after a main is other", [R(D1, "main", 0, Pc)], [D1, D4], [(D1, "main"), (D4, "other")]),
        new("tablets only: a device with no entry is unassigned", [R(D1, "tablet", 0, Pc)], [D1, D2], [(D1, "tablet"), (D2, "unassigned")]),
        new("tie on the stamp: the higher by wins", [R(D1, "main", 0, D1), R(D2, "main", 0, D2)], [D1, D2], [(D1, "other"), (D2, "main")]),
        new("tie on stamp and by: the higher id wins", [R(D1, "main", 0, Pc), R(D2, "main", 0, Pc)], [D1, D2], [(D1, "other"), (D2, "main")]),
        new("tie: by decides before the id", [R(D1, "main", 0, Pc), R(D2, "main", 0, D3)], [D1, D2], [(D1, "main"), (D2, "other")]),
        new("an entry of a device that isn't Android is ignored", [R(Pc, "main", 600, Pc), R(D1, "tablet", 0, Pc)], [D1, D2], [(D1, "tablet"), (D2, "unassigned")]),
        new("several entries for one id count as the newest (tablet after main)", [R(D1, "main", 0, Pc), R(D1, "tablet", 300, Pc)], [D1, D2], [(D1, "tablet"), (D2, "unassigned")]),
        new("an entry with no time or no writer is ignored", [new SyncDeviceRole(D1, "main", default, Pc), new SyncDeviceRole(D2, "main", At(0), Guid.Empty)], [D1, D2], [(D1, "unassigned"), (D2, "unassigned")]),
        new("a none entry resolves as no entry: unassigned with no main", [R(D1, "none", 0, Pc)], [D1, D2], [(D1, "unassigned"), (D2, "unassigned")]),
        new("a none entry resolves as no entry: other when a main exists", [R(D1, "none", 0, Pc), R(D2, "main", 0, Pc)], [D1, D2], [(D1, "other"), (D2, "main")]),
        new("a none entry newer than a main takes the main away", [R(D1, "main", 0, Pc), R(D1, "none", 60, Pc)], [D1, D2], [(D1, "unassigned"), (D2, "unassigned")]),
        new("no Android devices: nothing resolves", [R(D1, "main", 0, Pc)], [], []),
    ];

    // ---------------------------------------------------------------- sr1: tracking

    public sealed record TrackingCase(string Name, SyncStepsTracking? Held, SyncStepsTracking? Incoming, SyncStepsTracking? Expected, int NowSeconds = 0);

    public static SyncStepsTracking T(bool on, int seconds, Guid by) => new(on, At(seconds), by);

    public static IReadOnlyList<TrackingCase> TrackingCases() =>
    [
        new("none and none", null, null, null),
        new("none and a value takes the value", null, T(true, 0, D1), T(true, 0, D1)),
        new("a value and none keeps the value", T(false, 0, D1), null, T(false, 0, D1)),
        new("newer wins (off over an older on)", T(true, 0, D1), T(false, 60, D2), T(false, 60, D2)),
        new("newer wins (on over an older off)", T(false, 0, D1), T(true, 60, D2), T(true, 60, D2)),
        new("tie: the higher by wins", T(true, 0, D1), T(false, 0, D2), T(false, 0, D2)),
        new("tie: the higher by wins (on)", T(false, 0, D1), T(true, 0, D2), T(true, 0, D2)),
        new("tie on stamp and by: off wins", T(true, 0, D1), T(false, 0, D1), T(false, 0, D1)),
        new("stamp: a day ahead is ignored", T(true, 0, D1), T(false, 86400, D2), T(true, 0, D1)),
        new("stamp: a held value a day ahead is never dropped", T(false, 86400, D2), T(true, -60, D1), T(false, 86400, D2)),
        new("clock steps back an hour: the held value is kept", T(true, 3600, D1), null, T(true, 3600, D1)),
        new("stamp: once time catches up the value counts, with its own time", T(true, 0, D1), T(false, 86400, D2), T(false, 86400, D2), NowSeconds: 86400),
        new("instants, not offsets: the same instant in another offset ties on by, then off wins", T(true, 0, D1), new SyncStepsTracking(false, At(0).ToUniversalTime(), D1), new SyncStepsTracking(false, At(0).ToUniversalTime(), D1)),
        new("instants, not offsets: a later instant in an earlier offset wins", T(true, 0, D1), new SyncStepsTracking(false, At(1).ToOffset(TimeSpan.FromHours(9)), D2), new SyncStepsTracking(false, At(1).ToOffset(TimeSpan.FromHours(9)), D2)),
        new("upgrade stamp: any real choice beats an upgraded on", new SyncStepsTracking(true, SyncStepsTracking.UpgradeStamp, D1), T(false, -86400 * 30, D2), T(false, -86400 * 30, D2)),
        new("upgrade stamp: two upgraded devices agree on on", new SyncStepsTracking(true, SyncStepsTracking.UpgradeStamp, D1), new SyncStepsTracking(true, SyncStepsTracking.UpgradeStamp, D2), new SyncStepsTracking(true, SyncStepsTracking.UpgradeStamp, D2)),
    ];

    // ---------------------------------------------------------------- dr1: parts (bytes, lenient, QR)

    public static SyncDeviceCard Card(Guid id) =>
        new(id, "Pixel", "phone", "0.1.80", At(0), [SyncDeviceCard.MethodRelay], false, new Dictionary<Guid, DateTimeOffset>());

    public static SyncFile FileOf(IReadOnlyList<SyncDeviceRole>? roles, SyncStepsTracking? tracking) =>
        new(SyncFile.CurrentFormatVersion, Card(D1), [], [], null, [], DeviceRoles: roles, StepsTracking: tracking);

    /// <summary>Texts to read as the two parts of a file: the JSON after the file's fixed start; the parts that must survive are stated per case.</summary>
    public sealed record LenientCase(string Name, string PartsJson, SyncDeviceRole[]? Roles, SyncStepsTracking? Tracking);

    public static IReadOnlyList<LenientCase> LenientCases()
    {
        string good = $$"""{"id":"{{D1}}","role":"main","at":"{{S(At(0)).Trim('"')}}","by":"{{Pc}}"}""";
        string second = $$"""{"id":"{{D2}}","role":"second-phone","at":"{{S(At(0)).Trim('"')}}","by":"{{Pc}}"}""";
        string at = S(At(0)).Trim('"');
        return
        [
            new("both parts, read", $$""","deviceRoles":[{{good}}],"stepsTracking":{"on":true,"at":"{{at}}","by":"{{D1}}"}""", [R(D1, "main", 0, Pc)], T(true, 0, D1)),
            new("no parts", "", null, null),
            new("a damaged entry is skipped, an unknown word is kept", $$""","deviceRoles":[{"id":"nope"},{{good}},5,{{second}},{"id":"{{D3}}","role":"tablet","at":"not a time","by":"{{Pc}}"}]""", [R(D1, "main", 0, Pc), R(D2, "second-phone", 0, Pc)], null),
            new("a list that isn't an array is no list", ""","deviceRoles":"main" """.TrimEnd(), null, null),
            new("a switch of the wrong type is no switch", ""","stepsTracking":"yes" """.TrimEnd(), null, null),
            new("a switch with a wrong field is no switch", $$""","stepsTracking":{"on":"yes","at":"{{at}}","by":"{{D1}}"}""", null, null),
            new("an unknown field in an entry is ignored (the entry is kept)", $$""","deviceRoles":[{"id":"{{D1}}","role":"main","at":"{{at}}","by":"{{Pc}}","future":1}]""", [R(D1, "main", 0, Pc)], null),
        ];
    }

    // ---------------------------------------------------------------- sr1: rule json

    public static readonly Guid Rule1 = Guid.Parse("88888888-0000-0000-0000-000000000001");
    public static readonly Guid Rule2 = Guid.Parse("88888888-0000-0000-0000-000000000002");
    public static readonly Guid Goal1 = Guid.Parse("99999999-0000-0000-0000-000000000011");

    public static GoalSourceRule StepsRule(GoalStepsFrom? from, bool automatic = true) =>
        new(Rule1, GoalSourceType.HealthSteps, Automatic: automatic, StepsFrom: from);

    /// <summary>A rule list as text: <c>Input</c> is read and written again the store's way; <c>Contains</c> / <c>Same</c> state what must hold.</summary>
    public sealed record RuleJsonCase(string Name, string Input, bool Same, string? Contains, int NewerCount);

    public static IReadOnlyList<RuleJsonCase> RuleJsonCases()
    {
        string known = GoalJsonCases.KnownRuleScreen();
        string steps = $$"""{"id":"{{Rule1}}","type":"HealthSteps","automatic":true""";
        return
        [
            new("old rule with no stepsFrom: the same bytes", $"[{GoalJsonCases.KnownRuleTag()},{known}]", true, null, 0),
            new("all steps: no key written", $"[{steps}}}]", true, null, 0),
            new("Watch is written after createdOn", $"[{steps},\"createdOn\":\"{D1}\",\"stepsFrom\":\"Watch\"}}]", true, $"\"createdOn\":\"{D1}\",\"stepsFrom\":\"Watch\"}}", 0),
            new("Phone is written", $"[{steps},\"stepsFrom\":\"Phone\"}}]", true, "\"stepsFrom\":\"Phone\"}", 0),
            new("an unknown field after stepsFrom is kept after it", $"[{steps},\"stepsFrom\":\"Watch\",\"future\":1}}]", true, "\"stepsFrom\":\"Watch\",\"future\":1}", 0),
            new("the name is read in any case and written as Watch", $"[{steps},\"stepsFrom\":\"watch\"}}]", false, "\"stepsFrom\":\"Watch\"}", 0),
            new("a number is read (0 = Watch) and written as a name", $"[{steps},\"stepsFrom\":0}}]", false, "\"stepsFrom\":\"Watch\"}", 0),
            new("an unknown value keeps the rule as written, as a newer item", $"[{steps},\"stepsFrom\":\"Ring\"}},{known}]", true, "\"stepsFrom\":\"Ring\"}", 1),
        ];
    }

    // ---------------------------------------------------------------- sr1: counting

    public static readonly DateOnly Day = new(2026, 11, 10);
    public static readonly DateOnly Today = new(2026, 11, 12);

    public static GoalEntry HC(Guid device, double value, GoalStepsFrom? word, DateOnly? day = null, int minutesAgo = 600) =>
        new(GoalDerivedIds.For(GoalDerivedCases.GSteps, GoalEntrySource.HealthConnect, device, day ?? Day), GoalDerivedCases.GSteps, day ?? Day, null, value,
            GoalEntrySource.HealthConnect, GoalDerivedCases.Now.AddMinutes(-minutesAgo), 0, null, device, word);

    public static GoalEntry HandSteps(double value) => GoalDerivedCases.Hand(Guid.Parse("66666666-0000-0000-0000-000000000901"), GoalDerivedCases.GSteps, value, GoalDerivedCases.T(100));

    public static Goal StepsGoalFrom(GoalStepsFrom? from, bool automatic = true) =>
        GoalDerivedCases.GoalOf(GoalDerivedCases.GSteps, GoalKind.Amount, new GoalTarget(GoalPeriod.Day, 9000, GoalUnit.Steps), StepsRule(from, automatic));

    /// <summary>The same entries counted on later todays give the same day (BLOCKER-1: nothing depends on today).</summary>
    public static readonly int[] TodayShifts = [1, 40, 400];

    /// <param name="ExpectedValue">Null = the day has no value.</param>
    public sealed record CountingCase(string Name, GoalStepsFrom? From, GoalEntry[] Entries, SyncSteps? Steps, double? ExpectedValue, bool Automatic = true, DateOnly? OnDay = null);

    public static IReadOnlyList<CountingCase> CountingCases()
    {
        SyncSteps synced = new(9000, GoalDerivedCases.T(30), [new SyncStepDay(Day, 12000)]);
        Guid pa = GoalDerivedCases.Phone;
        Guid pb = GoalDerivedCases.PhoneB;
        return
        [
            new("all: every entry counts, the highest wins, words or not", null, [HC(pa, 8000, null), HC(pb, 9500, GoalStepsFrom.Watch)], null, 9500),
            new("all: the synced total still counts (12000 over 5000)", null, [HC(pa, 5000, null)], synced, 12000),
            new("all: the synced total counts with no entry", null, [], synced, 12000),
            new("Watch: a plain entry (older phone) is ignored", GoalStepsFrom.Watch, [HC(pa, 12000, null), HC(pb, 7000, GoalStepsFrom.Watch)], null, 7000),
            new("Watch: only plain entries on the day: they count (a day the phone never recounted keeps its value)", GoalStepsFrom.Watch, [HC(pa, 12000, null)], null, 12000),
            new("Watch: the tablet scenario: the main phone's Watch value hides the former phone's plain 9500", GoalStepsFrom.Watch, [HC(pa, 6000, GoalStepsFrom.Watch), HC(pb, 9500, null)], null, 6000),
            new("Watch: the same day, the tablet's plain entry listed first", GoalStepsFrom.Watch, [HC(pb, 9500, null), HC(pa, 6000, GoalStepsFrom.Watch)], null, 6000),
            new("Watch: the synced total is not counted", GoalStepsFrom.Watch, [], synced, null),
            new("Watch: the synced total does not lift a Watch value", GoalStepsFrom.Watch, [HC(pa, 5000, GoalStepsFrom.Watch)], synced, 5000),
            new("Watch: a fallback day (entry says Phone) counts", GoalStepsFrom.Watch, [HC(pa, 5200, GoalStepsFrom.Phone)], null, 5200),
            new("Watch: a Watch word and a Phone word on one day: the highest", GoalStepsFrom.Watch, [HC(pa, 5000, GoalStepsFrom.Watch), HC(pb, 7000, GoalStepsFrom.Phone)], null, 7000),
            new("Phone: a Phone entry counts, a plain one does not", GoalStepsFrom.Phone, [HC(pa, 4000, GoalStepsFrom.Phone), HC(pb, 15000, null)], synced, 4000),
            new("Phone: a Watch-word entry does not count under a Phone goal", GoalStepsFrom.Phone, [HC(pa, 9000, GoalStepsFrom.Watch), HC(pb, 4000, GoalStepsFrom.Phone)], null, 4000),
            new("Phone: only a Watch-word entry on the day: no data", GoalStepsFrom.Phone, [HC(pa, 9000, GoalStepsFrom.Watch)], null, null),
            new("Phone: only plain entries on the day: they count", GoalStepsFrom.Phone, [HC(pa, 6500, null), HC(pb, 7500, null)], null, 7500),
            new("Phone: the synced total is not counted", GoalStepsFrom.Phone, [], synced, null),
            new("Watch: a hand entry still wins", GoalStepsFrom.Watch, [HC(pa, 5000, GoalStepsFrom.Watch), HandSteps(3000)], null, 3000),
            new("Watch: a switched-off rule counts nothing but the hand entry", GoalStepsFrom.Watch, [HC(pa, 5000, GoalStepsFrom.Watch)], null, null, Automatic: false),
            new("Watch: another day's entries don't count", GoalStepsFrom.Watch, [HC(pa, 5000, GoalStepsFrom.Watch, Day.AddDays(-1))], null, null),
            new("Watch: another day's word does not hide this day's plain entry", GoalStepsFrom.Watch, [HC(pa, 5000, GoalStepsFrom.Watch, Day.AddDays(-1)), HC(pb, 8000, null)], null, 8000),
            new("Watch: an old day with only plain entries counts", GoalStepsFrom.Watch, [HC(pa, 6500, null, Today.AddDays(-90))], null, 6500, OnDay: Today.AddDays(-90)),
            new("Watch: an old day with a word and a bigger plain entry: the word only", GoalStepsFrom.Watch, [HC(pa, 7000, GoalStepsFrom.Watch, Today.AddDays(-45)), HC(pb, 9000, null, Today.AddDays(-45))], null, 7000, OnDay: Today.AddDays(-45)),
            new("Watch: a day just inside the old 29-day edge behaves like any other", GoalStepsFrom.Watch, [HC(pa, 7000, GoalStepsFrom.Watch, Today.AddDays(-29)), HC(pb, 9000, null, Today.AddDays(-29))], null, 7000, OnDay: Today.AddDays(-29)),
            new("all: a plain entry and a word entry both count (the highest)", null, [HC(pa, 6500, null, Today.AddDays(-5)), HC(pb, 4000, GoalStepsFrom.Watch, Today.AddDays(-5))], null, 6500, OnDay: Today.AddDays(-5)),
            new("Watch: the synced total is never counted, even for a day long ago", GoalStepsFrom.Watch, [], new SyncSteps(9000, GoalDerivedCases.T(30), [new SyncStepDay(Today.AddDays(-40), 12000)]), null, OnDay: Today.AddDays(-40)),
            new("all: the synced total counts for that same day", null, [], new SyncSteps(9000, GoalDerivedCases.T(30), [new SyncStepDay(Today.AddDays(-40), 12000)]), 12000, OnDay: Today.AddDays(-40)),
            new("Watch: today with a plain entry only counts it", GoalStepsFrom.Watch, [HC(pa, 6500, null, Today)], null, 6500, OnDay: Today),
        ];
    }

    // ---------------------------------------------------------------- sr1: first value, entry json

    /// <param name="ExpectedFirst">Null = no first value.</param>
    public sealed record FirstValueCase(string Name, GoalStepsFrom? From, GoalEntry[] Entries, double? ExpectedFirst);

    public static IReadOnlyList<FirstValueCase> FirstValueCases()
    {
        Guid pa = GoalDerivedCases.Phone;
        Guid pb = GoalDerivedCases.PhoneB;
        return
        [
            new("Watch: the first day has only a plain entry: it is the first value", GoalStepsFrom.Watch, [HC(pa, 8000, null, Day.AddDays(-3)), HC(pa, 5000, GoalStepsFrom.Watch, Day.AddDays(-2))], 8000),
            new("Watch: the first day has a word and a plain entry: the word's value", GoalStepsFrom.Watch, [HC(pa, 8000, GoalStepsFrom.Watch, Day.AddDays(-3)), HC(pb, 9500, null, Day.AddDays(-3))], 8000),
            new("Phone: the first day has only a Watch word: it is skipped", GoalStepsFrom.Phone, [HC(pa, 8000, GoalStepsFrom.Watch, Day.AddDays(-3)), HC(pa, 5000, GoalStepsFrom.Phone, Day.AddDays(-2))], 5000),
            new("all: every entry counts, the first day's highest", null, [HC(pa, 8000, GoalStepsFrom.Watch, Day.AddDays(-3)), HC(pb, 9500, null, Day.AddDays(-3))], 9500),
            new("no entries: none", GoalStepsFrom.Watch, [], null),
        ];
    }

    /// <summary>A Health Connect entry list read and written again the store's way: an entry whose stepsFrom word this app doesn't know is kept as written, as a newer item.</summary>
    public sealed record EntryWordCase(string Name, string StepsFromJson, int NewerCount, string? Word);

    public static IReadOnlyList<EntryWordCase> EntryWordCases() =>
    [
        new("no word: no key", "", 0, null),
        new("Watch", ",\"stepsFrom\":\"Watch\"", 0, "Watch"),
        new("Phone", ",\"stepsFrom\":\"Phone\"", 0, "Phone"),
        new("an unknown class word keeps the entry as written, as a newer item", ",\"stepsFrom\":\"Ring\"", 1, null),
    ];

    public static string EntryText(string stepsFromJson) =>
        "{" + "\"id\":\"66666666-0000-0000-0000-000000000501\",\"goalId\":\"" + GoalDerivedCases.GSteps + "\",\"day\":\"2026-11-10\",\"value\":5200,\"source\":\"HealthConnect\",\"editedAt\":\"2026-11-10T09:00:00-05:00\",\"position\":0,\"deviceId\":\"" + GoalDerivedCases.Phone + "\"" + stepsFromJson + "}";

    // ---------------------------------------------------------------- dr1: gate, main changed; st4: nowhere

    /// <param name="Puts">Per method, the write time (seconds from Now) of this device's newest own put that reached it.</param>
    public sealed record GateCase(string Name, int ChangeSeconds, (string Method, int Seconds)[] Puts, string[] MethodsInUse, string Expected);

    public static IReadOnlyList<GateCase> GateCases() =>
    [
        new("Drive in use, the put holds a file written after the change: open", 0, [("drive", 5)], ["drive", "relay"], "open"),
        new("Drive in use, the put was written at the change: open", 0, [("drive", 0)], ["drive"], "open"),
        new("Drive in use, the put was written before the change: waiting", 10, [("drive", 5)], ["drive"], "waiting"),
        new("Drive in use, no put yet: waiting", 0, [], ["drive"], "waiting"),
        new("Drive in use, only the relay put reached: waiting (the gate is Drive)", 0, [("relay", 60)], ["drive", "relay"], "waiting"),
        new("no Drive, the folder put holds the change: open", 0, [("folder", 3)], ["folder"], "open"),
        new("no Drive, the relay put holds the change: open", 0, [("relay", 3)], ["relay"], "open"),
        new("no Drive, folder and relay, one of them reached: open", 0, [("relay", 3)], ["folder", "relay"], "open"),
        new("no Drive, folder and relay, none reached: waiting", 10, [("relay", 3), ("folder", 4)], ["folder", "relay"], "waiting"),
        new("no Drive, a put on a method it does not use does not count", 0, [("folder", 3)], ["relay"], "waiting"),
        new("QR and file import only: nothing to confirm", 0, [], ["qr", "file"], "nothing"),
        new("no method at all: nothing to confirm", 0, [], [], "nothing"),
        new("Drive in use, a Drive put after the change and an older one's time is not used: open", -60, [("drive", -30)], ["drive"], "open"),
    ];

    public sealed record MainChangedCase(string Name, SyncDeviceRole[] Before, Guid[] BeforeAndroid, SyncDeviceRole[] After, Guid[] AfterAndroid, bool Expected);

    public static IReadOnlyList<MainChangedCase> MainChangedCases()
    {
        SyncDeviceRole[] mainD1 = [R(D1, "main", 0, Pc)];
        return
        [
            new("no roles before and after", [], [D1, D2], [], [D1, D2], false),
            new("a first main is set", [], [D1, D2], mainD1, [D1, D2], true),
            new("the main moves by a role edit", mainD1, [D1, D2], [R(D1, "other", 60, Pc), R(D2, "main", 60, Pc)], [D1, D2], true),
            new("the main moves by a received list", mainD1, [D1, D2], [R(D1, "main", 0, Pc), R(D2, "main", 60, D2)], [D1, D2], true),
            new("the main is made a tablet: the group falls to none", mainD1, [D1, D2], [R(D1, "tablet", 60, Pc)], [D1, D2], true),
            new("the winning main is removed and an older main is revived", [R(D1, "main", 60, Pc), R(D2, "main", 0, Pc)], [D1, D2], [R(D2, "main", 0, Pc)], [D2], true),
            new("the main leaves and no other main exists", mainD1, [D1, D2], mainD1, [D2], true),
            new("the main is still there, a tablet joins as other", mainD1, [D1], mainD1, [D1, D3], false),
            new("tablet to other on a device that is not the main", [R(D1, "main", 0, Pc), R(D2, "tablet", 0, Pc)], [D1, D2], [R(D1, "main", 0, Pc), R(D2, "other", 60, Pc)], [D1, D2], false),
            new("a role on an unassigned device when a main already exists", mainD1, [D1, D2], [R(D1, "main", 0, Pc), R(D2, "tablet", 60, Pc)], [D1, D2], false),
            new("two mains tie and the other wins after a received change", [R(D1, "main", 0, D1), R(D2, "main", 0, D2)], [D1, D2], [R(D1, "main", 0, D3), R(D2, "main", 0, D2)], [D1, D2], true),
            new("an unknown role word on the main: same effective main", mainD1, [D1, D2], mainD1, [D1, D2], false),
        ];
    }

    /// <param name="Counted">The devices the rule counts on.</param>
    public sealed record NowhereCase(string Name, Guid[]? EntryDevices, Guid[] Counted, bool Expected);

    public static IReadOnlyList<NowhereCase> NowhereCases() =>
    [
        new("a list with no counted device", [D1], [D2, D3], true),
        new("a list with one counted device", [D1], [D1, D3], false),
        new("no list is everywhere", null, [D2], false),
        new("an empty list is nowhere", [], [D2], true),
        new("a counted device missing from the list but another listed one counted", [D1, D2], [D2, D3], false),
    ];

    // ---------------------------------------------------------------- sr1: writer

    public sealed record WriterCase(string Name, GoalEntry[] Held, GoalDerivedReading[] Readings, GoalDerivedCover[] Cover, int ExpectedChanges, GoalStepsFrom? ExpectedWord, bool CheckWord);

    public static IReadOnlyList<WriterCase> WriterCases()
    {
        Guid dev = GoalDerivedCases.Phone;
        GoalDerivedReading Read(double value, GoalStepsFrom? word, DateOnly? day = null) =>
            new(GoalDerivedCases.GSteps, GoalEntrySource.HealthConnect, day ?? Day, value, word);
        return
        [
            new("a new reading writes its class word", [], [Read(7000, GoalStepsFrom.Watch)], [], 1, GoalStepsFrom.Watch, true),
            new("a new all-steps reading writes no word", [], [Read(7000, null)], [], 1, null, true),
            new("same value, same word: no change", [HC(dev, 7000, GoalStepsFrom.Watch)], [Read(7000, GoalStepsFrom.Watch)], [], 0, null, false),
            new("same value, new word: the entry is rewritten", [HC(dev, 7000, GoalStepsFrom.Watch)], [Read(7000, GoalStepsFrom.Phone)], [], 1, GoalStepsFrom.Phone, true),
            new("same value, back to all: the word goes", [HC(dev, 7000, GoalStepsFrom.Watch)], [Read(7000, null)], [], 1, null, true),
            new("all to Watch with the same value: the word arrives", [HC(dev, 7000, null)], [Read(7000, GoalStepsFrom.Watch)], [], 1, GoalStepsFrom.Watch, true),
            new("a new value keeps the word of the reading", [HC(dev, 7000, GoalStepsFrom.Watch)], [Read(7500, GoalStepsFrom.Watch)], [], 1, GoalStepsFrom.Watch, true),
        ];
    }

    // ---------------------------------------------------------------- st4

    public static readonly Guid PhoneA = GoalDerivedCases.Phone;
    public static readonly Guid Tablet = GoalDerivedCases.PhoneB;
    public static readonly Guid PcDev = GoalDerivedCases.Pc1;

    public sealed record EntryJsonCase(string Name, string Input, string ExpectedKeys, bool Same);

    public static IReadOnlyList<EntryJsonCase> EntryJsonCases() =>
    [
        new("no devices: no key", """{"kind":"Package","text":"com.x"}""", """{"kind":"Package","text":"com.x"}""", true),
        new("devices after text", $$"""{"kind":"Package","text":"com.x","devices":["{{D1}}","{{D2}}"]}""", $$"""{"kind":"Package","text":"com.x","devices":["{{D1}}","{{D2}}"]}""", true),
        new("an empty list is kept (counts nowhere)", """{"kind":"Package","text":"com.x","devices":[]}""", """{"kind":"Package","text":"com.x","devices":[]}""", true),
        new("an unknown field comes after devices", $$"""{"kind":"Website","text":"a.com","devices":["{{D1}}"],"future":2}""", $$"""{"kind":"Website","text":"a.com","devices":["{{D1}}"],"future":2}""", true),
        new("an unknown field with no devices", """{"kind":"Website","text":"a.com","future":2}""", """{"kind":"Website","text":"a.com","future":2}""", true),
    ];

    /// <summary>A rule (all devices, listed devices or legacy), one entry and a device: whether the entry counts there.</summary>
    public sealed record CountsOnCase(string Name, bool AllDevices, Guid[]? RuleDevices, Guid? CreatedOn, Guid[]? EntryDevices, (Guid Device, bool Counts)[] Expected);

    public static IReadOnlyList<CountsOnCase> CountsOnCases() =>
    [
        new("no entry list: counts where the rule counts", false, [PhoneA, PcDev], null, null, [(PhoneA, true), (PcDev, true), (Tablet, false)]),
        new("an entry list on an all-devices rule: only the listed ones", true, null, null, [PhoneA], [(PhoneA, true), (Tablet, false), (PcDev, false)]),
        new("an entry list narrows the rule's devices", false, [PhoneA, Tablet], null, [Tablet], [(PhoneA, false), (Tablet, true), (PcDev, false)]),
        new("an entry listing a device the rule doesn't count counts there never", false, [PhoneA], null, [Tablet], [(PhoneA, false), (Tablet, false)]),
        new("an empty list counts nowhere", true, null, null, [], [(PhoneA, false), (Tablet, false), (PcDev, false)]),
        new("a legacy rule (no devices, no creator) with a list: only the listed", false, null, null, [PhoneA], [(PhoneA, true), (Tablet, false)]),
        new("a created-on rule: only its device, entry list or not", false, null, PhoneA, null, [(PhoneA, true), (Tablet, false)]),
        new("a created-on rule with a list naming another device counts nowhere", false, null, PhoneA, [Tablet], [(PhoneA, false), (Tablet, false)]),
    ];

    public static IReadOnlyList<GoalAppRow> Rows() =>
    [
        new("com.google.android.youtube", "YouTube", null, 30),
        new("chrome.exe", "Chrome", "youtube.com", 20),
        new("com.other", "Other", null, 10),
    ];

    /// <summary>The hand-test 4 of the plan: an app entry on phone A only, a site entry on the PC only, the tablet ticked with no entries.</summary>
    public sealed record MinutesCase(string Name, GoalAppMatch[] Entries, Guid Device, GoalAppPlatform Platform, double Expected);

    public static IReadOnlyList<MinutesCase> MinutesCases()
    {
        GoalAppMatch appOnPhone = new(GoalAppMatchKind.Package, "com.google.android.youtube") { Devices = [PhoneA] };
        GoalAppMatch siteOnPc = new(GoalAppMatchKind.Website, "youtube.com") { Devices = [PcDev] };
        GoalAppMatch[] both = [appOnPhone, siteOnPc];
        return
        [
            new("phone A counts its app entry", both, PhoneA, GoalAppPlatform.Phone, 30),
            new("the PC counts its site entry", both, PcDev, GoalAppPlatform.Pc, 20),
            new("the tablet is ticked with no entries and adds 0", both, Tablet, GoalAppPlatform.Phone, 0),
            new("an entry with no list counts on every counted device", [new GoalAppMatch(GoalAppMatchKind.Package, "com.google.android.youtube")], Tablet, GoalAppPlatform.Phone, 30),
            new("an empty list counts nowhere", [new GoalAppMatch(GoalAppMatchKind.Package, "com.google.android.youtube") { Devices = [] }], PhoneA, GoalAppPlatform.Phone, 0),
            new("a row hit by two entries of one device counts once", [new GoalAppMatch(GoalAppMatchKind.Package, "com.google.android.youtube") { Devices = [PhoneA] }, new GoalAppMatch(GoalAppMatchKind.Name, "YouTube") { Devices = [PhoneA, Tablet] }], PhoneA, GoalAppPlatform.Phone, 30),
            new("entries for other devices don't count here", [new GoalAppMatch(GoalAppMatchKind.Package, "com.google.android.youtube") { Devices = [Tablet] }, new GoalAppMatch(GoalAppMatchKind.Package, "com.other")], PhoneA, GoalAppPlatform.Phone, 10),
        ];
    }

    /// <summary>
    /// An older app holds the entries' device lists in Extra (it has no typed field), then rebuilds the entries (same kind and text, no Extra) and
    /// runs GoalUnknowns.Keep: the lists are back, and the bytes equal what the new app writes for the same entries.
    /// </summary>
    public sealed record OlderEditCase(string Name, (GoalAppMatchKind Kind, string Text, Guid[]? Devices)[] Old, (GoalAppMatchKind Kind, string Text)[] Rebuilt, (GoalAppMatchKind Kind, string Text, Guid[]? Devices)[] Expected);

    public static IReadOnlyList<OlderEditCase> OlderEditCases() =>
    [
        new("an edit that keeps kind and text keeps the lists",
            [(GoalAppMatchKind.Package, "com.a", [D1]), (GoalAppMatchKind.Website, "b.com", [D2, D3])], [(GoalAppMatchKind.Package, "com.a"), (GoalAppMatchKind.Website, "b.com")],
            [(GoalAppMatchKind.Package, "com.a", [D1]), (GoalAppMatchKind.Website, "b.com", [D2, D3])]),
        new("an edited text is a new entry with no list", [(GoalAppMatchKind.Package, "com.a", [D1])], [(GoalAppMatchKind.Package, "com.a2")], [(GoalAppMatchKind.Package, "com.a2", null)]),
        new("a reordered list keeps each entry's list", [(GoalAppMatchKind.Package, "com.a", [D1]), (GoalAppMatchKind.Website, "b.com", [D2])], [(GoalAppMatchKind.Website, "b.com"), (GoalAppMatchKind.Package, "com.a")],
            [(GoalAppMatchKind.Website, "b.com", [D2]), (GoalAppMatchKind.Package, "com.a", [D1])]),
        new("a removed entry's list goes with it", [(GoalAppMatchKind.Package, "com.a", [D1]), (GoalAppMatchKind.Website, "b.com", [D2])], [(GoalAppMatchKind.Website, "b.com")], [(GoalAppMatchKind.Website, "b.com", [D2])]),
        new("twins share the first twin's list (why one entry per kind and text is binding)",
            [(GoalAppMatchKind.Package, "com.a", [D1]), (GoalAppMatchKind.Package, "com.a", [D2])], [(GoalAppMatchKind.Package, "com.a"), (GoalAppMatchKind.Package, "com.a")],
            [(GoalAppMatchKind.Package, "com.a", [D1]), (GoalAppMatchKind.Package, "com.a", [D1])]),
    ];

    public sealed record DupCase(string Name, GoalAppMatch[] Input, GoalAppMatch[] Expected, bool SameList);

    public static IReadOnlyList<DupCase> DupCases()
    {
        GoalAppMatch A(Guid[]? devices) => new(GoalAppMatchKind.Package, "com.a") { Devices = devices };
        GoalAppMatch B(Guid[]? devices) => new(GoalAppMatchKind.Website, "b.com") { Devices = devices };
        return
        [
            new("no twins: the same list comes back", [A([D1]), B(null)], [A([D1]), B(null)], true),
            new("twins join their lists, first place kept", [A([D1]), B(null), A([D2, D1])], [A([D1, D2]), B(null)], false),
            new("a twin with no list makes the entry count everywhere", [A([D1]), A(null)], [A(null)], false),
            new("no list first, a list second: still everywhere", [A(null), A([D1])], [A(null)], false),
            new("an empty list and a list join to the list", [A([]), A([D1])], [A([D1])], false),
            new("same text, other kind: not twins", [A(null), new GoalAppMatch(GoalAppMatchKind.Name, "com.a")], [A(null), new GoalAppMatch(GoalAppMatchKind.Name, "com.a")], true),
            new("same kind, other case: not twins (the key is the exact text)", [A(null), new GoalAppMatch(GoalAppMatchKind.Package, "COM.A")], [A(null), new GoalAppMatch(GoalAppMatchKind.Package, "COM.A")], true),
        ];
    }

    // ---------------------------------------------------------------- writing

    public static string[] FileNames =>
    [
        "dr1-merge", "dr1-with", "dr1-resolve", "dr1-parts", "sr1-tracking", "sr1-rule-json", "sr1-counting", "sr1-writer",
        "st4-entry-json", "st4-counts-on", "st4-minutes", "st4-older-edit", "st4-dup-entry",
        "sr1-first-value", "sr1-entry-json", "dr1-gate", "dr1-main-changed", "st4-nowhere", "dr1-restore", "dr1-the-phones", "dr1-phones-changed", "st4-counting",
    ];

    private static JsonArray Ids(IEnumerable<Guid> ids) => new(ids.Select(id => (JsonNode?)id.ToString("D")).ToArray());

    private static string Word(SyncDeviceRoleKind kind) => kind.ToString().ToLowerInvariant();

    public static string GateWord(SyncDeviceRoleGateState state) => state switch
    {
        SyncDeviceRoleGateState.Open => "open",
        SyncDeviceRoleGateState.Waiting => "waiting",
        _ => "nothing",
    };

    private static GoalSourceRule ScreenRule(CountsOnCase c, GoalAppMatch match) =>
        new(Rule2, GoalSourceType.ScreenTime, Apps: [match], Devices: c.RuleDevices, AllDevices: c.AllDevices, CreatedOn: c.CreatedOn);

    /// <summary>Q1201: a stored screen-time entry of a device counts only while at least one of the rule's entries counts on that device.</summary>
    public sealed record StCountingCase(string Name, bool AllDevices, Guid[]? RuleDevices, GoalAppMatch[]? Entries, string? LegacyApp, GoalEntry[] Stored, double? ExpectedValue,
        GoalAppMatch[]? SecondEntries = null, bool OnlyAppInJson = false);

    public static IReadOnlyList<StCountingCase> StCountingCases()
    {
        GoalAppMatch Site(Guid[]? devices) => new(GoalAppMatchKind.Website, "youtube.com") { Devices = devices };
        GoalAppMatch Prog(Guid[]? devices) => new(GoalAppMatchKind.Process, "Code") { Devices = devices };
        GoalEntry Stored(Guid? device, double value) => device is Guid d
            ? GoalDerivedCases.Derived(GoalDerivedCases.GScreen, GoalEntrySource.ScreenTime, d, value, GoalDerivedCases.T(600))
            : new GoalEntry(Guid.Parse("66666666-0000-0000-0000-000000000777"), GoalDerivedCases.GScreen, Day, null, value, GoalEntrySource.ScreenTime, GoalDerivedCases.T(700));
        Guid[] both = [PcDev, PhoneA];
        return
        [
            new("no entry lists: both devices count", false, both, [Site(null)], null, [Stored(PcDev, 30), Stored(PhoneA, 20)], 50),
            new("the only entry is limited to the phone: the PC's stored minutes stop counting", false, both, [Site([PhoneA])], null, [Stored(PcDev, 30), Stored(PhoneA, 20)], 20),
            new("one entry per device: both devices still count", false, both, [Site([PhoneA]), Prog([PcDev])], null, [Stored(PcDev, 30), Stored(PhoneA, 20)], 50),
            new("one entry with no list keeps both devices", false, both, [Site([PhoneA]), Prog(null)], null, [Stored(PcDev, 30), Stored(PhoneA, 20)], 50),
            new("the only entry names a device the rule does not count: nothing counts", false, both, [Site([Tablet])], null, [Stored(PcDev, 30), Stored(PhoneA, 20)], null),
            new("an empty list counts nowhere", false, both, [Site([])], null, [Stored(PcDev, 30), Stored(PhoneA, 20)], null),
            new("an all-devices rule: only the listed device's minutes", true, null, [Site([PcDev])], null, [Stored(PcDev, 30), Stored(PhoneA, 20)], 30),
            new("a rule written before entry lists (one app text) decides by the rule alone", false, both, null, "youtube.com", [Stored(PcDev, 30), Stored(PhoneA, 20)], 50),
            new("an older app's no-device entry never beats the derived ones", false, both, [Site([PhoneA])], null, [Stored(PcDev, 30), Stored(PhoneA, 20), Stored(null, 15)], 20),

            // SHOULD-3 of the SR1-P2 review: the branches the first list did not reach.
            new("a rule with no app and no apps decides by the rule alone (the 'no entry list' branch)", false, both, null, null, [Stored(PcDev, 30), Stored(PhoneA, 20)], 50),
            new("raw JSON with only app (no apps): read as one guessed entry, so both devices count", false, both, null, "youtube.com", [Stored(PcDev, 30), Stored(PhoneA, 20)], 50, OnlyAppInJson: true),
            new("two rules on one goal: the PC counts through the second one", false, both, [Site([PhoneA])], null, [Stored(PcDev, 30), Stored(PhoneA, 20)], 50, SecondEntries: [Prog(null)]),
            new("two rules on one goal, both limited to the phone: the PC's minutes stop counting", false, both, [Site([PhoneA])], null, [Stored(PcDev, 30), Stored(PhoneA, 20)], 20, SecondEntries: [Prog([PhoneA])]),
            new("a stored entry of a device the entry names but the rule does not count: nothing counts", false, both, [Site([Tablet])], null, [Stored(PcDev, 30), Stored(PhoneA, 20), Stored(Tablet, 40)], null),
            new("filter order: the device filter runs first, so an older no-device entry survives when every device was excluded", false, both, [Site([PhoneA])], null, [Stored(PcDev, 30), Stored(null, 15)], 15),
        ];
    }

    private static Goal StCountingGoal(StCountingCase c)
    {
        var rules = new List<GoalSourceRule>
        {
            new(Rule2, GoalSourceType.ScreenTime, App: c.LegacyApp, Apps: c.Entries, ScreenDirection: GoalDirection.AtMost, Devices: c.RuleDevices, AllDevices: c.AllDevices, CreatedOn: PcDev),
        };
        if (c.SecondEntries is not null)
        {
            rules.Add(new GoalSourceRule(Guid.Parse("88888888-0000-0000-0000-000000000022"), GoalSourceType.ScreenTime, Apps: c.SecondEntries, ScreenDirection: GoalDirection.AtMost,
                Devices: c.RuleDevices, AllDevices: c.AllDevices, CreatedOn: PcDev));
        }

        return GoalDerivedCases.GoalOf(GoalDerivedCases.GScreen, GoalKind.Time, new GoalTarget(GoalPeriod.Day, 60, GoalUnit.Minutes, GoalDirection.AtMost), [.. rules]);
    }

    /// <summary>The goal as the case gives it to a reader: the JSON of <see cref="StCountingGoalOf"/>, and for <c>OnlyAppInJson</c> with every rule's "apps" taken out (an older writer).</summary>
    public static Goal StCountingGoalRead(StCountingCase c) =>
        JsonSerializer.Deserialize<Goal>(StCountingGoalJson(c)!.ToJsonString(), SyncJson.Options)!;

    public static JsonNode? StCountingGoalJson(StCountingCase c)
    {
        JsonNode? json = N(StCountingGoal(c));
        if (c.OnlyAppInJson)
        {
            foreach (JsonNode? rule in json!["sources"]!.AsArray())
            {
                rule!.AsObject().Remove("apps");
            }
        }

        return json;
    }

    public static Goal StCountingGoalOf(StCountingCase c) => StCountingGoal(c);

    private static GoalSourceRule OlderHeld((GoalAppMatchKind Kind, string Text, Guid[]? Devices)[] entries)
    {
        // What an older app holds: no typed device list, the list in Extra.
        List<GoalAppMatch> apps = entries.Select(entry =>
        {
            GoalAppMatch match = new(entry.Kind, entry.Text);
            if (entry.Devices is not null)
            {
                var extra = new GoalUnknownFields { ["devices"] = JsonSerializer.SerializeToElement(entry.Devices, SyncJson.Options) };
                match = match with { Extra = extra };
            }

            return match;
        }).ToList();
        return new GoalSourceRule(Rule2, GoalSourceType.ScreenTime, Apps: apps, AllDevices: true);
    }

    public static string OlderEditResult(OlderEditCase c)
    {
        GoalSourceRule old = OlderHeld(c.Old);
        GoalSourceRule rebuilt = old with { Apps = c.Rebuilt.Select(entry => new GoalAppMatch(entry.Kind, entry.Text)).ToList() };
        return S(GoalUnknowns.Keep(old, rebuilt).Apps);
    }

    public static string NewAppWrites((GoalAppMatchKind Kind, string Text, Guid[]? Devices)[] entries) =>
        S(entries.Select(entry => new GoalAppMatch(entry.Kind, entry.Text) { Devices = entry.Devices }).ToList());

}
