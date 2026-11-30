using AccountabiliBuddy.App.Services.Tasks;
using AccountabiliBuddy.App.Services;
using AccountabiliBuddy.App.ViewModels;
using AccountabiliBuddy.AppChecks.Archive;
using AccountabiliBuddy.AppChecks.Calendar;
using AccountabiliBuddy.AppChecks.Goals;
using AccountabiliBuddy.AppChecks.Labels;
using AccountabiliBuddy.AppChecks.Lunch;
using AccountabiliBuddy.AppChecks.Settings;
using AccountabiliBuddy.AppChecks.Shared;
using AccountabiliBuddy.AppChecks.Shell;
using AccountabiliBuddy.AppChecks.Sync;
using AccountabiliBuddy.AppChecks.Tasks;
using AccountabiliBuddy.AppChecks.TodayPage;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Sync;
using CommunityToolkit.Mvvm.Input;

namespace AccountabiliBuddy.AppChecks.Lunch;

/// <summary>
/// LU1b (PC, ADR 88): the lunch X asks Count it or Discard it. "Count it" (and "I'm back") counts the minutes so far and keeps the rest of the day's lunch for a
/// later piece ("Start the rest"); "Discard it" is as if it never started (a later piece goes back to the last counted one), only when the active mode's
/// "Allow discarding a lunch" is on; both bring a session that stepped away for lunch back; a fixed lunch that was discarded never starts again by itself;
/// the step away is held for the whole day's lunch total, not per piece; the question's texts, the card's and the title chip's; the Settings row.
/// Names start with "lu1b/". Temp database, fakes, no network. Times are 12-hour with AM/PM.
/// </summary>
internal static class LunchCountOrDiscardChecks
{
    // Monday 2027-03-01 12:10 local time, so the 12-hour texts read the same on every machine.
    static readonly DateTimeOffset Noon = LocalAt(12, 10);

    static DateTimeOffset LocalAt(int hour, int minute)
    {
        var local = new DateTime(2027, 3, 1, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
    }

    sealed record Lunches(SyncTroubleshootingWorld World, LunchService Lunch, bool[] Allowed);

    static async Task<Lunches> NewAsync(int? length = null)
    {
        SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Noon);
        w.Clock.Now = Noon;
        bool[] allowed = [true];
        var lunch = new LunchService(w.Sessions, w.Config, w.Docs, (_, _) => { }, () => { }, new NoIdleDetector()) { DiscardAllowed = () => allowed[0] };
        if (length is int minutes)
        {
            await lunch.SetLengthAsync(minutes);
        }

        return new Lunches(w, lunch, allowed);
    }

    public static async Task RunAsync(Chk check)
    {
        await CountAndStartAgainAsync(check);
        await ImBackAsync(check);
        await DiscardAsync(check);
        await SettingOffAsync(check);
        await SessionReturnsAsync(check);
        await FixedLunchAsync(check);
        await WholeDayCapAsync(check);
        await PromptAsync(check);
        await CardAndChipAsync(check);
        PiecesChecks(check);
        await SettingsRowAsync(check);
        await SettingOnInSessionAsync(check);
        await ReceivedAsync(check);
        await ModeSwitchAsync(check);
        await OverlayRowAsync(check);
        await DayCapAsync(check);
    }

    // "Count 20 of these and keep counting": 20 of 60 counted leaves 40, which can be started later; the next piece counts from there.
    static async Task CountAndStartAgainAsync(Chk check)
    {
        Lunches x = await NewAsync();
        using SyncTroubleshootingWorld w = x.World;
        LunchService lunch = x.Lunch;
        await lunch.StartAsync();
        check("lu1b/count: the first piece runs the lunch length and the allowance is that length", lunch.Taken is { Allowance: 60 } t && t.End == Noon.AddMinutes(60) && lunch.IsOnLunch && !lunch.CanStartRest, $"{lunch.Taken}");

        w.Clock.Now = Noon.AddMinutes(20);
        bool counted = await lunch.CountAsync();
        check("lu1b/count: Count it at 20 min ends now, counts 20 and keeps 40 for later",
            counted && !lunch.IsOnLunch && lunch.Taken is { Allowance: 60 } c && c.End == Noon.AddMinutes(20) && lunch.Used == TimeSpan.FromMinutes(20) && lunch.Remaining == TimeSpan.FromMinutes(40),
            $"{lunch.Taken} used {lunch.Used} left {lunch.Remaining}");
        check("lu1b/count: the rest can be started (Start the rest), a new Start lunch is not offered", lunch.CanStartRest && lunch.CanStartTheRest && !lunch.CanStart, $"{lunch.CanStartRest} {lunch.CanStart}");
        check("lu1b/count: Count it with nothing running does nothing", !await lunch.CountAsync(), "");

        w.Clock.Now = Noon.AddMinutes(30);
        await lunch.StartAsync();
        check("lu1b/count then start: the next piece runs what is left (40 min), the first piece is counted, the allowance stays 60",
            lunch.IsOnLunch && lunch.Taken is { Allowance: 60 } s && s.Start == Noon.AddMinutes(30) && s.End == Noon.AddMinutes(70) && s.Counted is [{ } p0] && p0.Start == Noon && p0.End == Noon.AddMinutes(20) && !s.Discarded,
            $"{lunch.Taken}");

        w.Clock.Now = Noon.AddMinutes(40);
        await lunch.CountAsync();
        w.Clock.Now = Noon.AddMinutes(50);
        await lunch.StartAsync();
        check("lu1b/count then start again: 20 + 10 counted, 30 left, the third piece ends 30 min from its start, two pieces counted",
            lunch.Taken is { } t3 && t3.End == Noon.AddMinutes(80) && t3.Counted?.Count == 2 && lunch.Remaining == TimeSpan.FromMinutes(30), $"{lunch.Taken}");

        w.Clock.Now = Noon.AddMinutes(81);
        check("lu1b/count: when nothing is left the rest is not offered", !lunch.IsOnLunch && !lunch.CanStartRest && lunch.Remaining == TimeSpan.Zero, $"{lunch.Remaining}");
        await lunch.StartAsync();
        check("lu1b/count: Start with nothing left changes nothing", lunch.Taken is { } done && done.End == Noon.AddMinutes(80), $"{lunch.Taken}");

        // The day's total never goes past 120 whatever the pieces: a 120 minute lunch counted at 100 leaves 20, and the pieces add up to 120.
        Lunches y = await NewAsync(120);
        using SyncTroubleshootingWorld v = y.World;
        await y.Lunch.StartAsync();
        v.Clock.Now = Noon.AddMinutes(100);
        await y.Lunch.CountAsync();
        v.Clock.Now = Noon.AddMinutes(110);
        await y.Lunch.StartAsync();
        check("lu1b/count: a 120 min day counted at 100 leaves 20 and the day total stays 120",
            y.Lunch.Taken is { } day && day.End == Noon.AddMinutes(130) && LunchDay.CountedTotal(day) + (day.End - day.Start) == TimeSpan.FromMinutes(120), $"{y.Lunch.Taken}");
    }

