using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// The task list as the task store holds it after the migration (L0), and the store's normalise, local-edit and file helpers.
/// </summary>
internal static class TaskStoreFixtures
{
    public static TaskLists Norm(TaskLists lists, Guid by, DateTimeOffset at) => TaskListRules.Normalize(lists, by, self, at);
    public static readonly TaskLists L0 = Norm(TaskLists.From(Legacy(TaskMigration.Run(Input(true)))), self, now);
    public static TaskItem? In(TaskLists lists, Guid id) => lists.Tasks.Select(t => t.Task).FirstOrDefault(t => t.Id == id);
    public static string Sig(TaskLists lists) => lists.Signature();
    public static TaskLists Local(TaskLists lists, OldTaskFields changed, DateTimeOffset at) => Norm(TaskListRules.ApplyLocal(lists, changed, self, at, zone, 3, null), self, at);
    public static SyncDeviceCard Card(Guid id, string kind, DateTimeOffset at) => new(id, kind, kind, "1", at, [], false, new Dictionary<Guid, DateTimeOffset>());
    public static SyncFile BaseFile(Guid id, string kind, DateTimeOffset at) => new(1, Card(id, kind, at), [], [], null, []);
}
