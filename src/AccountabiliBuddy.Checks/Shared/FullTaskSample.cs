using System.Globalization;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;

namespace AccountabiliBuddy.Checks.Shared;

/// <summary>
/// A task with every field set and its full stamps (from the recovered task parity fixtures): the sync receipt checks' conflict cases
/// start from it.
/// </summary>
internal static class FullTaskSample
{
    private static readonly Guid Pc = G("aaaaaaaa-0000-0000-0000-00000000000a");
    private static readonly Guid Phone = G("bbbbbbbb-0000-0000-0000-00000000000b");
    private static readonly Guid Tablet = G("cccccccc-0000-0000-0000-00000000000c");
    private static readonly Guid Task1 = G("11111111-0000-0000-0000-000000000001");
    private static readonly Guid Step1 = G("22222222-0000-0000-0000-000000000001");
    private static readonly Guid Step2 = G("22222222-0000-0000-0000-000000000002");
    private static readonly Guid Step3 = G("22222222-0000-0000-0000-000000000003");
    private static readonly Guid Rem1 = G("33333333-0000-0000-0000-000000000001");
    private static readonly Guid Rem2 = G("33333333-0000-0000-0000-000000000002");
    private static readonly Guid Part1 = G("44444444-0000-0000-0000-000000000001");

    private static Guid G(string text) => Guid.Parse(text);

    private static DateTimeOffset T(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);

    private static TaskFieldStamp St(string at, Guid by, params string[] bases) => new(T(at), by, bases.Length == 0 ? null : bases);

    private static string H(string? value) => TaskFieldValues.Hash(value);

    /// <summary>A task with EVERY field set (plan §3b 4): calendar, plan, bases, conflicts, numbers, devices, reminders with occurrences.</summary>
    public static TaskItem FullTask(Guid? id = null)
    {
        return new TaskItem(
            id ?? Task1,
            "Write \"R7.1\" <report> & send + café ☕ 日本 it's",
            TaskBin.Done,
            2.5,
            T("2026-11-01T09:00:00-05:00"),
            T("2026-11-12T10:15:30.1234567-05:00"),
            T("2026-11-12T15:15:31+00:00"),
            Number: new TaskNumber(142, Temporary: true),
            FormerNumbers: [7, 9],
            PrevBin: TaskBin.Next,
            LabelId: TaskLabel.IdFor("Work"),
            Tags: ["home", "Deep work", "é+ü"],
            Steps:
            [
                new TaskStep(Step1, "Outline", T("2026-11-11T08:00:00-05:00"), Focus: true, EstimateMinutes: 15),
                new TaskStep(Step2, "Draft <b> & \"quote\""),
                new TaskStep(Step3, "Send", Focus: true),
            ],
            EstimateMinutes: 50,
            Effort: 3,
            Note: "line1\nline2\ttab 'quote' \\ back",
            DueOn: new DateOnly(2026, 11, 20),
            DueAt: new TimeOnly(17, 30, 0),
            Reminders:
            [
                new TaskReminder(Rem1, TaskReminder.Absolute, T("2026-11-19T09:00:00-05:00"),
                    [
                        new TaskReminderOccurrence(T("2026-11-19T09:00:00-05:00"), TaskReminderStatus.Snoozed, T("2026-11-19T09:10:00-05:00"), 2),
                        new TaskReminderOccurrence(T("2026-11-18T09:00:00-05:00"), TaskReminderStatus.Dismissed),
                        new TaskReminderOccurrence(T("2026-11-17T09:00:00-05:00"), TaskReminderStatus.Started),
                        new TaskReminderOccurrence(T("2026-11-16T09:00:00-05:00"), TaskReminderStatus.Up),
                    ],
                    "evt_123+abc"),
                new TaskReminder(Rem2, TaskReminder.TenMinutesBefore),
            ],
            CantMiss: true,
            Highlight: true,
            Origin: "Parked Tue 11/3 11:52 AM",
            DoneAt: T("2026-11-12T10:15:30.1234567-05:00"),
            Devices: [Pc, Phone],
            Calendar: true,
            PlannedFor: PlannedSlot.At(new DateOnly(2026, 11, 13), Part1, new TimeOnly(9, 30, 0)),
            DeletedAt: null,
            Conflicts:
            [
                new TaskConflict(TaskConflict.TitleField, "Write the report", Phone, T("2026-11-12T09:00:00-05:00")),
                new TaskConflict(TaskConflict.NoteField, null, Tablet, T("2026-11-12T09:30:00+01:00")),
            ],
            AutoSavedFor: new DateOnly(2026, 11, 2));
    }

    public static TaskFieldStamps FullStamps()
    {
        return new TaskFieldStamps(
            Title: St("2026-11-12T10:00:00-05:00", Pc, H("Write the report"), H("Write")),
            Note: St("2026-11-12T10:01:00-05:00", Phone, H(null)),
            Steps: St("2026-11-12T10:02:00-05:00", Pc),
            Label: St("2026-11-12T10:03:00-05:00", Phone),
            Tags: St("2026-11-12T10:04:00-05:00", Pc),
            Bin: St("2026-11-12T10:15:30.1234567-05:00", Pc),
            Reminders: St("2026-11-12T10:06:00.5-05:00", Phone),
            Estimate: St("2026-11-12T10:07:00-05:00", Pc),
            Due: St("2026-11-12T10:08:00-05:00", Phone),
            Highlight: St("2026-11-12T10:09:00-05:00", Pc),
            CantMiss: St("2026-11-12T10:10:00-05:00", Phone),
            Devices: St("2026-11-12T10:11:00-05:00", Pc),
            Calendar: St("2026-11-12T10:12:00-05:00", Phone),
            Number: St("2026-11-12T10:13:00-05:00", Pc),
            Plan: St("2026-11-12T10:14:00-05:00", Guid.Empty));
    }

}
