using AccountabiliBuddy.App.Services;
using Avalonia;
using Avalonia.Controls;

namespace AccountabiliBuddy.App.Controls;

/// <summary>
/// The page title's fade on a tab switch (owner 2026-11-29): the old page's title fades out where it was, as a copy drawn over the new
/// page (the pages themselves switch at once), then the new page's title fades in under it, starting just before the old one is gone. Every <see cref="PageHeader"/> sits at the same
/// place, so the title seems to change in place. The date fades the same way only when it reads differently; when it reads the same, the copy holds it
/// solid while the new page fades in, so it never blinks.
/// <para>
/// Owner 2026-11-29, "looks like glitchy flashing": the fade is stepped by hand on each frame and starts only once the new page has been
/// drawn, so a slow first layout can't eat its start; the new title starts in just before the old one is gone, so there is no blank moment.
/// Speeds follow Settings › Animations; with Animations Off nothing fades.
/// </para>
/// </summary>
public sealed class PageTitleSwap
{
    private static readonly TimeSpan FadeOut = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan FadeIn = TimeSpan.FromMilliseconds(260);

    // The new title starts in when the old one is this far out: late enough that the two never read as one jumbled word, early enough
    // that there is no blank moment.
    private const double InStartsAt = 0.7;

    // Frames before the fade's clock starts: the first frame lays out and draws the new page.
    private const int FramesBeforeStart = 2;

    private readonly Canvas _layer;
    private readonly TextBlock _title;
    private readonly TextBlock _date;
    private SwapRun? _run;

    /// <param name="layer">Drawn over the pages, taking no clicks; it holds <paramref name="title"/> and <paramref name="date"/>.</param>
    public PageTitleSwap(Canvas layer, TextBlock title, TextBlock date)
    {
        _layer = layer;
        _title = title;
        _date = date;
        _layer.IsVisible = false;
    }

    /// <summary>
    /// Switches pages through <paramref name="show"/> (which shows the new page at once) and fades the titles from
    /// <paramref name="outgoing"/>'s to <paramref name="incoming"/>'s. Either may be null (a page without the header: then only the other fades).
    /// </summary>
    public void Switch(PageHeader? outgoing, PageHeader? incoming, Action show)
    {
        Finish();
        Motion? motion = Motion.Current;
        TopLevel? top = TopLevel.GetTopLevel(_layer);
        // A hidden or minimized window draws no frames: switch at once rather than leave the new title waiting at nothing.
        if (motion is not { IsOn: true } || top is null || !top.IsVisible || top is Window { WindowState: WindowState.Minimized }
            || outgoing is null && incoming is null)
        {
            show();
            return;
        }

        // The same text at the same width (a date shortened on one page only reads differently).
        bool sameDate = outgoing is not null && incoming is not null && outgoing.DateBlock.IsEffectivelyVisible
                        && incoming.DateBlock.IsVisible && outgoing.DateBlock.Text == incoming.DateBlock.Text
                        && Math.Abs(outgoing.DateBlock.Bounds.Width - incoming.DateBlock.Bounds.Width) < 0.5;
        bool copied = outgoing is not null && Copy(outgoing);
        show();

        // What fades in: the new title, and the new date unless it reads the same as the old. Then the copy holds the date solid and the
        // page's own stays hidden under it until the end, when they swap in one frame (both drawn at once would look bolder).
        bool holdsDate = sameDate && copied;
        var fadingIn = new List<TextBlock>();
        var hidden = new List<TextBlock>();
        if (incoming is not null)
        {
            fadingIn.Add(incoming.TitleBlock);
            (holdsDate ? hidden : fadingIn).Add(incoming.DateBlock);
        }

        foreach (TextBlock part in fadingIn.Concat(hidden))
        {
            part.Opacity = 0;
        }

        var run = new SwapRun(fadingIn, hidden, copied, holdsDate, motion.Scale(FadeOut), motion.Scale(FadeIn));
        _run = run;
        top.RequestAnimationFrame(now => Step(top, run, now));
    }

    private void Step(TopLevel top, SwapRun run, TimeSpan now)
    {
        if (_run != run)
        {
            return;
        }

        if (run.Start is null)
        {
            run.Frames++;
            if (run.Frames >= FramesBeforeStart)
            {
                run.Start = now;
            }

            top.RequestAnimationFrame(next => Step(top, run, next));
            return;
        }

        double ms = (now - run.Start.Value).TotalMilliseconds;
        double outT = Progress(ms, run.Out.TotalMilliseconds);
        double inStart = run.Copied ? run.Out.TotalMilliseconds * InStartsAt : 0;
        double inT = Progress(ms - inStart, run.In.TotalMilliseconds);

        _title.Opacity = 1 - EaseInOut(outT);
        if (!run.HoldsDate)
        {
            _date.Opacity = _title.Opacity;
        }

        double shown = EaseInOut(inT);
        foreach (TextBlock part in run.FadingIn)
        {
            part.Opacity = shown;
        }

        if (inT >= 1 && outT >= 1)
        {
            Finish();
            return;
        }

        top.RequestAnimationFrame(next => Step(top, run, next));
    }

    // Ends a run under way: the copy goes, the new title and date show fully.
    private void Finish()
    {
        if (_run is not { } run)
        {
            return;
        }

        _run = null;
        _layer.IsVisible = false;
        foreach (TextBlock part in run.FadingIn.Concat(run.Hidden))
        {
            part.Opacity = 1;
        }
    }

    // The outgoing title and date, as drawn, onto the layer at the same place. False when there is nothing to copy.
    private bool Copy(PageHeader outgoing)
    {
        TextBlock title = outgoing.TitleBlock;
        TextBlock date = outgoing.DateBlock;
        if (!title.IsEffectivelyVisible || title.TranslatePoint(default, _layer) is not { } titleAt)
        {
            return false;
        }

        _title.Text = title.Text;
        _title.Opacity = 1;
        Canvas.SetLeft(_title, titleAt.X);
        Canvas.SetTop(_title, titleAt.Y);
        _date.IsVisible = false;
        if (date.IsEffectivelyVisible && date.TranslatePoint(default, _layer) is { } dateAt)
        {
            _date.Text = date.Text;
            _date.Opacity = 1;
            // The same width, so a shortened date ("Sunday, …") stays shortened.
            _date.Width = date.Bounds.Width;
            Canvas.SetLeft(_date, dateAt.X);
            Canvas.SetTop(_date, dateAt.Y);
            _date.IsVisible = true;
        }

        _layer.Opacity = 1;
        _layer.IsVisible = true;
        return true;
    }

    private static double Progress(double elapsed, double duration) => duration <= 0 ? 1 : Math.Clamp(elapsed / duration, 0, 1);

    // Slow at both ends, so neither title pops.
    private static double EaseInOut(double t) => t * t * (3 - 2 * t);

    private sealed class SwapRun(List<TextBlock> fadingIn, List<TextBlock> hidden, bool copied, bool holdsDate, TimeSpan fadeOut, TimeSpan fadeIn)
    {
        public List<TextBlock> FadingIn { get; } = fadingIn;

        /// <summary>Held hidden under the copy until the end (the date that reads the same).</summary>
        public List<TextBlock> Hidden { get; } = hidden;

        public bool Copied { get; } = copied;

        /// <summary>The date reads the same on both pages: the copy holds it solid until the end.</summary>
        public bool HoldsDate { get; } = holdsDate;

        public TimeSpan Out { get; } = fadeOut;

        public TimeSpan In { get; } = fadeIn;

        public int Frames { get; set; }

        public TimeSpan? Start { get; set; }
    }
}
