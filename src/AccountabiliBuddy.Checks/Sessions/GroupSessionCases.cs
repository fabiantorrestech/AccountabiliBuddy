using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.Checks.Sessions;

/// <summary>
/// PS1a parity fixtures, area "ps1" (ADR 85, phone-run focus sessions): the C# rules the phone's Kotlin twins (PS1b) are checked against.
/// live = GroupSessions (R2/R3 and the B4 clamp); pieces = SyncFileBuilder.Build over a session record (R-shape of the phone's sync file);
/// tasks = SessionTask JSON as the phone writes it; end-at-once = SessionChecklist.CanEndAtOnce (R9, B6); merge = SyncMerge.Merge (B5);
/// overlap (written by Ps1AppChecks, it needs App code) = counting overlapping devices once.
/// The hand-stated expectations sit in the case lists below and are checked by GroupSessionChecks; the files only write what the C# code gives.
/// Times are minutes from the fixed Now, 2026-11-16 3:00 PM at -05:00.
/// </summary>
internal static class GroupSessionCases
{
    public const string Area = "ps1";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static readonly DateTimeOffset Now = new(2026, 11, 16, 15, 0, 0, TimeSpan.FromHours(-5));

    public static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("Test-5", TimeSpan.FromHours(-5), "Test", "Test");

    public static readonly Guid Pc1 = Guid.Parse("11111111-0000-0000-0000-00000000000a");
    public static readonly Guid Pc2 = Guid.Parse("22222222-0000-0000-0000-00000000000b");
    public static readonly Guid PhoneA = Guid.Parse("33333333-0000-0000-0000-00000000000c");
    public static readonly Guid PhoneB = Guid.Parse("44444444-0000-0000-0000-00000000000d");
    public static readonly Guid Watch = Guid.Parse("55555555-0000-0000-0000-00000000000e");
    public static readonly Guid ProfileId = Guid.Parse("66666666-0000-0000-0000-00000000000f");

    public static DateTimeOffset At(int minutes) => Now.AddMinutes(minutes);

    public static string S<TValue>(TValue value) => JsonSerializer.Serialize(value, SyncJson.Options);

    public static JsonNode? N<TValue>(TValue value) => JsonNode.Parse(S(value));

    public static string Iso(DateTimeOffset time) => S(time).Trim('"');

    // ---------------------------------------------------------------- files

    public static SyncDeviceCard Card(string kind, string name, Guid id, DateTimeOffset writtenAt)
    {
        return new SyncDeviceCard(id, name, kind, "0.1.78", writtenAt, [SyncDeviceCard.MethodRelay], false, new Dictionary<Guid, DateTimeOffset>());
    }

    public static SyncFile FileOf(string kind, string name, Guid id, int writtenMinutes, SyncRunning? running)
    {
        return new SyncFile(SyncFile.CurrentFormatVersion, Card(kind, name, id, At(writtenMinutes)), [], [], null, [], Running: running);
    }

    /// <summary>A running session: minutes from Now for its start and end (null: no set end), the away start, the off start and the planning stage.</summary>
    public static SyncRunning Run(
        int startMinutes, int? endMinutes, int? awayMinutes = null, int? offMinutes = null, int? planningStartMinutes = null, int? planningEndMinutes = null,
        int? sessionStartMinutes = null)
    {
        return new SyncRunning(
            "Deep work", At(startMinutes), endMinutes is int end ? At(end) : null, false, awayMinutes is int away ? At(away) : null,
            PlanningStartedAt: planningStartMinutes is int ps ? At(ps) : null,
            PlanningEndsAt: planningEndMinutes is int pe ? At(pe) : null,
            OffSince: offMinutes is int off ? At(off) : null,
            SessionStartedAt: sessionStartMinutes is int session ? At(session) : null);
    }

    // ---------------------------------------------------------------- live

    /// <summary>One file with the minutes (from Now) its copy arrived at the receiver.</summary>
    public sealed record Arrival(SyncFile File, int ReceivedMinutes);

    /// <param name="Received">When each file arrived, minutes from Now (the receiver's trusted time; a phone's stamp is never believed past it).</param>
    /// <param name="IsLive">GroupSessions.IsLive for each file, in order.</param>
    /// <param name="LiveIndex">Index of the file LiveElsewhere returns; -1 for none.</param>
    /// <param name="StaleIndex">Index of the file StaleElsewhere returns; -1 for none.</param>
    /// <param name="EndsAtMinutes">LiveElsewhere's EndsAt as minutes from Now; null for none.</param>
    /// <param name="StaleHeardMinutes">StaleElsewhere's LastHeardAt (heard-at, not the raw stamp) as minutes from Now.</param>
    public sealed record LiveCase(
        string Name, Arrival[] Files, bool[] IsLive, int LiveIndex, int StaleIndex, int? EndsAtMinutes = null, bool Paused = false, bool NoSetEnd = false,
        int? StaleHeardMinutes = null);

