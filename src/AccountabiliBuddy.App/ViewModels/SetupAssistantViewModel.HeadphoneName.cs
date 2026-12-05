using AccountabiliBuddy.App.Services;
using CommunityToolkit.Mvvm.Input;

namespace AccountabiliBuddy.App.ViewModels;

/// <summary>
/// The setup assistant's "Say the headphones' name first" page (item 40; a new feature for upgraded installs with headphone auto-play
/// set up): Turn it on switches it on for the active mode; Next counts as answered on this PC, so it isn't offered again.
/// </summary>
public sealed partial class SetupAssistantViewModel
{
    /// <summary>"Play when headphones connect"; null where it isn't available.</summary>
    public HeadphoneAutoPlayService? Headphones { get; init; }

    public bool IsHeadphoneName => Step == AssistantStep.HeadphoneName;

    public bool IsHeadphoneNameOn => Headphones?.Current.AnnounceName == true;

    public string HeadphoneNameButtonText => IsHeadphoneNameOn ? "On" : "Turn it on";

    [RelayCommand(CanExecute = nameof(CanTurnOnHeadphoneName))]
    private async Task TurnOnHeadphoneNameAsync()
    {
        if (Headphones is not { } headphones || headphones.Current.AnnounceName)
        {
            return;
        }

        await headphones.SaveAsync(headphones.Current with { AnnounceName = true });
        OnPropertyChanged(nameof(IsHeadphoneNameOn));
        OnPropertyChanged(nameof(HeadphoneNameButtonText));
        TurnOnHeadphoneNameCommand.NotifyCanExecuteChanged();
    }

    private bool CanTurnOnHeadphoneName() => Headphones is not null && !IsHeadphoneNameOn;

    private async Task FinishHeadphoneNameStepAsync()
    {
        if (SkipFeature is not null)
        {
            await SkipFeature(Services.Setup.SetupFeatures.HeadphoneNameId);
        }
    }
}
