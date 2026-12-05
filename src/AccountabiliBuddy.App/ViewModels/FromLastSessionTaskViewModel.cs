using CommunityToolkit.Mvvm.Input;

namespace AccountabiliBuddy.App.ViewModels;

/// <summary>
/// One task of "From last session" (AB fixes #51): its title, its steps' progress ("1 of 2 steps done") and "Add again", which moves the
/// same task from Next into This session through the session's cap.
/// </summary>
public sealed class FromLastSessionTaskViewModel
{
    public FromLastSessionTaskViewModel(Guid id, string title, string? detail, Func<Guid, Task> addAgain)
    {
        Id = id;
        Title = title;
        Detail = detail;
        AddAgainCommand = new AsyncRelayCommand(() => addAgain(id));
    }

    public Guid Id { get; }

    public string Title { get; }

    /// <summary>"1 of 2 steps done", or null for a task without steps.</summary>
    public string? Detail { get; }

    public bool HasDetail => Detail is not null;

    public IAsyncRelayCommand AddAgainCommand { get; }
}
