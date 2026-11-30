using AccountabiliBuddy.App.ViewModels;
using AccountabiliBuddy.AppChecks.Archive;
using AccountabiliBuddy.AppChecks.Calendar;
using AccountabiliBuddy.AppChecks.Goals;
using AccountabiliBuddy.AppChecks.Labels;
using AccountabiliBuddy.AppChecks.Lunch;
using AccountabiliBuddy.AppChecks.Settings;
using AccountabiliBuddy.AppChecks.Shared;
using AccountabiliBuddy.AppChecks.Shell;
using AccountabiliBuddy.AppChecks.Sync;
using AccountabiliBuddy.AppChecks.Tasks;
using AccountabiliBuddy.AppChecks.TodayPage;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using G = AccountabiliBuddy.Core.Goals;
using GS = AccountabiliBuddy.App.Services.Goals;
using MI = Material.Icons.MaterialIconKind;

namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>
/// SR1-P2 (PC): the steps tiles and the steps row (B10 of the plan check: Health Connect / Pixel Watch tiles are two ways of counting ONE steps source,
/// "Selected" / "Use this" / "Add", never "Added"; the All / Watch / Phone choice on the row), a switch recounting every covered day, ST4's per-entry
/// devices in the goal editor (chip, per-device lines, the "counts on none" warning, one entry per kind and text, an untouched save keeps the entry),
/// the pick-list sources (this PC's own history and entries already in goals, nothing else) and the PC's counting by entry device. Names start with "sr1p2/".
/// </summary>
internal static class StepsTilesChecks
{
    delegate void Chk(string name, bool ok, string? detail = "");

    static readonly Guid IdA = Guid.Parse("a0000000-0000-0000-0000-0000000000a2");
    static readonly Guid IdB = Guid.Parse("b0000000-0000-0000-0000-0000000000b2");
    static readonly Guid IdC = Guid.Parse("c0000000-0000-0000-0000-0000000000c2");
    private static readonly string AppRoot = RepoPaths.Root + "/src/AccountabiliBuddy.App/";

    static GoalEditorLookups Lookups(bool phone = true, string? main = null, bool android = false, IReadOnlyList<G.GoalAppMatch>? fromGoals = null, GS.GoalScreenTimeSeen? seen = null)
        => new([], [], false, [], false, GroupHasPhone: phone, InSyncGroup: phone, Seen: seen ?? new GS.GoalScreenTimeSeen(
                [new AppSiteUsage("Code", null, TimeSpan.FromHours(3)), new AppSiteUsage("chrome", "youtube.com", TimeSpan.FromHours(2))], name => name),
            SelfDeviceId: IdA, SelfDeviceName: "SA",
            OtherDevices: [new GoalChoice(IdB.ToString(), "Laptop", MI.Laptop, IsPc: true), new GoalChoice(IdC.ToString(), "Pixel", MI.Cellphone)], GoalsSyncOn: true,
            MainPhoneName: main, FromGoals: fromGoals, HasAndroidDevice: android);

    static G.Goal Goal(IReadOnlyList<G.GoalSourceRule> rules, G.GoalKind kind = G.GoalKind.Amount)
        => new(Guid.NewGuid(), GS.GoalDefaults.WorkAreaId, "g", "monitor", "#2E7D6B", kind, new G.GoalTarget(G.GoalPeriod.Day, 9000, G.GoalUnit.Steps), rules,
            DateTimeOffset.Parse("2026-11-01T00:00:00Z"), 5, DateTimeOffset.Parse("2026-11-01T00:00:00Z"));

    static GoalSourceTileViewModel Tile(GoalSourcesEditorViewModel editor, string key) => editor.Tiles.First(tile => tile.Key == key);

    static string Describe(GoalSourcesEditorViewModel editor) =>
        $"HC:{Tile(editor, "healthConnect").ButtonText}/{Tile(editor, "healthConnect").IsSelected} PW:{Tile(editor, "pixelWatch").ButtonText}/{Tile(editor, "pixelWatch").IsSelected}";

