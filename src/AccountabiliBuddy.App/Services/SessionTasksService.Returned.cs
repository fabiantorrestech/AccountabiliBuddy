using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using Microsoft.Data.Sqlite;

namespace AccountabiliBuddy.App.Services;

// AB fixes #51: a session that ends without "End and mark the rest unfinished" sends its open tasks back to Next as the same tasks
// (ArchiveAsync). Until the next session starts, Today's This session offers them again ("From last session"); this PC remembers which
// tasks those are in document "session.returned" (task ids only, never synced, no backup). Nothing here ends, shortens or unlocks a session.
public sealed partial class SessionTasksService
{
    private const string ReturnedKey = "session.returned";

    // The tasks the last session sent back to Next, in the session's order; null when nothing is offered.
    private List<Guid>? _returned;

    /// <summary>
    /// "From last session": the tasks the last session sent back to Next that are still there and open, in the session's order. None while
    /// a session runs (a test one too), once dismissed, or once a new session started.
    /// </summary>
    public IReadOnlyList<TaskItem> ReturnedFromLastSession()
    {
        if (_returned is null || _sessions.State.IsActive || Current.SessionStart is not null || _taskStore is not { IsActive: true } store)
        {
            return [];
        }

        Dictionary<Guid, TaskItem> inNext = store.Lists.Tasks
            .Where(item => item.Task.IsLive && item.Task.Bin == TaskBin.Next && !item.Task.IsDone)
            .GroupBy(item => item.Id)
            .ToDictionary(group => group.Key, group => group.First().Task);
        return _returned.Where(inNext.ContainsKey).Select(id => inNext[id]).ToList();
    }

    /// <summary>How many open tasks go back to Next when the running session ends without "End and mark the rest unfinished" (0 before the task list).</summary>
    public int UnfinishedGoingToNext => SendsOpenTasksBack(Current) && !Current.UnfinishedToQueued ? Current.Tasks.Count(task => !task.IsDone) : 0;

    /// <summary>× on "From last session": nothing more is offered (the tasks stay in Next).</summary>
    public Task DismissReturnedAsync()
    {
        return ForgetReturnedAsync();
    }

    private void LoadReturnedBlocking()
    {
        try
        {
            _returned = Task.Run(() => _store.LoadAsync<List<Guid>>(ReturnedKey)).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is SqliteException or JsonException)
        {
            _returned = null;
        }
    }

    // The session that just ended sent these tasks to Next: they replace whatever an earlier session left on offer.
    private async Task RememberReturnedAsync(List<Guid> taskIds)
    {
        _returned = taskIds;
        await _store.SaveAsync(ReturnedKey, taskIds);
    }

    // Dismissed, or a new session started: nothing is offered any more.
    private async Task ForgetReturnedAsync()
    {
        if (_returned is null)
        {
            return;
        }

        _returned = null;
        await _store.DeleteAsync(ReturnedKey);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
