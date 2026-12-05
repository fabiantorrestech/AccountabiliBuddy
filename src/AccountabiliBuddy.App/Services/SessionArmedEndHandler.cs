using AccountabiliBuddy.Core.Domain;

namespace AccountabiliBuddy.App.Services;

/// <summary>An armed "End session early" (ADR 66): the session ends when the wait is over, as the end dialog would have ended it.</summary>
public sealed class SessionArmedEndHandler : IArmedEndHandler
{
    private readonly SessionController _sessions;

    public SessionArmedEndHandler(SessionController sessions)
    {
        _sessions = sessions;
    }

    public ArmedEndKind Kind => ArmedEndKind.EndSession;

    public string Label(ArmedEnd end) => _sessions.State.IsTest ? "Test ends" : "Session ends";

    public string DoneTitle(ArmedEnd end) => "Session ended";

    public bool IsStillDue(ArmedEnd end) => _sessions.State.IsActive && _sessions.State.ProfileId == end.ProfileId;

    /// <summary>"End and mark the rest unfinished": tells the session's tasks just before the end (set by the app; null before the task list).</summary>
    public Func<Task<int>>? MarkRestUnfinished { get; set; }

    /// <summary>
    /// How many open tasks go back to Next when the session ends without "End and mark the rest unfinished" (#51; set by the app, null
    /// before the task list).
    /// </summary>
    public Func<int>? UnfinishedToNext { get; set; }

    public async Task<string> ApplyAsync(ArmedEnd end, string reason)
    {
        int toQueued = end.UnfinishedToQueued && MarkRestUnfinished is not null ? await MarkRestUnfinished() : 0;
        // Read before the end: once it ended, the checklist is the next session's draft.
        int toNext = toQueued == 0 ? UnfinishedToNext?.Invoke() ?? 0 : 0;
        _sessions.EndSession(reason);
        const string Ended = "Your focus session ended early, as you confirmed.";
        return (toQueued, toNext) switch
        {
            (1, _) => $"{Ended} Its unfinished task is back in Queued.",
            (> 1, _) => $"{Ended} Its {toQueued} unfinished tasks are back in Queued.",
            (_, 1) => $"{Ended} Its unfinished task is back in Next.",
            (_, > 1) => $"{Ended} Its {toNext} unfinished tasks are back in Next.",
            _ => Ended,
        };
    }
}
