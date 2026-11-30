namespace AccountabiliBuddy.AppChecks.Shared;

/// <summary>tbfix: a box that asks for a set width (less when given less), for the title-bar layout check.</summary>
internal sealed class TitleBarFixedBox(double natural) : Avalonia.Controls.Control
{
    public double Natural { get; set; } = natural;

    protected override Avalonia.Size MeasureOverride(Avalonia.Size availableSize) => new(Math.Min(Natural, availableSize.Width), 32);
}
