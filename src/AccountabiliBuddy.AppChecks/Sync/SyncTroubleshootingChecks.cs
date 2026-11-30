using AccountabiliBuddy.App.Services.Backup;
using AccountabiliBuddy.App.Services.Sync;
using AccountabiliBuddy.App.ViewModels;
using AccountabiliBuddy.AppChecks.Archive;
using AccountabiliBuddy.AppChecks.Calendar;
using AccountabiliBuddy.AppChecks.Goals;
using AccountabiliBuddy.AppChecks.Labels;
using AccountabiliBuddy.AppChecks.Lunch;
using AccountabiliBuddy.AppChecks.Settings;
using AccountabiliBuddy.AppChecks.Shared;
using AccountabiliBuddy.AppChecks.Shell;
using AccountabiliBuddy.AppChecks.Sync;
using AccountabiliBuddy.AppChecks.Tasks;
using AccountabiliBuddy.AppChecks.TodayPage;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using G = AccountabiliBuddy.Core.Goals;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AccountabiliBuddy.AppChecks.Sync;

/// <summary>
/// SYNC1b (ADR 86): the PC's sync troubleshooting. The confirmation board, the receiver-local record, the unreadable files, re-read and send
/// again (idempotence, the relay's pacing and quota rules, no relay delete outside leaving), the log and the report (nothing private in them),
/// the stale-file removal (own files only) and the session rules. Names start with "sync1b/". Temp databases, fakes, no network.
/// </summary>

internal static class SyncTroubleshootingChecks
{
    static readonly Guid PhoneId = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");
    static readonly Guid TabletId = Guid.Parse("cccccccc-0000-0000-0000-00000000000c");
    static readonly DateTimeOffset Start = new(2027, 3, 1, 10, 0, 0, TimeSpan.Zero);

    public static async Task RunAsync(Chk check)
    {
        PureChecks(check);
        await CoordinatorChecks(check);
        await RereadChecks(check);
        await RelayChecks(check);
        await HistoryChecks(check);
        await StaleChecks(check);
        await SyncTroubleshootingFixChecks.RunAsync(check);
        await SessionChecks(check);
    }

    // ------------------------------------------------------------------------------------------------------ pure

