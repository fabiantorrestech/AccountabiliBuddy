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

    /// <summary>The tasks to offer (id, title, steps' progress); none hides the card. The rows are made again only when they changed.</summary>
    public void Show(IReadOnlyList<(Guid Id, string Title, string? Detail)> tasks)
    {
        string shown = string.Join("\n", tasks.Select(task => $"{task.Id:N} {task.Detail} {task.Title}"));
        if (shown != _shown)
        {
            _shown = shown;
            Tasks.Clear();
            foreach ((Guid id, string title, string? detail) in tasks)
            {
                Tasks.Add(new FromLastSessionTaskViewModel(id, title, detail, _addAgain));
            }
        }

        Text = tasks.Count == 1 ? "1 unfinished task is back in Next." : $"{tasks.Count} unfinished tasks are back in Next.";
        IsVisible = tasks.Count > 0;
    }

    [RelayCommand]
    private Task Dismiss() => _dismiss();
}
