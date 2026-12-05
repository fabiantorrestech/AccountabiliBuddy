using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using AccountabiliBuddy.App.Services;
using AccountabiliBuddy.App.Services.Sync;
using AccountabiliBuddy.App.Services.Setup;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Import;
using AccountabiliBuddy.Core.Ports;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AccountabiliBuddy.App.ViewModels;

/// <summary>
/// The setup assistant. The first run asks three questions (<see cref="BeginQuick"/>: what kind of computer → link to your
/// other devices → a daily goal → done); the full setup (More → Setup) is: welcome → link to your other devices → what kind of computer → bring your blocks (other blockers found on this PC, a LeechBlock file, or a pasted
/// list) → your usage (suggestions from Cold Turkey's statistics, optional copy into History) → review (profiles and
/// their rules) → browsers → basics → done. The import is saved when leaving the review page, in one
/// change through <see cref="ConfigurationService"/>; it only adds profiles. Importing is locked during a
/// focus session.
/// </summary>
public sealed partial class SetupAssistantViewModel : ObservableObject, IDisposable
{
    public const string NewProfileTarget = "A new profile: Top distractions";

    private const int SuggestionCount = 12;
    private static readonly TimeSpan SuggestionPeriod = TimeSpan.FromDays(30);
    private static readonly TimeSpan HistoryPeriod = TimeSpan.FromDays(90);
    private static readonly TimeSpan GracePeriod = TimeSpan.FromSeconds(30);

    private readonly IBlockerSourceLocator _locator;
    private readonly ConfigurationService _configuration;
    private readonly SessionController _sessions;
    private readonly IActivityLog _activityLog;
    private readonly PrivacySettingsService _privacy;
    private readonly TimeProvider _time;
    private ColdTurkeyDataFiles? _coldTurkeyFiles;
    private ImportPlan _plan = ImportPlan.Empty;
    private bool _hasScanned;
    private bool _hasImported;

    public SetupAssistantViewModel(
        IBlockerSourceLocator locator,
        ConfigurationService configuration,
        SessionController sessions,
        IActivityLog activityLog,
        PrivacySettingsService privacy,
        TimeProvider time,
        SetupViewModel setup,
        BackupViewModel backup)
    {
        _locator = locator;
        _configuration = configuration;
        _sessions = sessions;
        _activityLog = activityLog;
        _privacy = privacy;
        _time = time;
        Setup = setup;
        Backup = backup;
        Workdays = new WorkdaysSetupViewModel(configuration);
        PasteText = string.Empty;
        PasteName = "Pasted list";
        WeekPreview = string.Empty;
        Summary = string.Empty;
        IsLocked = sessions.IsEnforcing;
        _sessions.StateChanged += OnSessionStateChanged;
    }

    /// <summary>Shared with the Setup tab: browsers, start with Windows, quick session, data permissions.</summary>
    public SetupViewModel Setup { get; }

    /// <summary>Restoring a backup made on another PC (import only).</summary>
    public BackupViewModel Backup { get; }

    /// <summary>The "Your workdays" page (ADR 47): workdays and a work window or a budget for them.</summary>
    public WorkdaysSetupViewModel Workdays { get; }

    /// <summary>Set by the window: shows an open-file dialog and returns the chosen path.</summary>
    public Func<Task<string?>>? PickFile { get; set; }

    /// <summary>Set by the window: shows a folder dialog and returns the chosen path (the Work type's sync folder).</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    /// <summary>Opens the Setup DP Assistant (the migration assistant's pointer page); set by the app.</summary>
    public Action? OpenDpAssistant { get; init; }

    [RelayCommand]
    private void OpenSetupDpAssistant()
    {
        OpenDpAssistant?.Invoke();
    }

    /// <summary>Opens Settings › Connections, where the calendar rules are (the migration assistant's pointer page); set by the app.</summary>
    public Action? OpenCalendarRules { get; init; }

    [RelayCommand]
    private void OpenCalendarRulesPage()
    {
        OpenCalendarRules?.Invoke();
    }

    /// <summary>Computer types and applying one (ADR 22); null skips the type step.</summary>
    public ComputerTypeService? Types { get; init; }

    /// <summary>This PC's place in a device group (ADR 22); null skips the link step.</summary>
    public SyncIdentityService? Identity { get; init; }

    /// <summary>The daily focus goal the first run asks for; null skips saving it.</summary>
    public GoalService? Goal { get; init; }

    /// <summary>
    /// Sets the daily goal through the goals' one rule (Q375: <see cref="Services.Goals.GoalsService.SetDailyGoalAsync"/>); returns what to
    /// tell the user, or null when it applied. Set by the app; without it the goal is written as before.
    /// </summary>
    public Func<int, Task<string?>>? SetDailyGoal { get; init; }

    /// <summary>Work hours on this computer (ADR 28), offered with the Personal type; null hides the offer.</summary>
    public WorkHoursGuard? WorkHours { get; init; }

    public bool HasWorkHours => WorkHours is not null;

    /// <summary>The work nudge and its start-of-day assistant, for the migration assistant's page about it; null hides the choice.</summary>
    public StartNudgeService? StartNudge { get; init; }

    /// <summary>The start-of-day page's choice: the first arrival of a workday asks for hours, first tasks and Start.</summary>
    public bool IsStartOfDayOn
    {
        get => StartNudge?.Settings.AssistantOn ?? false;
        set
        {
            if (StartNudge is not null && StartNudge.Settings.AssistantOn != value)
            {
                _ = StartNudge.SaveAsync(StartNudge.Settings with { AssistantOn = value });
            }

            OnPropertyChanged();
        }
    }

    /// <summary>Theme and light or dark, for the migration assistant's page about them (ADR 49); null hides the choices.</summary>
    public AppearanceViewModel? Appearance { get; init; }

    /// <summary>Holding Cold Turkey's keys (ADR 39); null skips its pages.</summary>
    public ColdTurkeyKeysService? Keys { get; init; }

    /// <summary>The quit safeguard's card, for its page (ADR 59).</summary>
    public QuitGuardViewModel? QuitGuard { get; init; }

    /// <summary>"How AB helps" (ADR 68), for its page; its choice applies at once, with the same rules as Settings.</summary>
    public GuidanceModeViewModel? Guidance { get; init; }

    /// <summary>Cold Turkey's blocks, for the keys page.</summary>
    public ColdTurkeyService? ColdTurkey { get; init; }

    /// <summary>Other blockers whose lists can't be read (Freedom, PluckEye), named on the import page; null skips it.</summary>
    public IOtherBlockerDetector? OtherBlockers { get; init; }

    /// <summary>E.g. "Also on this PC: Freedom. …", or null when none were found.</summary>
    [ObservableProperty]
    public partial string? OtherBlockersNote { get; set; }

