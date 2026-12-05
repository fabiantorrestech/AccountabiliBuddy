using AccountabiliBuddy.Core.Domain;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AccountabiliBuddy.App.ViewModels;

/// <summary>
/// One paired Bluetooth device in Settings → Noise player, ticked when it starts the noise, with the name to say for it when "Say the
/// headphones' name first" is on (item 40).
/// </summary>
public sealed partial class HeadphoneChoiceViewModel : ObservableObject
{
    // The name to say is saved this long after the last key (or when its box loses focus).
    private static readonly TimeSpan NicknameSaveDelay = TimeSpan.FromMilliseconds(500);

    private readonly Action _changed;
    private readonly bool _ready;
    private DispatcherTimer? _nicknameTimer;

    public HeadphoneChoiceViewModel(BluetoothAudioDevice device, bool isChosen, Action changed, string nickname = "")
    {
        Device = device;
        _changed = changed;
        SavedNickname = nickname.Trim();
        Nickname = SavedNickname;
        IsChosen = isChosen;
        _ready = true;
    }

    public BluetoothAudioDevice Device { get; }

    public string Name => Device.Name;

    /// <summary>"Name to say for Sony WH-1000XM4".</summary>
    public string NicknameLabel => $"Name to say for {Device.Name}";

    /// <summary>The name to say as saved (trimmed); empty says the device's own name.</summary>
    public string SavedNickname { get; private set; }

    [ObservableProperty]
    public partial bool IsChosen { get; set; }

    /// <summary>The name to say as typed: kept as it is while editing (a leading space or a blank box don't snap back).</summary>
    [ObservableProperty]
    public partial string Nickname { get; set; } = string.Empty;

    /// <summary>Saves the name to say now, trimmed, if it changed (its box lost focus).</summary>
    public void CommitNickname()
    {
        _nicknameTimer?.Stop();
        string trimmed = (Nickname ?? string.Empty).Trim();
        if (trimmed == SavedNickname)
        {
            return;
        }

        SavedNickname = trimmed;
        _changed();
    }

    /// <summary>Drops a pending save without committing (the row is going away).</summary>
    public void CancelPendingSave() => _nicknameTimer?.Stop();

    partial void OnIsChosenChanged(bool value) => _changed();

    partial void OnNicknameChanged(string value)
    {
        if (!_ready)
        {
            return;
        }

        if (_nicknameTimer is null)
        {
            _nicknameTimer = new DispatcherTimer { Interval = NicknameSaveDelay };
            _nicknameTimer.Tick += (_, _) => CommitNickname();
        }

        _nicknameTimer.Stop();
        _nicknameTimer.Start();
    }
}
