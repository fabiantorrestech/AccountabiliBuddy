using System.Text.Json.Serialization;

namespace AccountabiliBuddy.Core.Domain;

/// <summary>
/// A guided session's checklist (ADR 24, 25): tasks with subtasks, each ticked with the time. A task with subtasks is
/// done when all of them are (at the last one's time); ticking it ticks them all, unticking it unticks them all.
/// </summary>
/// <param name="SessionStart">When its session started; null while it's a draft before Start.</param>
/// <param name="MadeBeforeStart">It had at least one task when the session started (ADR 25's guard).</param>
/// <param name="CurrentId">The open task or subtask picked to show (on the on-screen window's bar); null = the first open task.</param>
/// <param name="DroppedOpen">
/// Open tasks removed or parked while the session runs. Above 0 the checklist is never "all done", so taking tasks off
/// can't end a session at once (ADR 25): ticking is the only way to done. Stored with the checklist; 0 when a session starts.
/// </param>
/// <param name="OutsideSession">
/// A history record that is no session: the tasks ticked on the Tasks page with no session running (a Later task ticked off).
/// Local only, and it must never sync or count as a session: its <paramref name="SessionStart"/> is null on purpose, which is what
/// keeps it out of the synced task lists, the day bar and the shutdown card. Its tasks carry their own tick times.
/// </param>
/// <param name="FocusedSteps">
/// The running session's steps in focus (ADR 76): each open one is one of the session's actions (<see cref="AccountabiliBuddy.Core.Tasks.SessionActions"/>);
/// a task with steps and none in focus is one action. This PC's own: kept with the checklist, never synced (the step shape the
/// other devices read has no focus). Null for none.
/// </param>
/// <param name="ActionCap">
/// How many actions the running session holds (the Tasks setting, 2 to 5, as it was when the session started): a change of the
/// setting never reaches a running session. Null in a draft or history.
/// </param>
/// <param name="UnfinishedToQueued">
/// "End and mark the rest unfinished" (Tasks redesign, ADR 76): set on the running checklist when the user's end (with its wait and
/// reason, as any early end) was asked for with this outcome; once it ends, its open tasks go back to Queued as the same tasks. Kept on
/// the history record: its open tasks are then in Queued, so they are not "used" by that session (<see cref="AccountabiliBuddy.Core.Tasks.SessionConsumed"/>).
/// It never changes when or how a session ends. This PC's own, never synced.
/// </param>
/// <param name="ReturnedOpen">
/// AB fixes #51: on a history record, the open tasks its session sent back to the task list as the same tasks (to Next, or to Queued
/// with <paramref name="UnfinishedToQueued"/>), as they were when it ended. They are not the record's tasks (a task id is in one record
/// at most, and nothing offers them from past sessions): only the session's goal attribution reads them, here and in the session's
/// checklist in this PC's sync file, so a session counts for a goal as it did when its open tasks stayed in the record. This PC's own
/// record (the sync file carries them in the session's existing task list, not this field). Null for none.
/// </param>
/// <param name="ReturnedAt">
/// When the session ended and sent <paramref name="ReturnedOpen"/> back (the day the shutdown routine counts it on, as "From last
/// session" does). Null for a record made before it was kept: its start stands in.
/// </param>
public sealed record SessionChecklist(
    DateTimeOffset? SessionStart,
    bool MadeBeforeStart,
    IReadOnlyList<SessionTask> Tasks,
    Guid? CurrentId = null,
    int DroppedOpen = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool OutsideSession = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<Guid>? FocusedSteps = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ActionCap = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool UnfinishedToQueued = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SessionTask>? ReturnedOpen = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ReturnedAt = null)
{
    /// <summary>How long a session runs before a finished checklist may end it at once (ADR 25).</summary>
    public static readonly TimeSpan EndAtOnceAfter = TimeSpan.FromMinutes(10);

    /// <summary>The longest estimate a task takes (a day); a longer one is held to it.</summary>
    public const int MaxEstimateMinutes = 24 * 60;

    /// <summary>The longest note a task keeps; a longer one is cut.</summary>
    public const int MaxNoteLength = 4000;

    public static SessionChecklist Empty { get; } = new(null, false, []);

    public bool HasTasks => Tasks.Count > 0;

    /// <summary>
    /// Every task ticked (a task's tick is what counts: ticking it ticks all its steps in one tap, and unticking a step or adding one
    /// clears the task's tick), and none taken off open while the session ran (<see cref="DroppedOpen"/>). Focus never changes it: a
    /// task whose focused steps are done but that has open steps left is not ticked, so counting actions (ADR 76) never makes
    /// "All tasks done" (ADR 25) easier to reach.
    /// </summary>
    public bool AllDone => HasTasks && DroppedOpen == 0 && Tasks.All(task => task.IsDone);

    public int DoneCount => Tasks.Count(task => task.IsDone);

    /// <summary>The task shown as current: the picked one (or the picked subtask's), else the first task still open.</summary>
    public SessionTask? Current => Shown?.Task;

    /// <summary>
    /// What the bar shows: the picked open subtask with its task; or the picked open task, else the first open task,
    /// with its first open subtask (null when it has none). Null when every task is done.
    /// </summary>
    public ShownTask? Shown
    {
        get
        {
            foreach (SessionTask task in Tasks.Where(task => !task.IsDone))
            {
                if (task.Subtasks.FirstOrDefault(subtask => subtask.Id == CurrentId && !subtask.IsDone) is SessionSubtask picked)
                {
                    return new ShownTask(task, picked);
                }
            }

            SessionTask? current = Tasks.FirstOrDefault(task => task.Id == CurrentId && !task.IsDone) ?? Tasks.FirstOrDefault(task => !task.IsDone);
            return current is null ? null : new ShownTask(current, current.Subtasks.FirstOrDefault(subtask => !subtask.IsDone));
        }
    }

    /// <summary>The checklist as its session starts at <paramref name="at"/>.</summary>
    public SessionChecklist Started(DateTimeOffset at)
    {
        return this with { SessionStart = at, MadeBeforeStart = HasTasks, DroppedOpen = 0 };
    }

    /// <summary>
    /// ADR 25: every task done, the checklist had tasks when the session started, and the session has run at least
    /// <see cref="EndAtOnceAfter"/>.
    /// </summary>
    public bool CanEndAtOnce(DateTimeOffset now)
    {
        return AllDone && MadeBeforeStart && SessionStart is DateTimeOffset start && now - start >= EndAtOnceAfter;
    }

    /// <summary>
    /// A task (no <paramref name="parentId"/>) in <paramref name="categoryId"/> (null: no category), or a subtask of that
    /// task; a blank title adds nothing.
    /// </summary>
    public SessionChecklist Add(string title, Guid? parentId, Guid? categoryId = null, IReadOnlyList<string>? labels = null)
    {
        string trimmed = title.Trim();
        if (trimmed.Length == 0)
        {
            return this;
        }

        if (parentId is not Guid parent)
        {
            // ADR 72: "##word" in a typed task's title is a label.
            (string text, IReadOnlyList<string>? typed) = TaskLabels.Parse(trimmed);
            if (text.Trim().Length == 0)
            {
                return this;
            }

            return this with { Tasks = [.. Tasks, new SessionTask(Guid.NewGuid(), text.Trim(), null, [], categoryId, Labels: TaskLabels.With(labels, typed ?? []))] };
        }

        // A new open subtask reopens a task that was done.
        return WithTask(parent, task => task with { DoneAt = null, Subtasks = [.. task.Subtasks, new SessionSubtask(Guid.NewGuid(), trimmed, null)] });
    }

    /// <summary>
    /// A task with the id <paramref name="id"/> (chosen by the device that adds it; a fresh id when that one is already
    /// used anywhere in the checklist) in <paramref name="categoryId"/>, with open steps <paramref name="steps"/>. A blank
    /// title adds nothing.
    /// </summary>
    public SessionChecklist AddWithId(
        Guid id, string title, Guid? categoryId, IReadOnlyList<string>? steps = null, int? estimateMinutes = null, string? note = null,
        IReadOnlyList<string>? labels = null)
    {
        string trimmed = title.Trim();
        if (trimmed.Length == 0)
        {
            return this;
        }

        var used = Tasks.SelectMany(task => task.Subtasks.Select(subtask => subtask.Id).Prepend(task.Id)).ToHashSet();
        Guid taskId = id != Guid.Empty && !used.Contains(id) ? id : Guid.NewGuid();
        List<SessionSubtask> subtasks = (steps ?? [])
            .Select(step => step.Trim())
            .Where(step => step.Length > 0)
            .Select(step => new SessionSubtask(Guid.NewGuid(), step, null))
            .ToList();
        return this with { Tasks = [.. Tasks, new SessionTask(taskId, trimmed, null, subtasks, categoryId, EstimateMinutes: CleanEstimate(estimateMinutes), Note: CleanNote(note), Labels: TaskLabels.Clean(labels))] };
    }

    /// <summary>
    /// <paramref name="task"/> at the end of the list (a task brought back from Later): its own estimate, note and steps, and
    /// a fresh id when it has none or one already in the checklist has it. A blank title adds nothing.
    /// </summary>
    public SessionChecklist AddTask(SessionTask task)
    {
        if (task.Title.Trim().Length == 0)
        {
            return this;
        }

        var used = Tasks.SelectMany(other => other.Subtasks.Select(subtask => subtask.Id).Prepend(other.Id)).ToHashSet();
        Guid id = task.Id != Guid.Empty && !used.Contains(task.Id) ? task.Id : Guid.NewGuid();
        return this with { Tasks = [.. Tasks, task with { Id = id, Title = task.Title.Trim(), DoneAt = null }] };
    }

    /// <summary>
    /// <paramref name="task"/> put back at <paramref name="index"/> with its own id, steps and fields (Undo); unchanged when
    /// the id is already in the checklist.
    /// </summary>
    public SessionChecklist Insert(SessionTask task, int index)
    {
        if (Tasks.Any(other => other.Id == task.Id || other.Subtasks.Any(subtask => task.Subtasks.Any(own => own.Id == subtask.Id))))
        {
            return this;
        }

        List<SessionTask> tasks = Tasks.ToList();
        tasks.Insert(Math.Clamp(index, 0, tasks.Count), task);
        return this with { Tasks = tasks };
    }

    /// <summary>A step put back at <paramref name="index"/> of the task <paramref name="taskId"/> (Undo); unchanged when either is missing or the id is used.</summary>
    public SessionChecklist InsertSubtask(Guid taskId, SessionSubtask step, int index)
    {
        if (Tasks.All(task => task.Id != taskId) || Tasks.Any(task => task.Id == step.Id || task.Subtasks.Any(subtask => subtask.Id == step.Id)))
        {
            return this;
        }

        return WithTask(taskId, task =>
        {
            List<SessionSubtask> steps = task.Subtasks.ToList();
            steps.Insert(Math.Clamp(index, 0, steps.Count), step);
            return task with { Subtasks = steps, DoneAt = step.IsDone ? task.DoneAt : null };
        });
    }

    /// <summary>
    /// A new open step just after the step <paramref name="stepId"/> in its task; a blank title adds nothing. Like any new step it
    /// reopens a task that was done.
    /// </summary>
    public SessionChecklist AddSubtaskAfter(Guid stepId, string title)
    {
        string trimmed = title.Trim();
        SessionTask? owner = Tasks.FirstOrDefault(task => task.Subtasks.Any(subtask => subtask.Id == stepId));
        if (trimmed.Length == 0 || owner is null)
        {
            return this;
        }

        int at = owner.Subtasks.ToList().FindIndex(subtask => subtask.Id == stepId);
        return InsertSubtask(owner.Id, new SessionSubtask(Guid.NewGuid(), trimmed, null), at + 1);
    }

    /// <summary>One fewer task counts as taken off open: an Undo brought an open task back into this session (ADR 25). Never below 0.</summary>
    public SessionChecklist WithOneLessDropped()
    {
        return this with { DroppedOpen = Math.Max(0, DroppedOpen - 1) };
    }

    /// <summary>The estimate of the task <paramref name="id"/> in minutes (null or 0 clears it; held to <see cref="MaxEstimateMinutes"/>).</summary>
    public SessionChecklist SetEstimate(Guid id, int? minutes)
    {
        return WithTask(id, task => task with { EstimateMinutes = CleanEstimate(minutes) });
    }

    /// <summary>The note of the task <paramref name="id"/> (null or blank clears it; cut to <see cref="MaxNoteLength"/>).</summary>
    public SessionChecklist SetNote(Guid id, string? note)
    {
        return WithTask(id, task => task with { Note = CleanNote(note) });
    }

    /// <summary>The day part the task <paramref name="id"/> is put in the plan for (null: not planned).</summary>
    public SessionChecklist SetPlannedFor(Guid id, PlannedSlot? slot)
    {
        return WithTask(id, task => task with { PlannedFor = slot });
    }

    /// <summary>An estimate as it is kept: null for none or less than a minute, else at most <see cref="MaxEstimateMinutes"/>.</summary>
    public static int? CleanEstimate(int? minutes)
    {
        return minutes is int value && value > 0 ? Math.Min(value, MaxEstimateMinutes) : null;
    }

    /// <summary>A note as it is kept: trimmed, null when blank, cut to <see cref="MaxNoteLength"/>.</summary>
    public static string? CleanNote(string? note)
    {
        string trimmed = (note ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        return trimmed.Length > MaxNoteLength ? trimmed[..MaxNoteLength] : trimmed;
    }

    /// <summary>
    /// Renames the task <paramref name="id"/> (<paramref name="title"/> null or blank keeps its title) and, when
    /// <paramref name="steps"/> is given, replaces its steps by that list: a step with the id of one of its own keeps its
    /// tick and takes the new title, any other is a new open step (taking the given id when nothing in the checklist uses
    /// it), and steps left out are taken off. A new step reopens a task that was done, as adding one does. Unchanged when
    /// the task isn't here.
    /// </summary>
    public SessionChecklist Edit(Guid id, string? title, IReadOnlyList<SessionStepEdit>? steps)
    {
        SessionTask? task = Tasks.FirstOrDefault(task => task.Id == id);
        if (task is null)
        {
            return this;
        }

        string newTitle = string.IsNullOrWhiteSpace(title) ? task.Title : title.Trim();
        if (steps is null)
        {
            return WithTask(id, held => held with { Title = newTitle });
        }

        var used = Tasks.SelectMany(other => other.Subtasks.Select(subtask => subtask.Id).Prepend(other.Id)).ToHashSet();
        var taken = new HashSet<Guid>();
        bool added = false;
        var subtasks = new List<SessionSubtask>();
        foreach (SessionStepEdit step in steps)
        {
            string stepTitle = step.Title.Trim();
            if (stepTitle.Length == 0)
            {
                continue;
            }

            // A step id this task already has keeps its tick (once; a repeat of the id is a new step).
            SessionSubtask? held = step.Id is Guid stepId && !taken.Contains(stepId) ? task.Subtasks.FirstOrDefault(subtask => subtask.Id == stepId) : null;
            if (held is not null)
            {
                taken.Add(held.Id);
                subtasks.Add(held with { Title = stepTitle });
                continue;
            }

            Guid newId = step.Id is Guid wanted && wanted != Guid.Empty && !used.Contains(wanted) && taken.Add(wanted) ? wanted : Guid.NewGuid();
            subtasks.Add(new SessionSubtask(newId, stepTitle, null));
            added = true;
        }

        SessionChecklist edited = WithTask(id, held => held with { Title = newTitle, DoneAt = added ? null : held.DoneAt, Subtasks = subtasks });
        return edited.CurrentId is Guid picked && !edited.IsOpen(picked) ? edited with { CurrentId = null } : edited;
    }

    /// <summary>
    /// The tasks in the order of <paramref name="order"/> (ids not here are ignored); tasks it leaves out follow in their
    /// own order. Grouping by category (<see cref="Grouped"/>) then keeps each category's tasks in this order.
    /// </summary>
    public SessionChecklist InOrder(IReadOnlyList<Guid> order)
    {
        Dictionary<Guid, SessionTask> byId = Tasks.ToDictionary(task => task.Id);
        List<SessionTask> ordered = order.Distinct().Where(byId.ContainsKey).Select(id => byId[id]).ToList();
        var listed = ordered.Select(task => task.Id).ToHashSet();
        ordered.AddRange(Tasks.Where(task => !listed.Contains(task.Id)));
        return this with { Tasks = ordered };
    }

    /// <summary>
    /// A task put first: in the first open task's category (none when it has none, or the list is empty), at the top of
    /// the list, so it stays first once grouped. A blank title adds nothing.
    /// </summary>
    public SessionChecklist AddFirst(string title)
    {
        string trimmed = title.Trim();
        if (trimmed.Length == 0)
        {
            return this;
        }

        Guid? categoryId = Tasks.FirstOrDefault(task => !task.IsDone)?.CategoryId;
        (string text, IReadOnlyList<string>? labels) = TaskLabels.Parse(trimmed);
        if (text.Trim().Length == 0)
        {
            return this;
        }

        return this with { Tasks = [new SessionTask(Guid.NewGuid(), text.Trim(), null, [], categoryId, Labels: labels), .. Tasks] };
    }

    /// <summary>The task <paramref name="taskId"/> with <paramref name="labels"/> (ADR 72; null or none clears them).</summary>
    public SessionChecklist SetLabels(Guid taskId, IReadOnlyList<string>? labels)
    {
        return WithTask(taskId, task => task with { Labels = TaskLabels.Clean(labels) });
    }

    /// <summary>Label <paramref name="from"/> renamed to <paramref name="to"/> (blank: deleted) on every task that has it (ADR 72).</summary>
    public SessionChecklist RenameLabel(string from, string to)
    {
        return this with { Tasks = Tasks.Select(task => TaskLabels.Has(task.Labels, from) ? task with { Labels = TaskLabels.Renamed(task.Labels, from, to) } : task).ToList() };
    }

    /// <summary>The task <paramref name="taskId"/> kept on <paramref name="keeper"/> as a local item (ADR 72), or synced again with null.</summary>
    public SessionChecklist SetLocal(Guid taskId, Guid? keeper)
    {
        return WithTask(taskId, task => task with { LocalTo = keeper });
    }

    /// <summary>Puts the task <paramref name="taskId"/> in <paramref name="categoryId"/> (null: no category).</summary>
    public SessionChecklist SetCategory(Guid taskId, Guid? categoryId)
    {
        return WithTask(taskId, task => task with { CategoryId = categoryId });
    }

    /// <summary>The tasks that were in the deleted category <paramref name="categoryId"/> have no category now.</summary>
    public SessionChecklist WithoutCategory(Guid categoryId)
    {
        return this with
        {
            Tasks = Tasks.Select(task => task.CategoryId == categoryId ? task with { CategoryId = null } : task).ToList(),
        };
    }

    /// <summary>
    /// The tasks in the order the checklist shows them: grouped by category in <paramref name="categories"/>' order, no
    /// category (or one not in it) last, each group keeping its own order. Moving a task then moves it within its group.
    /// </summary>
    public SessionChecklist Grouped(IReadOnlyList<TaskCategory> categories)
    {
        int Rank(SessionTask task)
        {
            int index = task.CategoryId is Guid id ? categories.ToList().FindIndex(category => category.Id == id) : -1;
            return index < 0 ? int.MaxValue : index;
        }

        // OrderBy is stable, so each group keeps its order.
        return this with { Tasks = Tasks.OrderBy(Rank).ToList() };
    }

    /// <summary>
    /// The tasks with their category's name and colour filled in (<see cref="SessionTask.Category"/>,
    /// <see cref="SessionTask.CategoryColor"/>), for paired devices and history. A task whose category is gone keeps the
    /// name and colour it was labelled with before; one with no category has neither.
    /// </summary>
    public IReadOnlyList<SessionTask> Labelled(IReadOnlyList<TaskCategory> categories)
    {
        return Tasks.Select(task =>
        {
            if (task.CategoryId is not Guid id)
            {
                return task with { Category = null, CategoryColor = null };
            }

            TaskCategory? category = categories.FirstOrDefault(category => category.Id == id);
            return category is null ? task : task with { Category = category.Name, CategoryColor = category.Color };
        }).ToList();
    }

    /// <summary>
    /// Shows the open task or subtask <paramref name="id"/> as current; picking the current pick again goes back to the
    /// first open task. A done or unknown one isn't picked.
    /// </summary>
    public SessionChecklist Pick(Guid id)
    {
        if (id == CurrentId)
        {
            return this with { CurrentId = null };
        }

        return IsOpen(id) ? this with { CurrentId = id } : this;
    }

    /// <summary>Moves a task among the tasks, or a subtask within its task, by <paramref name="offset"/> places (stops at the ends).</summary>
    public SessionChecklist Move(Guid id, int offset)
    {
        if (Tasks.Any(task => task.Id == id))
        {
            return this with { Tasks = Moved(Tasks, task => task.Id == id, offset) };
        }

        return this with
        {
            Tasks = Tasks.Select(task => task.Subtasks.Any(subtask => subtask.Id == id)
                ? task with { Subtasks = Moved(task.Subtasks, subtask => subtask.Id == id, offset) }
                : task).ToList(),
        };
    }

    /// <summary>
    /// Drag and drop: puts the task <paramref name="id"/> just before (or <paramref name="after"/>) the task
    /// <paramref name="targetId"/>, in that task's category, so a task dropped among another category's tasks joins it;
    /// or a subtask just before or after another subtask of the same task. Anything else changes nothing.
    /// </summary>
    public SessionChecklist MoveTo(Guid id, Guid targetId, bool after)
    {
        if (id == targetId)
        {
            return this;
        }

        SessionTask? moved = Tasks.FirstOrDefault(task => task.Id == id);
        SessionTask? target = Tasks.FirstOrDefault(task => task.Id == targetId);
        if (moved is not null)
        {
            if (target is null)
            {
                return this;
            }

            List<SessionTask> recategorized = Tasks.Select(task => task.Id == id ? task with { CategoryId = target.CategoryId } : task).ToList();
            return this with { Tasks = Placed(recategorized, task => task.Id == id, task => task.Id == targetId, after) };
        }

        return this with
        {
            Tasks = Tasks.Select(task => task.Subtasks.Any(subtask => subtask.Id == id) && task.Subtasks.Any(subtask => subtask.Id == targetId)
                ? task with { Subtasks = Placed(task.Subtasks, subtask => subtask.Id == id, subtask => subtask.Id == targetId, after) }
                : task).ToList(),
        };
    }

    /// <summary>
    /// What parking the task <paramref name="taskId"/> leaves as a come-back: its title, plus " (+N steps)" when it has
    /// open subtasks. Null for an unknown task.
    /// </summary>
    public string? ParkText(Guid taskId)
    {
        SessionTask? task = Tasks.FirstOrDefault(task => task.Id == taskId);
        if (task is null)
        {
            return null;
        }

        int openSteps = task.Subtasks.Count(subtask => !subtask.IsDone);
        return openSteps > 0 ? $"{task.Title} (+{openSteps} {(openSteps == 1 ? "step" : "steps")})" : task.Title;
    }

    /// <summary>
    /// The checklist without the parked task <paramref name="taskId"/>. When the bar showed it, the bar moves on to the
    /// next open task after it (else the first open one).
    /// </summary>
    public SessionChecklist Parked(Guid taskId)
    {
        int index = Tasks.ToList().FindIndex(task => task.Id == taskId);
        if (index < 0)
        {
            return this;
        }

        bool wasShown = Shown?.Task.Id == taskId;
        SessionTask? next = Tasks.Skip(index + 1).FirstOrDefault(task => !task.IsDone);
        SessionChecklist removed = Remove(taskId);
        return wasShown ? removed with { CurrentId = next?.Id } : removed;
    }

    /// <summary>
    /// Ticks or unticks the task or subtask <paramref name="id"/> at <paramref name="now"/>. A picked subtask that is done
    /// after it hands the pick to its task's next open subtask (after it, else the first); any other done pick is cleared.
    /// </summary>
    public SessionChecklist Toggle(Guid id, DateTimeOffset now)
    {
        SessionChecklist toggled = Toggled(id, now);
        if (toggled.CurrentId is not Guid picked || toggled.IsOpen(picked))
        {
            return toggled;
        }

        SessionTask? task = toggled.Tasks.FirstOrDefault(task => !task.IsDone && task.Subtasks.Any(subtask => subtask.Id == picked));
        if (task is null)
        {
            return toggled with { CurrentId = null };
        }

        int at = task.Subtasks.ToList().FindIndex(subtask => subtask.Id == picked);
        SessionSubtask? next = task.Subtasks.Skip(at + 1).FirstOrDefault(subtask => !subtask.IsDone)
                               ?? task.Subtasks.FirstOrDefault(subtask => !subtask.IsDone);
        return toggled with { CurrentId = next?.Id };
    }

    private SessionChecklist Toggled(Guid id, DateTimeOffset now)
    {
        return this with
        {
            Tasks = Tasks.Select(task =>
            {
                if (task.Id == id)
                {
                    DateTimeOffset? doneAt = task.IsDone ? null : now;
                    return task with
                    {
                        DoneAt = doneAt,
                        Subtasks = task.Subtasks.Select(subtask => subtask with { DoneAt = doneAt is null ? null : subtask.DoneAt ?? doneAt }).ToList(),
                    };
                }

                if (task.Subtasks.All(subtask => subtask.Id != id))
                {
                    return task;
                }

                List<SessionSubtask> subtasks = task.Subtasks
                    .Select(subtask => subtask.Id == id ? subtask with { DoneAt = subtask.IsDone ? null : now } : subtask)
                    .ToList();
                DateTimeOffset? allDoneAt = subtasks.All(subtask => subtask.IsDone) ? subtasks.Max(subtask => subtask.DoneAt) : null;
                return task with { DoneAt = allDoneAt, Subtasks = subtasks };
            }).ToList(),
        };
    }

    /// <summary>
    /// Takes a task or subtask off. An open task taken off (removed or parked) once the session runs counts in
    /// <see cref="DroppedOpen"/>, so it never makes the checklist "all done" (ADR 25).
    /// </summary>
    public SessionChecklist Remove(Guid id)
    {
        bool dropsOpenTask = SessionStart is not null && Tasks.Any(task => task.Id == id && !task.IsDone);
        SessionChecklist removed = this with
        {
            DroppedOpen = dropsOpenTask ? DroppedOpen + 1 : DroppedOpen,
            Tasks = Tasks
                .Where(task => task.Id != id)
                .Select(task => task.Subtasks.Any(subtask => subtask.Id == id)
                    ? task with { Subtasks = task.Subtasks.Where(subtask => subtask.Id != id).ToList() }
                    : task)
                .ToList(),
        };
        return removed.CurrentId is Guid picked && !removed.IsOpen(picked) ? removed with { CurrentId = null } : removed;
    }

    public SessionChecklist Rename(Guid id, string title)
    {
        string trimmed = title.Trim();
        if (trimmed.Length == 0)
        {
            return this;
        }

        return this with
        {
            Tasks = Tasks.Select(task => task.Id == id
                ? task with { Title = trimmed }
                : task with { Subtasks = task.Subtasks.Select(subtask => subtask.Id == id ? subtask with { Title = trimmed } : subtask).ToList() })
                .ToList(),
        };
    }

    private bool IsOpen(Guid id)
    {
        return Tasks.Any(task => !task.IsDone && (task.Id == id || task.Subtasks.Any(subtask => subtask.Id == id && !subtask.IsDone)));
    }

    private static List<T> Moved<T>(IReadOnlyList<T> items, Func<T, bool> isIt, int offset)
    {
        var list = items.ToList();
        int from = list.FindIndex(item => isIt(item));
        if (from < 0)
        {
            return list;
        }

        T item = list[from];
        list.RemoveAt(from);
        list.Insert(Math.Clamp(from + offset, 0, list.Count), item);
        return list;
    }

    // The item taken out and put back just before (or after) the target; unchanged when either isn't there.
    private static List<T> Placed<T>(IReadOnlyList<T> items, Func<T, bool> isIt, Func<T, bool> isTarget, bool after)
    {
        var list = items.ToList();
        int from = list.FindIndex(item => isIt(item));
        if (from < 0 || list.FindIndex(item => isTarget(item)) < 0)
        {
            return list;
        }

        T item = list[from];
        list.RemoveAt(from);
        int to = list.FindIndex(other => isTarget(other));
        list.Insert(after ? to + 1 : to, item);
        return list;
    }

    private SessionChecklist WithTask(Guid id, Func<SessionTask, SessionTask> change)
    {
        return this with { Tasks = Tasks.Select(task => task.Id == id ? change(task) : task).ToList() };
    }
}
