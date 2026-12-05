using AccountabiliBuddy.Core.Domain;

namespace AccountabiliBuddy.Core.Engine;

/// <summary>
/// Pairs session start and end events into <see cref="SessionRecord"/>s for the History list. A start followed by
/// another start (the app was closed mid-session and did not resume) becomes a record without an end.
/// Interrupted/Resumed pairs inside a session add up to <see cref="SessionRecord.AppClosedFor"/>; AwayStarted/AwayEnded
/// pairs become <see cref="SessionRecord.Away"/> (an away with no return closes at the session's end), and so do the
/// PlanningStarted/PlanningEnded pair of the planning stage (kind <see cref="AwayKind.Planning"/>: it is not focus time, and
/// a planning stage still going closes at the session's end). Sessions added by hand
/// (ADR 20) are paired on their own, so one placed inside a recorded session never cuts it.
/// </summary>
public static class SessionHistoryBuilder
{
    /// <param name="events">Events oldest first.</param>
    /// <returns>Sessions newest first.</returns>
    public static IReadOnlyList<SessionRecord> Build(IEnumerable<SessionEvent> events)
    {
        List<SessionEvent> all = events.ToList();
        List<SessionRecord> records = Pair(all.Where(sessionEvent => sessionEvent.Mode != SessionMode.Added));
        // Two hand-added sessions may touch (one ends when the next starts), and whichever was saved later is read later at that instant:
        // an end comes before a start at the same time, so each pairs with its own (the sort is stable otherwise).
        records.AddRange(Pair(all.Where(sessionEvent => sessionEvent.Mode == SessionMode.Added)
            .OrderBy(sessionEvent => sessionEvent.At)
            .ThenBy(sessionEvent => sessionEvent.Kind == SessionEventKind.Started ? 1 : 0)));
        return records.OrderByDescending(record => record.StartedAt).ToList();
    }

    /// <summary>Pairs one stream of events, oldest first, into sessions oldest first.</summary>
    private static List<SessionRecord> Pair(IEnumerable<SessionEvent> events)
    {
        var records = new List<SessionRecord>();
        SessionEvent? open = null;
        DateTimeOffset? interruptedAt = null;
        TimeSpan closedFor = TimeSpan.Zero;
        DateTimeOffset? awaySince = null;
        AwayKind awayKind = AwayKind.Break;
        DateTimeOffset? planningSince = null;
        List<AwayStretch>? away = null;

        foreach (SessionEvent sessionEvent in events)
        {
            switch (sessionEvent.Kind)
            {
                case SessionEventKind.Started:
                    if (open is not null)
                    {
                        records.Add(new SessionRecord(open.At, open.Mode, open.ProfileId, null, null, null, closedFor,
                            CloseAway(away, awaySince, awayKind, planningSince, DateTimeOffset.MaxValue)));
                    }

                    open = sessionEvent;
                    interruptedAt = null;
                    closedFor = TimeSpan.Zero;
                    awaySince = null;
                    planningSince = null;
                    away = null;
                    continue;

                case SessionEventKind.PlanningStarted:
                    if (open is not null && planningSince is null)
                    {
                        planningSince = sessionEvent.At;
                    }

                    continue;

                case SessionEventKind.PlanningEnded:
                    if (planningSince is DateTimeOffset planned && sessionEvent.At >= planned)
                    {
                        (away ??= []).Add(new AwayStretch(planned, sessionEvent.At, AwayKind.Planning));
                    }

                    planningSince = null;
                    continue;

                case SessionEventKind.AwayStarted:
                    if (open is not null && awaySince is null)
                    {
                        awaySince = sessionEvent.At;
                        // The reason holds the kind's name; anything else (or none) reads as a break.
                        awayKind = Enum.TryParse(sessionEvent.Reason, out AwayKind kind) ? kind : AwayKind.Break;
                    }

                    continue;

                case SessionEventKind.AwayEnded:
                    if (awaySince is DateTimeOffset left && sessionEvent.At >= left)
                    {
                        (away ??= []).Add(new AwayStretch(left, sessionEvent.At, awayKind));
                    }

                    awaySince = null;
                    continue;

                case SessionEventKind.SideTaskExtended:
                    continue; // Only its reason matters, and that stays encrypted; it neither opens nor closes a session.

                case SessionEventKind.FocusExtended:
                    continue; // The session simply ran longer: its end comes from the Completed/Ended event; it neither opens nor closes one.

                case SessionEventKind.Interrupted:
                    interruptedAt = sessionEvent.At;
                    continue;

                case SessionEventKind.Resumed:
                    if (interruptedAt is DateTimeOffset since && sessionEvent.At > since)
                    {
                        closedFor += sessionEvent.At - since;

                        // ADR 60: not focus. An open step away or planning stage already covers this time.
                        if (awaySince is null && planningSince is null)
                        {
                            (away ??= []).Add(new AwayStretch(since, sessionEvent.At, AwayKind.DeviceOff));
                        }
                    }

                    interruptedAt = null;
                    continue;
            }

            if (open is null)
            {
                continue; // The start fell outside the queried period.
            }

            records.Add(new SessionRecord(
                open.At, open.Mode, open.ProfileId, sessionEvent.At, sessionEvent.Kind, sessionEvent.Reason, closedFor,
                CloseAway(away, awaySince, awayKind, planningSince, sessionEvent.At)));
            open = null;
            closedFor = TimeSpan.Zero;
            awaySince = null;
            planningSince = null;
            away = null;
        }

        if (open is not null)
        {
            records.Add(new SessionRecord(open.At, open.Mode, open.ProfileId, null, null, null, closedFor,
                CloseAway(away, awaySince, awayKind, planningSince, DateTimeOffset.MaxValue)));
        }

        return records;
    }

    /// <summary>The session's away stretches, with an away or a planning stage still going closed at <paramref name="end"/>.</summary>
    private static IReadOnlyList<AwayStretch>? CloseAway(
        List<AwayStretch>? away, DateTimeOffset? awaySince, AwayKind kind, DateTimeOffset? planningSince, DateTimeOffset end)
    {
        if (awaySince is DateTimeOffset since && end >= since)
        {
            (away ??= []).Add(new AwayStretch(since, end, kind));
        }

        if (planningSince is DateTimeOffset planned && end >= planned)
        {
            (away ??= []).Add(new AwayStretch(planned, end, AwayKind.Planning));
        }

        return away?.OrderBy(stretch => stretch.From).ToList();
    }
}
