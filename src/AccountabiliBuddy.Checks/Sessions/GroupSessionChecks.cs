using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.Checks.Sessions;

/// <summary>
/// PS1a (Core): ADR 85's live-session rule (R2/R3 with the B4 clamp), the session pieces a phone writes (R-shape), the task JSON, the
/// end-at-once rule (R9/B6) and what a receiver keeps when a phone's log can't be read (B5). Expectations are stated by hand next to the
/// case lists in GroupSessionCases (never taken from the code under test); the fixtures only write what the C# code gives.
/// </summary>
internal static class GroupSessionChecks
{
    public static void Run(Action<string, bool, string> check)
    {
        void Local(string name, bool ok, string detail = "") => check("ps1: " + name, ok, detail);
        Chk Check = Local;
        Live(Check);
        Pieces(Check);
        Tasks(Check);
        EndAtOnce(Check);
        Ops(Check);
        Merge(Check);
        Clamp(Check);
    }

    private static DateTimeOffset Now => GroupSessionCases.Now;

    private static DateTimeOffset At(int minutes) => GroupSessionCases.At(minutes);

    // ---------------------------------------------------------------- live

    private static void Live(Chk Check)
    {
        foreach (GroupSessionCases.LiveCase c in GroupSessionCases.LiveCases())
        {
            ReceivedSyncFile[] received = GroupSessionCases.Received(c.Files);
            bool[] isLive = received.Select(file => GroupSessions.IsLive(file.File, file.ReceivedAt, Now)).ToArray();
            Check($"live: {c.Name}: IsLive per file", isLive.SequenceEqual(c.IsLive), string.Join(",", isLive));

            GroupSessionLive? live = GroupSessions.LiveElsewhere(received, Now);
            bool liveOk = c.LiveIndex < 0
                ? live is null
                : live is not null && live.DeviceId == received[c.LiveIndex].File.Device.DeviceId && live.Name == received[c.LiveIndex].File.Device.Name
                  && live.Kind == received[c.LiveIndex].File.Device.Kind && live.EndsAt == (c.EndsAtMinutes is int m ? At(m) : null)
                  && live.Paused == c.Paused && live.NoSetEnd == c.NoSetEnd;
            Check($"live: {c.Name}: LiveElsewhere", liveOk, live is null ? "null" : GroupSessionCases.S(live));

            GroupSessionStale? stale = GroupSessions.StaleElsewhere(received, Now);
            bool staleOk = c.StaleIndex < 0
                ? stale is null
                : stale is not null && stale.DeviceId == received[c.StaleIndex].File.Device.DeviceId && c.StaleHeardMinutes is int heard && stale.LastHeardAt == At(heard);
            Check($"live: {c.Name}: StaleElsewhere", staleOk, stale is null ? "null" : GroupSessionCases.S(stale));

            // The order the files come in changes nothing.
            GroupSessionLive? reversed = GroupSessions.LiveElsewhere(received.Reverse(), Now);
            Check($"live: {c.Name}: order of files changes nothing", GroupSessionCases.S(reversed) == GroupSessionCases.S(live)
                && GroupSessionCases.S(GroupSessions.StaleElsewhere(received.Reverse(), Now)) == GroupSessionCases.S(stale));
        }

        // A stale phone never blocks Start by itself (R3): only a live one does.
        SyncFile quiet = GroupSessionCases.FileOf(SyncDeviceCard.KindPhone, "Pixel", GroupSessionCases.PhoneA, -16, GroupSessionCases.Run(-20, 30));
        Check("live: a quiet phone leaves LiveElsewhere empty (R3)", GroupSessions.LiveElsewhere([new ReceivedSyncFile(quiet, At(-16))], Now) is null);
        // The 15 minute boundary on the clock: 15:00 is live, 15:00:01 is not.
        SyncFile edge = GroupSessionCases.FileOf(SyncDeviceCard.KindPhone, "Pixel", GroupSessionCases.PhoneA, -15, GroupSessionCases.Run(-20, 30));
        Check("live: 15 minutes exactly is live, one second more is not",
            GroupSessions.IsLive(edge, At(-15), Now) && !GroupSessions.IsLive(edge, At(-15), Now.AddSeconds(1)));
        // The ahead tolerance on the clock: +2:00 is live, +2:01 is not.
        SyncFile ahead = GroupSessionCases.FileOf(SyncDeviceCard.KindPhone, "Pixel", GroupSessionCases.PhoneA, 2, GroupSessionCases.Run(-20, 30));
        Check("live: a stamp 2 minutes ahead is live, one second more is not",
            GroupSessions.IsLive(ahead, Now, Now) && !GroupSessions.IsLive(ahead, Now, Now.AddSeconds(-1)));
    }