    // "I'm back" is Count it.
    static async Task ImBackAsync(Chk check)
    {
        Lunches x = await NewAsync();
        using SyncTroubleshootingWorld w = x.World;
        await x.Lunch.StartAsync();
        w.Clock.Now = Noon.AddMinutes(25);
        await x.Lunch.EndNowAsync();
        check("lu1b/im back: counts the 25 minutes, keeps 35 for later, and the rest can be started",
            !x.Lunch.IsOnLunch && x.Lunch.Used == TimeSpan.FromMinutes(25) && x.Lunch.Remaining == TimeSpan.FromMinutes(35) && x.Lunch.CanStartRest, $"{x.Lunch.Taken}");
    }

    // "Discard it": as if it never started; the full allowance is back; no Start lunch from scratch, but the rest (all of it) can start.
    static async Task DiscardAsync(Chk check)
    {
        Lunches x = await NewAsync();
        using SyncTroubleshootingWorld w = x.World;
        LunchService lunch = x.Lunch;
        await lunch.StartAsync();
        w.Clock.Now = Noon.AddMinutes(20);
        check("lu1b/discard: offered while lunch runs in a mode that allows it", lunch.CanDiscard, "");
        bool discarded = await lunch.DiscardAsync();
        check("lu1b/discard: the only piece is discarded, nothing used, the full 60 back, still a record for the day",
            discarded && !lunch.IsOnLunch && lunch.Taken is { Discarded: true } d && d.End == d.Start && lunch.Used == TimeSpan.Zero && lunch.Remaining == TimeSpan.FromMinutes(60),
            $"{lunch.Taken} used {lunch.Used}");
        check("lu1b/discard: nothing to discard now, and Count it with nothing running does nothing", !lunch.CanDiscard && !await lunch.DiscardAsync() && !await lunch.CountAsync(), "");
        check("lu1b/discard: a discarded lunch is not drawn as a piece", lunch.Taken is { } record && LunchPieces.Of(record).Count == 0, $"{lunch.Taken}");

        w.Clock.Now = Noon.AddMinutes(30);
        await lunch.StartAsync();
        check("lu1b/discard then start: runs the whole 60 min again, no counted piece", lunch.IsOnLunch && lunch.Taken is { Discarded: false } n && n.End == Noon.AddMinutes(90) && n.Counted is { Count: 0 }, $"{lunch.Taken}");

        // A later piece: Discard goes back to the last counted piece.
        w.Clock.Now = Noon.AddMinutes(40);
        await lunch.CountAsync();
        w.Clock.Now = Noon.AddMinutes(45);
        await lunch.StartAsync();
        w.Clock.Now = Noon.AddMinutes(50);
        await lunch.DiscardAsync();
        check("lu1b/discard: a later piece goes back to the last counted piece (its 10 minutes still count, 50 left)",
            !lunch.IsOnLunch && lunch.Taken is { Discarded: false } b && b.Start == Noon.AddMinutes(30) && b.End == Noon.AddMinutes(40) && b.Counted is { Count: 0 } && lunch.Used == TimeSpan.FromMinutes(10)
            && lunch.Remaining == TimeSpan.FromMinutes(50) && lunch.CanStartRest,
            $"{lunch.Taken} used {lunch.Used}");
    }

