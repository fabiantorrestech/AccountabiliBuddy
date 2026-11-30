using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// LB1a parity fixtures, area "lb1" (ADR 89, device-only labels and tags): the PC's Core rules as JSON for the phone's Kotlin twins.
/// label-merge = TaskLabelMerge.Merge with "Only on" (each scenario both ways and again); tag-scope-merge = TagScopeMerge.Merge;
/// visibility = TaskScopes.IsVisible / IsShared / Effective, and the tag and label ids; with-hidden = WithHiddenTags / WithHiddenLabel;
/// label-add, label-set-only-on, check-name, tag-scope-edits = the edits; clean-labels, clean-tag-scopes = a file's part read and cleaned
/// as SyncFileCodec does (lenient read, then WithCleanTaskParts) and written again; search = TaskSearch.MatchingTaskIds with the visibility
/// tests. Times are minutes after the fixed now, 2026-11-13 12:00 UTC.
/// </summary>
internal static class DeviceOnlyLabelCases
{
    private const string Area = "lb1";
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static JsonSerializerOptions O => SyncJson.Options;

    public static readonly DateTimeOffset Now = new(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);

    public static readonly Guid DevA = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
    public static readonly Guid DevB = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");
    public static readonly Guid DevC = Guid.Parse("cccccccc-0000-0000-0000-00000000000c");
    public static readonly Guid DevD = Guid.Parse("dddddddd-0000-0000-0000-00000000000d");

    public static DateTimeOffset T(int minutes) => Now.AddMinutes(minutes);

    public static TaskFieldStamp St(int minutes, Guid by) => new(T(minutes), by);

    public static string S<TValue>(TValue value) => JsonSerializer.Serialize(value, O);

    public static JsonNode? N<TValue>(TValue value) => JsonNode.Parse(S(value));

    public static TaskLabel Work(int edited = -600) => new(TaskLabel.IdFor("Work"), "Work", "#2F6BEA", 1, T(edited));

    public static SyncTaskLabel L(TaskLabel label) => new(label);

    public static SyncTagScope Scope(string name, int edited, params Guid[] devices) => new(TaskScopes.TagIdFor(name), name, devices, T(edited));

    public static SyncTagScope Gone(string name, int edited, int deleted) => Scope(name, edited, DevA).Deleted(T(deleted));

    public static string Dev(IEnumerable<Guid>? ids) => ids is null ? "null" : "[" + string.Join(",", ids.Select(id => id.ToString("D")[..2])) + "]";

    // ---------------------------------------------------------------- label-merge

