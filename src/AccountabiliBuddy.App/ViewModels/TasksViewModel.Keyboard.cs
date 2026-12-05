using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Tasks;

namespace AccountabiliBuddy.App.ViewModels;

// The keyboard map's page side (spec 03 §E, Implementation Notes 13k): which menu Del / F2 / H act through, Ctrl+G's go to a task by
// its ID, Ctrl+Z, and the page's part of Esc. The keys themselves are read by Services/TaskShortcuts (the window) and the rows.
public sealed partial class TasksViewModel
{
    /// <summary>Ctrl+G found a task on the Shelf: the Tasks page puts the keyboard on its row (after the page shows it).</summary>
    public event EventHandler<TaskRowKey>? FocusRowRequested;

    /// <summary>Ctrl+G found a task of Today's sections (round 2 R3): the Today page puts the keyboard on its row.</summary>
    public event EventHandler<TaskRowKey>? FocusTodayRowRequested;

    /// <summary>
    /// The menu a key acts through (Del, F2, H): the selection's bulk menu when two or more rows are picked; else the one picked row's,
    /// the row with the keyboard (<paramref name="focused"/>), or the open task's (only where it shows: <paramref name="onTasksPage"/>).
    /// A key runs the entry the menu shows, so it follows exactly the menus' rules (a running session's own tasks included). Empty when
    /// nothing is targeted.
    /// </summary>
    internal IReadOnlyList<TaskMenuEntry> ShortcutMenu(TaskListRowViewModel? focused, bool onTasksPage)
    {
        // Tasks redesign 8a: on the Tasks page the keys act through the right-click menu's entries (Del deletes at once with Undo, F2 is
        // Rename or Rename one by one, H highlights them all), on the selection, else the row with the keyboard.
        if (onTasksPage && _picked.Count > 0 && _picked.All(IsShelfRow) && ContextMenuFor(_picked.ToList(), null) is { } selection)
        {
            return selection;
        }

        if (onTasksPage && _picked.Count == 0 && focused is not null && IsShelfRow(focused.Key) && ContextMenuFor([focused.Key], null) is { } row)
        {
            return row;
        }

        if (_picked.Count >= 2)
        {
            return SelectionMenu();
        }

        if (_picked.Count == 1)
        {
            return MenuFor(_picked.First());
        }

        if (focused is not null)
        {
            return focused.BuildContextMenu();
        }

        return IsDetailOpen && onTasksPage != IsEditorOnToday && _selectedKey is TaskRowKey open ? MenuFor(open) : [];
    }

    /// <summary>Ctrl+Z: the toast's Undo, else the newest of the last 10 task actions. False when there was nothing to undo.</summary>
    public Task<bool> UndoLatestAsync() => Toasts.UndoLatestAsync();

