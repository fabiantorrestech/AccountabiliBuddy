# 95. Unfinished session tasks return to Next

Date: 2026-12-05

## Status

Proposed (written in auto mode overnight 2026-12-05 for AB fixes #51; owner choice "both modes"; waiting for the owner's review).

Amends [76. One task list with bins, labels and tags](0076-one-task-list-with-bins-labels-and-tags.md).

## Context

Since ADR 76 a session's tasks are the same items as the task list's. "End and mark the rest unfinished" sends a session's open tasks back to Queued as the same tasks, but every other end (the planned end, an early end with its wait and reason, an unlock option, a PC-off end) left them only in the session's record: the Archive's Unfinished and "Unfinished from past sessions", where the owner had to dig them out and could only bring back copies with new ids. The owner asked that unfinished tasks come back to the list on their own, in both modes.

## Decision

We will send a real session's open tasks back to Next as the same tasks (id, number and steps, done steps still ticked) whenever it ends without "End and mark the rest unfinished", which keeps sending them to Queued. As with that outcome, the session's record leaves them out and counts them as taken off open (DroppedOpen), so a task id is in one record at most and the record never reads "all done" (ADR 25). The record keeps them apart (`ReturnedOpen`), on this PC only, so the session's goal attribution still counts them as the session's open tasks: here, and in the session's checklist in this PC's sync file, as before. Nothing else reads them; a label rename or delete reaches them like the record's own tasks.

Until the next session starts, and only on the day the session ended, Today's This session shows "From last session" with those tasks while they are still open in Next (at most 3 rows, then "N more in Next"); "Add again" moves one into This session through the session's cap, and × dismisses it. The offer also ends when a session is seen live on another device. Which tasks to offer is kept on the PC that ran the session (`session.returned`: the end time and task ids only, never synced, not backed up). A test session, a session before the task list exists, and sessions run on the phone (ADR 85, later) are unchanged.

## Consequences

Unfinished work is back in the list at once and keeps its number and history, and the move syncs as any bin change, with no new synced field. The record's task list no longer holds them, so the Archive, Unfinished (here and on other PCs) and the shutdown routine's Unfinished step don't list them; they are in Next. The session's checklist in the sync file still carries them, open, so goals on every device count the session as before and the phone's history shows them left open. A done task of that session in the Archive says how many went back where, and the shutdown routine's empty Unfinished step says "Unfinished tasks went back to your list". Nothing about how or when a session ends changes, and the tasks leave the session only after it has ended, so "All tasks done" can't be reached this way and focus time is untouched. A replayed end (a crash during the end) never writes a second record for the same session.