    // ---------------------------------------------------------------- pieces

    // What each case in GroupSessionCases.PieceCases must give, by hand: (start, end or null for open, has the checklist, offMinutesBefore).
    private static readonly (int Start, int? End, bool Tasks, int? Off)[][] ExpectedPieces =
    [
        [(-120, -60, true, null)],
        [(-180, -150, true, null), (-140, -120, false, null), (-110, -100, false, null), (-70, -60, false, null)],
        [(-180, -150, true, null), (-120, -60, false, 30)],
        [(-180, -70, true, null)],
        [(-170, -60, true, null)],
        [(-120, -100, true, null), (-90, -20, false, null), (0, null, true, null)],
        [(-120, -90, true, null), (-60, null, true, 30)],
        [(-120, -110, true, null), (-100, -90, false, null), (-60, null, true, 30)],
        [(-30, null, false, null)],
        [(-200, -100, true, null), (-30, null, true, null)],
        [(-14 * 24 * 60 + 60, -14 * 24 * 60 + 120, false, null), (-120, -60, true, null)],
        [(-120, -60, true, null)],
        [],
        [(-120, -60, true, null)],
        [(-120, -110, true, null), (-100, -90, false, null), (-70, -60, false, null), (-50, -20, false, null), (0, null, true, null)],
        [(-120, -30, true, null), (0, null, true, null)],
        [(-120, -30, true, null), (0, null, true, null)],
        [(-120, -60, true, null), (-30, null, true, null)],
        [(-120, -60, true, null), (-50, null, true, null)],
        [(-120, -10, true, null), (0, null, true, null)],
        [(-120, -60, true, null), (0, null, true, null)],
        [],
        [(-120, -60, true, null)],
        [(-21070, -21059, false, null), (-21000, -20940, false, null)],
    ];

