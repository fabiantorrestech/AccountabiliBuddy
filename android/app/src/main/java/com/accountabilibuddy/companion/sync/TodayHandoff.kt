package com.accountabilibuddy.companion.sync

import android.content.Context
import com.accountabilibuddy.shared.sync.SyncAction
import com.accountabilibuddy.shared.sync.SyncActionResult
import com.accountabilibuddy.shared.tasks.TaskItem
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.put
import java.time.Instant

/**
 * "Add to Today" while a PC runs a session: the Later item or come-back is sent to the PC's checklist as a `taskAdd` action, and it
 * leaves its list here only when the PC really took the whole task:
 *
 * - A refusal leaves it where it was (the PC's message is shown).
 * - A PC that is at its limit parks the task as a come-back instead, which carries only its title, category and a step count: a
 *   Later item then stays, with its note, steps, estimate and due date, and the phone says so. (A PC that predates the `parked`
 *   status answers `ok` with a message; that counts as parked too.)
 * - A Later item that was edited here after it was sent (its title, note, open steps or estimate differ from what the action
 *   carried) stays too, so the edit is not lost; so does one that now holds what the add can't carry ([notCarried]): both copies
 *   are kept, and the phone says so.
 * - A To sort task still in Auto-saved (ADR 72) goes as a come-back, with its open steps, estimate and note, and leaves Auto-saved
 *   on the same terms as a Later item.
 *
 * The hold is kept in the app's prefs (ids and a time only, never text) and lasts as long as the action is pending, so a restart
 * between send and answer neither loses it nor lets the same item be sent twice ([isWaiting]).
 */
class TodayHandoff(context: Context, private val lists: SharedListsStore, private val taskOf: (String) -> TaskItem?, private val tell: (String) -> Unit) {
    /** Where a sent task came from. */
    sealed interface Source {
        val id: String

        data class Later(override val id: String) : Source

        data class ComeBack(override val id: String) : Source
    }

    private data class Entry(val taskId: String, val source: Source, val editedAt: Instant?)

    private val prefs = context.getSharedPreferences("today_handoff", Context.MODE_PRIVATE)
    private var entries: List<Entry> = read()

    /** The `taskAdd` for [taskId] is on its way. [editedAt] is the Later item's stamp as sent (null for a come-back). */
    @Synchronized
    fun hold(taskId: String, source: Source, editedAt: Instant?) {
        entries = entries.filter { it.taskId != taskId } + Entry(taskId, source, editedAt)
        save()
    }

    /** True while an add of [source] waits for its PC's answer ([pending] is the phone's pending actions). */
    @Synchronized
    fun isWaiting(source: Source, pending: List<SyncAction>): Boolean = entries.any { it.source == source && pending.any { action -> action.item == it.taskId } }

    /** The ids of the sources whose add still waits for a PC's answer. */
    @Synchronized
    fun waitingIds(pending: List<SyncAction>): Set<String> = entries.filter { entry -> pending.any { it.item == entry.taskId } }.map { it.source.id }.toSet()

    /** A PC answered [action] ([result] is null from a PC that acks without answering, which is not taken as a yes). */
    fun answered(action: SyncAction, result: SyncActionResult?, pcName: String) {
        if (action.kind != SyncAction.TASK_ADD) return
        val entry = synchronized(this) {
            val found = entries.firstOrNull { it.taskId == action.item } ?: return
            entries = entries.filter { it !== found }
            save()
            found
        }
        if (result?.ok != true) return
        val parked = result.status == SyncActionResult.STATUS_PARKED || result.message != null
        when (val source = entry.source) {
            is Source.ComeBack -> {
                val saved = lists.autoSaved.value.firstOrNull { it.id == source.id && it.deletedAt == null }
                if (saved == null) {
                    lists.tickParked(source.id)
                    return
                }

                // A To sort task from Auto-saved was sent as a come-back with its open steps, estimate and note: it leaves Auto-saved, as
                // a move out of it does, on the same terms as a Later item.
                val task = taskOf(source.id)
                val changedHere = task?.let {
                    com.accountabilibuddy.shared.tasks.TaskAddSent.changed(
                        action.text, it.title, TaskFields.cleanNote(it.note), it.steps.orEmpty().filter { step -> !step.isDone }.map { step -> step.title },
                        TaskFields.cleanEstimate(it.estimateMinutes),
                    )
                } ?: (entry.editedAt != null && saved.editedAt != entry.editedAt)
                settle(pcName, "To sort", parked, changedHere, notCarried(source.id)) { lists.deleteAutoSaved(source.id) }
            }
            is Source.Later -> {
                val held = lists.later.value.firstOrNull { it.id == source.id } ?: return
                // By what it says, not its stamp (R7.2 review): with the task list the source, a merge or a number moves the stamp too.
                val changedHere = com.accountabilibuddy.shared.tasks.TaskAddSent.changed(
                    action.text, held.title, TaskFields.cleanNote(held.note), held.subtasks.orEmpty().filter { !it.isDone }.map { it.title },
                    TaskFields.cleanEstimate(held.estimateMinutes),
                ) ?: (entry.editedAt != null && held.editedAt != entry.editedAt)
                settle(pcName, "Later", parked, changedHere, notCarried(source.id)) { lists.deleteLater(source.id) }
            }
        }
    }

