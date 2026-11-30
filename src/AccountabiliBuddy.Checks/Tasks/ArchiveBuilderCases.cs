using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// AR1-fix parity fixtures, area "ar1": the Archive's rows (Core ArchiveBuilder.Build) over the worlds of ArchiveWorld; the phone's
/// ArchiveBuilder.build must make the same rows (id, title, times, source, device, steps, sort, what each offers) and the same
/// Recently deleted lines.
/// </summary>
internal static class ArchiveBuilderCases
{
    private const string Area = "ar1";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private static JsonNode? N<TValue>(TValue value) => JsonNode.Parse(JsonSerializer.Serialize(value, SyncJson.Options));

    private static string Time(DateTimeOffset? at) => at is null ? string.Empty : at.Value.ToString("o", CultureInfo.InvariantCulture);

    // ---- AR1c: the Archive's notes (ArchiveBuilder.Build's Notes, AR1b) over the same made-up notes the phone's twin gets ----

    private static SyncSessionNote Note(int n, string? text, string at, Guid by, string? deleted = null) =>
        new(ArchiveWorld.Id(n), deleted is null ? text : null, ArchiveWorld.T(at), null, null, by, ArchiveWorld.T(deleted ?? at), deleted is null ? null : ArchiveWorld.T(deleted));

    public sealed record NotesCase(string Name, SyncSessionNote[] Notes, Guid Self, Dictionary<Guid, string>? Names);

    public static readonly NotesCase[] NoteCases = BuildNoteCases();

    private static NotesCase[] BuildNoteCases()
    {
        Guid a = ArchiveWorld.A, b = ArchiveWorld.B, gone = ArchiveWorld.Id(999);
        SyncSessionNote[] notes =
        [
            Note(501, "typed on A", "2026-11-12T09:00:00+00:00", a),
            Note(502, "typed on B", "2026-11-12T10:00:00+00:00", b),
            Note(503, "typed on a removed device", "2026-11-12T11:00:00+00:00", gone),
            Note(504, "old and unstamped", "2026-11-12T08:00:00+00:00", Guid.Empty),
            Note(505, "deleted", "2026-11-12T12:00:00+00:00", b, deleted: "2026-11-12T12:30:00+00:00"),
        ];
        var names = new Dictionary<Guid, string> { [a] = "Work PC", [b] = "Home PC" };
        return
        [
            new("every device's live note shows, a deleted one does not; seen from A", notes, a, names),
            new("the same notes seen from B, marked from its side", notes, b, names),
            new("a removed device's note says its last known name", notes, a, new Dictionary<Guid, string> { [gone] = "Old laptop" }),
            new("no names known: another device", notes, a, null),
            new("no notes given", [], a, names),
            new("two notes at the same time are ordered by id", [Note(520, "second id", "2026-11-12T09:00:00+00:00", a), Note(510, "first id", "2026-11-12T09:00:00+00:00", b)], a, names),
            new("a live note with only blank text is left out", [Note(530, "   ", "2026-11-12T09:00:00+00:00", a), Note(531, "kept", "2026-11-12T09:30:00+00:00", a)], a, names),
            new("a device with a blank name reads another device", [Note(540, "from a nameless one", "2026-11-12T09:00:00+00:00", b)], a, new Dictionary<Guid, string> { [b] = "  " }),
        ];
    }

    public static JsonObject NotesExpected(ArchiveRows rows) => new()
    {
        ["notes"] = new JsonArray(rows.Notes.Select(row => (JsonNode)new JsonObject
        {
            ["id"] = row.Id.ToString("D"),
            ["text"] = row.Text,
            ["at"] = Time(row.At),
            ["by"] = row.By.ToString("D"),
            ["deviceName"] = row.DeviceName ?? string.Empty,
            ["fromOther"] = row.FromOther,
            ["fromText"] = row.FromText ?? string.Empty,
        }).ToArray()),
    };

    public static JsonObject InputJson(ArchiveInput input) => new()
    {
        ["own"] = N(input.Own),
        ["received"] = new JsonArray(input.Received.Select(device => (JsonNode)new JsonObject
        {
            ["deviceId"] = device.DeviceId.ToString("D"),
            ["name"] = device.Name,
            ["entries"] = N(device.Entries),
        }).ToArray()),
        ["kept"] = N(input.Kept),
        ["settled"] = N(input.Settled),
        ["lists"] = new JsonObject { ["tasks"] = N(input.Lists.Tasks), ["labels"] = N(input.Lists.Labels), ["views"] = N(input.Lists.Views), ["log"] = N(input.Lists.Log) },
        ["now"] = Time(input.Now),
        ["running"] = new JsonArray((input.Running ?? new HashSet<Guid>()).OrderBy(id => id.ToString("D"), StringComparer.Ordinal).Select(id => (JsonNode)JsonValue.Create(id.ToString("D"))!).ToArray()),
    };

    public static JsonObject Expected(ArchiveRows rows) => new()
    {
        ["tasks"] = new JsonArray(rows.Tasks.Select(row => (JsonNode)new JsonObject
        {
            ["id"] = row.Id.ToString("D"),
            ["title"] = row.Title,
            ["doneAt"] = Time(row.DoneAt),
            ["sessionStart"] = Time(row.SessionStart),
            ["outside"] = row.Outside,
            ["source"] = row.Source.ToString(),
            ["deviceId"] = row.DeviceId?.ToString("D") ?? string.Empty,
            ["deviceName"] = row.DeviceName ?? string.Empty,
            ["categoryId"] = row.CategoryId?.ToString("D") ?? string.Empty,
            ["category"] = row.Category ?? string.Empty,
            ["categoryColor"] = row.CategoryColor ?? string.Empty,
            ["steps"] = new JsonArray(row.Steps.Select(step => (JsonNode)new JsonObject
            {
                ["id"] = step.Id.ToString("D"),
                ["title"] = step.Title,
                ["doneAt"] = Time(step.DoneAt),
            }).ToArray()),
            ["sort"] = Time(row.Sort),
            ["canTick"] = row.CanTick,
            ["canDelete"] = row.CanDelete,
            ["canEdit"] = row.CanEdit,
        }).ToArray()),
        ["deleted"] = new JsonArray(rows.Deleted.Select(row => (JsonNode)new JsonObject
        {
            ["id"] = row.Id.ToString("D"),
            ["title"] = row.Title,
            ["deletedAt"] = Time(row.DeletedAt),
            ["source"] = row.Source.ToString(),
            ["deviceName"] = row.DeviceName ?? string.Empty,
            ["entryId"] = row.EntryId?.ToString("D") ?? string.Empty,
            ["canRestore"] = row.CanRestore,
        }).ToArray()),
    };
}