    public static ReceivedSyncFile[] Received(IEnumerable<Arrival> arrivals) => arrivals.Select(a => new ReceivedSyncFile(a.File, At(a.ReceivedMinutes))).ToArray();

    public static IReadOnlyList<LiveCase> LiveCases()
    {
        var cases = new List<LiveCase>();
        // The file arrived when it was written (or now, when its stamp is ahead) unless a case says otherwise.
        Arrival Phone(int written, SyncRunning? running, Guid? id = null, string name = "Pixel", int? received = null) =>
            new(FileOf(SyncDeviceCard.KindPhone, name, id ?? PhoneA, written, running), received ?? Math.Min(written, 0));
        Arrival Pc(int written, SyncRunning? running, Guid? id = null, string name = "Work PC", int? received = null) =>
            new(FileOf(SyncDeviceCard.KindPc, name, id ?? Pc1, written, running), received ?? Math.Min(written, 0));

        cases.Add(new("a phone with a fresh file and a set end ahead is live", [Phone(-1, Run(-20, 30))], [true], 0, -1, 30));
        cases.Add(new("a phone file exactly 15 minutes old is live", [Phone(-15, Run(-20, 30))], [true], 0, -1, 30));
        cases.Add(new("a phone file 16 minutes old is not live, and is reported as last heard (R3)", [Phone(-16, Run(-20, 30))], [false], -1, 0, StaleHeardMinutes: -16));
        cases.Add(new("a phone that says it is off (offSince) is not live and not stale", [Phone(-1, Run(-20, 30, offMinutes: -2))], [false], -1, -1));
        cases.Add(new("a stale phone with offSince is not reported", [Phone(-20, Run(-20, 30, offMinutes: -18))], [false], -1, -1));
        cases.Add(new("a set end that is exactly now has ended", [Phone(-1, Run(-60, 0))], [false], -1, -1));
        cases.Add(new("a set end passed 5 minutes ago has ended, whatever the file's age", [Phone(-1, Run(-60, -5))], [false], -1, -1));
        cases.Add(new("away (paused) with the set end passed and a fresh file is live; the end moves on by the time away", [Phone(-1, Run(-60, -5, awayMinutes: -10))], [true], 0, -1, 5, Paused: true));
        cases.Add(new("away with a stale file is not live, and is reported as last heard", [Phone(-20, Run(-60, -5, awayMinutes: -30))], [false], -1, 0, StaleHeardMinutes: -20));
        cases.Add(new("a session with no set end and a fresh file is live", [Phone(-3, Run(-60, null))], [true], 0, -1, null, NoSetEnd: true));
        cases.Add(new("a session with no set end and a 16 minute old file is not live, and is reported", [Phone(-16, Run(-60, null))], [false], -1, 0, StaleHeardMinutes: -16));
        cases.Add(new("a stale phone whose set end has passed is simply over (not reported)", [Phone(-20, Run(-60, -5))], [false], -1, -1));
        cases.Add(new("a phone file with no running session is never live", [Phone(-1, null)], [false], -1, -1));
        cases.Add(new("no files at all", [], [], -1, -1));
        cases.Add(new("a watch file is never live", [new(FileOf(SyncDeviceCard.KindWatch, "Watch", Watch, -1, Run(-20, 30)), -1)], [false], -1, -1));

        // The PC rule is today's rule, unchanged (the arrival time is not used).
        cases.Add(new("PC: fresh file with a set end ahead is live", [Pc(-1, Run(-20, 30))], [true], 0, -1, 30));
        cases.Add(new("PC: a 16 minute old file is not live and is never reported as stale", [Pc(-16, Run(-20, 30))], [false], -1, -1));
        cases.Add(new("PC: no set end and a 20 minute old file is not live (the 15 minute rule comes first)", [Pc(-20, Run(-60, null))], [false], -1, -1));
        cases.Add(new("PC: no set end and a 14 minute old file is live", [Pc(-14, Run(-60, null))], [true], 0, -1, null, NoSetEnd: true));
        cases.Add(new("PC: offSince is not live", [Pc(-1, Run(-20, 30, offMinutes: -2))], [false], -1, -1));
        cases.Add(new("PC: planning stage still believed (planning end + focus length + 10 minutes)", [Pc(-1, Run(5, 35, planningStartMinutes: -20, planningEndMinutes: 5))], [true], 0, -1, 35));
        cases.Add(new("PC: planning stage long past is not believed", [Pc(-1, Run(-60, -30, planningStartMinutes: -90, planningEndMinutes: -60))], [false], -1, -1));
        cases.Add(new("PC: away with the phase end passed is not live (the PC rule has no away exception)", [Pc(-1, Run(-60, -5, awayMinutes: -10))], [false], -1, -1));
        cases.Add(new("PC: a file written 10 minutes ahead is read exactly as before (live)", [Pc(10, Run(-20, 30), received: 0)], [true], 0, -1, 30));
        cases.Add(new("PC: a file that arrived a little after it was written is judged by its stamp (an honest delay changes nothing)", [Pc(-5, Run(-20, 30), received: -1)], [true], 0, -1, 30));
        cases.Add(new("PC: a stamp 10 minutes ahead whose file arrived 20 minutes ago is judged by its arrival: not live (owner: PC stamps are held to arrival too)",
            [Pc(10, Run(-60, 30), received: -20)], [false], -1, -1));
        cases.Add(new("PC: a stamp 10 minutes ahead that arrived just now is live (the PC rule has no ahead tolerance)", [Pc(10, Run(-60, 30), received: 0)], [true], 0, -1, 30));

        // Several devices: the one heard from last wins the text.
        cases.Add(new("two live devices: the newest-heard file wins the text", [Pc(-5, Run(-20, 30)), Phone(-2, Run(-10, 40))], [true, true], 1, -1, 40));
        cases.Add(new("two live devices heard at the same time: the lower device id wins",
            [Phone(-2, Run(-10, 40), PhoneB, "Tablet"), Phone(-2, Run(-10, 25), PhoneA, "Pixel")], [true, true], 1, -1, 25));
        cases.Add(new("a live phone and a stale phone: the live one is the text, the stale one is still reported",
            [Phone(-20, Run(-60, 30), PhoneB, "Tablet"), Phone(-1, Run(-10, 40), PhoneA, "Pixel")], [false, true], 1, 0, 40, StaleHeardMinutes: -20));
        cases.Add(new("two stale phones: the newest-heard is reported",
            [Phone(-30, Run(-60, 30), PhoneB, "Tablet"), Phone(-20, Run(-60, 30), PhoneA, "Pixel")], [false, false], -1, 1, StaleHeardMinutes: -20));
        cases.Add(new("a stamp 1 minute ahead (arrived 3 minutes ago) is heard 3 minutes ago: the other phone, heard 2 minutes ago, wins the text",
            [Phone(1, Run(-10, 40), PhoneA, "Pixel", received: -3), Phone(-2, Run(-10, 25), PhoneB, "Tablet")], [true, true], 1, -1, 25));

        // B2: a phone's clock ahead of ours. Its stamp is never believed past the time its file arrived.
        cases.Add(new("B2: a stamp 1 minute ahead is within the tolerance: live", [Phone(1, Run(-10, 20), received: 0)], [true], 0, -1, 20));
        cases.Add(new("B2: a stamp exactly 2 minutes ahead is still live", [Phone(2, Run(-10, 20), received: 0)], [true], 0, -1, 20));
        cases.Add(new("B2: a stamp 3 minutes ahead is not live", [Phone(3, Run(-10, 20), received: 0)], [false], -1, -1));
        cases.Add(new("B2: a file stamped 3 hours ahead that just arrived is not live and not stale", [Phone(180, Run(-60, null), received: 0)], [false], -1, -1));
        cases.Add(new("B2: a file stamped 3 hours ahead with its set end passed is not live", [Phone(180, Run(-60, -5), received: 0)], [false], -1, -1));
        cases.Add(new("B2: a dead phone stamped 3 hours ahead, last arrived 20 minutes ago: not live, reported as last heard 20 minutes ago",
            [Phone(180, Run(-60, null), received: -20)], [false], -1, 0, StaleHeardMinutes: -20));
        cases.Add(new("B2: a dead phone stamped ahead, last arrived 5 hours ago: over (older than the 4 hour bound), not reported",
            [Phone(180, Run(-400, null), received: -300)], [false], -1, -1));
        cases.Add(new("B2: a file written 20 minutes ago but delivered late (now): heard 20 minutes ago, not live, reported",
            [Phone(-20, Run(-60, null), received: -1)], [false], -1, 0, StaleHeardMinutes: -20));
        cases.Add(new("B2: a file stamped 1 minute ago that arrived 20 minutes ago (impossible, but) is heard 20 minutes ago",
            [Phone(-1, Run(-60, null), received: -20)], [false], -1, 0, StaleHeardMinutes: -20));
        cases.Add(new("R3 bound: heard exactly 4 hours ago is still reported", [Phone(-240, Run(-300, null))], [false], -1, 0, StaleHeardMinutes: -240));
        cases.Add(new("R3 bound: heard 4 hours and a minute ago is not reported", [Phone(-241, Run(-300, null))], [false], -1, -1));

        // PS1a follow-up: running.sessionStartedAt is only a time for readers that key a record by the session; the live rule ignores it.
        cases.Add(new("sessionStartedAt present: a phone running is judged exactly as without it", [Phone(-1, Run(-20, 30, sessionStartMinutes: -45))], [true], 0, -1, 30));
        cases.Add(new("sessionStartedAt present: a stale phone is still stale", [Phone(-20, Run(-20, 30, sessionStartMinutes: -45))], [false], -1, 0, StaleHeardMinutes: -20));
        cases.Add(new("sessionStartedAt present: a PC running is judged exactly as without it", [Pc(-1, Run(-20, 30, sessionStartMinutes: -45))], [true], 0, -1, 30));

        // N6: a phone file in an old or odd shape.
        cases.Add(new("a phone running with a planning stage in it (not a phone thing) is judged by the phone rule", [Phone(-1, Run(-20, 30, planningStartMinutes: -30, planningEndMinutes: 5))], [true], 0, -1, 30));
        cases.Add(new("away since a time ahead of now: live and paused, the end moves on by nothing", [Phone(-1, Run(-60, -5, awayMinutes: 10))], [true], 0, -1, -5, Paused: true));
        return cases;
    }