    /// <summary>Cold Turkey is installed and readable.</summary>
    public bool HasColdTurkey => Keys is not null && ColdTurkey?.Blocks is not null;

    /// <summary>Password locks need Cold Turkey Pro.</summary>
    public bool ColdTurkeyNotPro => ColdTurkey?.Blocks is { IsPro: false };

    public System.Collections.ObjectModel.ObservableCollection<ColdTurkeySetupRow> ColdTurkeyRows { get; } = new();

    /// <summary>"Turn blocks back on" at the day's re-enable time (ADR 37).</summary>
    [ObservableProperty]
    public partial bool RearmOn { get; set; } = true;

    [ObservableProperty]
    public partial TimeSpan? WorkdayReenable { get; set; } = TimeSpan.Zero;

    [ObservableProperty]
    public partial TimeSpan? OffDayReenable { get; set; } = TimeSpan.Zero;

    /// <summary>The spare key to write down (spare key page).</summary>
    [ObservableProperty]
    public partial string? SpareKey { get; set; }

    [ObservableProperty]
    public partial string TypedSpareKey { get; set; } = "";

    /// <summary>The first run's three questions instead of every page.</summary>
    [ObservableProperty]
    public partial bool IsQuick { get; set; }

    /// <summary>"Guard work hours here", offered with the Personal type.</summary>
    [ObservableProperty]
    public partial bool GuardWorkHours { get; set; }

    /// <summary>Minutes of focus a day (the Goal page): 30, 60, 120 or 240.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGoal30), nameof(IsGoal60), nameof(IsGoal120), nameof(IsGoal240))]
    public partial int GoalMinutes { get; set; } = 60;

    public bool IsGoal30
    {
        get => GoalMinutes == 30;
        set => ChooseGoal(30, value);
    }

    public bool IsGoal60
    {
        get => GoalMinutes == 60;
        set => ChooseGoal(60, value);
    }

    public bool IsGoal120
    {
        get => GoalMinutes == 120;
        set => ChooseGoal(120, value);
    }

    public bool IsGoal240
    {
        get => GoalMinutes == 240;
        set => ChooseGoal(240, value);
    }

    /// <summary>Opens on the first run's three questions.</summary>
    public void BeginQuick()
    {
        IsQuick = true;
        GoalMinutes = Goal?.Current.DailyMinutes ?? 60;
        if (Types is not null)
        {
            SelectedType = Types.Current ?? ComputerType.Personal;
            RefreshTypeSummary();
        }

        Step = VisibleSteps()[0];
    }

    private void ChooseGoal(int minutes, bool selected)
    {
        if (selected)
        {
            GoalMinutes = minutes;
        }
    }

    // Joined a device group in the link step: the profiles come from the other devices, so "Bring your blocks" is skipped.
    private bool _joined;

    /// <summary>"I have AccountabiliBuddy on another device": a link code to join with.</summary>
    [ObservableProperty]
    public partial bool HasOtherDevice { get; set; }