    // The original goes only when the PC took the whole task and nothing was added or changed here since: else both copies stay, and the
    // phone says so (a visible duplicate beats a silent loss).
    private fun settle(pcName: String, place: String, parked: Boolean, changedHere: Boolean, lost: List<String>, delete: () -> Unit) {
        when {
            parked -> tell("$pcName parked it as a come-back instead (its list is full). It stays in $place with its note, steps and dates.")
            changedHere -> tell("$pcName took it, but it was changed here after it was sent, so it stays in $place too.")
            lost.isNotEmpty() ->
                tell("$pcName took it, but its ${lost.joinToString(", ")} here can't go with it, so both copies are kept: the one in $pcName's session and this one in $place.")
            else -> delete()
        }
    }

    /**
     * What task [id] holds that a `taskAdd` to a PC's session doesn't carry (it takes only the title, category, open steps, estimate and
     * note, under a new id): from the task list, or the old lists' fields without it. Empty when the original can go once the PC took it.
     */
    fun notCarried(id: String): List<String> {
        val task = taskOf(id)
        if (task == null) {
            val later = lists.later.value.firstOrNull { it.id == id }
            val saved = lists.autoSaved.value.firstOrNull { it.id == id }
            return listOfNotNull(
                "due date".takeIf { later?.dueOn != null },
                "tags".takeIf { !later?.labels.isNullOrEmpty() || !saved?.labels.isNullOrEmpty() },
                "done steps".takeIf { later?.subtasks.orEmpty().any { it.isDone } },
            )
        }

        return listOfNotNull(
            "due date".takeIf { task.dueOn != null || task.dueAt != null || task.cantMiss },
            "reminders".takeIf { !task.reminders.isNullOrEmpty() },
            "tags".takeIf { !task.tags.isNullOrEmpty() },
            "goal link".takeIf { task.goalId != null },
            "highlight".takeIf { task.highlight },
            "done steps".takeIf { task.steps.orEmpty().any { it.isDone } },
            "\"changed on both devices\" version".takeIf { !task.conflicts.isNullOrEmpty() },
        )
    }

    private fun save() {
        val json = JsonArray(entries.map { entry ->
            buildJsonObject {
                put("taskId", entry.taskId)
                put("kind", if (entry.source is Source.Later) "later" else "comeBack")
                put("id", entry.source.id)
                entry.editedAt?.let { put("editedAt", it.toString()) }
            }
        })
        prefs.edit().putString(KEY, json.toString()).apply()
    }

    private fun read(): List<Entry> = runCatching {
        val text = prefs.getString(KEY, null) ?: return emptyList()
        (Json.parseToJsonElement(text) as JsonArray).mapNotNull { element ->
            val item = element as? JsonObject ?: return@mapNotNull null
            fun text(name: String) = (item[name] as? JsonPrimitive)?.contentOrNull
            val id = text("id") ?: return@mapNotNull null
            val source = if (text("kind") == "later") Source.Later(id) else Source.ComeBack(id)
            Entry(text("taskId") ?: return@mapNotNull null, source, text("editedAt")?.let { runCatching { Instant.parse(it) }.getOrNull() })
        }
    }.getOrDefault(emptyList())

    private companion object {
        const val KEY = "waiting"
    }
}