    static void PureChecks(Chk check)
    {
        var self = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
        DateTimeOffset t(int h, int m) => new(2027, 3, 1, h, m, 0, TimeSpan.Zero);
        DateTimeOffset now = t(12, 0);

        // The board: a PC on folder + relay, a phone on the relay only (SYNC1a review).
        var sendLog = new SyncSendLog(new SqliteJsonDocumentStore(new LocalDatabase(DataDirGuard.NewFolder("sync1b-pure")), new Clock(now)));
        sendLog.Record("folder", t(11, 50), t(11, 50));
        sendLog.Record("relay", t(11, 50), t(11, 50));
        var card = new SyncDeviceCard(PhoneId, "Phone", SyncDeviceCard.KindPhone, "0.1.78", t(11, 55), [SyncDeviceCard.MethodRelay], false, new Dictionary<Guid, DateTimeOffset> { [self] = t(11, 50) });
        var receipt = new SyncReceipt(self, t(11, 50), new Dictionary<string, DateTimeOffset> { ["relay"] = t(11, 50) }, null, new Dictionary<string, SyncPartReceipt> { ["tasks"] = new(t(11, 50), "taken"), ["goals"] = new(t(11, 50), "off") });
        var file = new SyncFile(SyncFile.CurrentFormatVersion, card, [], [], null, [], Receipts: [receipt]);
        var device = new ReceivedDevice(file, t(11, 56), "relay", [1]);
        SyncBoard board = SyncBoardBuilder.Build(now, self, ["folder", "relay"], [device], SyncReceiptsLocal.Empty, sendLog, _ => TimeSpan.FromMinutes(5));
        SyncDot folderDot = board.Methods.First(m => m.Method == "folder").Devices[0].Dot;
        SyncDot relayDot = board.Methods.First(m => m.Method == "relay").Devices[0].Dot;
        check("sync1b/board: the phone uses the relay only: the folder row is grey 'not used by that device', never red; the relay row is green",
            folderDot is { Color: SyncDotColor.Grey, Reason: SyncDotReason.MethodNotUsed } && relayDot is { Color: SyncDotColor.Green, Reason: SyncDotReason.Confirmed }, $"{folderDot}/{relayDot}");
        List<SyncBoardPart> parts = board.Methods[0].Devices[0].Parts.ToList();
        check("sync1b/board: the items under a device: tasks green (taken), goals grey (off there), the rest without a report is yellow",
            parts.First(p => p.Code == "tasks").Dot.Color == SyncDotColor.Green && parts.First(p => p.Code == "goals").Dot.Color == SyncDotColor.Grey
            && parts.First(p => p.Code == "sessions").Dot.Reason == SyncDotReason.NoReport, string.Join(",", parts.Select(p => p.Code + ":" + p.Dot.Color)));
        SyncBoard nothingSent = SyncBoardBuilder.Build(now, self, ["relay"], [device], SyncReceiptsLocal.Empty, new SyncSendLog(new SqliteJsonDocumentStore(new LocalDatabase(DataDirGuard.NewFolder("sync1b-pure")), new Clock(now))), _ => TimeSpan.FromMinutes(5));
        check("sync1b/board: this PC has put nothing out yet: grey 'not on this way yet', no red", nothingSent.Methods[0].Devices[0].Dot is { Color: SyncDotColor.Grey, Reason: SyncDotReason.NotSent });
        SyncBoard alone = SyncBoardBuilder.Build(now, self, ["relay"], [], SyncReceiptsLocal.Empty, sendLog, _ => null);
        SyncBoard none = SyncBoardBuilder.Build(now, self, [], [], SyncReceiptsLocal.Empty, sendLog, _ => null);
        check("sync1b/board: alone with a method on: 'No other devices yet' (no rows, no red); no method on: 'Not syncing'", alone.NoOtherDevices && !alone.NotSyncing && none.NotSyncing && none.Methods.Count == 0);
        var oldFile = file with { Receipts = null };
        SyncBoard older = SyncBoardBuilder.Build(now, self, ["relay"], [device with { File = oldFile }], SyncReceiptsLocal.Empty, sendLog, _ => TimeSpan.FromMinutes(5));
        check("sync1b/board: an older app (no receipts) is yellow 'older app', not red", older.Methods[0].Devices[0].Dot is { Color: SyncDotColor.Yellow, Reason: SyncDotReason.OlderApp });
        IReadOnlyDictionary<Guid, string> ordinals = SyncBoardBuilder.Ordinals([card, card with { DeviceId = TabletId, Kind = "pc" }, card with { DeviceId = Guid.NewGuid() }]);
        check("sync1b/board: devices are numbered by kind (PC 1, Phone 1, Phone 2)", ordinals[TabletId] == "PC 1" && ordinals.Values.Count(v => v.StartsWith("Phone")) == 2);

        // The send log: what the receiver's last file could have confirmed.
        var log = new SyncSendLog(new SqliteJsonDocumentStore(new LocalDatabase(DataDirGuard.NewFolder("sync1b-pure")), new Clock(now)));
        log.Record("relay", t(10, 0), t(10, 0));
        log.Record("relay", t(10, 30), t(10, 30));
        log.Record("relay", t(11, 0), t(11, 0));
        SyncSentFacts? facts = log.Facts(t(10, 40));
        check("sync1b/sendlog: the receiver wrote at 10:40: my newest is 11:00 (reached 11:00), the newest that had reached the relay by then is 10:30",
            facts is not null && facts.Newest == t(11, 0) && facts.ReachedAt["relay"] == t(11, 0) && facts.PreviousSentAt!["relay"] == t(10, 30), facts?.PreviousSentAt?["relay"].ToString() ?? "null");
        check("sync1b/sendlog: nothing put yet gives no facts", new SyncSendLog(new SqliteJsonDocumentStore(new LocalDatabase(DataDirGuard.NewFolder("sync1b-pure")), new Clock(now))).Facts(t(10, 0)) is null);

        // The pacer: never more than 30 starts in any 60 seconds, however many are asked for.
        DateTimeOffset clockNow = t(12, 0);
        var starts = new List<DateTimeOffset>();
        var pacer = new RelayRequestPacer(() => clockNow, (span, _) => { clockNow += span; return Task.CompletedTask; });
        for (int i = 0; i < 100; i++)
        {
            pacer.WaitAsync(CancellationToken.None).GetAwaiter().GetResult();
            starts.Add(clockNow);
        }

        int widest = starts.Max(first => starts.Count(other => other >= first && other - first < TimeSpan.FromMinutes(1)));
        check("sync1b/pacer: 100 requests are spread so no minute holds more than 30 (and it takes over 3 minutes)", widest <= RelayRequestPacer.PerMinute && starts[^1] - starts[0] > TimeSpan.FromMinutes(3), $"widest={widest}");

        // The unreadable list: Ignore hides a line only.
        var clock = new Clock(now);
        var files = new SyncUnreadableFiles(clock);
        files.Report("folder", "aaaaaaaaaaaa.absync", "damaged", PhoneId, false);
        string key = files.All[0].Key;
        files.Ignore("folder", key);
        bool hidden = files.Shown.Count == 0 && files.All.Count == 1;
        files.Report("folder", "aaaaaaaaaaaa.absync", "damaged", PhoneId, false);
        bool staysHidden = files.Shown.Count == 0;
        files.Report("folder", "aaaaaaaaaaaa.absync", "tooBig", PhoneId, false);
        check("sync1b/unreadable: Ignore only hides the line; the same problem stays hidden, a different one shows again", hidden && staysHidden && files.Shown.Count == 1);
        files.Report("drive", "dup", SyncUnreadableFile.OwnCopy, null, true);
        check("sync1b/unreadable: a leftover of another group or this PC's own extra copy is information, not a problem",
            files.All.First(f => f.Method == "drive") is { IsProblem: false, OwnStale: true } && files.All.First(f => f.Method == "folder").IsProblem);
        files.Clear("folder", "aaaaaaaaaaaa.absync");
        files.Prune("drive", new HashSet<string>());
        check("sync1b/unreadable: a file that reads now or is gone leaves the list", files.All.Count == 0);

        // A backup never carries receipts (ADR 55, SYNC1a review): the removed device's backup file is built without them.
        MethodInfo forBackup = typeof(DeviceBackupService).GetMethod("ForBackup", BindingFlags.NonPublic | BindingFlags.Static)!;
        var withReceipts = (SyncFile)forBackup.Invoke(null, [file])!;
        check("sync1b/backup: the removed-device backup is built without receipts", file.Receipts is { Count: 1 } && withReceipts.Receipts is null);

        // The report's folder rule.
        check("sync1b/export: a place inside the sync folder is refused; outside, and a sibling folder with the same start, are fine",
            SyncDiagnosticsExport.RefusalFor(@"C:\Sync\Group\report.txt", @"C:\Sync\Group") is not null
            && SyncDiagnosticsExport.RefusalFor(@"C:\Sync\Group\deep\er\report.txt", @"C:\Sync\Group\") is not null
            && SyncDiagnosticsExport.RefusalFor(@"C:\Users\x\Documents\report.txt", @"C:\Sync\Group") is null
            && SyncDiagnosticsExport.RefusalFor(@"C:\Sync\Group2\report.txt", @"C:\Sync\Group") is null
            && SyncDiagnosticsExport.RefusalFor(@"C:\Sync\report.txt", null) is null);
    }

    // ------------------------------------------------------------------------------------------------------ coordinator

    static async Task CoordinatorChecks(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Start);
        (GoalSyncDevice phone, SyncFile phoneFile) = w.Phone("Fable's Pixel", PhoneId, Start.AddMinutes(5));
        Guid self = w.Self;

        // Alone: nothing is written (works alone).
        SyncFile alone = await w.BuildAsync();
        check("sync1b/receipts: alone in the group the file carries no receipts list", alone.Receipts is null);

        // A file arrives by the relay: the method and the parts are recorded; nothing is written because of it.
        w.OwnDataChanged = 0;
        w.Clock.Now = Start.AddMinutes(6);
        string? answer = await w.Coordinator.AcceptSealedAsync(w.Seal(phoneFile), "relay", w.NameOf(PhoneId));
        SyncReceipt? row = w.Receipts.Row(PhoneId);
        check("sync1b/accept: a file by the relay is accepted; the record has the method's time, the held time and the parts it came to",
            answer is null && row is { } r && r.ByMethod!["relay"] == phoneFile.Device.WrittenAt && r.Held == phoneFile.Device.WrittenAt
            && r.Parts!["goals"].State == "taken" && r.Parts["tasks"].State == "absent" && r.Parts["sessions"].State == "taken" && r.Parts["dayPlan"].State == "absent",
            JsonSerializer.Serialize(row, SyncJson.Options));
        check("sync1b/accept: receiving a file never triggers a write (no own-data change, so receipts can't loop)", w.OwnDataChanged == 0, $"events={w.OwnDataChanged}");

        // The method is recorded before the 'already has newer data' decision.
        (_, SyncFile older) = w.Phone("Fable's Pixel", PhoneId, Start.AddMinutes(2));
        string? late = await w.Coordinator.AcceptSealedAsync(w.Seal(older), "drive", w.NameOf(PhoneId));
        check("sync1b/accept: a copy that came late by another way is refused as older, yet that way is recorded as working",
            late is not null && late.Contains("newer data", StringComparison.Ordinal) && w.Receipts.Row(PhoneId)!.ByMethod!["drive"] == older.Device.WrittenAt);

        // Now the file carries a list: one row for the phone; the phone's receipt on its side makes the board.
        SyncFile own = await w.BuildAsync();
        check("sync1b/receipts: with another device known, this PC's file lists what it holds of it (id, times, codes)",
            own.Receipts is { Count: 1 } list && list[0].From == PhoneId && list[0].ByMethod!.ContainsKey("relay") && list[0].Parts is not null);
        SyncFile qr = SyncFileBuilder.ForQr(own, TimeZoneInfo.Utc);
        check("sync1b/receipts: a QR file carries none", qr.Receipts is null);
        w.Receipts.Forget(new HashSet<Guid>([PhoneId]));
        check("sync1b/receipts: with another active device and nothing held of it the list is empty, not missing (older apps and QR files have none)",
            w.Receipts.ForFile(self, new HashSet<Guid> { self, PhoneId }) is { Count: 0 } && w.Receipts.ForFile(self, new HashSet<Guid> { self }) is null);

        // The record is device-local: not in any backup kind.
        check("sync1b/receipts: the record lives in sync.* documents (device-local state, in no backup)",
            SyncReceiptsStore.DocumentKey.StartsWith("sync.", StringComparison.Ordinal) && SyncSendLog.DocumentKey.StartsWith("sync.", StringComparison.Ordinal)
            && DeviceSettingsRegistry.Unclassified([SyncReceiptsStore.DocumentKey, SyncSendLog.DocumentKey]).Count == 0 && !DeviceSettingsRegistry.IsDevice(SyncReceiptsStore.DocumentKey));

        // Unreadable files: damaged, newer format, another group; the failure goes to the device the name says.
        w.Clock.Now = Start.AddMinutes(10);
        byte[] good = w.Seal(phoneFile with { Device = phoneFile.Device with { WrittenAt = Start.AddMinutes(9) } });
        byte[] bad = [.. good];
        bad[30] ^= 0xFF;
        string? damaged = await w.Coordinator.AcceptSealedAsync(bad, "folder", w.NameOf(PhoneId));
        SyncUnreadableFile? entry = w.Unreadable.All.FirstOrDefault();
        SyncReceipt? failedRow = w.Receipts.Row(PhoneId);
        check("sync1b/unreadable: a damaged file by the folder is listed (method, whose by its name, reason) and the phone's row says it failed there, at this PC's time",
            damaged == SyncCoordinator.CannotReadReason && entry is { Method: "folder", Reason: "damaged", IsProblem: true, OwnStale: false } && entry.Device == PhoneId
            && failedRow!.Failed!["folder"] == "damaged" && failedRow.FailedAt!["folder"] == w.Clock.Now, JsonSerializer.Serialize(entry));
        string? repaired = await w.Coordinator.AcceptSealedAsync(good, "folder", w.NameOf(PhoneId));
        check("sync1b/unreadable: the same name reading fine clears the line and the failure", repaired is null && w.Unreadable.All.Count == 0 && w.Receipts.Row(PhoneId)!.Failed is null);
        byte[] newer = SealJson(w, JsonSerializer.Serialize(phoneFile, SyncJson.Options).Replace("\"formatVersion\":1", "\"formatVersion\":9"));
        await w.Coordinator.AcceptSealedAsync(newer, "drive", w.NameOf(TabletId));
        check("sync1b/unreadable: a file of a newer format is listed as such (the name belongs to no known device)",
            w.Unreadable.All.FirstOrDefault(f => f.Method == "drive") is { Reason: "newerFormat", Device: null });
        var otherKey = SyncKey.FromSecret(Enumerable.Range(77, SyncKey.SecretBytes).Select(i => (byte)i).ToArray());
        string? other = await w.Coordinator.AcceptSealedAsync(SyncFileCodec.Seal(phoneFile, otherKey), "relay", "0123456789ab.absync");
        SyncUnreadableFile? leftover = w.Unreadable.All.FirstOrDefault(f => f.Method == "relay");
        check("sync1b/unreadable: another group's file is a leftover (information), and no failure goes into any device's row",
            other == SyncCoordinator.OtherGroupReason && leftover is { Reason: "otherGroup", IsProblem: false } && w.Receipts.Row(PhoneId)!.Failed is null);
    }

