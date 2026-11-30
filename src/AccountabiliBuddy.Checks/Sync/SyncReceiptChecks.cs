using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;

namespace AccountabiliBuddy.Checks.Sync;

/// <summary>
/// SYNC1a (ADR 86): sync receipts in the file, the read-failure reasons, the pure colour rule, the receiver-local record and the conflict
/// answers, as Core checks and as parity fixtures for the phone (area "sync1a": receipts-file, board, local, keep-both).
/// </summary>
internal static class SyncReceiptChecks
{
    static readonly byte[] SecretA = Enumerable.Range(21, SyncKey.SecretBytes).Select(i => (byte)i).ToArray();
    static readonly byte[] SecretB = Enumerable.Range(121, SyncKey.SecretBytes).Select(i => (byte)i).ToArray();
    static readonly SyncKey KeyA = SyncKey.FromSecret(SecretA);
    static readonly SyncKey KeyB = SyncKey.FromSecret(SecretB);

    static readonly Guid Pc = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
    static readonly Guid Phone = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");
    static readonly Guid Tablet = Guid.Parse("cccccccc-0000-0000-0000-00000000000c");
    static readonly Guid Gone = Guid.Parse("dddddddd-0000-0000-0000-00000000000d");

    static readonly DateTimeOffset Now = new(2027, 3, 1, 12, 0, 0, TimeSpan.Zero);

    static DateTimeOffset At(int hour, int minute) => new(2027, 3, 1, hour, minute, 0, TimeSpan.Zero);

    static string T(DateTimeOffset time) => time.ToString("yyyy-MM-ddTHH:mm:ssK", CultureInfo.InvariantCulture);

    static JsonNode? N<TValue>(TValue value) => JsonSerializer.SerializeToNode(value, SyncJson.Options);

    static string S<TValue>(TValue value) => JsonSerializer.Serialize(value, SyncJson.Options);

    // ---------------------------------------------------------------- files

    static SyncFile BaseFile(IReadOnlyList<SyncReceipt>? receipts)
    {
        var card = new SyncDeviceCard(Pc, "PC", SyncDeviceCard.KindPc, "0.1.140", At(11, 0), ["relay"], false, new Dictionary<Guid, DateTimeOffset> { [Phone] = At(10, 0) });
        return new SyncFile(SyncFile.CurrentFormatVersion, card, [], [], null, [], Receipts: receipts);
    }

    static SyncReceipt FullReceipt(Guid from) => new(
        from, At(10, 30),
        new Dictionary<string, DateTimeOffset> { ["relay"] = At(10, 30), ["folder"] = At(10, 25), ["qr"] = At(9, 0) },
        new Dictionary<string, string> { ["drive"] = "tooBig" },
        new Dictionary<string, SyncPartReceipt>
        {
            ["tasks"] = new(At(10, 30), "taken"),
            ["settings"] = new(At(10, 30), "held"),
            ["goals"] = new(At(10, 0), "off"),
            ["dayPlan"] = new(At(10, 30), "absent"),
            ["sessions"] = new(At(10, 30), "refused"),
        },
        [new SyncHistoryReceipt("2027-03", At(10, 30)), new SyncHistoryReceipt("2027-02", At(9, 0)), new SyncHistoryReceipt("2027-01", At(8, 0))],
        new Dictionary<string, DateTimeOffset> { ["drive"] = At(10, 20) });

