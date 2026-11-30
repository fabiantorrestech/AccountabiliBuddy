using AccountabiliBuddy.App.Services.Sync;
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
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.AppChecks.Sync;

/// <summary>
/// SR1-P1 (the PC side of the Android device roles, ADR 90). Real <see cref="DeviceRolesService"/> over a temp database, a fake clock and a fake
/// environment (send log, configured methods, session, mode). Names start with "dr1p1/". What is checked:
/// - a change of "the phones" waits for this PC's own upload and then the looser-change delay (AccountabiliBuddy), counted from the gate's opening;
/// - the gate reads the CONFIGURED methods and this PC's own puts, for every role change; labels-only changes apply as soon as the gate is open;
/// - a received list is held for the delay counted from first sight, never restarted by a repeat, restarted by another change;
/// - ProductaBuddy applies at once between sessions; a session holds any change of the phones and refuses an edit;
/// - Cancel puts the applied roles back (also a demoted main), never for a received change;
/// - the readers (the PC's alarm, wake estimate, smart bedtime, steps, NG1, HasLinkedPhone, Stats) follow the applied roles.
/// </summary>
internal static class AndroidDeviceRoleChecks
{
    private static readonly string AppRoot = RepoPaths.Root + "/src/AccountabiliBuddy.App/";

    private static readonly DateTimeOffset Now = PhoneSessionFixtures.Now;
    private static readonly Guid A = PhoneSessionFixtures.PhoneA;
    private static readonly Guid B = PhoneSessionFixtures.PhoneB;
    private static readonly Guid Peer = Guid.Parse("77777777-0000-0000-0000-000000000017");

    private sealed class Env
    {
        public bool Session { get; set; }
        public bool Companion { get; set; }
        public string? Locked { get; set; }
        public string[] Methods { get; set; } = [SyncDeviceCard.MethodDrive];
        public Dictionary<string, DateTimeOffset> Puts { get; } = [];
        public HashSet<Guid> Removed { get; } = [];
    }

    private static string Read(string path) => File.ReadAllText(AppRoot + path);

    private static async Task AcceptAsync(SyncTroubleshootingWorld w, SyncFile file)
    {
        byte[] sealedBytes = BitConverter.GetBytes(file.Device.WrittenAt.UtcTicks + w.Received.Devices.Count);
        await w.Received.AcceptAsync(file, SyncDeviceCard.MethodRelay, sealedBytes);
    }

    private static SyncFile Phone(Guid id, string name, int writtenMinutes, DateTimeOffset? alarm = null, SyncSteps? steps = null, SyncWakeEstimate? wake = null,
        SyncSmartBedtime? bedtime = null)
    {
        SyncFile file = PhoneSessionFixtures.FileOf(SyncDeviceCard.KindPhone, name, id, writtenMinutes, null);
        return file with { Device = file.Device with { NextAlarm = alarm }, Steps = steps, WakeEstimate = wake, SmartBedtime = bedtime };
    }

    private static async Task<(SyncTroubleshootingWorld World, Env Env, DeviceRolesService Roles)> CreateAsync(Func<SyncTroubleshootingWorld, Task>? seed = null, bool companion = false)
    {
        SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Now);
        w.Clock.Zone = PhoneSessionFixtures.Zone;
        w.Clock.Now = Now;
        var env = new Env { Companion = companion };
        w.Received.IsRemoved = id => env.Removed.Contains(id);
        if (seed is not null)
        {
            await seed(w);
        }
        else
        {
            await AcceptAsync(w, Phone(A, "Pixel", -3));
            await AcceptAsync(w, Phone(B, "Tablet", -1));
        }

