using System.Collections.ObjectModel;
using System.Text.Json;
using AccountabiliBuddy.App.Services;
using AccountabiliBuddy.App.Services.Sync;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Engine;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Material.Icons;

namespace AccountabiliBuddy.App.ViewModels;

/// <summary>
/// Profiles tab. Edits are kept in memory until Save, so a half-written rule never takes effect.
/// Saving applies stricter changes at once; looser ones count down first and the tab shows them as saved
/// (see <see cref="PendingChangesViewModel"/>). Editing is locked during a focus phase.
/// </summary>
public sealed partial class ProfilesViewModel : ObservableObject
{
    private readonly ConfigurationService _configuration;
    private readonly SessionController _sessions;
    private readonly OverlaySettingsService _overlays;
    private readonly ColdTurkeyService _coldTurkey;
    private readonly ExemptionDefaultsService? _exemptionDefaults;
    private readonly ReceivedDevicesService? _received;

    // Every rule id this tab already has an editor for, so rules added elsewhere can be told apart.
    private readonly HashSet<Guid> _knownRuleIds = new();

    // Every saved profile this tab has seen, so a profile added elsewhere can be told from one deleted here.
    private readonly HashSet<Guid> _knownProfileIds = new();

    // What each saved profile's editor was last filled from or saved as, by profile id (see EditKey): an editor that still
    // matches has no edit of the user's, so a change made elsewhere can replace it (PC-SYNC-4).
    private readonly Dictionary<Guid, string> _shownKeys = new();

    public ProfilesViewModel(
        ConfigurationService configuration,
        SessionController sessions,
        PendingChangesViewModel pendingChanges,
        OverlaySettingsService overlays,
        ColdTurkeyService coldTurkey,
        ReceivedDevicesService? received = null,
        ExemptionDefaultsService? exemptionDefaults = null)
    {
        _received = received;
        _exemptionDefaults = exemptionDefaults;
        _configuration = configuration;
        _sessions = sessions;
        _overlays = overlays;
        _coldTurkey = coldTurkey;
        PendingChanges = pendingChanges;

        _sessions.StateChanged += (_, _) => IsLocked = _sessions.IsEnforcing;
        IsLocked = _sessions.IsEnforcing;
        _configuration.Changed += OnConfigurationChanged;
        _overlays.Changed += OnOverlayChanged;
        _coldTurkey.Changed += (_, _) => ShowColdTurkeyBlocks();

        // Grouped by device once a phone has sent its sync file.
        if (_received is not null)
        {
            _received.Changed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(RefreshDevices);
        }

        _sessions.StateChanged += (_, _) => RefreshDevices();
        Profiles.CollectionChanged += (_, _) => RefreshDevices();
        Profiles.CollectionChanged += (_, _) => RefreshPortTargets();
        _configuration.PendingCancelled += (_, _) =>
        {
            LoadFromConfiguration();
            StatusMessage = "Looser changes cancelled.";
        };

        LoadFromConfiguration();
    }

    public PendingChangesViewModel PendingChanges { get; }

    public ObservableCollection<ProfileEditorViewModel> Profiles { get; } = new();

    /// <summary>Phones that sent a sync file, each with the profiles it has.</summary>
    public ObservableCollection<DeviceProfilesRowViewModel> LinkedDevices { get; } = new();

    /// <summary>True once a phone has sent a sync file: the list is then grouped by device, this PC first.</summary>
    [ObservableProperty]
    public partial bool HasLinkedDevices { get; set; }

    public string ThisDeviceTitle => $"{Environment.MachineName} (this PC)";