    static byte[] SealJson(SyncTroubleshootingWorld w, string json)
    {
        // The same way SyncFileCodec seals, for JSON the records cannot make.
        MethodInfo deflate = typeof(SyncFileCodec).GetMethod("Deflate", BindingFlags.NonPublic | BindingFlags.Static)!;
        byte[] compressed = (byte[])deflate.Invoke(null, [System.Text.Encoding.UTF8.GetBytes(json)])!;
        byte[] output = new byte[4 + 4 + 12 + compressed.Length + 16];
        "ABS1"u8.CopyTo(output);
        Convert.FromHexString(w.Key.GroupId).CopyTo(output, 4);
        Span<byte> nonce = output.AsSpan(8, 12);
        System.Security.Cryptography.RandomNumberGenerator.Fill(nonce);
        using var aes = new System.Security.Cryptography.AesGcm(w.Key.Key, 16);
        aes.Encrypt(nonce, compressed, output.AsSpan(20, compressed.Length), output.AsSpan(20 + compressed.Length, 16));
        return output;
    }

    // ------------------------------------------------------------------------------------------------------ re-read

    static async Task RereadChecks(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Start);
        (GoalSyncDevice phone, SyncFile phoneFile) = w.Phone("Fable's Pixel", PhoneId, Start.AddMinutes(5));
        (GoalSyncDevice tablet, SyncFile tabletFile) = w.Phone("Tablet", TabletId, Start.AddMinutes(6), version: "0.1.77");
        G.Goal goal = GoalSyncDevice.Habit(Guid.Parse("44444444-0000-0000-0000-0000000000e1"), AccountabiliBuddy.App.Services.Goals.GoalDefaults.WorkAreaId, w.SeededTitle, Start);
        await phone.Goals.AddGoalAsync(goal);
        phoneFile = phone.File() with { };
        phoneFile = phoneFile with { Device = phoneFile.Device with { AppVersion = "0.1.78", WrittenAt = Start.AddMinutes(5), Methods = [SyncDeviceCard.MethodFolder] } };
        File.WriteAllBytes(Path.Combine(w.Folder, w.NameOf(PhoneId)), w.Seal(phoneFile));
        File.WriteAllBytes(Path.Combine(w.Folder, w.NameOf(TabletId)), w.Seal(tabletFile));
        w.Clock.Now = Start.AddMinutes(10);

