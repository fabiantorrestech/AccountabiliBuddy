using AccountabiliBuddy.App.Services.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AccountabiliBuddy.App.ViewModels;

/// <summary>
/// The page bar under the Shelf's columns (round 2 PG1, owner 2026-11-14: "when we have more labels than what can fit on the page, let's
/// page them"). It knows the columns (their keys, in order) and how many fit one page (the panel reports that from its width), keeps the
/// column the page was turned to (<see cref="FirstIndex"/>, so a resize keeps that column in view) and remembers it per grouping for the
/// session: this PC, in memory only, never synced or stored. The numbers are <see cref="TaskColumnPaging"/>'s.
/// </summary>
public sealed partial class ColumnPagerViewModel : ObservableObject
{
    private readonly Dictionary<string, int> _firstByGrouping = new(StringComparer.Ordinal);
    private IReadOnlyList<string> _keys = [];
    private string _grouping = string.Empty;
    private string? _revealKey;
    private int _perPage = 1;

    // Tasks redesign 8b.45: while a stack is dragged the count a page holds stays as it was; what the panel measures meanwhile waits here.
    private bool _isFrozen;
    private int? _waitingPerPage;

    // 0.1.154: Group by Labels' pages differ in size once columns are folded (the panel reports them); null pages evenly by _perPage.
    private IReadOnlyList<int>? _pageSizes;
    private IReadOnlyList<int>? _waitingPageSizes;
    private bool _hasWaitingPageSizes;

    public ColumnPagerViewModel()
    {
        PreviousCommand = new RelayCommand(() => Step(-1), () => PageIndex > 0);
        NextCommand = new RelayCommand(() => Step(1), () => PageIndex < PageCount - 1);
        Dots = [];
    }

    public IRelayCommand PreviousCommand { get; }

    public IRelayCommand NextCommand { get; }

    /// <summary>The column the page was turned to: the page holding it shows (the panel reads this).</summary>
    [ObservableProperty]
    public partial int FirstIndex { get; set; }

    public int ColumnCount => _keys.Count;

    /// <summary>How many columns fit a page; the panel writes it as it measures.</summary>
    public int PerPage
    {
        get => _perPage;
        set => SetPerPage(value);
    }

    /// <summary>The width of one column slot as the panel last laid them out (Tasks redesign 4c: the Labels view's bands span their columns).</summary>
    [ObservableProperty]
    public partial double ColumnWidth { get; set; }

    /// <summary>
    /// 0.1.154: each page's column count when the pages differ in size (Group by Labels with folded columns; the panel writes it as it
    /// measures); null when every page holds <see cref="PerPage"/>.
    /// </summary>
    public IReadOnlyList<int>? PageSizes
    {
        get => _pageSizes;
        set => SetPageSizes(value);
    }

    /// <summary>The widths of the page's columns as the panel last drew them, left to right (the Labels view's bands span them).</summary>
    [ObservableProperty]
    public partial IReadOnlyList<double> SlotWidths { get; set; } = [];

    /// <summary>How far the page's columns start from the left (all rails: the panel's right end); the bands follow it.</summary>
    [ObservableProperty]
    public partial double LeadingOffset { get; set; }

    public int PageCount => Sizes is { } sizes ? sizes.Count : TaskColumnPaging.PageCount(_keys.Count, _perPage);

    /// <summary>The page showing now, 0-based.</summary>
    public int PageIndex => PageOf(FirstIndex);

    // The page sizes in force: the panel's when they cover exactly the columns now shown (a rebuild may be a layout pass ahead of them).
    private IReadOnlyList<int>? Sizes => _pageSizes is { Count: > 0 } sizes && sizes.Sum() == _keys.Count ? sizes : null;

    private int PageOf(int index) => Sizes is { } sizes
        ? TaskColumnPaging.PageOfIndex(sizes, Math.Clamp(index, 0, Math.Max(0, _keys.Count - 1)))
        : TaskColumnPaging.PageOf(index, _keys.Count, _perPage);

    private int FirstOf(int page) => Sizes is { } sizes
        ? TaskColumnPaging.StartOfPage(sizes, page)
        : TaskColumnPaging.FirstOfPage(page, _keys.Count, _perPage);

    /// <summary>The columns do not all fit: the bar shows.</summary>
    public bool HasPages => PageCount > 1;

    public bool ShowDots => HasPages && !TaskColumnPaging.UsesCount(PageCount);

    public bool ShowCount => HasPages && TaskColumnPaging.UsesCount(PageCount);

    /// <summary>"2 / 9".</summary>
    public string CountText => $"{PageIndex + 1} / {PageCount}";

    /// <summary>"Page 2 of 4", for the bar's accessible name.</summary>
    public string SummaryText => $"Page {PageIndex + 1} of {PageCount}";

    [ObservableProperty]
    public partial IReadOnlyList<ColumnPagerDotViewModel> Dots { get; set; }

    /// <summary>The columns of the page showing now, in order.</summary>
    public IReadOnlyList<string> KeysOnPage => PageKeys(PageIndex);