    [ObservableProperty]
    public partial string? LinkCode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWorkType), nameof(IsPersonalType), nameof(IsLocalOnlyType))]
    public partial ComputerType SelectedType { get; set; }

    public bool IsPersonalType
    {
        get => SelectedType == ComputerType.Personal;
        set
        {
            if (value)
            {
                SelectedType = ComputerType.Personal;
            }
        }
    }

    public bool IsWorkType
    {
        get => SelectedType == ComputerType.Work;
        set
        {
            if (value)
            {
                SelectedType = ComputerType.Work;
            }
        }
    }

    public bool IsLocalOnlyType
    {
        get => SelectedType == ComputerType.LocalOnly;
        set
        {
            if (value)
            {
                SelectedType = ComputerType.LocalOnly;
            }
        }
    }

    /// <summary>"What this computer will do" for the selected type, in plain words (to show IT if needed).</summary>
    public ObservableCollection<string> TypeSummary { get; } = new();

    partial void OnSelectedTypeChanged(ComputerType value) => RefreshTypeSummary();

    /// <summary>The Work type asks for the sync folder (e.g. inside Google Drive).</summary>
    [RelayCommand]
    private async Task ChooseSyncFolderAsync()
    {
        if (PickFolder is null || Types is null || await PickFolder() is not string path)
        {
            return;
        }

        await Types.SetFolderAsync(path);
        RefreshTypeSummary();
    }

    private void RefreshTypeSummary()
    {
        TypeSummary.Clear();
        if (Types is null)
        {
            return;
        }

        foreach (string line in ComputerTypeSummary.Lines(ComputerTypePreset.For(SelectedType), Types.Sync))
        {
            TypeSummary.Add(line);
        }
    }

    public event EventHandler? CloseRequested;

    public ObservableCollection<DetectedSourceRowViewModel> Sources { get; } = new();

    public ObservableCollection<UsageSuggestionRowViewModel> SiteSuggestions { get; } = new();

    public ObservableCollection<UsageSuggestionRowViewModel> AppSuggestions { get; } = new();

    public ObservableCollection<string> SuggestionTargets { get; } = new();

    public ObservableCollection<PlannedProfileRowViewModel> PlannedProfiles { get; } = new();

    public ObservableCollection<string> Notes { get; } = new();

    public bool HasUsage => SiteSuggestions.Count + AppSuggestions.Count > 0;

    public bool CanCopyUsageToHistory => _privacy.Current.ActivityLogEnabled && _coldTurkeyFiles is not null;

    public bool HasSources => Sources.Count > 0;

    public bool HasPlannedProfiles => PlannedProfiles.Count > 0;

    public bool HasNotes => Notes.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWelcome), nameof(IsLinkFirst), nameof(IsRestore), nameof(IsComputerType), nameof(IsImport), nameof(IsUsage), nameof(IsReview), nameof(IsBrowsers),
        nameof(IsBasics), nameof(IsWorkdays), nameof(IsColdTurkeyKeys), nameof(IsSpareKey), nameof(IsOwnRelay), nameof(IsDpAssistant), nameof(IsStartOfDay), nameof(IsTasks), nameof(IsPlanHelper), nameof(IsOverlayTaskbar), nameof(IsQuitSafeguard), nameof(IsShutdownRoutine), nameof(IsGuidance), nameof(IsPanelCtrlAlt), nameof(IsCalendarRules), nameof(IsAppearance), nameof(IsGoal), nameof(IsDone), nameof(StepTitle), nameof(StepNumberText), nameof(NextText),
        nameof(IsTasksRedesign), nameof(IsTaskViewChooser), nameof(IsTaskRingDevices), nameof(IsTaskCalendarExport), nameof(IsGoalsIntro), nameof(IsTodayChoices), nameof(IsDeviceRoles), nameof(IsLabelCategories), nameof(IsNotesToSort), nameof(IsHeadphoneName))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(BackCommand))]
    public partial AssistantStep Step { get; set; }

    // The spare key page always has a key to show: the pending one (so the paper copy stays right), else a new one.
    partial void OnStepChanged(AssistantStep value)
    {
        if (value == AssistantStep.SpareKey && SpareKey is null && Keys is not null)
        {
            _ = LoadSpareKeyAsync(Keys);
        }

        if (value == AssistantStep.Workdays)
        {
            Workdays.Load();
        }

        if (value == AssistantStep.Restore)
        {
            _ = LoadBackupsAsync();
        }

        OnTaskStepShown(value);
        OnGoalsStepShown(value);
        OnDeviceRolesStepShown(value);
        OnLabelCategoriesStepShown(value);
    }

    /// <summary>Opening a removed device's backup and bringing its history in (ADR 55); null skips the Restore step.</summary>
    public BackupRestoreService? Restore { get; init; }

    /// <summary>
    /// Reads the other devices' files now (every sync method). A PC that has just joined holds none of the group's past keys
    /// (ADR 56) until it has read them, so a backup from before a later removal opens only after this.
    /// </summary>
    public Func<Task>? ReadOtherDevicesNow { get; init; }

    /// <summary>True when this PC has a way to read the other devices' files (a sync folder, Drive or a relay).</summary>
    public Func<bool>? HasSyncMethod { get; init; }

    /// <summary>Set by the window: shows an open-file dialog for a backup file (.absync) and returns the chosen path.</summary>
    public Func<Task<string?>>? PickBackupFile { get; set; }

    // The Restore step shows only once this PC is in a device group: a backup opens only with its group's key.
    private bool CanRestore => Restore is not null && Restore.CanOpen;

    private int _backupLoad;

    public ObservableCollection<RestoreBackupRowViewModel> BackupRows { get; } = new();

    public bool HasBackupRows => BackupRows.Count > 0;

    /// <summary>Nothing was found on Google Drive (and the search is over).</summary>
    public bool NoBackupsFound => !IsLoadingBackups && BackupRows.Count == 0 && Restore?.Backups.DriveSignedIn == true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoBackupsFound))]
    public partial bool IsLoadingBackups { get; set; }

    /// <summary>Why the list is empty or what happened with the last restore, in plain words.</summary>
    [ObservableProperty]
    public partial string? RestoreMessage { get; set; }

    /// <summary>Something was restored in this step: the button reads "Next" instead of "Not now".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NextText))]
    public partial bool HasRestored { get; set; }

    // Lists the backups on Drive (newest first) when the step opens.
    private async Task LoadBackupsAsync()
    {
        // A quick Back and Next starts a second listing: only the newest one fills the list.
        int load = ++_backupLoad;
        BackupRows.Clear();
        OnPropertyChanged(nameof(HasBackupRows));
        if (Restore is null)
        {
            return;
        }

        RestoreMessage = Restore.Backups.DriveSignedIn
            ? null
            : "Google Drive isn't signed in on this PC, so backups made there can't be listed. Sign in later under Settings › Devices & sync, or choose a backup file.";
        IsLoadingBackups = true;
        IReadOnlyList<DriveBackupInfo> found = await Restore.Backups.ListDriveAsync();
        if (load != _backupLoad)
        {
            return;
        }

        foreach (DriveBackupInfo backup in found)
        {
            BackupRows.Add(new RestoreBackupRowViewModel(backup.DeviceName, BackupDateText(backup), new AsyncRelayCommand(() => RestoreFromDriveAsync(backup))));
        }

        IsLoadingBackups = false;
        OnPropertyChanged(nameof(HasBackupRows));
        OnPropertyChanged(nameof(NoBackupsFound));
    }

    // "Backed up Oct 28, 2026": the day in the file's name (yyyy-MM-dd.absync), else Drive's modified day.
    private string BackupDateText(DriveBackupInfo backup)
    {
        string stem = Path.GetFileNameWithoutExtension(backup.FileName);
        DateTime day = DateTime.TryParseExact(stem, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed)
            ? parsed
            : TimeZoneInfo.ConvertTime(backup.ModifiedAt, _time.LocalTimeZone).DateTime;
        return "Backed up " + day.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
    }

    private async Task RestoreFromDriveAsync(DriveBackupInfo backup)
    {
        if (Restore is null)
        {
            return;
        }

        RestoreMessage = "Downloading the backup…";
        await FinishRestoreAsync(await OpenReadingKeysFirstAsync(() => Restore.OpenDriveAsync(backup)));
    }

    [RelayCommand]
    private async Task ChooseBackupFileAsync()
    {
        string? path = PickBackupFile is null ? null : await PickBackupFile();
        if (path is null || Restore is null)
        {
            return;
        }

        await FinishRestoreAsync(await OpenReadingKeysFirstAsync(() => Restore.OpenFileAsync(path)));
    }

    // A backup sealed before a later removal needs a past key the other devices' files carry; a PC that has just joined may not
    // have read them yet, so it reads them once and tries again before calling it a different group.
    private async Task<BackupOpening> OpenReadingKeysFirstAsync(Func<Task<BackupOpening>> open)
    {
        BackupOpening opening = await open();
        if (opening.Kind != BackupOpeningKind.DifferentGroup || ReadOtherDevicesNow is null)
        {
            return opening;
        }

        if (HasSyncMethod?.Invoke() == false)
        {
            // Nothing to read the past keys from yet (the quick setup doesn't ask how this PC syncs).
            return opening with
            {
                Message = "This backup may be from before a later removal; its key comes from your other devices' sync files. Set up how "
                    + "this PC syncs in Settings › Devices & sync, let it sync once, then restore it from Settings › Setup › Full setup.",
            };
        }

        RestoreMessage = "Getting the keys your other devices keep…";
        await ReadOtherDevicesNow();
        return await open();
    }

    private async Task FinishRestoreAsync(BackupOpening opening)
    {
        if (!opening.IsReady || Restore is null)
        {
            RestoreMessage = opening.Message;
            return;
        }

        if (await Restore.RestoreAsync(opening) is string problem)
        {
            RestoreMessage = problem;
            return;
        }

        HasRestored = true;
        RestoreMessage = $"Restored {opening.File!.Device.Name}'s history. History and Stats show it as \"{opening.File.Device.Name} (removed)\".";
    }

    private async Task LoadSpareKeyAsync(ColdTurkeyKeysService keys)
    {
        try
        {
            // A first key only: replacing a key in use goes through "Get a new spare key" and its wait (ADR 41).
            if (keys.PendingSpareKey is null && keys.HasSpareKey)
            {
                StatusMessage = "Your spare key is already in use. To replace it, use Get a new spare key in Settings › About.";
                return;
            }

            SpareKey = keys.PendingSpareKey ?? await keys.NewSpareKeyAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = "Couldn't make the spare key: " + ex.Message;
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(BackCommand), nameof(ImportFileCommand), nameof(AddPasteCommand))]
    public partial bool IsBusy { get; set; }

    /// <summary>True during a focus session: nothing can be imported.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial bool IsLocked { get; set; }

    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    [ObservableProperty]
    public partial string PasteText { get; set; }

    [ObservableProperty]
    public partial string PasteName { get; set; }

    [ObservableProperty]
    public partial string? SelectedSuggestionTarget { get; set; }

    [ObservableProperty]
    public partial bool CopyUsageToHistory { get; set; }

    [ObservableProperty]
    public partial string WeekPreview { get; set; }

    [ObservableProperty]
    public partial string Summary { get; set; }

    public bool IsWelcome => Step == AssistantStep.Welcome;

    public bool IsLinkFirst => Step == AssistantStep.LinkFirst;

    public bool IsRestore => Step == AssistantStep.Restore;

    public bool IsComputerType => Step == AssistantStep.ComputerType;

    public bool IsImport => Step == AssistantStep.Import;

    public bool IsUsage => Step == AssistantStep.Usage;

    public bool IsReview => Step == AssistantStep.Review;

    public bool IsBrowsers => Step == AssistantStep.Browsers;

    public bool IsBasics => Step == AssistantStep.Basics;

    public bool IsWorkdays => Step == AssistantStep.Workdays;

    public bool IsColdTurkeyKeys => Step == AssistantStep.ColdTurkeyKeys;

    // The migration assistant: only these pages (then Done), for features added since the last version.
    private IReadOnlyList<AssistantStep>? _whatsNew;

    /// <summary>Opens on the pages of features not set up yet (the migration assistant).</summary>
    public void BeginWhatsNew(IReadOnlyList<AssistantStep> steps)
    {
        _whatsNew = steps;
        if (steps.Contains(AssistantStep.ColdTurkeyKeys))
        {
            LoadColdTurkeyRows();
        }

        Step = steps[0];
    }

    public bool IsSpareKey => Step == AssistantStep.SpareKey;

    public bool IsOwnRelay => Step == AssistantStep.OwnRelay;

    public bool IsDpAssistant => Step == AssistantStep.DpAssistant;

    public bool IsStartOfDay => Step == AssistantStep.StartOfDay;

    public bool IsTasks => Step == AssistantStep.Tasks;

    public bool IsPlanHelper => Step == AssistantStep.PlanHelper;

    public bool IsOverlayTaskbar => Step == AssistantStep.OverlayTaskbar;

    public bool IsQuitSafeguard => Step == AssistantStep.QuitSafeguard;

    public bool IsShutdownRoutine => Step == AssistantStep.ShutdownRoutine;

    public bool IsGuidance => Step == AssistantStep.Guidance;

    public bool IsPanelCtrlAlt => Step == AssistantStep.PanelCtrlAlt;

    public bool IsCalendarRules => Step == AssistantStep.CalendarRules;

    public bool IsAppearance => Step == AssistantStep.Appearance;

    public bool IsGoal => Step == AssistantStep.Goal;

    public bool IsDone => Step == AssistantStep.Done;

    public string StepTitle => Step switch
    {
        AssistantStep.Welcome => $"Welcome to {AppBrand.Name}",
        AssistantStep.LinkFirst => "Link to your other devices?",
        AssistantStep.Restore => "Restore from an older device",
        AssistantStep.ComputerType => "What kind of computer is this?",
        AssistantStep.Import => "Bring your blocks",
        AssistantStep.Usage => "Your usage",
        AssistantStep.Review => "Review",
        AssistantStep.Browsers => "Browsers",
        AssistantStep.Basics => "Basics",
        AssistantStep.Workdays => "Your workdays",
        AssistantStep.ColdTurkeyKeys => $"Cold Turkey: let {AppBrand.Name} hold the keys",
        AssistantStep.SpareKey => "Your spare key",
        AssistantStep.OwnRelay => "Own relay: sync through your own server",
        AssistantStep.DpAssistant => "Setup DP Assistant: your day plan, step by step",
        AssistantStep.StartOfDay => "Start-of-day assistant",
        AssistantStep.Tasks => "Tasks: estimates, notes, a Later list, Put in plan",
        AssistantStep.PlanHelper => "Plan helper: suggestions on the Plan page",
        AssistantStep.OverlayTaskbar => "The overlay moved onto the taskbar",
        AssistantStep.QuitSafeguard => "Quit safeguard",
        AssistantStep.ShutdownRoutine => "Shutdown routine",
        AssistantStep.Guidance => "How should AB help?",
        AssistantStep.PanelCtrlAlt => "The Ctrl+Alt panel",
        AssistantStep.CalendarRules => "Calendar events can shape your guarded windows",
        AssistantStep.Appearance => "Appearance: three themes, light and dark on a schedule",
        AssistantStep.TasksRedesign => "Tasks: one list with Today and the Shelf",
        AssistantStep.TaskViewChooser => "Where should your Tasks view come from?",
        AssistantStep.TaskRingDevices => "Which devices should ring for reminders?",
        AssistantStep.TaskCalendarExport => "Task reminders in Google Calendar",
        AssistantStep.GoalsIntro => "Goals: more than one, with a weekly review",
        AssistantStep.TodayChoices => "Today: hide what you don't use",
        AssistantStep.DeviceRoles => "What is each device?",
        AssistantStep.LabelCategories => "Labels can have categories",
        AssistantStep.NotesToSort => "Come-backs and session notes are now in To sort",
        AssistantStep.HeadphoneName => "Say the headphones' name first",
        AssistantStep.Goal => "How much focus a day?",
        _ => "All set",
    };

    public string StepNumberText
    {
        get
        {
            List<AssistantStep> steps = VisibleSteps();
            return $"Step {steps.IndexOf(Step) + 1} of {steps.Count}";
        }
    }

    public string NextText => Step switch
    {
        AssistantStep.Welcome => "Get started",
        AssistantStep.Restore => HasRestored ? "Next" : "Not now",
        AssistantStep.Review => PlannedProfiles.Any(row => row.IsIncluded) ? "Import" : "Skip import",
        AssistantStep.Basics => "Next",
        AssistantStep.Workdays when (HasColdTurkey || LastStep() == AssistantStep.Guidance) && _whatsNew is null => "Next",
        AssistantStep.Workdays => "Finish",
        AssistantStep.ColdTurkeyKeys when Keys is { HasSpareKey: false } && ColdTurkeyRows.Any(row => row.IsUsed) => "Next",
        AssistantStep.ColdTurkeyKeys when LastStep() == AssistantStep.Guidance => "Next",
        AssistantStep.ColdTurkeyKeys => "Finish",
        AssistantStep.Guidance => IsLastPage(AssistantStep.Guidance) ? "Finish" : "Next",
        AssistantStep.SpareKey => "I wrote it down",
        AssistantStep.OwnRelay => "Finish",
        AssistantStep.DpAssistant => "Finish",
        AssistantStep.StartOfDay => "Finish",
        AssistantStep.Tasks => "Finish",
        AssistantStep.PlanHelper => "Finish",
        AssistantStep.OverlayTaskbar => "Finish",
        AssistantStep.QuitSafeguard => "Finish",
        AssistantStep.ShutdownRoutine => "Finish",
        AssistantStep.PanelCtrlAlt => "Finish",
        AssistantStep.CalendarRules => "Finish",
        AssistantStep.Appearance => "Finish",
        AssistantStep.TasksRedesign or AssistantStep.TaskViewChooser or AssistantStep.TaskRingDevices or AssistantStep.TaskCalendarExport
            or AssistantStep.GoalsIntro or AssistantStep.TodayChoices or AssistantStep.DeviceRoles or AssistantStep.HeadphoneName
            => IsLastPage(Step) ? "Finish" : "Next",
        AssistantStep.LabelCategories => AnyCategoryTicked ? "Create" : "Not now",
        AssistantStep.NotesToSort => "Got it",
        AssistantStep.Goal => "Finish",
        AssistantStep.Done => "Close",
        _ => "Next",
    };

    private bool CanGoNext => !IsBusy && !(IsLocked && Step == AssistantStep.Review && PlannedProfiles.Any(row => row.IsIncluded));

    // Once the import is saved, going back to it would import it twice.
    private bool CanGoBack => !IsBusy && Step != VisibleSteps()[0] && Step != AssistantStep.Done
                              && !(_hasImported && Step == AssistantStep.Browsers);

    private bool CanEditSources => !IsBusy;

    public void Dispose()
    {
        _sessions.StateChanged -= OnSessionStateChanged;
        Appearance?.Dispose();
        foreach (PlannedProfileRowViewModel row in PlannedProfiles)
        {
            row.PropertyChanged -= OnPlannedProfileChanged;
        }

        foreach (ColdTurkeySetupRow row in ColdTurkeyRows)
        {
            row.PropertyChanged -= OnColdTurkeyRowChanged;
        }

        _coldTurkeyFiles?.Dispose();
        Backup.Dispose();
        TaskExport?.Dispose();
    }

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task NextAsync()
    {
        StatusMessage = null;
        switch (Step)
        {
            case AssistantStep.Welcome when Identity is not null:
                Step = AssistantStep.LinkFirst;
                break;
            case AssistantStep.Welcome:
                await GoToTypeOrImportAsync();
                break;
            case AssistantStep.LinkFirst when IsQuick:
                if (await JoinIfAskedAsync())
                {
                    GoToNextQuickStep();
                }

                break;
            case AssistantStep.LinkFirst:
                if (await JoinIfAskedAsync())
                {
                    if (CanRestore)
                    {
                        Step = AssistantStep.Restore;
                    }
                    else
                    {
                        await GoToTypeOrImportAsync();
                    }
                }

                break;
            case AssistantStep.Restore when IsQuick:
                GoToNextQuickStep();
                break;
            case AssistantStep.Restore:
                await GoToTypeOrImportAsync();
                break;
            case AssistantStep.ComputerType:
                if (Types is not null)
                {
                    await Types.ApplyAsync(SelectedType);
                }

                if (WorkHours is not null && GuardWorkHours && SelectedType == ComputerType.Personal)
                {
                    await WorkHours.TurnOnAsync();
                }

                if (IsQuick)
                {
                    GoToNextQuickStep();
                }
                else
                {
                    await GoToImportAsync();
                }

                break;
            case AssistantStep.Goal:
                string? goalNote = null;
                if (Goal is { HasChoice: false })
                {
                    // The very first choice (no daily goal chosen on this PC yet) isn't a loosening: it applies as chosen (NIT1).
                    await Goal.SetAsync(GoalMinutes);
                }
                else if (SetDailyGoal is { } setDaily)
                {
                    // One rule (Q375): raising at once; lowering waits and never starts during a session.
                    goalNote = await setDaily(GoalMinutes);
                }
                else if (Goal is not null)
                {
                    await Goal.SetAsync(GoalMinutes);
                }

                Summary = goalNote is null ? $"Aiming for {GoalText(GoalMinutes)} of focus a day." : $"Aiming for {GoalText(GoalMinutes)} of focus a day. {goalNote}";
                Step = AssistantStep.Done;
                break;
            case AssistantStep.Import:
                if (HasUsage)
                {
                    RefreshSuggestionTargets();
                    Step = AssistantStep.Usage;
                }
                else
                {
                    BuildPlan();
                    Step = AssistantStep.Review;
                }

                break;
            case AssistantStep.Usage:
                BuildPlan();
                Step = AssistantStep.Review;
                break;
            case AssistantStep.Review:
                await ImportAsync();
                Step = AssistantStep.Browsers;
                break;
            case AssistantStep.Browsers:
                Step = AssistantStep.Basics;
                break;
            case AssistantStep.Basics:
                Step = AssistantStep.Workdays;
                break;
            case AssistantStep.Workdays:
                if (IsLocked)
                {
                    StatusMessage = "Your workdays are locked while a focus session you started is running.";
                    break;
                }

                if (!await Workdays.SaveAsync())
                {
                    StatusMessage = Workdays.Message;
                    break;
                }

                if (_whatsNew is not null)
                {
                    GoToNextQuickStep();
                }
                else if (HasColdTurkey)
                {
                    LoadColdTurkeyRows();
                    Step = AssistantStep.ColdTurkeyKeys;
                }
                else
                {
                    Step = LastStep();
                }

                StatusMessage = Workdays.Message;
                break;
            case AssistantStep.ColdTurkeyKeys:
                await SaveColdTurkeyAsync();
                if (Keys is { HasSpareKey: false } && ColdTurkeyRows.Any(row => row.IsUsed))
                {
                    SpareKey = Keys.PendingSpareKey ?? await Keys.NewSpareKeyAsync();
                    Step = AssistantStep.SpareKey;
                }
                else
                {
                    Step = LastStep();
                }

                break;
            case AssistantStep.SpareKey:
                if (Keys is not null && await Keys.ConfirmSpareKeyAsync(TypedSpareKey))
                {
                    Step = LastStep();
                }
                else
                {
                    StatusMessage = "That doesn't match the key shown. Type it from your paper (dashes are optional).";
                }

                break;
            case AssistantStep.OwnRelay:
            case AssistantStep.DpAssistant:
            case AssistantStep.StartOfDay:
            case AssistantStep.Tasks:
            case AssistantStep.PlanHelper:
            case AssistantStep.OverlayTaskbar:
            case AssistantStep.QuitSafeguard:
            case AssistantStep.Guidance:
                // ADR 68: answered with the mode shown counts as set up (a change was already applied by the card itself).
                if (Guidance is not null)
                {
                    await Guidance.MarkAskedAsync();
                }

                GoToNextQuickStep();
                break;
            case AssistantStep.ShutdownRoutine:
            case AssistantStep.PanelCtrlAlt:
            case AssistantStep.CalendarRules:
                GoToNextQuickStep();
                break;
            case AssistantStep.Appearance:
                Appearance?.ConfirmTheme();
                GoToNextQuickStep();
                break;
            case AssistantStep.TasksRedesign:
            case AssistantStep.TaskViewChooser:
            case AssistantStep.TaskRingDevices:
            case AssistantStep.TaskCalendarExport:
                if (await FinishTaskStepAsync())
                {
                    GoToNextQuickStep();
                }

                break;
            case AssistantStep.GoalsIntro:
                await FinishGoalsStepAsync();
                GoToNextQuickStep();
                break;
            case AssistantStep.TodayChoices:
                await FinishTodayChoicesStepAsync();
                GoToNextQuickStep();
                break;
            case AssistantStep.DeviceRoles:
                GoToNextQuickStep();
                break;
            case AssistantStep.LabelCategories:
                await FinishLabelCategoriesStepAsync();
                GoToNextQuickStep();
                break;
            case AssistantStep.NotesToSort:
                await FinishNotesToSortStepAsync();
                GoToNextQuickStep();
                break;
            case AssistantStep.HeadphoneName:
                await FinishHeadphoneNameStepAsync();
                GoToNextQuickStep();
                break;
            default:
                CloseRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    // "I have AccountabiliBuddy on another device" joins its group. True to go on (joined, or not asked); false when the
    // code didn't work or linking is locked (the step stays, with why).
    private async Task<bool> JoinIfAskedAsync()
    {
        if (!HasOtherDevice || Identity is null)
        {
            return true;
        }

        if (IsLocked)
        {
            StatusMessage = "Linking is locked while a focus session you started is running.";
            return false;
        }

        if (!await Identity.JoinAsync(LinkCode?.Trim() ?? string.Empty))
        {
            StatusMessage = "That isn't a link code: on your other device, open Devices → Link a device (on a PC: Settings › Devices & sync).";
            return false;
        }

        _joined = true;
        return true;
    }

    private async Task GoToTypeOrImportAsync()
    {
        if (Types is not null)
        {
            SelectedType = Types.Current ?? ComputerType.Personal;
            RefreshTypeSummary();
            Step = AssistantStep.ComputerType;
            return;
        }

        await GoToImportAsync();
    }

    // Joined a group: the profiles come from the other devices, so "Bring your blocks" is skipped.
    private async Task GoToImportAsync()
    {
        if (_joined)
        {
            Step = AssistantStep.Browsers;
            return;
        }

        Step = AssistantStep.Import;
        if (!_hasScanned)
        {
            await ScanAsync();
        }
    }

    private void GoToNextQuickStep()
    {
        List<AssistantStep> steps = VisibleSteps();
        int index = steps.IndexOf(Step);
        Step = index >= 0 && index + 1 < steps.Count ? steps[index + 1] : AssistantStep.Done;
    }

    // ADR 68: the full setup ends on the mode page; the migration assistant ends as before (its mode page, if any, came first).
    private AssistantStep LastStep() =>
        _whatsNew is null && !IsQuick && VisibleSteps().Contains(AssistantStep.Guidance) ? AssistantStep.Guidance : AssistantStep.Done;

    // Only Done follows this page.
    private bool IsLastPage(AssistantStep step)
    {
        List<AssistantStep> steps = VisibleSteps();
        int index = steps.IndexOf(step);
        return index < 0 || index + 1 >= steps.Count || steps[index + 1] == AssistantStep.Done;
    }

    private static string GoalText(int minutes)
    {
        return minutes < 60 ? $"{minutes} minutes" : minutes == 60 ? "1 hour" : $"{minutes / 60} hours";
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Back()
    {
        StatusMessage = null;
        List<AssistantStep> steps = VisibleSteps();
        int index = steps.IndexOf(Step);
        if (index > 0)
        {
            Step = steps[index - 1];
        }
    }

    [RelayCommand]
    private void Close()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand(CanExecute = nameof(CanEditSources))]
    private async Task ImportFileAsync()
    {
        string? path = PickFile is null ? null : await PickFile();
        if (path is null)
        {
            return;
        }

        string fileName = Path.GetFileName(path);
        try
        {
            string text = await File.ReadAllTextAsync(path);
            IReadOnlyList<ImportedBlockList> lists = LeechBlockOptionsReader.ReadExportFile(text);
            int sites = lists.Sum(list => list.BlockEntries.Count);
            AddSource(new DetectedImport(ImportSource.LeechBlock, $"LeechBlock file ({fileName})", lists,
                $"{lists.Count} block set(s), {sites} site(s)", lists.Count == 0 ? "No block sets with sites in it." : null));
            StatusMessage = $"Added {fileName}.";
        }
        catch (FormatException ex)
        {
            StatusMessage = $"{fileName}: {ex.Message} Only LeechBlock option files can be imported here; paste other lists below.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"{fileName} couldn't be read: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditSources))]
    private void AddPaste()
    {
        List<string> entries = SplitPaste(PasteText);
        if (entries.Count == 0)
        {
            StatusMessage = "Paste at least one site or app first.";
            return;
        }

        string name = PasteName.Trim().Length > 0 ? PasteName.Trim() : "Pasted list";
        var list = new ImportedBlockList(ImportSource.Pasted, name, entries, Array.Empty<string>(), Array.Empty<WeekRange>(), null, Array.Empty<string>());
        AddSource(new DetectedImport(ImportSource.Pasted, name, new[] { list }, $"{entries.Count} site(s)/app(s), started by hand", null));
        PasteText = string.Empty;
        PasteName = "Pasted list";
        StatusMessage = $"Added '{name}'.";
    }

    private async Task ScanAsync()
    {
        IsBusy = true;
        StatusMessage = "Looking for other blockers on this PC…";
        try
        {
            ColdTurkeyDataFiles? coldTurkey = null;
            string? copyProblem = null;
            IReadOnlyList<OtherBlocker> others = Array.Empty<OtherBlocker>();
            IReadOnlyList<DetectedImport> detected = await Task.Run(() =>
            {
                try
                {
                    coldTurkey = _locator.CopyColdTurkeyData();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    copyProblem = ex.Message;
                }

                others = OtherBlockers?.Detect() ?? Array.Empty<OtherBlocker>();
                return BlockerSourceScanner.Scan(coldTurkey, _locator.FindBlockerExtensions());
            });
            _coldTurkeyFiles = coldTurkey;
            _hasScanned = true;

            if (copyProblem is not null)
            {
                AddSource(new DetectedImport(ImportSource.ColdTurkey, "Cold Turkey", Array.Empty<ImportedBlockList>(),
                    "Couldn't open its data", $"{copyProblem} Copy its lists from Cold Turkey and paste them below instead."));
            }

            foreach (DetectedImport source in detected)
            {
                AddSource(source);
            }

            OtherBlockersNote = others.Count == 0
                ? null
                : $"Also on this PC: {string.Join(", ", others.Select(other => other.Name))}. {AppBrand.Name} can't read "
                    + (others.Count == 1 ? "its lists" : "their lists") + "; copy them from there and paste them below.";

            await LoadSuggestionsAsync();
            StatusMessage = Sources.Count == 0 && others.Count == 0
                ? "No other blockers found on this PC. You can import a LeechBlock file or paste a list from any blocker."
                : null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadSuggestionsAsync()
    {
        if (_coldTurkeyFiles is null)
        {
            return;
        }

        DateTimeOffset since = _time.GetUtcNow() - SuggestionPeriod;
        ColdTurkeyDataFiles files = _coldTurkeyFiles;
        try
        {
            (IReadOnlyList<ImportedUsage> sites, IReadOnlyList<ImportedUsage> apps) = await Task.Run(() => (
                files.BrowserStatsDatabase is null ? Array.Empty<ImportedUsage>() : ColdTurkeyUsageReader.TopSites(files.BrowserStatsDatabase, since, SuggestionCount),
                files.AppStatsDatabase is null ? Array.Empty<ImportedUsage>() : ColdTurkeyUsageReader.TopApps(files.AppStatsDatabase, since, SuggestionCount)));
            foreach (ImportedUsage site in sites)
            {
                SiteSuggestions.Add(new UsageSuggestionRowViewModel(site));
            }

            foreach (ImportedUsage app in apps)
            {
                AppSuggestions.Add(new UsageSuggestionRowViewModel(app));
            }
        }
        catch (FormatException)
        {
            // No suggestions; the usage page is skipped.
        }

        OnPropertyChanged(nameof(HasUsage));
        OnPropertyChanged(nameof(CanCopyUsageToHistory));
        OnPropertyChanged(nameof(StepNumberText));
    }

    private void RefreshSuggestionTargets()
    {
        string? previous = SelectedSuggestionTarget;
        SuggestionTargets.Clear();
        SuggestionTargets.Add(NewProfileTarget);
        foreach (ImportedBlockList list in SelectedLists().Where(list => !list.IsEmpty))
        {
            SuggestionTargets.Add(list.Name);
        }

        SelectedSuggestionTarget = previous is not null && SuggestionTargets.Contains(previous) ? previous : NewProfileTarget;
    }

    /// <summary>The lists of the ticked sources, empty ones included so the review page says why they're left out.</summary>
    private List<ImportedBlockList> SelectedLists()
    {
        return Sources.Where(row => row.IsSelected && row.CanSelect)
            .SelectMany(row => row.Detected.Lists)
            .ToList();
    }

    private void BuildPlan()
    {
        List<ImportedBlockList> lists = SelectedLists();
        List<string> picked = SiteSuggestions.Concat(AppSuggestions).Where(row => row.IsSelected).Select(row => row.Entry).ToList();
        if (picked.Count > 0)
        {
            int target = lists.FindIndex(list => list.Name == SelectedSuggestionTarget);
            if (target >= 0)
            {
                lists[target] = lists[target] with { BlockEntries = lists[target].BlockEntries.Concat(picked).ToList() };
            }
            else
            {
                lists.Add(new ImportedBlockList(ImportSource.ColdTurkey, "Top distractions", picked, Array.Empty<string>(),
                    Array.Empty<WeekRange>(), null, Array.Empty<string>()));
            }
        }

        _plan = ImportPlanner.Plan(lists, _configuration.Editing, GracePeriod);

        foreach (PlannedProfileRowViewModel row in PlannedProfiles)
        {
            row.PropertyChanged -= OnPlannedProfileChanged;
        }

        PlannedProfiles.Clear();
        foreach (PlannedProfile planned in _plan.Profiles)
        {
            var row = new PlannedProfileRowViewModel(planned);
            row.PropertyChanged += OnPlannedProfileChanged;
            PlannedProfiles.Add(row);
        }

        Notes.Clear();
        foreach (string note in _plan.Notes)
        {
            Notes.Add("• " + note);
        }

        OnPropertyChanged(nameof(HasPlannedProfiles));
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(NextText));
        NextCommand.NotifyCanExecuteChanged();
        RefreshWeekPreview();
    }

    private void OnPlannedProfileChanged(object? sender, PropertyChangedEventArgs e)
    {
        RefreshWeekPreview();
        OnPropertyChanged(nameof(NextText));
        NextCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Imported schedules aren't copied (ADR 18): the blocker they came from keeps enforcing them.</summary>
    private void RefreshWeekPreview()
    {
        WeekPreview = "Schedules stay with the blocker they came from, which keeps enforcing them. Plan your days in Plan.";
    }

    private async Task ImportAsync()
    {
        List<PlannedProfileRowViewModel> included = PlannedProfiles.Where(row => row.IsIncluded).ToList();
        if (included.Count == 0 && !CopyUsageToHistory)
        {
            Summary = "Nothing was imported. You can run this assistant again from Settings › Setup.";
            return;
        }

        IsBusy = true;
        var summary = new List<string>();
        try
        {
            if (included.Count > 0)
            {
                List<PlannedProfile> profiles = included
                    .Select(row => row.Planned with { Profile = row.Planned.Profile with { Name = NameOf(row) } })
                    .ToList();
                var plan = new ImportPlan(profiles, _plan.Notes);
                PendingChanges? pending = await _configuration.UpdateAsync(document => plan.ApplyTo(document));
                _hasImported = true;
                summary.Add($"Imported {profiles.Count} profile(s).");
                if (pending is not null)
                {
                    summary.Add("Some of it loosens your setup, so it takes effect after the countdown (see Settings › Guards).");
                }
            }

            if (CopyUsageToHistory && CanCopyUsageToHistory)
            {
                int copied = await CopyUsageAsync();
                summary.Add($"Copied {copied} stretch(es) of Cold Turkey usage into History.");
            }
        }
        finally
        {
            IsBusy = false;
        }

        Summary = string.Join(" ", summary);
    }

    private async Task<int> CopyUsageAsync()
    {
        ColdTurkeyDataFiles files = _coldTurkeyFiles!;
        DateTimeOffset since = _time.GetUtcNow() - HistoryPeriod;
        try
        {
            IReadOnlyList<ActivitySegment> segments = await Task.Run(() =>
                ColdTurkeyUsageReader.ReadSegments(files.BrowserStatsDatabase, files.AppStatsDatabase, since));
            foreach (ActivitySegment segment in segments)
            {
                await _activityLog.RecordSegmentAsync(segment);
            }

            return segments.Count;
        }
        catch (FormatException)
        {
            return 0;
        }
    }

    private static string NameOf(PlannedProfileRowViewModel row)
    {
        string name = row.Name.Trim();
        return name.Length > 0 ? name : row.Planned.Profile.Name;
    }

    private void AddSource(DetectedImport detected)
    {
        Sources.Add(new DetectedSourceRowViewModel(detected));
        OnPropertyChanged(nameof(HasSources));
    }

    /// <summary>One entry per line; lines without a path are also split at spaces and commas.</summary>
    private static List<string> SplitPaste(string text)
    {
        var entries = new List<string>();
        foreach (string rawLine in text.Split('\n', '\r'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.Contains('\\'))
            {
                entries.Add(line);
            }
            else
            {
                entries.AddRange(line.Split(new[] { ' ', '\t', ',', ';' }, StringSplitOptions.RemoveEmptyEntries));
            }
        }

        return entries;
    }

    // ADR 39: one row per Cold Turkey block with what's assigned now; the re-arm switch and re-enable times (ADR 37).
    private void LoadColdTurkeyRows()
    {
        foreach (ColdTurkeySetupRow row in ColdTurkeyRows)
        {
            row.PropertyChanged -= OnColdTurkeyRowChanged;
        }

        ColdTurkeyRows.Clear();
        if (ColdTurkey?.Blocks is not { } blocks || Keys is null)
        {
            return;
        }

        DateTime now = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _time.LocalTimeZone).DateTime;
        foreach (AccountabiliBuddy.Core.Import.ColdTurkeyBlockState block in blocks.Blocks.OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var row = new ColdTurkeySetupRow(block, Keys.Held.FirstOrDefault(held => held.Name == block.Name), now);
            row.PropertyChanged += OnColdTurkeyRowChanged;
            ColdTurkeyRows.Add(row);
        }

        RearmOn = Keys.RearmOn;
        DayPlan plan = _configuration.Current.DayPlan;
        WorkdayReenable = (plan.TypicalTemplate(workday: true) ?? plan.Workday).Rules.ReenableAt.ToTimeSpan();
        OffDayReenable = (plan.TypicalTemplate(workday: false) ?? plan.OtherDay).Rules.ReenableAt.ToTimeSpan();
        OnPropertyChanged(nameof(ColdTurkeyNotPro));
        OnPropertyChanged(nameof(NextText));
    }

    // Ticking a block decides whether the spare key page follows: Next/Finish and the step count follow it.
    private void OnColdTurkeyRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(NextText));
        OnPropertyChanged(nameof(StepNumberText));
    }

    /// <summary>Reads Cold Turkey's settings again after the user changed them there.</summary>
    [RelayCommand]
    private void CheckColdTurkeyAgain()
    {
        ColdTurkey?.RefreshNow();
        if (ColdTurkey?.Blocks is not { } blocks)
        {
            return;
        }

        DateTime now = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _time.LocalTimeZone).DateTime;
        foreach (ColdTurkeySetupRow row in ColdTurkeyRows)
        {
            if (blocks.Blocks.FirstOrDefault(b => b.Name == row.Name) is { } block)
            {
                row.Update(block, now);
            }
        }
    }

    private async Task SaveColdTurkeyAsync()
    {
        if (Keys is null)
        {
            return;
        }

        // Blocks held nowhere are left out; blocks Cold Turkey no longer has keep their assignment.
        List<HeldBlock> held = ColdTurkeyRows.Where(row => row.IsUsed).Select(row => row.ToHeld()).ToList();
        held.AddRange(Keys.Held.Where(old => ColdTurkeyRows.All(row => row.Name != old.Name)));
        await Keys.SaveHeldAsync(held);
        await Keys.SetRearmAsync(RearmOn);

        TimeOnly workday = TimeOnly.FromTimeSpan(WorkdayReenable ?? TimeSpan.Zero);
        TimeOnly offDay = TimeOnly.FromTimeSpan(OffDayReenable ?? TimeSpan.Zero);
        DayPlan plan = _configuration.Current.DayPlan;
        // Every template that is a workday one gets the workday time, every other one the off-day time.
        if (plan.Templates.Any(template => template.Template.Rules.ReenableAt != (plan.IsWorkdayTemplate(template.Id) ? workday : offDay)))
        {
            await _configuration.UpdateAsync(document => document with
            {
                DayPlan = document.DayPlan with
                {
                    Templates = document.DayPlan.Templates
                        .Select(template => template with
                        {
                            Template = template.Template with
                            {
                                Blocks = template.Template.Rules with { ReenableAt = document.DayPlan.IsWorkdayTemplate(template.Id) ? workday : offDay },
                            },
                        })
                        .ToList(),
                },
            });
        }
    }

    private List<AssistantStep> VisibleSteps()
    {
        if (_whatsNew is not null)
        {
            var steps = _whatsNew.ToList();
            if (steps.Contains(AssistantStep.ColdTurkeyKeys) && NeedsSpareKeyPage && !steps.Contains(AssistantStep.SpareKey))
            {
                steps.Insert(steps.IndexOf(AssistantStep.ColdTurkeyKeys) + 1, AssistantStep.SpareKey);
            }

            // The Tasks redesign's introduction leads to the view chooser.
            if (steps.Contains(AssistantStep.TasksRedesign) && TaskViewChooser is not null && !steps.Contains(AssistantStep.TaskViewChooser))
            {
                steps.Insert(steps.IndexOf(AssistantStep.TasksRedesign) + 1, AssistantStep.TaskViewChooser);
            }

            steps.Add(AssistantStep.Done);
            return steps;
        }

        return AssistantFlow.Steps(IsQuick, Identity is not null, Types is not null, HasUsage, _joined,
            HasColdTurkey, NeedsSpareKeyPage, CanRestore, TaskViewChooser is not null, OffersRingChoice).ToList();
    }

    // As NextAsync: the spare key page follows only when no key is written down yet and a block is ticked.
    private bool NeedsSpareKeyPage => Keys is { HasSpareKey: false } && ColdTurkeyRows.Any(row => row.IsUsed);

    private void OnSessionStateChanged(object? sender, SessionState state)
    {
        IsLocked = _sessions.IsEnforcing;
    }
}