    static byte[] Deflate(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal))
        {
            deflate.Write(bytes);
        }

        return output.ToArray();
    }

    // Seals JSON text the way SyncFileCodec.Seal does, for files the C# records cannot make (odd entries, a huge body, an unknown format).
    static byte[] SealRaw(string json, SyncKey key)
    {
        byte[] compressed = Deflate(Encoding.UTF8.GetBytes(json));
        byte[] output = new byte[4 + 4 + 12 + compressed.Length + 16];
        "ABS1"u8.CopyTo(output);
        Convert.FromHexString(key.GroupId).CopyTo(output, 4);
        Span<byte> nonce = output.AsSpan(8, 12);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key.Key, 16);
        aes.Encrypt(nonce, compressed, output.AsSpan(20, compressed.Length), output.AsSpan(20 + compressed.Length, 16));
        return output;
    }

    // A good file's JSON with "receipts" replaced by hand-written JSON (null: the part left out).
    static string WithReceiptsJson(string? receiptsJson)
    {
        JsonObject node = JsonNode.Parse(S(BaseFile(null)))!.AsObject();
        if (receiptsJson is not null)
        {
            node["receipts"] = JsonNode.Parse(receiptsJson);
        }

        return node.ToJsonString();
    }

    static string Entry(Guid from, string rest = "") => "{\"from\":\"" + from.ToString("D") + "\",\"held\":\"2027-03-01T10:30:00+00:00\"" + (rest.Length == 0 ? "" : "," + rest) + "}";

    sealed record FileCase(string Name, byte[] Bytes);

    static IReadOnlyList<FileCase> FileCases()
    {
        string months = "{\"month\":\"2027-0$\",\"version\":\"2027-03-01T10:00:00+00:00\"}";
        string manyEntries = "[" + string.Join(",", Enumerable.Range(1, 20).Select(i => Entry(Guid.Parse($"00000000-0000-0000-0000-{i:D12}")))) + "]";
        string fiveMonths = "[" + string.Join(",", Enumerable.Range(1, 5).Select(i => months.Replace("$", i.ToString()))) + "]";
        string hugeJson = "{\"formatVersion\":1,\"pad\":\"" + new string('x', 16 * 1024 * 1024 + 10) + "\"}";
        string newerJson = WithReceiptsJson(null).Replace("\"formatVersion\":1", "\"formatVersion\":2");
        return
        [
            new("every field of a receipt, two entries", SealRaw(WithReceiptsJson(S(new[] { FullReceipt(Phone), FullReceipt(Tablet) })), KeyA)),
            new("a receipt with only a device and a time", SealRaw(WithReceiptsJson("[" + Entry(Phone) + "]"), KeyA)),
            new("no receipts: the part stays missing", SealRaw(WithReceiptsJson(null), KeyA)),
            new("receipts that are not a list read as none", SealRaw(WithReceiptsJson("{\"from\":\"x\"}"), KeyA)),
            new("an empty list stays an empty list", SealRaw(WithReceiptsJson("[]"), KeyA)),
            new("entries that are not objects are dropped", SealRaw(WithReceiptsJson("[5,\"x\",null," + Entry(Phone) + "]"), KeyA)),
            new("an entry with a time that is not a time is dropped", SealRaw(WithReceiptsJson("[" + Entry(Phone, "\"byMethod\":{\"relay\":\"never\"}") + "," + Entry(Tablet) + "]"), KeyA)),
            new("an entry with a method map that is not an object is dropped", SealRaw(WithReceiptsJson("[" + Entry(Phone, "\"byMethod\":[1]") + "," + Entry(Tablet) + "]"), KeyA)),
            new("an entry with a number for a failure reason is dropped", SealRaw(WithReceiptsJson("[" + Entry(Phone, "\"failed\":{\"relay\":7}") + "," + Entry(Tablet) + "]"), KeyA)),
            new("an entry whose history is not a list is dropped", SealRaw(WithReceiptsJson("[" + Entry(Phone, "\"history\":{}") + "," + Entry(Tablet) + "]"), KeyA)),
            new("an entry with a part time that is not a time is dropped", SealRaw(WithReceiptsJson("[" + Entry(Phone, "\"parts\":{\"tasks\":{\"at\":\"x\",\"state\":\"taken\"}}") + "," + Entry(Tablet) + "]"), KeyA)),
            new("an entry without a device is dropped", SealRaw(WithReceiptsJson("[{\"held\":\"2027-03-01T10:30:00+00:00\"}," + Entry(Tablet) + "]"), KeyA)),
            new("an entry with an empty device id is dropped", SealRaw(WithReceiptsJson("[" + Entry(Guid.Empty) + "," + Entry(Tablet) + "]"), KeyA)),
            new("an entry with an id that is not an id is dropped", SealRaw(WithReceiptsJson("[{\"from\":\"nope\",\"held\":\"2027-03-01T10:30:00+00:00\"}," + Entry(Tablet) + "]"), KeyA)),
            new("a device listed twice keeps its first entry", SealRaw(WithReceiptsJson("[" + Entry(Phone, "\"byMethod\":{\"relay\":\"2027-03-01T10:00:00+00:00\"}") + "," + Entry(Phone) + "]"), KeyA)),
            new("a missing held time reads as year 1", SealRaw(WithReceiptsJson("[{\"from\":\"" + Phone.ToString("D") + "\"}]"), KeyA)),
            new("unknown methods, reasons, parts and states are dropped; the rest stays",
                SealRaw(WithReceiptsJson("[" + Entry(Phone,
                    "\"byMethod\":{\"carrierPigeon\":\"2027-03-01T10:00:00+00:00\",\"relay\":\"2027-03-01T10:00:00+00:00\"}," +
                    "\"failed\":{\"relay\":\"gremlins\",\"drive\":\"damaged\",\"link\":\"damaged\"}," +
                    "\"parts\":{\"tasks\":{\"at\":\"2027-03-01T10:00:00+00:00\",\"state\":\"taken\"},\"mystery\":{\"at\":\"2027-03-01T10:00:00+00:00\",\"state\":\"taken\"}," +
                    "\"goals\":{\"at\":\"2027-03-01T10:00:00+00:00\",\"state\":\"melted\"},\"steps\":{\"at\":\"2027-03-01T10:00:00+00:00\"},\"lunch\":null}") + "]"), KeyA)),
            new("a null failure reason and a null part are dropped without failing the entry",
                SealRaw(WithReceiptsJson("[" + Entry(Phone, "\"failed\":{\"relay\":null},\"parts\":{\"tasks\":null},\"byMethod\":null") + "]"), KeyA)),
            new("20 entries: the first 16 stay", SealRaw(WithReceiptsJson(manyEntries), KeyA)),
            new("5 history months: the newest 3 stay, newest first; a month that is not a month goes",
                SealRaw(WithReceiptsJson("[" + Entry(Phone, "\"history\":" + fiveMonths.Insert(1, "{\"month\":\"soon\",\"version\":\"2027-03-01T10:00:00+00:00\"},{\"month\":\"2027-13\",\"version\":\"2027-03-01T10:00:00+00:00\"},")) + "]"), KeyA)),
            new("a history month listed twice keeps the first", SealRaw(WithReceiptsJson("[" + Entry(Phone, "\"history\":[{\"month\":\"2027-02\",\"version\":\"2027-03-01T10:00:00+00:00\"},{\"month\":\"2027-02\",\"version\":\"2027-03-01T11:00:00+00:00\"}]") + "]"), KeyA)),
            new("property names in another case read the same (the PC's reader ignores case)",
                SealRaw(WithReceiptsJson("[{\"FROM\":\"" + Phone.ToString("D") + "\",\"Held\":\"2027-03-01T10:30:00+00:00\",\"ByMethod\":{\"relay\":\"2027-03-01T10:00:00+00:00\"},\"FAILEDAT\":{\"drive\":\"2027-03-01T10:05:00+00:00\",\"link\":\"2027-03-01T10:05:00+00:00\"},\"failed\":{\"drive\":\"damaged\"}}]"), KeyA)),
            new("a file sealed by the C# writer with receipts", SyncFileCodec.Seal(BaseFile([FullReceipt(Phone)]), KeyA)),
            new("another group's file", SealRaw(WithReceiptsJson(null), KeyB)),
            new("a file cut off", SealRaw(WithReceiptsJson(null), KeyA)[..40]),
            new("not a sync file at all", Encoding.UTF8.GetBytes("this is not a sealed sync file but long enough to pass the length check, honest")),
            new("a changed byte (the tag no longer matches)", Flip(SealRaw(WithReceiptsJson(null), KeyA))),
            new("a newer format version", SealRaw(newerJson, KeyA)),
            new("a format version of 0", SealRaw(WithReceiptsJson(null).Replace("\"formatVersion\":1", "\"formatVersion\":0"), KeyA)),
            new("JSON that is not a complete sync file", SealRaw("{\"formatVersion\":1}", KeyA)),
            new("JSON over the size limit", SealRaw(hugeJson, KeyA)),
        ];
    }

    static byte[] Flip(byte[] bytes)
    {
        byte[] copy = [.. bytes];
        copy[30] ^= 0xFF;
        return copy;
    }

    // ---------------------------------------------------------------- board

    sealed record BoardCase(string Name, string Kind, string Subject, DateTimeOffset Now, SyncSentFacts Sent, DateTimeOffset? ReachedAny, SyncReceiverFacts? Receiver, SyncDotColor Color, SyncDotReason Reason, int? IntervalMinutes = null);

    static SyncSentFacts Sent(DateTimeOffset newest, string? method = "relay", DateTimeOffset? reached = null, DateTimeOffset? previous = null) => new(
        newest,
        method is null ? new Dictionary<string, DateTimeOffset>() : new Dictionary<string, DateTimeOffset> { [method] = reached ?? newest },
        previous is null || method is null ? null : new Dictionary<string, DateTimeOffset> { [method] = previous.Value });

    static SyncReceiverFacts Recv(DateTimeOffset? wrote, SyncReceipt? receipt, bool writes = true, DateTimeOffset? seen = null, string kind = "phone", bool removed = false, DateTimeOffset? via = null, string viaMethod = "relay") =>
        new(kind, removed, wrote, writes, seen, receipt, via is null ? null : new Dictionary<string, DateTimeOffset> { [viaMethod] = via.Value });

    static SyncReceipt Rec(DateTimeOffset held, Dictionary<string, DateTimeOffset>? byMethod = null, Dictionary<string, string>? failed = null, Dictionary<string, SyncPartReceipt>? parts = null, Dictionary<string, DateTimeOffset>? failedAt = null) =>
        new(Pc, held, byMethod, failed, parts, FailedAt: failedAt);

    static IReadOnlyList<BoardCase> BoardCases()
    {
        DateTimeOffset newest = At(11, 50);
        var cases = new List<BoardCase>();

        // The interval is the caller's (the method's real setting): 5 minutes for the folder, Drive and relay, none for QR and file (by hand).
        void M(string name, SyncReceiverFacts? receiver, SyncDotColor color, SyncDotReason reason, string method = "relay", SyncSentFacts? sent = null, int? interval = -1) =>
            cases.Add(new BoardCase(name, "method", method, Now, sent ?? Sent(newest, method), null, receiver, color, reason, interval == -1 ? (method is "qr" or "file" ? null : 5) : interval));

        void P(string name, string code, SyncReceiverFacts? receiver, SyncDotColor color, SyncDotReason reason) =>
            cases.Add(new BoardCase(name, "part", code, Now, Sent(newest), newest, receiver, color, reason));

        var relayOk = new Dictionary<string, DateTimeOffset> { ["relay"] = newest };
        var relayOld = new Dictionary<string, DateTimeOffset> { ["relay"] = At(11, 30) };

        M("green: the receiver confirms my newest file by this method", Recv(At(11, 52), Rec(newest, relayOk)), SyncDotColor.Green, SyncDotReason.Confirmed);
        M("green: confirmed later than my newest (it holds a newer one still)", Recv(At(11, 59), Rec(At(11, 55), new() { ["relay"] = At(11, 55) })), SyncDotColor.Green, SyncDotReason.Confirmed);
        M("yellow: the receiver has not written since my file went out (waiting for its next file)", Recv(At(11, 40), Rec(At(11, 30), relayOld)), SyncDotColor.Yellow, SyncDotReason.Waiting);
        M("yellow: it wrote just after my file but inside the 2 minute skew", Recv(At(11, 51), Rec(At(11, 30), relayOld)), SyncDotColor.Yellow, SyncDotReason.Waiting);
        M("red: it wrote exactly 2 minutes after my file went out (the skew is over)", Recv(At(11, 52), Rec(At(11, 30), relayOld)), SyncDotColor.Red, SyncDotReason.NotConfirmed);
        M("red: it wrote after my file went out and does not confirm it", Recv(At(11, 55), Rec(At(11, 30), relayOld)), SyncDotColor.Red, SyncDotReason.NotConfirmed);
        M("red: it wrote after and has no receipt entry for me at all", Recv(At(11, 55), null, seen: null), SyncDotColor.Red, SyncDotReason.NotConfirmed);
        M("yellow: it confirms my newest file, but only by another method (and has an older record of this one)", Recv(At(11, 55), Rec(newest, new() { ["folder"] = newest, ["relay"] = At(11, 30) })), SyncDotColor.Yellow, SyncDotReason.OtherMethod);
        M("grey: I put the file on the folder too, the receiver uses the relay only: never red (SYNC1a review)", Recv(At(11, 55), Rec(newest, new() { ["relay"] = newest })), SyncDotColor.Grey, SyncDotReason.MethodNotUsed,
            method: "folder", sent: new SyncSentFacts(newest, new Dictionary<string, DateTimeOffset> { ["folder"] = newest, ["relay"] = newest }));
        M("grey: the same long after (it keeps writing by the relay)", Recv(At(11, 59), Rec(At(11, 58), new() { ["relay"] = At(11, 58) })), SyncDotColor.Grey, SyncDotReason.MethodNotUsed,
            method: "folder", sent: new SyncSentFacts(newest, new Dictionary<string, DateTimeOffset> { ["folder"] = At(11, 0), ["relay"] = newest }));
        M("red: it did use this method (I read its files by it) and wrote after without confirming", Recv(At(11, 55), Rec(At(11, 30), new() { ["relay"] = At(11, 30) }), via: At(11, 54), viaMethod: "folder"), SyncDotColor.Red, SyncDotReason.NotConfirmed, method: "folder");
        M("yellow: no record of this method at all and not quiet (the interval is the caller's)", Recv(At(11, 51), Rec(At(11, 30), relayOld), via: At(11, 20)), SyncDotColor.Yellow, SyncDotReason.Waiting, interval: null);
        M("red: quiet follows the caller's interval (here 1 minute: 6 minutes since its last file by this method)", Recv(At(11, 51), Rec(At(11, 30), relayOld), via: At(11, 45)), SyncDotColor.Red, SyncDotReason.MethodQuiet, interval: 1);
        M("yellow: a failure from before my newest file reached the method is old news", Recv(At(11, 40), Rec(At(11, 30), relayOld, new() { ["relay"] = "damaged" }, failedAt: new() { ["relay"] = At(11, 20) })),
            SyncDotColor.Yellow, SyncDotReason.Waiting, sent: Sent(newest, "relay", At(11, 45)));
        M("red: a failure after my newest file reached the method counts", Recv(At(11, 55), Rec(At(11, 30), relayOld, new() { ["relay"] = "damaged" }, failedAt: new() { ["relay"] = At(11, 50) })), SyncDotColor.Red, SyncDotReason.Failed);
        M("red: the receiver reports the last read by this method failed", Recv(At(11, 55), Rec(At(11, 30), relayOld, new() { ["relay"] = "tooBig" })), SyncDotColor.Red, SyncDotReason.Failed);
        M("red: a failure is red even when it has not written since", Recv(At(11, 40), Rec(At(11, 30), relayOld, new() { ["relay"] = "damaged" })), SyncDotColor.Red, SyncDotReason.Failed);
        M("green: a confirmation beats an older failure", Recv(At(11, 55), Rec(newest, relayOk, new() { ["relay"] = "damaged" })), SyncDotColor.Green, SyncDotReason.Confirmed);
        M("green: caught up as of its last file (it confirmed everything I had sent by then)", Recv(At(11, 30), Rec(At(11, 20), new() { ["relay"] = At(11, 20) })),
            SyncDotColor.Green, SyncDotReason.CaughtUp, sent: Sent(newest, "relay", newest, At(11, 20)));
        M("yellow: its last file confirmed less than I had sent by then", Recv(At(11, 30), Rec(At(11, 10), new() { ["relay"] = At(11, 10) })),
            SyncDotColor.Yellow, SyncDotReason.Waiting, sent: Sent(newest, "relay", newest, At(11, 20)));
        M("yellow: an older app (no receipts) that says it holds my newest file", Recv(At(11, 55), null, writes: false, seen: newest), SyncDotColor.Yellow, SyncDotReason.OlderApp);
        M("yellow: an older app that has not written since my file went out", Recv(At(11, 40), null, writes: false, seen: At(11, 30)), SyncDotColor.Yellow, SyncDotReason.OlderApp);
        M("red: an older app that wrote after and does not hold my newest file", Recv(At(11, 55), null, writes: false, seen: At(11, 30)), SyncDotColor.Red, SyncDotReason.NotConfirmed);
        M("yellow: a QR file carries no receipts (QR only pair)", Recv(At(11, 55), null, writes: false, seen: newest), SyncDotColor.Yellow, SyncDotReason.OlderApp, method: "qr");
        M("yellow: the receiver has sent no file at all yet", Recv(null, null), SyncDotColor.Yellow, SyncDotReason.NoFileYet);
        M("grey: my newest file has not been put on this method", Recv(At(11, 55), Rec(At(11, 30), relayOld)), SyncDotColor.Grey, SyncDotReason.NotSent, sent: Sent(newest, "drive"));
        M("grey: a removed device is never red", Recv(At(11, 55), Rec(At(11, 30), relayOld), removed: true), SyncDotColor.Grey, SyncDotReason.Removed);
        M("grey: a removed device with a failure is still grey", Recv(At(11, 55), Rec(At(11, 30), relayOld, new() { ["relay"] = "damaged" }), removed: true), SyncDotColor.Grey, SyncDotReason.Removed);
        M("grey: a watch writes no file", Recv(At(11, 55), null, kind: "watch"), SyncDotColor.Grey, SyncDotReason.Watch);
        M("grey: a device silent for more than 30 days", Recv(Now.AddDays(-31), Rec(At(11, 30), relayOld)), SyncDotColor.Grey, SyncDotReason.Silent);
        M("works alone: no other device, nothing to judge", null, SyncDotColor.Grey, SyncDotReason.NoOtherDevices);
        M("red: files stopped arriving by this method while the receiver writes elsewhere", Recv(At(11, 51), Rec(At(11, 30), relayOld), via: At(11, 20)), SyncDotColor.Red, SyncDotReason.MethodQuiet);
        M("yellow: not quiet inside three intervals", Recv(At(11, 51), Rec(At(11, 30), relayOld), via: At(11, 45)), SyncDotColor.Yellow, SyncDotReason.Waiting);
        M("yellow: a method delivered by hand (QR) is never quiet", Recv(At(11, 51), Rec(At(11, 30), new() { ["qr"] = At(11, 30) }), via: At(11, 20), viaMethod: "qr"), SyncDotColor.Yellow, SyncDotReason.Waiting, method: "qr");
        M("yellow: the quiet rule never makes a removed device red", Recv(At(11, 51), Rec(At(11, 30), relayOld), removed: true, via: At(11, 20)), SyncDotColor.Grey, SyncDotReason.Removed);

        var taken = new Dictionary<string, SyncPartReceipt> { ["tasks"] = new(newest, "taken") };
        P("part green: taken from my newest file", "tasks", Recv(At(11, 52), Rec(newest, parts: taken)), SyncDotColor.Green, SyncDotReason.Confirmed);
        P("part yellow: held (a session, a wait, a clash)", "tasks", Recv(At(11, 52), Rec(newest, parts: new() { ["tasks"] = new(newest, "held") })), SyncDotColor.Yellow, SyncDotReason.Held);
        P("part grey: off on the receiver", "tasks", Recv(At(11, 52), Rec(newest, parts: new() { ["tasks"] = new(newest, "off") })), SyncDotColor.Grey, SyncDotReason.NotTaken);
        P("part grey: not in the file (absent)", "tasks", Recv(At(11, 52), Rec(newest, parts: new() { ["tasks"] = new(newest, "absent") })), SyncDotColor.Grey, SyncDotReason.NotTaken);
        P("part red: refused", "tasks", Recv(At(11, 52), Rec(newest, parts: new() { ["tasks"] = new(newest, "refused") })), SyncDotColor.Red, SyncDotReason.Refused);
        P("part yellow: judged an older file and has not written since", "tasks", Recv(At(11, 40), Rec(At(11, 30), parts: new() { ["tasks"] = new(At(11, 30), "taken") })), SyncDotColor.Yellow, SyncDotReason.Waiting);
        P("part red: judged an older file and wrote after my newest went out", "tasks", Recv(At(11, 55), Rec(At(11, 30), parts: new() { ["tasks"] = new(At(11, 30), "taken") })), SyncDotColor.Red, SyncDotReason.NotConfirmed);
        P("part yellow: an old refusal is only old news until it writes again", "tasks", Recv(At(11, 40), Rec(At(11, 30), parts: new() { ["tasks"] = new(At(11, 30), "refused") })), SyncDotColor.Yellow, SyncDotReason.Waiting);
        P("part yellow: the receipt says nothing about this part", "goals", Recv(At(11, 52), Rec(newest, parts: taken)), SyncDotColor.Yellow, SyncDotReason.NoReport);
        P("part yellow: an older app has no per-part receipt", "tasks", Recv(At(11, 52), null, writes: false, seen: newest), SyncDotColor.Yellow, SyncDotReason.OlderApp);
        P("part grey: a watch", "tasks", Recv(At(11, 52), null, kind: "watch"), SyncDotColor.Grey, SyncDotReason.Watch);
        P("part grey: a removed device", "tasks", Recv(At(11, 52), Rec(newest, parts: taken), removed: true), SyncDotColor.Grey, SyncDotReason.Removed);
        P("part grey: works alone", "tasks", null, SyncDotColor.Grey, SyncDotReason.NoOtherDevices);
        return cases;
    }

    static SyncDot Judge(BoardCase item) => item.Kind == "method"
        ? SyncReceiptBoard.Method(item.Subject, item.Now, item.Sent, item.Receiver, item.IntervalMinutes is { } minutes ? TimeSpan.FromMinutes(minutes) : null)
        : SyncReceiptBoard.Part(item.Subject, item.Now, item.Sent, item.ReachedAny, item.Receiver);

    // ---------------------------------------------------------------- local record

    sealed record LocalCase(string Name, JsonArray Ops, Guid Self, Guid[] Active, Guid[] Forget);

    static JsonObject Op(string op, Guid from, string? method = null, DateTimeOffset? at = null, string? reason = null, Dictionary<string, string>? states = null, string? month = null) => new()
    {
        ["op"] = op,
        ["from"] = from.ToString("D"),
        ["method"] = method,
        ["at"] = at is { } time ? T(time) : null,
        ["reason"] = reason,
        ["states"] = states is null ? null : new JsonObject(states.Select(pair => KeyValuePair.Create(pair.Key, (JsonNode?)pair.Value))),
        ["month"] = month,
    };

    static IReadOnlyList<LocalCase> LocalCases() =>
    [
        new("arrivals by two methods move the held time and each method forward only",
            [Op("arrival", Phone, "relay", At(10, 0)), Op("arrival", Phone, "folder", At(10, 5)), Op("arrival", Phone, "relay", At(9, 0)), Op("arrival", Phone, "relay", At(10, 10))], Pc, [Phone, Tablet], []),
        new("an arrival clears that method's failure; another method's failure stays",
            [Op("failure", Phone, "relay", reason: "damaged"), Op("failure", Phone, "drive", reason: "tooBig"), Op("arrival", Phone, "relay", At(10, 0))], Pc, [Phone], []),
        new("a failure before any file: a row with the earliest held time",
            [Op("failure", Tablet, "folder", reason: "newerFormat")], Pc, [Tablet], []),
        new("a failure with its time; an arrival clears both",
            [Op("failure", Phone, "relay", At(10, 0), reason: "damaged"), Op("failure", Phone, "drive", At(10, 5), reason: "tooBig"), Op("arrival", Phone, "relay", At(10, 10))], Pc, [Phone], []),
        new("a failure replaces the earlier reason in place",
            [Op("failure", Phone, "relay", reason: "damaged"), Op("failure", Phone, "drive", reason: "damaged"), Op("failure", Phone, "relay", reason: "otherGroup")], Pc, [Phone], []),
        new("parts: a later accept replaces a part, unknown codes and states are ignored",
            [Op("parts", Phone, at: At(10, 0), states: new() { ["tasks"] = "taken", ["goals"] = "held", ["mystery"] = "taken", ["steps"] = "wobbly" }), Op("parts", Phone, at: At(10, 30), states: new() { ["goals"] = "taken" })], Pc, [Phone], []),
        new("history: the newest three months, a month replaced in place, a bad month ignored",
            [Op("history", Phone, at: At(9, 0), month: "2027-01"), Op("history", Phone, at: At(9, 0), month: "2027-03"), Op("history", Phone, at: At(9, 0), month: "2027-02"), Op("history", Phone, at: At(9, 0), month: "2026-12"), Op("history", Phone, at: At(10, 0), month: "2027-02"), Op("history", Phone, at: At(10, 0), month: "x")], Pc, [Phone], []),
        new("the file's list leaves out this device, an inactive sender and a removed one; unknown method ignored",
            [Op("arrival", Pc, "relay", At(10, 0)), Op("arrival", Phone, "relay", At(10, 0)), Op("arrival", Gone, "relay", At(10, 0)), Op("arrival", Tablet, "carrierPigeon", At(10, 0))], Pc, [Pc, Phone], [Gone]),
        new("works alone: no other device, no list", [Op("arrival", Pc, "relay", At(10, 0))], Pc, [Pc], []),
        new("nothing recorded: an empty list (other devices exist, nothing held yet)", [], Pc, [Phone], []),
        new("only this device active and nothing recorded: no list", [], Pc, [Pc], []),
    ];

    static SyncReceiptsLocal Apply(LocalCase item)
    {
        SyncReceiptsLocal local = SyncReceiptsLocal.Empty;
        foreach (JsonNode? node in item.Ops)
        {
            JsonObject op = node!.AsObject();
            Guid from = Guid.Parse((string)op["from"]!);
            DateTimeOffset? at = op["at"] is { } text ? DateTimeOffset.Parse((string)text!, CultureInfo.InvariantCulture) : null;
            local = (string)op["op"]! switch
            {
                "arrival" => local.RecordArrival(from, (string)op["method"]!, at!.Value),
                "failure" => local.RecordFailure(from, (string)op["method"]!, (string)op["reason"]!, at),
                "parts" => local.RecordParts(from, at!.Value, op["states"]!.AsObject().ToDictionary(pair => pair.Key, pair => (string)pair.Value!)),
                _ => local.RecordHistory(from, (string)op["month"]!, at!.Value),
            };
        }

        return local.Forget(item.Forget.ToHashSet());
    }

    // ---------------------------------------------------------------- conflict answers

    sealed record ConflictCase(string Name, string Kind, TaskLists Lists, Guid Id, TaskConflict Conflict, bool KeepOther, Guid NewId, DateTimeOffset Now, Guid Self);

    static readonly Guid Copy1 = Guid.Parse("77777777-0000-0000-0000-000000000001");
    static readonly Guid Other1 = Guid.Parse("66666666-0000-0000-0000-000000000001");

    static TaskLists ListsOf(params SyncTaskItem[] items) => new(items, [], [], [], null);

    static IReadOnlyList<ConflictCase> ConflictCases()
    {
        DateTimeOffset now = new(2027, 3, 1, 12, 0, 0, TimeSpan.FromHours(-5));
        TaskItem full = FullTaskSample.FullTask() with { Bin = TaskBin.Next, Position = 3, DoneAt = null };
        var withConflicts = new SyncTaskItem(full, FullTaskSample.FullStamps());
        SyncTaskItem other = new(new TaskItem(Other1, "Another", TaskBin.Queued, 7, At(8, 0), At(8, 0), At(8, 0)), TaskFieldStamps.None);
        TaskConflict title = full.Conflicts![0];
        TaskConflict note = full.Conflicts[1];
        TaskItem noteTask = full with
        {
            Number = null, Steps = null, Devices = null, Conflicts = [new TaskConflict(TaskConflict.NoteField, "  the other note  ", Tablet, At(9, 0))],
        };
        TaskItem longNote = noteTask with { Conflicts = [new TaskConflict(TaskConflict.NoteField, new string('n', 4100), Tablet, At(9, 0))] };
        TaskItem blankTitle = noteTask with { Conflicts = [new TaskConflict(TaskConflict.TitleField, "   ", Tablet, At(9, 0))] };

        var cases = new List<ConflictCase>();
        void Add(string name, string kind, TaskItem task, TaskConflict conflict, bool keepOther = false, Guid? newId = null, params SyncTaskItem[] extra) =>
            cases.Add(new ConflictCase(name, kind, ListsOf([new SyncTaskItem(task, FullTaskSample.FullStamps()), .. extra]), task.Id, conflict, keepOther, newId ?? Copy1, now, Pc));

        Add("keep both: the other title becomes a task in Queued (label, tags, time limit, steps, devices; number in the origin)", "both", full, title, extra: other);
        Add("keep both: the other version of a note (a removed note: the copy has none)", "both", full, note, extra: other);
        Add("keep both: the other note is trimmed", "both", noteTask, noteTask.Conflicts![0], extra: other);
        Add("keep both: a very long other note is cut to 4000", "both", longNote, longNote.Conflicts![0]);
        Add("keep both: a blank other title keeps the shown title on the copy", "both", blankTitle, blankTitle.Conflicts![0]);
        Add("keep both: a task without a number says 'Other version'", "both", noteTask with { Number = null }, noteTask.Conflicts![0]);
        Add("keep both: a conflict that is gone changes nothing", "both", full with { Conflicts = null }, title);
        Add("keep both: a new id already in use changes nothing", "both", full, title, newId: Other1, extra: other);
        Add("keep both: an empty new id changes nothing", "both", full, title, newId: Guid.Empty);
        Add("resolve: keep this version of the title", "keep", full, title);
        Add("resolve: keep the other title", "keep", full, title, keepOther: true);
        Add("resolve: keep the other title but it is blank, the shown one stays", "keep", blankTitle, blankTitle.Conflicts![0], keepOther: true);
        Add("resolve: keep the other note", "keep", noteTask, noteTask.Conflicts![0], keepOther: true);
        Add("resolve: keep the other note, a removed note", "keep", full, note, keepOther: true);
        return cases;
    }

    static TaskActionResult Run(ConflictCase item) => item.Kind == "both"
        ? TaskActions.KeepBothVersions(item.Lists, item.Id, item.Conflict, item.NewId, item.Now, item.Self)
        : TaskActions.ResolveConflict(item.Lists, item.Id, item.Conflict, item.KeepOther, item.Now, item.Self);

    // ---------------------------------------------------------------- checks

    public static void Run(Action<string, bool, string> check)
    {
        // Round trip through the codec and the clean-up.
        var receipts = new[] { FullReceipt(Phone), FullReceipt(Tablet) };
        byte[] sealedFile = SyncFileCodec.Seal(BaseFile(receipts), KeyA);
        SyncFile? opened = SyncFileCodec.Open(sealedFile, KeyA);
        check("sync1a/round trip: every field of a receipt survives seal and open", opened is not null && S(opened.Receipts) == S(receipts), S(opened?.Receipts));
        check("sync1a/no receipts: a file without them opens with none, and writes none", SyncFileCodec.Open(SyncFileCodec.Seal(BaseFile(null), KeyA), KeyA) is { Receipts: null } && !S(BaseFile(null)).Contains("receipts"), "");
        check("sync1a/field order: receipts is the last property, and a receipt's own order is from, held, byMethod, failed, parts, history, failedAt",
            JsonNode.Parse(S(BaseFile(receipts)))!.AsObject().Last().Key == "receipts"
            && string.Join(",", JsonNode.Parse(S(receipts[0]))!.AsObject().Select(pair => pair.Key)) == "from,held,byMethod,failed,parts,history,failedAt", "");

        // Lenient read.
        SyncFile? Read(string json) => SyncFileCodec.Open(SealRaw(json, KeyA), KeyA);
        check("sync1a/lenient: a bad entry is dropped, the file still opens", Read(WithReceiptsJson("[" + Entry(Phone, "\"byMethod\":{\"relay\":\"never\"}") + "," + Entry(Tablet) + "]")) is { Receipts: { Count: 1 } list } && list[0].From == Tablet, "");
        check("sync1a/lenient: receipts that are not a list read as none", Read(WithReceiptsJson("\"nope\"")) is { Receipts: null }, "");
        check("sync1a/lenient: 20 entries are cut to 16", Read(WithReceiptsJson("[" + string.Join(",", Enumerable.Range(1, 20).Select(i => Entry(Guid.Parse($"00000000-0000-0000-0000-{i:D12}")))) + "]")) is { Receipts.Count: 16 }, "");
        string months = "[" + string.Join(",", Enumerable.Range(1, 5).Select(i => $"{{\"month\":\"2027-0{i}\",\"version\":\"2027-03-01T10:00:00+00:00\"}}")) + "]";
        SyncFile? five = Read(WithReceiptsJson("[" + Entry(Phone, "\"history\":" + months) + "]"));
        check("sync1a/bounds: 5 history months keep the newest 3", five?.Receipts?[0].History is { Count: 3 } history && history.Select(item => item.Month).SequenceEqual(["2027-05", "2027-04", "2027-03"]), "");
        SyncFile? vocabulary = Read(WithReceiptsJson("[" + Entry(Phone, "\"byMethod\":{\"carrierPigeon\":\"2027-03-01T10:00:00+00:00\",\"relay\":\"2027-03-01T10:00:00+00:00\"},\"failed\":{\"relay\":\"gremlins\",\"drive\":\"damaged\"},\"parts\":{\"mystery\":{\"at\":\"2027-03-01T10:00:00+00:00\",\"state\":\"taken\"},\"tasks\":{\"at\":\"2027-03-01T10:00:00+00:00\",\"state\":\"melted\"},\"goals\":{\"at\":\"2027-03-01T10:00:00+00:00\",\"state\":\"taken\"}}") + "]"));
        check("sync1a/vocabulary: unknown methods, reasons, parts and states are dropped", vocabulary?.Receipts?[0] is { } entry && entry.ByMethod!.Keys.SequenceEqual(["relay"]) && entry.Failed!.Keys.SequenceEqual(["drive"]) && entry.Parts!.Keys.SequenceEqual(["goals"]), "");

        // Only ids, times and codes: every string in a file's receipts is an id, a time, a month or a fixed code.
        var allowedWords = SyncReceiptParts.Methods.Concat(SyncReceiptParts.Failures).Concat(SyncReceiptParts.Codes).Concat(SyncReceiptParts.States).ToHashSet();
        var allowedKeys = new HashSet<string> { "from", "held", "byMethod", "failed", "parts", "history", "failedAt", "at", "state", "month", "version" };
        var stray = new List<string>();
        void Walk(JsonNode? node, string path)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach ((string key, JsonNode? value) in obj)
                    {
                        if (!allowedKeys.Contains(key) && !allowedWords.Contains(key))
                        {
                            stray.Add("key " + key);
                        }

                        Walk(value, path + "." + key);
                    }

                    break;
                case JsonArray array:
                    foreach (JsonNode? item in array)
                    {
                        Walk(item, path);
                    }

                    break;
                case JsonValue value when value.TryGetValue(out string? text):
                    if (!(Guid.TryParse(text, out _) || DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, out _) || SyncReceiptParts.IsMonth(text) || allowedWords.Contains(text)))
                    {
                        stray.Add("value " + text);
                    }

                    break;
            }
        }

        Walk(JsonNode.Parse(S(opened!.Receipts)), "$");
        check("sync1a/allowlist: a receipt carries ids, times, months and fixed codes only (no free text)", stray.Count == 0, string.Join(",", stray));

        // QR.
        SyncFile withReceipts = BaseFile(receipts);
        TimeZoneInfo zone = TimeZoneInfo.Utc;
        check("sync1a/qr: receipts are stripped from a QR file", SyncFileBuilder.ForQr(withReceipts, zone).Receipts is null && withReceipts.Receipts is not null, "");
        check("sync1a/stored copy: a file keeps its receipts through the clean-up an opened file gets (they hold no text)", opened.Receipts is { Count: 2 }, "");

        // An older reader: it ignores a member it does not know and still reads the rest of a file with receipts.
        string json = S(withReceipts);
        LegacyFile? legacy = JsonSerializer.Deserialize<LegacyFile>(json, SyncJson.Options);
        check("sync1a/old reader: a reader without the field still reads a file that has receipts", legacy is { FormatVersion: 1 } && legacy.Device.DeviceId == Pc && legacy.Sessions.Count == 0, "");
        check("sync1a/old reader: the real reader of the new shape ignores a field it does not know", Read(WithReceiptsJson(null).Replace("\"formatVersion\":1", "\"formatVersion\":1,\"somethingNewer\":{\"x\":1}")) is not null, "");

        // TryOpen reasons.
        SyncFileOpenResult Try(byte[] bytes) => SyncFileCodec.TryOpen(bytes, KeyA);
        check("sync1a/tryopen: a good file opens, no reason", Try(sealedFile) is { File: not null, Failure: null }, "");
        check("sync1a/tryopen: a cut-off file is damaged", Try(sealedFile[..40]) is { File: null, Failure: SyncFileOpenFailure.Damaged }, "");
        check("sync1a/tryopen: a changed byte is damaged", Try(Flip(sealedFile)) is { Failure: SyncFileOpenFailure.Damaged }, "");
        check("sync1a/tryopen: bytes that are no sync file at all are damaged", Try(new byte[60]) is { Failure: SyncFileOpenFailure.Damaged }, "");
        check("sync1a/tryopen: another group's file is otherGroup", Try(SealRaw(WithReceiptsJson(null), KeyB)) is { Failure: SyncFileOpenFailure.OtherGroup } r && r.Code == "otherGroup", "");
        check("sync1a/tryopen: a newer format version is newerFormat", Try(SealRaw(WithReceiptsJson(null).Replace("\"formatVersion\":1", "\"formatVersion\":2"), KeyA)) is { Failure: SyncFileOpenFailure.NewerFormat } n && n.Code == "newerFormat", "");
        check("sync1a/tryopen: a newer format whose shape this app cannot read is still newerFormat", Try(SealRaw("{\"formatVersion\":3,\"device\":5}", KeyA)) is { Failure: SyncFileOpenFailure.NewerFormat }, "");
        check("sync1a/tryopen: format 0 and an incomplete file are damaged", Try(SealRaw("{\"formatVersion\":0}", KeyA)).Failure == SyncFileOpenFailure.Damaged && Try(SealRaw("{\"formatVersion\":1}", KeyA)).Failure == SyncFileOpenFailure.Damaged, "");
        check("sync1a/tryopen: JSON over 16 MB is tooBig", Try(SealRaw("{\"formatVersion\":1,\"pad\":\"" + new string('x', 16 * 1024 * 1024 + 10) + "\"}", KeyA)) is { Failure: SyncFileOpenFailure.TooBig } t && t.Code == "tooBig", "");
        check("sync1a/tryopen: Open still gives null for every failure and the file for a good one",
            SyncFileCodec.Open(sealedFile[..40], KeyA) is null && SyncFileCodec.Open(SealRaw(WithReceiptsJson(null), KeyB), KeyA) is null && SyncFileCodec.Open(sealedFile, KeyA) is not null, "");
        check("sync1a/tryopen: every reason is a receipt code", Enum.GetValues<SyncFileOpenFailure>().All(failure => SyncReceiptParts.Failures.Contains(new SyncFileOpenResult(null, failure).Code!)), "");

        // The colour rule.
        foreach (BoardCase item in BoardCases())
        {
            SyncDot dot = Judge(item);
            check("sync1a/board: " + item.Name, dot.Color == item.Color && dot.Reason == item.Reason, $"{dot.Color}/{dot.Reason}");
        }

        // The receiver-local record.
        foreach (LocalCase item in LocalCases())
        {
            SyncReceiptsLocal local = Apply(item);
            IReadOnlyList<SyncReceipt>? file = local.ForFile(item.Self, item.Active.ToHashSet());
            check("sync1a/local: " + item.Name, LocalExpectation(item, local, file), S(local.Senders));
        }

        // Conflict answers (the phone's picker mirrors them).
        foreach (ConflictCase item in ConflictCases())
        {
            TaskActionResult result = Run(item);
            bool expectChanged = !item.Name.Contains("changes nothing");
            check("sync1a/conflict: " + item.Name, result.Changed == expectChanged && (expectChanged || result.Lists == item.Lists), $"changed={result.Changed}");
        }

        TaskActionResult both = Run(ConflictCases()[0]);
        SyncTaskItem? copy = both.Lists.Tasks.FirstOrDefault(item => item.Id == Copy1);
        SyncTaskItem? original = both.Lists.Tasks.FirstOrDefault(item => item.Id == FullTaskSample.FullTask().Id);
        check("sync1a/conflict: keep both makes one Queued copy at the end with the other title and closes that conflict on the original",
            copy is not null && copy.Task.Bin == TaskBin.Queued && copy.Task.Title == "Write the report" && copy.Task.Origin == "Other version of 142" && copy.Task.Position > 7
            && original is not null && original.Task.Conflicts is { Count: 1 }, S(copy?.Task));
    }

    // What each local case must give (the spec of the record, not a copy of the code).
    static bool LocalExpectation(LocalCase item, SyncReceiptsLocal local, IReadOnlyList<SyncReceipt>? file)
    {
        SyncReceipt? Row(Guid id) => local.Senders.FirstOrDefault(row => row.From == id);
        switch (item.Name.Split(':')[0].Split(' ')[0])
        {
            case "arrivals":
                return Row(Phone) is { } phone && phone.Held == At(10, 10) && phone.ByMethod!["relay"] == At(10, 10) && phone.ByMethod["folder"] == At(10, 5)
                    && phone.ByMethod.Keys.SequenceEqual(["relay", "folder"]) && file!.Count == 1;
            case "a" when item.Name.StartsWith("a failure with its time"):
                return Row(Phone) is { } timed && timed.Failed!.Keys.SequenceEqual(["drive"]) && timed.FailedAt!.Keys.SequenceEqual(["drive"]) && timed.FailedAt["drive"] == At(10, 5);
            case "an":
                return Row(Phone) is { } cleared && cleared.Failed!.Keys.SequenceEqual(["drive"]) && cleared.ByMethod!["relay"] == At(10, 0);
            case "a" when item.Name.StartsWith("a failure before"):
                return Row(Tablet) is { } early && early.Held == DateTimeOffset.MinValue && early.Failed!["folder"] == "newerFormat" && file!.Count == 1;
            case "a":
                return Row(Phone)!.Failed!.Keys.SequenceEqual(["relay", "drive"]) && Row(Phone)!.Failed!["relay"] == "otherGroup";
            case "parts":
                return Row(Phone)!.Parts!.Keys.SequenceEqual(["tasks", "goals"]) && Row(Phone)!.Parts!["goals"] == new SyncPartReceipt(At(10, 30), "taken") && Row(Phone)!.Parts!["tasks"].At == At(10, 0);
            case "history":
                return Row(Phone)!.History!.Select(month => month.Month).SequenceEqual(["2027-03", "2027-02", "2027-01"]) && Row(Phone)!.History![1].Version == At(10, 0);
            case "the":
                return file!.Select(row => row.From).SequenceEqual([Phone]) && Row(Gone) is null && Row(Tablet) is null;
            case "nothing":
                return file is { Count: 0 };
            default:
                return file is null;
        }
    }

    sealed record LegacyFile(int FormatVersion, SyncDeviceCard Device, IReadOnlyList<SyncSession> Sessions, IReadOnlyList<SyncDrift> Drift, IReadOnlyList<SyncDocument> Documents);

    // ---------------------------------------------------------------- fixtures

    static JsonObject TimesJson(IReadOnlyDictionary<string, DateTimeOffset> times) => new(times.Select(pair => KeyValuePair.Create(pair.Key, (JsonNode?)T(pair.Value))));
}
