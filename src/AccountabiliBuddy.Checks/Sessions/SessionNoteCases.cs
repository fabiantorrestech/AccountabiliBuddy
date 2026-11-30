using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.Checks.Sessions;

/// <summary>
/// AR1a parity tables, area "ar1a" (ADR 87): session notes merge (merge.json), which notes a device's own session shows (between.json) and
/// what a file's notes are cleaned to (clean.json). The cases are written here by hand, once; the C# checks (SessionNoteChecks) assert Core's
/// SessionNoteRules against them, and the Kotlin checks (Ar1aCheck) read the same files against the phone's twin, comparing the notes as the
/// wire writes them (names, order, times). Times are minutes after the fixed now, 2026-11-13 12:00 UTC.
/// </summary>
internal static class SessionNoteCases
{
    private const string Area = "ar1a";
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static readonly DateTimeOffset Now = new(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);

    public static readonly Guid DevA = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
    public static readonly Guid DevB = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");
    public static readonly Guid Profile = Guid.Parse("cccccccc-0000-0000-0000-00000000000c");

    public static Guid Id(int n) => Guid.Parse($"d0d0d0d0-0000-0000-0000-{n:D12}");

    public static DateTimeOffset T(int minutes) => Now.AddMinutes(minutes);

    public const int Day = 24 * 60;

    /// <summary>A live note: written at <paramref name="at"/>, edited at <paramref name="edited"/> (minutes from now).</summary>
    public static SyncSessionNote N(int n, string text, int at, int edited, Guid by, int? session = null) =>
        new(Id(n), text, T(at), session is int s ? T(s) : null, session is null ? null : Profile, by, T(edited));

    /// <summary>A tombstone: written at <paramref name="at"/>, deleted at <paramref name="deleted"/>.</summary>
    public static SyncSessionNote X(int n, int at, int deleted, Guid by) =>
        new(Id(n), null, T(at), null, null, by, T(deleted), T(deleted));

    public sealed record MergeCase(string Name, int NowMinutes, SyncSessionNote[] A, SyncSessionNote[] B);

    public sealed record BetweenCase(string Name, Guid Self, int From, int To, SyncSessionNote[] Notes);

    public sealed record CleanCase(string Name, string RawJson);

    private static readonly SyncSessionNote Old = N(1, "first", -300, -300, DevA, -320);
    private static readonly SyncSessionNote Newer = Old with { Text = "first, edited", EditedAt = T(-100) };

    /// <summary>Times captured with an offset and 100 ns ticks (a note typed on a PC whose phase start carried the local offset): the wire writes them in UTC.</summary>
    public static readonly SyncSessionNote Offset = new(
        Id(40), "typed in Chicago", new DateTimeOffset(2026, 11, 13, 4, 15, 0, TimeSpan.FromHours(-6)).AddTicks(1234567),
        new DateTimeOffset(2026, 11, 13, 4, 0, 0, TimeSpan.FromHours(-6)).AddTicks(1), Profile, DevA,
        new DateTimeOffset(2026, 11, 13, 5, 30, 0, TimeSpan.FromHours(-6)).AddTicks(7654321));

    public static readonly MergeCase[] Merges =
    [
        new("times with a non-UTC offset and sub-millisecond ticks are written in UTC", 0, [Offset], [Offset with { Id = Id(41), Text = "typed with +05:30", At = Offset.At.ToOffset(TimeSpan.FromMinutes(330)).AddTicks(10), EditedAt = Offset.EditedAt.ToOffset(TimeSpan.FromMinutes(330)) }]),
        new("the newer edit wins (A holds the old)", 0, [Old], [Newer]),
        new("the newer edit wins (B holds the old): the same result", 0, [Newer], [Old]),
        new("a tombstone newer than the edit removes the note's text", 0, [Newer], [X(1, -300, -50, DevB)]),
        new("a tombstone wins over an older edit (the other way round)", 0, [X(1, -300, -50, DevB)], [Newer]),
        new("an edit newer than the tombstone brings the note back", 0, [X(1, -300, -200, DevB)], [Newer]),
        new("a tombstone and an edit at the same time: the deletion wins", 0, [Old with { EditedAt = T(-60) }], [X(1, -300, -60, DevB)]),
        new("two devices' different notes both stay, oldest first", 0, [N(2, "from B", -200, -200, DevB, -210)], [N(1, "from A", -300, -300, DevA, -310)]),
        new("a tombstone 29 days old is kept", 0, [X(1, -29 * Day, -29 * Day, DevA)], []),
        new("a tombstone 31 days old is kept (the note is inside its 90 days, N1)", 0, [X(1, -31 * Day, -31 * Day, DevA)], []),
        new("a note 89 days old stays", 0, [N(1, "old but in", -89 * Day, -89 * Day, DevA)], [N(2, "fresh", -10, -10, DevB)]),
        new("a note 91 days old goes with its edit", 0, [N(1, "too old", -91 * Day, -10, DevA)], [N(2, "fresh", -10, -10, DevB)]),
        new("an edit stamp 2 hours ahead is taken as 2 minutes ahead", 0, [Old with { EditedAt = T(1) }], [Old with { Text = "far ahead", EditedAt = T(120) }]),
        new("a deletion stamp 2 hours ahead is taken as 2 minutes ahead", 0, [Old], [X(1, -300, 120, DevB)]),
        new("an equal stamp with different text: the fields decide, the same whichever list is first", 0, [Old with { Text = "alpha" }], [Old with { Text = "beta" }]),
        new("an equal stamp with different text, lists swapped", 0, [Old with { Text = "beta" }], [Old with { Text = "alpha" }]),
        new("nothing on either side", 0, [], []),
    ];