        string first = await w.Troubleshoot.RereadAllAsync();
        string goalsBefore = JsonSerializer.Serialize(AccountabiliBuddy.App.Services.Goals.GoalStore.ToSync(w.GoalStore.Lists), SyncJson.Options);
        string receivedBefore = (await w.Docs.LoadAsync<JsonElement>("sync.received")).GetRawText();
        string configBefore = JsonSerializer.Serialize(w.Config.Current, SyncJson.Options);
        int ownBefore = w.OwnDataChanged;
        int configBeforeCount = w.ConfigChanged;
        int goalsEventsBefore = w.GoalsChanged;
        int clashBefore = w.Clashes;
        int receivedEvents = 0;
        w.Received.Changed += (_, _) => receivedEvents++;
        string second = await w.Troubleshoot.RereadAllAsync();
        string goalsAfter = JsonSerializer.Serialize(AccountabiliBuddy.App.Services.Goals.GoalStore.ToSync(w.GoalStore.Lists), SyncJson.Options);
        string receivedAfter = (await w.Docs.LoadAsync<JsonElement>("sync.received")).GetRawText();
        check("sync1b/reread: the first re-read reads both files and says so in counts only", first.StartsWith("Re-read 2 files · 0 problems", StringComparison.Ordinal) && !first.Contains(w.SeededTitle, StringComparison.Ordinal), first);
        check("sync1b/reread: a second re-read changes nothing: 0 received-list events, 0 own-data events, 0 goal-store events, 0 settings events, 0 clash prompts, the lists are equal",
            second.StartsWith("Re-read 2 files · 0 problems", StringComparison.Ordinal) && receivedEvents == 0 && w.OwnDataChanged == ownBefore && w.GoalsChanged == goalsEventsBefore
            && w.ConfigChanged == configBeforeCount && w.Clashes == clashBefore && goalsBefore == goalsAfter && receivedBefore == receivedAfter
            && configBefore == JsonSerializer.Serialize(w.Config.Current, SyncJson.Options), $"{second} received={receivedEvents} own={w.OwnDataChanged - ownBefore} goals={w.GoalsChanged - goalsEventsBefore} config={w.ConfigChanged - configBeforeCount}");
        check("sync1b/reread: the goal arrived once, from the file, and the phone's seeded title stays out of the result line", goalsAfter.Contains(w.SeededTitle, StringComparison.Ordinal) && !second.Contains(w.SeededTitle, StringComparison.Ordinal));

