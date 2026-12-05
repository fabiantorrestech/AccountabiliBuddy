using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AccountabiliBuddy.App.ViewModels;

/// <summary>
/// AB fixes #51: "From last session" on Today's This session before the next session starts: the tasks the last session left open, sent
/// back to Next as the same tasks. "Add again" moves one into This session through the session's cap; × dismisses the card (the tasks stay
/// in Next). It goes by itself once its tasks are moved, ticked or deleted, and when a session starts.
/// </summary>
public sealed partial class FromLastSessionViewModel : ObservableObject
{
    /// <summary>The most tasks the card lists; the rest are "N more in Next".</summary>
    public const int MaxShown = 3;

    private readonly Func<Guid, Task> _addAgain;
    private readonly Func<Task> _dismiss;
    private string _shown = string.Empty;

    public FromLastSessionViewModel(Func<Guid, Task> addAgain, Func<Task> dismiss)
    {
        _addAgain = addAgain;
        _dismiss = dismiss;
    }

    public ObservableCollection<FromLastSessionTaskViewModel> Tasks { get; } = [];

    [ObservableProperty]
    public partial bool IsVisible { get; set; }

    /// <summary>"2 unfinished tasks are back in Next."</summary>
    [ObservableProperty]
    public partial string Text { get; set; } = string.Empty;

    /// <summary>"2 more in Next" past the first <see cref="MaxShown"/>; empty for none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMore))]
    public partial string MoreText { get; set; } = string.Empty;

    public bool HasMore => MoreText.Length > 0;

    /// <summary>The tasks to offer (id, title, steps' progress); none hides the card. The rows are made again only when they changed.</summary>
    public void Show(IReadOnlyList<(Guid Id, string Title, string? Detail)> tasks)
    {
        var listed = tasks.Take(MaxShown).ToList();
        string shown = string.Join("\n", listed.Select(task => $"{task.Id:N} {task.Detail} {task.Title}"));
        if (shown != _shown)
        {
            _shown = shown;
            Tasks.Clear();
            foreach ((Guid id, string title, string? detail) in listed)
            {
                Tasks.Add(new FromLastSessionTaskViewModel(id, title, detail, _addAgain));
            }
        }

        MoreText = tasks.Count > MaxShown ? $"{tasks.Count - MaxShown} more in Next" : string.Empty;
        Text = tasks.Count == 1 ? "1 unfinished task is back in Next." : $"{tasks.Count} unfinished tasks are back in Next.";
        IsVisible = tasks.Count > 0;
    }

    [RelayCommand]
    private Task Dismiss() => _dismiss();
}