        var roles = new DeviceRolesService(w.Docs)
        {
            Now = () => w.Clock.Now,
            SelfId = () => w.Self,
            Active = () => w.Received.Active,
            RemovedIds = () => env.Removed,
            EditLockedReason = () => env.Locked,
            SessionActive = () => env.Session,
            IsCompanion = () => env.Companion,
            LooserWait = () => TimeSpan.FromMinutes(10),
            NewestPuts = () => env.Puts,
            Methods = () => env.Methods,
            Zone = () => PhoneSessionFixtures.Zone,
        };
        roles.LoadBlocking();
        w.Coordinator.DeviceRoles = roles;
        return (w, env, roles);
    }

    private static async Task Advance(SyncTroubleshootingWorld w, DeviceRolesService roles, int minutes)
    {
        w.Clock.Now += TimeSpan.FromMinutes(minutes);
        await roles.TickAsync();
    }

    private static List<Guid> Phones(DeviceRolesService roles, SyncTroubleshootingWorld w) =>
        roles.ThePhones(w.Received.Active).Select(device => device.File.Device.DeviceId).OrderBy(id => id).ToList();

    public static async Task RunAsync(Chk check)
    {
        await WaitAndGateAsync(check);
        await MethodsAndLabelsAsync(check);
        await SessionAndModeAsync(check);
        await ReceivedAsync(check);
        await CancelAsync(check);
        await ReadersAsync(check);
        await FixRoundAsync(check);
        await CoordinatorAsync(check);
        await RowsAndTextAsync(check);
        SourceScans(check);
    }

    // ---------------------------------------------------------------- the wait and the Drive gate

    private static async Task WaitAndGateAsync(Chk check)
    {
        (SyncTroubleshootingWorld w, Env env, DeviceRolesService roles) = await CreateAsync();
        using (w)
        {
            check("dr1p1/wait: with no roles every Android device is 'the phone' (as before roles)", Phones(roles, w).SequenceEqual(new[] { A, B }.OrderBy(id => id)), "");
            string? refused = await roles.SetRoleAsync(A, SyncDeviceRole.RoleMain);
            check("dr1p1/wait: asking for a main phone is accepted and written into the file at once (sent before it applies)",
                refused is null && roles.ForSync() is { } sent && sent.Any(entry => entry.Id == A && entry.Role == "main"), $"{refused}");
            check("dr1p1/wait: the change is held back: the readers still use both phones", Phones(roles, w).Count == 2 && roles.KindOf(A) == SyncDeviceRoleKind.Unassigned, "");
            check("dr1p1/gate: nothing reached Google Drive yet: 'Waiting to reach Google Drive…' on the device", roles.StatusOf(A) == "Waiting to reach Google Drive…", $"{roles.StatusOf(A)}");
            check("dr1p1/gate: the other phone that leaves 'the phones' shows it too", roles.StatusOf(B) == "Waiting to reach Google Drive…", $"{roles.StatusOf(B)}");

            await Advance(w, roles, 30);
            check("dr1p1/gate: 30 minutes with no upload to Google Drive: still waiting, never applied (the delay has not started)",
                Phones(roles, w).Count == 2 && roles.StatusOf(A) == "Waiting to reach Google Drive…", "");

            // The PC's upload reaches Drive: this PC's own send log, written at or after the change.
            env.Puts[SyncDeviceCard.MethodDrive] = w.Clock.Now;
            await Advance(w, roles, 2);
            string expected = "On Google Drive · applies at 3:42 PM";
            check("dr1p1/gate: once this PC's upload reached Google Drive: 'On Google Drive · applies at <12-hour time>' (10 minutes on)", roles.StatusOf(A) == expected,
                $"{roles.StatusOf(A)} (wanted {expected})");
            await Advance(w, roles, 9);
            check("dr1p1/wait: 9 minutes after the gate opened: not applied (AccountabiliBuddy waits the looser-change delay from the gate's opening)",
                Phones(roles, w).Count == 2, "");
            await Advance(w, roles, 1);
            check("dr1p1/wait: 10 minutes after the gate opened: applied; 'the phone' is now the main phone only", Phones(roles, w).SequenceEqual(new[] { A }), $"{string.Join(",", Phones(roles, w))}");
            check("dr1p1/wait: then the row says 'Applied'", roles.StatusOf(A) == "Applied", $"{roles.StatusOf(A)}");
            check("dr1p1/wait: labels follow the applied roles (Main phone, Other device)", roles.LabelOf(A) == "Main phone" && roles.LabelOf(B) == "Other device", $"{roles.LabelOf(A)} / {roles.LabelOf(B)}");
            await Advance(w, roles, 6);
            check("dr1p1/wait: 'Applied' goes away after a few minutes", roles.StatusOf(A) is null, $"{roles.StatusOf(A)}");
        }
    }

    // ---------------------------------------------------------------- configured methods, labels-only changes

    private static async Task MethodsAndLabelsAsync(Chk check)
    {
        // The gate reads the CONFIGURED methods: a Drive that is switched on but has put nothing (broken token) never becomes "nothing to confirm".
        (SyncTroubleshootingWorld w, Env env, DeviceRolesService roles) = await CreateAsync();
        using (w)
        {
            env.Puts[SyncDeviceCard.MethodFolder] = Now.AddHours(1); // the folder works, the configured Drive does not
            await roles.SetRoleAsync(A, "main");
            await Advance(w, roles, 60);
            check("dr1p1/gate: Drive configured but never reached while the folder works: stays waiting (configured methods, not healthy ones)",
                Phones(roles, w).Count == 2 && roles.StatusOf(A) == "Waiting to reach Google Drive…", $"{roles.StatusOf(A)}");
        }

        // No Drive: the methods it has (the shared folder).
        (SyncTroubleshootingWorld w2, Env env2, DeviceRolesService roles2) = await CreateAsync();
        using (w2)
        {
            env2.Methods = [SyncDeviceCard.MethodFolder];
            await roles2.SetRoleAsync(A, "main");
            check("dr1p1/gate: no Drive method: waits for the shared folder instead", roles2.StatusOf(A) == "Waiting to reach the shared folder…", $"{roles2.StatusOf(A)}");
            env2.Puts[SyncDeviceCard.MethodFolder] = w2.Clock.Now;
            await Advance(w2, roles2, 0);
            check("dr1p1/gate: the folder put counts", roles2.StatusOf(A) is { } s && s.StartsWith("On the shared folder · applies at", StringComparison.Ordinal), $"{roles2.StatusOf(A)}");
        }

        // Nothing to confirm (no transport): only the delay, counted from the request.
        (SyncTroubleshootingWorld w3, Env env3, DeviceRolesService roles3) = await CreateAsync();
        using (w3)
        {
            env3.Methods = [];
            await roles3.SetRoleAsync(A, "main");
            check("dr1p1/gate: no sync method at all: nothing to confirm, the status goes straight to the time", roles3.StatusOf(A) == "Applies at 3:10 PM", $"{roles3.StatusOf(A)}");
            await Advance(w3, roles3, 10);
            check("dr1p1/gate: nothing to confirm: applied after the delay from the request", Phones(roles3, w3).SequenceEqual(new[] { A }), "");
        }

        // A change that does not move "the phones" (tablet to other, with a main set) is gated but has no delay.
        (SyncTroubleshootingWorld w4, Env env4, DeviceRolesService roles4) = await CreateAsync();
        using (w4)
        {
            env4.Puts[SyncDeviceCard.MethodDrive] = Now;
            await roles4.SetRoleAsync(A, "main");
            await Advance(w4, roles4, 11);
            check("dr1p1/labels: setup: A main applied", roles4.KindOf(A) == SyncDeviceRoleKind.Main && roles4.KindOf(B) == SyncDeviceRoleKind.Other, "");
            await roles4.SetRoleAsync(B, "tablet");
            check("dr1p1/labels: every role change is gated: B -> Tablet waits for the next upload to Drive", roles4.KindOf(B) == SyncDeviceRoleKind.Other
                && roles4.StatusOf(B) == "Waiting to reach Google Drive…", $"{roles4.StatusOf(B)}");
            env4.Puts[SyncDeviceCard.MethodDrive] = w4.Clock.Now;
            await Advance(w4, roles4, 0);
            check("dr1p1/labels: gate open and the phones do not change: applied at once, with no delay", roles4.KindOf(B) == SyncDeviceRoleKind.Tablet && roles4.Pending is null, $"{roles4.KindOf(B)}");
        }

        // A single phone made main: labels differ, the phones do not: gate only.
        (SyncTroubleshootingWorld w5, Env env5, DeviceRolesService roles5) = await CreateAsync(async w => await AcceptAsync(w, Phone(A, "Pixel", -3)));
        using (w5)
        {
            await roles5.SetRoleAsync(A, "main");
            check("dr1p1/labels: a single phone made main waits for the gate", roles5.KindOf(A) == SyncDeviceRoleKind.Unassigned, "");
            env5.Puts[SyncDeviceCard.MethodDrive] = w5.Clock.Now;
            await Advance(w5, roles5, 0);
            check("dr1p1/labels: a single phone made main applies when the gate opens (nothing moves the PC's sleep inputs)", roles5.KindOf(A) == SyncDeviceRoleKind.Main, "");
        }

        // With no main, marking an Unassigned phone a tablet moves the phones: the delay too.
        (SyncTroubleshootingWorld w6, Env env6, DeviceRolesService roles6) = await CreateAsync();
        using (w6)
        {
            env6.Puts[SyncDeviceCard.MethodDrive] = Now;
            await roles6.SetRoleAsync(B, "tablet");
            await Advance(w6, roles6, 1);
            check("dr1p1/wait: no main, an unassigned phone marked tablet leaves 'the phones': waits the delay", Phones(roles6, w6).Count == 2, "");
            await Advance(w6, roles6, 10);
            check("dr1p1/wait: ... then applies; 'the phone' is the other phone only", Phones(roles6, w6).SequenceEqual(new[] { A }), "");
        }
    }

    // ---------------------------------------------------------------- sessions and the mode

    private static async Task SessionAndModeAsync(Chk check)
    {
        (SyncTroubleshootingWorld w, Env env, DeviceRolesService roles) = await CreateAsync();
        using (w)
        {
            env.Puts[SyncDeviceCard.MethodDrive] = Now;
            await roles.SetRoleAsync(A, "main");
            env.Session = true;
            await Advance(w, roles, 15);
            check("dr1p1/session: a change that is due while a session runs does not apply", Phones(roles, w).Count == 2, "");
            check("dr1p1/session: the row says it applies when the session ends", roles.StatusOf(A) == "On Google Drive · applies when your session ends", $"{roles.StatusOf(A)}");
            env.Session = false;
            await Advance(w, roles, 0);
            check("dr1p1/session: it applies after the session", Phones(roles, w).SequenceEqual(new[] { A }), "");
        }

        (SyncTroubleshootingWorld w2, Env env2, DeviceRolesService roles2) = await CreateAsync();
        using (w2)
        {
            env2.Locked = DeviceRolesService.LockedReason;
            string? refused = await roles2.SetRoleAsync(A, "main");
            check("dr1p1/session: an edit is refused while a session the user started is seen (the Settings lock)", refused == DeviceRolesService.LockedReason && roles2.ForSync() is null && roles2.Pending is null, $"{refused}");
            string? cancelRefused = null;
            env2.Locked = null;
            await roles2.SetRoleAsync(A, "main");
            env2.Locked = DeviceRolesService.LockedReason;
            await roles2.CancelAsync();
            cancelRefused = roles2.Pending is null ? "cancelled" : "kept";
            check("dr1p1/session: Cancel is stricter, so it is never refused", cancelRefused == "cancelled", cancelRefused);
        }

        // ProductaBuddy: applies at once between sessions once the gate is open (no delay).
        (SyncTroubleshootingWorld w3, Env env3, DeviceRolesService roles3) = await CreateAsync(companion: true);
        using (w3)
        {
            await roles3.SetRoleAsync(A, "main");
            await Advance(w3, roles3, 5);
            check("dr1p1/mode: ProductaBuddy still waits for the gate", Phones(roles3, w3).Count == 2, "");
            env3.Puts[SyncDeviceCard.MethodDrive] = w3.Clock.Now;
            env3.Session = true;
            await Advance(w3, roles3, 0);
            check("dr1p1/mode: ProductaBuddy never applies a change of the phone during a session", Phones(roles3, w3).Count == 2, "");
            env3.Session = false;
            await Advance(w3, roles3, 0);
            check("dr1p1/mode: ProductaBuddy applies at once between sessions once the gate is open", Phones(roles3, w3).SequenceEqual(new[] { A }), "");
        }

        // AccountabiliBuddy: switching the mode to ProductaBuddy while a change waits does not skip the gate.
        (SyncTroubleshootingWorld w4, Env env4, DeviceRolesService roles4) = await CreateAsync();
        using (w4)
        {
            await roles4.SetRoleAsync(A, "main");
            env4.Companion = true;
            await Advance(w4, roles4, 20);
            check("dr1p1/mode: ProductaBuddy does not skip the Drive gate", Phones(roles4, w4).Count == 2, "");
        }
    }

    // ---------------------------------------------------------------- a received list

    private static SyncDeviceRole Entry(Guid id, string role, int minutes) => new(id, role, Now.AddMinutes(minutes), Peer);

    private static async Task ReceivedAsync(Chk check)
    {
        (SyncTroubleshootingWorld w, Env env, DeviceRolesService roles) = await CreateAsync();
        using (w)
        {
            roles.Receive([Entry(A, "main", 0)]);
            check("dr1p1/received: a received list is merged into the file this PC writes (sealed, ids and words)", roles.ForSync() is { Count: 1 }, "");
            check("dr1p1/received: ... but a PC keeps its old sleep inputs: the readers still use both phones", Phones(roles, w).Count == 2, "");
            check("dr1p1/received: the status counts from first sight: applies at 3:10 PM", roles.StatusOf(A) == "Applies at 3:10 PM", $"{roles.StatusOf(A)}");
            check("dr1p1/received: a received change cannot be cancelled here", !roles.CanCancel, "");

            await Advance(w, roles, 5);
            // The same change read again with a stamp a minute later (a fast peer): the effective roles are the same, so the wait does not restart.
            roles.Receive([Entry(A, "main", 6)]);
            await Advance(w, roles, 4);
            check("dr1p1/received: 9 minutes after first sight: still held", Phones(roles, w).Count == 2, "");
            await Advance(w, roles, 1);
            check("dr1p1/received: 10 minutes after FIRST sight: applied (a repeat with a later stamp did not restart it)", Phones(roles, w).SequenceEqual(new[] { A }), "");
        }

        (SyncTroubleshootingWorld w2, Env env2, DeviceRolesService roles2) = await CreateAsync();
        using (w2)
        {
            roles2.Receive([Entry(A, "main", 0)]);
            await Advance(w2, roles2, 5);
            // A different change (B made a tablet as well): a new change, a new wait.
            roles2.Receive([Entry(B, "tablet", 5)]);
            await Advance(w2, roles2, 5);
            check("dr1p1/received: another change while it waits restarts the wait (3:10 PM is not enough)", Phones(roles2, w2).Count == 2, "");
            await Advance(w2, roles2, 5);
            check("dr1p1/received: ... and applies 10 minutes after the new change was first seen", Phones(roles2, w2).SequenceEqual(new[] { A }) && roles2.KindOf(B) == SyncDeviceRoleKind.Tablet, "");
        }

        // A received list during a session waits for it to end.
        (SyncTroubleshootingWorld w3, Env env3, DeviceRolesService roles3) = await CreateAsync();
        using (w3)
        {
            env3.Session = true;
            roles3.Receive([Entry(A, "main", 0)]);
            await Advance(w3, roles3, 30);
            check("dr1p1/received: a received change of 'the phone' is held while a session runs", Phones(roles3, w3).Count == 2, "");
            env3.Session = false;
            await Advance(w3, roles3, 0);
            check("dr1p1/received: ... and applies once it has ended (the wait is long over)", Phones(roles3, w3).SequenceEqual(new[] { A }), "");
        }

        // A received label-only change (a tablet becomes other, a main set) applies at once.
        (SyncTroubleshootingWorld w4, Env env4, DeviceRolesService roles4) = await CreateAsync();
        using (w4)
        {
            roles4.Receive([Entry(A, "main", 0), Entry(B, "tablet", 0)]);
            await Advance(w4, roles4, 10);
            roles4.Receive([Entry(B, "other", 10)]);
            await Advance(w4, roles4, 1);
            check("dr1p1/received: a change that does not move 'the phone' (tablet to other) applies at once, with no wait", roles4.KindOf(B) == SyncDeviceRoleKind.Other, $"{roles4.KindOf(B)}");
        }

        // A removal of the main phone (ADR 54): derived, no gate, the same delay.
        (SyncTroubleshootingWorld w5, Env env5, DeviceRolesService roles5) = await CreateAsync();
        using (w5)
        {
            roles5.Receive([Entry(A, "main", 0)]);
            await Advance(w5, roles5, 10);
            check("dr1p1/removal: setup: A is the applied main", Phones(roles5, w5).SequenceEqual(new[] { A }), "");
            env5.Removed.Add(A);
            await Advance(w5, roles5, 0);
            check("dr1p1/removal: the main phone is removed: its inputs stop at once (a removed device's data is no longer used), and the switch to the other phones waits the delay",
                roles5.ForSync() is null && roles5.Pending is not null && Phones(roles5, w5).Count == 0, $"{roles5.Pending} {Phones(roles5, w5).Count}");
            await Advance(w5, roles5, 9);
            check("dr1p1/removal: still held at 9 minutes", roles5.Pending is not null, "");
            await Advance(w5, roles5, 1);
            check("dr1p1/removal: applied at 10: the other phone is 'the phone' again", Phones(roles5, w5).SequenceEqual(new[] { B }) && roles5.Pending is null, $"{string.Join(",", Phones(roles5, w5))}");
        }

        // A newly joined device is not a change.
        (SyncTroubleshootingWorld w6, Env env6, DeviceRolesService roles6) = await CreateAsync();
        using (w6)
        {
            await AcceptAsync(w6, Phone(Peer, "Spare", 0));
            await Advance(w6, roles6, 0);
            check("dr1p1/join: a device that only joins is not a role change (no wait, it simply has no role)", roles6.Pending is null && Phones(roles6, w6).Count == 3, $"{roles6.Pending}");
        }
    }

    // ---------------------------------------------------------------- Cancel

    private static async Task CancelAsync(Chk check)
    {
        (SyncTroubleshootingWorld w, Env env, DeviceRolesService roles) = await CreateAsync();
        using (w)
        {
            await roles.SetRoleAsync(A, "main");
            int heldChanges = 0;
            roles.HeldChanged += (_, _) => heldChanges++;
            check("dr1p1/cancel: a change this PC asked for can be cancelled while it waits", roles.CanCancel, "");
            await roles.CancelAsync();
            check("dr1p1/cancel: nothing waits any more, the applied roles are what the list says", roles.Pending is null && roles.StatusOf(A) is null && !roles.CanCancel, "");
            check("dr1p1/cancel: the cancel is written (a newer entry), so the other devices drop the change", heldChanges >= 1 && roles.ForSync() is { } list && list.Any(entry => entry.Id == A && entry.Role == "none"), "");
            check("dr1p1/cancel: a device with no role before has none again", roles.ChosenKindOf(A) == SyncDeviceRoleKind.Unassigned && Phones(roles, w).Count == 2, "");
            await Advance(w, roles, 60);
            check("dr1p1/cancel: and it stays cancelled (nothing applies later)", Phones(roles, w).Count == 2 && roles.KindOf(A) == SyncDeviceRoleKind.Unassigned, "");
        }

        // Cancelling a change of main puts back the main it demoted and the new main's own earlier role.
        (SyncTroubleshootingWorld w2, Env env2, DeviceRolesService roles2) = await CreateAsync();
        using (w2)
        {
            env2.Puts[SyncDeviceCard.MethodDrive] = Now;
            await roles2.SetRoleAsync(A, "main");
            await roles2.SetRoleAsync(B, "tablet");
            await Advance(w2, roles2, 11);
            check("dr1p1/cancel: setup: A main, B tablet applied", roles2.KindOf(A) == SyncDeviceRoleKind.Main && roles2.KindOf(B) == SyncDeviceRoleKind.Tablet, "");
            env2.Puts.Clear();
            await roles2.SetRoleAsync(B, "main");
            check("dr1p1/cancel: B asked to be main (A is demoted in the list)", roles2.ChosenKindOf(B) == SyncDeviceRoleKind.Main && roles2.ChosenKindOf(A) == SyncDeviceRoleKind.Other, "");
            await roles2.CancelAsync();
            check("dr1p1/cancel: cancelled: A main again and B a tablet again, one main only", roles2.ChosenKindOf(A) == SyncDeviceRoleKind.Main && roles2.ChosenKindOf(B) == SyncDeviceRoleKind.Tablet
                && roles2.Pending is null, $"{roles2.ChosenKindOf(A)} {roles2.ChosenKindOf(B)}");
            check("dr1p1/cancel: the readers never moved", Phones(roles2, w2).SequenceEqual(new[] { A }), "");
        }
    }

    // ---------------------------------------------------------------- the readers

    private static async Task ReadersAsync(Chk check)
    {
        DateTimeOffset alarmA = Now.AddHours(7);
        DateTimeOffset alarmB = Now.AddHours(9);
        var stepsA = new SyncSteps(8000, Now.AddHours(-1), []);
        var stepsB = new SyncSteps(9000, Now.AddMinutes(-5), []);
        var wakeA = new SyncWakeEstimate("06:30", "08:00");
        var wakeB = new SyncWakeEstimate("07:30", "09:30");
        var bedA = new SyncSmartBedtime(new SyncSmartLevel(450, 7, 15, "23:00", 420, 3, 4), null);
        var bedB = new SyncSmartBedtime(new SyncSmartLevel(480, 7, 15, "23:30", 450, 3, 4), null);
        (SyncTroubleshootingWorld w, Env env, DeviceRolesService roles) = await CreateAsync(async w =>
        {
            await AcceptAsync(w, Phone(A, "Pixel", -3, alarmA, stepsA, wakeA, bedA));
            await AcceptAsync(w, Phone(B, "Tablet", -1, alarmB, stepsB, wakeB, bedB));
        });
        using (w)
        {
            var time = w.Clock;
            IReadOnlyList<ReceivedDevice> active = w.Received.Active;
            check("dr1p1/readers: no roles: the newest phone file feeds the alarm (as today)",
                PhoneAlarm.Of(roles.ThePhones(active), time) == TimeZoneInfo.ConvertTime(alarmB, time.LocalTimeZone).DateTime
                && PhoneAlarm.Of(roles.ThePhones(active), time) == PhoneAlarm.Of(active, time),
                $"{PhoneAlarm.Of(roles.ThePhones(active), time)}");
            check("dr1p1/readers: no roles: wake and bedtime and steps are the newest phone's", PhoneWake.Of(roles.ThePhones(active)) == wakeB && PhoneBedtime.Of(roles.ThePhones(active)) == bedB
                && PhoneSteps.Of(roles.ThePhones(active), Now) == stepsB, "");

            env.Puts[SyncDeviceCard.MethodDrive] = Now;
            await roles.SetRoleAsync(A, "main");
            await Advance(w, roles, 5);
            IReadOnlyList<ReceivedDevice> during = w.Received.Active;
            check("dr1p1/readers: while the change waits the sleep inputs stay the old ones (the wait protects the PC's alarm, bedtime and wake estimate)",
                PhoneWake.Of(roles.ThePhones(during)) == wakeB && PhoneBedtime.Of(roles.ThePhones(during)) == bedB && PhoneSteps.Of(roles.ThePhones(during), w.Clock.Now) == stepsB, "");
            await Advance(w, roles, 6);
            IReadOnlyList<ReceivedDevice> after = w.Received.Active;
            DateTime? mainAlarm = PhoneAlarm.Of(roles.ThePhones(after), time);
            check("dr1p1/readers: applied: the alarm is the main phone's even though the tablet's file is newer",
                mainAlarm == TimeZoneInfo.ConvertTime(alarmA, time.LocalTimeZone).DateTime, $"{mainAlarm}");
            check("dr1p1/readers: applied: wake estimate, smart bedtime and steps are the main phone's", PhoneWake.Of(roles.ThePhones(after)) == wakeA && PhoneBedtime.Of(roles.ThePhones(after)) == bedA
                && PhoneSteps.Of(roles.ThePhones(after), w.Clock.Now) == stepsA, "");
            check("dr1p1/readers: a PC passes through the filter untouched", roles.ThePhones([new ReceivedDevice(PhoneSessionFixtures.FileOf(SyncDeviceCard.KindPc, "Work PC", PhoneSessionFixtures.Pc1, 0, null), Now, "folder", [])]).Count == 1, "");
        }

        // NG1 / HasLinkedPhone: a group whose Android devices are all tablets or others has no 'phone'.
        (SyncTroubleshootingWorld w2, Env env2, DeviceRolesService roles2) = await CreateAsync(async w => await AcceptAsync(w, Phone(A, "Tablet", -3)));
        using (w2)
        {
            bool hasPhone() => roles2.ThePhones(w2.Received.Active).Any(device => device.File.Device.Kind == SyncDeviceCard.KindPhone);
            check("dr1p1/readers: NG1 / HasLinkedPhone: one phone with no role is a phone", hasPhone(), "");
            env2.Puts[SyncDeviceCard.MethodDrive] = Now;
            await roles2.SetRoleAsync(A, "tablet");
            await Advance(w2, roles2, 11);
            check("dr1p1/readers: NG1 / HasLinkedPhone: the only Android device made a tablet: no 'phone' (set a main phone to count steps)", !hasPhone(), "");
        }
    }

    // ---------------------------------------------------------------- the SR1-P1 review fixes

    private static async Task FixRoundAsync(Chk check)
    {
        // B1: a list that names a device this PC has not seen a file of as main must not move the readers when that file arrives (a session runs).
        (SyncTroubleshootingWorld w, Env env, DeviceRolesService roles) = await CreateAsync();
        using (w)
        {
            env.Session = true;
            roles.Receive([Entry(Peer, "main", 0)]);
            await Advance(w, roles, 0);
            await AcceptAsync(w, Phone(Peer, "New phone", 0));
            await Advance(w, roles, 0);
            check("dr1p1/b1: the new main's own file arrives during a session: the phones do not move to it (it joins with no role, as any new device)", Phones(roles, w).Count == 3 && !Phones(roles, w).SequenceEqual(new[] { Peer }), $"{string.Join(",", Phones(roles, w))}");
            check("dr1p1/b1: ... the change is pending, with its wait", roles.Pending is not null, "");
            await Advance(w, roles, 15);
            check("dr1p1/b1: ... and still held at 15 minutes while the session runs", Phones(roles, w).Count == 3, "");
            env.Session = false;
            await Advance(w, roles, 0);
            check("dr1p1/b1: ... applied after the session", Phones(roles, w).SequenceEqual(new[] { Peer }), "");
        }

        (SyncTroubleshootingWorld w2, Env env2, DeviceRolesService roles2) = await CreateAsync(async w => await AcceptAsync(w, Phone(A, "Pixel", -3)));
        using (w2)
        {
            roles2.Receive([Entry(B, "main", 0)]);
            await Advance(w2, roles2, 0);
            await AcceptAsync(w2, Phone(B, "Tablet", 0));
            await Advance(w2, roles2, 0);
            check("dr1p1/b1: B set as main elsewhere while B was unknown here: B does not become the only phone until the wait is over", Phones(roles2, w2).Count == 2, $"{string.Join(",", Phones(roles2, w2))}");
            await Advance(w2, roles2, 10);
            check("dr1p1/b1: ... then B", Phones(roles2, w2).SequenceEqual(new[] { B }), "");
        }

        // B2: a received change arrives while this PC's own request waits on a broken Drive login: the gate and Cancel stay.
        (SyncTroubleshootingWorld w3, Env env3, DeviceRolesService roles3) = await CreateAsync(async w =>
        {
            await AcceptAsync(w, Phone(A, "Pixel", -3));
            await AcceptAsync(w, Phone(B, "Tablet", -1));
            await AcceptAsync(w, Phone(Peer, "Spare", -2));
        });
        using (w3)
        {
            await roles3.SetRoleAsync(B, "main");
            await Advance(w3, roles3, 1);
            roles3.Receive([new SyncDeviceRole(Peer, "tablet", w3.Clock.Now, A)]);
            await Advance(w3, roles3, 0);
            check("dr1p1/b2: another change arrives while the own request waits for Drive: still 'Waiting to reach Google Drive…'", roles3.StatusOf(B) == "Waiting to reach Google Drive…", $"{roles3.StatusOf(B)}");
            check("dr1p1/b2: ... and still cancellable", roles3.CanCancel, "");
            await Advance(w3, roles3, 11);
            check("dr1p1/b2: ... and not applied after 11 minutes (Drive never reached)", Phones(roles3, w3).Count == 3, $"{Phones(roles3, w3).Count}");
            await roles3.CancelAsync();
            check("dr1p1/b2: Cancel puts back only this PC's request: B has no role again, the peer's tablet entry stays",
                roles3.ChosenKindOf(B) == SyncDeviceRoleKind.Unassigned && roles3.ChosenKindOf(Peer) == SyncDeviceRoleKind.Tablet, $"{roles3.ChosenKindOf(B)} {roles3.ChosenKindOf(Peer)}");
        }

        // S1: "On Google Drive" only when the gate is open.
        (SyncTroubleshootingWorld w4, Env env4, DeviceRolesService roles4) = await CreateAsync();
        using (w4)
        {
            env4.Methods = [];
            await roles4.SetRoleAsync(A, "main");
            env4.Methods = [SyncDeviceCard.MethodDrive];
            await Advance(w4, roles4, 1);
            check("dr1p1/s1: nothing was confirmed (Drive was switched on later): never 'On Google Drive'", roles4.StatusOf(A) is { } text && !text.StartsWith("On Google Drive", StringComparison.Ordinal), $"{roles4.StatusOf(A)}");
        }

        // The delay of a gate that turns into "nothing to confirm" counts from that moment.
        (SyncTroubleshootingWorld w5, Env env5, DeviceRolesService roles5) = await CreateAsync();
        using (w5)
        {
            await roles5.SetRoleAsync(A, "main");
            await Advance(w5, roles5, 30);
            env5.Methods = [];
            await Advance(w5, roles5, 0);
            check("dr1p1/nit: the last confirmable method is switched off at 30 minutes: not applied yet", Phones(roles5, w5).Count == 2, "");
            await Advance(w5, roles5, 9);
            check("dr1p1/nit: ... still held 9 minutes after that moment", Phones(roles5, w5).Count == 2, "");
            await Advance(w5, roles5, 1);
            check("dr1p1/nit: ... applied 10 minutes after it", Phones(roles5, w5).SequenceEqual(new[] { A }), "");
        }

        // S4: a main phone that has not synced in 7 days is said so.
        check("dr1p1/s4: the main phone quiet for 8 days says so", DeviceRolesService.QuietMainText(SyncDeviceRoleKind.Main, TimeSpan.FromDays(8)) is { } quiet && quiet.Contains("7 days", StringComparison.Ordinal), "");
        check("dr1p1/s4: not before 7 days, and not for another role", DeviceRolesService.QuietMainText(SyncDeviceRoleKind.Main, TimeSpan.FromDays(6)) is null
            && DeviceRolesService.QuietMainText(SyncDeviceRoleKind.Tablet, TimeSpan.FromDays(30)) is null, "");
    }

    // ---------------------------------------------------------------- the coordinator

    private static async Task CoordinatorAsync(Chk check)
    {
        (SyncTroubleshootingWorld w, Env env, DeviceRolesService roles) = await CreateAsync(async w => { await Task.CompletedTask; });
        using (w)
        {
            SyncFile empty = await w.BuildAsync();
            check("dr1p1/file: no roles: the file has no deviceRoles part", empty.DeviceRoles is null, "");
            (_, SyncFile file) = w.Phone("Pixel", A, Now.AddMinutes(-1));
            file = file with { DeviceRoles = [new SyncDeviceRole(A, "main", Now.AddMinutes(-1), A)] };
            string? result = await w.Coordinator.AcceptSealedAsync(w.Seal(file), SyncDeviceCard.MethodFolder);
            check("dr1p1/file: a received file's deviceRoles reach the service (merged into the list this PC writes)", result is null && roles.ForSync() is { Count: 1 } list && list[0].Id == A, $"{result}");
            SyncFile built = await w.BuildAsync();
            check("dr1p1/file: this PC's next file carries the merged list", built.DeviceRoles is { Count: 1 } carried && carried[0].Role == "main", "");
            int written = 0;
            w.Coordinator.OwnDataChanged += (_, _) => written++;
            await roles.SetRoleAsync(A, "tablet");
            check("dr1p1/file: a change of the list writes this PC's file again", written >= 1, $"{written}");
        }

        // The roles are the old group's once the PC leaves it.
        (SyncTroubleshootingWorld w2, Env env2, DeviceRolesService roles2) = await CreateAsync();
        using (w2)
        {
            await roles2.SetRoleAsync(A, "main");
            await roles2.ForgetAsync();
            check("dr1p1/forget: leaving the group drops the roles", roles2.ForSync() is null && roles2.Pending is null, "");
        }

        // Persisted: a restart keeps the waiting change and the applied list.
        (SyncTroubleshootingWorld w3, Env env3, DeviceRolesService roles3) = await CreateAsync();
        using (w3)
        {
            await roles3.SetRoleAsync(A, "main");
            var again = new DeviceRolesService(w3.Docs)
            {
                Now = () => w3.Clock.Now, SelfId = () => w3.Self, Active = () => w3.Received.Active, NewestPuts = () => env3.Puts, Methods = () => env3.Methods,
                Zone = () => PhoneSessionFixtures.Zone,
            };
            again.LoadBlocking();
            check("dr1p1/persist: a restart keeps the waiting change (and the wait counts on)", again.CanCancel && again.Pending is not null && again.ForSync() is { Count: 1 }, "");
            check("dr1p1/persist: the readers still use the applied roles after the restart", again.ThePhones(w3.Received.Active).Count == 2, "");
        }
    }

    // ---------------------------------------------------------------- rows and words

    private static async Task RowsAndTextAsync(Chk check)
    {
        var row = new DeviceRowViewModel("Tab S9", "Phone", "Google Drive", "1 min ago · folder", DeviceSyncState.UpToDate, "Up to date", AppVersion: "0.1.140", RoleLabel: "Tablet");
        check("dr1p1/rows: a tablet's row says 'tablet' in the existing subtitle (no new column)", row.DetailText == "AB 0.1.140 · tablet · Google Drive", row.DetailText);
        check("dr1p1/rows: ... with the tablet icon", row.IconKind == Material.Icons.MaterialIconKind.Tablet, $"{row.IconKind}");
        var pending = row with { ChosenRoleLabel = "Main phone" };
        check("dr1p1/rows: a waiting change reads 'tablet → main phone'", pending.DetailText == "AB 0.1.140 · tablet → main phone · Google Drive", pending.DetailText);
        var plain = new DeviceRowViewModel("Pixel", "Phone", "Google Drive", "1 min ago · folder", DeviceSyncState.UpToDate, "Up to date", AppVersion: "0.1.140");
        check("dr1p1/rows: a phone with no role still says 'phone'", plain.DetailText == "AB 0.1.140 · phone · Google Drive" && plain.IconKind == Material.Icons.MaterialIconKind.Cellphone && !plain.HasRoles, plain.DetailText);
        var other = plain with { RoleLabel = "Other device" };
        check("dr1p1/rows: other device: its words and icon", other.DetailText == "AB 0.1.140 · other device · Google Drive" && other.IconKind == Material.Icons.MaterialIconKind.Devices, other.DetailText);
        check("dr1p1/rows: labels", DeviceRolesService.LabelOf(SyncDeviceRoleKind.Main) == "Main phone" && DeviceRolesService.LabelOf(SyncDeviceRoleKind.Unassigned) is null, "");
        await Task.CompletedTask;
    }

    // ---------------------------------------------------------------- source scans

    private static void SourceScans(Chk check)
    {
        string app = Read("App.axaml.cs");
        check("dr1p1/scan: GroupHasPhone and both HasLinkedPhone follow the roles (no 'any phone' left)",
            !app.Contains("receivedDevices.Active.Any(device => device.File.Device.Kind == AccountabiliBuddy.Core.Sync.SyncDeviceCard.KindPhone)", StringComparison.Ordinal)
            && app.Split("ThePhones().Any(device => device.File.Device.Kind", StringSplitOptions.None).Length == 4, "");
        check("dr1p1/scan: the PC's alarm, bedtime, wake estimate and steps all read 'the phones'", app.Contains("PhoneAlarm.Of(phones, time)", StringComparison.Ordinal)
            && app.Contains("PhoneBedtime.Of(phones)", StringComparison.Ordinal) && app.Contains("PhoneWake.Of(phones)", StringComparison.Ordinal) && app.Contains("dailySteps.Follow(phones)", StringComparison.Ordinal), "");
        check("dr1p1/scan: Stats reads the main phone's bedtime", Read("ViewModels/StatsViewModel.cs").Contains("PhoneBedtime.Of(ThePhones(_received.Active))", StringComparison.Ordinal), "");
        check("dr1p1/scan: the roles are ticked every second and on session changes", app.Contains("_sessions.Ticked += (_, _) => _ = roles.TickAsync();", StringComparison.Ordinal)
            && app.Contains("_sessions.StateChanged += (_, _) => _ = roles.TickAsync();", StringComparison.Ordinal), "");
        check("dr1p1/scan: the service gets this PC's configured methods and own send log, not receipts", app.Contains("Methods = syncCoordinator.OwnMethods", StringComparison.Ordinal)
            && app.Contains("NewestPuts = syncSendLog.NewestPutByMethod", StringComparison.Ordinal), "");
        string service = Read("Services/Sync/DeviceRolesService.cs");
        check("dr1p1/scan: the service reads no receipts and no guard", !service.Contains("Receipts", StringComparison.Ordinal) && !service.Contains("Guard", StringComparison.Ordinal) && !service.Contains("Essentials", StringComparison.Ordinal), "");
        check("dr1p1/scan: the unchanged readers still go by kind (sessions, placement, pickups, removal)", Read("Services/Sync/PhonePlacementLookup.cs").Contains("KindPhone", StringComparison.Ordinal)
            && !Read("Services/Sync/PhonePickups.cs").Contains("DeviceRoles", StringComparison.Ordinal) && !Read("Services/Sync/SessionsElsewhere.cs").Contains("DeviceRoles", StringComparison.Ordinal), "");
        // Every App file that mentions a role is one of these (the sync, the Devices page, the assistant, the readers of "the phone"): no guard,
        // enforcement, essentials, pause, placement, nudge, block or guidance file is among them.
        string[] allowed =
        [
            "App.axaml.cs", "Services/Sync/DeviceRolesService.cs", "Services/Sync/DeviceRolesDocument.cs", "Services/Sync/DeviceRolesPending.cs",
            "Services/Sync/SyncCoordinator.cs", "Services/Sync/SyncBoardBuilder.cs", "Services/Sync/SyncSendLog.cs", "Services/Sync/SyncTroubleshootService.cs",
            "Services/Setup/SetupFeatures.cs", "ViewModels/DevicesViewModel.cs", "ViewModels/DeviceRowViewModel.cs", "ViewModels/DeviceRoleMenu.cs",
            "ViewModels/DeviceRoleChoice.cs", "ViewModels/DeviceRolePageRowViewModel.cs", "ViewModels/SetupAssistantViewModel.DeviceRoles.cs",
            "Views/DeviceRolesPageView.axaml.cs", "ViewModels/AssistantStep.cs", "ViewModels/SetupAssistantViewModel.cs", "Services/Setup/AssistantFlow.cs",
        ];
        List<string> mentions = Directory.GetFiles(AppRoot, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains("/obj/", StringComparison.Ordinal) && !file.Contains("\\obj\\", StringComparison.Ordinal) && !file.Contains("\\bin\\", StringComparison.Ordinal))
            .Where(file => File.ReadAllText(file).Contains("DeviceRole", StringComparison.Ordinal))
            .Select(file => Path.GetRelativePath(AppRoot, file).Replace('\\', '/'))
            .Where(path => !allowed.Contains(path))
            .ToList();
        check("dr1p1/scan: no file outside the sync, Devices, assistant and reader code mentions a role (no guard reads one)", mentions.Count == 0, string.Join(", ", mentions));

        string guardService = Read("Services/GuidanceModeService.cs") + Read("Services/StartNudgeService.cs") + Read("Services/EnforcementCoordinator.cs");
        check("dr1p1/scan: guidance, the start nudge and enforcement read no role", !guardService.Contains("DeviceRole", StringComparison.Ordinal), "");
        check("dr1p1/scan: Devices & sync has the Role menu and the status line (no new column)", Read("Views/DevicesView.axaml").Contains("Roles.Main.Header", StringComparison.Ordinal)
            && Read("Views/DevicesView.axaml").Contains("{Binding RoleStatus}", StringComparison.Ordinal) && Read("Views/DevicesView.axaml").Contains("ColumnDefinitions=\"Auto,*,Auto\" ColumnSpacing=\"16\"", StringComparison.Ordinal), "");
        string features = Read("Services/Setup/SetupFeatures.cs");
        check("dr1p1/scan: SetupFeatures has devices.roles, relevant from two Android devices, set up when each has a role",
            features.Contains("\"devices.roles\", \"0.1.137\"", StringComparison.Ordinal) && features.Contains("deviceRoles is { AndroidCount: >= 2 }", StringComparison.Ordinal)
            && features.Contains("deviceRoles.IsSetUp", StringComparison.Ordinal) && features.Contains("AssistantStep.DeviceRoles", StringComparison.Ordinal), "");
    }
}
