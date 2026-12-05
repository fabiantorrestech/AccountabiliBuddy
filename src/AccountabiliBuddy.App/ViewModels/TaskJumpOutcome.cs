namespace AccountabiliBuddy.App.ViewModels;

/// <summary>How a jump to a task (the add toast's click, and its "Show") ended.</summary>
public enum TaskJumpOutcome
{
    /// <summary>The page scrolled to the task's row and the keyboard is on it.</summary>
    Jumped,

    /// <summary>The current view leaves the task out (a search, a filter, the hidden Shelf, another label page).</summary>
    Hidden,

    /// <summary>The task is no longer there (undone or deleted before the click).</summary>
    Gone,
}