    /// <summary>The columns of page <paramref name="page"/>, in order (the stored order; Group by Labels draws a page's rails at its right).</summary>
    public IReadOnlyList<string> PageKeys(int page)
    {
        if (Sizes is { } sizes)
        {
            int index = Math.Clamp(page, 0, sizes.Count - 1);
            return _keys.Skip(TaskColumnPaging.StartOfPage(sizes, index)).Take(sizes[index]).ToList();
        }

        int first = TaskColumnPaging.FirstOfPage(page, _keys.Count, _perPage);
        return _keys.Skip(first).Take(_perPage).ToList();
    }

    /// <summary>
    /// The columns now shown (after the page was rebuilt): <paramref name="grouping"/> is the Group by ("bins", "label", "tag", "none").
    /// A new grouping finds the page last left in it; a column asked for by <see cref="Reveal"/> is paged to.
    /// </summary>
    public void Use(string grouping, IReadOnlyList<string> keys)
    {
        _keys = keys;
        int first = FirstIndex;
        if (!string.Equals(grouping, _grouping, StringComparison.Ordinal))
        {
            _grouping = grouping;
            first = _firstByGrouping.GetValueOrDefault(grouping);
        }

        if (_revealKey is not null)
        {
            int at = keys.ToList().IndexOf(_revealKey);
            if (at >= 0)
            {
                first = FirstOf(PageOf(at));
            }

            _revealKey = null;
        }

        SetFirst(Math.Clamp(first, 0, Math.Max(0, keys.Count - 1)));
        Refresh();
    }

    /// <summary>
    /// Tasks redesign 8b.45-8b.47: while true (a stack is being dragged) the columns a page holds don't change, so the page and the column
    /// under the pointer stay put; only a page turn moves them. Set back to false, the count the panel measured meanwhile applies.
    /// </summary>
    public bool IsFrozen
    {
        get => _isFrozen;
        set
        {
            if (_isFrozen == value)
            {
                return;
            }

            _isFrozen = value;
            if (!value && _waitingPerPage is int waiting)
            {
                _waitingPerPage = null;
                SetPerPage(waiting);
            }

            if (!value && _hasWaitingPageSizes)
            {
                _hasWaitingPageSizes = false;
                SetPageSizes(_waitingPageSizes);
                _waitingPageSizes = null;
            }
        }
    }

    /// <summary>The panel measured: this many columns fit a page now.</summary>
    public void SetPerPage(int perPage)
    {
        perPage = Math.Max(1, perPage);
        if (_isFrozen)
        {
            _waitingPerPage = perPage == _perPage ? null : perPage;
            return;
        }

        if (perPage == _perPage)
        {
            return;
        }

        _perPage = perPage;
        Refresh();
    }

    // The panel measured the pages (Group by Labels): kept like PerPage, and held while frozen.
    private void SetPageSizes(IReadOnlyList<int>? sizes)
    {
        bool same = sizes is null ? _pageSizes is null : _pageSizes is not null && _pageSizes.SequenceEqual(sizes);
        if (_isFrozen)
        {
            _hasWaitingPageSizes = !same;
            _waitingPageSizes = same ? null : sizes;
            return;
        }

        if (same)
        {
            return;
        }

        _pageSizes = sizes;
        Refresh();
    }

    /// <summary>The next <see cref="Use"/> turns to the page holding the column <paramref name="key"/> (it moved across a page edge).</summary>
    public void Reveal(string key) => _revealKey = key;

    /// <summary>Turns to page <paramref name="page"/> (0-based, kept inside the pages); false when it is the page showing.</summary>
    public bool GoToPage(int page)
    {
        int target = Math.Clamp(page, 0, PageCount - 1);
        if (target == PageIndex)
        {
            return false;
        }

        SetFirst(FirstOf(target));
        Refresh();
        return true;
    }

    /// <summary>One page on (1) or back (-1); false at an end.</summary>
    public bool Step(int delta) => GoToPage(PageIndex + delta);

    /// <summary>The page that holds the column <paramref name="key"/>, or -1.</summary>
    public int PageOfKey(string key)
    {
        int at = _keys.ToList().IndexOf(key);
        return at < 0 ? -1 : PageOf(at);
    }

    private void SetFirst(int first)
    {
        FirstIndex = first;
        if (_grouping.Length > 0)
        {
            _firstByGrouping[_grouping] = first;
        }
    }

    private void Refresh()
    {
        Services.TickDiag.Count("pager refresh");
        OnPropertyChanged(nameof(ColumnCount));
        OnPropertyChanged(nameof(PerPage));
        OnPropertyChanged(nameof(PageCount));
        OnPropertyChanged(nameof(PageIndex));
        OnPropertyChanged(nameof(HasPages));
        OnPropertyChanged(nameof(ShowDots));
        OnPropertyChanged(nameof(ShowCount));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(KeysOnPage));
        int current = PageIndex;
        Dots = HasPages && !TaskColumnPaging.UsesCount(PageCount)
            ? Enumerable.Range(0, PageCount).Select(page => new ColumnPagerDotViewModel(page == current, $"Page {page + 1}", new RelayCommand(() => GoToPage(page)))).ToList()
            : [];
        PreviousCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
    }
}

/// <summary>One dot of the page bar: a tap turns to its page.</summary>
public sealed record ColumnPagerDotViewModel(bool IsCurrent, string Tip, IRelayCommand Command);
