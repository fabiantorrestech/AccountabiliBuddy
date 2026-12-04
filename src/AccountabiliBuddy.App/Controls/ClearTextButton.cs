using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Material.Icons;
using Material.Icons.Avalonia;
using System;

namespace AccountabiliBuddy.App.Controls;

/// <summary>
/// The small "x" at the end of a search or filter box. Put it in the TextBox's InnerRightContent: it shows only while the box has
/// text, and one click empties the box (the bound search updates as if the text were deleted by hand) and keeps the cursor in it.
/// It needs a TextBox ancestor: attached anywhere else it stays hidden, and nothing in the app does that today.
/// A box with more than text to clear (the Tasks add box's chips) sets <see cref="ShowsAlso"/> to keep the x up and a
/// <see cref="Button.Command"/> to do the whole clearing itself; the button then does not empty the text on its own.
/// </summary>
public sealed class ClearTextButton : Button
{
    /// <summary>The name and tooltip of the x ("Clear search" by default).</summary>
    public static readonly StyledProperty<string> TipProperty =
        AvaloniaProperty.Register<ClearTextButton, string>(nameof(Tip), "Clear search");

    /// <summary>The x also shows while this is true, even with the text empty.</summary>
    public static readonly StyledProperty<bool> ShowsAlsoProperty =
        AvaloniaProperty.Register<ClearTextButton, bool>(nameof(ShowsAlso));

    private TextBox? _box;
    private IDisposable? _textSubscription;
    private bool _hasText;

    public ClearTextButton()
    {
        Content = new MaterialIcon { Kind = MaterialIconKind.Close, Width = 14, Height = 14 };
        Background = Brushes.Transparent;
        Padding = new Thickness(5);
        MinWidth = 0;
        MinHeight = 0;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        // The box keeps the keyboard focus (and its Esc handling) while the x is used.
        Focusable = false;
        IsVisible = false;
        ApplyTip();
    }

    public string Tip
    {
        get => GetValue(TipProperty);
        set => SetValue(TipProperty, value);
    }

    public bool ShowsAlso
    {
        get => GetValue(ShowsAlsoProperty);
        set => SetValue(ShowsAlsoProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TipProperty)
        {
            ApplyTip();
        }
        else if (change.Property == ShowsAlsoProperty)
        {
            UpdateVisibility();
        }
    }

    private void ApplyTip()
    {
        AutomationProperties.SetName(this, Tip);
        ToolTip.SetTip(this, Tip);
    }

    private void UpdateVisibility() => IsVisible = _hasText || ShowsAlso;

    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _box = this.FindAncestorOfType<TextBox>();
        if (_box is null)
        {
            return;
        }
        _textSubscription = _box.GetObservable(TextBox.TextProperty).Subscribe(new TextObserver(this));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _textSubscription?.Dispose();
        _textSubscription = null;
        _box = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnClick()
    {
        base.OnClick();
        if (_box is null)
        {
            return;
        }
        // A command clears everything itself (and puts the keyboard back); without one, the text is all there is.
        if (Command is null)
        {
            _box.Text = string.Empty;
            _box.Focus();
        }
    }

    private sealed class TextObserver(ClearTextButton owner) : IObserver<string?>
    {
        public void OnNext(string? value)
        {
            owner._hasText = !string.IsNullOrEmpty(value);
            owner.UpdateVisibility();
        }
        public void OnCompleted() { }
        public void OnError(Exception error) { }
    }
}