    /// <summary>E.g. "6 profiles · running: Coding".</summary>
    [ObservableProperty]
    public partial string ThisDeviceDetail { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThisDeviceArrow), nameof(ShowsProfileList))]
    public partial bool IsThisDeviceExpanded { get; set; } = true;

    public MaterialIconKind ThisDeviceArrow => IsThisDeviceExpanded ? MaterialIconKind.ChevronDown : MaterialIconKind.ChevronRight;

    /// <summary>The editable list shows when not grouped, or while this PC's group is open.</summary>
    public bool ShowsProfileList => !HasLinkedDevices || IsThisDeviceExpanded;

    partial void OnHasLinkedDevicesChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowsProfileList));
    }

    [RelayCommand]
    private void ToggleThisDevice()
    {
        IsThisDeviceExpanded = !IsThisDeviceExpanded;
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteProfileCommand))]
    public partial ProfileEditorViewModel? SelectedProfile { get; set; }

    /// <summary>Where the selected profile's ticked rules can go: the other profiles, then "New profile…".</summary>
    public ObservableCollection<PortTargetOption> PortTargets { get; } = new();

    [ObservableProperty]
    public partial PortTargetOption? SelectedPortTarget { get; set; }

    /// <summary>"New profile…" was chosen: ask whether it starts from this profile's settings or brand new.</summary>
    [ObservableProperty]
    public partial bool IsAskingNewProfileStart { get; set; }

    /// <summary>E.g. "A new profile with 3 rules from 'Coding': start from its settings, or brand new?".</summary>
    [ObservableProperty]
    public partial string NewProfilePrompt { get; set; } = string.Empty;

    // Whether the new profile's rules leave the profile they came from (Move) or stay there too (Copy).
    private bool _newProfileTakesRules;

    partial void OnSelectedProfileChanged(ProfileEditorViewModel? value)
    {
        IsAskingNewProfileStart = false;
        RefreshPortTargets();
    }

    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddProfileCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddExampleProfileCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteProfileCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(RevertCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopySelectedRulesCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveSelectedRulesCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartNewProfileFromSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartNewProfileBrandNewCommand))]
    public partial bool IsLocked { get; set; }

    private bool CanEdit => !IsLocked;

    private bool CanDelete => !IsLocked && SelectedProfile is not null;

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void AddProfile()
    {
        AddEditor(ProfileEditorViewModel.CreateNew());
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void AddExampleProfile()
    {
        AddEditor(ProfileEditorViewModel.FromProfile(ExampleProfiles.Coding()));
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void DeleteProfile()
    {
        ProfileEditorViewModel profile = SelectedProfile!;
        if (_sessions.State.ProfileId == profile.Id)
        {
            StatusMessage = $"'{profile.Name}' is used by the running session.";
            return;
        }

        Profiles.Remove(profile);
        SelectedProfile = Profiles.FirstOrDefault();
        StatusMessage = "Profile removed. Press Save to keep this change.";
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task SaveAsync()
    {
        var built = new List<FocusProfile>();
        foreach (ProfileEditorViewModel editor in Profiles)
        {
            if (!editor.TryBuild(out FocusProfile? profile, out string? error))
            {
                SelectedProfile = editor;
                StatusMessage = $"Not saved: {error}.";
                return;
            }

            built.Add(profile);
        }

        _knownRuleIds.UnionWith(built.SelectMany(profile => profile.Rules).Select(rule => rule.Id));
        _knownProfileIds.UnionWith(built.Select(profile => profile.Id));
        PendingChanges? waiting = await _configuration.UpdateAsync(document => document with { Profiles = built });
        if (!_configuration.IsReadOnly)
        {
            // Display only and this computer's own, so it applies at once even when the profiles wait.
            await _overlays.SaveProfilesAsync(Profiles.ToDictionary(editor => editor.Id, editor => editor.ToOverlay()));
            await _coldTurkey.SaveExpectedAsync(Profiles.ToDictionary(editor => editor.Id, editor => editor.ToExpectedBlocks()));
            if (_exemptionDefaults is not null)
            {
                await _exemptionDefaults.SaveAsync(Profiles.Where(editor => editor.PreTickForExemptions).Select(editor => editor.Id));
            }
        }

        if (!_configuration.IsReadOnly)
        {
            RememberShown();
        }

        StatusMessage = _configuration.IsReadOnly
            ? "Not saved: settings are read-only (see banner)."
            : waiting is null ? "Saved." : "Saved. Looser changes wait for the countdown above.";
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void CopySelectedRules()
    {
        PortSelectedRules(move: false);
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void MoveSelectedRules()
    {
        PortSelectedRules(move: true);
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void StartNewProfileFromSettings()
    {
        MakeNewProfileWithRules(fromSettings: true);
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void StartNewProfileBrandNew()
    {
        MakeNewProfileWithRules(fromSettings: false);
    }

    [RelayCommand]
    private void CancelNewProfile()
    {
        IsAskingNewProfileStart = false;
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void Revert()
    {
        LoadFromConfiguration();
        StatusMessage = "Unsaved changes discarded.";
    }

    /// <summary>Shows this profile's editor (e.g. after clicking its block on the day bar).</summary>
    public void Select(Guid profileId)
    {
        SelectedProfile = Profiles.FirstOrDefault(editor => editor.Id == profileId) ?? SelectedProfile;
    }

    // Copy or Move pressed: into the profile chosen, or ask how a new one starts.
    private void PortSelectedRules(bool move)
    {
        if (SelectedProfile is not { HasSelectedRules: true } source)
        {
            StatusMessage = "Tick the rules to copy or move first.";
            return;
        }

        if (SelectedPortTarget is null)
        {
            StatusMessage = "Choose the profile they go to.";
            return;
        }

        int count = source.SelectedRules.Count;
        if (SelectedPortTarget.Profile is not ProfileEditorViewModel target)
        {
            _newProfileTakesRules = move;
            NewProfilePrompt = $"A new profile with {RuleCount(count)} from '{source.Name}': start from its settings (grace period, unlock options, timer, Cold Turkey blocks) or brand new?";
            IsAskingNewProfileStart = true;
            return;
        }

        (IReadOnlyList<Rule> added, int alreadyThere) =
            RuleTransfer.CopyInto(target.Rules.Select(rule => rule.ToRule()), source.SelectedRules.Select(rule => rule.ToRule()));
        target.AddCopiedRules(added);
        if (move)
        {
            source.RemoveRules(source.SelectedRules);
        }

        source.ClearRuleSelection();
        // Copy counts what was added; Move counts what left this profile (rules the target had leave too).
        string done = move ? $"Moved {RuleCount(count)}" : $"Copied {RuleCount(added.Count)}";
        string already = alreadyThere == 0 ? string.Empty : $" ({alreadyThere} {(alreadyThere == 1 ? "was" : "were")} already there)";
        StatusMessage = $"{done} to '{target.Name}'{already}. Press Save to keep this change.";
    }

    private void MakeNewProfileWithRules(bool fromSettings)
    {
        IsAskingNewProfileStart = false;
        if (SelectedProfile is not { HasSelectedRules: true } source)
        {
            return;
        }

        ProfileEditorViewModel created = fromSettings
            ? source.NewWithSameSettings($"{source.Name} (copy)", ColdTurkeyBlockNames())
            : ProfileEditorViewModel.CreateNew();
        IReadOnlyList<RuleEditorViewModel> selected = source.SelectedRules;
        created.AddCopiedRules(RuleTransfer.CopyInto([], selected.Select(rule => rule.ToRule())).Added);
        if (_newProfileTakesRules)
        {
            source.RemoveRules(selected);
        }

        source.ClearRuleSelection();
        if (!fromSettings)
        {
            created.ShowColdTurkeyBlocks(ColdTurkeyBlockNames(), Array.Empty<string>());
        }

        Profiles.Add(created);
        SelectedProfile = created;
        string how = fromSettings ? $"from {source.Name}'s settings" : "brand new";
        StatusMessage = $"Made '{created.Name}' ({how}) with {RuleCount(selected.Count)}. Rename it if you like, then press Save to keep it.";
    }

    private static string RuleCount(int count)
    {
        return count == 1 ? "1 rule" : $"{count} rules";
    }

    // The other profiles, then "New profile…". A profile chosen before stays chosen while it's listed; otherwise the
    // first other profile is (only "New profile…" when there is none), so Copy never opens the new-profile question by
    // surprise.
    private void RefreshPortTargets()
    {
        ProfileEditorViewModel? chosen = SelectedPortTarget?.Profile;
        PortTargets.Clear();
        foreach (ProfileEditorViewModel editor in Profiles.Where(editor => editor != SelectedProfile))
        {
            PortTargets.Add(new PortTargetOption(editor));
        }

        PortTargets.Add(new PortTargetOption(null));
        SelectedPortTarget = PortTargets.FirstOrDefault(option => option.Profile is not null && option.Profile == chosen) ?? PortTargets[0];
    }

    private void AddEditor(ProfileEditorViewModel editor)
    {
        editor.ShowColdTurkeyBlocks(ColdTurkeyBlockNames(), Array.Empty<string>());
        Profiles.Add(editor);
        SelectedProfile = editor;
        StatusMessage = "Press Save to keep the new profile.";
    }

    private void LoadFromConfiguration()
    {
        Guid? selectedId = SelectedProfile?.Id;

        Profiles.Clear();
        _knownRuleIds.Clear();
        _knownProfileIds.Clear();
        foreach (FocusProfile profile in _configuration.Editing.Profiles)
        {
            _knownProfileIds.Add(profile.Id);
            Profiles.Add(CreateEditor(profile));
            _knownRuleIds.UnionWith(profile.Rules.Select(rule => rule.Id));
        }

        SelectedProfile = Profiles.FirstOrDefault(editor => editor.Id == selectedId) ?? Profiles.FirstOrDefault();
        RememberShown();
    }

    /// <summary>Every editor as it is now counts as what's saved (just filled, or just saved).</summary>
    private void RememberShown()
    {
        _shownKeys.Clear();
        foreach (ProfileEditorViewModel editor in Profiles)
        {
            _shownKeys[editor.Id] = EditKey(editor);
        }
    }

    /// <summary>What Save would write for this editor: the profile (or why it can't be built) and this PC's own choices for it.</summary>
    private static string EditKey(ProfileEditorViewModel editor)
    {
        string profile = editor.TryBuild(out FocusProfile? built, out string? error) ? JsonSerializer.Serialize(built) : "not valid: " + error;
        return string.Join(
            "\n",
            profile,
            JsonSerializer.Serialize(editor.ToOverlay()),
            string.Join("|", editor.ToExpectedBlocks().Order(StringComparer.Ordinal)),
            editor.PreTickForExemptions);
    }

    /// <summary>A profile added or changed here and not saved yet.</summary>
    private bool IsEdited(ProfileEditorViewModel editor)
    {
        return !_shownKeys.TryGetValue(editor.Id, out string? shown) || shown != EditKey(editor);
    }

    /// <summary>Something here isn't saved yet: a profile added, deleted or changed.</summary>
    private bool HasUnsavedEdits()
    {
        return Profiles.Count != _shownKeys.Count || Profiles.Any(IsEdited);
    }

    /// <summary>The device rows: this PC's profile count and running profile, and each phone that sent a file (using this PC's profiles for now).</summary>
    private void RefreshDevices()
    {
        // A watch only shows the session and today's focus (ADR 21) and another PC has its own tab; neither lists profiles here.
        IReadOnlyList<ReceivedDevice> devices =
            (_received?.Active ?? Array.Empty<ReceivedDevice>()).Where(device => device.File.Device.Kind == SyncDeviceCard.KindPhone).ToList();
        HasLinkedDevices = devices.Count > 0;

        // A scheduled block isn't a focus session you started, so it reads "blocks on", not "running".
        string? running = _sessions.State.IsActive ? ProfileOptions.NameOf(_configuration.Current.Profiles, _sessions.State.ProfileId) : null;
        string now = running is null ? "nothing running"
            : _sessions.State.Mode == SessionMode.Scheduled ? $"blocks on: {running}"
            : $"running: {running}";
        ThisDeviceDetail = $"{Profiles.Count} profile{(Profiles.Count == 1 ? "" : "s")} · {now}";

        var expanded = LinkedDevices.Where(row => row.IsExpanded).Select(row => row.Id).ToHashSet();
        List<string> names = Profiles.Select(editor => editor.Name).ToList();
        LinkedDevices.Clear();
        foreach (ReceivedDevice device in devices.OrderBy(device => device.File.Device.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            SyncDeviceCard card = device.File.Device;
            string seen = $"last synced {device.ReceivedAt.ToLocalTime():ddd d MMM, h:mm tt}";
            LinkedDevices.Add(new DeviceProfilesRowViewModel(card.DeviceId, card.Name, $"{names.Count} profiles (this PC's, synced) · {seen}", names)
            {
                IsExpanded = expanded.Contains(card.DeviceId),
                Icon = Material.Icons.MaterialIconKind.Cellphone,
            });
        }
    }

    /// <summary>An editor for a saved profile, with this computer's own choices for it (timer, Cold Turkey blocks).</summary>
    private ProfileEditorViewModel CreateEditor(FocusProfile profile)
    {
        ProfileEditorViewModel editor = ProfileEditorViewModel.FromProfile(profile, _overlays.Current.SavedFor(profile.Id));
        editor.ShowColdTurkeyBlocks(ColdTurkeyBlockNames(), _coldTurkey.ExpectedFor(profile.Id));
        editor.PreTickForExemptions = _exemptionDefaults?.PreTicked.Contains(profile.Id) == true;
        return editor;
    }

    private IEnumerable<string> ColdTurkeyBlockNames()
    {
        return _coldTurkey.Blocks?.Blocks.Select(block => block.Name) ?? Enumerable.Empty<string>();
    }

    /// <summary>Cold Turkey's blocks changed (one added or renamed there): list them again, keeping unsaved ticks.</summary>
    private void ShowColdTurkeyBlocks()
    {
        foreach (ProfileEditorViewModel editor in Profiles)
        {
            editor.ShowColdTurkeyBlocks(ColdTurkeyBlockNames(), editor.ToExpectedBlocks());
        }
    }

    /// <summary>
    /// The timer choices can also be changed in the Settings tab. Show those, so saving this tab doesn't put back
    /// the old ones. Profiles not saved yet keep what was picked here.
    /// </summary>
    private void OnOverlayChanged(object? sender, OverlaySettings settings)
    {
        foreach (ProfileEditorViewModel editor in Profiles)
        {
            if (settings.Profiles.TryGetValue(editor.Id, out ProfileOverlay? overlay))
            {
                bool edited = IsEdited(editor);
                editor.ShowOverlay(overlay);
                if (!edited)
                {
                    _shownKeys[editor.Id] = EditKey(editor); // What's saved, not an edit.
                }
            }
        }
    }

    /// <summary>
    /// Profiles change outside this tab: rules added (the classify prompt, the Integrations tab), another device's edits
    /// and deletions, a restore. Every profile not edited here shows what's saved now (or goes, when it was deleted elsewhere); an
    /// edited one keeps the edits, gets rules added elsewhere, and Save keeps it, so Save never puts back what wasn't edited here
    /// (PC-SYNC-4). Only an editor whose saved profile changed is replaced (keeping its search and filters), so a save that changed
    /// nothing here keeps the selection, the rule ticks and the "New profile…" question, with or without unsaved edits.
    /// </summary>
    private void OnConfigurationChanged(object? sender, ProfileDocument current)
    {
        IReadOnlyList<FocusProfile> saved = _configuration.Editing.Profiles;
        var savedById = saved.ToDictionary(profile => profile.Id);
        var changedElsewhere = new List<string>();
        int added = 0;
        for (int index = Profiles.Count - 1; index >= 0; index--)
        {
            ProfileEditorViewModel editor = Profiles[index];
            bool edited = IsEdited(editor);
            if (!savedById.TryGetValue(editor.Id, out FocusProfile? profile))
            {
                if (!_shownKeys.ContainsKey(editor.Id))
                {
                    continue; // Added here, not saved yet.
                }

                // Deleted elsewhere: an untouched one goes; an edited one stays (Save keeps it), and the note says so.
                if (edited)
                {
                    changedElsewhere.Add($"{editor.Name} (deleted there)");
                    continue;
                }

                _shownKeys.Remove(editor.Id);
                // Not known any more: restored later (while edits are unsaved here), it comes back rather than being deleted on Save.
                _knownProfileIds.Remove(editor.Id);
                Profiles.Remove(editor);
                if (SelectedProfile == editor)
                {
                    SelectedProfile = Profiles.FirstOrDefault();
                }

                continue;
            }

            ProfileEditorViewModel fresh = CreateEditor(profile);
            string freshKey = EditKey(fresh);
            if (!edited)
            {
                if (freshKey != _shownKeys[editor.Id])
                {
                    bool selected = SelectedProfile == editor;
                    fresh.RuleSearch = editor.RuleSearch;
                    fresh.TargetFilter = editor.TargetFilter;
                    fresh.VerdictFilter = editor.VerdictFilter;
                    Profiles[index] = fresh;
                    if (selected)
                    {
                        SelectedProfile = fresh;
                    }
                }

                added += profile.Rules.Count(rule => _knownRuleIds.Add(rule.Id));
                _shownKeys[editor.Id] = freshKey;
            }
            else if (freshKey == EditKey(editor))
            {
                _shownKeys[editor.Id] = freshKey; // Saved as edited here.
            }
            else if (_shownKeys.TryGetValue(editor.Id, out string? shown) && shown != freshKey)
            {
                changedElsewhere.Add(editor.Name);
            }
        }

        foreach (FocusProfile profile in saved)
        {
            ProfileEditorViewModel? editor = Profiles.FirstOrDefault(candidate => candidate.Id == profile.Id);
            if (editor is null && _knownProfileIds.Add(profile.Id))
            {
                // A whole profile added elsewhere (the Session tab's example profile, another device).
                ProfileEditorViewModel addedEditor = CreateEditor(profile);
                Profiles.Add(addedEditor);
                _shownKeys[profile.Id] = EditKey(addedEditor);
                _knownRuleIds.UnionWith(profile.Rules.Select(rule => rule.Id));
                SelectedProfile ??= Profiles[^1];
                continue;
            }

            foreach (Rule rule in profile.Rules.Where(rule => _knownRuleIds.Add(rule.Id)))
            {
                editor?.AddSavedRule(rule);
                added++;
            }
        }

        ShowRulesAdded(added);
        if (changedElsewhere.Count > 0)
        {
            StatusMessage = $"Changed elsewhere (e.g. on another device) while you were editing: {string.Join(", ", changedElsewhere.Distinct())}. "
                + "Your edits are kept; Save puts your version of these profiles, Revert shows the saved ones.";
        }
    }

    private void ShowRulesAdded(int added)
    {
        if (added > 0)
        {
            StatusMessage = added == 1
                ? "A rule was added from the classify prompt or Settings › Connections."
                : $"{added} rules were added from the classify prompt or Settings › Connections.";
        }
    }
}
