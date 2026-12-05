using AccountabiliBuddy.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace AccountabiliBuddy.App.Views;

public partial class SettingsView : UserControl
{
    private static readonly FilePickerFileType WaveFiles = new("Sound (.wav)") { Patterns = new[] { "*.wav" } };

    public SettingsView()
    {
        InitializeComponent();
        // Settings save on change: a typed field commits when it loses focus, and Enter ends the edit the same way.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter && e.Source is TextBox { AcceptsReturn: false } box)
            {
                Avalonia.Data.BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty)?.UpdateSource();
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is SettingsViewModel viewModel)
            {
                viewModel.PickSoundFile = PickSoundFileAsync;
                viewModel.PickNoiseFolder = PickNoiseFolderAsync;
                viewModel.RevealRequested += (_, area) => Avalonia.Threading.Dispatcher.UIThread.Post(() => Reveal(area), Avalonia.Threading.DispatcherPriority.Background);
                viewModel.PropertyChanged += (_, e) =>
                {
                    // Another row: start at its top (one scroll viewer holds every row's cards, so its offset would carry over).
                    if (e.PropertyName == nameof(SettingsViewModel.SelectedRowIndex))
                    {
                        SectionsScroller.Offset = default;
                    }
                };
            }
        };
    }

    // A link row's target group: the visible control with that search area name, brought to the top of the page once it is laid out.
    private void Reveal(string area)
    {
        Control? group = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(this).OfType<Control>()
            .FirstOrDefault(control => control.IsEffectivelyVisible && Services.Search.SearchArea.GetName(control) == area);
        group?.BringIntoView();
    }

    private async Task<string?> PickSoundFileAsync()
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
        {
            return null;
        }

        IReadOnlyList<IStorageFile> files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a sound",
            AllowMultiple = false,
            FileTypeFilter = new[] { WaveFiles },
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickNoiseFolderAsync()
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return null;
        }

        IReadOnlyList<IStorageFolder> folders = await topLevel.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = "Folder of noise sounds", AllowMultiple = false });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    // "Name to say for …": saved when its box loses focus too, not only half a second after the last key.
    private void OnHeadphoneNicknameLostFocus(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: HeadphoneChoiceViewModel device })
        {
            device.CommitNickname();
        }
    }
}
