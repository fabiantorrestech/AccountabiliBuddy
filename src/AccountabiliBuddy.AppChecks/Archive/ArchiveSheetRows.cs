using AccountabiliBuddy.App.ViewModels;

namespace AccountabiliBuddy.AppChecks.Archive;

/// <summary>
/// The Archive checks were written when the Archive was one flat list (<c>Items</c>, <c>RecentlyDeleted</c>, <c>SummaryText</c>). Since the Archive
/// sheet (Tasks redesign item 6, ADR 94, 24d97931) it is three columns; these read the same lines out of them, so a check asks what it asked before.
/// </summary>
internal static class ArchiveSheetRows
{
    /// <summary>The task and step lines of the Unfinished column, then the Done column.</summary>
    public static List<NotebookItemViewModel> TaskLines(this NotebookViewModel notebook)
    {
        return notebook.UnfinishedColumn.Rows.Concat(notebook.DoneColumn.Rows).OfType<NotebookItemViewModel>().ToList();
    }

    /// <summary>The lines of the Recently deleted column.</summary>
    public static List<RecentlyDeletedRowViewModel> DeletedLines(this NotebookViewModel notebook)
    {
        return notebook.DeletedColumn.Rows.OfType<RecentlyDeletedRowViewModel>().ToList();
    }
}
