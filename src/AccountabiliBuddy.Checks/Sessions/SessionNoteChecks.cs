using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.Checks.Sessions;

/// <summary>
/// AR1a (Core, ADR 87): session notes merge, the 90-day window, the 30-day tombstones, the 2-minute clamp, which notes a device's own session
/// shows, the lenient read, and where the part never goes (a QR file). The merge, between and clean tables are the parity fixtures
/// (SessionNoteCases), also read by the Kotlin checks.
/// </summary>
internal static class SessionNoteChecks
{
    private sealed record OldReaderFile(int FormatVersion, SyncDeviceCard Device, IReadOnlyList<SyncSession> Sessions, IReadOnlyList<SyncDrift> Drift, SyncDayPlan? DayPlan, IReadOnlyList<SyncDocument> Documents);

    public static void Run(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("ar1a: " + name, ok, detail);
        string Text(IEnumerable<SyncSessionNote> notes) => string.Join(" | ", notes.Select(note => $"{note.Text ?? "(deleted)"}@{(int)(note.EditedAt - SessionNoteCases.Now).TotalMinutes}"));

        // The merge table. Expected values are stated here by hand, case by case.
        List<SyncSessionNote> Merge(string name) => SessionNoteCases.Merged(SessionNoteCases.Merges.First(c => c.Name == name));
        List<SyncSessionNote> m1 = Merge("the newer edit wins (A holds the old)");
        List<SyncSessionNote> m2 = Merge("the newer edit wins (B holds the old): the same result");
        Check("merge: the newer edit wins", m1.Count == 1 && m1[0].Text == "first, edited", Text(m1));
        Check("merge symmetry: the same result whichever side holds the old one", m1.SequenceEqual(m2), Text(m1) + " vs " + Text(m2));
        List<SyncSessionNote> t1 = Merge("a tombstone newer than the edit removes the note's text");
        List<SyncSessionNote> t2 = Merge("a tombstone wins over an older edit (the other way round)");
        Check("merge: a tombstone wins over an older edit, in either order, and holds no text", t1.Count == 1 && t1[0].DeletedAt is not null && t1[0].Text is null && t1.SequenceEqual(t2), Text(t1) + " vs " + Text(t2));
        List<SyncSessionNote> back = Merge("an edit newer than the tombstone brings the note back");
        Check("merge: an edit newer than the tombstone brings the note back", back.Count == 1 && back[0].DeletedAt is null && back[0].Text == "first, edited", Text(back));
        List<SyncSessionNote> same = Merge("a tombstone and an edit at the same time: the deletion wins");
        Check("merge: a tombstone and an edit at the same time: the deletion wins", same.Count == 1 && same[0].DeletedAt is not null, Text(same));
        List<SyncSessionNote> both = Merge("two devices' different notes both stay, oldest first");
        Check("merge: two devices' different notes both stay, oldest first", both.Select(note => note.Text).SequenceEqual(["from A", "from B"]), Text(both));
        Check("tombstone: kept 29 days", Merge("a tombstone 29 days old is kept").Count == 1);
        Check("tombstone: still kept at 31 days (a restored backup must not revive the note, N1)", Merge("a tombstone 31 days old is kept (the note is inside its 90 days, N1)").Count == 1);
        Check("window: a note 89 days old stays", Merge("a note 89 days old stays").Select(note => note.Text).SequenceEqual(["old but in", "fresh"]));
        List<SyncSessionNote> windowed = Merge("a note 91 days old goes with its edit");
        Check("window: a note 91 days old is dropped even with a fresh edit", windowed.Select(note => note.Text).SequenceEqual(["fresh"]), Text(windowed));
        List<SyncSessionNote> clamp = Merge("an edit stamp 2 hours ahead is taken as 2 minutes ahead");
        Check("clamp: an edit stamp 2 hours ahead is taken as 2 minutes ahead", clamp.Count == 1 && clamp[0].Text == "far ahead" && clamp[0].EditedAt == SessionNoteCases.T(2), Text(clamp));
        List<SyncSessionNote> clampDelete = Merge("a deletion stamp 2 hours ahead is taken as 2 minutes ahead");
        Check("clamp: a deletion stamp 2 hours ahead is taken as 2 minutes ahead", clampDelete.Count == 1 && clampDelete[0].DeletedAt == SessionNoteCases.T(2), Text(clampDelete));
        var later = SessionNoteCases.N(1, "a real edit later", -300, 3, SessionNoteCases.DevA, -320);
        Check("clamp: a clamped far-future stamp loses to a later real edit", SessionNoteRules.Merge(clamp, [later], SessionNoteCases.T(10)).Single().Text == "a real edit later");
        List<SyncSessionNote> tieAB = Merge("an equal stamp with different text: the fields decide, the same whichever list is first");
        List<SyncSessionNote> tieBA = Merge("an equal stamp with different text, lists swapped");
        Check("merge: an equal stamp with different text gives the same winner whichever list is first", tieAB.SequenceEqual(tieBA) && tieAB.Count == 1, Text(tieAB) + " vs " + Text(tieBA));
        Check("merge: nothing on either side is nothing", Merge("nothing on either side").Count == 0);
        // Byte parity: the wire carries every time in UTC (the phone writes UTC), whatever offset the time was captured with.
        List<SyncSessionNote> offsets = Merge("times with a non-UTC offset and sub-millisecond ticks are written in UTC");
        JsonArray offsetWire = JsonNode.Parse(JsonSerializer.Serialize(offsets, SyncJson.Options))!.AsArray();
        string[] timeNames = ["at", "sessionStart", "editedAt"];
        Check("wire: a time with an offset and sub-millisecond ticks is written in UTC, ticks kept (same bytes as the phone)",
            offsetWire.Count == 2 && offsetWire.All(item => timeNames.All(name => item![name]!.GetValue<string>().EndsWith("+00:00", StringComparison.Ordinal)))
                && offsetWire[0]!["at"]!.GetValue<string>() == "2026-11-13T10:15:00.1234567+00:00" && offsetWire[0]!["sessionStart"]!.GetValue<string>() == "2026-11-13T10:00:00.0000001+00:00"
                && offsetWire[0]!["editedAt"]!.GetValue<string>() == "2026-11-13T11:30:00.7654321+00:00",
            offsetWire.ToJsonString());
        Check("wire: the file writer's own notes are in UTC too", SessionNoteRules.ForFile([SessionNoteCases.Offset], SessionNoteCases.Now).Single().At.Offset == TimeSpan.Zero);
        List<SyncSessionNote> cleanedOffsets = SessionNoteCases.CleanedFromFile(SessionNoteCases.Cleans.First(c => c.Name.StartsWith("times with an offset", StringComparison.Ordinal)).RawJson);
        Check("clean: a read time with an offset becomes UTC, same instant", cleanedOffsets.Count == 1 && cleanedOffsets[0].At.Offset == TimeSpan.Zero && cleanedOffsets[0].At.UtcTicks == SessionNoteCases.Offset.At.UtcTicks && cleanedOffsets[0].SessionStart!.Value.Offset == TimeSpan.Zero);
        Check("window: 90 days", SessionNoteRules.Window == TimeSpan.FromDays(90), "");
        Check("tombstones: kept 30 days (the shared lists' rule)", SharedListMerge.TombstonesKept == TimeSpan.FromDays(30), "");
        Check("clamp: 2 minutes (the shared lists' rule)", SharedListMerge.FutureLimit == TimeSpan.FromMinutes(2), "");

        // Which notes a device's own session shows.
        Check("between: this device's notes in range, oldest first", SessionNoteCases.Betweens.Select(c => string.Join(",", SessionNoteRules.Between(c.Notes, c.Self, SessionNoteCases.T(c.From), SessionNoteCases.T(c.To))))
            .SequenceEqual(["first,second", "mine", "old note", "start,end", "kept", ""]),
            string.Join(" ; ", SessionNoteCases.Betweens.Select(c => string.Join(",", SessionNoteRules.Between(c.Notes, c.Self, SessionNoteCases.T(c.From), SessionNoteCases.T(c.To))))));
        var overlap = new[]
        {
            SessionNoteCases.N(1, "typed here", 5, 5, SessionNoteCases.DevA, 0), SessionNoteCases.N(2, "typed on the other PC in an overlapping session", 6, 6, SessionNoteCases.DevB, 0),
        };
        Check("between: a note the other PC wrote at the same hour never shows in this PC's review", SessionNoteRules.Between(overlap, SessionNoteCases.DevA, SessionNoteCases.T(0), SessionNoteCases.T(60)).SequenceEqual(["typed here"]));
        Check("between: and the other PC sees only its own", SessionNoteRules.Between(overlap, SessionNoteCases.DevB, SessionNoteCases.T(0), SessionNoteCases.T(60)).SequenceEqual(["typed on the other PC in an overlapping session"]));

        // The lenient read and the clean table.
        foreach (SessionNoteCases.CleanCase c in SessionNoteCases.Cleans)
        {
            List<SyncSessionNote> got = SessionNoteCases.CleanedFromFile(c.RawJson);
            int expected = c.Name switch
            {
                "a good note stays as written" or "a tombstone carries no text or session even when the file had them" or "a tombstone with no text is fine" or "an upper-case id and device read as lower case" or "times with an offset and 7-digit fractions read as the same instants" => 1,
                "no id: left out" or "a time that is not a time: that entry only" or "an entry that is not an object is skipped" => 1,
                _ => 0,
            };
            Check($"clean: {c.Name}", got.Count == expected && got.All(note => note.DeletedAt is not null ? note.Text is null && note.SessionStart is null : !string.IsNullOrWhiteSpace(note.Text)), $"{got.Count} kept, wanted {expected}");
        }

        // A sealed file round trip, the part's wire, the QR file and an older reader.
        var key = SyncKey.FromSecret(Enumerable.Range(1, 25).Select(i => (byte)(i + 7)).ToArray());
        var card = new SyncDeviceCard(SessionNoteCases.DevA, "Work PC", SyncDeviceCard.KindPc, "0.1.133", SessionNoteCases.Now, [SyncDeviceCard.MethodDrive], false, new Dictionary<Guid, DateTimeOffset>());
        SyncSessionNote note = SessionNoteCases.N(1, "private line", -30, -30, SessionNoteCases.DevA, -40);
        SyncSessionNote gone = SessionNoteCases.X(2, -90, -20, SessionNoteCases.DevA);
        var file = new SyncFile(1, card, [], [], null, [], SessionNotes: [note, gone]);
        SyncFile? opened = SyncFileCodec.Open(SyncFileCodec.Seal(file, key), key);
        Check("file: a sealed file carries the notes and opens with them", opened?.SessionNotes is { Count: 2 } notes && notes[0].Text == "private line" && notes[0].SessionStart == note.SessionStart && notes[0].ProfileId == SessionNoteCases.Profile && notes[0].By == SessionNoteCases.DevA && notes[1].DeletedAt is not null && notes[1].Text is null);
        string json = JsonSerializer.Serialize(file, SyncJson.Options);
        JsonArray wire = JsonNode.Parse(json)!["sessionNotes"]!.AsArray();
        Check("file: the part is `sessionNotes`, a tombstone has no text field and no session", wire.Count == 2 && wire[1]!.AsObject().ContainsKey("text") == false && wire[1]!.AsObject().ContainsKey("sessionStart") == false && wire[1]!.AsObject().ContainsKey("deletedAt"), wire.ToJsonString());
        Check("file: the part is the last one written", JsonNode.Parse(json)!.AsObject().Last().Key == "sessionNotes");
        Check("file: a file without the part reads as null (not as an empty list)", SyncFileCodec.Open(SyncFileCodec.Seal(file with { SessionNotes = null }, key), key)?.SessionNotes is null);
        SyncFile qr = SyncFileBuilder.ForQr(file, TimeZoneInfo.Utc);
        Check("qr: a QR file carries no notes", qr.SessionNotes is null && !JsonSerializer.Serialize(qr, SyncJson.Options).Contains("private line", StringComparison.Ordinal) && !JsonSerializer.Serialize(qr, SyncJson.Options).Contains("sessionNotes", StringComparison.Ordinal));

        string withBad = json.Replace("\"sessionNotes\":[", "\"sessionNotes\":[{\"id\":\"x\",\"at\":\"not a time\"},[1],", StringComparison.Ordinal);
        SyncFile? lenient = JsonSerializer.Deserialize<SyncFile>(withBad, SyncJson.Options);
        Check("file: a bad entry is skipped and the file still reads, the good notes stay", lenient?.SessionNotes is { Count: 2 }, lenient?.SessionNotes?.Count.ToString() ?? "null");
        JsonNode notAListRoot = JsonNode.Parse(json)!;
        notAListRoot["sessionNotes"] = JsonValue.Create(5);
        SyncFile? notAList = JsonSerializer.Deserialize<SyncFile>(notAListRoot.ToJsonString(), SyncJson.Options);
        Check("file: a value that isn't a list reads as none", notAList is not null && notAList.SessionNotes is null);

        // An older reader (the released apps' shape: no `sessionNotes` member) opens a file that has the part.
        OldReaderFile? old = JsonSerializer.Deserialize<OldReaderFile>(json, SyncJson.Options);
        Check("older reader: a file with the notes opens with the released readers' options (the unknown part is ignored)", old is not null && old.Device.DeviceId == SessionNoteCases.DevA && old.FormatVersion == 1);
        Check("older reader: the newest released app's reader (a file without the part) reads this app's file the same", SyncFileCodec.Open(SyncFileCodec.Seal(file with { SessionNotes = null }, key), key) is { } plain && plain.Device.DeviceId == SessionNoteCases.DevA);
        SyncFile sizeBase = file with { SessionNotes = null };
        Check("size: the part is small next to a file", SyncFileCodec.SealedLength(file) - SyncFileCodec.SealedLength(sizeBase) < 400);
    }
}
