using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using static AccountabiliBuddy.Checks.Goals.GoalSyncCases;

namespace AccountabiliBuddy.Checks.Goals;

/// <summary>
/// GS2 review fix (SHOULD 2): how the PC writes a "+" in a time. A known DateTimeOffset field is written straight ("+05:30"); every other
/// string, unknown fields and newer items included, goes through the encoder and has its "+" written as +. Cases: goal parts on two
/// devices with the SAME edit time (the tie-break reads the unknown fields' / the item's text) and "+" / "-" offsets in unknown fields.
/// Each case carries the PC's wire text of the merge (<c>expectedWire</c>): the phone must write the same bytes. Area "gs1a", name "wire-plus".
/// </summary>
internal static class GoalWirePlusChecks
{
    static readonly TimeSpan Plus = TimeSpan.FromHours(5.5);

    public sealed record Case(string Name, string First, string Second, Func<string, bool> Holds);

    static GoalUnknownFields Extra(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        var fields = new GoalUnknownFields();
        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            fields[property.Name] = property.Value.Clone();
        }

        return fields;
    }

    static string Escaped(string text) => text.Replace("+", "\\u002B", StringComparison.Ordinal);

    public static IReadOnlyList<Case> Cases()
    {
        var cases = new List<Case>();
        DateTimeOffset at = GoalSyncCases.T(600).ToOffset(Plus);
        string plusSeen = "2026-11-10T09:00:00+05:30";
        string minusSeen = "2026-11-10T09:00:00-08:00";

        // A goal: same edit time and stamps, the unknown fields differ; the list with the larger text wins (ordinal). The "+" text is "+..",
        // which sorts after "-.." (backslash 0x5C beats hyphen 0x2D): the "+" side wins. A plain "+" (0x2B) would lose: that was the bug.
        Goal goal = Spanish(at, Pc);
        Goal withPlus = goal with { Extra = Extra("{\"seenAt\":\"" + plusSeen + "\",\"zNote\":\"a+b\"}") };
        Goal withMinus = goal with { Extra = Extra("{\"seenAt\":\"" + minusSeen + "\",\"zNote\":\"a+b\"}") };
        cases.Add(new Case("goal: equal edit times, unknown fields with a + and a - offset: the + text wins (the encoder's \\u002B sorts after -)",
            GoalSyncPartsJson.Text(L([Learning(at)], [withPlus])), GoalSyncPartsJson.Text(L([Learning(at)], [withMinus])),
            wire => wire.Contains("\"seenAt\":\"2026-11-10T09:00:00\\u002B05:30\"", StringComparison.Ordinal)
                && wire.Contains("\"zNote\":\"a\\u002Bb\"", StringComparison.Ordinal)
                && wire.Contains("\"editedAt\":\"" + at.ToString("yyyy-MM-ddTHH:mm:ssK") + "\"", StringComparison.Ordinal)));

        // An area: the same id and time, the item text breaks the tie.
        GoalArea area = Learning(at);
        cases.Add(new Case("area: equal edit times, unknown field with a + or a - offset (the item's text breaks the tie)",
            GoalSyncPartsJson.Text(L([area with { Extra = Extra("{\"seenAt\":\"" + plusSeen + "\"}") }])), GoalSyncPartsJson.Text(L([area with { Extra = Extra("{\"seenAt\":\"" + minusSeen + "\"}") }])),
            wire => wire.Contains("\\u002B05:30", StringComparison.Ordinal) || wire.Contains("-08:00\"", StringComparison.Ordinal)));

        // An entry (object form: its unknown field keeps it out of the compact rows) and a reminder.
        GoalEntry entry = Entry(E1, G1, 3, at);
        cases.Add(new Case("entry: equal edit times, unknown field with a + or a - offset",
            GoalSyncPartsJson.Text(L([Learning(at)], [goal], entries: [entry with { Extra = Extra("{\"seenAt\":\"" + plusSeen + "\"}") }])), GoalSyncPartsJson.Text(L([Learning(at)], [goal], entries: [entry with { Extra = Extra("{\"seenAt\":\"" + minusSeen + "\"}") }])),
            wire => wire.Contains("\\u002B05:30", StringComparison.Ordinal) || wire.Contains("-08:00\"", StringComparison.Ordinal)));
        GoalReminder reminder = Reminder(at);
        cases.Add(new Case("reminder: equal edit times, unknown field with a + or a - offset",
            GoalSyncPartsJson.Text(L([Learning(at)], [goal], reminders: [reminder with { Extra = Extra("{\"seenAt\":\"" + plusSeen + "\"}") }])), GoalSyncPartsJson.Text(L([Learning(at)], [goal], reminders: [reminder with { Extra = Extra("{\"seenAt\":\"" + minusSeen + "\"}") }])),
            wire => wire.Contains("\\u002B05:30", StringComparison.Ordinal) || wire.Contains("-08:00\"", StringComparison.Ordinal)));

        // A newer app's goal (a kind this version does not know): kept as written; the item text breaks the tie. The encoder's own text for both.
        string Newer(string seen) =>
            "{\"goals\":[{\"id\":\"99999999-0000-0000-0000-000000000005\",\"areaId\":\"aaaaaaaa-0000-0000-0000-000000000001\",\"name\":\"F\",\"kind\":\"Futuristic\",\"target\":{\"period\":\"Day\",\"unit\":\"Count\"},\"sources\":[],\"createdAt\":\"2026-11-10T09:00:00+05:30\","
            + "\"editedAt\":\"2026-11-10T09:00:00+05:30\",\"seen\":\"" + seen + "\"}]}";
        cases.Add(new Case("newer goal (unknown kind): equal edit times, unknown time with a + (as the encoder writes it) or a - offset: the + text wins",
            Newer(Escaped(plusSeen)), Newer(minusSeen),
            wire => wire.Contains("\"seen\":\"2026-11-10T09:00:00\\u002B05:30\"", StringComparison.Ordinal)));

        // A newer goal carried by one device only, its "+" written straight by a hand-made text: the PC writes it back escaped.
        cases.Add(new Case("newer goal carried alone: a literal + in an unknown field is written \\u002B",
            Newer(plusSeen), "{}",
            wire => wire.Contains("\"seen\":\"2026-11-10T09:00:00\\u002B05:30\"", StringComparison.Ordinal)));

        // A newer app's review decision (unknown choice) with a time in an unknown field.
        string Review(string seen) =>
            "{\"goalReviews\":[{\"id\":\"77777777-0000-0000-0000-000000000009\",\"week\":\"2026-11-08\",\"decisions\":[{\"goalId\":\"99999999-0000-0000-0000-000000000001\","
            + "\"choice\":\"Futuristic\",\"seen\":\"" + seen + "\"}],\"position\":0,\"editedAt\":\"2026-11-10T09:00:00+05:30\"}]}";
        cases.Add(new Case("review: a newer decision with a + or a - offset in an unknown field, equal edit times",
            Review(Escaped(plusSeen)), Review(minusSeen),
            wire => wire.Contains("\"seen\":\"2026-11-10T09:00:00\\u002B05:30\"", StringComparison.Ordinal) && wire.Contains("\"editedAt\":\"2026-11-10T09:00:00+05:30\"", StringComparison.Ordinal)));
        return cases;
    }

    public static void Run(Action<string, bool, string> check)
    {
        foreach (Case item in Cases())
        {
            try
            {
                GoalSyncLists first = GoalSyncPartsJson.Read(item.First);
                GoalSyncLists second = GoalSyncPartsJson.Read(item.Second);
                string wire = GoalSyncPartsJson.Text(GoalSyncMerge.Merge(first, second, Now));
                string swapped = GoalSyncPartsJson.Text(GoalSyncMerge.Merge(second, first, Now));
                check("gs2fix/wire: " + item.Name, item.Holds(wire), wire);
                check("gs2fix/wire both ways: " + item.Name, wire == swapped, swapped);
            }
            catch (Exception ex)
            {
                check("gs2fix/wire: " + item.Name, false, "throws " + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }
}