    /// <summary>The label-merge scenarios: name, held, incoming, minutes from now.</summary>
    public static readonly (string Name, SyncTaskLabel[] Held, SyncTaskLabel[] Incoming, int At)[] LabelMerges =
    [
        ("OnlyOn survives a newer whole-label edit made without the stamp",
            [L(Work(-200) with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA), EditedAt = T(-100) })],
            [L(Work(-50) with { Color = "#E0322C" })], 0),
        ("a stamped make-shared beats an older stamped list",
            [L(Work(-100) with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) })],
            [L(Work(-50) with { OnlyOn = null, OnlyOnStamp = St(-50, DevB) })], 0),
        ("two devices' same-name device-only: the later stamped list (the join) wins, both devices in it",
            [L(Work(-100) with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) })],
            [L(Work(-50) with { OnlyOn = [DevA, DevB], OnlyOnStamp = St(-50, DevB) })], 0),
        ("the later choice sits on the older copy of the label",
            [L(Work(-10) with { Name = "Work (pc)", OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) })],
            [L(Work(-60) with { OnlyOn = [DevB], OnlyOnStamp = St(-60, DevB) })], 0),
        ("the same time: the later device id",
            [L(Work(-100) with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) })],
            [L(Work(-100) with { OnlyOn = [DevB], OnlyOnStamp = St(-100, DevB) })], 0),
        ("the same time and device: the later list text",
            [L(Work(-100) with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevB) })],
            [L(Work(-100) with { OnlyOn = [DevC], OnlyOnStamp = St(-100, DevB) })], 0),
        ("shared against a list at the same time and device",
            [L(Work(-100) with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevB) })],
            [L(Work(-100) with { OnlyOn = null, OnlyOnStamp = St(-100, DevB) })], 0),
        ("a far-future stamp counts as 2 minutes ahead",
            [L(Work(-100) with { OnlyOn = [DevC], OnlyOnStamp = St(60 * 24 * 30, DevB), EditedAt = T(-100) })],
            [L(Work(-100) with { OnlyOn = [DevA], OnlyOnStamp = St(1, DevA), EditedAt = T(1) })], 0),
        ("a list in another order or with repeats is the same list",
            [L(Work(-100) with { OnlyOn = [DevB, DevA, DevA], OnlyOnStamp = St(-100, DevA) })],
            [L(Work(-100) with { OnlyOn = [DevA, DevB], OnlyOnStamp = St(-100, DevA) })], 0),
        ("an unstamped list on a newer record is not taken over a stamped one",
            [L(Work(-100) with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) })],
            [L(Work(-10) with { OnlyOn = [DevC] })], 0),
        ("an unstamped list alone: the newest record decides (no stamp, no field of its own)",
            [L(Work(-100) with { OnlyOn = [DevA] })],
            [L(Work(-50))], 0),
        ("a revived label is shared, stamped at the revive, over an old stale list",
            [L(Work(-100) with { OnlyOn = null, OnlyOnStamp = St(-100, DevB), EditedAt = T(-100) })],
            [L((Work(-400) with { OnlyOn = [DevA], OnlyOnStamp = St(-300, DevA) }))], 0),
        ("a tombstone newer than the edit deletes it; it keeps the stamp, not the list",
            [L(Work(-100) with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) })],
            [L((Work(-100) with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) }).Deleted(T(-10)))], 0),
        ("a stale live copy with a list never revives a tombstone",
            [L((Work(-100) with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) }).Deleted(T(-10)))],
            [L(Work(-400) with { OnlyOn = [DevB], OnlyOnStamp = St(-300, DevB) })], 0),
        ("rings on and only on are chosen on their own, by their own stamps",
            [L(Work(-100) with { RingOn = [DevA], RingOnStamp = St(-100, DevA), OnlyOn = [DevA], OnlyOnStamp = St(-300, DevA) })],
            [L(Work(-50) with { RingOn = [DevB], RingOnStamp = St(-200, DevB), OnlyOn = [DevB], OnlyOnStamp = St(-60, DevB) })], 0),
        ("labels only one list has are all kept; each keeps its own list",
            [L(Work(-100) with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) })],
            [L(new TaskLabel(TaskLabel.IdFor("Home"), "Home", "#E0322C", 2, T(-100)))], 0),
        ("both empty", [], [], 0),
    ];

    public static List<SyncTaskLabel> MergedLabels(IEnumerable<SyncTaskLabel> a, IEnumerable<SyncTaskLabel> b, int at) => TaskLabelMerge.Merge(a, b, T(at));

    // ---------------------------------------------------------------- tag-scope-merge

    public static readonly (string Name, SyncTagScope[] Held, SyncTagScope[] Incoming, int At)[] ScopeMerges =
    [
        ("the newer scope wins", [Scope("Work", -100, DevA)], [Scope("work", -50, DevA, DevB)], 0),
        ("a tombstone newer than the edit makes the tag shared; it holds no name or devices", [Scope("Work", -100, DevA)], [Scope("Work", -100, DevA).Deleted(T(-10))], 0),
        ("an edit newer than the tombstone brings the scope back", [Scope("Work", -5, DevB)], [Scope("Work", -100, DevA).Deleted(T(-10))], 0),
        ("a tombstone and an edit at the same time: the deletion wins", [Scope("Work", -10, DevB)], [Scope("Work", -100, DevA).Deleted(T(-10))], 0),
        ("two tags both stay, in id order", [Scope("Work", -100, DevA)], [Scope("Gym", -100, DevB)], 0),
        ("a tombstone 29 days old is kept", [Scope("Work", -100, DevA).Deleted(T(-29 * 24 * 60))], [], 0),
        ("a tombstone 31 days old goes", [Scope("Work", -100, DevA).Deleted(T(-31 * 24 * 60))], [], 0),
        ("a time 2 hours ahead is taken as 2 minutes ahead", [Scope("Work", 120, DevA)], [Scope("Work", 1, DevB)], 0),
        ("different lists made at once on two devices: the newest list wins whole", [Scope("Work", -20, DevA)], [Scope("Work", -10, DevB)], 0),
        ("the same time: the later fields", [Scope("Work", -10, DevA)], [Scope("Work", -10, DevB)], 0),
        ("nothing on either side", [], [], 0),
    ];

    // ---------------------------------------------------------------- visibility

    public sealed record VisCase(string Name, Guid[]? OnlyOn, Guid Self, Guid[] Removed);

    public static readonly VisCase[] Visibilities =
    [
        new("no list is shared and shown everywhere", null, DevB, []),
        new("an empty list is shared", [], DevB, []),
        new("a list shows on the devices in it", [DevA], DevA, []),
        new("a list hides on the others", [DevA], DevB, []),
        new("shared by two devices: shown on each of them", [DevA, DevB], DevB, []),
        new("shared by two devices: hidden on a third", [DevA, DevB], DevC, []),
        new("a device not seen yet stays hidden", [DevC], DevB, []),
        new("every device in the list removed: shared at display", [DevA], DevB, [DevA]),
        new("one of two removed: the other still holds it", [DevA, DevD], DevB, [DevD]),
        new("one of two removed: still shown on the one left", [DevA, DevD], DevA, [DevD]),
        new("a device with no id shows everything", [DevA], Guid.Empty, []),
        new("empty and repeated ids tidied", [DevA, DevA, Guid.Empty], DevB, []),
        new("only the empty id is no list", [Guid.Empty], DevB, []),
    ];

    public static readonly string[] TagNames = ["Work", "work ", " Home", "İstanbul", "ΣΑΣ", "日本語", "a b", "𐐀"];

    // ---------------------------------------------------------------- with-hidden

    public sealed record HiddenTagCase(string Name, string[]? ShownEdit, string[]? Held, SyncTagScope[] Scopes, Guid Self, Guid[] Removed);

    public static readonly HiddenTagCase[] HiddenTags =
    [
        new("hidden tags stay when the shown ones are edited", ["home", "new"], ["home", "secret"], [Scope("secret", -10, DevA)], DevB, []),
        new("clearing the shown tags leaves the hidden", [], ["home", "secret"], [Scope("secret", -10, DevA)], DevB, []),
        new("nothing shown, nothing hidden: none", [], ["home"], [], DevB, []),
        new("on the device that owns it the tag is shown and goes when cleared", [], ["secret"], [Scope("secret", -10, DevA)], DevA, []),
        new("a hidden tag the user typed counts as theirs", ["secret"], ["secret"], [Scope("secret", -10, DevA)], DevB, []),
        new("the scope's name is matched without case", [], ["Secret"], [Scope("secret", -10, DevA)], DevB, []),
        new("a removed device's tag is shared: clearing removes it", [], ["secret"], [Scope("secret", -10, DevA)], DevB, [DevA]),
        new("a full list gives way for the hidden ones", ["a", "b", "c", "d", "e", "f", "g", "h", "i", "j"], ["x", "y"], [Scope("x", -10, DevA), Scope("y", -10, DevA)], DevB, []),
        new("a task with no tags and an edit", ["new"], null, [], DevB, []),
        new("a tombstoned scope shares the tag", [], ["secret"], [Gone("secret", -20, -10)], DevB, []),
    ];

    public sealed record HiddenLabelCase(string Name, Guid? Chosen, Guid? Held, TaskLabel[] Labels, Guid Self, Guid[] Removed);

    public static TaskLabel Secret(params Guid[] on) => new(TaskLabel.IdFor("Secret"), "Secret", "#E0322C", 2, T(-100), OnlyOn: on, OnlyOnStamp: St(-100, DevA));

    public static readonly HiddenLabelCase[] HiddenLabels =
    [
        new("a task shown as no label keeps its hidden label", null, Secret().Id, [Work(), Secret(DevA)], DevB, []),
        new("a label chosen here replaces the hidden one", Work().Id, Secret().Id, [Work(), Secret(DevA)], DevB, []),
        new("the owner clearing the label clears it", null, Secret().Id, [Work(), Secret(DevA)], DevA, []),
        new("a shown label cleared is none", null, Work().Id, [Work(), Secret(DevA)], DevB, []),
        new("a removed device's label is shown: clearing clears it", null, Secret().Id, [Work(), Secret(DevA)], DevB, [DevA]),
        new("a label that is gone is none", null, Secret().Id, [Work(), Secret(DevA).Deleted(T(-5))], DevB, []),
        new("no label held", null, null, [Work()], DevB, []),
    ];

    // ---------------------------------------------------------------- edits

    public sealed record AddCase(string Name, SyncTaskLabel[] Labels, string LabelName, bool OnlyOnThisDevice, Guid Self, Guid[] Removed, int At);

    public static readonly AddCase[] Adds =
    [
        new("a new shared label", [], "Work", false, DevA, [], 0),
        new("a new device-only label is stamped by its device", [], "Work", true, DevA, [], 0),
        new("a device with no id makes a shared one even when asked device-only", [], "Work", true, Guid.Empty, [], 0),
        new("a name that is already shown here adds nothing", [L(Work())], "work", true, DevA, [], 0),
        new("a name only on another device is joined: both devices in the list", [L(Work() with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) })], "Work", true, DevB, [], 0),
        new("joined the other way round", [L(Work() with { OnlyOn = [DevB], OnlyOnStamp = St(-100, DevB) })], "work", true, DevA, [], 0),
        new("a name that is hidden here, asked shared: joined all the same, never made shared for everyone", [L(Work() with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) })], "Work", false, DevB, [], 0),
        new("a removed device's name is shown here: Taken, nothing added", [L(Work() with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) })], "Work", true, DevB, [DevA], 0),
        new("a deleted label comes back shared, stamped at the revive", [L((Work() with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) }).Deleted(T(-50)))], "Work", false, DevB, [], 0),
        new("a deleted label comes back device-only when asked", [L((Work() with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) }).Deleted(T(-50)))], "Work", true, DevB, [], 0),
        new("a blank name adds nothing", [], "   ", true, DevA, [], 0),
    ];

    public static (TaskLists Lists, Guid? Id) AddResult(AddCase c)
    {
        var lists = new TaskLists([], c.Labels, [], []);
        TaskLists result = TaskLabelEdits.Add(lists, c.LabelName, null, T(c.At), c.Self, out Guid? id, c.OnlyOnThisDevice, c.Removed);
        return (result, id);
    }

    public sealed record SetCase(string Name, SyncTaskLabel[] Labels, string LabelName, Guid[]? Devices, Guid Self, int At);

    public static readonly SetCase[] Sets =
    [
        new("only on this device from shared", [L(Work())], "Work", [DevA], DevA, 0),
        new("make shared from a list", [L(Work() with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) })], "Work", null, DevA, 0),
        new("the same list changes nothing", [L(Work() with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) })], "Work", [DevA], DevB, 0),
        new("shared again when already shared changes nothing, stamped or not", [L(Work() with { OnlyOnStamp = St(-100, DevA) })], "Work", null, DevB, 0),
        new("an unknown label changes nothing", [L(Work())], "Nope", [DevA], DevA, 0),
        new("a stamp ahead: just after it", [L(Work() with { OnlyOn = [DevB], OnlyOnStamp = St(30, DevB), EditedAt = T(30) })], "Work", [DevA], DevA, 0),
        new("a list of ids tidied", [L(Work())], "Work", [DevB, DevA, DevA, Guid.Empty], DevA, 0),
        new("shared when never chosen changes nothing (no stamp is written)", [L(Work())], "Work", null, DevB, 0),
    ];

    public static TaskLists SetResult(SetCase c)
    {
        var lists = new TaskLists([], c.Labels, [], []);
        Guid id = TaskLabel.IdFor(c.LabelName);
        return TaskLabelEdits.SetOnlyOn(lists, id, c.Devices, T(c.At), c.Self);
    }

    public sealed record NameCase(string Name, SyncTaskLabel[] Labels, Guid? LabelId, string LabelName, Guid Self, Guid[] Removed);

    public static readonly NameCase[] Names =
    [
        new("blank", [], null, "  ", DevA, []),
        new("free", [L(Work())], null, "Home", DevA, []),
        new("taken by a shown label", [L(Work())], null, "work", DevA, []),
        new("a label hidden here doesn't make it taken", [L(Work() with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) })], null, "Work", DevB, []),
        new("shown to its own device: taken", [L(Work() with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) })], null, "Work", DevA, []),
        new("a removed device's label is shown: taken", [L(Work() with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) })], null, "Work", DevB, [DevA]),
        new("the label's own name when renaming", [L(Work())], TaskLabel.IdFor("Work"), "work", DevA, []),
        new("a device with no id sees every label", [L(Work() with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) })], null, "Work", Guid.Empty, []),
        new("a rename still sees a hidden label: taken", [L(Work() with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) }), L(new TaskLabel(TaskLabel.IdFor("Home"), "Home", "#E0322C", 2, T(-600)))], TaskLabel.IdFor("Home"), "Work", DevB, []),
        new("a rename to a free name is fine", [L(Work() with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) }), L(new TaskLabel(TaskLabel.IdFor("Home"), "Home", "#E0322C", 2, T(-600)))], TaskLabel.IdFor("Home"), "Away", DevB, []),
    ];

    public sealed record TagEditCase(string Name, SyncTagScope[] Scopes, string Tag, bool OnlyOnThisDevice, Guid Self, int At);

    public static readonly TagEditCase[] TagEdits =
    [
        new("device-only from shared", [], "Work", true, DevA, 0),
        new("the same name on a second device: joined", [Scope("Work", -100, DevA)], "work", true, DevB, 0),
        new("already on this device changes nothing", [Scope("Work", -100, DevA)], "Work", true, DevA, 0),
        new("make shared deletes the scope", [Scope("Work", -100, DevA)], "Work", false, DevA, 0),
        new("make shared with none changes nothing", [], "Work", false, DevA, 0),
        new("a device with no id can't be named", [], "Work", true, Guid.Empty, 0),
        new("a deleted scope comes back stamped after it", [Scope("Work", -100, DevA).Deleted(T(30))], "Work", true, DevB, 0),
        new("a blank tag changes nothing", [], "  ", true, DevA, 0),
        new("another tag's scope stays", [Scope("Gym", -100, DevC)], "Work", true, DevA, 0),
    ];

    public static IReadOnlyList<SyncTagScope>? TagEditResult(TagEditCase c) => TagScopeEdits.SetScope(c.Scopes, c.Tag, c.OnlyOnThisDevice, T(c.At), c.Self);

    // ---------------------------------------------------------------- clean

    private static string FileWith(string part, string json)
    {
        return "{\"formatVersion\":1,\"device\":{\"deviceId\":\"" + DevA.ToString("D") + "\",\"name\":\"PC\",\"kind\":\"pc\",\"appVersion\":\"0.1.133\",\"writtenAt\":\"2026-11-13T12:00:00+00:00\",\"methods\":[],\"seen\":{}},\"sessions\":[],\"drift\":[],\"dayPlan\":null,\"documents\":[],\"" + part + "\":" + json + "}";
    }

    /// <summary>The part as the PC reads it from a file (lenient converters, then SyncFileCodec's cleaning) and writes it again; null when it reads as absent.</summary>
    public static string? PartAgain(string part, string json)
    {
        SyncFile file = JsonSerializer.Deserialize<SyncFile>(FileWith(part, json), O)!;
        MethodInfo clean = typeof(SyncFileCodec).GetMethod("WithCleanTaskParts", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("SyncFileCodec.WithCleanTaskParts is gone");
        var cleaned = (SyncFile)clean.Invoke(null, [file])!;
        using JsonDocument written = JsonDocument.Parse(S(cleaned));
        return written.RootElement.TryGetProperty(part, out JsonElement value) ? value.GetRawText() : null;
    }

    private static string G(Guid id) => id.ToString("D");

    private static string Label(string id, string extra) =>
        "{\"label\":{\"id\":\"" + id + "\",\"name\":\"c\",\"color\":\"#2F6BEA\",\"position\":2,\"editedAt\":\"2026-11-13T08:00:00Z\"" + extra + "}}";

    public static readonly (string Name, string Part, string Json)[] Cleans =
    [
        ("labels: only on and its stamp read and written back", "labels",
            "[" + S(L(Work() with { OnlyOn = [DevA, DevB], OnlyOnStamp = St(-100, DevA) })) + "," + S(L(Work(-1) with { OnlyOn = null, OnlyOnStamp = St(-90, DevB) })) + "]"),
        ("labels: only on is tidied: no empty or repeated ids, id order", "labels",
            "[" + Label(G(TaskLabel.IdFor("c")), ",\"onlyOn\":[\"" + G(DevB) + "\",\"" + G(DevA) + "\",\"" + G(DevB) + "\",\"00000000-0000-0000-0000-000000000000\"],\"onlyOnStamp\":{\"at\":\"2026-11-13T09:00:00Z\",\"by\":\"" + G(DevA) + "\"}") + "]"),
        ("labels: an empty list is shared (the stamp stays)", "labels",
            "[" + Label(G(TaskLabel.IdFor("c")), ",\"onlyOn\":[],\"onlyOnStamp\":{\"at\":\"2026-11-13T09:00:00Z\",\"by\":\"" + G(DevA) + "\"}") + "]"),
        ("labels: more than 64 devices drops the list and its stamp", "labels",
            "[" + Label(G(TaskLabel.IdFor("c")), ",\"onlyOn\":[" + string.Join(",", Enumerable.Range(1, 65).Select(index => $"\"dddddddd-0000-0000-0000-{index:D12}\"")) + "],\"onlyOnStamp\":{\"at\":\"2026-11-13T09:00:00Z\",\"by\":\"" + G(DevA) + "\"}") + "]"),
        ("labels: a tombstone keeps its stamp and no list", "labels",
            "[" + S(L((Work() with { OnlyOn = [DevA], OnlyOnStamp = St(-100, DevA) }).Deleted(T(-10)))) + "]"),
        ("tag scopes: a live scope, a tombstone and a lowercase name", "tagScopes",
            S(new[] { Scope("Work", -100, DevB, DevA), Scope("gym", -50, DevC), Gone("Old", -200, -100) })),
        ("tag scopes: entries the merge can't use are left out (the empty id, no name, no devices, an empty list, not an object)", "tagScopes",
            "[{\"id\":\"00000000-0000-0000-0000-000000000000\",\"name\":\"a\",\"onlyOn\":[\"" + G(DevA) + "\"],\"editedAt\":\"2026-11-13T08:00:00Z\"},"
            + "{\"id\":\"" + G(TaskScopes.TagIdFor("b")) + "\",\"onlyOn\":[\"" + G(DevA) + "\"],\"editedAt\":\"2026-11-13T08:00:00Z\"},"
            + "{\"id\":\"" + G(TaskScopes.TagIdFor("c")) + "\",\"name\":\"c\",\"editedAt\":\"2026-11-13T08:00:00Z\"},"
            + "{\"id\":\"" + G(TaskScopes.TagIdFor("d")) + "\",\"name\":\"d\",\"onlyOn\":[],\"editedAt\":\"2026-11-13T08:00:00Z\"},5,\"x\",null,"
            + "{\"id\":\"" + G(TaskScopes.TagIdFor("kept")) + "\",\"name\":\"kept\",\"onlyOn\":[\"" + G(DevB) + "\",\"" + G(DevA) + "\",\"" + G(DevB) + "\"],\"editedAt\":\"2026-11-13T08:00:00Z\"}]"),
        ("tag scopes: a tombstone holds no name or devices even when the file had them", "tagScopes",
            "[{\"id\":\"" + G(TaskScopes.TagIdFor("x")) + "\",\"name\":\"x\",\"onlyOn\":[\"" + G(DevA) + "\"],\"editedAt\":\"2026-11-13T08:00:00Z\",\"deletedAt\":\"2026-11-13T09:00:00Z\"}]"),
        ("tag scopes: a time that is not a time skips that entry only", "tagScopes",
            "[{\"id\":\"" + G(TaskScopes.TagIdFor("x")) + "\",\"name\":\"x\",\"onlyOn\":[\"" + G(DevA) + "\"],\"editedAt\":\"yesterday\"},"
            + "{\"id\":\"" + G(TaskScopes.TagIdFor("y")) + "\",\"name\":\"y\",\"onlyOn\":[\"" + G(DevA) + "\"],\"editedAt\":\"2026-11-13T08:00:00Z\"}]"),
        ("tag scopes: more than 64 devices leaves the entry out", "tagScopes",
            "[{\"id\":\"" + G(TaskScopes.TagIdFor("x")) + "\",\"name\":\"x\",\"onlyOn\":[" + string.Join(",", Enumerable.Range(1, 65).Select(index => $"\"dddddddd-0000-0000-0000-{index:D12}\"")) + "],\"editedAt\":\"2026-11-13T08:00:00Z\"}]"),
        ("tag scopes: not a list reads as absent", "tagScopes", "{\"id\":1}"),
    ];

    // ---------------------------------------------------------------- search

    private static TaskItem P(int n, string title, Guid? label = null, params string[] tags)
    {
        DateTimeOffset at = T(-1000);
        return new TaskItem(Guid.Parse($"11111111-0000-0000-0000-{n:D12}"), title, TaskBin.Next, n, at, at, at)
            with { LabelId = label, Tags = tags.Length == 0 ? null : tags };
    }

    public static readonly TaskItem[] SearchTasks =
    [
        P(1, "Water the plants", Work().Id, "home"),
        P(2, "Call the bank", Secret().Id, "private"),
        P(3, "Plan the trip", null, "private", "travel"),
        P(4, "Private notes", null),
    ];

    public static readonly TaskLabel[] SearchLabels = [Work(), Secret(DevA)];

    public static readonly SyncTagScope[] SearchScopes = [Scope("private", -10, DevA)];

    public sealed record SearchCase(string Name, string Query, Guid Self, Guid[] Removed);

    public static readonly SearchCase[] Searches =
    [
        new("@label finds a label shown here", "@work", DevB, []),
        new("@label finds nothing for a label hidden here", "@secret", DevB, []),
        new("@label finds it on the device that owns it", "@secret", DevA, []),
        new("a removed device's label is found", "@secret", DevB, [DevA]),
        new("#tag finds nothing for a tag hidden here", "#private", DevB, []),
        new("#tag finds it on its own device", "#private", DevA, []),
        new("a plain word finds a tag only when it is shown", "travel", DevB, []),
        new("a plain word that is a hidden tag finds only the task whose title holds it", "private", DevB, []),
        new("a plain word that is a hidden tag finds them all on its device", "private", DevA, []),
        new("a shown tag next to a hidden one", "#travel", DevB, []),
        new("a device with no id sees everything", "@secret", Guid.Empty, []),
        new("@label and #tag together", "@secret #private", DevA, []),
    ];

    public static HashSet<Guid>? SearchResult(SearchCase c) =>
        SearchCalls.MatchingTaskIds(SearchTasks, c.Query, SearchLabels, TaskScopes.LabelTest(c.Self, c.Removed), TaskScopes.TagTest(SearchScopes, c.Self, c.Removed));

    // ---------------------------------------------------------------- writing

}
