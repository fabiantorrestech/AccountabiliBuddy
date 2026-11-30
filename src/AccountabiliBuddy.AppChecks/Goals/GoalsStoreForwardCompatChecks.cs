using System.Reflection;
using System.Text.Json;
using AccountabiliBuddy.App.Services;
using AccountabiliBuddy.App.Services.Tasks;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Engine;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using AccountabiliBuddy.AppChecks.Shared;
using G = AccountabiliBuddy.Core.Goals;
using GS = AccountabiliBuddy.App.Services.Goals;
using static AccountabiliBuddy.Checks.Shared.CheckLog;

namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>GS0 (ADR 79 forward compatibility): a goals store written by a newer version (own temp database).</summary>
internal static class GoalsStoreForwardCompatChecks
{
    public static async Task RunAsync()
    {
        AppServicesWorld w = AppServicesWorld.Create();
        var store = w.Store;
        var fProtector = new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector();
        string fDir = DataDirGuard.NewFolder("gs0");
        var fClock = new Clock(new DateTimeOffset(2026, 11, 11, 10, 0, 0, TimeSpan.FromHours(-5)));
        var fDb = new LocalDatabase(fDir);
        var fDocs = new SqliteJsonDocumentStore(fDb, fClock);
        var fFirst = new GS.GoalStore(fDocs, fProtector, fClock);
        GS.GoalsMigration.RunBlocking(fDb, fFirst, fClock, fDir);
        string dwJson = JsonSerializer.Serialize(fFirst.Lists.Goals.Single(), SyncJson.Options);
        string workJson = JsonSerializer.Serialize(fFirst.Lists.Areas.Single(), SyncJson.Options);
        const string UserGoal = "99999999-0000-0000-0000-0000000000a1";
        const string RuleGoal = "99999999-0000-0000-0000-0000000000a2";
        const string Learning = "aaaaaaaa-0000-0000-0000-0000000000a1";
        string GoalJson(string id, string kind = "\"Habit\"", string sources = "", string extra = "", string name = "Run") =>
            $$"""{"id":"{{id}}","areaId":"{{Learning}}","name":"{{name}}","icon":"directions_run","color":"#2E7D6B","kind":{{kind}},"target":{"period":"Day","amount":1,"unit":"YesNo","direction":"AtLeast"},"sources":[{{sources}}],"createdAt":"2026-10-01T08:00:00-05:00","position":1,"editedAt":"2026-11-10T09:00:00-05:00","builtIn":false,"showOnToday":false{{extra}}}""";
        const string HandRule = """{"id":"88888888-0000-0000-0000-0000000000a1","type":"Hand","automatic":true}""";
        const string NewerRule = """{"id":"88888888-0000-0000-0000-0000000000a2","type":"Telepathy","automatic":true}""";
        string goalsJson = "[" + dwJson + "," + GoalJson(UserGoal, sources: HandRule, extra: ""","focusMode":"strict","zMeta":{"v":3}""") + ","
            + GoalJson("99999999-0000-0000-0000-0000000000a3", kind: "\"Quest\"", sources: HandRule) + "," + GoalJson(RuleGoal, sources: HandRule + "," + NewerRule) + "]";
        string areasJson = "[" + workJson + "," + $$"""{"id":"{{Learning}}","name":"Learning","icon":"school","color":"#2E7D6B","position":1,"editedAt":"2026-11-10T09:00:00-05:00","futureColorMode":"dynamic"}""" + "]";
        string entriesJson = $$"""[{"id":"66666666-0000-0000-0000-0000000000a1","goalId":"{{UserGoal}}","day":"2026-11-10","value":1,"source":"Hand","editedAt":"2026-11-10T09:00:00-05:00","position":1,"deviceId":"77777777-0000-0000-0000-000000000001"},{"id":"66666666-0000-0000-0000-0000000000a2","goalId":"{{UserGoal}}","day":"2026-11-10","value":1,"source":"Telescope","editedAt":"2026-11-10T09:00:00-05:00","position":2}]""";
        string remindersJson = $$"""[{"id":"55555555-0000-0000-0000-0000000000a1","goalId":"{{UserGoal}}","days":"Lunar","time":"20:00:00","position":1,"editedAt":"2026-11-10T09:00:00-05:00","repeat":true,"skipWhenDone":true,"nudgeWhenBehind":false}]""";
        string reviewsJson = $$"""[{"id":"44444444-0000-0000-0000-0000000000a1","week":"2026-11-08","decisions":[{"goalId":"{{UserGoal}}","choice":"KeepGoing"},{"goalId":"{{RuleGoal}}","choice":"Defer"}],"position":0,"editedAt":"2026-11-10T09:00:00-05:00"}]""";
        string SealedDoc(string json) => Convert.ToBase64String(fProtector.Protect(json));
        await fDocs.SaveAllAsync(
        [
            new(GS.GoalStore.ItemsKey, new { data = SealedDoc(goalsJson) }),
            new(GS.GoalStore.AreasKey, new { data = SealedDoc(areasJson) }),
            new(GS.GoalStore.EntriesKey, new { data = SealedDoc(entriesJson) }),
            new(GS.GoalStore.RemindersKey, new { data = SealedDoc(remindersJson) }),
            new(GS.GoalStore.ReviewsKey, new { data = SealedDoc(reviewsJson) }),
        ]);
        async Task<string> OpenDoc(string key) =>
            fProtector.Unprotect(Convert.FromBase64String((await fDocs.LoadAsync<JsonElement>(key)).GetProperty("data").GetString()!))!;

        var fStore = new GS.GoalStore(fDocs, fProtector, fClock);
        GS.GoalModelState fState = GS.GoalsMigration.RunBlocking(fDb, fStore, fClock, fDir);
        G.Goal? fUser = fStore.Lists.Goals.FirstOrDefault(goal => goal.Id == Guid.Parse(UserGoal));
        Check("gs0/store: lists written by a newer version open (Ready, not Unreadable), each list's newer item kept aside",
            fState == GS.GoalModelState.Ready && fStore.IsReady && fStore.Lists.Goals.Count == 3
            && fStore.Lists.Newer is { Goals.Count: 1, Entries.Count: 1, Reminders.Count: 1, Areas.Count: 0, Reviews.Count: 0 },
            $"{fState} goals {fStore.Lists.Goals.Count}");
        Check("gs0/store: unknown fields are on the items read; a goal's newer rule and a review's newer decision are kept beside the known ones",
            fUser?.Extra is { Count: 2 } && fStore.Lists.Areas.Single(area => area.Id == Guid.Parse(Learning)).Extra is { Count: 1 }
            && fStore.Lists.Goals.Single(goal => goal.Id == Guid.Parse(RuleGoal)) is { Sources.Count: 1 } ruleGoal && G.GoalNewerJson.NewerOf(ruleGoal.Sources).Count == 1
            && fStore.Lists.Reviews.Single() is { Decisions.Count: 1 } review && G.GoalNewerJson.NewerOf(review.Decisions).Count == 1);

        // An editor rebuilds the goal without its unknown fields; another change rebuilds the lists with "new" (no newer items).
        G.Goal plain = JsonSerializer.Deserialize<G.Goal>(GoalJson(UserGoal, sources: HandRule, name: "Run more"), SyncJson.Options)!;
        G.Goal ruleRebuilt = JsonSerializer.Deserialize<G.Goal>(GoalJson(RuleGoal, sources: HandRule, name: "Rules edited"), SyncJson.Options)!;
        bool fChanged = await fStore.ChangeAsync(null, (lists, now) => lists with
        {
            Goals = lists.Goals.Select(goal => goal.Id == plain.Id ? plain with { EditedAt = now } : goal.Id == ruleRebuilt.Id ? ruleRebuilt with { EditedAt = now } : goal).ToList(),
        });
        await fStore.ChangeAsync(null, (lists, now) => new GS.GoalLists(lists.Areas, lists.Goals, lists.Entries.Select(entry => entry with { Value = 2, Extra = null }).ToList(), lists.Reminders, lists.Reviews));
        string savedGoals = await OpenDoc(GS.GoalStore.ItemsKey);
        string savedEntries = await OpenDoc(GS.GoalStore.EntriesKey);
        Check("gs0/store: an edit that rebuilt a goal keeps its unknown fields and its newer rule; the newer goal is written back at its place",
            fChanged && savedGoals.Contains("\"name\":\"Run more\"", StringComparison.Ordinal) && savedGoals.Contains("\"focusMode\":\"strict\",\"zMeta\":{\"v\":3}", StringComparison.Ordinal)
            && savedGoals.Contains("\"name\":\"Rules edited\"", StringComparison.Ordinal) && savedGoals.Contains(NewerRule, StringComparison.Ordinal)
            && savedGoals.IndexOf("\"Quest\"", StringComparison.Ordinal) is int quest && quest > savedGoals.IndexOf("Run more", StringComparison.Ordinal)
            && quest < savedGoals.IndexOf("Rules edited", StringComparison.Ordinal), savedGoals.Length.ToString());
        Check("gs0/store: a change that built the lists anew keeps every list's newer items and the entries' unknown fields",
            savedEntries.Contains("\"Telescope\"", StringComparison.Ordinal) && savedEntries.Contains("\"value\":2,", StringComparison.Ordinal)
            && savedEntries.Contains("\"deviceId\":\"77777777-0000-0000-0000-000000000001\"", StringComparison.Ordinal)
            && (await OpenDoc(GS.GoalStore.RemindersKey)).Contains("\"Lunar\"", StringComparison.Ordinal)
            && (await OpenDoc(GS.GoalStore.ReviewsKey)).Contains("\"Defer\"", StringComparison.Ordinal)
            && (await OpenDoc(GS.GoalStore.AreasKey)).Contains("\"futureColorMode\":\"dynamic\"", StringComparison.Ordinal));
        var fAgain = new GS.GoalStore(fDocs, fProtector, fClock);
        Check("gs0/store: opened again it is still Ready with the same newer items (nothing stripped by the saves)",
            GS.GoalsMigration.RunBlocking(fDb, fAgain, fClock, fDir) == GS.GoalModelState.Ready && fAgain.Lists.Newer is { Goals.Count: 1, Entries.Count: 1, Reminders.Count: 1 }
            && fAgain.Lists.Goals.Single(goal => goal.Id == plain.Id).Extra is { Count: 2 });

        // A backup made by a newer version: its known goals restore, its newer item is skipped (never the whole backup refused).
        string fBackupDir = DataDirGuard.NewFolder("gs0b");
        var fBackupDb = new LocalDatabase(fBackupDir);
        var fBackupDocs = new SqliteJsonDocumentStore(fBackupDb, fClock);
        var fBackupStore = new GS.GoalStore(fBackupDocs, fProtector, fClock);
        GS.GoalsMigration.RunBlocking(fBackupDb, fBackupStore, fClock, fBackupDir);
        JsonElement newerBackup = JsonDocument.Parse("{\"areas\":" + areasJson + ",\"goals\":" + goalsJson + ",\"entries\":" + entriesJson + ",\"reminders\":[],\"reviews\":[],\"includesNotes\":false}").RootElement;
        string fNote = await AccountabiliBuddy.App.Services.Backup.BackupAccess.Goals(fBackupStore).Import(newerBackup, false);
        Check("gs0/backup: a newer version's backup restores its known goals (unknown fields with them) and skips its newer item",
            fNote.StartsWith("Goals merged", StringComparison.Ordinal) && fBackupStore.Lists.Goals.Any(goal => goal.Id == Guid.Parse(UserGoal) && goal.Extra is { Count: 2 })
            && fBackupStore.Lists.Goals.All(goal => goal.Id != Guid.Parse("99999999-0000-0000-0000-0000000000a3")), fNote);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(fDir, true); Directory.Delete(fBackupDir, true); } catch (IOException) { }
    }
}
