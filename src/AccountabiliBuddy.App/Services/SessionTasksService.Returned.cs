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

    /// <summary>
    /// Whether a session that ended on <paramref name="date"/> (local, the day "From last session" counts too; a record made before its
    /// end was kept: the day it started) sent open tasks back to the task list (the shutdown routine's line).
    /// </summary>
    public bool ReturnedOn(DateOnly date)
    {
        return _history.Any(item =>
        {
            DateTimeOffset? endedOrStarted = item.ReturnedAt ?? item.SessionStart;
            return item.ReturnedOpen is { Count: > 0 } && endedOrStarted is DateTimeOffset at && LocalDate(at) == date;
        });
    }

    /// <summary>A session is live on another device (ADR 85): a new session started, so the last one's offer is over (its tasks stay in Next).</summary>
    public Task SessionSeenElsewhereAsync()
    {
        return ForgetReturnedAsync();
    }

    /// <summary>How many open tasks go back to Next when the running session ends without "End and mark the rest unfinished" (0 before the task list).</summary>
    public int UnfinishedGoingToNext => SendsOpenTasksBack(Current) && !Current.UnfinishedToQueued ? Current.Tasks.Count(task => !task.IsDone) : 0;

    /// <summary>"Add again" moved one of the offered tasks into This session: it is no longer on offer, even if it comes back to Next.</summary>
    public async Task ForgetReturnedTaskAsync(Guid taskId)
    {
        if (_returned is null || !_returned.TaskIds.Contains(taskId))
        {
            return;
        }

        List<Guid> rest = _returned.TaskIds.Where(id => id != taskId).ToList();
        if (rest.Count == 0)
        {
            await ForgetReturnedAsync();
            return;
        }

        _returned = _returned with { TaskIds = rest };
        await _store.SaveAsync(ReturnedKey, _returned);
    }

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

    /// <summary>
    /// Tasks the user deleted from the task list: the records that sent them back to it stop listing them (their goal attribution and
    /// their checklist in the sync file no longer carry the title). Only a delete the user made: a running session holding its tasks
    /// back from the list is no delete.
    /// </summary>
    /// <returns>What was dropped (each record's session start with the task), for <see cref="RestoreReturnedAsync"/> when the delete is undone.</returns>
    public async Task<IReadOnlyList<(DateTimeOffset? SessionStart, SessionTask Task)>> DropReturnedAsync(IReadOnlyList<Guid> taskIds)
    {
        HashSet<Guid> deleted = taskIds.ToHashSet();
        if (!_history.Any(item => HoldsReturned(item, deleted)))
        {
            return [];
        }

        List<(DateTimeOffset? SessionStart, SessionTask Task)> dropped = _history
            .SelectMany(item => (item.ReturnedOpen ?? []).Where(task => deleted.Contains(task.Id)).Select(task => (item.SessionStart, task)))
            .ToList();
        _history = _history.Select(item => HoldsReturned(item, deleted)
            ? item with { ReturnedOpen = item.ReturnedOpen!.Where(task => !deleted.Contains(task.Id)).ToList() is { Count: > 0 } kept ? kept : null }
            : item).ToList();
        await SaveHistoryAsync();
        return dropped;
    }

    /// <summary>
    /// The delete that dropped these tasks from their records (<see cref="DropReturnedAsync"/>) was undone and they are back in the list:
    /// each record that still exists lists it again as sent back to Next. One already listed, or whose record is gone, is left alone.
    /// </summary>
    public async Task RestoreReturnedAsync(IReadOnlyList<(DateTimeOffset? SessionStart, SessionTask Task)> dropped)
    {
        bool changed = false;
        foreach ((DateTimeOffset? sessionStart, SessionTask task) in dropped)
        {
            int at = _history.FindIndex(item => item.SessionStart == sessionStart && !item.OutsideSession);
            if (at < 0 || _history[at].ReturnedOpen?.Any(held => held.Id == task.Id) == true)
            {
                continue;
            }

            SessionChecklist record = _history[at];
            _history = _history.Select((item, index) => index == at ? record with { ReturnedOpen = [.. record.ReturnedOpen ?? [], task] } : item).ToList();
            changed = true;
        }

        if (changed)
        {
            await SaveHistoryAsync();
        }
    }

    private static bool HoldsReturned(SessionChecklist item, HashSet<Guid> ids)
    {
        return item.ReturnedOpen?.Any(task => ids.Contains(task.Id)) == true;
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
