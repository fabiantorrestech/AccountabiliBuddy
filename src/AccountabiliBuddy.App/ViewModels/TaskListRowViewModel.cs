using System.Windows.Input;
using AccountabiliBuddy.App.Services;
using AccountabiliBuddy.App.Services.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Material.Icons;

namespace AccountabiliBuddy.App.ViewModels;

/// <summary>
/// One task row of the Tasks page and Today's sections (spec 03 §B): the session number or a check box, the title (a star before it
/// when highlighted, the row tinted), the detail line (⏱ time limit, 📅 due, 🔔 reminder, #tags, origin, "untouched 5 wk", the
/// sync-problem cloud), the label's dot and name, the time on This session's rows, hover quick actions (← / →), the open arrow,
/// the ⋯ menu and the drag handle. A click opens the task; Ctrl/Shift+click select (Windows rules). Ticking it strikes it through
/// for a moment, then it folds away and settles where the existing rules put it. The label is never a fill.
/// </summary>
public sealed partial class TaskListRowViewModel : ObservableObject, ITaskMenuSource
{
    // How long a ticked row stays struck through in place before it folds away, and how long the fold takes (scaled by Motion).
    private static readonly TimeSpan FinishHold = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan FinishFold = TimeSpan.FromMilliseconds(300);

    private readonly Func<IReadOnlyList<TaskMenuEntry>>? _menu;
    private readonly Func<IReadOnlyList<TaskMenuEntry>>? _labelMenu;
    private readonly Action<TaskListRowViewModel, TaskRowClick> _select;
    private readonly Func<Task>? _toggle;