    private static JsonObject LiveExpected(IReadOnlyList<Arrival> files)
    {
        ReceivedSyncFile[] received = Received(files);
        GroupSessionLive? live = GroupSessions.LiveElsewhere(received, Now);
        GroupSessionStale? stale = GroupSessions.StaleElsewhere(received, Now);
        var isLive = new JsonArray();
        foreach (ReceivedSyncFile file in received)
        {
            isLive.Add(GroupSessions.IsLive(file.File, file.ReceivedAt, Now));
        }

        return new JsonObject
        {
            ["isLive"] = isLive,
            ["live"] = live is null ? null : N(live),
            ["stale"] = stale is null ? null : N(stale),
        };
    }

    // ---------------------------------------------------------------- pieces

    /// <summary>One session record as the phone keeps it: kinds are "StepAway", "Paused", "Lunch" or "DeviceOff"; a null <c>To</c> is a stretch still going.</summary>
    public sealed record PieceRecord(DateTimeOffset Start, DateTimeOffset? End, (DateTimeOffset From, DateTimeOffset? To, string Kind)[] Away, SessionTask[]? Tasks);

    public sealed record PieceCase(string Name, PieceRecord[] Records, bool Running, DateTimeOffset? OldestSessionStart);

    public static SessionTask TaskOf(int n, bool done, string[]? labels = null, string? category = null, SessionSubtask[]? steps = null)
    {
        Guid id = Guid.Parse($"aaaaaaaa-0000-0000-0000-{n:D12}");
        return new SessionTask(
            id, $"Task {n}", done ? At(-100) : null, steps ?? [], category is null ? null : Guid.Parse($"bbbbbbbb-0000-0000-0000-{n:D12}"), category,
            category is null ? null : "#2563EB", Labels: labels);
    }

