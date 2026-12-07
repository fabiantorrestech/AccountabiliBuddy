using AccountabiliBuddy.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AccountabiliBuddy.App.Views;

/// <summary>
/// The Tasks page. Code-behind: a click on the Today pill opens Today (round 2 R3), Esc in the header's search clears it, the naming
/// row's box taking the keyboard when a picker asks for it, the dialogs the rows and menus ask for (Rename one by one, Changed on both
/// devices; Delete (N) acts at once since Tasks redesign 8a), and the right-click menu of the Shelf's rows (<see cref="TaskContextMenuLayer"/>). The open task's editor is the popup (<see cref="TaskEditorView"/>), with its own code-behind.
/// </summary>
public partial class TasksView : UserControl, Controls.IHasPageHeader
{
    public Controls.PageHeader Header => TasksHeader;

    /// <summary>True → 1, false → 0: the reset button keeps its slot while hidden.</summary>
    public static readonly Avalonia.Data.Converters.IValueConverter ShownOpacity =
        new Avalonia.Data.Converters.FuncValueConverter<bool, double>(shown => shown ? 1 : 0);

    private TasksViewModel? _subscribed;

    // Tasks redesign 8b: dragging the selection as a stack (the press, the 6 px start, the targets, the page-turn hold, the resize lock).
    private readonly TaskStackDrag _stackDrag;

    public TasksView()
    {
        InitializeComponent();
        _stackDrag = new TaskStackDrag(this, LabelsMenuPopup, MoreLabelsButton);
        // A row's press is the row button's own (handled), so listen to handled ones too; while dragging the page holds the pointer.
        AddHandler(PointerPressedEvent, (_, e) => _stackDrag.OnPressed(e), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, (_, e) => _stackDrag.OnMoved(e), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, e) => _stackDrag.OnReleased(e), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, (_, e) => _stackDrag.OnCaptureLost(e), RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnEscapeWithContextMenu, RoutingStrategies.Tunnel);
        // The reset button's own press and release (a Button handles them itself, so listen to handled ones too).
        ResetButton.AddHandler(PointerPressedEvent, OnResetPressed, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        ResetButton.AddHandler(PointerReleasedEvent, OnResetReleased, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        ResetButton.AddHandler(PointerCaptureLostEvent, OnResetCaptureLost, RoutingStrategies.Bubble, handledEventsToo: true);
        ResetButton.AddHandler(KeyDownEvent, OnResetKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        ResetButton.AddHandler(KeyUpEvent, OnResetKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        LabelsMenu.Dismissed += (_, _) => MoreLabelsButton.Focus(NavigationMethod.Directional);
        // The Archive sheet went down with the keyboard in it: back to the Archive row.
        ArchiveSheet.Closed += (_, _) => ArchiveRowButton.Focus(NavigationMethod.Directional);
        // Item 7: the Search filters panel takes its place each time it opens and whenever the card changes size.
        ShelfFiltersLayer.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty && ShelfFiltersLayer.IsVisible)
            {
                PlaceShelfFilters();
                Dispatcher.UIThread.Post(PlaceShelfFilters, DispatcherPriority.Loaded);
            }
        };
        ShelfFiltersLayer.SizeChanged += (_, _) => PlaceShelfFilters();
    }

    /// <summary>Tasks redesign 8b: a stack drag starts; any tooltip open on the page closes (none open again until it ends).</summary>
    internal void CloseToolTipsUnder()
    {
        foreach (Control control in this.GetVisualDescendants().OfType<Control>().Where(ToolTip.GetIsOpen))
        {
            ToolTip.SetIsOpen(control, false);
        }
    }

    /// <summary>Ctrl+F does something here: not while the editor popup or Move and label is open (their own boxes keep the keyboard).</summary>
    public bool TakesFindKey => DataContext is TasksViewModel { ShowsEditorOnTasks: false, ShowsMoveAndLabel: false };

    /// <summary>
    /// Ctrl+F on the Tasks page (7.06): the caret goes into the page's search box, its text selected; with the Archive sheet open, into the
    /// Archive's search. Nothing when <see cref="TakesFindKey"/> is false.
    /// </summary>
    public void FocusSearch()
    {
        if (!TakesFindKey)
        {
            return;
        }

        if (DataContext is TasksViewModel { IsArchiveOpen: true })
        {
            ArchiveSheet.FocusSearch();
            return;
        }

        SearchEntry.Focus(NavigationMethod.Pointer);
        SearchEntry.SelectAll();
    }

    // 8a.71: Esc with the right-click menu open closes the menu first, wherever the keyboard is (a row's section would otherwise clear the
    // selection under the open menu); the selection stays, a second Esc clears it. Tunnel, so it runs before the row and the section.
    private void OnEscapeWithContextMenu(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && ContextMenuLayer.IsOpen)
        {
            ContextMenuLayer.Close(restoreFocus: true);
            e.Handled = true;
        }
    }