    // The mode's setting off: only Count it. Discarding through the service is refused too (not only hidden).
    static async Task SettingOffAsync(Chk check)
    {
        Lunches x = await NewAsync();
        using SyncTroubleshootingWorld w = x.World;
        x.Allowed[0] = false;
        await x.Lunch.StartAsync();
        w.Clock.Now = Noon.AddMinutes(20);
        check("lu1b/setting off: Discard it is not offered", !x.Lunch.CanDiscard, "");
        bool refused = await x.Lunch.DiscardAsync();
        check("lu1b/setting off: discarding is refused and the lunch keeps running with its start", !refused && x.Lunch.IsOnLunch && x.Lunch.Taken is { Discarded: false } t && t.Start == Noon && t.End == Noon.AddMinutes(60), $"{x.Lunch.Taken}");
        check("lu1b/setting off: Count it still works", await x.Lunch.CountAsync() && x.Lunch.Used == TimeSpan.FromMinutes(20), "");

        // A new LunchService nobody wired to a mode's setting discards nothing.
        var unwired = new LunchService(w.Sessions, w.Config, w.Docs, (_, _) => { }, () => { }, new NoIdleDetector());
        check("lu1b/setting off: a lunch service with no setting wired never offers Discard", !unwired.CanDiscard && !unwired.DiscardAllowed(), "");
    }

    // A session that stepped away for lunch is back after Count it and after Discard it, as "I'm back" brings it back.
    static async Task SessionReturnsAsync(Chk check)
    {
        foreach (bool discard in new[] { false, true })
        {
            string how = discard ? "Discard it" : "Count it";
            Lunches x = await NewAsync();
            using SyncTroubleshootingWorld w = x.World;
            bool started = w.Sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(60));
            DateTimeOffset? endBefore = w.Sessions.State.PhaseEndsAt;
            await x.Lunch.StartAsync();
            bool away = w.Sessions.State.IsActive && w.Sessions.State.IsAway;
            check($"lu1b/session ({how}): a session steps away for lunch", started && away && x.Lunch.HoldsSessionAway, $"{started} {away}");

            w.Clock.Now = Noon.AddMinutes(15);
            bool ok = discard ? await x.Lunch.DiscardAsync() : await x.Lunch.CountAsync();
            check($"lu1b/session ({how}): the session is back (still running, not away) and lunch no longer holds it",
                ok && w.Sessions.State.IsActive && !w.Sessions.State.IsAway && !x.Lunch.HoldsSessionAway, $"{ok} active {w.Sessions.State.IsActive} away {w.Sessions.State.IsAway}");
            check($"lu1b/session ({how}): the session's end is the one before lunch plus the 15 paused minutes (not cut, lunch not credited as focus)",
                endBefore is not null && w.Sessions.State.PhaseEndsAt == endBefore + TimeSpan.FromMinutes(15), $"before {endBefore} after {w.Sessions.State.PhaseEndsAt}");
        }