    public static SessionSubtask Step(int n, bool done) => new(Guid.Parse($"cccccccc-0000-0000-0000-{n:D12}"), $"Step {n}", done ? At(-100) : null);

    // The phone's away kinds as the PC records them: stepping away is a Break (cut out of focus), Pause timer and lunch are Paused.
    public static readonly IReadOnlyDictionary<string, AwayKind> KindMap = new Dictionary<string, AwayKind>
    {
        ["StepAway"] = AwayKind.Break,
        ["Paused"] = AwayKind.Paused,
        ["Lunch"] = AwayKind.Paused,
        ["DeviceOff"] = AwayKind.DeviceOff,
    };

    public static IReadOnlyList<PieceCase> PieceCases()
    {
        var tasks = new[] { TaskOf(1, true, ["urgent"]), TaskOf(2, false, null, "Work", [Step(1, true), Step(2, false)]) };
        PieceRecord Rec(int start, int? end, (int From, int? To, string Kind)[]? away = null, SessionTask[]? withTasks = null)
        {
            return new PieceRecord(At(start), end is int e ? At(e) : null,
                (away ?? []).Select(a => (At(a.From), a.To is int to ? At(to) : (DateTimeOffset?)null, a.Kind)).ToArray(), withTasks);
        }

        return
        [
            new("ended, no away: one piece with the checklist", [Rec(-120, -60, null, tasks)], false, null),
            new("ended, with step away, paused and lunch stretches: every stretch is cut, the checklist is on the first piece only",
                [Rec(-180, -60, [(-150, -140, "StepAway"), (-120, -110, "Paused"), (-100, -70, "Lunch")], tasks)], false, null),
            new("ended, with a device-off gap: the next piece carries offMinutesBefore",
                [Rec(-180, -60, [(-150, -120, "DeviceOff")], tasks)], false, null),
            new("ended while away: no trailing piece", [Rec(-180, -60, [(-70, -60, "StepAway")], tasks)], false, null),
            new("ended, a stretch right at the start: the first piece starts after it", [Rec(-180, -60, [(-180, -170, "StepAway")], tasks)], false, null),
            new("running with a finished step away and a pause still going: both are cut, the piece before the pause ends where it began, an empty open piece follows",
                [Rec(-120, null, [(-100, -90, "StepAway"), (-20, null, "Paused")], tasks)], true, null),
            new("running with a device-off gap: first piece closed at the gap, last piece open with offMinutesBefore",
                [Rec(-120, null, [(-90, -60, "DeviceOff")], tasks)], true, null),
            new("running with a device-off gap and a finished step away: both are cut",
                [Rec(-120, null, [(-110, -100, "StepAway"), (-90, -60, "DeviceOff")], tasks)], true, null),
            new("running, no away, no checklist: one open piece without a tasks key", [Rec(-30, null)], true, null),
            new("a session ended and one running: both go, the running one open",
                [Rec(-30, null, null, [TaskOf(3, false)]), Rec(-200, -100, null, tasks)], true, null),
            new("two sessions, the older than 14 days left out; the phone keeps an older record, so the file speaks from the midnight before now minus 14 days",
                [Rec(-120, -60, null, tasks), Rec(-14 * 24 * 60 + 60, -14 * 24 * 60 + 120), Rec(-20 * 24 * 60, -20 * 24 * 60 + 60)], false, At(-20 * 24 * 60)),
            new("the phone keeps nothing older than 14 days: the file speaks for all a receiver keeps (now minus 90 days)",
                [Rec(-120, -60, null, tasks)], false, At(-5 * 24 * 60)),
            new("no record at all: no sessions, now minus 90 days", [], false, null),
            new("a session with labels on a task", [Rec(-120, -60, null, [TaskOf(4, false, ["Deep", "email"])])], false, null),
            // PS1a fix round, B1: a running record leaves out its finished away stretches.
            new("running with a finished step away, lunch and pause, and a pause going now: every stretch is cut, the last closed piece ends where the pause began",
                [Rec(-120, null, [(-110, -100, "StepAway"), (-90, -70, "Lunch"), (-60, -50, "Paused"), (-20, null, "Paused")], tasks)], true, null),
            new("running and paused now only: the piece before ends where the pause began, then an empty open piece",
                [Rec(-120, null, [(-30, null, "Paused")], tasks)], true, null),
            new("running, a pause that has just ended (right now): cut, then an empty open piece",
                [Rec(-120, null, [(-30, 0, "Paused")], tasks)], true, null),
            new("running, lunch finished: cut", [Rec(-120, null, [(-60, -30, "Lunch")], tasks)], true, null),
            new("running, a step away finished: cut", [Rec(-120, null, [(-60, -50, "StepAway")], tasks)], true, null),
            new("running, a step away going now (it has no awaySince): cut at its start", [Rec(-120, null, [(-10, null, "StepAway")], tasks)], true, null),
            new("running, lunch going now: cut at its start", [Rec(-120, null, [(-60, null, "Lunch")], tasks)], true, null),
            // S1: the minutes of a device-off gap round half up (59 s none, 1:00 one, 30:30 31, 31:30 32).
            new("S1: device-off gaps of 0:59, 1:00, 30:30 and 31:30: offMinutesBefore none, 1, 31, 32",
                [new PieceRecord(At(-300), At(-300).AddSeconds(5339),
                    [(At(-300).AddSeconds(300), At(-300).AddSeconds(359), "DeviceOff"), (At(-300).AddSeconds(659), At(-300).AddSeconds(719), "DeviceOff"),
                     (At(-300).AddSeconds(1019), At(-300).AddSeconds(2849), "DeviceOff"), (At(-300).AddSeconds(3149), At(-300).AddSeconds(5039), "DeviceOff")], tasks)],
                false, null),
            // S4 / ADR 72: a task kept local to a device goes as a stub (no text) in the pieces.
            new("S4: a local-only task is a stub in the session piece (the PC's sync-file rule)",
                [Rec(-120, -60, null, [TaskOf(5, false) with { LocalTo = Pc1 }, TaskOf(6, true)])], false, null),
            // N5: the 14-day edge. Midnight before now minus 14 days is Now minus 21060 minutes.
            new("N5: a session ending exactly at the edge is left out, one straddling it by a minute is kept whole",
                [Rec(-21000, -20940), Rec(-21070, -21059), Rec(-21300, -21060)], false, At(-21300)),
        ];
    }

