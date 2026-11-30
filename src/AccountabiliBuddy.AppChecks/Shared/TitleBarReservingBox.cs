namespace AccountabiliBuddy.AppChecks.Shared;

/// <summary>tbfix: an end child that keeps room on its left; given less, it takes the cut from that room (never below its resting part).</summary>
internal sealed class TitleBarReservingBox(double natural, double resting) : Avalonia.Controls.Control, AccountabiliBuddy.App.Controls.ITitleBarLeftReserve
{
    public double Natural { get; set; } = natural;

    public double LeftReserve => Math.Max(0, Bounds.Width - resting);

    protected override Avalonia.Size MeasureOverride(Avalonia.Size availableSize) => new(Math.Max(resting, Math.Min(Natural, availableSize.Width)), 34);
}