        // Starting the rest steps the session away again.
        Lunches y = await NewAsync();
        using SyncTroubleshootingWorld v = y.World;
        v.Sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(90));
        await y.Lunch.StartAsync();
        v.Clock.Now = Noon.AddMinutes(10);
        await y.Lunch.CountAsync();
        v.Clock.Now = Noon.AddMinutes(20);
        await y.Lunch.StartAsync();
        check("lu1b/session: starting the rest steps the session away again", y.Lunch.IsOnLunch && v.Sessions.State.IsAway && y.Lunch.HoldsSessionAway, $"away {v.Sessions.State.IsAway}");
    }

    // A fixed (planned) lunch that was discarded never starts again by itself: it is still a record for the day.
    static async Task FixedLunchAsync(Chk check)
    {
        Lunches x = await NewAsync();
        using SyncTroubleshootingWorld w = x.World;
        DayPlan plan = DayPlan.Default;
        Guid lunchCategory = Guid.Parse("8b1f0c52-0003-4c6e-9a51-3f2d7c000003");
        DayTemplate workday = plan.Workday with { Parts = [.. plan.Workday.Parts.Select(part => part.CategoryId == lunchCategory ? part with { AutoStart = true } : part)] };
        await w.Config.UpdateAsync(doc => doc with { DayPlan = plan.WithWorkday(workday) });
        w.Clock.Now = Noon + TimeSpan.FromMinutes(110);
        await w.Config.ApplyPendingIfDueAsync(sessionRunning: false);
        w.Clock.Now = Noon;
        check("lu1b/fixed: the plan has a fixed lunch today that starts by itself", x.Lunch.FixedToday is not null && x.Lunch.AutoStartPending is not null, $"{x.Lunch.FixedToday}");
        if (x.Lunch.FixedToday is null)
        {
            return;
        }

        w.Clock.Now = Noon.AddSeconds(1);
        x.Lunch.CheckNow();
        for (int i = 0; i < 40 && x.Lunch.Taken is null; i++)
        {
            await Task.Delay(50);
        }

        check("lu1b/fixed: the fixed lunch starts by itself in its window", x.Lunch.IsOnLunch && x.Lunch.Taken is not null, $"{x.Lunch.Taken}");
        w.Clock.Now = Noon.AddMinutes(5);
        await x.Lunch.DiscardAsync();
        check("lu1b/fixed: discarded, it is a record for the day and nothing is pending", x.Lunch.Taken is { Discarded: true } && x.Lunch.AutoStartPending is null, $"{x.Lunch.Taken}");
        for (int second = 0; second < 5; second++)
        {
            w.Clock.Now = Noon.AddMinutes(5).AddSeconds(second + 1);
            x.Lunch.CheckNow();
            await Task.Delay(40);
        }

        check("lu1b/discard then no auto-start: the fixed lunch did not start again, five checks later", !x.Lunch.IsOnLunch && x.Lunch.Taken is { Discarded: true }, $"{x.Lunch.Taken}");
        check("lu1b/discard then no auto-start: only the user's Start the rest starts it, for the whole length", x.Lunch.CanStartRest, "");
    }

    // The step away is held for the day's lunch total, not per piece (an older, stored piece may run past the day's 120 minutes).
    static async Task WholeDayCapAsync(Chk check)
    {
        Lunches x = await NewAsync();
        using SyncTroubleshootingWorld w = x.World;
        DateTimeOffset second = Noon.AddMinutes(100);
        await w.Docs.SaveAsync("lunch", new LunchState(
            Start: second, End: second.AddMinutes(60), EditedAt: second, AllowanceMinutes: 120, Counted: [new LunchPiece(Noon, Noon.AddMinutes(100))]));
        var reloaded = new LunchService(w.Sessions, w.Config, w.Docs, (_, _) => { }, () => { }, new NoIdleDetector());
        reloaded.LoadBlocking();
        w.Clock.Now = Noon.AddMinutes(110);
        check("lu1b/day cap: 100 counted, the second piece holds the away until 120 in all (10 min in: held)", reloaded.IsOnLunch && reloaded.HoldsSessionAway, $"{reloaded.Taken}");
        w.Clock.Now = Noon.AddMinutes(125);
        check("lu1b/day cap: past the day's 120 min the second piece no longer holds the away, though its stored end is later and a per-piece limit would still hold it",
            reloaded.IsOnLunch && !reloaded.HoldsSessionAway, $"on {reloaded.IsOnLunch} holds {reloaded.HoldsSessionAway} {reloaded.Taken}");
    }

    // The "End lunch?" question: 12-hour start time, minutes used of the allowance, what stays, Discard only when allowed; its buttons act.
    static async Task PromptAsync(Chk check)
    {
        Lunches x = await NewAsync();
        using SyncTroubleshootingWorld w = x.World;
        await x.Lunch.StartAsync();
        w.Clock.Now = Noon.AddMinutes(20);
        var prompt = new LunchEndPromptViewModel(x.Lunch, w.Sessions);
        prompt.Open();
        check("lu1b/prompt: titled End lunch? and open", prompt.Title == "End lunch?" && prompt.IsOpen, prompt.Title);
        check("lu1b/prompt: the start time is 12-hour with AM/PM, with the minutes used of the allowance", prompt.UsedText == "Started 12:10 PM · 20 of 60 min used", prompt.UsedText);
        check("lu1b/prompt: says what Count it keeps for later", prompt.CountText == "Count it: 20 min count, 40 min stay for later today.", prompt.CountText);
        check("lu1b/prompt: Discard it is offered with its text when the mode allows it", prompt.CanDiscard && prompt.DiscardText == "Discard it: as if lunch never started.", $"{prompt.CanDiscard} {prompt.DiscardText}");

        x.Allowed[0] = false;
        prompt.Refresh();
        check("lu1b/prompt: Discard it is not offered when the mode's setting is off", !prompt.CanDiscard && prompt.DiscardText.Length == 0, $"{prompt.CanDiscard}");
        await ((IAsyncRelayCommand)prompt.DiscardItCommand).ExecuteAsync(null);
        check("lu1b/prompt: a Discard it pressed on a stale question changes nothing when the setting is off", x.Lunch.IsOnLunch && x.Lunch.Taken is { Discarded: false } && !prompt.IsOpen, $"{x.Lunch.Taken}");

        int closed = 0;
        prompt.Closed += (_, _) => closed++;
        x.Allowed[0] = true;
        prompt.Open();
        prompt.KeepGoingCommand.Execute(null);
        check("lu1b/prompt: Keep going closes it and the lunch runs on", closed == 1 && !prompt.IsOpen && x.Lunch.IsOnLunch && x.Lunch.Taken is { Discarded: false }, $"{closed}");

        prompt.Open();
        await ((IAsyncRelayCommand)prompt.CountItCommand).ExecuteAsync(null);
        check("lu1b/prompt: Count it counts 20 min, keeps 40 and closes it", !prompt.IsOpen && !x.Lunch.IsOnLunch && x.Lunch.Used == TimeSpan.FromMinutes(20) && x.Lunch.Remaining == TimeSpan.FromMinutes(40), $"{x.Lunch.Taken}");

        w.Clock.Now = Noon.AddMinutes(30);
        await x.Lunch.StartAsync();
        w.Clock.Now = Noon.AddMinutes(35);
        prompt.Open();
        check("lu1b/prompt: on a later piece it counts every piece (25 of 60 used, 35 stay)", prompt.UsedText == "Started 12:40 PM · 25 of 60 min used" && prompt.CountText == "Count it: 25 min count, 35 min stay for later today.", $"{prompt.UsedText} | {prompt.CountText}");
        await ((IAsyncRelayCommand)prompt.DiscardItCommand).ExecuteAsync(null);
        check("lu1b/prompt: Discard it discards the running piece and closes it", !prompt.IsOpen && !x.Lunch.IsOnLunch && x.Lunch.Used == TimeSpan.FromMinutes(20), $"{x.Lunch.Taken}");

        w.Clock.Now = Noon.AddMinutes(40);
        await x.Lunch.StartAsync();
        prompt.Open();
        w.Clock.Now = Noon.AddMinutes(100);
        x.Lunch.CheckNow();
        check("lu1b/prompt: lunch ending under an open question closes it", !prompt.IsOpen, "");
    }

    // The three places that open the question: Today's lunch card (its ✕), the title bar's chip and the overlay's row are each their own question.
    static async Task CardAndChipAsync(Chk check)
    {
        Lunches x = await NewAsync();
        using SyncTroubleshootingWorld w = x.World;
        var card = new LunchCardViewModel(x.Lunch, w.Sessions);
        check("lu1b/card: three separate questions (Today's card, the title chip, the overlay)",
            !ReferenceEquals(card.Prompt, card.TitleBarPrompt) && !ReferenceEquals(card.Prompt, card.OverlayPrompt) && !ReferenceEquals(card.TitleBarPrompt, card.OverlayPrompt), "");
        check("lu1b/card: before lunch there is no chip and the ✕ asks nothing", !card.IsOnLunch && card.ChipText.Length == 0 && Ask(card) is false, "");

        await x.Lunch.StartAsync();
        w.Clock.Now = Noon.AddMinutes(20);
        card.Refresh();
        check("lu1b/card: while lunch runs the title chip reads 'Lunch · 40 min left'", card.IsOnLunch && card.ChipText == "Lunch · 40 min left", card.ChipText);
        check("lu1b/card: the ✕ on Today opens its own question with Count it and Discard it", Ask(card) && card.Prompt.IsOpen && card.Prompt.CanDiscard && !card.TitleBarPrompt.IsOpen && !card.OverlayPrompt.IsOpen, "");
        card.AskEndCommand.Execute(null);
        check("lu1b/card: the ✕ again closes it", !card.Prompt.IsOpen, "");

        card.TitleBarPrompt.Open();
        check("lu1b/card: the title chip's question reads the same lunch", card.TitleBarPrompt.IsOpen && card.TitleBarPrompt.UsedText == "Started 12:10 PM · 20 of 60 min used", card.TitleBarPrompt.UsedText);
        await ((IAsyncRelayCommand)card.TitleBarPrompt.CountItCommand).ExecuteAsync(null);
        check("lu1b/card: Count it from the title chip ends lunch, and the card offers the rest ('Start the rest (40 min left)')",
            !card.IsOnLunch && card.CanStartRest && card.StartRestText == "Start the rest (40 min left)" && !card.CanStart && card.ChipText.Length == 0 && card.Text == "Lunch · 20 min counted · 40 min left for later", $"{card.Text} | {card.StartRestText}");

        await ((IAsyncRelayCommand)card.StartRestCommand).ExecuteAsync(null);
        w.Clock.Now = Noon.AddMinutes(30);
        card.Refresh();
        card.OverlayPrompt.Open();
        check("lu1b/card: the overlay's question counts the second piece too, and Discard from there goes back to the counted piece",
            card.IsOnLunch && card.OverlayPrompt.UsedText == "Started 12:30 PM · 30 of 60 min used", card.OverlayPrompt.UsedText);
        await ((IAsyncRelayCommand)card.OverlayPrompt.DiscardItCommand).ExecuteAsync(null);
        check("lu1b/card: after that Discard 20 min are counted and 40 left again", !card.IsOnLunch && card.CanStartRest && card.StartRestText == "Start the rest (40 min left)", card.StartRestText);

        // Discarded first piece: the card says so and offers the whole length.
        Lunches y = await NewAsync();
        using SyncTroubleshootingWorld v = y.World;
        var cardY = new LunchCardViewModel(y.Lunch, v.Sessions);
        await y.Lunch.StartAsync();
        v.Clock.Now = Noon.AddMinutes(5);
        await y.Lunch.DiscardAsync();
        cardY.Refresh();
        check("lu1b/card: a discarded lunch reads 'discarded', and Start the rest offers all 60", cardY.Text == "Lunch discarded · 60 min left for today" && cardY.CanStartRest && cardY.StartRestText == "Start the rest (60 min left)", $"{cardY.Text} | {cardY.StartRestText}");

        static bool Ask(LunchCardViewModel c)
        {
            c.AskEndCommand.Execute(null);
            return c.Prompt.IsOpen;
        }
    }

    // The day bar and the timeline draw every taken piece and none that was discarded.
    static void PiecesChecks(Chk check)
    {
        var lunch = new SyncLunch(Noon.AddMinutes(50), Noon.AddMinutes(80), Noon.AddMinutes(50), 60, [new LunchPiece(Noon, Noon.AddMinutes(20))], false);
        var pieces = LunchPieces.Of(lunch);
        check("lu1b/pieces: counted pieces then the current one, earliest first", pieces.Count == 2 && pieces[0] == (Noon, Noon.AddMinutes(20)) && pieces[1] == (Noon.AddMinutes(50), Noon.AddMinutes(80)), $"{pieces.Count}");
        check("lu1b/pieces: a discarded first piece draws nothing", LunchPieces.Of(new SyncLunch(Noon, Noon, Noon, 60, [], true)).Count == 0, "");
        check("lu1b/pieces: an older app's lunch (no counted pieces) draws its one piece", LunchPieces.Of(new SyncLunch(Noon, Noon.AddMinutes(60), Noon)).Count == 1, "");
    }

    // Settings > Tasks > "Allow discarding a lunch": off at once, on waits and shows when, Cancel this change.
    static async Task SettingsRowAsync(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Noon);
        w.Clock.Now = Noon;
        var settings = new TaskSettingsService(w.Docs, w.Clock, w.Sessions, () => TimeSpan.FromMinutes(10));
        settings.LoadBlocking();
        var page = new TaskSettingsViewModel(settings, new TaskReminderSettingsService(w.Docs, w.Clock, () => false, () => TimeSpan.FromMinutes(10)), null, null, null, w.Clock);
        page.Load();
        check("lu1b/settings: the row reads on by default, nothing waiting", page.AllowLunchDiscard && !page.HasLunchDiscardPending, "");

        page.AllowLunchDiscard = false;
        await WaitAsync(() => !settings.Current.AllowLunchDiscard);
        check("lu1b/settings: off applies at once and nothing waits", !settings.Current.AllowLunchDiscard && !page.AllowLunchDiscard && !page.HasLunchDiscardPending, $"{settings.Current.AllowLunchDiscard}");

        page.AllowLunchDiscard = true;
        await WaitAsync(() => settings.Current.PendingAllowLunchDiscard == true);
        check("lu1b/settings: on waits: the setting stays off, the row shows when it applies (12-hour) and the looser wait",
            !settings.Current.AllowLunchDiscard && settings.Current.PendingAllowLunchDiscard == true && !page.AllowLunchDiscard && page.HasLunchDiscardPending
            && page.LunchDiscardPending.StartsWith("Discarding a lunch on at ", StringComparison.Ordinal) && page.LunchDiscardPending.Contains("12:20 PM", StringComparison.Ordinal)
            && page.LunchDiscardPending.Contains("never while a session runs", StringComparison.Ordinal),
            $"{page.LunchDiscardPending}");

        page.CancelPendingCommand.Execute("lunchDiscard");
        await WaitAsync(() => settings.Current.PendingAllowLunchDiscard is null);
        check("lu1b/settings: Cancel this change drops the waiting 'on' and the setting stays off", settings.Current.PendingAllowLunchDiscard is null && !settings.Current.AllowLunchDiscard && !page.HasLunchDiscardPending, $"{page.LunchDiscardPending}");

        // Each mode has its own copy: the other mode's setting is not this page's.
        TaskSettings abBefore = settings.Current;
        string pbKey = ModeSettings.KeyFor(TaskSettingsService.DocumentKey, GuidanceMode.Companion);
        TaskSettings? pbBefore = await w.Docs.LoadAsync<TaskSettings>(pbKey);
        bool pbOff = await settings.SetAllowLunchDiscardAsync(false, GuidanceMode.Companion);
        bool pbOn = await settings.SetAllowLunchDiscardAsync(true, GuidanceMode.Companion);
        TaskSettings? pbAfter = await w.Docs.LoadAsync<TaskSettings>(pbKey);
        check("lu1b/settings: ProductaBuddy's copy is its own: its 'off' applied and its 'on' waits there, AccountabiliBuddy's copy is unchanged",
            pbOff && pbOn && pbBefore is null && pbAfter is { AllowLunchDiscard: false, PendingAllowLunchDiscard: true } && settings.Current == abBefore
            && (await w.Docs.LoadAsync<TaskSettings>(TaskSettingsService.DocumentKey)) is not { PendingAllowLunchDiscard: true },
            $"AB {settings.Current.AllowLunchDiscard}/{settings.Current.PendingAllowLunchDiscard} PB {pbAfter?.AllowLunchDiscard}/{pbAfter?.PendingAllowLunchDiscard}");

        static async Task WaitAsync(Func<bool> done)
        {
            for (int i = 0; i < 60 && !done(); i++)
            {
                await Task.Delay(50);
            }
        }
    }

    // Turning "Allow discarding a lunch" on while a session runs: refused through the page (said on it), nothing waits, the row shows the value in effect.
    static async Task SettingOnInSessionAsync(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Noon);
        w.Clock.Now = Noon;
        var settings = new TaskSettingsService(w.Docs, w.Clock, w.Sessions, () => TimeSpan.FromMinutes(10));
        settings.LoadBlocking();
        var page = new TaskSettingsViewModel(settings, new TaskReminderSettingsService(w.Docs, w.Clock, () => false, () => TimeSpan.FromMinutes(10)), null, null, null, w.Clock);
        page.Load();
        page.AllowLunchDiscard = false;
        await WaitAsync(() => !settings.Current.AllowLunchDiscard);
        bool started = w.Sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(60));
        page.AllowLunchDiscard = true;
        await WaitAsync(() => page.StatusText.Length > 0);
        check("lu1b/settings in a session: turning discarding on while a session runs is refused on the page, nothing waits and the row stays off",
            started && w.Sessions.State.IsActive && page.StatusText.StartsWith("Not during a session", StringComparison.Ordinal) && !settings.Current.AllowLunchDiscard
            && settings.Current.PendingAllowLunchDiscard is null && !page.AllowLunchDiscard && !page.HasLunchDiscardPending,
            $"status '{page.StatusText}' allow {settings.Current.AllowLunchDiscard} pending {settings.Current.PendingAllowLunchDiscard} row {page.AllowLunchDiscard}");

        static async Task WaitAsync(Func<bool> done)
        {
            for (int i = 0; i < 60 && !done(); i++)
            {
                await Task.Delay(50);
            }
        }
    }

    // A Count or Discard that arrives from another device: the card, the chip and every open question follow, the hold ends, and a session that
    // stepped away for lunch is NOT brought back (binding plan row: it continues as a normal away until the user is back).
    static async Task ReceivedAsync(Chk check)
    {
        foreach (bool discard in new[] { false, true })
        {
            string how = discard ? "Discard" : "Count";
            Lunches x = await NewAsync();
            using SyncTroubleshootingWorld w = x.World;
            var card = new LunchCardViewModel(x.Lunch, w.Sessions);
            w.Sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(60));
            await x.Lunch.StartAsync();
            w.Clock.Now = Noon.AddMinutes(15);
            card.Refresh();
            card.Prompt.Open();
            card.TitleBarPrompt.Open();
            bool before = card.IsOnLunch && card.ChipText.Length > 0 && x.Lunch.HoldsSessionAway && w.Sessions.State.IsAway;

            SyncLunch mine = x.Lunch.Taken!;
            SyncLunch? theirs = discard ? LunchDay.Discard(mine, w.Clock.Now, true) : LunchDay.Count(mine, w.Clock.Now);
            bool taken = theirs is not null && x.Lunch.Receive(Guid.NewGuid(), theirs);
            card.Refresh();
            check($"lu1b/received {how}: another device's {how} ends lunch here, the hold ends, the card and the chip follow and the open questions close",
                before && taken && !x.Lunch.IsOnLunch && !x.Lunch.HoldsSessionAway && !card.IsOnLunch && card.ChipText.Length == 0 && card.ChipShortText.Length == 0 && card.ChipTipText.Length == 0
                && !card.Prompt.IsOpen && !card.TitleBarPrompt.IsOpen && card.CanStartRest,
                $"before {before} taken {taken} on {x.Lunch.IsOnLunch} holds {x.Lunch.HoldsSessionAway} chip '{card.ChipText}' prompts {card.Prompt.IsOpen}/{card.TitleBarPrompt.IsOpen}");
            check($"lu1b/received {how}: the session is not brought back, it continues as a normal away until the user is back",
                w.Sessions.State.IsActive && w.Sessions.State.IsAway, $"active {w.Sessions.State.IsActive} away {w.Sessions.State.IsAway}");
            check($"lu1b/received {how}: the card reads what the other device did",
                discard ? card.Text == "Lunch discarded · 60 min left for today" && x.Lunch.Used == TimeSpan.Zero : card.Text == "Lunch · 15 min counted · 45 min left for later" && x.Lunch.Used == TimeSpan.FromMinutes(15), card.Text);
        }
    }

    // A mode switch in the middle of a lunch: "Discard it" follows the new mode's copy of the setting (the app's own wiring, FollowDiscardSetting, over the real
    // settings service and the real mode switch), in both directions, and a stale discard is refused.
    static async Task ModeSwitchAsync(Chk check)
    {
        Lunches x = await NewAsync();
        using SyncTroubleshootingWorld w = x.World;
        var guidance = new GuidanceModeService(w.Docs, w.Sessions, () => TimeSpan.Zero, new OtherPcProtector());
        guidance.LoadBlocking();
        await guidance.ChooseGuardingAsync();
        var modes = new ModeSettings(w.Docs, guidance);
        var settings = new TaskSettingsService(w.Docs, w.Clock, w.Sessions, () => TimeSpan.Zero);
        settings.UseModes(modes);
        x.Lunch.FollowDiscardSetting(() => settings);
        await settings.SetAllowLunchDiscardAsync(false);
        check("lu1b/mode switch: the app's wiring follows the active mode's setting (AccountabiliBuddy off: refused)", guidance.State.Mode == GuidanceMode.Guarding && !x.Lunch.DiscardAllowed(), $"{guidance.State.Mode}");

        await x.Lunch.StartAsync();
        w.Clock.Now = Noon.AddMinutes(10);
        bool offHere = !x.Lunch.CanDiscard;
        bool requested = await guidance.RequestCompanionAsync();
        await guidance.TickAsync();
        check("lu1b/mode switch: switching to ProductaBuddy mid-lunch offers Discard it (its copy is on) while lunch keeps running",
            offHere && requested && guidance.State.Mode == GuidanceMode.Companion && x.Lunch.IsOnLunch && x.Lunch.CanDiscard && x.Lunch.DiscardAllowed(), $"{guidance.State.Mode} {x.Lunch.CanDiscard}");

        await guidance.ChooseGuardingAsync();
        check("lu1b/mode switch: and back to AccountabiliBuddy takes it away again", guidance.State.Mode == GuidanceMode.Guarding && x.Lunch.IsOnLunch && !x.Lunch.CanDiscard, $"{guidance.State.Mode} {x.Lunch.CanDiscard}");
        var stale = new LunchEndPromptViewModel(x.Lunch, w.Sessions);
        await ((IAsyncRelayCommand)stale.DiscardItCommand).ExecuteAsync(null);
        check("lu1b/mode switch: a Discard it pressed after the switch back is refused, lunch still runs", x.Lunch.IsOnLunch && x.Lunch.Taken is { Discarded: false }, $"{x.Lunch.Taken}");

        await guidance.RequestCompanionAsync();
        await guidance.TickAsync();
        bool discarded = await x.Lunch.DiscardAsync();
        await guidance.ChooseGuardingAsync();
        check("lu1b/mode switch: in ProductaBuddy the discard goes through", discarded && !x.Lunch.IsOnLunch && x.Lunch.Taken is { Discarded: true }, $"{x.Lunch.Taken}");
    }

    // The overlay panel's lunch row follows lunch while the panel is open: the row goes (and its question closes) after Count here or on another device,
    // its time left ticks, and a stale ✕ never opens an empty question.
    static async Task OverlayRowAsync(Chk check)
    {
        Lunches x = await NewAsync();
        using SyncTroubleshootingWorld w = x.World;
        var card = new LunchCardViewModel(x.Lunch, w.Sessions);
        var actions = new OverlayActions
        {
            LunchRunning = () => x.Lunch.IsOnLunch,
            LunchLine = () => card.ChipText,
            LunchPrompt = () => card.OverlayPrompt,
        };
        var overlaySettings = new OverlaySettingsService(w.Docs);
        var model = new TaskbarOverlayViewModel(w.Sessions, w.Config, overlaySettings, null!, null!, null!, actions);
        var panel = new OverlayPanelViewModel(model, overlaySettings, w.Sessions);
        await x.Lunch.StartAsync();
        w.Clock.Now = Noon.AddMinutes(20);
        card.Refresh();
        panel.RefreshLunchRow();
        check("lu1b/overlay: while lunch runs the row shows with its time left", panel.ShowsLunchRow && panel.LunchLine == "Lunch · 40 min left" && ReferenceEquals(panel.LunchPrompt, card.OverlayPrompt), panel.LunchLine);

        w.Clock.Now = Noon.AddMinutes(21);
        w.Sessions.TickNow();
        check("lu1b/overlay: the time left ticks while the panel is open (no reopen)", panel.LunchLine == "Lunch · 39 min left", panel.LunchLine);

        panel.AskEndLunchCommand.Execute(null);
        check("lu1b/overlay: the ✕ opens the question", card.OverlayPrompt.IsOpen, "");
        await ((IAsyncRelayCommand)card.OverlayPrompt.CountItCommand).ExecuteAsync(null);
        check("lu1b/overlay: after Count it the row is gone and the question is closed (no refresh by hand)", !panel.ShowsLunchRow && !card.OverlayPrompt.IsOpen && !x.Lunch.IsOnLunch, $"row {panel.ShowsLunchRow}");
        panel.AskEndLunchCommand.Execute(null);
        check("lu1b/overlay: a stale ✕ after that opens nothing", !card.OverlayPrompt.IsOpen && !panel.ShowsLunchRow, "");

        // Started again: the row is back; a Count that arrives from another device takes it away again.
        w.Clock.Now = Noon.AddMinutes(30);
        await x.Lunch.StartAsync();
        card.Refresh();
        w.Sessions.TickNow();
        check("lu1b/overlay: the next piece brings the row back by itself", panel.ShowsLunchRow && panel.LunchLine == "Lunch · 39 min left", panel.LunchLine);
        panel.AskEndLunchCommand.Execute(null);
        w.Clock.Now = Noon.AddMinutes(35);
        SyncLunch? theirs = LunchDay.Count(x.Lunch.Taken!, w.Clock.Now);
        bool taken = theirs is not null && x.Lunch.Receive(Guid.NewGuid(), theirs);
        w.Sessions.TickNow();
        check("lu1b/overlay: a Count from another device takes the row away and closes its question", taken && !panel.ShowsLunchRow && !card.OverlayPrompt.IsOpen, $"taken {taken} row {panel.ShowsLunchRow}");
    }

    // Count never records more than the day's 120 minutes in all, even from a stored piece already past the cap (the unheld local state).
    static async Task DayCapAsync(Chk check)
    {
        Lunches x = await NewAsync();
        using SyncTroubleshootingWorld w = x.World;
        DateTimeOffset second = Noon.AddMinutes(100);
        await w.Docs.SaveAsync("lunch", new LunchState(
            Start: second, End: second.AddMinutes(60), EditedAt: second, AllowanceMinutes: 120, Counted: [new LunchPiece(Noon, Noon.AddMinutes(100))]));
        var reloaded = new LunchService(w.Sessions, w.Config, w.Docs, (_, _) => { }, () => { }, new NoIdleDetector());
        reloaded.LoadBlocking();
        w.Clock.Now = Noon.AddMinutes(130);
        bool counted = await reloaded.CountAsync();
        check("lu1b/day cap: Count it past the cap ends the piece at the day's 120 min in all, not at now",
            counted && reloaded.Taken is { } t && LunchDay.CountedTotal(t) + (t.End - t.Start) == TimeSpan.FromMinutes(120) && reloaded.Used == TimeSpan.FromMinutes(120), $"{reloaded.Taken} used {reloaded.Used}");
        var card = new LunchCardViewModel(reloaded, w.Sessions);
        card.Refresh();
        check("lu1b/day cap: the card reads 120 min in all", card.Text == "Lunch done · 120 min in all", card.Text);

        // 40 min of allowance used up with 40.6 min counted (20 min 30 s, then 20 min 6 s): 'N min in all' rounds down like every other lunch text, to 40 (not 41).
        Lunches y = await NewAsync();
        using SyncTroubleshootingWorld v = y.World;
        DateTimeOffset later = Noon.AddMinutes(30);
        await v.Docs.SaveAsync("lunch", new LunchState(
            Start: later, End: later.AddSeconds(20 * 60 + 6), EditedAt: later, AllowanceMinutes: 40, Counted: [new LunchPiece(Noon, Noon.AddSeconds(20 * 60 + 30))], OverTold: true));
        var odd = new LunchService(v.Sessions, v.Config, v.Docs, (_, _) => { }, () => { }, new NoIdleDetector());
        odd.LoadBlocking();
        v.Clock.Now = Noon.AddMinutes(90);
        var cardOdd = new LunchCardViewModel(odd, v.Sessions);
        cardOdd.Refresh();
        check("lu1b/day cap: 'N min in all' reads whole minutes, rounded down (40.6 min is 40)", cardOdd.Text == "Lunch done · 40 min in all", $"{cardOdd.Text} used {odd.Used}");
    }
}