    /// <summary>
    /// Esc on the page when nothing inside it took the key: the selection clears first, then the open task closes (only where it shows,
    /// <paramref name="onTasksPage"/>). False when neither applied.
    /// </summary>
    public bool Escape(bool onTasksPage)
    {
        if (ClearSelection())
        {
            return true;
        }

        if (onTasksPage && _draft is not null)
        {
            CancelDraft();
            return true;
        }

        if (IsDetailOpen && onTasksPage != IsEditorOnToday)
        {
            CloseDetailCommand.Execute(null);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Ctrl+G: finds the task with this ID ("142", or "142b" for its step). On the Shelf: the Tasks page shows (and the Shelf, if hidden
    /// during a session), its column unfolds, the task opens and its row takes the keyboard. In Today's sections (This session, Queued,
    /// Reminders due today, Finished today; round 2 R3): the Today page shows, the section unfolds and the row takes the keyboard (Enter
    /// opens it on Tasks). Null when found; otherwise what to say ("No task 142"). Only tasks the pages list are found (the Shelf's
    /// view may leave one out: it says so).
    /// </summary>
    public string? GoToTask(string reference)
    {
        string text = reference.Trim().TrimStart('#').ToLowerInvariant();
        if (!TaskSearch.IsId(text))
        {
            return "Type a task ID, like 142 or 142b";
        }

        if (_store is null)
        {
            return "Task IDs come with the task list";
        }

        Guid id;
        if (TaskSearch.FindByNumber(_store.Lists.Tasks.Select(item => item.Task), text).FirstOrDefault() is { } hit)
        {
            id = hit.Task.Id;
        }
        else if (HeldTaskNumbered(text) is Guid held)
        {
            id = held;
        }
        else
        {
            return "No task " + text;
        }

        if (FindRow(id) is not var (panel, section, row))
        {
            return text + " isn't shown in the current view";
        }

        Reveal(panel, section);
        ClearSelection();
        if (ReferenceEquals(panel, TodayTabPanel))
        {
            OpenTodayRequested?.Invoke(this, EventArgs.Empty);
            FocusTodayRowRequested?.Invoke(this, row.Key);
            return null;
        }

        if (row.OwnerKey is TaskRowKey owner)
        {
            if (!(IsDetailOpen && _selectedKey == owner))
            {
                OpenOwner(owner);
            }
        }
        else
        {
            SelectRow(row);
        }

        // From another page the window switches to Tasks first (the popup opens there); the row takes the keyboard once the page shows it.
        ShowEditorOn(onTasks: true);
        FocusRowRequested?.Invoke(this, row.Key);
        return null;
    }

    // The row the pages list for this task: the Shelf first (a Shelf task with a reminder due today is also listed under Today's Reminders
    // due today). The task's own row: in a running session's Quiet view too, where its focused steps sit under it (AB fixes #50). Session
    // rows are keyed by their session key, so the match is by the task's id.
    private (TaskSectionsPanelViewModel Panel, TaskSectionViewModel Section, TaskListRowViewModel Row)? FindRow(Guid id)
    {
        foreach (TaskSectionsPanelViewModel panel in new[] { Shelf.Panel, TodayTabPanel })
        {
            foreach (TaskSectionViewModel section in panel.Sections)
            {
                TaskListRowViewModel? row = section.Rows.FirstOrDefault(candidate => candidate.Id == id && candidate.OwnerKey is null)
                    ?? section.Rows.FirstOrDefault(candidate => candidate.OwnerKey?.Id == id);
                if (row is not null)
                {
                    return (panel, section, row);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The add toast's click: scrolls to the task, unfolds its section or rail and puts the keyboard on its row (no editor, no selection).
    /// <see cref="TaskJumpOutcome.Hidden"/> when the current view leaves it out (a search, a filter, the hidden Shelf, another label
    /// page), <see cref="TaskJumpOutcome.Gone"/> when it is no longer there. Changes no setting and no saved view.
    /// </summary>
    public TaskJumpOutcome GoToTaskById(Guid id)
    {
        if (!IsLiveTask(id))
        {
            return TaskJumpOutcome.Gone;
        }

        if (FindRow(id) is not var (panel, section, row) || IsHiddenByPage(panel, section))
        {
            return TaskJumpOutcome.Hidden;
        }

        JumpTo(panel, section, row);
        return TaskJumpOutcome.Jumped;
    }

    /// <summary>
    /// The toast's "Show": clears the search and the Search filters, shows the Shelf the way Show the Shelf (Ctrl+\) does (until the user
    /// leaves Tasks), unfolds the rail, turns to the label page, then jumps. Never touches Hide the Shelf, Compact, Quiet / Grouped or a
    /// saved view, so <see cref="TaskJumpOutcome.Hidden"/> is still possible (a bin or label the view itself leaves out).
    /// </summary>
    public TaskJumpOutcome ShowAndGoToTask(Guid id)
    {
        if (!IsLiveTask(id))
        {
            return TaskJumpOutcome.Gone;
        }

        if (Shelf.IsSearching)
        {
            Shelf.SearchText = string.Empty;
        }

        if (Shelf.HasSearchFilters)
        {
            Shelf.SearchFilters = TaskSearchFilters.Default;
        }

        if (_shelf.Show())
        {
            ShelfVisibilityChanged();
        }

        // The rows are rebuilt now, not at the queued refresh.
        Refresh();
        if (FindRow(id) is not var (panel, section, row))
        {
            return TaskJumpOutcome.Hidden;
        }

        JumpTo(panel, section, row);
        return TaskJumpOutcome.Jumped;
    }

    // A running session's task has no list copy (the session holds it), so its number is the one its row shows (the one last read): the
    // task with that number in the running checklist, when its step letter, if any, names one of its steps. Null when there is none.
    private Guid? HeldTaskNumbered(string text)
    {
        int digits = text.TakeWhile(char.IsAsciiDigit).Count();
        if (!int.TryParse(text.AsSpan(0, digits), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int number))
        {
            return null;
        }

        string letters = text[digits..];
        foreach ((Guid id, int known) in _knownNumbers)
        {
            if (known != number || !_tasks.IsInRunningChecklist(id))
            {
                continue;
            }

            SessionTask? task = _tasks.Current.Tasks.FirstOrDefault(candidate => candidate.Id == id);
            if (letters.Length == 0 || (task is not null && TaskStepLetters.IndexOf(letters) is int step && step < task.Subtasks.Count))
            {
                return id;
            }
        }

        return null;
    }

    private bool IsLiveTask(Guid id)
    {
        // A task a running session took has no list copy any more (it is held with the session): it lives in the checklist.
        return _store is not null && (_store.Lists.Tasks.Any(item => item.Id == id && item.Task.IsLive) || _tasks.IsInChecklist(id));
    }

    // The Shelf's columns are not on screen (hidden during a session) or the task's column is on another page of them.
    private bool IsHiddenByPage(TaskSectionsPanelViewModel panel, TaskSectionViewModel section)
    {
        if (!ReferenceEquals(panel, Shelf.Panel))
        {
            return false;
        }

        int page = Shelf.Pager.PageOfKey(section.Key);
        return !ShowsShelfColumns || (page >= 0 && page != Shelf.Pager.PageIndex);
    }

    // Unfolds, turns to the column's page and puts the keyboard on the row; the page switches to Tasks (or Today) first when it is elsewhere.
    private void JumpTo(TaskSectionsPanelViewModel panel, TaskSectionViewModel section, TaskListRowViewModel row)
    {
        Reveal(panel, section);
        if (ReferenceEquals(panel, TodayTabPanel))
        {
            OpenTodayRequested?.Invoke(this, EventArgs.Empty);
            FocusTodayRowRequested?.Invoke(this, row.Key);
            return;
        }

        OpenRequested?.Invoke(this, EventArgs.Empty);
        // An unfolded rail changes how the columns split into pages only at the next layout pass: the page is turned (and the row asked for)
        // after it, from the pager's page sizes as the panel then measured them.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            int page = Shelf.Pager.PageOfKey(section.Key);
            if (page >= 0)
            {
                Shelf.Pager.GoToPage(page);
            }

            FocusRowRequested?.Invoke(this, row.Key);
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    // The Shelf shows (hidden during a session: Ctrl+G shows it, as Show the Shelf does), and the section is unfolded.
    private void Reveal(TaskSectionsPanelViewModel panel, TaskSectionViewModel section)
    {
        if (ReferenceEquals(panel, Shelf.Panel) && _shelf.Show())
        {
            ShelfVisibilityChanged();
        }

        if (!section.IsOpen)
        {
            panel.Toggle(section);
        }
    }
}