    public static async Task RunAsync(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string? detail = "") => check("sr1p2/" + name, ok, detail ?? string.Empty);
        Tiles(Check);
        Counting(Check);
        EntryDevices(Check);
        PickLists(Check);
        await SourceCountingAsync(Check);
        Scans(Check);
    }

    // ---- B10: the tile and row mapping ----
    private static void Tiles(Chk Check)
    {
        var editor = new GoalSourcesEditorViewModel();
        editor.Load(Goal([]), Lookups());
        GoalSourceTileViewModel hc = Tile(editor, "healthConnect");
        GoalSourceTileViewModel pw = Tile(editor, "pixelWatch");
        Check("b10/none: with no steps source both tiles say Add and neither is selected", hc.ButtonText == "Add" && pw.ButtonText == "Add" && !hc.IsSelected && !pw.IsSelected && hc.CanAdd && pw.CanAdd, Describe(editor));

        hc.AddCommand.Execute(null);
        G.GoalSourceRule created = editor.Build(null).Single(rule => rule.Type == G.GoalSourceType.HealthSteps);
        Check("b10/add-health-connect: Add on the Health Connect tile makes the one rule counting all", created.StepsFrom is null && editor.Rows.Count == 1);
        Check("b10/all: all = Health Connect Selected, Pixel Watch Use this, segmented All, text 'Health Connect · steps'",
            hc.ButtonText == "Selected" && hc.IsSelected && pw.ButtonText == "Use this" && !pw.IsSelected && editor.Rows[0].StepsAll && !editor.Rows[0].StepsWatch && !editor.Rows[0].StepsPhone
            && editor.Rows[0].Title == "Health Connect · steps", Describe(editor));
        Check("b10/selected-does-nothing: a tap on the selected tile does nothing (can't run, nothing changes)", !hc.CanAdd && !hc.AddCommand.CanExecute(null));
        int changes = 0;
        editor.Changed += (_, _) => changes++;
        hc.AddCommand.Execute(null);
        Check("b10/selected-does-nothing: forcing it changes nothing and raises no change", changes == 0 && editor.Rows.Count == 1 && editor.Rows[0].StepsAll);

        pw.AddCommand.Execute(null);
        Check("b10/watch: a tap on Pixel Watch switches the ONE rule to Watch (never a second rule); once Changed",
            editor.Rows.Count == 1 && editor.Build(null).Count(rule => rule.Type == G.GoalSourceType.HealthSteps) == 1
            && editor.Build(null).First(rule => rule.Type == G.GoalSourceType.HealthSteps).StepsFrom == G.GoalStepsFrom.Watch && changes == 1, $"{editor.Rows.Count} rows, {changes} changes");
        Check("b10/watch: Watch = Pixel Watch Selected, Health Connect Use this, segmented Watch, the long row text",
            pw.ButtonText == "Selected" && pw.IsSelected && hc.ButtonText == "Use this" && !hc.IsSelected && editor.Rows[0].StepsWatch
            && editor.Rows[0].Title == "Pixel Watch · steps (your phone's on days without watch steps)", Describe(editor));

        editor.Rows[0].StepsPhone = true;
        Check("b10/phone: Phone (the row's control) = Health Connect Selected, Pixel Watch Use this, text 'This phone · steps'",
            hc.ButtonText == "Selected" && hc.IsSelected && pw.ButtonText == "Use this" && !pw.IsSelected && editor.Rows[0].StepsPhone
            && editor.Rows[0].Title == "This phone · steps" && editor.Build(null).First(rule => rule.Type == G.GoalSourceType.HealthSteps).StepsFrom == G.GoalStepsFrom.Phone, Describe(editor));
        pw.AddCommand.Execute(null);
        Check("b10/phone-to-watch: Pixel Watch from Phone switches to Watch", editor.Rows[0].StepsWatch);
        hc.AddCommand.Execute(null);
        Check("b10/watch-to-all: Health Connect from Watch switches to All (not Phone)", editor.Rows[0].StepsAll && editor.Rows.Count == 1);
        editor.Rows[0].StepsPhone = true;
        hc.AddCommand.Execute(null);
        Check("b10/phone-health-connect: Health Connect is Selected while Phone, so its tap does nothing (the row's control sets All)", editor.Rows[0].StepsPhone);

        // never "Added" on a steps tile, in any state
        var states = new List<string>();
        foreach (G.GoalStepsFrom? from in new G.GoalStepsFrom?[] { null, G.GoalStepsFrom.Watch, G.GoalStepsFrom.Phone })
        {
            var e = new GoalSourcesEditorViewModel();
            e.Load(Goal([new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.HealthSteps) { StepsFrom = from }]), Lookups());
            states.Add(Tile(e, "healthConnect").ButtonText + "/" + Tile(e, "pixelWatch").ButtonText);
        }

        states.Add(Tile(editor, "healthConnect").ButtonText);
        Check("b10/never-added: a steps tile never says Added; an opened goal shows its selection", states.All(text => !text.Contains("Added")) && states[0] == "Selected/Use this" && states[1] == "Use this/Selected" && states[2] == "Selected/Use this", string.Join(", ", states));

        // Add on an empty goal from the Pixel Watch tile creates a Watch rule
        var fresh = new GoalSourcesEditorViewModel();
        fresh.Load(Goal([]), Lookups());
        Tile(fresh, "pixelWatch").AddCommand.Execute(null);
        Check("b10/add-pixel-watch: Add on the Pixel Watch tile makes the rule with Watch",
            fresh.Build(null).Single(rule => rule.Type == G.GoalSourceType.HealthSteps).StepsFrom == G.GoalStepsFrom.Watch && Tile(fresh, "pixelWatch").ButtonText == "Selected");
        fresh.Rows[0].StepsAll = true;
        Check("b10/row-all: the row's All sets all (null)", fresh.Build(null).Single(rule => rule.Type == G.GoalSourceType.HealthSteps).StepsFrom is null && Tile(fresh, "healthConnect").IsSelected);
        fresh.Rows[0].StepsAll = false; // a false never sets anything
        Check("b10/row-false: unchecking a segment sets nothing", fresh.Rows[0].StepsAll);

        // other tiles keep their meaning
        var other = new GoalSourcesEditorViewModel();
        other.Load(Goal([new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.Hand)]), Lookups());
        Check("b10/other-tiles: Tick by hand keeps 'Added' and can't be added twice", Tile(other, "hand").ButtonText == "Added" && !Tile(other, "hand").CanAdd && !Tile(other, "hand").IsStepsTile);
        Check("b10/phone-needed: the tiles still need a phone in the group (NG1), and a goal that has one keeps its row",
            !new GoalSourcesEditorViewModel().Also(e => e.Load(Goal([]), Lookups(phone: false))).Tiles.Any(tile => tile.IsStepsTile));

        // row text: the main phone is named only when one is set
        var withMain = new GoalSourcesEditorViewModel();
        withMain.Load(Goal([new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.HealthSteps)]), Lookups(main: "Pixel 8"));
        var noMain = new GoalSourcesEditorViewModel();
        noMain.Load(Goal([new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.HealthSteps)]), Lookups());
        Check("b10/main-phone: the row's detail names the main phone when one is set, and not otherwise",
            withMain.Rows[0].Detail.Contains("Pixel 8") && withMain.Rows[0].Detail.Contains("main phone") && !noMain.Rows[0].Detail.Contains("main phone"));
        withMain.Rows[0].StepsWatch = true;
        Check("b10/detail-follows: the detail follows the choice (and still names the main phone)",
            withMain.Rows[0].Detail.StartsWith("Steps your watch recorded") && withMain.Rows[0].Detail.Contains("Pixel 8"));

        // SHOULD-2: Android devices in the group but none counting steps (no main phone, none without a role)
        var steps = new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.HealthSteps);
        var noCounter = new GoalSourcesEditorViewModel();
        noCounter.Load(Goal([steps]), Lookups(phone: false, android: true));
        var noPhones = new GoalSourcesEditorViewModel();
        noPhones.Load(Goal([steps]), Lookups(phone: false) with { InSyncGroup = true });
        Check("s2/no-counter: Android devices but none counting says 'Set a main phone to count steps.', not 'No phone is in your group'",
            noCounter.Rows[0].Detail.Contains("Set a main phone to count steps.") && !noCounter.Rows[0].Detail.Contains("No phone is in your group") && noPhones.Rows[0].Detail.Contains("No phone is in your group now"));
        var sleep = new GoalSourcesEditorViewModel();
        sleep.Load(Goal([new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.HealthSleep)]), Lookups(phone: false, android: true));
        Check("s2/no-counter-sleep: the sleep row says to set a main phone to count sleep", sleep.Rows[0].Detail.Contains("Set a main phone to count sleep."));

        // an unrelated field keeps the rule's other values (the switch is the only change)
        var original = new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.HealthSteps, Automatic: false) { StepsFrom = G.GoalStepsFrom.Watch };
        var keep = new GoalSourcesEditorViewModel();
        keep.Load(Goal([original]), Lookups());
        Check("b10/untouched: an untouched save keeps the rule exactly (id, switch, class)", keep.Build(null)[0] == original);
        Check("b10/deep-work: Deep work's sources stay locked: the steps tiles can't be used",
            !new GoalSourcesEditorViewModel().Also(e => e.Load(Goal([]) with { BuiltIn = true }, Lookups())).Tiles.First(tile => tile.Key == "pixelWatch").CanAdd);
    }

    // ---- a switch recounts every day still covered (Core counting through the editor's output) ----
    private static void Counting(Chk Check)
    {
        DateOnly today = new(2026, 11, 15);
        var goalId = Guid.NewGuid();
        Guid phone = IdC;
        G.GoalEntry Entry(int daysAgo, double value, G.GoalStepsFrom? word)
            => new(Guid.NewGuid(), goalId, today.AddDays(-daysAgo), null, value, G.GoalEntrySource.HealthConnect, DateTimeOffset.Parse("2026-11-15T10:00:00Z"), 0, null, phone, word);
        G.GoalEntry[] entries = [Entry(0, 2000, G.GoalStepsFrom.Phone), Entry(1, 6000, G.GoalStepsFrom.Watch), Entry(2, 8000, null), Entry(3, 7000, G.GoalStepsFrom.Watch), Entry(4, 1000, G.GoalStepsFrom.Phone)];
        var rule = new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.HealthSteps);
        G.Goal baseGoal = Goal([rule]) with { Id = goalId };
        var data = new G.GoalSourceData([], entries, TimeZoneInfo.Utc, null, true, new SyncSteps(5555, DateTimeOffset.Parse("2026-11-15T10:00:00Z"), [new SyncStepDay(today.AddDays(-5), 11000)]), null);

        (bool Has, double Value)[] Days(G.GoalStepsFrom? from)
        {
            // The goal as the editor would save it after the switch.
            var editor = new GoalSourcesEditorViewModel();
            editor.Load(baseGoal, Lookups());
            editor.Rows[0].SetStepsFrom(from);
            G.Goal goal = baseGoal with { Sources = editor.Build(null) };
            return Enumerable.Range(0, 6).Select(ago => { G.GoalDayState state = G.GoalCounting.Day(goal, data, today.AddDays(-ago), today); return (state.HasValue, state.Value); }).ToArray();
        }

        (bool, double)[] all = Days(null);
        (bool, double)[] watch = Days(G.GoalStepsFrom.Watch);
        (bool, double)[] phoneOnly = Days(G.GoalStepsFrom.Phone);
        Check("recount/all: all counts every entry of every covered day (and the synced total's day)",
            all[0] == (true, 2000) && all[1] == (true, 6000) && all[2] == (true, 8000) && all[3] == (true, 7000) && all[4] == (true, 1000) && all[5] == (true, 11000), string.Join(",", all));
        Check("recount/watch: a switch to Watch recounts the days at once: a watch day keeps its steps, a phone fallback day counts the phone's, a day with no word keeps its entry, the synced total stops counting",
            watch[0] == (true, 2000) && watch[1] == (true, 6000) && watch[2] == (true, 8000) && watch[3] == (true, 7000) && watch[4] == (true, 1000) && !watch[5].Item1, string.Join(",", watch));
        Check("recount/phone: a switch to Phone recounts: only phone-class days (and word-less days) count; watch-only days have no value",
            phoneOnly[0] == (true, 2000) && !phoneOnly[1].Item1 && phoneOnly[2] == (true, 8000) && !phoneOnly[3].Item1 && phoneOnly[4] == (true, 1000) && !phoneOnly[5].Item1, string.Join(",", phoneOnly));
        Check("recount/differs: all three choices give different day lists (the switch is not a no-op)", !all.SequenceEqual(watch) && !watch.SequenceEqual(phoneOnly) && !all.SequenceEqual(phoneOnly));
        // the day panel's entry word
        G.Goal watchGoal = baseGoal with { Sources = [rule with { StepsFrom = G.GoalStepsFrom.Watch }] };
        G.Goal phoneGoal = baseGoal with { Sources = [rule with { StepsFrom = G.GoalStepsFrom.Phone }] };
        Check("word/watch-goal: the day says the class its entry used (Watch on a watch day, Phone on a fallback day)",
            GoalDetailViewModel.StepsWordOf(watchGoal, data, today.AddDays(-1)) == G.GoalStepsFrom.Watch && GoalDetailViewModel.StepsWordOf(watchGoal, data, today) == G.GoalStepsFrom.Phone);
        Check("word/phone-goal: a phone goal ignores a watch word", GoalDetailViewModel.StepsWordOf(phoneGoal, data, today.AddDays(-1)) is null && GoalDetailViewModel.StepsWordOf(phoneGoal, data, today) == G.GoalStepsFrom.Phone);
        Check("word/all-goal: an all goal and a word-less day have no word", GoalDetailViewModel.StepsWordOf(baseGoal, data, today) is null && GoalDetailViewModel.StepsWordOf(watchGoal, data, today.AddDays(-2)) is null);
        string Line(G.Goal goal, DateOnly day, G.GoalStepsFrom? word)
        {
            var panel = new GoalDayPanelViewModel(_ => Task.FromResult(GS.GoalChangeResult.Applied), () => DateTimeOffset.Parse("2026-11-15T10:00:00Z"), _ => null);
            panel.Show(goal, G.GoalCounting.Day(goal, data, day, today), today, word);
            return panel.Source.ToLowerInvariant(); // the panel capitalises the first word
        }

        Check("word/panel: the panel says 'from your watch' / 'from your phone (no watch steps that day)' / 'from your phone' / 'from Health Connect'",
            Line(watchGoal, today.AddDays(-1), G.GoalStepsFrom.Watch).Contains("from your watch") && Line(watchGoal, today, G.GoalStepsFrom.Phone).Contains("from your phone (no watch steps that day)")
            && Line(phoneGoal, today, G.GoalStepsFrom.Phone).Contains("from your phone") && !Line(phoneGoal, today, G.GoalStepsFrom.Phone).Contains("no watch steps")
            && Line(baseGoal, today, null).Contains("from health connect"),
            Line(watchGoal, today.AddDays(-1), G.GoalStepsFrom.Watch) + " | " + Line(watchGoal, today, G.GoalStepsFrom.Phone) + " | " + Line(phoneGoal, today, G.GoalStepsFrom.Phone) + " | " + Line(baseGoal, today, null));
    }

    // ---- ST4: per-entry devices in the editor ----
    private static (GoalSourcesEditorViewModel Editor, GoalSourceRowViewModel Row) ScreenRow(G.GoalSourceRule? rule = null, GoalEditorLookups? lookups = null, bool tickAll = true)
    {
        var editor = new GoalSourcesEditorViewModel();
        G.GoalSourceRule start = rule ?? new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.ScreenTime, CreatedOn: IdA);
        editor.Load(Goal([start], G.GoalKind.Time), lookups ?? Lookups());
        GoalSourceRowViewModel row = editor.Rows[0];
        if (rule is null)
        {
            foreach (string text in new[] { "youtube.com", "chrome.exe", "com.instagram.android", "Discord" })
            {
                row.AddText = text;
                row.AddEntryCommand.Execute(null);
            }
        }

        if (tickAll)
        {
            foreach (GoalDeviceOptionViewModel device in row.Devices.Skip(1))
            {
                device.IsChecked = true;
            }
        }

        return (editor, row);
    }

    private static void EntryDevices(Chk Check)
    {
        (GoalSourcesEditorViewModel editor, GoalSourceRowViewModel row) = ScreenRow();
        Check("st4/choices: every entry's chip lists the three ticked devices, all ticked; the chip shows with 2 or more ticked",
            row.Entries.All(entry => entry.DeviceChoices.Count == 3 && entry.DeviceChoices.All(choice => choice.IsChecked) && entry.ShowsDevices && entry.DevicesText == "All ticked devices" && entry.AllTicked));
        Check("st4/default-save: an entry nobody touched saves with no device list (counts on every ticked device)", editor.Build(null)[0].Apps!.All(match => match.Devices is null));

        // phone-only Instagram, not-the-phone YouTube
        row.Entries[2].DeviceChoices[0].IsChecked = false;
        row.Entries[2].DeviceChoices[1].IsChecked = false;
        row.Entries[0].DeviceChoices[2].IsChecked = false;
        IReadOnlyList<G.GoalAppMatch> apps = editor.Build(null)[0].Apps!;
        Check("st4/pick-devices: unticking boxes on an entry stores its own list (ids only), the others stay null",
            apps[2].Devices is [var only] && only == IdC && apps[0].Devices is { Count: 2 } two && two.Contains(IdA) && two.Contains(IdB) && apps[1].Devices is null && apps[3].Devices is null);
        Check("st4/chip-text: the chip says which devices (SA, Laptop / Pixel)", row.Entries[0].DevicesText == "SA, Laptop" && row.Entries[2].DevicesText == "Pixel" && !row.Entries[0].AllTicked, row.Entries[0].DevicesText + " | " + row.Entries[2].DevicesText);
        row.Entries[2].DeviceChoices[0].IsChecked = true;
        row.Entries[2].DeviceChoices[1].IsChecked = true;
        Check("st4/all-again: every box ticked again is 'all ticked devices' again (no list)", row.Entries[2].AllTicked && editor.Build(null)[0].Apps![2].Devices is null);
        row.Entries[2].AllTicked = false;
        Check("st4/all-box: unticking 'All ticked devices' makes an explicit list of all of them", editor.Build(null)[0].Apps![2].Devices is { Count: 3 });
        row.Entries[2].AllTicked = true;
        Check("st4/all-box: ticking it again clears the list", editor.Build(null)[0].Apps![2].Devices is null);

        // per-device lines
        row.Entries[2].DeviceChoices[0].IsChecked = false;
        row.Entries[2].DeviceChoices[1].IsChecked = false;
        string Section(int i) => row.Sections[i].Name + ": " + row.Sections[i].Text;
        Check("st4/sections: a line per ticked device lists what counts there (programs and sites on a PC, phone apps on the phone, names anywhere)",
            row.ShowsSections && row.Sections.Count == 3 && Section(0) == "SA: youtube.com, chrome.exe, Discord" && Section(1) == "Laptop: youtube.com, chrome.exe, Discord" && Section(2) == "Pixel: com.instagram.android, chrome.exe, Discord".Replace("chrome.exe, ", string.Empty),
            string.Join(" | ", Enumerable.Range(0, row.Sections.Count).Select(Section)));

        // counts nowhere
        row.Entries[3].AllTicked = false;
        foreach (GoalEntryDeviceChoiceViewModel choice in row.Entries[3].DeviceChoices.ToList())
        {
            choice.IsChecked = false;
        }

        Check("st4/nowhere: an entry with no device ticked warns 'Counts on none of the ticked devices' and shows 'No device'; the save keeps the empty list",
            row.Entries[3].CountsNowhere && row.Entries[3].NowhereText == "Counts on none of the ticked devices" && row.Entries[3].DevicesText == "No device" && editor.Build(null)[0].Apps![3].Devices is { Count: 0 });
        Check("st4/nowhere-others: other entries do not warn", !row.Entries[0].CountsNowhere && !row.Entries[1].CountsNowhere);
        row.Entries[3].AllTicked = true;
        Check("st4/nowhere-cleared: all ticked clears the warning", !row.Entries[3].CountsNowhere);

        // a device with nothing: the line says so
        (GoalSourcesEditorViewModel e2, GoalSourceRowViewModel r2) = ScreenRow();
        foreach (GoalAppEntryViewModel entry in r2.Entries)
        {
            entry.DeviceChoices[1].IsChecked = false;
        }

        Check("st4/section-empty: a ticked device no entry counts on says 'Nothing counts here'", r2.Sections[1].IsEmpty && r2.Sections[1].Text == "Nothing counts here" && !r2.Sections[0].IsEmpty);

        // ticking and unticking devices on the source moves the chips
        (GoalSourcesEditorViewModel e3, GoalSourceRowViewModel r3) = ScreenRow();
        r3.Entries[2].DeviceChoices[0].IsChecked = false;
        r3.Entries[2].DeviceChoices[1].IsChecked = false; // Pixel only
        r3.Devices[2].IsChecked = false; // untick Pixel on the source
        Check("st4/source-untick: unticking a device on the source drops its box from every chip; an entry that listed only it now counts nowhere (warns)",
            r3.Entries[0].DeviceChoices.Count == 2 && r3.Entries[2].CountsNowhere && r3.Entries[2].ShowsDevices && r3.Entries[2].DevicesText == "1 other device" && r3.Sections.Count == 2, r3.Entries[2].DevicesText);
        r3.Devices[2].IsChecked = true;
        Check("st4/source-retick: ticking it again brings the box back, ticked as the entry's list says", r3.Entries[2].DeviceChoices.Count == 3 && r3.Entries[2].DeviceChoices[2].IsChecked && !r3.Entries[2].DeviceChoices[0].IsChecked && !r3.Entries[2].CountsNowhere);

        // one device: no chip unless the entry names devices
        (GoalSourcesEditorViewModel e4, GoalSourceRowViewModel r4) = ScreenRow(tickAll: false);
        Check("st4/one-device: with one device ticked an ordinary entry has no chip and the sections are hidden", !r4.Entries[0].ShowsDevices && !r4.ShowsSections && r4.Sections.Count == 0);

        // NIT-4: a PC is told by the device's kind, not by its icon
        var kindLookups = Lookups() with { OtherDevices = [new GoalChoice(IdB.ToString(), "Odd", MI.Cellphone, IsPc: true), new GoalChoice(IdC.ToString(), "Sleek", MI.Laptop)] };
        (GoalSourcesEditorViewModel e7, GoalSourceRowViewModel r7) = ScreenRow(null, kindLookups);
        string Line7(int i) => r7.Sections[i].Name + ": " + r7.Sections[i].Text;
        Check("nit4/device-kind: the device kind decides what counts on a line, whatever its icon (a PC with a phone icon counts programs and sites; a phone with a laptop icon counts phone apps)",
            Line7(1) == "Odd: youtube.com, chrome.exe, Discord" && Line7(2) == "Sleek: com.instagram.android, Discord", Line7(1) + " | " + Line7(2));

        // load, untouched save, unknown fields
        var extra = new G.GoalUnknownFields { ["note"] = System.Text.Json.JsonDocument.Parse("\"kept\"").RootElement.Clone() };
        var listed = new G.GoalAppMatch(G.GoalAppMatchKind.Website, "a.com") { Devices = [IdA, IdC], Extra = extra };
        var plain = new G.GoalAppMatch(G.GoalAppMatchKind.Process, "b.exe");
        var rule = new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.ScreenTime, Apps: [listed, plain], CreatedOn: IdA) { Devices = [IdA, IdB, IdC] };
        (GoalSourcesEditorViewModel e5, GoalSourceRowViewModel r5) = ScreenRow(rule, tickAll: false);
        Check("st4/load: a saved entry's list opens as its boxes (SA, Pixel ticked, Laptop not)", r5.Entries[0].DeviceChoices.Select(choice => choice.IsChecked).SequenceEqual([true, false, true]) && r5.Entries[0].DevicesText == "SA, Pixel" && r5.Entries[1].AllTicked);
        IReadOnlyList<G.GoalAppMatch> kept = e5.Build(null)[0].Apps!;
        Check("st4/untouched: an untouched save returns the very same entries (device list and unknown fields kept)", ReferenceEquals(kept[0], listed) && ReferenceEquals(kept[1], plain));
        r5.Entries[0].DeviceChoices[1].IsChecked = true;
        r5.Entries[0].DeviceChoices[2].IsChecked = false;
        G.GoalAppMatch changed = e5.Build(null)[0].Apps![0];
        Check("st4/edit-keeps-extra: changing the devices keeps the entry's unknown fields", changed.Extra is not null && changed.Devices is { Count: 2 } list && list.Contains(IdA) && list.Contains(IdB));
        r5.Entries[0].SelectedKind = GoalAppKindChoice.Of(G.GoalAppMatchKind.Name);
        Check("st4/kind-change-keeps-devices: changing the kind chip keeps the chosen devices", e5.Build(null)[0].Apps![0] is { Kind: G.GoalAppMatchKind.Name, Devices: { Count: 2 } });

        // B7: one entry per kind and text; the duplicate's list joins the first
        var dupRule = new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.ScreenTime, Apps: [new G.GoalAppMatch(G.GoalAppMatchKind.Website, "x.com") { Devices = [IdA] }, new G.GoalAppMatch(G.GoalAppMatchKind.Name, "x.com") { Devices = [IdC] }], CreatedOn: IdA) { Devices = [IdA, IdB, IdC] };
        (GoalSourcesEditorViewModel e6, GoalSourceRowViewModel r6) = ScreenRow(dupRule, tickAll: false);
        r6.Entries[1].SelectedKind = GoalAppKindChoice.Of(G.GoalAppMatchKind.Website);
        IReadOnlyList<G.GoalAppMatch> merged = e6.Build(null)[0].Apps!;
        Check("st4/duplicate: two entries of the same kind and text save as one whose device list joins both", merged.Count == 1 && merged[0].Devices is { Count: 2 } joined && joined.Contains(IdA) && joined.Contains(IdC), merged.Count.ToString());
        r6.Entries[0].AllTicked = true;
        Check("st4/duplicate-all: a twin counting everywhere makes the one entry count everywhere", e6.Build(null)[0].Apps!.Count == 1 && e6.Build(null)[0].Apps![0].Devices is null);
    }

    // ---- the pick-list sources ----
    private static void PickLists(Chk Check)
    {
        IReadOnlyList<G.GoalAppMatch> goalsList =
        [
            new G.GoalAppMatch(G.GoalAppMatchKind.Package, "com.instagram.android"), new G.GoalAppMatch(G.GoalAppMatchKind.Website, "twitter.com"),
            new G.GoalAppMatch(G.GoalAppMatchKind.Process, "Code"), new G.GoalAppMatch(G.GoalAppMatchKind.Website, "youtube.com"),
        ];
        (GoalSourcesEditorViewModel editor, GoalSourceRowViewModel row) = ScreenRow(null, Lookups(fromGoals: goalsList));
        Check("picks/seen: 'Seen on this PC' is this PC's own history only (Code, youtube.com minus the ones listed)", row.Picks.Select(pick => pick.Item.Match.Text).SequenceEqual(["Code"]), string.Join(",", row.Picks.Select(pick => pick.Item.Match.Text)));
        // com.instagram.android is already listed by ScreenRow; Code is offered by the seen list; youtube.com is listed
        Check("picks/goals-filtered: listed entries and the seen list's own items are left out", row.GoalPicks.Select(pick => pick.Item.Match.Text).SequenceEqual(["twitter.com"]));
        row.AddText = "twit";
        Check("picks/goals-typed: typing narrows 'From your goals' too", row.GoalPicks.Count == 1 && row.Picks.Count == 0);
        row.AddText = "nomatch";
        Check("picks/goals-typed-none: no match offers nothing and says so", row.GoalPicks.Count == 0 && row.HasNoGoalPicks);
        row.AddText = string.Empty;
        row.GoalPicks[0].AddCommand.Execute(null);
        Check("picks/goals-add: a tap adds the entry as it is (its kind), for every ticked device, and takes it off the list",
            row.Entries.Last() is { Text: "twitter.com" } entry && entry.SelectedKind.Kind == G.GoalAppMatchKind.Website && entry.AllTicked && row.GoalPicks.Count == 0);
        // a phone app typed for another device
        row.AddText = "com.example.chat";
        row.AddEntryCommand.Execute(null);
        GoalAppEntryViewModel typed = row.Entries.Last();
        typed.DeviceChoices[0].IsChecked = false;
        typed.DeviceChoices[1].IsChecked = false;
        Check("picks/typed-for-another-device: an app id typed here is a phone app and can be given to the phone only",
            typed.SelectedKind.Kind == G.GoalAppMatchKind.Package && editor.Build(null)[0].Apps!.Last() is { Text: "com.example.chat", Devices: [var phoneOnly] } && phoneOnly == IdC);

        // the source of the suggestions
        G.Goal goalA = Goal([new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.ScreenTime, Apps: [new G.GoalAppMatch(G.GoalAppMatchKind.Package, "com.a") { Devices = [IdC] }, new G.GoalAppMatch(G.GoalAppMatchKind.Website, "Site.com")])], G.GoalKind.Time);
        G.Goal goalB = Goal([new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.ScreenTime, Apps: [new G.GoalAppMatch(G.GoalAppMatchKind.Website, "site.COM"), new G.GoalAppMatch(G.GoalAppMatchKind.Process, "x.exe")]),
            new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.Hand)], G.GoalKind.Time);
        IReadOnlyList<G.GoalAppMatch> suggestions = GS.GoalScreenTimeSuggestions.EntriesOf([goalA, goalB, Goal([new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.HealthSteps)])]);
        Check("picks/suggestions: the entries of the goals' screen-time rules, distinct (any case), without their device lists",
            suggestions.Select(match => match.Text).SequenceEqual(["com.a", "Site.com", "x.exe"]) && suggestions.All(match => match.Devices is null), string.Join(",", suggestions.Select(match => match.Text)));
        // no other source: the lookups carry nothing but these two lists, and the App builds them from this PC's history and the goals
        string app = File.ReadAllText(AppRoot + "App.axaml.cs");
        Check("picks/no-new-list: the editor's lookups get the suggestions from the goals and the seen list from this PC's history, nothing from other devices' files",
            app.Contains("GoalScreenTimeSuggestions.EntriesOf(goals.Lists.LiveGoals)") && !System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(AppRoot + "Services/Goals/GoalScreenTimeSuggestions.cs"), @"Received|SyncFile|Device\b.*Seen"));
    }

    // ---- the PC's counting by entry device (GoalScreenTimeSource) ----
    private static async Task SourceCountingAsync(Chk Check)
    {
        var key = SyncKey.FromSecret(Enumerable.Range(41, SyncKey.SecretBytes).Select(i => (byte)i).ToArray());
        var clk = new Clock(new DateTimeOffset(2026, 11, 16, 15, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 11, 16, 15, 0, 0))));
        DateOnly today = DateOnly.FromDateTime(clk.Now.LocalDateTime);
        using var a = new GoalHistoryDevice("SA", IdA, clk, key);
        var protector = new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector();
        var log = new SqliteActivityLog(a.D.Db, protector);
        DateTimeOffset At(int hour, int minute = 0)
        {
            DateTime local = today.ToDateTime(new TimeOnly(hour, minute));
            return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        }

        await log.RecordSegmentAsync(new ActivitySegment(At(9), At(9).AddMinutes(20), "m1", "chrome", "t", "https://www.youtube.com/watch?v=1", Classification.Unknown, null, false));
        await log.RecordSegmentAsync(new ActivitySegment(At(11), At(11).AddMinutes(40), "m1", "Code", "t", null, Classification.Unknown, null, false));
        var source = new GS.GoalScreenTimeSource(log, () => [], name => name, clk);
        await source.RefreshAsync(today.AddDays(-2), today);

        G.GoalSourceRule Rule(params G.GoalAppMatch[] apps) => new(Guid.NewGuid(), G.GoalSourceType.ScreenTime, Apps: apps, CreatedOn: IdA) { Devices = [IdA, IdB] };
        G.Goal GoalOf(G.GoalSourceRule rule) => Goal([rule], G.GoalKind.Time);
        double Today(G.Goal goal, Guid device) => source.ReadingsFor(goal, device, today, today, _ => false).FirstOrDefault(reading => reading.Day == today)?.Value ?? -1;
        var youtube = new G.GoalAppMatch(G.GoalAppMatchKind.Website, "youtube.com");
        var code = new G.GoalAppMatch(G.GoalAppMatchKind.Process, "Code");

        G.Goal everywhere = GoalOf(Rule(youtube, code));
        Check("counting/no-list: entries with no list count on every device the rule counts on (as before)", Today(everywhere, IdA) == 60 && Today(everywhere, IdB) == 60);
        G.Goal split = GoalOf(Rule(youtube with { Devices = [IdB] }, code));
        Check("counting/per-entry: an entry that lists another device is not counted here (this PC counts the rest)", Today(split, IdA) == 40 && Today(split, IdB) == 60, $"{Today(split, IdA)}/{Today(split, IdB)}");
        G.Goal none = GoalOf(Rule(youtube with { Devices = [IdB] }, code with { Devices = [IdB] }));
        Check("counting/none-here: a rule whose entries all name other devices counts nothing here: no counted rule, no read", GS.GoalScreenTimeSource.CountedRules(none, IdA).Count == 0 && Today(none, IdA) == -1 && GS.GoalScreenTimeSource.CountedRules(none, IdB).Count == 1);
        G.Goal emptyList = GoalOf(Rule(youtube with { Devices = [] }, code));
        Check("counting/empty-list: an empty list counts nowhere (the rest still count)", Today(emptyList, IdA) == 40);
        Check("counting/needed-days: no days are needed for a goal whose entries none counts here", source.DaysNeededFrom([none], IdA, today) is null && source.DaysNeededFrom([split], IdA, today) is not null);
        G.Goal unticked = GoalOf(Rule(youtube, code) with { Devices = [IdB] });
        Check("counting/rule-level: a device the rule does not count is still not counted, whatever its entries list", Today(unticked, IdA) == -1 && GS.GoalScreenTimeSource.CountedRules(unticked, IdA).Count == 0);
    }

    // ---- scans: privacy and the unchanged-on-purpose list ----
    private static void Scans(Chk Check)
    {
        string[] files =
        [
            "ViewModels/GoalAppEntryViewModel.cs", "ViewModels/GoalEntryDeviceChoiceViewModel.cs", "ViewModels/GoalDeviceSectionViewModel.cs", "ViewModels/GoalSourceRowViewModel.cs",
            "ViewModels/GoalSourcesEditorViewModel.cs", "ViewModels/GoalSourceTileViewModel.cs", "Services/Goals/GoalScreenTimeSuggestions.cs",
        ];
        bool logs = files.Any(file => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(AppRoot + file), @"ILogger|Console\.Write|Debug\.Write|_log\b|Trace\."));
        Check("scan/no-logging: the new editor code never logs (entry text is private text)", !logs);
        string tile = File.ReadAllText(AppRoot + "ViewModels/GoalSourceTileViewModel.cs");
        Check("scan/no-added-on-steps: the tile's button text says Selected / Use this for a steps tile", tile.Contains("\"Selected\"") && tile.Contains("\"Use this\""));
        string editor = File.ReadAllText(AppRoot + "ViewModels/GoalSourcesEditorViewModel.cs");
        Check("scan/one-rule: a steps tap changes the existing row (SetStepsFrom) and adds only when there is none", editor.Contains("existing.SetStepsFrom(stepsFrom)") && editor.Contains("Add(GoalSourceType.HealthSteps, stepsFrom)"));
        string rowText = File.ReadAllText(AppRoot + "ViewModels/GoalSourceRowViewModel.cs");
        Check("scan/save-uses-core-merge: the row saves entries through Core's one-entry-per-kind-and-text rule", rowText.Contains("GoalAppMatching.OneEntryPerKindAndText("));
        string dialog = File.ReadAllText(AppRoot + "Views/GoalEditorDialog.axaml");
        Check("scan/chip-grid: the Devices chip lays out icon, text and chevron in a Grid (Auto,*,Auto) with the text trimmed, no fixed text width",
            dialog.Contains("ColumnDefinitions=\"Auto,*,Auto\" ColumnSpacing=\"6\"") && !dialog.Contains("DevicesText}\" FontSize=\"12\" MaxWidth") && dialog.Contains("Text=\"{Binding DevicesText}\" FontSize=\"12\" TextTrimming=\"CharacterEllipsis\""));
        Check("scan/amber-ink: the warnings use Ab.AmberInk", dialog.Split("Ab.AmberInk").Length >= 3 && !dialog.Contains("Foreground=\"{DynamicResource Ab.Waiting}\" Text=\"{Binding NowhereText}\""));
        string src = File.ReadAllText(AppRoot + "Services/Goals/GoalScreenTimeSource.cs");
        Check("scan/counting-by-entry: the PC counts through the entry overload of CountsOn", src.Split("GoalAppMatching.CountsOn(rule, match, device)").Length >= 3);
    }

    private static T Also<T>(this T value, Action<T> action)
    {
        action(value);
        return value;
    }
}