    public static List<SessionRecord> RecordsOf(PieceCase c)
    {
        return c.Records
            .Select(r => new SessionRecord(
                r.Start, SessionMode.Manual, ProfileId, r.End, null, null, default,
                r.Away.Length == 0 ? null : r.Away.Select(a => new AwayStretch(a.From, a.To ?? DateTimeOffset.MaxValue, KindMap[a.Kind])).ToList()))
            .ToList();
    }

    public static SyncFile BuildPieces(PieceCase c)
    {
        List<SessionRecord> records = RecordsOf(c);
        var tasksByStart = c.Records.Where(r => r.Tasks is not null).ToDictionary(r => r.Start, r => (IReadOnlyList<SessionTask>)r.Tasks!.Select(t => t.ForSyncFile()).ToList());
        return SyncFileBuilder.Build(
            Card(SyncDeviceCard.KindPhone, "Pixel", PhoneA, Now), records, [], _ => false, id => id == ProfileId ? "Deep work" : null,
            c.Running, null, [], Now, Zone, c.OldestSessionStart, start => tasksByStart.TryGetValue(start, out IReadOnlyList<SessionTask>? t) ? t : null);
    }

    // ---------------------------------------------------------------- tasks

    /// <summary>A phone-written session task list, as JSON text; Readable false: the C# reader refuses the file.</summary>
    public sealed record TaskCase(string Name, string Json, bool Readable);