    /// <summary>The right-click menu of the Shelf's rows is open (the page's keys wait until it closes, except Ctrl+Z).</summary>
    public bool IsContextMenuOpen => ContextMenuLayer.IsOpen;

    // 7.10: 60 from the card's top, the right edge under the search box's right edge, at most the card's height − 72.
    private void PlaceShelfFilters()
    {
        if (ShelfFiltersLayer.IsVisible && ShelfFiltersLayer.Bounds.Height > 0)
        {
            ShelfFilters.PlaceIn(ShelfFiltersLayer, SearchPill, 60, ShelfFiltersLayer.Bounds.Height - 72);
        }
    }

    // A click outside the panel closes it (the page is not dimmed; the click does nothing else).
    private void OnShelfFiltersOutsidePressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is TasksViewModel page)
        {
            page.Shelf.IsSearchFiltersOpen = false;
            e.Handled = true;
        }
    }

    // The page stays alive while another tab shows: leaving it clears the selection, so it is not found half-done on return.
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && !IsVisible && DataContext is TasksViewModel page)
        {
            _stackDrag.Cancel();
            ContextMenuLayer.Close(restoreFocus: false);
            page.CloseMoveAndLabel();
            page.ClearSelection();
            page.Shelf.IsSearchFiltersOpen = false;
        }

        if (change.Property == IsVisibleProperty && DataContext is TasksViewModel shown)
        {
            shown.IsOnScreen = IsEffectivelyVisible;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is TasksViewModel page)
        {
            page.IsOnScreen = IsEffectivelyVisible;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _stackDrag.Cancel();
        base.OnDetachedFromVisualTree(e);
        if (DataContext is TasksViewModel page)
        {
            page.IsOnScreen = false;
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_subscribed is not null)
        {
            _subscribed.FocusRequested -= OnFocusRequested;
            _subscribed.RenameEachRequested -= OnRenameEachRequested;
            _subscribed.ConflictRequested -= OnConflictRequested;
            _subscribed.SessionFullRequested -= OnSessionFullRequested;
            _subscribed.FocusRowRequested -= OnFocusRowRequested;
        }

        _subscribed = DataContext as TasksViewModel;
        if (_subscribed is not null)
        {
            _subscribed.FocusRequested += OnFocusRequested;
            _subscribed.RenameEachRequested += OnRenameEachRequested;
            _subscribed.ConflictRequested += OnConflictRequested;
            _subscribed.SessionFullRequested += OnSessionFullRequested;
            _subscribed.FocusRowRequested += OnFocusRowRequested;
            _subscribed.IsOnScreen = IsEffectivelyVisible && VisualRoot is not null;
        }
    }

    // Ctrl+G opened a task: once the page shows it (the tab switch, the Shelf, an unfolded section), its row takes the keyboard.
    private void OnFocusRowRequested(object? sender, TaskRowKey key)
    {
        Dispatcher.UIThread.Post(() =>
        {
            Button? row = this.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.Classes.Contains("listRow") && button.IsEffectivelyVisible && button.DataContext is TaskListRowViewModel candidate && candidate.Key == key);
            if (row is not null)
            {
                row.Focus(NavigationMethod.Tab);
                row.BringIntoView();
            }
        }, DispatcherPriority.Background);
    }

    // ---- The right-click menu of the Shelf's rows (Tasks redesign 8a) ----

    /// <summary>
    /// A Shelf row was right-clicked (or got the menu key): the row is selected (alone, when it wasn't), and the menu for the whole selection
    /// opens at the pointer (under the row from the keyboard). False when the redesign's menu doesn't apply to it: the row opens its own.
    /// </summary>
    internal bool ShowContextMenu(TaskListRowViewModel row, TaskSectionViewModel? column, Control rowButton, ContextRequestedEventArgs e, Action<TaskMenuEntry> viewAction)
    {
        if (_subscribed?.OpenContextMenu(row, column) is not { } entries)
        {
            return false;
        }

        bool fromPointer = e.TryGetPosition(ContextMenuLayer, out Point at);
        if (!fromPointer)
        {
            at = rowButton.TranslatePoint(new Point(12, rowButton.Bounds.Height), ContextMenuLayer) ?? default;
        }

        ContextMenuLayer.Open(entries, at, viewAction, rowButton, fromKeyboard: !fromPointer);
        return true;
    }

    // ---- The dialogs (spec 03 §C): over the window, the keyboard back where it was once they close ----

    private void OnRenameEachRequested(object? sender, IReadOnlyList<Guid> ids)
    {
        if (_subscribed?.RenameEachDialog(ids) is { } rename)
        {
            _ = RenameOneByOneDialog.ShowAsync(this, rename);
        }
    }

    private void OnConflictRequested(object? sender, Guid id)
    {
        if (_subscribed?.ConflictDialogFor(id) is { } conflict)
        {
            _ = ConflictDialog.ShowAsync(this, conflict);
        }
    }

    private void OnSessionFullRequested(object? sender, SessionFullViewModel dialog)
    {
        // A reminder's "Start session" opens it over the reminder's own topmost window; everything else over this page.
        _ = SessionFullDialog.ShowAsync(dialog.Over ?? this, dialog);
    }

    // ---- "Hold to reset" (1.5 s): the fill grows while held; let go early (or a click) shows the hint for a moment ----

    private static readonly TimeSpan ResetHold = TimeSpan.FromSeconds(1.5);
    private DispatcherTimer? _holdTimer;
    private DateTime _holdStarted;
    private DispatcherTimer? _hintTimer;

    private void OnResetPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(ResetButton).Properties.IsLeftButtonPressed)
        {
            StartHold();
        }
    }

    private void OnResetReleased(object? sender, PointerReleasedEventArgs e)
    {
        StopHold(showHint: true);
    }

    private void OnResetCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        StopHold(showHint: false);
    }

    private void OnResetKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Space or Key.Enter)
        {
            if (_holdTimer is null)
            {
                StartHold();
            }

            e.Handled = true;
        }
    }

    private void OnResetKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Space or Key.Enter)
        {
            StopHold(showHint: true);
            e.Handled = true;
        }
    }

    private void StartHold()
    {
        StopHold(showHint: false);
        _holdStarted = DateTime.UtcNow;
        _holdTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _holdTimer.Tick += (_, _) =>
        {
            double share = Math.Clamp((DateTime.UtcNow - _holdStarted) / ResetHold, 0, 1);
            ResetFill.Width = ResetButton.Bounds.Width * share;
            if (share >= 1)
            {
                StopHold(showHint: false);
                _subscribed?.ResetSessionView();
            }
        };
        _holdTimer.Start();
    }

    // The hold ended: the fill goes; a hold let go early shows the hint for a second.
    private void StopHold(bool showHint)
    {
        bool wasHolding = _holdTimer is not null;
        _holdTimer?.Stop();
        _holdTimer = null;
        ResetFill.Width = 0;
        if (showHint && wasHolding && _subscribed is not null)
        {
            _subscribed.ShowsResetHint = true;
            _hintTimer?.Stop();
            _hintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _hintTimer.Tick += (_, _) =>
            {
                _hintTimer?.Stop();
                _hintTimer = null;
                if (_subscribed is not null)
                {
                    _subscribed.ShowsResetHint = false;
                }
            };
            _hintTimer.Start();
        }
    }

    // ---- The Today pill and the header's search (Tasks redesign 4a) ----

    // A click on the Today pill (not on its Open Today button, which says so itself) opens Today too (change note §2: selecting it jumps there).
    private void OnTodayStripReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left && DataContext is TasksViewModel page)
        {
            page.TodayStrip.OpenTodayCommand.Execute(null);
            e.Handled = true;
        }
    }

    // Esc in the header's search clears it.
    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is TasksViewModel { Shelf.IsSearching: true } page)
        {
            page.Shelf.ClearSearchCommand.Execute(null);
            e.Handled = true;
        }
    }

    // A picker's "New category…" or "New tag…": the naming row's box takes the keyboard (the editor popup's boxes are its own).
    private void OnFocusRequested(object? sender, string target)
    {
        if (target != "newCategory")
        {
            return;
        }

        Dispatcher.UIThread.Post(() => NewCategoryBox.Focus(), DispatcherPriority.Background);
    }

    // ---- The label row's +N menu (Tasks redesign 4b) ----

    // When the menu last closed: a click on +N that closed it by light dismiss must not open it again at once.
    private long _labelsMenuClosedAt;

    // +N was pressed from the keyboard (Enter or Space): the menu's first row shows its focus ring.
    private bool _labelsMenuFromKeyboard;

    private void OnMoreLabelsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TasksViewModel page || Environment.TickCount64 - _labelsMenuClosedAt < 250)
        {
            return;
        }

        _labelsMenuFromKeyboard = !MoreLabelsButton.IsPointerOver;
        page.Shelf.IsLabelsMenuOpen = !page.Shelf.IsLabelsMenuOpen;
        e.Handled = true;
    }

    // Opened: at most as tall as the room under the row (8 clear of the window's bottom; its list scrolls), and the keyboard goes in.
    private void OnLabelsMenuOpened(object? sender, EventArgs e)
    {
        if (TopLevel.GetTopLevel(LabelRow) is { } top && LabelRow.TranslatePoint(new Point(0, LabelRow.Bounds.Height), top) is Point bottom)
        {
            LabelsMenu.MaxHeight = Math.Max(160, top.ClientSize.Height - bottom.Y - 8 - 8);
        }

        bool fromKeyboard = _labelsMenuFromKeyboard;
        _labelsMenuFromKeyboard = false;
        Dispatcher.UIThread.Post(() => LabelsMenu.FocusFirst(fromKeyboard), DispatcherPriority.Input);
    }

    private void OnLabelsMenuClosed(object? sender, EventArgs e)
    {
        _labelsMenuClosedAt = Environment.TickCount64;
    }

    // Esc clears the selection; otherwise it closes the editor popup, unless a text box has the focus: Esc there is left to the edit.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || DataContext is not TasksViewModel pager)
        {
            return;
        }

        // PG1: Ctrl+PageUp / Ctrl+PageDown turn the Shelf's column page (the keyboard stays in the columns when it was in them).
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.PageUp or Key.PageDown && pager.Shelf.Pager.HasPages
            && this.GetVisualDescendants().OfType<ShelfView>().FirstOrDefault() is { } shelf)
        {
            shelf.TurnPage(e.Key == Key.PageDown ? 1 : -1, shelf.KeyboardIsInColumns());
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Escape || DataContext is not TasksViewModel page)
        {
            return;
        }

        // 8c: Move and label is open but the keyboard is outside it (its own Esc already ran inside): it closes first.
        if (page.ShowsMoveAndLabel)
        {
            page.CloseMoveAndLabel();
            e.Handled = true;
            return;
        }

        // Item 7: the Search filters panel closes first.
        if (page.Shelf.IsSearchFiltersOpen)
        {
            page.Shelf.IsSearchFiltersOpen = false;
            e.Handled = true;
            return;
        }

        if (page.ClearSelection())
        {
            e.Handled = true;
            return;
        }

        bool editing = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox;
        if (!editing && page.IsArchiveOpen && !page.ShowsEditorOnTasks)
        {
            // The Archive sheet is open (6.03): Esc closes it (inside the sheet, its own handler already did).
            page.IsArchiveOpen = false;
            e.Handled = true;
            return;
        }

        if (!editing && page.ShowsEditorOnTasks)
        {
            page.CloseEditorCommand.Execute(null);
            e.Handled = true;
        }
    }

    // ---- The page header (round 2, brief §3.3): Views and Options (History went into the Archive sheet, Tasks redesign item 6) ----

    // Views (bookmark): the saved views, Create a view… and This view ›.
    private void OnViewsClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control button && DataContext is TasksViewModel tasks)
        {
            TaskMenus.ShowEntries(button, tasks.Shelf.SavedViewsMenu(), PlacementMode.BottomEdgeAlignedRight);
            e.Handled = true;
        }
    }

    // Options (tune; board 09): the panel menu under the button, aligned to its right edge, floating over the page (nothing moves).
    private void OnTasksOptionsRequested(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TasksViewModel tasks)
        {
            return;
        }

        ShowTasksOptions(tasks);
        e.Handled = true;
    }

    private void ShowTasksOptions(TasksViewModel tasks)
    {
        Control anchor = TasksHeader.OptionsAnchor;
        TasksHeader.SetOptionsOpen(true);
        TaskMenus.ShowEntries(
            anchor, tasks.TasksOptionsMenu(), PlacementMode.BottomEdgeAlignedRight, entry => OnTasksOptionsViewAction(tasks, entry),
            () => TasksHeader.SetOptionsOpen(tasks.LayoutMenu.IsOpen), panelLook: true);
    }

    // Options › Layout › (0.1.154): the Layout panel opens where the Options panel was.
    private void OnTasksOptionsViewAction(TasksViewModel tasks, TaskMenuEntry entry)
    {
        if (entry.ViewAction != PageOptionsMenus.LayoutAction)
        {
            return;
        }

        LayoutMenuPopup.PlacementTarget = TasksHeader.OptionsAnchor;
        // After the Options panel has closed (its light dismiss would close this one too).
        Dispatcher.UIThread.Post(() =>
        {
            TasksHeader.SetOptionsOpen(true);
            tasks.LayoutMenu.IsOpen = true;
        }, DispatcherPriority.Input);
    }

    private void OnLayoutMenuOpened(object? sender, EventArgs e)
    {
        Control anchor = TasksHeader.OptionsAnchor;
        if (TopLevel.GetTopLevel(anchor) is { } top && anchor.TranslatePoint(new Point(0, anchor.Bounds.Height), top) is Point bottom)
        {
            LayoutMenu.MaxHeight = Math.Max(160, top.ClientSize.Height - bottom.Y - 6 - 8);
        }

        // The panel takes the keyboard (↓ goes to the first row, Esc closes); no row looks picked until a key is pressed.
        Dispatcher.UIThread.Post(() => LayoutMenu.FocusFirst(fromKeyboard: false), DispatcherPriority.Input);
    }

    private void OnLayoutMenuClosed(object? sender, EventArgs e)
    {
        TasksHeader.SetOptionsOpen(false);
    }

    // Esc in the Layout panel: the keyboard goes back to the Options button.
    private void OnLayoutMenuDismissed(object? sender, EventArgs e)
    {
        TasksHeader.OptionsAnchor.Focus(NavigationMethod.Directional);
    }

    // ‹ in the Layout panel: back to the Options panel.
    private void OnLayoutMenuBack(object? sender, EventArgs e)
    {
        if (DataContext is not TasksViewModel tasks)
        {
            return;
        }

        tasks.LayoutMenu.IsOpen = false;
        Dispatcher.UIThread.Post(() => ShowTasksOptions(tasks), DispatcherPriority.Input);
    }
}