    private static void Pieces(Chk Check)
    {
        IReadOnlyList<GroupSessionCases.PieceCase> cases = GroupSessionCases.PieceCases();
        Check("pieces: every case has hand-stated expectations", cases.Count == ExpectedPieces.Length, $"{cases.Count} vs {ExpectedPieces.Length}");
        DateTimeOffset coversFromOld = new(2026, 11, 2, 0, 0, 0, TimeSpan.FromHours(-5));
        for (int i = 0; i < cases.Count && i < ExpectedPieces.Length; i++)
        {
            GroupSessionCases.PieceCase c = cases[i];
            SyncFile built = GroupSessionCases.BuildPieces(c);
            if (c.Name.StartsWith("S1:", StringComparison.Ordinal))
            {
                // Hand-stated in seconds from Now - 300 minutes: pieces 0-300, 359-659, 719-1019, 2849-3149, 5039-5339; gaps 59 s, 60 s, 30:30, 31:30.
                (int Start, int End, int? Off)[] rounding = [(0, 300, null), (359, 659, null), (719, 1019, 1), (2849, 3149, 31), (5039, 5339, 32)];
                DateTimeOffset t0 = At(-300);
                bool ok = built.Sessions.Count == rounding.Length;
                for (int k = 0; ok && k < rounding.Length; k++)
                {
                    ok = built.Sessions[k].Start == t0.AddSeconds(rounding[k].Start) && built.Sessions[k].End == t0.AddSeconds(rounding[k].End)
                         && built.Sessions[k].OffMinutesBefore == rounding[k].Off;
                }

                Check($"pieces: {c.Name}", ok, GroupSessionCases.S(built.Sessions));
                continue;
            }

            var expected = ExpectedPieces[i];
            bool shape = built.Sessions.Count == expected.Length;
            for (int k = 0; shape && k < expected.Length; k++)
            {
                SyncSession got = built.Sessions[k];
                shape = got.Start == At(expected[k].Start)
                        && got.End == (expected[k].End is int end ? At(end) : null)
                        && (got.Tasks is not null) == expected[k].Tasks
                        && got.OffMinutesBefore == expected[k].Off
                        && !got.Added && got.Profile == "Deep work";
            }

            Check($"pieces: {c.Name}", shape, GroupSessionCases.S(built.Sessions));

            // coversFrom: the midnight before now minus 14 days when the phone keeps an older record, else now minus 90 days.
            bool keepsOlder = c.OldestSessionStart is DateTimeOffset o && o < coversFromOld;
            DateTimeOffset expectedCovers = keepsOlder ? coversFromOld : Now - TimeSpan.FromDays(90);
            Check($"pieces: coversFrom: {c.Name}", built.CoversFrom == expectedCovers, built.CoversFrom?.ToString("O") ?? "null");
        }

        // PS1a follow-up: the running session's open piece carries the checklist (as piece 0 does); an ended session's later pieces never do.
        foreach (GroupSessionCases.PieceCase c in cases)
        {
            SyncFile file = GroupSessionCases.BuildPieces(c);
            DateTimeOffset? hand = c.Running && c.Records.Length > 0 ? c.Records[0].Start : null;
            Check($"pieces: running session start: {c.Name}", SyncFileBuilder.RunningSessionStart(GroupSessionCases.RecordsOf(c)) == hand);
            for (int k = 0; k < file.Sessions.Count; k++)
            {
                bool open = file.Sessions[k].End is null;
                SessionTask[]? recordTasks = c.Records.FirstOrDefault(r => r.Start <= file.Sessions[k].Start && (r.End is null || r.End >= file.Sessions[k].Start))?.Tasks;
                bool expectTasks = recordTasks is not null && (k == 0 || open);
                if (c.Records.Length == 1 && c.Records[0].Tasks is not null)
                {
                    Check($"pieces: checklist only on the first piece and the open one: {c.Name}: piece {k}", (file.Sessions[k].Tasks is not null) == expectTasks);
                }
            }
        }

        // The start of the running session: the newest non-added record, only when it has no end.
        DateTimeOffset s0 = At(-60);
        SessionRecord Rec(DateTimeOffset start, DateTimeOffset? end, SessionMode mode = SessionMode.Manual) => new(start, mode, null, end, null, null);
        Check("pieces: RunningSessionStart skips a session added by hand", SyncFileBuilder.RunningSessionStart([Rec(At(-10), At(-5), SessionMode.Added), Rec(s0, null)]) == s0);
        Check("pieces: RunningSessionStart is null when the newest session has ended", SyncFileBuilder.RunningSessionStart([Rec(s0, At(-30))]) is null);
        Check("pieces: RunningSessionStart is null for no sessions", SyncFileBuilder.RunningSessionStart([]) is null);

        // The JSON: the key is last in running, left out when null; a file without it reads as null.
        string withKey = GroupSessionCases.S(GroupSessionCases.Run(-20, 30, offMinutes: -2, sessionStartMinutes: -45));
        Check("pieces: sessionStartedAt is written after offSince", withKey.Contains("\"offSince\":", StringComparison.Ordinal) && withKey.EndsWith("\"sessionStartedAt\":\"" + GroupSessionCases.Iso(At(-45)) + "\"}", StringComparison.Ordinal), withKey);
        Check("pieces: sessionStartedAt is left out when null", !GroupSessionCases.S(GroupSessionCases.Run(-20, 30)).Contains("sessionStartedAt", StringComparison.Ordinal));
        SyncRunning? read = JsonSerializer.Deserialize<SyncRunning>(GroupSessionCases.S(GroupSessionCases.Run(-20, 30)), SyncJson.Options);
        Check("pieces: a running without the key reads as null", read is not null && read.SessionStartedAt is null);
        SyncRunning? readKey = JsonSerializer.Deserialize<SyncRunning>(withKey, SyncJson.Options);
        Check("pieces: sessionStartedAt is read", readKey?.SessionStartedAt == At(-45));

        // S4: the local-only task is a stub; the other task goes whole.
        GroupSessionCases.PieceCase localCase = cases.Single(c => c.Name.StartsWith("S4:", StringComparison.Ordinal));
        IReadOnlyList<SessionTask> localTasks = GroupSessionCases.BuildPieces(localCase).Sessions.Single().Tasks!;
        Check("pieces: S4: a local-only task goes as its stub (no text, no steps, its keeper)",
            localTasks[0].Title.Length == 0 && localTasks[0].LocalTo == GroupSessionCases.Pc1 && localTasks[0].Subtasks.Count == 0 && localTasks[0].Id == GroupSessionCases.TaskOf(5, false).Id);
        Check("pieces: S4: another task goes whole", localTasks[1].Title == "Task 6" && localTasks[1].LocalTo is null);
        SessionTask plain = GroupSessionCases.TaskOf(7, false);
        Check("pieces: S4: ForSyncFile leaves a shared task as it is", ReferenceEquals(plain.ForSyncFile(), plain));

        // The JSON text of a piece: optional keys left out when null (the C# writer), the same names as the PC's file.
        SyncFile withTasks = GroupSessionCases.BuildPieces(cases[0]);
        string text = GroupSessionCases.S(withTasks.Sessions);
        Check("pieces: JSON names and order (start, end, profile, added, tasks)",
            text.StartsWith("[{\"start\":", StringComparison.Ordinal) && text.Contains("\"profile\":\"Deep work\",\"added\":false,\"tasks\":[", StringComparison.Ordinal)
            && !text.Contains("offMinutesBefore", StringComparison.Ordinal), text);
        string off = GroupSessionCases.S(GroupSessionCases.BuildPieces(cases[2]).Sessions);
        Check("pieces: offMinutesBefore is the last key", off.Contains("\"offMinutesBefore\":30}", StringComparison.Ordinal), off);
    }