    public static readonly BetweenCase[] Betweens =
    [
        new("only this device's notes in range, oldest first", DevA, -100, 100, [N(2, "second", 10, 10, DevA), N(1, "first", -10, -10, DevA)]),
        new("another device's note in the same hour never shows", DevA, -100, 100, [N(1, "mine", 0, 0, DevA), N(2, "from the other PC", 5, 5, DevB)]),
        new("a note with no writing device yet is this device's own", DevA, -100, 100, [N(1, "old note", 0, 0, Guid.Empty)]),
        new("outside the range stays out, the ends count", DevA, 0, 50, [N(1, "before", -1, -1, DevA), N(2, "start", 0, 0, DevA), N(3, "end", 50, 50, DevA), N(4, "after", 51, 51, DevA)]),
        new("a tombstone shows nothing", DevA, -100, 100, [X(1, 0, 10, DevA), N(2, "kept", 20, 20, DevA)]),
        new("this device has no notes: nothing", DevA, -100, 100, [N(1, "theirs", 0, 0, DevB)]),
    ];

    private static string Raw(params string[] entries) => "[" + string.Join(",", entries) + "]";

    private const string GoodId = "d0d0d0d0-0000-0000-0000-000000000001";
    private const string DevAText = "aaaaaaaa-0000-0000-0000-00000000000a";

    private static string Entry(string? id = GoodId, string? text = "a line", string? at = "2026-11-13T10:00:00+00:00", string? by = DevAText, string? edited = "2026-11-13T10:00:00+00:00", string? deleted = null, string? session = null, string? profile = null)
    {
        var parts = new List<string>();
        if (id is not null) parts.Add($"\"id\":\"{id}\"");
        if (text is not null) parts.Add($"\"text\":\"{text}\"");
        if (at is not null) parts.Add($"\"at\":\"{at}\"");
        if (session is not null) parts.Add($"\"sessionStart\":\"{session}\"");
        if (profile is not null) parts.Add($"\"profileId\":\"{profile}\"");
        if (by is not null) parts.Add($"\"by\":\"{by}\"");
        if (edited is not null) parts.Add($"\"editedAt\":\"{edited}\"");
        if (deleted is not null) parts.Add($"\"deletedAt\":\"{deleted}\"");
        return "{" + string.Join(",", parts) + "}";
    }

    public static readonly CleanCase[] Cleans =
    [
        new("a good note stays as written", Raw(Entry(session: "2026-11-13T09:30:00+00:00", profile: "cccccccc-0000-0000-0000-00000000000c"))),
        new("no id: left out", Raw(Entry(id: null), Entry(id: "d0d0d0d0-0000-0000-0000-000000000002"))),
        new("no writing device: left out", Raw(Entry(by: null))),
        new("the empty id: left out", Raw(Entry(id: "00000000-0000-0000-0000-000000000000"))),
        new("a live note with no text: left out", Raw(Entry(text: null))),
        new("a live note with blank text: left out", Raw(Entry(text: "   "))),
        new("no written time: left out", Raw(Entry(at: null))),
        new("no edit time: left out", Raw(Entry(edited: null))),
        new("a time that is not a time: that entry only", Raw(Entry(at: "yesterday"), Entry(id: "d0d0d0d0-0000-0000-0000-000000000003"))),
        new("an entry that is not an object is skipped", "[1,\"x\"," + Entry() + "]"),
        new("a tombstone carries no text or session even when the file had them", Raw(Entry(deleted: "2026-11-13T11:00:00+00:00", session: "2026-11-13T09:30:00+00:00", profile: "cccccccc-0000-0000-0000-00000000000c"))),
        new("a tombstone with no text is fine", Raw(Entry(text: null, deleted: "2026-11-13T11:00:00+00:00"))),
        new("times with an offset and 7-digit fractions read as the same instants", Raw(Entry(at: "2026-11-13T04:15:00.1234567-06:00", edited: "2026-11-13T05:30:00.7654321-06:00", session: "2026-11-13T04:00:00.0000001-06:00", profile: "cccccccc-0000-0000-0000-00000000000c"))),
        new("an upper-case id and device read as lower case", Raw(Entry(id: "D0D0D0D0-0000-0000-0000-00000000000F", by: "AAAAAAAA-0000-0000-0000-00000000000A"))),
    ];

    public static JsonNode? Node(IEnumerable<SyncSessionNote> notes) => JsonSerializer.SerializeToNode(notes.ToList(), SyncJson.Options);

    public static List<SyncSessionNote> Merged(MergeCase c) =>
        SessionNoteRules.Merge(c.A, c.B, T(c.NowMinutes));

    /// <summary>The raw notes array as a sync file carries it, read by the real file reader (lenient) and cleaned as it opens.</summary>
    public static List<SyncSessionNote> CleanedFromFile(string rawArray)
    {
        SyncFile? file = JsonSerializer.Deserialize<SyncFile>($"{{\"formatVersion\":1,\"sessionNotes\":{rawArray}}}", SyncJson.Options);
        return file?.SessionNotes is null ? [] : SessionNoteRules.Clean(file.SessionNotes);
    }

}
