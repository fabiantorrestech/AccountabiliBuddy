using Avalonia;
using Avalonia.Controls;

namespace AccountabiliBuddy.App.Views;

/// <summary>The dragged stack's card (Tasks redesign 8b): drawn in the window's overlay layer by <see cref="TaskStackDrag"/>; no behaviour of its own.</summary>
public partial class TaskDragStackView : UserControl
{
    /// <summary>The room around the top card (its margin in the view): the view is placed this much up and left of where the card goes.</summary>
    public const double StackRoom = 16;

    private const string MotionClass = "dsMotion";

    public TaskDragStackView()
    {
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ApplyMotion();
        Services.Motion.SpeedChanged += OnMotionChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Services.Motion.SpeedChanged -= OnMotionChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnMotionChanged(object? sender, EventArgs e) => ApplyMotion();

    // The shrink over a target moves only while Animations is on (Off shows it at once).
    private void ApplyMotion() => Classes.Set(MotionClass, Services.Motion.Current is not { IsOn: false });
}
