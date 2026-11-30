using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.Checks.Sessions;

/// <summary>
/// LU1-fix parity tables, area "lu1": the "listen fast" rule (listening.json) and the future-stamp clamp (clamp.json). The cases and their expected
/// answers are written here by hand, once: the C# checks (LunchChecks) assert the Core rule against them and the same file is read by the Kotlin
/// checks (Lu1Check) against the phone's twin, so neither side's expected values come from its own rule. Times are minutes after
/// 2026-11-13 00:00 UTC (a Friday; local time = UTC in the checks).
/// </summary>
internal static class LunchCases
{
    private const string Area = "lu1";
    private static readonly DateTimeOffset Day = new(2026, 11, 13, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>A lunch as (start, end, edited) in minutes; edited null = no stamp.</summary>
    public readonly record struct L(int Start, int End, int? Edited = null);

    public sealed record Listen(string Name, int Now, L? Own, L?[] Received, (int Start, int End)[] Planned, bool Workday, bool Expected);

    public sealed record Clamp(string Name, int Now, L Lunch, int? ExpectedEdited);

    static int H(int hours, int minutes = 0) => hours * 60 + minutes;

    public static readonly Listen[] Listening =
    [
        new("idle long before the lead", H(10), null, [], [(H(12), H(14))], true, false),
        new("idle just before the lead", H(10, 59), null, [], [(H(12), H(14))], true, false),
        new("busy at the lead", H(11), null, [], [(H(12), H(14))], true, true),
        new("busy inside the window", H(13), null, [], [(H(12), H(14))], true, true),
        new("idle at the window end", H(14), null, [], [(H(12), H(14))], true, false),
        new("idle with no planned lunch", H(13), null, [], [], true, false),
        new("a lunch taken and over is not expected again", H(13), new(H(12), H(12, 30)), [], [(H(12), H(14))], true, false),
        new("own lunch running is busy", H(12, 10), new(H(12), H(12, 30)), [], [(H(12), H(14))], true, true),
        new("own lunch running outside any window is busy", H(9, 10), new(H(9), H(10)), [], [], true, true),
        new("a lunch running in a received file is busy, no plan", H(9, 5), null, [null, new(H(9), H(10))], [], true, true),
        new("a received lunch that is over is not busy", H(10, 5), null, [new(H(9), H(10))], [], true, false),
        new("a received lunch not started yet is not busy", H(8), null, [new(H(9), H(10))], [], true, false),
        new("a lunch a minute ahead (a clock a little ahead) counts as running", H(8, 59), null, [new(H(9), H(10))], [], true, true),
        new("not a workday: the planned window is not listened for", H(13), null, [], [(H(12), H(14))], false, false),
        new("not a workday: the hour before the window is not listened for", H(11, 30), null, [], [(H(12), H(14))], false, false),
        new("not a workday: a running lunch in a received file still is", H(9, 5), null, [new(H(9), H(10))], [], false, true),
        new("not a workday: an own lunch running still is", H(9, 5), new(H(9), H(10)), [], [], false, true),
        new("a received end past the longest lunch counts as that limit: running just before", H(10, 59), null, [new(H(9), H(15))], [], true, true),
        new("a received end past the longest lunch counts as that limit: over at the limit", H(11), null, [new(H(9), H(15))], [], true, false),
        new("an own end past the longest lunch counts as that limit too", H(11, 30), new(H(9), H(15)), [], [], true, false),
    ];

    public static readonly Clamp[] Clamps =
    [
        new("a far-future edit stamp is held to now", H(12), new(H(12), H(13), H(17)), H(12)),
        new("a stamp within the tolerance stays", H(12), new(H(12), H(13), H(12, 1)), H(12, 1)),
        new("a stamp exactly at the tolerance stays", H(12), new(H(12), H(13), H(12, 2)), H(12, 2)),
        new("a stamp a minute past the tolerance is held to now", H(12), new(H(12), H(13), H(12, 3)), H(12)),
        new("a far-future start with no stamp gets now", H(12), new(H(15), H(16)), H(12)),
        new("a past lunch stays as it is", H(12), new(H(12) - 10, H(12) + 10, H(12) - 5), H(12) - 5),
        new("a past lunch with no stamp stays unstamped", H(12), new(H(12) - 10, H(12) + 10), null),
    ];

    static DateTimeOffset T(int minutes) => Day.AddMinutes(minutes);

    public static SyncLunch ToLunch(L lunch) => new(T(lunch.Start), T(lunch.End), lunch.Edited is int edited ? T(edited) : null);

    public static bool Listens(Listen c) =>
        LunchListening.IsListening(T(c.Now), T(c.Now).DateTime, c.Own is L own ? ToLunch(own) : null,
            c.Received.Select(r => r is L l ? ToLunch(l) : null), c.Planned.Select(w => new LocalWindow(T(w.Start).DateTime, T(w.End).DateTime)), c.Workday);

    public static int? ClampedEdited(Clamp c) => LunchListening.ClampFuture(ToLunch(c.Lunch), T(c.Now)).EditedAt is DateTimeOffset at ? (int)(at - Day).TotalMinutes : null;

    static JsonNode? Node(L? lunch) => lunch is L l ? new JsonObject { ["start"] = l.Start, ["end"] = l.End, ["edited"] = l.Edited } : null;

}