    public TaskListRowViewModel(
        TaskRowKey key, string title, string subText, Action<TaskListRowViewModel, TaskRowClick> select, int number = 0, bool isNow = false,
        Func<Task>? toggle = null, bool isTicked = false, Func<IReadOnlyList<TaskMenuEntry>>? menu = null,
        Func<IReadOnlyList<TaskMenuEntry>>? labelMenu = null)
    {
        Services.TickDiag.Count("row vm made");
        Key = key;
        Title = title;
        SubText = subText;
        Number = number;
        IsNow = isNow;
        IsTicked = isTicked;
        _menu = menu;
        _labelMenu = labelMenu;
        _select = select;
        _toggle = toggle;
        SelectCommand = new RelayCommand(() => select(this, TaskRowClick.Open));
        // A second tick while it is still struck through takes the tick back, so the command may run while one is pending.
        ToggleCommand = toggle is null ? null : new AsyncRelayCommand(ToggleAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        CategoryBrush = Brushes.Transparent;
    }

    public TaskRowKey Key { get; }

    public Guid Id => Key.Id;

    public TaskRowKind Kind => Key.Kind;

    public string Title { get; }

    /// <summary>A plain-text detail line for rows without a task-list item (e.g. "2 of 3 steps left · 50 min"); empty hides it.</summary>
    public string SubText { get; }

    public bool HasSubText => SubText.Length > 0;

    /// <summary>1, 2, 3 on This session's rows; 0 elsewhere.</summary>
    public int Number { get; }

    /// <summary>
    /// Owner 2026-11-27: the row's place in the list that shows it (1, 2, 3 … top to bottom), set by that list
    /// (<see cref="TaskSectionViewModel"/>); 0 until it is in one.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownNumber), nameof(IsNumbered), nameof(HasPosition))]
    public partial int Position { get; set; }

    /// <summary>This session's own number (shown whatever "Number the tasks" says).</summary>
    public bool HasOwnNumber => Number > 0;

    /// <summary>
    /// A place in a list (shown while "Number the tasks" is on). Not on a This session task whose places are its focused steps (AB fixes
    /// #50): its step lines carry the numbers, so a list place of its own would read as one more.
    /// </summary>
    public bool HasPosition => Position > 0 && !PlacesAreSteps;

    /// <summary>A This session task with no number of its own whose focused steps under it hold its places.</summary>
    public bool PlacesAreSteps => Number == 0 && StepLines.Any(line => line.IsNumbered);

    /// <summary>A header over focused steps with no tick of its own (Quiet view): the title keeps the place the ticked rows have.</summary>
    public bool HasUntickableStepsHeader => PlacesAreSteps && !HasToggle;

    /// <summary>
    /// What Space ticks on a header over focused steps (it has no tick of its own): the step the session shows now, else the first
    /// focused step; the same tick as that step line's check box. Null when the row is not such a header.
    /// </summary>
    public SessionStepLineViewModel? SpaceStepLine => HasUntickableStepsHeader
        ? StepLines.FirstOrDefault(line => line.IsCurrent && line.CanToggle) ?? StepLines.FirstOrDefault(line => line.IsNumbered && line.CanToggle)
        : null;

    /// <summary>The number left of the check box: This session's own number, else the row's place in its list.</summary>
    public int ShownNumber => Number > 0 ? Number : Position;

    public bool IsNumbered => ShownNumber > 0;

    /// <summary>The number's width, the same on every row of a list (wide enough for its longest number), so the check boxes line up.</summary>
    [ObservableProperty]
    public partial double NumberWidth { get; set; } = 12;

    /// <summary>The running task: "Now" at its right.</summary>
    public bool IsNow { get; }

    /// <summary>The task's ID ("142"); empty when it has none yet (shown in the tooltip and the open task only).</summary>
    public string NumberText { get; init; } = string.Empty;

    /// <summary>The title's tooltip: "142 · title".</summary>
    public string Tip => NumberText.Length > 0 ? $"{NumberText} · {Title}" : Title;

    /// <summary>The detail line's pieces, in the prototype's order; empty shows <see cref="SubText"/> instead.</summary>
    public IReadOnlyList<TaskRowBit> Bits { get; init; } = [];

    public bool HasBits => Bits.Count > 0;

    public bool ShowsSubText => !HasBits && HasSubText;

    /// <summary>Highlighted: a star before the title and the accent tint (not on a finished row).</summary>
    public bool IsHighlighted { get; init; }

    /// <summary>The time on the right of a This-session row, e.g. "50 min" (number font); empty for none.</summary>
    public string TimeText { get; init; } = string.Empty;

    public bool HasTime => TimeText.Length > 0 && !IsNow;

    /// <summary>The row has a time, now or not (Today shows it beside the running row's Now badge).</summary>
    public bool HasTimeText => TimeText.Length > 0;

    /// <summary>The ← quick action ("Queue it for today", or the target "Put it in this session"); null for none.</summary>
    public TaskRowAction? LeftAction { get; init; }

    /// <summary>The → quick action ("Move to the Shelf"); null for none.</summary>
    public TaskRowAction? RightAction { get; init; }

    public bool HasLeftAction => LeftAction is not null;

    public bool HasRightAction => RightAction is not null;

    /// <summary>The row can be dragged by its handle (to reorder, or to another section) and moved with Alt+↑/↓.</summary>
    public bool CanDrag { get; init; }

    /// <summary>A task of the next session's list that sits in Today's Queued (not in This session).</summary>
    public bool IsQueued { get; init; }

    public bool IsComeBack => Kind == TaskRowKind.ComeBack;

    public bool IsDone => Kind == TaskRowKind.Done;

    /// <summary>The category filter reads these.</summary>
    public Guid? CategoryId { get; init; }

    public string? CategoryName { get; init; }

    /// <summary>The label's colour, "#RRGGBB".</summary>
    public string? CategoryColor { get; init; }

    /// <summary>The label's colour, drawn as the dot before its name; transparent with none.</summary>
    public IBrush CategoryBrush { get; init; }

    /// <summary>Round 2 R3: the tip of a Shelf column row's leading label dot.</summary>
    public string LeadDotTip => HasCategory ? CategoryName + " · change label" : "Add a label";

    /// <summary>The row has a label (shown as <see cref="LabelStyle"/> says).</summary>
    public bool HasCategory => !string.IsNullOrWhiteSpace(CategoryName);

    /// <summary>Where the label shows (Settings › Tasks › Label dot): Under the task by default.</summary>
    public TaskLabelStyle LabelStyle { get; init; }

    private TaskLabelStyle LabelDot => TaskLabelStyles.Migrated(LabelStyle);

    /// <summary>
    /// The label as a dot and its name (Under the task or By the check box, not Pill before): the name on the sub-line in a Shelf column, the
    /// chip at the row's right elsewhere (a click opens the picker).
    /// </summary>
    public bool ShowsLabelChip => HasCategory && LabelDot != TaskLabelStyle.PillBefore;

    /// <summary>Under the task: the label's 7 px dot before its name on the sub-line.</summary>
    public bool ShowsSubLineDot => HasCategory && LabelDot == TaskLabelStyle.UnderTask;

    /// <summary>
    /// The leading dot in a Shelf column (filled in the label's colour, hollow without one; a click opens the picker): By the check box, and
    /// Pill before (where it was before the redesign). Under the task has none: the dot is on the sub-line.
    /// </summary>
    public bool ShowsColumnLeadDot => LabelDot != TaskLabelStyle.UnderTask;

    /// <summary>By the check box: the 8 px dot left of the check box (filled; on Today and in a Shelf column).</summary>
    public bool ShowsDotByCheckBox => LabelDot == TaskLabelStyle.ByCheckBox;

    /// <summary>The leading dot is filled in the label's colour (By the check box, with a label).</summary>
    public bool ShowsLeadDotFill => HasCategory && ShowsDotByCheckBox;

    /// <summary>The label as a tinted pill before the title (Pill before).</summary>
    public bool ShowsLabelPillBefore => HasCategory && LabelDot == TaskLabelStyle.PillBefore;

    /// <summary>The detail line shows its bits (a label alone shows it in a Shelf column, <see cref="Views.TaskRowView.DetailLineShown"/>).</summary>
    public bool ShowsDetailLine => HasBits;

    /// <summary>The row can have a label (every kind but Auto-saved): its chip, or the quiet "+ label" spot, opens the picker.</summary>
    public bool CanLabel => _labelMenu is not null;

    /// <summary>The quiet "+ label" spot: a row that can take a label and has none.</summary>
    public bool ShowsAddCategory => CanLabel && !HasCategory;

    /// <summary>One of the rows selected with Ctrl/Shift+click (the bulk actions act on these).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsHighlightTint))]
    public partial bool IsPicked { get; set; }

    /// <summary>Tasks redesign 8b.09: the row is in the stack being dragged; it dims to 40% (keeping its selected fill and ring).</summary>
    [ObservableProperty]
    public partial bool IsDragSource { get; set; }

    /// <summary>The check box shows where a row can be ticked.</summary>
    public bool ShowsDoneTick => HasToggle;

    /// <summary>The drag handle (it shows while the pointer is on the row).</summary>
    public bool ShowsDragHandle => CanDrag;

    /// <summary>The picker for this row's label (the same choices as ⋯ › Label), asked for each time it opens.</summary>
    public IReadOnlyList<TaskMenuEntry> BuildLabelMenu()
    {
        return _labelMenu?.Invoke() ?? [];
    }

    /// <summary>A Later item's own due date; null for every other row.</summary>
    public DateOnly? DueOn { get; init; }

    /// <summary>The row's own past-facing time (parked, started, saved, done, edited); never a due date.</summary>
    public DateTimeOffset SortTime { get; init; }

    /// <summary>A pill after the title ("Later · Fri" …); empty on the task rows of the redesign.</summary>
    public string StatusTag { get; init; } = string.Empty;

    public bool HasStatusTag => StatusTag.Length > 0;

    /// <summary>The check box is ticked: a task that is done.</summary>
    public bool IsTicked { get; }

    /// <summary>Ticked a moment ago: struck through in place until it folds away and moves (or the tick is taken back).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsTicked), nameof(ShowsHighlightTint))]
    public partial bool IsFinishing { get; set; }

    /// <summary>The page's waiting ticks (strike, fold, then store); null: a tick is stored at once.</summary>
    public TaskFinishQueue? Finishes { get; init; }

    /// <summary>The ticked row is folding away (its height and opacity go to nothing).</summary>
    [ObservableProperty]
    public partial bool IsCollapsing { get; set; }

    /// <summary>The check box and the strike: ticked, or being finished.</summary>
    public bool ShowsTicked => IsTicked || IsFinishing;

    /// <summary>The amber tint behind a highlighted open row; a selected row's fill takes its place (the star stays, Tasks redesign 8a.05).</summary>
    public bool ShowsHighlightTint => IsHighlighted && !ShowsTicked && !IsPicked;

    /// <summary>Ticks or unticks it (the check box); the rules are the existing ones.</summary>
    public ICommand? ToggleCommand { get; }

    public bool HasToggle => ToggleCommand is not null;

    /// <summary>Enter on the row: opens it (a click goes through <see cref="Click"/> with its modifier keys).</summary>
    public ICommand SelectCommand { get; }

    /// <summary>The row's task is the one open (its open arrow points up).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenIcon), nameof(OpenTip))]
    public partial bool IsSelected { get; set; }

    public MaterialIconKind OpenIcon => IsSelected ? MaterialIconKind.ChevronUp : MaterialIconKind.ChevronDown;

    public string OpenTip => IsSelected ? "Close" : "Open";

    /// <summary>Where a dragged row would land relative to this one: -1 above, 1 below, 0 none (draws a line).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLineAbove), nameof(ShowsLineBelow))]
    public partial int DropMark { get; set; }

    public bool ShowsLineAbove => DropMark < 0;

    public bool ShowsLineBelow => DropMark > 0;

    /// <summary>A click on the row with its modifier keys (Windows rules: plain opens, Ctrl toggles, Shift selects a range).</summary>
    public void Click(TaskRowClick click)
    {
        _select(this, click);
    }

    public IReadOnlyList<TaskMenuEntry> BuildMenu()
    {
        return _menu?.Invoke() ?? [];
    }

    /// <summary>The bulk menu of the page's selection (two or more rows picked); null where the page has none.</summary>
    public Func<IReadOnlyList<TaskMenuEntry>>? SelectionMenu { get; init; }

    /// <summary>
    /// Right-click on a picked row: the selection's bulk menu when two or more rows are picked, else the row's own menu.
    /// </summary>
    public IReadOnlyList<TaskMenuEntry> BuildContextMenu()
    {
        IReadOnlyList<TaskMenuEntry> bulk = IsPicked ? SelectionMenu?.Invoke() ?? [] : [];
        return bulk.Count > 0 ? bulk : BuildMenu();
    }

    // ---- A running session's step (Quiet view) and a task's steps (Grouped view), Tasks redesign `05` §2 ----

    /// <summary>A step row's task (a click opens it; the row itself is never selected); null on task rows.</summary>
    public TaskRowKey? OwnerKey { get; init; }

    /// <summary>A focused step's letter ("b"), shown as a chip before its title; empty on task rows.</summary>
    public string StepLetter { get; init; } = string.Empty;

    public bool HasStepLetter => StepLetter.Length > 0;

    /// <summary>A step row's task, after "↳" (shortened); empty on task rows.</summary>
    public string StepSourceTitle { get; init; } = string.Empty;

    /// <summary>The task's label, short, after its dot; empty for none.</summary>
    public string StepSourceLabel { get; init; } = string.Empty;

    public bool HasStepSourceLabel => StepSourceLabel.Length > 0;

    /// <summary>The label's dot on the step's line.</summary>
    public IBrush StepSourceBrush { get; init; } = Brushes.Transparent;

    /// <summary>The step's ID ("142b"); empty when its task has no number yet.</summary>
    public string StepSourceId { get; init; } = string.Empty;

    public bool HasStepSourceId => StepSourceId.Length > 0;

    /// <summary>The row is a focused step of the running session: its "↳ task · ● label · 142b ▾" line shows (also in Compact).</summary>
    public bool IsStepRow => StepSourceTitle.Length > 0;

    // ---- Today's sub-line (round 2, owner fix after 0.1.132; boards B-PC-Idle, B-PC-Session) ----
    // Every row on Today reads its details on one indented line under the title: a step "↳ <task> · ● <label> · 142b", a task
    // "● <label> · 25 min" (or its own line: "Finished 10:05 AM", "3:00 PM · 10 min before"). A part that is missing is left out with
    // its dot. Only Today draws it (TaskRowView, TodayPageScope); the Tasks page keeps its detail line.

    /// <summary>Today's line, first part: "↳ " and the step's task (shortened); empty on task rows.</summary>
    public string TodayParent => IsStepRow ? "↳ " + StepSourceTitle : string.Empty;

    public bool HasTodayParent => TodayParent.Length > 0;

    /// <summary>Today's line: the label's name (after its dot); a step's task's label on a step row.</summary>
    public string TodayLabel => (IsStepRow ? StepSourceLabel : CategoryName) ?? string.Empty;

    public bool HasTodayLabel => !string.IsNullOrWhiteSpace(TodayLabel);

    /// <summary>The label's colour for Today's line.</summary>
    public IBrush TodayLabelBrush => IsStepRow ? StepSourceBrush : CategoryBrush;

    /// <summary>Today's line draws the label's dot, except on a task row with By the check box (its dot is left of the check box then).</summary>
    public bool ShowsTodayLabelDot => IsStepRow || !ShowsDotByCheckBox;

    /// <summary>Today's line, last part: a step's ID ("142b"), else the row's own line (time limit, steps left, finished, reminder).</summary>
    public string TodayTail => IsStepRow ? StepSourceId : SubText;

    public bool HasTodayTail => TodayTail.Length > 0;

    /// <summary>The dot between the task and the label.</summary>
    public bool ShowsTodayDotAfterParent => HasTodayParent && (HasTodayLabel || HasTodayTail);

    /// <summary>The dot between the label and the last part.</summary>
    public bool ShowsTodayDotBeforeTail => HasTodayLabel && HasTodayTail;

    /// <summary>What Today's line must still warn about: the amber "Overdue 3 d" pill and the sync-problem cloud.</summary>
    public IReadOnlyList<TaskRowBit> TodayFlags => Bits.Where(bit => bit.IsAmber || bit.OpensConflict).ToList();

    public bool HasTodayFlags => Bits.Any(bit => bit.IsAmber || bit.OpensConflict);

    /// <summary>Today's line shows (any part of it).</summary>
    public bool HasTodayLine => HasTodayParent || HasTodayLabel || HasTodayTail || HasTodayFlags;

    /// <summary>Today's line as words, e.g. "↳ Electron App · ● ePT · 142b" (its accessible name; the checks read it).</summary>
    public string TodayLineText
    {
        get
        {
            var parts = new List<string>(3);
            if (HasTodayParent)
            {
                parts.Add(TodayParent);
            }

            if (HasTodayLabel)
            {
                parts.Add("● " + TodayLabel);
            }

            if (HasTodayTail)
            {
                parts.Add(TodayTail);
            }

            // Every row's line is drawn after the ↳ icon (owner 2026-11-23); a step's part already starts with it.
            string line = string.Join(" · ", parts);
            return HasTodayParent || line.Length == 0 ? line : "↳ " + line;
        }
    }

    /// <summary>Makes the step list (▾ on a step's line): its task's steps, tick, bring into focus, add a step. Null where there is none.</summary>
    public Func<StepListViewModel?>? StepList { get; init; }

    /// <summary>Grouped view: the task's steps under its title (done folded, focused numbered, skipped, the next greyed, "+N more").</summary>
    public IReadOnlyList<SessionStepLineViewModel> StepLines { get; init; } = [];

    public bool HasStepLines => StepLines.Count > 0;

    /// <summary>
    /// Round 2 (Today's This session, brief §4.2): the running row's task's steps, all of them with their letters, done ones struck
    /// through, "done" / "in focus" at the right. Only Today draws them (TaskRowView, <see cref="Views.TodayPageScope"/>); empty on
    /// every other row and in the Grouped view (its step lines already show).
    /// </summary>
    public IReadOnlyList<TodayNowStepViewModel> NowSteps { get; init; } = [];

    public bool HasNowSteps => NowSteps.Count > 0;

    private string NowStepsSignature => string.Join("\u0001", NowSteps.Select(step => step.Signature));

    // What the step lines show, to tell whether a row built again draws the same.
    private string StepLinesSignature => string.Join("\u0001", StepLines.Select(line => line.Signature));

    /// <summary>Makes the task's Reminders &amp; due date menu (a task the task list holds); null for the other rows.</summary>
    public Func<ReminderMenuViewModel?>? ReminderMenu { get; init; }

    /// <summary>The sync-problem cloud's click: "Changed on both devices" for this task; null when it has no conflict.</summary>
    public Action? OpenConflict { get; init; }

    // ---- Tasks redesign 4c: a Shelf row's sub-line and its "Add to Today →" ----

    /// <summary>A click on one of its tags: the page searches that tag ("#waiting"); null where tags don't search (Today).</summary>
    public Action<string>? SearchTag { get; init; }

    /// <summary>True when a tag chip on this row can search (Tasks page rows); on Today rows the tags are plain text, not a Tab stop.</summary>
    public bool HasSearchTag => SearchTag is not null;

    /// <summary>Group by Labels and None: the bin's name on the sub-line ("To sort"), after its icon; empty for none.</summary>
    public string BinLineName { get; init; } = string.Empty;

    /// <summary>The bin's icon before <see cref="BinLineName"/> (the redesigned bin icons).</summary>
    public MaterialIconKind BinLineIcon { get; init; } = MaterialIconKind.Tray;

    public bool ShowsBinOnLine => BinLineName.Length > 0;

    /// <summary>Group by Labels: the column is the label, so the sub-line shows the bin instead of the label.</summary>
    public bool HidesLabelOnLine { get; init; }

    /// <summary>The label's dot and name on a Shelf row's sub-line (Under the task or By the check box; not in Group by Labels).</summary>
    public bool ShowsLabelOnLine => ShowsLabelChip && !HidesLabelOnLine;

    /// <summary>A Next row's "Add to Today →" (Group by Bins): queues it for today; null for none.</summary>
    public TaskRowAction? AddToToday { get; init; }

    public bool HasAddToToday => AddToToday is not null;

    /// <summary>The check box's accessible name: "Mark done: {title}".</summary>
    public string MarkDoneName => "Mark done: " + Title;

    /// <summary>A Shelf row's sub-line has something to show: its label or bin, its bits or its plain line.</summary>
    public bool HasShelfLine => ShowsLabelOnLine || ShowsBinOnLine || HasBits || HasSubText;

    /// <summary>
    /// A Shelf row's sub-line after the ↳, as one wrapping line (SPEC "Task rows"): the label's dot and name (not in Group by Labels), the
    /// bin's icon and name (Group by Labels and None), then the row bits in the app's order (time limit, steps, due or Overdue, reminders,
    /// #tags, origin, untouched, only on this PC, the sync-problem cloud), or the plain line of a row without bits.
    /// </summary>
    public IReadOnlyList<TaskRowBit> ShelfLineBits
    {
        get
        {
            var bits = new List<TaskRowBit>();
            if (ShowsLabelOnLine)
            {
                bits.Add(new TaskRowBit(CategoryName ?? string.Empty, Tip: "Label", Dot: ShowsSubLineDot ? CategoryBrush : null));
            }

            if (ShowsBinOnLine)
            {
                bits.Add(new TaskRowBit(BinLineName, BinLineIcon, "Bin", AccentIcon: true));
            }

            bits.AddRange(Bits);
            if (ShowsSubText)
            {
                bits.Add(new TaskRowBit(SubText));
            }

            return bits;
        }
    }

    /// <summary>
    /// Whether <paramref name="other"/> (the same row built again) would draw the same: then the page keeps this row's object and its
    /// control instead of drawing a new one. Its commands act on the same item, so they may be kept too.
    /// </summary>
    public bool ShowsSameAs(TaskListRowViewModel other)
    {
        return Key == other.Key && Title == other.Title && SubText == other.SubText && Number == other.Number && IsNow == other.IsNow
            && IsTicked == other.IsTicked && CategoryId == other.CategoryId && CategoryName == other.CategoryName
            && CategoryColor == other.CategoryColor && StatusTag == other.StatusTag && DueOn == other.DueOn && SortTime == other.SortTime
            && HasToggle == other.HasToggle && CanLabel == other.CanLabel && IsQueued == other.IsQueued
            && NumberText == other.NumberText && Bits.SequenceEqual(other.Bits) && IsHighlighted == other.IsHighlighted
            && TimeText == other.TimeText && CanDrag == other.CanDrag && LabelStyle == other.LabelStyle
            && StepLetter == other.StepLetter && StepSourceTitle == other.StepSourceTitle && StepSourceLabel == other.StepSourceLabel
            && StepSourceId == other.StepSourceId && StepLinesSignature == other.StepLinesSignature
            && NowStepsSignature == other.NowStepsSignature
            && TaskRowAction.SameAs(LeftAction, other.LeftAction) && TaskRowAction.SameAs(RightAction, other.RightAction)
            && BinLineName == other.BinLineName && HidesLabelOnLine == other.HidesLabelOnLine
            && TaskRowAction.SameAs(AddToToday, other.AddToToday) && (SearchTag is null) == (other.SearchTag is null);
    }

    /// <summary>The same row (same item, commands and menus) with another plain detail line and no number, for a second list (Reminders due today).</summary>
    public TaskListRowViewModel WithSubText(string subText)
    {
        return new TaskListRowViewModel(Key, Title, subText, _select, 0, false, _toggle, IsTicked, _menu, _labelMenu)
        {
            CategoryId = CategoryId,
            CategoryName = CategoryName,
            CategoryColor = CategoryColor,
            CategoryBrush = CategoryBrush,
            LabelStyle = LabelStyle,
            StatusTag = StatusTag,
            SortTime = SortTime,
            DueOn = DueOn,
            IsQueued = IsQueued,
            NumberText = NumberText,
            IsHighlighted = IsHighlighted,
            IsPicked = IsPicked,
            Finishes = Finishes,
            SelectionMenu = SelectionMenu,
            ReminderMenu = ReminderMenu,
            OpenConflict = OpenConflict,
            SearchTag = SearchTag,
        };
    }

    // Unticking acts at once. Ticking strikes the row through, holds it a moment, folds it away and then ticks it in the store, so
    // the rows below move up smoothly; ticking the same task again before that (this row or one rebuilt for it) takes it back and
    // nothing is stored. The wait is the page's (Finishes), keyed by the task, so quitting stores it instead of losing it.
    private async Task ToggleAsync()
    {
        if (_toggle is null)
        {
            return;
        }

        if (IsTicked || Finishes is null)
        {
            await _toggle();
            return;
        }

        // The page's queue strikes, folds and resets every row of this task (this one, a rebuilt one, the Today page's).
        if (!Finishes.Cancel(Key))
        {
            await Finishes.RunAsync(Key, _toggle, FinishHold, Motion.Current?.Scale(FinishFold) ?? FinishFold);
        }
    }
}