        // The log and the report hold no private text. Seed a title, a device name, a device id, a file name, the relay address, the folder path.
        w.Log.Flush(everything: true);
        string report = w.Troubleshoot.BuildReport();
        string logText = File.ReadAllText(Path.Combine(w.Dir, "sync.log"));
        string[] seeds = [w.SeededTitle, "Fable's Pixel", "Pixel", PhoneId.ToString("D"), PhoneId.ToString("N"), w.NameOf(PhoneId), w.NameOf(PhoneId)[..12], w.NameOf(TabletId)[..12], "relay.example.test", w.Folder, Path.GetFileName(w.Folder), w.Key.GroupId, Environment.MachineName, "tasks-ui-checks"];
        string leaked = string.Join(",", seeds.Where(seed => seed.Length > 0 && (report.Contains(seed, StringComparison.OrdinalIgnoreCase) || logText.Contains(seed, StringComparison.OrdinalIgnoreCase))));
        check("sync1b/privacy: the log and the report hold no seeded title, device name, device id, file name, relay address, folder path or group id", leaked.Length == 0, leaked);
        check("sync1b/privacy: every log line is a time, a method or a note, and numbers", logText.Split('\n', StringSplitOptions.RemoveEmptyEntries).All(line => Regex.IsMatch(line.Trim(), @"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ (folder|drive|relay|qr|file) (send|read|history)( quiet)?( [a-z]+=\d+)+$|^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ note [a-z-]+$")), logText);
        check("sync1b/privacy: the report numbers devices by kind and carries their app versions", report.Contains("Phone 1", StringComparison.Ordinal) && report.Contains("app 0.1.78", StringComparison.Ordinal));

        // Saving the report: refused inside the sync folder, written outside, never sent.
        string inside = Path.Combine(w.Folder, "report.txt");
        string outside = Path.Combine(w.Dir, "report.txt");
        string refused = await w.Troubleshoot.ExportAsync(inside);
        string saved = await w.Troubleshoot.ExportAsync(outside);
        check("sync1b/export: a place inside the sync folder is refused (nothing written); outside it the file is saved",
            refused.Contains("outside your sync folder", StringComparison.Ordinal) && !File.Exists(inside) && File.Exists(outside) && saved.StartsWith("Saved", StringComparison.Ordinal));

        // The log: 7 days kept, 512 KB at most, quiet passes folded, every 'no change' pass an hour apart is one line.
        var simClock = new Clock(Start);
        string logPath = Path.Combine(w.Dir, "sim.log");
        var sim = new SyncLog(logPath, simClock);
        for (int minute = 0; minute < 9 * 24 * 60; minute++)
        {
            simClock.Now = Start.AddMinutes(minute);
            foreach (string method in new[] { "folder", "drive", "relay" })
            {
                sim.Pass(method, SyncLogDirection.Read, files: 2, merged: minute % 997 == 0 ? 3 : 0, held: 0, skipped: 0, unreadable: 0, milliseconds: 40);
            }

            if (minute % 61 == 0)
            {
                sim.Pass("relay", SyncLogDirection.Send, 1, 0, 0, 0, 0, 12);
            }

            if (minute % 300 == 0)
            {
                sim.Flush();
            }
        }

