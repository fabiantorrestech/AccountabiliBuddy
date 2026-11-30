using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.AppChecks.Shared;

/// <summary>
/// The builders the App checks of phone-run focus sessions (ADR 85) share: a fixed Now (2026-11-16 3:00 PM at -05:00), fixed device ids, and
/// sync files with a running session (times are minutes from Now). From the recovered PS1a fixtures; the parity cases and the writer of the
/// real fixture files are P0.3's, so <see cref="Write"/> here only writes into this run's throwaway data folder (the overlap check reads it back).
/// </summary>
internal static class PhoneSessionFixtures
{
    public const string Area = "ps1";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>A throwaway folder inside this run's temp data folder (never the repo's fixtures).</summary>
    public static string Root => Path.Combine(DataDirGuard.Directory, "fixtures");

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

    public static void Write(string name, string source, JsonArray cases)
    {
        string folder = Path.Combine(Root, Area);
        Directory.CreateDirectory(folder);
        var file = new JsonObject { ["area"] = Area, ["name"] = name, ["source"] = source, ["cases"] = cases };
        File.WriteAllText(Path.Combine(folder, name + ".json"), file.ToJsonString(Indented));
    }
}