    // ---------------------------------------------------------------- tasks

    private static void Tasks(Chk Check)
    {
        IReadOnlyList<GroupSessionCases.TaskCase> cases = GroupSessionCases.TaskCases();
        foreach (GroupSessionCases.TaskCase c in cases)
        {
            bool readable = GroupSessionCases.TryReadTasks(c.Json, out IReadOnlyList<SessionTask>? tasks);
            Check($"tasks: {c.Name}: readable = {c.Readable}", readable == c.Readable);
            if (!c.Readable || tasks is null)
            {
                continue;
            }

            // C# also writes the computed "isDone" on every task and step; the phone's writer doesn't, and the readers ignore it.
            string written = GroupSessionCases.WithoutIsDone(GroupSessionCases.S(tasks));
            // Written text equals the phone's text for every case but the upper-case id (written in lower case).
            string expectedText = c.Name.StartsWith("an upper-case", StringComparison.Ordinal) ? c.Json.Replace("AAAAAAAA", "aaaaaaaa") : c.Json;
            Check($"tasks: {c.Name}: written back byte for byte", written == expectedText, written);
        }

        GroupSessionCases.TryReadTasks(cases[0].Json, out IReadOnlyList<SessionTask>? withLabels);
        Check("tasks: labels are read", withLabels!.Single().Labels!.SequenceEqual(["deep", "Email"]));
        GroupSessionCases.TryReadTasks(cases[1].Json, out IReadOnlyList<SessionTask>? without);
        Check("tasks: no labels key reads as null", without!.Single().Labels is null);
        GroupSessionCases.TryReadTasks(cases[5].Json, out IReadOnlyList<SessionTask>? local);
        Check("tasks: a local stub keeps its keeper and has no text", local!.Single().LocalTo == GroupSessionCases.Pc1 && local!.Single().Title.Length == 0);
    }

    // ---------------------------------------------------------------- end at once

    private static void EndAtOnce(Chk Check)
    {
        foreach (GroupSessionCases.EndCase c in GroupSessionCases.EndCases())
        {
            Check($"end-at-once: {c.Name}", c.Checklist.CanEndAtOnce(At(c.NowMinutes)) == c.Hand, $"dropped {c.Checklist.DroppedOpen} allDone {c.Checklist.AllDone}");
        }

        foreach ((string name, SessionChecklist list, DateTimeOffset now, bool hand) in GroupSessionCases.EndBoundaryCases())
        {
            Check($"end-at-once: {name}", list.CanEndAtOnce(now) == hand);
        }
    }

    // ---------------------------------------------------------------- the drop tracking (B6, S3)

    private static void Ops(Chk Check)
    {
        foreach (GroupSessionCases.OpsCase c in GroupSessionCases.OpsCases())
        {
            var dropped = new List<int>();
            var canEnd = new List<bool>();
            // Hand-stated: droppedOpen and "can end at once" after the start and after each op.
            SessionChecklist last = GroupSessionCases.ApplyOpsFor(c, (_, list) =>
            {
                dropped.Add(list.DroppedOpen);
                canEnd.Add(list.CanEndAtOnce(Now));
            });
            Check($"ops: {c.Name}: droppedOpen after each step", dropped.SequenceEqual(c.Dropped), string.Join(",", dropped));
            Check($"ops: {c.Name}: can end at once after each step", canEnd.SequenceEqual(c.CanEnd), string.Join(",", canEnd));
            _ = last;
        }
    }

    // ---------------------------------------------------------------- merge (B5)

