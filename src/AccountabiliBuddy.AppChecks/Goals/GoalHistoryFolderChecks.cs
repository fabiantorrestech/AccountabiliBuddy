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
using GS = AccountabiliBuddy.App.Services.Goals;

namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>NG1 (PC): goal history in the shared folder (the real FolderGoalHistoryStore on a temp folder) and the phone-measured source tiles.</summary>
internal static class GoalHistoryFolderChecks
{
    static readonly Guid IdA = Guid.Parse("a0000000-0000-0000-0000-0000000000a1");
    static readonly Guid IdB = Guid.Parse("b0000000-0000-0000-0000-0000000000b1");

    public static async Task RunAsync(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);
        SyncKey key = SyncKey.FromSecret(Enumerable.Range(21, SyncKey.SecretBytes).Select(i => (byte)i).ToArray());
        string folder = DataDirGuard.NewFolder("ng1pc");
        Directory.CreateDirectory(folder);
        try
        {
            var store = new FolderGoalHistoryStore(folder);
            Check("ng1pc/store: transport folder, .abgh, own files may be deleted, no limits (same as Drive)",
                store.Transport == "folder" && store.Extension == ".abgh" && store.CanDelete && !store.Expires && store.MaxFiles is null && store.MaxRequestsPerPass is null);

            await store.PutAsync("0123456789ab.abgh", [1, 2, 3], CancellationToken.None);
            await store.PutAsync("0123456789ab.abgh", [4, 5], CancellationToken.None);
            IReadOnlyList<GoalHistoryRemoteFile> listed = await store.ListAsync(CancellationToken.None);
            Check("ng1pc/store: a put is atomic (no .tmp left), a second put replaces, list and get see it",
                listed.Count == 1 && listed[0].Name == "0123456789ab.abgh" && listed[0].Size == 2
                && (await store.GetAsync("0123456789ab.abgh", CancellationToken.None))!.SequenceEqual(new byte[] { 4, 5 }) && !Directory.GetFiles(folder, "*.tmp").Any());
            Check("ng1pc/store: a missing file is null, and delete of a missing file is true",
                await store.GetAsync("ffffffffffff.abgh", CancellationToken.None) is null && await store.DeleteAsync("ffffffffffff.abgh", CancellationToken.None));
            bool refused = false;
            try { await store.PutAsync("..\\evil.abgh", [1], CancellationToken.None); } catch (ArgumentException) { refused = true; }
            Check("ng1pc/store: a name with a path in it is refused", refused && !File.Exists(Path.Combine(Path.GetDirectoryName(folder)!, "evil.abgh")));
            Check("ng1pc/store: delete removes the file", await store.DeleteAsync("0123456789ab.abgh", CancellationToken.None) && Directory.GetFiles(folder).Length == 0);
            bool threw = false;
            try { await new FolderGoalHistoryStore(Path.Combine(folder, "gone")).ListAsync(CancellationToken.None); } catch (DirectoryNotFoundException) { threw = true; }
            Check("ng1pc/store: a folder that can't be listed throws (the pass is skipped by the caller)", threw);

            // Two PCs through the real pass on one folder.
            var clock = new Clock(new DateTimeOffset(2026, 5, 10, 12, 0, 0, TimeSpan.Zero));
            using var a = new GoalHistoryDevice("NA", IdA, clock, key);
            using var b = new GoalHistoryDevice("NB", IdB, clock, key);
            Guid goal = Guid.Parse("33333333-0000-0000-0000-0000000000f1");
            await a.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(goal, GS.GoalDefaults.WorkAreaId, "Run", clock.Now));
            await b.Hear(a);
            await a.Hear(b);
            Guid e1 = Guid.Parse("44444444-0000-0000-0000-0000000000f1");
            Guid e2 = Guid.Parse("44444444-0000-0000-0000-0000000000f2");
            await a.D.Goals.SaveEntryAsync(new G.GoalEntry(e1, goal, new DateOnly(2026, 5, 10), null, 1, G.GoalEntrySource.Hand, clock.Now));
            await b.D.Goals.SaveEntryAsync(new G.GoalEntry(e2, goal, new DateOnly(2026, 5, 10), null, 1, G.GoalEntrySource.Hand, clock.Now));
            GoalHistoryRun ra = await a.History.RunAsync(store, CancellationToken.None);
            GoalHistoryRun rb = await b.History.RunAsync(store, CancellationToken.None);
            await a.History.RunAsync(store, CancellationToken.None);
            string[] names = Directory.GetFiles(folder).Select(path => Path.GetFileName(path)).ToArray();
            string expectedA = GoalHistoryNames.NameFor(key.GroupId, G.GoalHistoryFileKey.ForMonth(IdA, 2026, 5), ".abgh");
            Check("ng1pc/pass: each PC writes its month file under the shared name (the phone's names), sealed, .abgh only",
                ra.Written == 1 && rb.Written == 1 && names.Length == 2 && names.Contains(expectedA)
                && names.All(name => System.Text.RegularExpressions.Regex.IsMatch(name, "^[0-9a-f]{12}\\.abgh$"))
                && GoalHistoryNames.IsHistoryFile(File.ReadAllBytes(Path.Combine(folder, expectedA))), $"a={ra.Written} b={rb.Written} names={string.Join(",", names)}");
            Check("ng1pc/pass: both PCs end up with both entries through the folder",
                new[] { a, b }.All(device => device.D.Store.Lists.Entries.Any(entry => entry.Id == e1) && device.D.Store.Lists.Entries.Any(entry => entry.Id == e2)), $"read={rb.Read}");
            Check("ng1pc/pass: the regular folder reader never sees these files (extension .abgh, not .absync)",
                !names.Any(name => name.EndsWith(SyncFolderService.Extension, StringComparison.OrdinalIgnoreCase)));
            Check("ng1pc/pass: the state is kept under the transport name folder, apart from Drive's",
                a.State.Value.Transports.ContainsKey("folder") && !a.State.Value.Transports.ContainsKey("drive"));
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }

        // ---- leaving the group through the real SyncFolderService (its identity handler runs the leave branch)
        {
            var start = new DateTimeOffset(2026, 5, 10, 12, 0, 0, TimeSpan.Zero);
            using SyncTroubleshootingWorld world = await SyncTroubleshootingWorld.CreateAsync(start);
            var clock2 = new Clock(start);
            using var a2 = new GoalHistoryDevice("LA", IdA, clock2, world.Key);
            using var b2 = new GoalHistoryDevice("LB", IdB, clock2, world.Key);
            Guid goal2 = Guid.Parse("33333333-0000-0000-0000-0000000000f2");
            await a2.D.Goals.AddGoalAsync(GoalSyncDevice.Habit(goal2, GS.GoalDefaults.WorkAreaId, "Swim", clock2.Now));
            await b2.Hear(a2);
            await a2.Hear(b2);
            await a2.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), goal2, new DateOnly(2026, 5, 10), null, 1, G.GoalEntrySource.Hand, clock2.Now));
            await b2.D.Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), goal2, new DateOnly(2026, 5, 10), null, 1, G.GoalEntrySource.Hand, clock2.Now));
            var folderStore = new FolderGoalHistoryStore(world.Folder);
            world.FolderService.GoalHistory = a2.History;
            await world.FolderService.HistoryAsync(force: true);
            await b2.History.RunAsync(folderStore, CancellationToken.None);
            string ownName2 = GoalHistoryNames.NameFor(world.Key.GroupId, G.GoalHistoryFileKey.ForMonth(IdA, 2026, 5), ".abgh");
            string otherName2 = GoalHistoryNames.NameFor(world.Key.GroupId, G.GoalHistoryFileKey.ForMonth(IdB, 2026, 5), ".abgh");
            Check("ng1pc/leave: through the service, in the group, this PC's history file is put in its folder and another device's file sits beside it",
                File.Exists(Path.Combine(world.Folder, ownName2)) && File.Exists(Path.Combine(world.Folder, otherName2)));

            a2.Key = null;
            await world.Identity.LeaveAsync();
            typeof(SyncFolderService).GetMethod("OnIdentityChanged", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(world.FolderService, [null, EventArgs.Empty]);
            for (int i = 0; i < 100 && File.Exists(Path.Combine(world.Folder, ownName2)); i++)
            {
                await Task.Delay(50);
            }

            Check("ng1pc/leave: leaving the group deletes this PC's .abgh file from the folder and keeps the other device's",
                !File.Exists(Path.Combine(world.Folder, ownName2)) && File.Exists(Path.Combine(world.Folder, otherName2)));
        }

        // ---- source tiles
        GoalEditorLookups Lookups(bool phone) => GoalEditorLookups.Empty with { GroupHasPhone = phone };
        var goalWithSteps = new G.Goal(Guid.NewGuid(), GS.GoalDefaults.WorkAreaId, "Steps", "timer", "#2E7D6B", G.GoalKind.Time,
            new G.GoalTarget(G.GoalPeriod.Day, 60, G.GoalUnit.Minutes), [new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.HealthSteps)], DateTimeOffset.UtcNow, 5, DateTimeOffset.UtcNow);
        var noPhone = new GoalSourcesEditorViewModel();
        noPhone.Load(goalWithSteps, Lookups(false));
        var withPhone = new GoalSourcesEditorViewModel();
        withPhone.Load(goalWithSteps, Lookups(true));
        string[] phoneTiles = ["healthConnect", "pixelWatch"]; // ST2: Screen time is measured on this PC too, so it is always offered
        Check("ng1pc/tiles: with no phone in the group the two phone-measured tiles are hidden, the others (screen time too, ST2) stay",
            !noPhone.Tiles.Any(tile => phoneTiles.Contains(tile.Key)) && noPhone.Tiles.Any(tile => tile.Key == "screenTime") && noPhone.Tiles.Any(tile => tile.Key == "hand") && noPhone.Tiles.Any(tile => tile.Key == "focusLabel"));
        Check("ng1pc/tiles: with a phone in the group the phone tiles show", phoneTiles.All(tileKey => withPhone.Tiles.Any(tile => tile.Key == tileKey)));
        Check("ng1pc/tiles: a goal that already has Health Connect keeps the row with a note, and no note with a phone",
            noPhone.Rows.Count == 1 && noPhone.Rows[0].Detail.Contains("No phone is in your group", StringComparison.Ordinal)
            && !withPhone.Rows[0].Detail.Contains("No phone is in your group", StringComparison.Ordinal));
        var alone = new GoalSourcesEditorViewModel();
        alone.Load(goalWithSteps, GoalEditorLookups.Empty with { GroupHasPhone = false, InSyncGroup = false });
        Check("ng1pc/tiles: with no sync group at all the phone tiles are hidden and the kept source says it is not in a group",
            !alone.Tiles.Any(tile => phoneTiles.Contains(tile.Key)) && alone.Rows[0].Detail.Contains("Not in a sync group", StringComparison.Ordinal)
            && !alone.Rows[0].Detail.Contains("No phone is in your group", StringComparison.Ordinal));
        Check("ng1pc/tiles: the default lookups (checks, harness) still offer the tiles", GoalEditorLookups.Empty.GroupHasPhone);
    }
}