    public static IReadOnlyList<TaskCase> TaskCases()
    {
        const string id1 = "aaaaaaaa-0000-0000-0000-000000000001";
        const string id2 = "aaaaaaaa-0000-0000-0000-000000000002";
        return
        [
            new("a task with labels is read and written again with the labels",
                $$"""[{"id":"{{id1}}","title":"Write report","doneAt":null,"subtasks":[],"labels":["deep","Email"]}]""", true),
            new("a task without labels has no labels key",
                $$"""[{"id":"{{id1}}","title":"Write report","doneAt":null,"subtasks":[]}]""", true),
            new("a done task with steps, a category and labels, in the writer's key order",
                $$"""[{"id":"{{id1}}","title":"Plan","doneAt":"2026-11-16T14:30:00-05:00","subtasks":[{"id":"cccccccc-0000-0000-0000-000000000001","title":"Outline","doneAt":"2026-11-16T14:20:00-05:00"},{"id":"cccccccc-0000-0000-0000-000000000002","title":"Draft","doneAt":"2026-11-16T14:30:00-05:00"}],"categoryId":"bbbbbbbb-0000-0000-0000-000000000001","category":"Work","categoryColor":"#2563EB","labels":["deep"]}]""", true),
            new("an upper-case id is written back in lower case",
                $$"""[{"id":"AAAAAAAA-0000-0000-0000-000000000002","title":"Upper","doneAt":null,"subtasks":[]}]""", true),
            new("two tasks keep their order",
                $$"""[{"id":"{{id2}}","title":"Second made first","doneAt":null,"subtasks":[]},{"id":"{{id1}}","title":"First made second","doneAt":null,"subtasks":[],"labels":["x"]}]""", true),
            new("a task kept local to a device is a stub (no text, localTo)",
                $$"""[{"id":"{{id1}}","title":"","doneAt":null,"subtasks":[],"localTo":"11111111-0000-0000-0000-00000000000a"}]""", true),
            new("B11: an id that is not a GUID makes the PC refuse the whole file",
                """[{"id":"task-1","title":"Not a guid","doneAt":null,"subtasks":[]}]""", false),
        ];
    }

    /// <summary>The text without the computed "isDone" key C# writes on every task and step (the phone's writer leaves it out; readers ignore it).</summary>
    public static string WithoutIsDone(string text) => System.Text.RegularExpressions.Regex.Replace(text, ",\"isDone\":(true|false)", "");

    /// <summary>Reads the task list inside a sync session as the PC does, the way a whole file is read.</summary>
    public static bool TryReadTasks(string json, out IReadOnlyList<SessionTask>? tasks)
    {
        try
        {
            string session = $$"""{"start":"2026-11-16T14:00:00-05:00","end":"2026-11-16T14:30:00-05:00","profile":"Deep work","added":false,"tasks":{{json}}}""";
            tasks = JsonSerializer.Deserialize<SyncSession>(session, SyncJson.Options)!.Tasks;
            return true;
        }
        catch (JsonException)
        {
            tasks = null;
            return false;
        }
    }

    // ---------------------------------------------------------------- end-at-once

    /// <param name="Hand">What the rule says, stated by hand: CanEndAtOnce.</param>
    public sealed record EndCase(string Name, SessionChecklist Checklist, int NowMinutes, bool Hand);

