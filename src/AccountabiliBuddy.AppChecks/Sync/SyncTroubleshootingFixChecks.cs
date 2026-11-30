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
using AccountabiliBuddy.Core.Sync;
using G = AccountabiliBuddy.Core.Goals;
using Microsoft.Data.Sqlite;

namespace AccountabiliBuddy.AppChecks.Sync;

/// <summary>
/// SYNC1b review fixes (S1 to S6 and the NITs): the Drive "send again" keeps the month tracking, a database error never crashes the screen, the
/// forced relay history passes are paced, "Remove my stale file" asks first, a refused part is logged and shown, the current group's file is
/// never stale. Names start with "sync1bfix/". Temp databases, fakes, no network.
/// </summary>
internal static class SyncTroubleshootingFixChecks
{
    static readonly Guid IdA = Guid.Parse("a0000000-0000-0000-0000-00000000000a");
    static readonly Guid IdB = Guid.Parse("b0000000-0000-0000-0000-00000000000b");
    static readonly Guid IdX = Guid.Parse("e0000000-0000-0000-0000-00000000000e");
    static readonly Guid PhoneId = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");
    static readonly Guid TabletId = Guid.Parse("cccccccc-0000-0000-0000-00000000000c");
    static readonly DateTimeOffset Start = new(2027, 3, 1, 10, 0, 0, TimeSpan.Zero);

    static DateTimeOffset Utc(int year, int month, int day, int hour = 12) => new(year, month, day, hour, 0, 0, TimeSpan.Zero);

    public static async Task RunAsync(Chk check)
    {
        await S1DriveResend(check);
        await S2NoCrash(check);
        await S3Paced(check);
        await S4Confirm(check);
        await S5Refused(check);
        await S6CurrentGroup(check);
        await NitChecks(check);
    }

    // ---------------------------------------------------------------------------------------------------- S1