    private static void Merge(Chk Check)
    {
        foreach (GroupSessionCases.MergeCase c in GroupSessionCases.MergeCases())
        {
            SyncFile stored = GroupSessionCases.MergeSender(c.StoredWrittenAt ?? At(-60 * 24 * 3), null, c.StoredStarts);
            SyncFile incoming = GroupSessionCases.MergeSender(c.IncomingWrittenAt, c.IncomingCoversFrom, c.IncomingStarts);
            DateTimeOffset[] kept = SyncMerge.Merge(stored, incoming, Now, c.StoredReceivedAt).Sessions.Select(s => s.Start).OrderBy(s => s).ToArray();
            Check($"merge: {c.Name}", kept.SequenceEqual(c.KeptStarts.OrderBy(s => s)), string.Join(",", kept.Select(k => k.ToString("MM-dd HH:mm"))));
        }
    }

    // ---------------------------------------------------------------- B1, B2 on the merge and the open piece

    private static void Clamp(Chk Check)
    {
        var open = new SyncSession(At(-400), null, "Deep work", false);
        SyncDeviceCard Phone(int written) => GroupSessionCases.Card(SyncDeviceCard.KindPhone, "Pixel", GroupSessionCases.PhoneA, At(written));
        SyncFile storedAhead = new(SyncFile.CurrentFormatVersion, Phone(180), [open], [], null, []);
        SyncFile incoming = new(SyncFile.CurrentFormatVersion, Phone(181), [], [], null, [], At(1));

        // B2: a phone copy stamped 3 hours ahead that arrived 10 minutes ago closes its open piece when it arrived, not at the stamp and not at now.
        SyncSession? kept = SyncMerge.Merge(storedAhead, incoming, Now, At(-10)).Sessions.SingleOrDefault();
        Check("B2: a stored phone copy stamped ahead closes its open piece when it arrived", kept is not null && kept.End == At(-10), kept?.End?.ToString("O") ?? "gone");
        // Without the arrival time (unknown) it is held to now.
        SyncSession? unknown = SyncMerge.Merge(storedAhead, incoming, Now).Sessions.SingleOrDefault();
        Check("B2: with no arrival time the stored copy's open piece is held to now", unknown is not null && unknown.End == Now, unknown?.End?.ToString("O") ?? "gone");

        // B1: a stored paused phone copy closes where the pause began.
        SyncRunning paused = GroupSessionCases.Run(-400, null, awayMinutes: -40);
        SyncFile storedPaused = new(SyncFile.CurrentFormatVersion, Phone(-1), [open], [], null, [], Running: paused);
        SyncSession? pausedKept = SyncMerge.Merge(storedPaused, new SyncFile(SyncFile.CurrentFormatVersion, Phone(0), [], [], null, [], At(1)), Now, At(-1)).Sessions.SingleOrDefault();
        Check("B1: a stored paused phone copy closes its open piece where the pause began", pausedKept is not null && pausedKept.End == At(-40), pausedKept?.End?.ToString("O") ?? "gone");

        // A PC copy stamped ahead is held to its arrival too (owner: the same rule for every device).
        SyncFile pcStored = storedAhead with { Device = GroupSessionCases.Card(SyncDeviceCard.KindPc, "Work PC", GroupSessionCases.Pc1, At(180)) };
        SyncFile pcIncoming = incoming with { Device = GroupSessionCases.Card(SyncDeviceCard.KindPc, "Work PC", GroupSessionCases.Pc1, At(181)), CoversFrom = At(200) };
        SyncSession? pcKept = SyncMerge.Merge(pcStored, pcIncoming, Now, At(-10)).Sessions.SingleOrDefault();
        Check("B2: a PC copy stamped ahead closes its open piece when it arrived", pcKept is not null && pcKept.End == At(-10), pcKept?.End?.ToString("O") ?? "gone");
        SyncFile pcHonest = pcStored with { Device = GroupSessionCases.Card(SyncDeviceCard.KindPc, "Work PC", GroupSessionCases.Pc1, At(-30)) };
        SyncSession? pcHonestKept = SyncMerge.Merge(pcHonest, pcIncoming with { Device = pcIncoming.Device with { WrittenAt = At(-1) } }, Now, At(-29)).Sessions.SingleOrDefault();
        Check("B2: an honest PC copy closes at its file time as before", pcHonestKept is not null && pcHonestKept.End == At(-30), pcHonestKept?.End?.ToString("O") ?? "gone");
        // A PC that was stamped ahead can't make its later honest file "older" (the same HeardAt as for a phone).
        SyncFile pcLater = pcIncoming with { Device = pcIncoming.Device with { WrittenAt = At(-1) }, CoversFrom = At(1) };
        Check("B2: an honest PC file is taken after a PC file stamped ahead",
            !ReferenceEquals(SyncMerge.Merge(pcStored, pcLater, Now, At(-10)), pcStored) && ReferenceEquals(SyncMerge.Merge(pcStored, pcLater, Now), pcStored));

        // V1: a stamp within the tolerance ahead of the arrival (receiver 5 s behind) is believed: an older file is still refused.
        SyncFile storedSkew = new(SyncFile.CurrentFormatVersion, Phone(0) with { WrittenAt = Now.AddSeconds(5) }, [open with { End = Now }], [], null, []);
        SyncFile olderSkew = new(SyncFile.CurrentFormatVersion, Phone(0) with { WrittenAt = Now.AddSeconds(1) }, [], [], null, []);
        Check("V1: with the receiver 5 s behind, an older file is still refused (phone)", ReferenceEquals(SyncMerge.Merge(storedSkew, olderSkew, Now, Now), storedSkew));
        SyncFile storedSkewPc = storedSkew with { Device = storedSkew.Device with { Kind = SyncDeviceCard.KindPc } };
        SyncFile olderSkewPc = olderSkew with { Device = olderSkew.Device with { Kind = SyncDeviceCard.KindPc } };
        Check("V1: with the receiver 5 s behind, an older file is still refused (PC)", ReferenceEquals(SyncMerge.Merge(storedSkewPc, olderSkewPc, Now, Now), storedSkewPc));
        Check("V1: HeardAt believes a stamp 2 minutes ahead and not one 2 minutes and a second ahead",
            GroupSessions.HeardAt(Phone(2), At(0)) == At(2) && GroupSessions.HeardAt(Phone(2) with { WrittenAt = At(2).AddSeconds(1) }, At(0)) == At(0));

        // HeardAt and OpenPieceEnd.
        SyncFile Of(int written, SyncRunning? running, string kind = SyncDeviceCard.KindPhone) =>
            GroupSessionCases.FileOf(kind, "Pixel", GroupSessionCases.PhoneA, written, running);
        Check("B2: HeardAt holds a phone's stamp ahead to its arrival", GroupSessions.HeardAt(Of(180, null).Device, At(-10)) == At(-10));
        Check("B2: HeardAt leaves an earlier stamp alone", GroupSessions.HeardAt(Of(-5, null).Device, At(0)) == At(-5));
        Check("B2: HeardAt holds a PC's stamp ahead to its arrival too", GroupSessions.HeardAt(Of(180, null, SyncDeviceCard.KindPc).Device, At(-10)) == At(-10));
        Check("B2: HeardAt leaves an honest PC's stamp alone", GroupSessions.HeardAt(Of(-5, null, SyncDeviceCard.KindPc).Device, At(-1)) == At(-5));
        Check("B2: OpenPieceEnd of a phone stamped ahead is its arrival", GroupSessions.OpenPieceEnd(Of(180, GroupSessionCases.Run(-60, null)), At(-10), Now) == At(-10));
        Check("B2: OpenPieceEnd never passes now", GroupSessions.OpenPieceEnd(Of(10, GroupSessionCases.Run(-60, null)), At(10), Now) == Now);
        Check("B2: OpenPieceEnd of a PC stamped ahead is its arrival", GroupSessions.OpenPieceEnd(Of(180, GroupSessionCases.Run(-60, null), SyncDeviceCard.KindPc), At(-10), Now) == At(-10));
        Check("B2: OpenPieceEnd of an honest PC is its file time", GroupSessions.OpenPieceEnd(Of(-5, GroupSessionCases.Run(-60, null), SyncDeviceCard.KindPc), At(-1), Now) == At(-5));
        Check("B1: OpenPieceEnd ends a paused phone's piece where the pause began", GroupSessions.OpenPieceEnd(Of(-1, GroupSessionCases.Run(-60, null, awayMinutes: -40)), At(-1), Now) == At(-40));
        Check("B1: OpenPieceEnd ignores an away time after the file's", GroupSessions.OpenPieceEnd(Of(-1, GroupSessionCases.Run(-60, null, awayMinutes: 5)), At(-1), Now) == At(-1));
        Check("B1: OpenPieceEnd of a PC ends where its pause began too", GroupSessions.OpenPieceEnd(Of(-1, GroupSessionCases.Run(-60, null, awayMinutes: -40), SyncDeviceCard.KindPc), At(-1), Now) == At(-40));
    }

    // ---------------------------------------------------------------- fixtures written

}
