using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.Checks.Sessions;

/// <summary>LU1-fix (Core): the "listen fast" rule for lunch and the future-stamp clamp, from the parity tables (LunchCases, also read by the Kotlin checks).</summary>
internal static class LunchChecks
{
    public static void Run(Action<string, bool, string> check)
    {
        foreach (LunchCases.Listen c in LunchCases.Listening)
        {
            check($"lu1: {c.Name}", LunchCases.Listens(c) == c.Expected, $"expected {c.Expected}");
        }

        foreach (LunchCases.Clamp c in LunchCases.Clamps)
        {
            check($"lu1/clamp: {c.Name}", LunchCases.ClampedEdited(c) == c.ExpectedEdited, $"expected {c.ExpectedEdited}, got {LunchCases.ClampedEdited(c)}");
        }

        check("lu1: the lead is one hour", LunchListening.Lead == TimeSpan.FromHours(1), "");
        check("lu1: the longest lunch is 120 minutes", LunchListening.MaxLength == TimeSpan.FromMinutes(120), "");

        var now = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        var stamped = new SyncLunch(now, now.AddMinutes(60), now.AddHours(5));
        var newerReal = new SyncLunch(now, now.AddMinutes(65), now.AddSeconds(30));
        check("lu1: a clamped stamp loses to a later real edit", LunchListening.ClampFuture(stamped, now).LastEdit < newerReal.LastEdit, "");
    }
}