        sim.Flush(everything: true);
        string[] simLines = File.ReadAllLines(logPath);
        DateTimeOffset oldest = DateTimeOffset.Parse(simLines[0].Split(' ')[0], null, System.Globalization.DateTimeStyles.AssumeUniversal);
        check("sync1b/log: after 9 simulated days the file holds at most 7 days and at most 512 KB", new FileInfo(logPath).Length <= SyncLog.MaxBytes && simClock.Now - oldest <= SyncLog.Keep + TimeSpan.FromHours(7), $"bytes={new FileInfo(logPath).Length} lines={simLines.Length} oldest={oldest:u}");
        check("sync1b/log: quiet passes are folded: an hour of 60 'no change' reads is one line, not 60", simLines.Count(line => line.Contains(" quiet ", StringComparison.Ordinal)) < 9 * 24 * 3 + 10 && simLines.Length < 9 * 24 * 6, $"lines={simLines.Length}");
    }

    // ------------------------------------------------------------------------------------------------------ relay

    static async Task RelayChecks(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Start, folderOn: false, relayOn: true);
        // 40 other devices' files on the relay (names are 12 hex characters) plus one goal-history-looking name and a too-big one.
        var sources = new List<Guid>();
        for (int i = 0; i < 40; i++)
        {
            Guid id = Guid.Parse($"d0000000-0000-0000-0000-{i + 1:D12}");
            sources.Add(id);
            (_, SyncFile f) = w.Phone("Device " + i, id, Start.AddMinutes(i + 1));
            byte[] bytes = w.Seal(f with { Device = f.Device with { Methods = [SyncDeviceCard.MethodRelay] } });
            w.Network.Files[w.NameOf(id)] = (bytes, "etag" + i, Start);
        }

        w.Clock.Now = Start.AddHours(1);
        w.Network.Log.Clear();
        w.Network.Times.Clear();
        string line = await w.Troubleshoot.RereadAllAsync();
        int gets = w.Network.Log.Count(entry => entry.StartsWith("GET", StringComparison.Ordinal));
        int widest = w.Network.Times.Max(first => w.Network.Times.Count(other => other >= first && other - first < TimeSpan.FromMinutes(1)));
        check("sync1b/relay-reread: 40 files are re-read with one listing and one download each, never more than 30 requests in any minute, no delete, no put",
            line.StartsWith("Re-read 40 files · 0 problems", StringComparison.Ordinal) && gets == 40 && w.Network.Log.Count(entry => entry == "LIST") == 1 && widest <= 30
            && w.Network.Deletes == 0 && !w.Network.Log.Any(entry => entry.StartsWith("PUT", StringComparison.Ordinal)), $"{line} gets={gets} widest={widest}");

        // Not again inside 5 minutes.
        w.Clock.Now += TimeSpan.FromMinutes(1);
        w.Network.Log.Clear();
        string again = await w.Troubleshoot.RereadAllAsync();
        check("sync1b/relay-reread: asked again within 5 minutes the relay is left alone (no request) and the line says when", w.Network.Log.Count == 0 && again.Contains("re-read a moment ago", StringComparison.Ordinal), again);
        w.Clock.Now += TimeSpan.FromMinutes(5);

        // A 429 ends the run.
        w.Network.Log.Clear();
        w.Network.TooManyOnGet = count => count >= 7;
        int before = w.Network.Log.Count;
        string stopped = await w.Troubleshoot.RereadAllAsync();
        int getsAfter = w.Network.Log.Count(entry => entry.StartsWith("GET", StringComparison.Ordinal));
        check("sync1b/relay-reread: a 429 answer ends the run at once (no retry, no more downloads) and the line says so",
            stopped.Contains("stopped early", StringComparison.Ordinal) && getsAfter <= 2 && w.Network.Deletes == 0, $"{stopped} gets={getsAfter}");
        w.Network.TooManyOnGet = null;
        w.Clock.Now += TimeSpan.FromMinutes(6);

        // Never alongside a goal history pass: the pass waits for the re-read's gate.
        var historyDevice = new GoalHistoryDevice("H", Guid.Parse("f0000000-0000-0000-0000-0000000000f1"), w.Clock, w.Key);
        w.RelayService.GoalHistory = historyDevice.History;
        var gate = new TaskCompletionSource();
        w.Network.GetGate = gate.Task;
        w.Network.Log.Clear();
        Task<string> held = w.Troubleshoot.RereadAllAsync();
        await Task.Delay(150);
        Task history = w.RelayService.HistoryAsync(force: true);
        await Task.Delay(250);
        int listsWhileHeld = w.Network.Log.Count(entry => entry == "LIST");
        gate.SetResult();
        await held;
        await history;
        check("sync1b/relay-reread: a goal history pass never runs alongside a re-read (it waits: one listing while the re-read is held, the pass lists after it)",
            listsWhileHeld == 1 && w.Network.Log.Count(entry => entry == "LIST") >= 2, $"whileHeld={listsWhileHeld} total={w.Network.Log.Count(entry => entry == "LIST")}");
        w.RelayService.GoalHistory = null;
        historyDevice.Dispose();

        // No relay delete outside leaving: the stale-file action on a relay entry does nothing.
        w.Unreadable.Report("relay", "0123456789ab.absync", SyncUnreadableFile.OwnCopy, w.Self, ownStale: true);
        SyncUnreadableFile relayEntry = w.Unreadable.All.First(entry => entry.Method == "relay");
        string removeLine = await w.Troubleshoot.RemoveStaleAsync(relayEntry);
        var row = new SyncUnreadableRowViewModel(relayEntry, new Dictionary<Guid, string>(), w.Clock.Now, TimeZoneInfo.Utc, canRemoveStale: true);
        check("sync1b/relay-stale: 'Remove my stale file' is never offered on the relay and does nothing there (no DELETE; ADR 46: only when a device leaves)",
            !row.CanRemoveStale && w.Network.Deletes == 0 && removeLine.StartsWith("Couldn't", StringComparison.Ordinal), removeLine);
        w.Unreadable.Clear("relay", "0123456789ab.absync");

        // Send again: the sync file goes up; no delete.
        w.Clock.Now += TimeSpan.FromMinutes(2);
        w.Network.Log.Clear();
        string sent = await w.Troubleshoot.SendAgainAsync();
        check("sync1b/send-again: this PC's file is put again on the relay (one PUT, no delete), at most once a minute",
            w.Network.Log.Count(entry => entry.StartsWith("PUT", StringComparison.Ordinal)) == 1 && w.Network.Deletes == 0 && sent.StartsWith("Sent to 1 place", StringComparison.Ordinal)
            && (await w.Troubleshoot.SendAgainAsync()).Contains("a moment ago", StringComparison.Ordinal), sent);
    }

    // ------------------------------------------------------------------------------------------------------ goal history

    static async Task HistoryChecks(Chk check)
    {
        SyncKey key = SyncKey.FromSecret(Enumerable.Range(41, SyncKey.SecretBytes).Select(i => (byte)i).ToArray());
        var clock = new Clock(new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero));
        var backend = new GoalHistoryBackend(clock) { EnforceRate = true };
        Guid roller = Guid.Parse("a0000000-0000-0000-0000-000000000000");
        Guid me = Guid.Parse("b0000000-0000-0000-0000-000000000001");
        var candidates = GoalHistoryNames.Candidates(key.GroupId, ".absync", [roller, me], 2045);
        backend.OwnerOf = name => candidates.TryGetValue(name, out G.GoalHistoryFileKey? fileKey) ? fileKey.DeviceId : null;
        backend.PutAudit = name => candidates.TryGetValue(name, out G.GoalHistoryFileKey? fileKey) && fileKey.Kind == G.GoalHistoryFileKind.Month
            && fileKey.DeviceId != roller && !G.GoalHistoryRules.IsOpen(fileKey.Year, fileKey.Month!.Value, clock.Now);
        using var device = new GoalHistoryDevice("Me", me, clock, key);
        Guid goalId = Guid.Parse("33333333-0000-0000-0000-0000000000a1");
        await device.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(goalId, AccountabiliBuddy.App.Services.Goals.GoalDefaults.WorkAreaId, "Run", clock.Now));
        for (int month = 1; month <= 11; month++)
        {
            await device.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), goalId, new DateOnly(2026, month, 3), null, 1, G.GoalEntrySource.Hand, new DateTimeOffset(2026, month, 3, 12, 0, 0, TimeSpan.Zero)));
        }

        device.Known[roller] = (true, clock.Now);
        var store = new GoalHistoryFakeStore(backend, relay: true, me);
        GoalHistoryRun first = await device.History.RunAsync(store, CancellationToken.None);
        Dictionary<string, int> putsAfterFirst = backend.Puts.ToDictionary(pair => pair.Key, pair => pair.Value);
        Dictionary<string, byte[]> bytesAfterFirst = backend.Files.ToDictionary(pair => pair.Key, pair => pair.Value.Bytes);
        bool onlyOpen = putsAfterFirst.Keys.All(name => candidates.TryGetValue(name, out G.GoalHistoryFileKey? fileKey) && fileKey.Kind == G.GoalHistoryFileKind.Month && G.GoalHistoryRules.IsOpen(fileKey.Year, fileKey.Month!.Value, clock.Now));

        // Send my files again: the kept months (the two open ones) are put again as the very same bytes, through the same rules.
        clock.Now += TimeSpan.FromMinutes(20);
        await device.History.ResendKeptAsync("relay");
        store.ResetRequests();
        GoalHistoryRun resent = await device.History.RunAsync(store, CancellationToken.None);
        int rePuts = backend.Puts.Sum(pair => pair.Value - putsAfterFirst.GetValueOrDefault(pair.Key));
        bool sameBytes = bytesAfterFirst.All(pair => backend.Files.TryGetValue(pair.Key, out var now) && now.Bytes.AsSpan().SequenceEqual(pair.Value));
        check("sync1b/send-again-history: on the relay a non-roller puts again only its open months, as the same bytes; no finished month (put audit: 0 violations), no delete, within the pass's 40 requests",
            first.Ran && onlyOpen && putsAfterFirst.Count is >= 1 and <= 2 && rePuts >= 1 && rePuts <= 2 && sameBytes && backend.PutViolations == 0 && backend.Deleted.Count == 0 && store.Requests <= 40 && resent.Ran,
            $"first puts={putsAfterFirst.Count} rePuts={rePuts} sameBytes={sameBytes} violations={backend.PutViolations} deleted={backend.Deleted.Count} requests={store.Requests} onlyOpen={onlyOpen} ran={first.Ran}/{resent.Ran}");

        // A month that rolled up and was removed is never put again; with an older app in the group nothing is written at all.
        G.GoalHistoryFileKey finished = G.GoalHistoryFileKey.ForMonth(me, 2026, 3);
        string finishedName = GoalHistoryNames.NameFor(key.GroupId, finished, ".absync");
        device.State.Value.Transport("relay").Removed.Add(GoalHistoryNames.MonthText(2026, 3));
        device.Versions[roller] = "0.1.70";
        clock.Now += TimeSpan.FromMinutes(20);
        await device.History.ResendKeptAsync("relay");
        int putsBeforeGate = backend.Puts.Values.Sum();
        GoalHistoryRun gated = await device.History.RunAsync(store, CancellationToken.None);
        check("sync1b/send-again-history: with a device on an app that doesn't know history files nothing is put (the gate stays), and a removed month is never put again",
            backend.Puts.Values.Sum() == putsBeforeGate && gated.Gated >= 1 && !backend.Files.ContainsKey(finishedName), $"gated={gated.Gated}");

        // Re-read goal history (full): every listed file is read once again through the normal pass (its request cap stays).
        device.Versions.Remove(roller);
        await device.History.ForceRereadAsync("relay");
        store.ResetRequests();
        GoalHistoryRun reread = await device.History.RunAsync(store, CancellationToken.None);
        check("sync1b/reread-history: the full re-read goes through the normal pass: new to the group again, at most 40 requests, no put of a finished month, no delete",
            reread.Ran && store.Requests <= 40 && backend.PutViolations == 0 && backend.Deleted.Count == 0, $"requests={store.Requests} violations={backend.PutViolations}");
    }

    // ------------------------------------------------------------------------------------------------------ stale files

    static async Task StaleChecks(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Start, folderOn: true, driveOn: true);
        string own = w.NameOf(w.Self);
        string stem = Path.GetFileNameWithoutExtension(own);
        (_, SyncFile phoneFile) = w.Phone("Phone", PhoneId, Start.AddMinutes(5));
        File.WriteAllBytes(Path.Combine(w.Folder, w.NameOf(PhoneId)), w.Seal(phoneFile));
        string ownCopy = stem + " (conflict 2027-03-01).absync";
        string phoneCopy = Path.GetFileNameWithoutExtension(w.NameOf(PhoneId)) + " (conflict 2027-03-01).absync";
        File.WriteAllBytes(Path.Combine(w.Folder, own), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(w.Folder, ownCopy), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(w.Folder, phoneCopy), [1, 2, 3]);
        await w.FolderService.ReadNowAsync();
        SyncUnreadableFile? copy = w.Unreadable.All.FirstOrDefault(entry => entry.Method == "folder" && entry.Reason == SyncUnreadableFile.OwnCopy);
        check("sync1b/stale-folder: this PC's own conflict copy is listed as stale; another device's copy and its file are not", copy is { OwnStale: true } && w.Unreadable.All.Count(entry => entry.Method == "folder") == 1, JsonSerializer.Serialize(w.Unreadable.All.Select(entry => entry.Reason)));
        bool refusedOthers = await w.FolderService.RemoveOwnStaleAsync(phoneCopy) == SyncRemoveOutcome.Refused && await w.FolderService.RemoveOwnStaleAsync(w.NameOf(PhoneId)) == SyncRemoveOutcome.Refused && await w.FolderService.RemoveOwnStaleAsync(own) == SyncRemoveOutcome.Refused
            && await w.FolderService.RemoveOwnStaleAsync(@"..\" + ownCopy) == SyncRemoveOutcome.Refused && await w.FolderService.RemoveOwnStaleAsync("notes.txt") == SyncRemoveOutcome.Refused;
        bool removedOwn = await w.FolderService.RemoveOwnStaleAsync(ownCopy) == SyncRemoveOutcome.Removed;
        check("sync1b/stale-folder: removal touches this PC's own extra copy only (not another device's file or copy, not its own current file, no path tricks)",
            refusedOthers && removedOwn && !File.Exists(Path.Combine(w.Folder, ownCopy)) && File.Exists(Path.Combine(w.Folder, phoneCopy)) && File.Exists(Path.Combine(w.Folder, w.NameOf(PhoneId))) && File.Exists(Path.Combine(w.Folder, own)));

        // Drive: a duplicate of this PC's name; another device's file under the same listing.
        string ownId = w.Drive.Add(own, [1]);
        string dupId = w.Drive.Add(own, [2]);
        string phoneId = w.Drive.Add(w.NameOf(PhoneId), w.Seal(phoneFile));
        await w.DriveService.ReadNowAsync();
        SyncUnreadableFile? duplicate = w.Unreadable.All.FirstOrDefault(entry => entry.Method == "drive" && entry.Reason == SyncUnreadableFile.OwnCopy);
        check("sync1b/stale-drive: a second file of this PC's name is listed as stale", duplicate is { OwnStale: true } && duplicate.Name == dupId, JsonSerializer.Serialize(w.Unreadable.All.Select(entry => entry.Reason + entry.Name)));
        bool drivePhoneRefused = await w.DriveService.RemoveOwnStaleAsync(phoneId) == SyncRemoveOutcome.Refused && await w.DriveService.RemoveOwnStaleAsync(ownId) == SyncRemoveOutcome.Refused && w.Drive.Deleted.Count == 0;
        bool driveDup = await w.DriveService.RemoveOwnStaleAsync(dupId) == SyncRemoveOutcome.Removed;
        check("sync1b/stale-drive: removal deletes the duplicate only (never another device's file, never this PC's current one)",
            drivePhoneRefused && driveDup && w.Drive.Deleted.SequenceEqual([dupId]) && w.Drive.Files.ContainsKey(phoneId) && w.Drive.Files.ContainsKey(ownId));
        string notOwn = await w.Troubleshoot.RemoveStaleAsync(new SyncUnreadableFile("drive", "k", phoneId, "damaged", w.Clock.Now, PhoneId, OwnStale: false, Ignored: false));
        check("sync1b/stale: an entry that is not this PC's own is refused by the service before any method is asked", notOwn.Contains("isn't this PC's own", StringComparison.Ordinal) && w.Drive.Deleted.Count == 1);
    }

    // ------------------------------------------------------------------------------------------------------ session and display

    static async Task SessionChecks(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Start);
        var vm = new SyncTroubleshootViewModel(w.Troubleshoot, w.Coordinator, w.Received, w.Sessions, w.Clock, conflicts: null);
        check("sync1b/ui: with no method on the section says 'Not syncing' and shows no board", !vm.IsNotSyncing || vm.Methods.Count == 0);
        await w.Settings.SaveAsync(new SyncSettings(FolderOn: false));
        vm.Refresh();
        check("sync1b/ui: no method on: 'Not syncing', no rows, nothing red", vm.IsNotSyncing && vm.Methods.Count == 0 && !vm.HasUnreadable);

        // A pending day plan clash; a focus session the user started.
        var request = new DayPlanClashRequest(
            new SyncDayPlan("{}", "v1", w.Clock.Now, null), new SyncDayPlan("{}", "v2", w.Clock.Now, null), "Phone", []);
        typeof(SyncCoordinator).GetField("_pendingClash", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(w.Coordinator, request);
        DayPlanClashRequest? answered = null;
        vm.AnswerClash = req => answered = req;
        vm.Refresh();
        bool openBefore = vm.HasClash && vm.CanAnswerClash;
        vm.ShowClashCommand.Execute(null);
        bool answeredOutside = answered == request;
        answered = null;
        w.Sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        vm.Refresh();
        bool lockedInSession = vm.HasClash && vm.IsClashLocked && !vm.CanAnswerClash && vm.ClashText.Contains(SyncTroubleshootViewModel.ClashLockedText, StringComparison.Ordinal);
        vm.ShowClashCommand.Execute(null);
        check("sync1b/session: the day plan row can be answered outside a session; in a focus session it is view-only ('Answer after the session') and answers nothing",
            openBefore && answeredOutside && lockedInSession && answered is null, $"before={openBefore} outside={answeredOutside} locked={lockedInSession}");

        // Nothing else is locked in a session: re-read and send again run; Ignore never touches LastProblem.
        w.Received.SetProblem("Can't read a file from somewhere");
        string? problemBefore = w.Received.LastProblem;
        w.Unreadable.Report("folder", "aaaaaaaaaaaa.absync", "damaged", PhoneId, false);
        vm.Refresh();
        SyncUnreadableRowViewModel row = vm.Unreadable.First();
        vm.IgnoreCommand.Execute(row);
        vm.Refresh();
        string reread = await w.Troubleshoot.RereadAllAsync();
        string sendAgain = await w.Troubleshoot.SendAgainAsync();
        check("sync1b/session: in a session 'Ignore' only hides the line (LastProblem is unchanged) and re-read / send again still run (they change no rules)",
            w.Sessions.IsEnforcing && vm.Unreadable.Count == 0 && w.Received.LastProblem == problemBefore && !reread.Contains("locked", StringComparison.OrdinalIgnoreCase) && !sendAgain.Contains("locked", StringComparison.OrdinalIgnoreCase),
            $"{reread} / {sendAgain}");
        vm.Dispose();
    }
}