    public static IReadOnlyList<EndCase> EndCases()
    {
        DateTimeOffset start = At(-30);
        SessionTask Done(int n) => TaskOf(n, true) with { DoneAt = At(-20) };
        SessionTask Open(int n) => TaskOf(n, false);
        SessionChecklist Made(params SessionTask[] t) => new(start, true, t);

        var cases = new List<EndCase>
        {
            new("every task ticked, started with tasks, 30 minutes in", Made(Done(1), Done(2)), 0, true),
            new("no tasks", new SessionChecklist(start, false, []), 0, false),
            new("a task still open", Made(Done(1), Open(2)), 0, false),
            new("a task with a step still open is itself open", Made(Done(1), TaskOf(2, false, null, null, [Step(1, true), Step(2, false)])), 0, false),
            new("tasks added during the session only (made before start is false)", new SessionChecklist(start, false, [Done(1)]), 0, false),
            new("no session start (a draft)", new SessionChecklist(null, true, [Done(1)]), 0, false),
            new("B6: one open task was dropped (removed or parked)", Made(Done(1)) with { DroppedOpen = 1 }, 0, false),
            new("a task ticked whose steps are not all ticked: the rule looks at the task's tick only", Made(Done(1) with { Subtasks = [Step(1, true), Step(2, false)] }), 0, true),
        };

        // The real checklist operations: dropping an open task counts, dropping a done one doesn't, parking counts.
        SessionChecklist started = new SessionChecklist(null, false, [Open(1), Open(2)]).Started(start);
        cases.Add(new("real ops: both ticked", started.Toggle(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), At(-25)).Toggle(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002"), At(-24)), 0, true));
        cases.Add(new("real ops: the open task removed, the other ticked (dropped 1)",
            started.Remove(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002")).Toggle(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), At(-25)), 0, false));
        cases.Add(new("real ops: the open task parked, the other ticked (dropped 1)",
            started.Parked(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002")).Toggle(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), At(-25)), 0, false));
        cases.Add(new("real ops: a ticked task removed, the other ticked (dropped 0)",
            started.Toggle(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002"), At(-24)).Remove(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002"))
                .Toggle(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), At(-25)), 0, true));
        cases.Add(new("real ops: ticked, unticked and ticked again", started.Toggle(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), At(-25))
            .Toggle(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), At(-24)).Toggle(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), At(-23))
            .Toggle(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002"), At(-22)), 0, true));
        return cases;
    }

    /// <summary>The cases with their fixed "10 minutes in" boundary, written separately so the two boundary cases are exact.</summary>
    public static IReadOnlyList<(string Name, SessionChecklist Checklist, DateTimeOffset Now, bool Hand)> EndBoundaryCases()
    {
        DateTimeOffset start = At(-30);
        SessionTask done = TaskOf(1, true) with { DoneAt = At(-25) };
        var list = new SessionChecklist(start, true, [done]);
        return
        [
            ("exactly 10 minutes in", list, start.AddMinutes(10), true),
            ("9 minutes 59 seconds in", list, start.AddMinutes(10).AddSeconds(-1), false),
            ("10 minutes 1 second in", list, start.AddMinutes(10).AddSeconds(1), true),
        ];
    }

    // ---------------------------------------------------------------- checklist ops (B6, S3)

    /// <summary>One step of a sequence on a checklist: tick or untick (a toggle), remove, park, or undo (the last removed or parked task comes back at its place).</summary>
    public sealed record ChecklistOp(string Op, int Task = 0, int AtMinutes = 0);

    /// <param name="Dropped">droppedOpen after the start and after each op, hand-stated.</param>
    public sealed record OpsCase(string Name, int[] TaskNumbers, ChecklistOp[] Ops, int[] Dropped, bool[] CanEnd);

    public static Guid TaskId(int n) => Guid.Parse($"aaaaaaaa-0000-0000-0000-{n:D12}");

    public static IReadOnlyList<OpsCase> OpsCases()
    {
        return
        [
            new("tick both: all done",
                [1, 2], [new("tick", 1, -25), new("tick", 2, -24)], [0, 0, 0], [false, false, true]),
            new("remove an open task, tick the other: dropped 1, never done",
                [1, 2], [new("remove", 2), new("tick", 1, -25)], [0, 1, 1], [false, false, false]),
            new("park an open task, tick the other: dropped 1",
                [1, 2], [new("park", 2), new("tick", 1, -25)], [0, 1, 1], [false, false, false]),
            new("tick, then remove the ticked task: dropped 0, the rest decides",
                [1, 2], [new("tick", 2, -24), new("remove", 2), new("tick", 1, -25)], [0, 0, 0, 0], [false, false, false, true]),
            new("remove an open task then undo: dropped back to 0 and it is open again",
                [1, 2], [new("tick", 1, -25), new("remove", 2), new("undo")], [0, 0, 1, 0], [false, false, false, false]),
            new("park then undo then tick both: done again",
                [1, 2], [new("park", 2), new("undo"), new("tick", 1, -25), new("tick", 2, -24)], [0, 1, 0, 0, 0], [false, false, false, false, true]),
            new("tick, untick, remove (open again): counts",
                [1, 2], [new("tick", 1, -25), new("tick", 1, -24), new("remove", 1), new("tick", 2, -23)], [0, 0, 0, 1, 1], [false, false, false, false, false]),
            new("remove two open tasks: dropped 2; one undo leaves 1",
                [1, 2, 3], [new("remove", 2), new("remove", 3), new("undo")], [0, 1, 2, 1], [false, false, false, false]),
        ];
    }

    public static SessionChecklist ApplyOpsFor(OpsCase c, Action<int, SessionChecklist> after) => ApplyOps(c, after);

    private static SessionChecklist ApplyOps(OpsCase c, Action<int, SessionChecklist> after)
    {
        DateTimeOffset start = At(-30);
        SessionChecklist list = new SessionChecklist(null, false, c.TaskNumbers.Select(n => new SessionTask(TaskId(n), $"Task {n}", null, [])).ToList()).Started(start);
        after(-1, list);
        var removed = new Stack<(SessionTask Task, int Index)>();
        for (int i = 0; i < c.Ops.Length; i++)
        {
            ChecklistOp op = c.Ops[i];
            switch (op.Op)
            {
                case "tick":
                    list = list.Toggle(TaskId(op.Task), At(op.AtMinutes));
                    break;
                case "remove":
                case "park":
                    {
                        int index = list.Tasks.ToList().FindIndex(task => task.Id == TaskId(op.Task));
                        SessionTask task = list.Tasks[index];
                        removed.Push((task, index));
                        list = op.Op == "remove" ? list.Remove(task.Id) : list.Parked(task.Id);
                        break;
                    }

                case "undo":
                    {
                        // As the PC's Undo does: the task is put back at its place, and an open one is no longer "taken off open".
                        (SessionTask task, int index) = removed.Pop();
                        list = list.Insert(task, index);
                        if (!task.IsDone)
                        {
                            list = list.WithOneLessDropped();
                        }

                        break;
                    }
            }

            after(i, list);
        }

        return list;
    }

    // ---------------------------------------------------------------- merge (B5)

    /// <param name="KeptStarts">What the receiver keeps of the sender's sessions, by start, hand-stated.</param>
    public sealed record MergeCase(string Name, DateTimeOffset[] StoredStarts, DateTimeOffset IncomingWrittenAt, DateTimeOffset? IncomingCoversFrom, DateTimeOffset[] IncomingStarts, DateTimeOffset[] KeptStarts,
        DateTimeOffset? StoredWrittenAt = null, DateTimeOffset? StoredReceivedAt = null);

    public static IReadOnlyList<MergeCase> MergeCases()
    {
        DateTimeOffset oldOne = At(-40 * 24 * 60);
        DateTimeOffset lastWeek = At(-7 * 24 * 60);
        DateTimeOffset yesterday = At(-24 * 60);
        DateTimeOffset today = At(-120);
        // The midnight before now minus 14 days (what a phone that keeps an older record writes).
        DateTimeOffset midnight = new(2026, 11, 2, 0, 0, 0, TimeSpan.FromHours(-5));
        return
        [
            new("a healthy file: it speaks from its midnight, the receiver keeps only what ended before it and takes the file's sessions",
                [oldOne, lastWeek], At(-1), midnight, [lastWeek, yesterday, today], [oldOne, lastWeek, yesterday, today]),
            new("B5: an unreadable log writes no sessions and coversFrom = writtenAt: the receiver keeps every session it holds",
                [oldOne, lastWeek, yesterday], At(-1), At(-1), [], [oldOne, lastWeek, yesterday]),
            new("the hazard B5 rules out: no sessions with coversFrom = now minus 90 days erases everything the receiver holds",
                [oldOne, lastWeek, yesterday], At(-1), At(-90 * 24 * 60), [], []),
            new("the phone keeps nothing older than 14 days: now minus 90 days, the file's sessions replace what the receiver holds in that time",
                [oldOne, lastWeek], At(-1), At(-90 * 24 * 60), [yesterday, today], [yesterday, today]),
            new("S2: no sessions with coversFrom null speaks from writtenAt minus 14 days: the last 14 days are erased (a phone must write coversFrom = writtenAt)",
                [oldOne, lastWeek, yesterday], At(-1), null, [], [oldOne]),
            new("B2: a later honest file is taken after a skewed one (the stored stamp was 3 hours ahead, it arrived 10 minutes ago)",
                [lastWeek, yesterday], At(-1), midnight, [lastWeek, yesterday, today], [lastWeek, yesterday, today], At(180), At(-10)),
            new("V1: an honest older file is refused when the receiver's clock is 5 seconds behind the sender's (the stored stamp is 5 s ahead of its arrival)",
                [lastWeek, yesterday], Now.AddSeconds(1), midnight, [lastWeek, yesterday, today], [lastWeek, yesterday], Now.AddSeconds(5), Now),
            new("B2: an honest file older than when the stored one arrived is still refused as older",
                [lastWeek, yesterday], At(-30), midnight, [lastWeek, yesterday, today], [lastWeek, yesterday], At(180), At(-10)),
        ];
    }

    public static SyncFile MergeSender(DateTimeOffset writtenAt, DateTimeOffset? coversFrom, IEnumerable<DateTimeOffset> starts, int storedOrIncoming = 0)
    {
        SyncSession[] sessions = starts.OrderBy(s => s).Select(s => new SyncSession(s, s.AddMinutes(30), "Deep work", false)).ToArray();
        _ = storedOrIncoming;
        return new SyncFile(SyncFile.CurrentFormatVersion, Card(SyncDeviceCard.KindPhone, "Pixel", PhoneA, writtenAt), sessions, [], null, [], coversFrom);
    }

    // ---------------------------------------------------------------- writing

    public static CultureInfo Invariant => CultureInfo.InvariantCulture;
}
