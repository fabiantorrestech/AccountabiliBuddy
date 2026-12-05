using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using Microsoft.Data.Sqlite;

namespace AccountabiliBuddy.App.Services;

// AB fixes #51: a session that ends without "End and mark the rest unfinished" sends its open tasks back to Next as the same tasks
// (ArchiveAsync). Until the next session starts (here, or seen live on another device) and only on the day it ended, Today's This session
// offers them again ("From last session"); this PC remembers which tasks those are in document "session.returned" (the end time and task
// ids only, never synced, no backup). Nothing here ends, shortens or unlocks a session.
public sealed partial class SessionTasksService
{
    private const string ReturnedKey = "session.returned";

    // The tasks the last session sent back to Next, in the session's order, and when it ended; null when nothing is offered.
    private ReturnedTasks? _returned;

    /// <summary>
    /// "From last session": the tasks the last session sent back to Next that are still there and open, in the session's order. None while
    /// a session runs (a test one too), once dismissed, once a new session started (<see cref="SessionSeenElsewhereAsync"/> for another
    /// device's), or once the day it ended is over.
    /// </summary>
    public IReadOnlyList<TaskItem> ReturnedFromLastSession()
    {
        if (_returned is null || _sessions.State.IsActive || Current.SessionStart is not null || _taskStore is not { IsActive: true } store
            || LocalDate(_returned.EndedAt) != LocalDate(_time.GetUtcNow()))
        {
            return [];
        }

        Dictionary<Guid, TaskItem> inNext = store.Lists.Tasks
            .Where(item => item.Task.IsLive && item.Task.Bin == TaskBin.Next && !item.Task.IsDone)
            .GroupBy(item => item.Id)
            .ToDictionary(group => group.Key, group => group.First().Task);
        return _returned.TaskIds.Where(inNext.ContainsKey).Select(id => inNext[id]).ToList();
    }

    /// <summary>
    /// The open tasks the session that started at <paramref name="sessionStart"/> sent back to the task list, and where to (Next, or
    /// Queued after "End and mark the rest unfinished"); null when it sent none (the Archive's line for that session).
    /// </summary>
    public (int Count, TaskBin Bin)? ReturnedBy(DateTimeOffset sessionStart)
    {
        SessionChecklist? record = _history.LastOrDefault(item => StartsNear(item, sessionStart));
        return record?.ReturnedOpen is { Count: > 0 } returned ? (returned.Count, record.UnfinishedToQueued ? TaskBin.Queued : TaskBin.Next) : null;
    }

    /// <summary>Whether a session that started on <paramref name="date"/> (local) sent open tasks back to the task list (the shutdown routine's line).</summary>
    public bool ReturnedOn(DateOnly date)
    {
        return _history.Any(item => item.SessionStart is DateTimeOffset start && LocalDate(start) == date && item.ReturnedOpen is { Count: > 0 });
    }

    /// <summary>A session is live on another device (ADR 85): a new session started, so the last one's offer is over (its tasks stay in Next).</summary>
    public Task SessionSeenElsewhereAsync()
    {
        return ForgetReturnedAsync();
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
            _returned = Task.Run(() => _store.LoadAsync<ReturnedTasks>(ReturnedKey)).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is SqliteException or JsonException)
        {
            _returned = null;
        }
    }

    // The session that just ended sent these tasks to Next: they replace whatever an earlier session left on offer.
    private async Task RememberReturnedAsync(List<Guid> taskIds)
    {
        _returned = new ReturnedTasks(_time.GetUtcNow(), taskIds);
        await _store.SaveAsync(ReturnedKey, _returned);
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

    // Document "session.returned": when the session ended and the tasks it sent to Next.
    private sealed record ReturnedTasks(DateTimeOffset EndedAt, List<Guid> TaskIds);
}