    static async Task S1DriveResend(Chk check)
    {
        SyncKey key = SyncKey.FromSecret(Enumerable.Range(11, SyncKey.SecretBytes).Select(i => (byte)i).ToArray());
        var clk = new Clock(Utc(2026, 12, 20));
        var backend = new GoalHistoryBackend(clk);
        var store = new GoalHistoryFakeStore(backend, relay: false);
        using var r1 = new GoalHistoryDevice("RA", IdA, clk, key);
        using var r2 = new GoalHistoryDevice("RB", IdB, clk, key);
        Guid g1 = Guid.Parse("33333333-0000-0000-0000-0000000000a1");
        await r1.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(g1, AccountabiliBuddy.App.Services.Goals.GoalDefaults.WorkAreaId, "Run", clk.Now));
        await r2.Hear(r1);
        await r1.Hear(r2);
        await r1.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), g1, new DateOnly(2026, 12, 20), null, 1, G.GoalEntrySource.Hand, clk.Now));
        await r2.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), g1, new DateOnly(2026, 12, 21), null, 2, G.GoalEntrySource.Hand, clk.Now));
        await r1.History.RunAsync(store, CancellationToken.None);
        await r2.History.RunAsync(store, CancellationToken.None);
        clk.Now = Utc(2027, 1, 10);
        await r1.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), g1, new DateOnly(2027, 1, 10), null, 1, G.GoalEntrySource.Hand, clk.Now));
        await r2.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), g1, new DateOnly(2027, 1, 10), null, 3, G.GoalEntrySource.Hand, clk.Now));
        await r1.History.RunAsync(store, CancellationToken.None);
        await r2.History.RunAsync(store, CancellationToken.None);
        clk.Now = Utc(2027, 2, 2);
        await r1.History.RunAsync(store, CancellationToken.None); // rolls the year
        await r1.Hear(r2);
        await r1.History.RunAsync(store, CancellationToken.None); // nothing removed: r2 has not merged the year file yet

        string december = GoalHistoryNames.NameFor(key.GroupId, G.GoalHistoryFileKey.ForMonth(IdA, 2026, 12), ".abgh");
        string monthText = GoalHistoryNames.MonthText(2026, 12);
        GoalHistoryTransportState drive = r1.State.Value.Transport("drive");
        DateTimeOffset writtenBefore = drive.Written[monthText].WrittenAt;
        byte[] bytesBefore = backend.Files[december].Bytes;
        int putsBefore = backend.Puts.GetValueOrDefault(december);

        // "Send my files again" on Drive: the finished month that waits for its removal is put again as the same version.
        clk.Now += TimeSpan.FromMinutes(5);
        await r1.History.ResendKeptAsync("drive");
        bool trackedAfterMark = drive.Written.ContainsKey(monthText) && drive.Written[monthText].WrittenAt == writtenBefore && !drive.Removed.Contains(monthText);
        await r1.History.RunAsync(store, CancellationToken.None);
        bool putAgain = backend.Puts.GetValueOrDefault(december) == putsBefore + 1 && backend.Files[december].Bytes.AsSpan().SequenceEqual(bytesBefore);
        bool sameVersion = drive.Written[monthText].WrittenAt == writtenBefore && drive.ResendMonths.Count == 0;
        check("sync1bfix/s1-drive-resend: a finished month waiting for removal is put again with the SAME WrittenAt and bytes, still tracked, the mark is spent",
            trackedAfterMark && putAgain && sameVersion, $"tracked={trackedAfterMark} put={putAgain} same={sameVersion} written={drive.Written[monthText].WrittenAt:o}/{writtenBefore:o}");

        // The month still goes later: once every active device merged the year file, the removal deletes it.
        await r1.Hear(r2);
        await r2.Hear(r1);
        await r2.History.RunAsync(store, CancellationToken.None);
        await r1.Hear(r2);
        await r2.Hear(r1);
        r1.Known[IdX] = (false, clk.Now);
        r2.Known[IdX] = (false, clk.Now);
        GoalHistoryRun removes = await r1.History.RunAsync(store, CancellationToken.None);
        check("sync1bfix/s1-drive-resend: after the send again the finished month is still removed later (tracking and WrittenAt kept)",
            removes.Removed == 1 && !backend.Files.ContainsKey(december) && drive.Removed.Contains(monthText), $"removed={removes.Removed} stillThere={backend.Files.ContainsKey(december)}");

        // A listed kept month marked again after a missing file: a missing file is put by the normal rule, without any reset.
        string january = GoalHistoryNames.NameFor(key.GroupId, G.GoalHistoryFileKey.ForMonth(IdA, 2027, 1), ".abgh");
        DateTimeOffset januaryWritten = drive.Written[GoalHistoryNames.MonthText(2027, 1)].WrittenAt;
        backend.Files.Remove(january);
        clk.Now += TimeSpan.FromMinutes(5);
        await r1.History.ResendKeptAsync("drive");
        await r1.History.RunAsync(store, CancellationToken.None);
        check("sync1bfix/s1-drive-resend: a kept month whose file is missing on Drive is put again with its same WrittenAt",
            backend.Files.ContainsKey(january) && drive.Written[GoalHistoryNames.MonthText(2027, 1)].WrittenAt == januaryWritten);
    }

    // ---------------------------------------------------------------------------------------------------- S2

    static async Task S2NoCrash(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Start, folderOn: false, relayOn: true);
        (_, SyncFile phone) = w.Phone("Phone", PhoneId, Start.AddMinutes(-1));
        w.Network.Files[w.NameOf(PhoneId)] = (w.Seal(phone with { Device = phone.Device with { Methods = [SyncDeviceCard.MethodRelay] } }), "e1", Start);
        w.Clock.Now = Start.AddHours(1);
        w.Network.GetFault = _ => new SqliteException("database is locked", 5);
        string line = "";
        Exception? thrown = null;
        try
        {
            line = await w.Troubleshoot.RereadAllAsync();
        }
        catch (Exception ex)
        {
            thrown = ex;
        }

        check("sync1bfix/s2-relay-sqlite: a database error during the relay re-read is counted as a problem, never thrown", thrown is null && line.Contains("1 problem", StringComparison.Ordinal), $"{line} {thrown?.GetType().Name}");
        w.Network.GetFault = null;

        // The screen: any failure of an action becomes one fixed line, the buttons come back.
        var vm = new SyncTroubleshootViewModel(w.Troubleshoot, w.Coordinator, w.Received, w.Sessions, w.Clock, conflicts: null);
        w.Clock.Now += TimeSpan.FromMinutes(10);
        w.Network.ListFault = new NotSupportedException("secret detail that must not reach the screen");
        vm.RereadAllCommand.Execute(null);
        await Task.Delay(300);
        check("sync1bfix/s2-ui: an action that throws shows 'Couldn't finish · try again' (no detail), the screen stays up and idle",
            vm.ResultText == "Couldn't finish · try again" && vm.IsIdle, vm.ResultText);
        w.Network.ListFault = null;
        w.Clock.Now += TimeSpan.FromMinutes(10);
        w.Network.ListFault = new SqliteException("disk I/O error", 10);
        vm.RereadAllCommand.Execute(null);
        await Task.Delay(300);
        check("sync1bfix/s2-ui: a database error in an action is a line too (no crash)", vm.IsIdle && !vm.ResultText.Contains("disk", StringComparison.Ordinal), vm.ResultText);
        w.Network.ListFault = null;
        vm.Dispose();
    }

    // ---------------------------------------------------------------------------------------------------- S3

    static async Task S3Paced(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Start, folderOn: false, relayOn: true);
        using var historyDevice = new GoalHistoryDevice("H", Guid.Parse("f0000000-0000-0000-0000-0000000000f1"), w.Clock, w.Key);
        w.RelayService.GoalHistory = historyDevice.History;
        var vm = new SyncTroubleshootViewModel(w.Troubleshoot, w.Coordinator, w.Received, w.Sessions, w.Clock, conflicts: null);
        string idle = vm.RereadHistoryText;
        w.Network.Log.Clear();
        string first = await w.Troubleshoot.RereadHistoryAsync();
        int listsAfterFirst = w.Network.Log.Count(entry => entry == "LIST");
        w.Clock.Now += TimeSpan.FromSeconds(20);
        string second = await w.Troubleshoot.RereadHistoryAsync();
        w.Clock.Now += TimeSpan.FromSeconds(20);
        string third = await w.Troubleshoot.RereadHistoryAsync();
        int listsAfterThree = w.Network.Log.Count(entry => entry == "LIST");
        vm.Refresh();
        check("sync1bfix/s3-relay-history-gate: three 're-read goal history' clicks in a minute make one relay pass; the others say 'Wait a few minutes' and the button does too",
            listsAfterFirst >= 1 && listsAfterThree == listsAfterFirst && second.StartsWith("Wait a few minutes", StringComparison.Ordinal) && third.StartsWith("Wait a few minutes", StringComparison.Ordinal)
            && vm.RereadHistoryText == "Wait a few minutes" && idle != vm.RereadHistoryText && !first.StartsWith("Wait", StringComparison.Ordinal), $"{first} | {second} | {third} lists={listsAfterFirst}/{listsAfterThree} button={vm.RereadHistoryText}");

        // 'Send my files again' obeys the same gate for its relay history part (its sync file still goes).
        w.Clock.Now += TimeSpan.FromMinutes(2);
        w.Network.Log.Clear();
        string sent = await w.Troubleshoot.SendAgainAsync();
        check("sync1bfix/s3-relay-history-gate: 'send my files again' inside the 5 minutes still puts this PC's file but leaves the relay history for later",
            sent.Contains("a few minutes", StringComparison.Ordinal) && w.Network.Log.Count(entry => entry.StartsWith("PUT", StringComparison.Ordinal)) == 1 && w.Network.Log.Count(entry => entry == "LIST") == 0, sent);

        // After 5 minutes the button is back and the pass runs again (and the gate shuts again behind it).
        w.Clock.Now += TimeSpan.FromMinutes(6);
        vm.Refresh();
        string buttonBack = vm.RereadHistoryText;
        w.Network.Log.Clear();
        string later = await w.Troubleshoot.RereadHistoryAsync();
        vm.Refresh();
        check("sync1bfix/s3-relay-history-gate: after 5 minutes the button says its own name again and the pass runs; the gate shuts behind it",
            buttonBack == idle && w.Network.Log.Count(entry => entry == "LIST") >= 1 && !later.StartsWith("Wait", StringComparison.Ordinal) && vm.RereadHistoryText == "Wait a few minutes", $"{later} back={buttonBack} now={vm.RereadHistoryText}");
        vm.Dispose();
        w.RelayService.GoalHistory = null;
    }

    // ---------------------------------------------------------------------------------------------------- S4

    static async Task S4Confirm(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Start, folderOn: true);
        string own = w.NameOf(w.Self);
        string ownCopy = Path.GetFileNameWithoutExtension(own) + " (conflict 2027-03-01).absync";
        File.WriteAllBytes(Path.Combine(w.Folder, ownCopy), [1, 2, 3]);
        await w.FolderService.ReadNowAsync();
        var vm = new SyncTroubleshootViewModel(w.Troubleshoot, w.Coordinator, w.Received, w.Sessions, w.Clock, conflicts: null);
        SyncUnreadableRowViewModel? row = vm.Unreadable.FirstOrDefault(item => item.CanRemoveStale);
        bool listed = row is not null;

        // Nobody shows the question: nothing is removed.
        vm.RemoveStaleCommand.Execute(row);
        await Task.Delay(200);
        bool untouchedWithoutDialog = File.Exists(Path.Combine(w.Folder, ownCopy));

        GoalConfirmRequest? asked = null;
        vm.ConfirmRequested += (_, request) => asked = request;
        vm.RemoveStaleCommand.Execute(row);
        await Task.Delay(200);
        bool stillThere = File.Exists(Path.Combine(w.Folder, ownCopy));
        bool wording = asked is not null && asked.Text.Contains("Shared folder", StringComparison.Ordinal) && asked.Title.Contains("old copy", StringComparison.Ordinal) && asked.ActionText == "Remove" && asked.CanRun;
        check("sync1bfix/s4-confirm: 'Remove my stale file' asks first (names the method and this PC's old copy) and removes nothing until Remove is pressed",
            listed && untouchedWithoutDialog && stillThere && wording, $"listed={listed} noDialog={untouchedWithoutDialog} still={stillThere} text={asked?.Text}");
        if (asked is not null)
        {
            await asked.Run();
        }

        check("sync1bfix/s4-confirm: Remove then deletes this PC's old copy and the line says so", !File.Exists(Path.Combine(w.Folder, ownCopy)) && vm.ResultText == "Removed this PC's old copy.", vm.ResultText);
        vm.Dispose();
    }

    // ---------------------------------------------------------------------------------------------------- S5

    static async Task S5Refused(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Start, folderOn: true);
        (_, SyncFile phone) = w.Phone("Fable's Pixel", PhoneId, Start.AddMinutes(5)); // written 5 minutes ahead of this PC's clock: its lists are refused
        string? answer = await w.Coordinator.AcceptSealedAsync(w.Seal(phone), "folder", w.NameOf(PhoneId));
        w.Coordinator.NoteReadPass("folder", 1, 0, 0, 7);
        SyncReceipt? row = w.Receipts.Row(PhoneId);
        bool refusedKept = row?.Parts is { } parts && parts["goals"].State == "refused";
        string line = w.Log.Lines().Last(item => item.Contains(" folder read ", StringComparison.Ordinal));
        check("sync1bfix/s5-refused-log: a pass that refused parts logs refused=N (a count, nothing else)", answer is null && refusedKept && line.Contains("refused=2", StringComparison.Ordinal), line);

        // A pass with a refused part and nothing else is never folded as quiet.
        w.Log.Pass("drive", SyncLogDirection.Read, files: 1, merged: 0, held: 0, skipped: 0, unreadable: 0, milliseconds: 5, refused: 1);
        w.Log.Pass("drive", SyncLogDirection.Read, files: 1, merged: 0, held: 0, skipped: 0, unreadable: 0, milliseconds: 5);
        string[] lines = [.. w.Log.Lines()];
        check("sync1bfix/s5-refused-log: such a pass gets its own line (not folded into the hour's quiet line); a pass with nothing at all still folds",
            lines.Any(item => item.Contains(" drive read ", StringComparison.Ordinal) && item.Contains("refused=1", StringComparison.Ordinal)) && lines.Any(item => item.Contains("drive read quiet passes=1", StringComparison.Ordinal)), string.Join(" | ", lines.Where(item => item.Contains("drive", StringComparison.Ordinal))));

        // The screen shows it under that device.
        var vm = new SyncTroubleshootViewModel(w.Troubleshoot, w.Coordinator, w.Received, w.Sessions, w.Clock, conflicts: null);
        SyncBoardDeviceViewModel? device = vm.Methods.FirstOrDefault()?.Devices.FirstOrDefault();
        check("sync1bfix/s5-refused-screen: under the device the board says \"Couldn't apply <part> from <device>\" for each refused part",
            device is not null && device.HasRefused && device.RefusedLines.Contains("Couldn't apply Goals from Fable's Pixel"), string.Join(" | ", device?.RefusedLines ?? []));
        vm.Dispose();
    }

    // ---------------------------------------------------------------------------------------------------- S6

    static async Task S6CurrentGroup(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Start, folderOn: true, driveOn: true);
        var protector = new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector();
        var oldKey = SyncKey.FromSecret(Enumerable.Range(90, SyncKey.SecretBytes).Select(i => (byte)i).ToArray());
        var past = new PastKeysService(w.Docs, protector, w.Clock);
        w.Coordinator.PastKeys = past;
        past.NoteSwitched(oldKey);
        past.NoteSwitched(w.Key); // a device linked back into this group: its id is among the past keys, and still is the current group
        string current = w.NameOf(w.Self);
        string old = SyncFolderService.FileNameFor(oldKey.GroupId, w.Self);
        check("sync1bfix/s6-current-group: this PC's file of an old group is stale, its file of the current group never is (even when the past keys list the current group)",
            w.Coordinator.IsOwnStale(old) && !w.Coordinator.IsOwnStale(current), $"old={w.Coordinator.IsOwnStale(old)} current={w.Coordinator.IsOwnStale(current)}");

        // Drive: before this PC knows which file is its own, its current name is never removed.
        string currentId = w.Drive.Add(current, [1]);
        SyncRemoveOutcome current1 = await w.DriveService.RemoveOwnStaleAsync(currentId);
        check("sync1bfix/s6-current-group: Drive never removes this PC's current-group file (the past keys list the current group)", current1 == SyncRemoveOutcome.Refused && w.Drive.Deleted.Count == 0 && w.Drive.Files.ContainsKey(currentId), current1.ToString());

        string oldId = w.Drive.Add(old, [2]);
        check("sync1bfix/s6-current-group: Drive removes this PC's file of the old group", await w.DriveService.RemoveOwnStaleAsync(oldId) == SyncRemoveOutcome.Removed && w.Drive.Deleted.SequenceEqual([oldId]));

        // No past key at all, own file not yet known to the service: a file of the current name is not a "duplicate" either.
        using SyncTroubleshootingWorld v = await SyncTroubleshootingWorld.CreateAsync(Start, folderOn: false, driveOn: true);
        string name = v.NameOf(v.Self);
        string unknownId = v.Drive.Add(name, [1]);
        SyncRemoveOutcome unknown = await v.DriveService.RemoveOwnStaleAsync(unknownId);
        check("sync1bfix/s6-own-id-unknown: before this PC knows its own Drive file, a file of its current name is refused (never taken for a duplicate)",
            unknown == SyncRemoveOutcome.Refused && v.Drive.Deleted.Count == 0, unknown.ToString());
    }

    // ---------------------------------------------------------------------------------------------------- NITs

    static async Task NitChecks(Chk check)
    {
        // One numbering: the board and the report/lists agree even when a device is removed.
        using (SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Start, folderOn: true))
        {
            w.Clock.Now = Start.AddMinutes(30);
            (_, SyncFile phone) = w.Phone("Phone B", PhoneId, Start.AddMinutes(5));
            (_, SyncFile tablet) = w.Phone("Phone C", TabletId, Start.AddMinutes(6));
            await w.Coordinator.AcceptSealedAsync(w.Seal(phone), "folder", w.NameOf(PhoneId));
            await w.Coordinator.AcceptSealedAsync(w.Seal(tablet), "folder", w.NameOf(TabletId));
            w.Received.IsRemoved = id => id == PhoneId;
            SyncBoard board = w.Troubleshoot.BuildBoard();
            string boardOrdinal = board.Methods[0].Devices.Single().Ordinal;
            string reportOrdinal = w.Troubleshoot.Ordinals()[TabletId];
            check("sync1bfix/nit-numbering: the board and the report number a device the same way even when another device was removed (Phone 2 stays Phone 2)",
                boardOrdinal == reportOrdinal && boardOrdinal == "Phone 2" && w.Troubleshoot.BuildReport().Contains("Phone 2", StringComparison.Ordinal), $"{boardOrdinal} / {reportOrdinal}");
        }

        // The relay's re-read lets this PC's own writes through between paced requests.
        using (SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Start, folderOn: false, relayOn: true))
        {
            for (int i = 0; i < 40; i++)
            {
                Guid id = Guid.Parse($"d0000000-0000-0000-0000-{i + 1:D12}");
                (_, SyncFile f) = w.Phone("Device " + i, id, Start.AddMinutes(-i - 1));
                w.Network.Files[w.NameOf(id)] = (w.Seal(f with { Device = f.Device with { Methods = [SyncDeviceCard.MethodRelay] } }), "etag" + i, Start);
            }

            var gate = new TaskCompletionSource();
            var waiting = new TaskCompletionSource();
            w.Troubleshoot.PacerFactory = () => new RelayRequestPacer(() => w.Clock.Now, async (span, token) =>
            {
                waiting.TrySetResult();
                await gate.Task.WaitAsync(token);
                w.Clock.Now += span;
            });
            w.Clock.Now = Start.AddHours(1);
            w.Network.Log.Clear();
            Task<string> reread = w.Troubleshoot.RereadAllAsync();
            bool reachedPause = await Task.WhenAny(waiting.Task, Task.Delay(5000)) == waiting.Task;
            Task<bool> write = w.RelayService.WriteNowAsync();
            bool wrote = await Task.WhenAny(write, Task.Delay(3000)) == write && await write;
            int puts = w.Network.Log.Count(entry => entry.StartsWith("PUT", StringComparison.Ordinal));
            gate.SetResult();
            string line = await reread;
            check("sync1bfix/nit-relay-gate: while the paced re-read waits between requests this PC's own write goes through (the gate is held per request)",
                reachedPause && wrote && puts == 1 && line.StartsWith("Re-read", StringComparison.Ordinal), $"pause={reachedPause} wrote={wrote} puts={puts} {line}");
        }

        // Already gone, and the wording of an old-group file.
        using (SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Start, folderOn: true, driveOn: true))
        {
            string own = w.NameOf(w.Self);
            string ownCopy = Path.GetFileNameWithoutExtension(own) + " (conflict 2027-03-01).absync";
            SyncRemoveOutcome gone = await w.FolderService.RemoveOwnStaleAsync(ownCopy);
            string dupId = w.Drive.Add(own, [2]);
            w.Drive.Add(own, [1]);
            await w.DriveService.ReadNowAsync();
            w.Drive.Files.Remove(dupId);
            SyncRemoveOutcome driveGone = await w.DriveService.RemoveOwnStaleAsync(dupId);
            string line = await w.Troubleshoot.RemoveStaleAsync(new SyncUnreadableFile("folder", "k", ownCopy, SyncUnreadableFile.OwnCopy, w.Clock.Now, null, OwnStale: true, Ignored: false));
            check("sync1bfix/nit-already-gone: removing a copy that is no longer there says 'Already gone.' (folder and Drive) and changes nothing else",
                gone == SyncRemoveOutcome.AlreadyGone && driveGone == SyncRemoveOutcome.AlreadyGone && line == "Already gone." && w.Drive.Deleted.Count == 0, $"{gone} {driveGone} {line}");
            var oldGroup = new SyncUnreadableFile("folder", "k2", "123456789abc.absync", SyncUnreadableFile.OtherGroup, w.Clock.Now, null, OwnStale: true, Ignored: false);
            var rowVm = new SyncUnreadableRowViewModel(oldGroup, new Dictionary<Guid, string>(), w.Clock.Now, TimeZoneInfo.Utc, canRemoveStale: true);
            check("sync1bfix/nit-wording: this PC's own file from an old group reads \"This PC's file from an old group\"", rowVm.Title.Contains("This PC's file from an old group", StringComparison.Ordinal) && rowVm.CanRemoveStale, rowVm.Title);
        }
    }
}
