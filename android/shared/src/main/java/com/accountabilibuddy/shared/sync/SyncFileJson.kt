package com.accountabilibuddy.shared.sync

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.doubleOrNull
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.put
import java.time.Instant
import java.time.OffsetDateTime
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.time.format.DateTimeFormatterBuilder
import java.time.format.DateTimeParseException
import java.time.temporal.ChronoField
import java.util.Locale
import java.util.UUID

/**
 * A [SyncFile] as JSON, in the PC's shape (System.Text.Json with SyncJson.Options): the same camelCase names in
 * the same order, nulls written (except "coversFrom", written last and only when set), "seen" as an object keyed by
 * device id, and times as .NET writes a DateTimeOffset ("2026-10-21T20:30:00.25+00:00": seconds always, a fraction of up
 * to 7 digits only when there is one, UTC as "+00:00"). Reading takes any ISO time with an offset, "Z" too.
 *
 * Reading refuses what the PC refuses: a missing or null list, card field, drift app, plan field or document field, a
 * value of the wrong type, the empty device id, a device id not in the 36-character form, a format version outside 1 to
 * [SyncFile.CURRENT_FORMAT_VERSION]. A missing time is refused too (the PC would read it as year 1), except the optional
 * coversFrom. Unknown properties are ignored, and unknown kinds, methods and document keys are kept (a newer app within
 * format 1).
 */
object SyncFileJson {
    // .NET keeps 100 ns ticks: a finer fraction is cut, as the PC would keep it.
    private val dotNetTime: DateTimeFormatter = DateTimeFormatterBuilder()
        .appendPattern("uuuu-MM-dd'T'HH:mm:ss")
        .appendFraction(ChronoField.NANO_OF_SECOND, 0, 7, true)
        .appendOffset("+HH:MM", "+00:00")
        .toFormatter(Locale.ROOT)

    private val deviceIdForm = Regex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")
    private val emptyDeviceId = UUID(0, 0)
    private const val HEADPHONE_ID_LENGTH = 32

    fun write(file: SyncFile): JsonObject = buildJsonObject {
        put("formatVersion", file.formatVersion)
        put("device", writeDevice(file.device))
        put("sessions", JsonArray(file.sessions.map(::writeSession)))
        put("drift", JsonArray(file.drift.map(::writeDrift)))
        put("dayPlan", file.dayPlan?.let(::writeDayPlan) ?: JsonNull)
        put("documents", JsonArray(file.documents.map(::writeDocument)))
        file.coversFrom?.let { put("coversFrom", writeTime(it)) }
        file.comebacks?.let { list ->
            put("comebacks", JsonArray(list.map { comeback ->
                buildJsonObject {
                    put("id", comeback.id)
                    put("text", comeback.text)
                    put("createdAt", writeTime(comeback.createdAt))
                }
            }))
        }
        file.actions?.let { list ->
            put("actions", JsonArray(list.map { action ->
                buildJsonObject {
                    put("id", action.id)
                    put("kind", action.kind)
                    put("target", action.target.toString())
                    action.item?.let { put("item", it) }
                    action.text?.let { put("text", it) }
                    put("at", writeTime(action.at))
                }
            }))
        }
        file.acks?.let { list -> put("acks", JsonArray(list.map { kotlinx.serialization.json.JsonPrimitive(it) })) }
        file.events?.let { put("events", it) }
        // Optional (ADR 37): this device's blocks.
        file.blockers?.let { list ->
            put("blockers", JsonArray(list.map { b ->
                buildJsonObject {
                    put("kind", b.kind)
                    put("id", b.id)
                    put("name", b.name)
                    put("on", b.on)
                    put("locked", b.locked)
                }
            }))
        }
        // Optional (ADR 38): bedtime reminders dismissed or snoozed.
        file.reminderActions?.takeIf { it.isNotEmpty() }?.let { list ->
            put("reminderActions", JsonArray(list.map { com.accountabilibuddy.shared.ReminderMessages.toJson(it) }))
        }
        // Optional (ADR 34): a phone's smart bedtime.
        file.smartBedtime?.let { smart ->
            put("smartBedtime", buildJsonObject {
                smart.workdays?.let { put("workdays", writeSmartLevel(it)) }
                smart.offDays?.let { put("offDays", writeSmartLevel(it)) }
            })
        }
        // Optional (ADR 40): a phone's estimated wake times.
        file.wakeEstimate?.let { estimate ->
            put("wakeEstimate", buildJsonObject {
                estimate.workdays?.let { put("workdays", it) }
                estimate.offDays?.let { put("offDays", it) }
            })
        }
        // Optional (ADR 43): a PC's Beeminder summary. The phone never has one of its own; kept for a faithful round trip.
        file.beeminder?.let { list ->
            put("beeminder", JsonArray(list.map { goal ->
                buildJsonObject {
                    put("title", goal.title)
                    put("needed", goal.needed)
                    put("safeDays", goal.safeDays)
                    put("dueAt", writeTime(goal.dueAt))
                }
            }))
        }
        file.running?.let { running ->
            put("running", buildJsonObject {
                running.profile?.let { put("profile", it) }
                put("phaseStartedAt", writeTime(running.phaseStartedAt))
                running.phaseEndsAt?.let { put("phaseEndsAt", writeTime(it)) }
                put("isBreak", running.isBreak)
                running.awaySince?.let { put("awaySince", writeTime(it)) }
                // Optional (ADR 42).
                running.currentTask?.let { put("currentTask", it) }
                running.profileId?.let { put("profileId", it) }
                running.countUpProfileId?.let { put("countUpProfileId", it) }
                // Optional (phase 11): the PC's planning stage.
                running.planningStartedAt?.let { put("planningStartedAt", writeTime(it)) }
                running.planningEndsAt?.let { put("planningEndsAt", writeTime(it)) }
                running.offSince?.let { put("offSince", writeTime(it)) }
                // Optional (ADR 85, PS1b review B3): when the session itself started; absent from older apps and null is left out.
                running.sessionStartedAt?.let { put("sessionStartedAt", writeTime(it)) }
            })
        }
        // Optional (ADR 42): a PC's answers, its end-early offer, its goal and its profiles for the start picker.
        file.actionResults?.let { list ->
            put("actionResults", JsonArray(list.map { result ->
                buildJsonObject {
                    put("id", result.id)
                    put("ok", result.ok)
                    put("status", result.status)
                    result.message?.let { put("message", it) }
                    result.planVersion?.let { put("planVersion", it) }
                    result.planEditedAt?.let { put("planEditedAt", writeTime(it)) }
                }
            }))
        }
        file.endEarly?.let { offer ->
            put("endEarly", buildJsonObject {
                put("requestId", offer.requestId)
                put("phaseStartedAt", writeTime(offer.phaseStartedAt))
                put("allowedFrom", writeTime(offer.allowedFrom))
                put("minReasonLength", offer.minReasonLength)
                offer.note?.let { put("note", it) }
            })
        }
        file.goalMinutes?.let { put("goalMinutes", it) }
        file.profileOptions?.let { list ->
            put("profileOptions", JsonArray(list.map { option ->
                buildJsonObject {
                    put("id", option.id)
                    put("name", option.name)
                }
            }))
        }
        file.defaultProfileId?.let { put("defaultProfileId", it) }
        // Optional (ADR 42, 36): a PC's noise player.
        file.noise?.let { noise ->
            put("noise", buildJsonObject {
                put("playing", noise.playing)
                noise.name?.let { put("name", it) }
                put("volume", noise.volume)
                put("locked", noise.locked)
                put("at", writeTime(noise.at))
                // Optional (ADR 96): the headphones it is on; older apps ignore it.
                noise.headphone?.let { put("headphone", writeHeadphone(it)) }
            })
        }
        // Optional (phase 11b): a phone's placement during a PC session; label, times and counts only.
        file.placement?.let { placement ->
            put("placement", buildJsonObject {
                put("state", placement.state)
                put("since", writeTime(placement.since))
                placement.workUseUntil?.let { put("workUseUntil", writeTime(it)) }
                put("outCount", placement.outCount)
                put("pocketMinutes", placement.pocketMinutes)
                put("sessionStart", writeTime(placement.sessionStart))
            })
        }
        // Optional (ADR 48): the shared lists with their tombstones; older apps ignore them.
        file.nextTasks?.let { put("nextTasks", writeNextTasks(it)) }
        file.parked?.let { put("parked", writeParked(it)) }
        file.later?.let { put("later", writeLater(it)) }
        // Optional (ADR 56): the group's past keys, for opening backups; older apps ignore them.
        file.pastKeys?.let { put("pastKeys", writePastKeys(it)) }
        // Optional: this device's task categories, name and colour; older apps ignore them.
        file.categories?.let { put("categories", writeCategories(it)) }
        // Optional: a phone's daily step counts; older apps ignore them.
        file.steps?.let { put("steps", writeSteps(it)) }
        // Optional (ADR 65): a PC's work ended early today; older apps ignore it.
        file.workEnded?.let { put("workEnded", writeWorkEnded(it)) }
        // Optional (ADR 72): history, settle records, Auto-saved, handovers and receipts; older apps ignore them.
        file.taskHistory?.let { put("taskHistory", writeTaskHistory(it)) }
        file.pastSettled?.let { put("pastSettled", writePastSettled(it)) }
        file.autoSaved?.let { put("autoSaved", writeAutoSaved(it)) }
        file.handovers?.let { put("handovers", writeHandovers(it)) }
        file.handoverAcks?.let { acks -> put("handoverAcks", JsonArray(acks.map { ack -> buildJsonObject { put("id", ack.id); put("editedAt", writeTime(ack.editedAt)) } })) }
        // Optional (ADR 76): the task list's parts; a part the file doesn't carry is left out, as the PC leaves it out.
        file.taskParts?.let { parts -> com.accountabilibuddy.shared.tasks.TaskJson.writeParts(parts, withScopes = false).forEach { (name, value) -> put(name, value) } }
        // Optional (ADR 79): the goal lists and the year files this device merged; a part the file does not carry is left out.
        file.goalParts?.let { parts -> SyncGoalParts.write(parts).forEach { (name, value) -> put(name, value) } }
        file.goalYearsMerged?.let { put("goalYearsMerged", writeGoalYearsMerged(it)) }
        // Optional (ADR 68): the guidance mode this device chose; older apps ignore it.
        file.guidance?.let { guidance ->
            put("guidance", buildJsonObject {
                put("mode", guidance.mode)
                put("editedAt", writeTime(guidance.editedAt))
            })
        }
        // Optional (ADR 66): a PC's waits running in the background; older apps ignore them.
        file.armedEnds?.let { ends ->
            put("armedEnds", JsonArray(ends.map { end ->
                buildJsonObject {
                    put("id", end.id)
                    put("kind", end.kind)
                    put("readyAt", writeTime(end.readyAt))
                }
            }))
        }
        file.lunch?.let { lunch ->
            put("lunch", writeLunch(lunch))
        }
        file.pickups?.let { list ->
            put("pickups", JsonArray(list.map { pickup ->
                buildJsonObject {
                    put("deviceId", pickup.deviceId.toString())
                    put("sessionStart", writeTime(pickup.sessionStart))
                    put("count", pickup.count)
                    put("longestDownMinutes", pickup.longestDownMinutes)
                    put("countedUntil", writeTime(pickup.countedUntil))
                    if (pickup.emergencyMinutes > 0) put("emergencyMinutes", pickup.emergencyMinutes)
                }
            }))
        }
        // Optional (ADR 86): the receipts, last as in the PC's file; older apps ignore them.
        file.receipts?.let { put("receipts", SyncReceiptsJson.write(it)) }
        // Optional (ADR 87): the session notes, after the receipts as on the PC; older apps ignore them.
        file.sessionNotes?.let { put("sessionNotes", writeSessionNotes(it)) }
        // Optional (ADR 89): the device-only tags, last as on the PC; older apps ignore them.
        file.taskParts?.tagScopes?.let { put("tagScopes", com.accountabilibuddy.shared.tasks.TaskJson.writeTagScopes(it)) }
    }

    /** Null when the JSON isn't a complete sync file this app can read (see the class comment). */
    fun read(json: JsonObject): SyncFile? = try {
        readFile(json)
    } catch (e: NotASyncFileException) {
        null
    }

    private fun writeDevice(device: SyncDeviceCard): JsonObject = buildJsonObject {
        put("deviceId", device.deviceId.toString())
        put("name", device.name)
        put("kind", device.kind)
        put("appVersion", device.appVersion)
        put("writtenAt", writeTime(device.writtenAt))
        put("methods", JsonArray(device.methods.map { JsonPrimitive(it) }))
        put("historyOff", device.historyOff)
        put("seen", JsonObject(device.seen.entries.associate { (id, seen) -> id.toString() to JsonPrimitive(writeTime(seen)) }))
        // Optional (Task 18): written only when there are any, so a file without them is format 1 as before.
        if (device.companions.isNotEmpty()) {
            put("companions", JsonArray(device.companions.map { companion ->
                buildJsonObject {
                    put("name", companion.name)
                    put("kind", companion.kind)
                    put("linked", companion.linked)
                    put("lastHeard", companion.lastHeard?.let(::writeTime))
                }
            }))
        }

        // Optional (ADR 23), like the companions.
        device.nextAlarm?.let { put("nextAlarm", writeTime(it)) }

        // Optional (ADR 54): the device's key for re-keying the group.
        device.publicKey?.let { put("publicKey", it) }
    }

    private fun writeSession(session: SyncSession): JsonObject = buildJsonObject {
        put("start", writeTime(session.start))
        put("end", session.end?.let(::writeTime))
        put("profile", session.profile)
        put("added", session.added)
        if (session.tasks.isNotEmpty()) {
            put("tasks", SessionTaskItem.write(session.tasks, ::writeTime))
        }
        session.offMinutesBefore?.let { put("offMinutesBefore", it) }
    }

    private fun writeDrift(drift: SyncDrift): JsonObject = buildJsonObject {
        put("start", writeTime(drift.start))
        put("end", writeTime(drift.end))
        put("app", drift.app)
        put("site", drift.site)
        put("section", drift.section)
    }

    private fun writeDayPlan(plan: SyncDayPlan): JsonObject = buildJsonObject {
        put("planJson", plan.planJson)
        put("version", plan.version)
        put("editedAt", writeTime(plan.editedAt))
        put("basedOn", plan.basedOn)
    }

    private fun writeDocument(document: SyncDocument): JsonObject = buildJsonObject {
        put("key", document.key)
        put("json", document.json)
        put("editedAt", writeTime(document.editedAt))
    }

    /** The lunch's JSON (ADR 88): start, end and edit stamp as before; allowance, counted pieces and the discarded mark only when set. */
    fun writeLunch(lunch: SyncLunch): JsonObject = buildJsonObject {
        put("start", writeTime(lunch.start))
        put("end", writeTime(lunch.end))
        lunch.editedAt?.let { put("editedAt", writeTime(it)) }
        lunch.allowance?.let { put("allowance", it) }
        lunch.counted?.let { pieces ->
            put("counted", JsonArray(pieces.map { piece -> buildJsonObject { put("start", writeTime(piece.start)); put("end", writeTime(piece.end)) } }))
        }
        if (lunch.discarded) put("discarded", true)
    }

    /** Reads a lunch: a missing `counted` stays null (an older app: keep ours), an empty list stays empty. */
    fun readLunch(lunch: JsonObject): SyncLunch = SyncLunch(
        lunch.requiredTime("start"),
        lunch.requiredTime("end"),
        lunch.optionalTime("editedAt"),
        (lunch["allowance"] as? kotlinx.serialization.json.JsonPrimitive)?.takeIf { !it.isString }?.content?.toIntOrNull(),
        (lunch["counted"] as? JsonArray)?.mapNotNull { (it as? JsonObject)?.let { piece -> runCatching { LunchPiece(piece.requiredTime("start"), piece.requiredTime("end")) }.getOrNull() } },
        (lunch["discarded"] as? kotlinx.serialization.json.JsonPrimitive)?.content == "true",
    )

    private fun writeTime(time: Instant): String = dotNetTime.format(time.atOffset(ZoneOffset.UTC))

    private fun readFile(json: JsonObject): SyncFile {
        val formatVersion = json.requiredInt("formatVersion")
        if (formatVersion < 1 || formatVersion > SyncFile.CURRENT_FORMAT_VERSION) {
            throw NotASyncFileException()
        }

        return SyncFile(
            formatVersion,
            readDevice(json.requiredObject("device")),
            json.requiredObjects("sessions").map(::readSession),
            json.requiredObjects("drift").map(::readDrift),
            json.optionalObject("dayPlan")?.let(::readDayPlan),
            json.requiredObjects("documents").map(::readDocument),
            json.optionalTime("coversFrom"),
            readComebacks(json["comebacks"]),
            readPickups(json["pickups"]),
            json.optionalObject("lunch")?.let { lunch -> runCatching { readLunch(lunch) }.getOrNull() },
            readActions(json["actions"]),
            (json["acks"] as? JsonArray)?.mapNotNull { (it as? kotlinx.serialization.json.JsonPrimitive)?.takeIf { p -> p.isString }?.content },
            json.optionalObject("running")?.let { running ->
                runCatching {
                    SyncRunning(
                        (running["profile"] as? kotlinx.serialization.json.JsonPrimitive)?.takeIf { it.isString }?.content,
                        running.requiredTime("phaseStartedAt"),
                        running.optionalTime("phaseEndsAt"),
                        (running["isBreak"] as? kotlinx.serialization.json.JsonPrimitive)?.content == "true",
                        running.optionalTime("awaySince"),
                        optionalText(running, "currentTask"),
                        optionalText(running, "profileId"),
                        optionalText(running, "countUpProfileId"),
                        running.optionalTime("planningStartedAt"),
                        running.optionalTime("planningEndsAt"),
                        running.optionalTime("offSince"),
                        running.optionalTime("sessionStartedAt"),
                    )
                }.getOrNull()
            },
            json["events"] as? JsonArray,
            json.optionalObject("smartBedtime")?.let { smart ->
                SyncSmartBedtime(smart.optionalObject("workdays")?.let(::readSmartLevel), smart.optionalObject("offDays")?.let(::readSmartLevel))
            },
            (json["reminderActions"] as? JsonArray)?.mapNotNull { (it as? JsonObject)?.let(com.accountabilibuddy.shared.ReminderMessages::fromJson) },
            (json["blockers"] as? JsonArray)?.mapNotNull { element ->
                val b = element as? JsonObject ?: return@mapNotNull null
                fun text(key: String) = (b[key] as? JsonPrimitive)?.content
                SyncBlocker(
                    text("kind") ?: return@mapNotNull null,
                    text("id") ?: return@mapNotNull null,
                    text("name") ?: "",
                    text("on") == "true",
                    text("locked") == "true",
                )
            },
            json.optionalObject("wakeEstimate")?.let { estimate ->
                fun time(key: String) = (estimate[key] as? JsonPrimitive)?.takeIf { it.isString }?.content
                SyncWakeEstimate(time("workdays"), time("offDays"))
            },
            readActionResults(json["actionResults"]),
            readEndEarly(json["endEarly"]),
            (json["goalMinutes"] as? JsonPrimitive)?.takeIf { it !is JsonNull }?.intOrNull,
            (json["profileOptions"] as? JsonArray)?.mapNotNull { element ->
                val option = element as? JsonObject ?: return@mapNotNull null
                val id = optionalText(option, "id") ?: return@mapNotNull null
                SyncProfileOption(id, optionalText(option, "name") ?: "")
            },
            optionalText(json, "defaultProfileId"),
            readBeeminder(json["beeminder"]),
            readNoise(json["noise"]),
            readPlacement(json["placement"]),
            readNextTasks(json["nextTasks"]),
            readParked(json["parked"]),
            readLater(json["later"]),
            readPastKeys(json["pastKeys"]),
            readCategories(json["categories"]),
            readSteps(json["steps"]),
            readWorkEnded(json["workEnded"]),
            readArmedEnds(json["armedEnds"]),
            readGuidance(json["guidance"]),
            readTaskHistory(json["taskHistory"]),
            readPastSettled(json["pastSettled"]),
            readAutoSaved(json["autoSaved"]),
            readHandovers(json["handovers"]),
            readHandoverAcks(json["handoverAcks"]),
            readTaskParts(json),
            SyncGoalParts.read(json),
            readGoalYearsMerged(json["goalYearsMerged"]),
            SyncReceiptsJson.read(json["receipts"]),
            readSessionNotes(json["sessionNotes"])?.let { SessionNoteRules.clean(it) },
        )
    }

    /** The session notes (ADR 87) in the PC's shape (camelCase, nulls left out, a tombstone with no text). */
    fun writeSessionNotes(list: List<SyncSessionNote>): JsonArray = JsonArray(list.map { note ->
        buildJsonObject {
            put("id", note.id)
            note.text?.let { put("text", it) }
            put("at", writeTime(note.at))
            note.sessionStart?.let { put("sessionStart", writeTime(it)) }
            note.profileId?.let { put("profileId", it) }
            put("by", note.by)
            put("editedAt", writeTime(note.editedAt))
            note.deletedAt?.let { put("deletedAt", writeTime(it)) }
        }
    })

    /**
     * The session notes (ADR 87), leniently like the PC (`SyncLenientListConverter`): a value that isn't a list reads as none; an entry that
     * can't be read (no id, no time, no writing device, a wrong type) is left out, which only ever leaves a note out of a merge.
     */
    fun readSessionNotes(value: JsonElement?): List<SyncSessionNote>? {
        val array = value as? JsonArray ?: return null
        return array.mapNotNull { element ->
            val item = element as? JsonObject ?: return@mapNotNull null
            runCatching {
                SyncSessionNote(
                    item.requiredId("id").lowercase(),
                    item.optionalString("text"),
                    item.requiredTime("at"),
                    item.optionalTime("sessionStart"),
                    item.optionalString("profileId")?.also { if (!deviceIdForm.matches(it)) throw NotASyncFileException() }?.lowercase(),
                    item.requiredId("by").lowercase(),
                    item.requiredTime("editedAt"),
                    item.optionalTime("deletedAt"),
                )
            }.getOrNull()
        }
    }

    /** The year files merged (ADR 79), leniently: an item that does not read is dropped; a value that is not a list reads as none. */
    fun readGoalYearsMerged(value: JsonElement?): List<SyncGoalYearMerged>? {
        val list = value as? JsonArray ?: return null
        return list.mapNotNull { element ->
            val item = element as? JsonObject ?: return@mapNotNull null
            runCatching {
                val year = (item["year"] as? JsonPrimitive)?.takeIf { !it.isString && it !is JsonNull }?.content?.toIntOrNull() ?: if (item.containsKey("year")) error("year") else 0
                val rolledBy = (item["rolledBy"] as? JsonPrimitive)?.takeIf { it.isString }?.content?.let { java.util.UUID.fromString(it) } ?: if (item.containsKey("rolledBy")) error("rolledBy") else java.util.UUID(0L, 0L)
                val rolledAt = (item["rolledAt"] as? JsonPrimitive)?.takeIf { it.isString }?.content?.let { com.accountabilibuddy.shared.goals.GoalJson.parseTime(it) } ?: if (item.containsKey("rolledAt")) error("rolledAt") else DotNetTime.MIN
                SyncGoalYearMerged(year, rolledBy, rolledAt)
            }.getOrNull()
        }
    }

    private fun writeGoalYearsMerged(items: List<SyncGoalYearMerged>): JsonArray = JsonArray(items.map { item ->
        buildJsonObject {
            put("year", item.year)
            put("rolledBy", item.rolledBy.toString())
            put("rolledAt", com.accountabilibuddy.shared.goals.GoalJson.timeValue(item.rolledAt))
        }
    })

    /** ADR 76's parts of a file, leniently (TaskJson.readParts); null when it carries none of the five names. */
    fun readTaskParts(json: JsonObject): com.accountabilibuddy.shared.tasks.TaskParts? =
        if (TASK_PART_NAMES.none { json[it] != null && json[it] !is JsonNull }) null else com.accountabilibuddy.shared.tasks.TaskJson.readParts(json)

    /** The names ADR 76's parts have in a sync file, and ADR 89's tag scopes (written last in a file). */
    val TASK_PART_NAMES: List<String> = listOf("tasks", "labels", "views", "taskLog", "taskAccountSettings", "tagScopes")

    /** The guidance mode (ADR 68), leniently: a value without a mode or a time reads as none. */
    fun readGuidance(value: JsonElement?): SyncGuidance? {
        val guidance = value as? JsonObject ?: return null
        return runCatching { SyncGuidance(guidance.requiredString("mode"), guidance.requiredTime("editedAt")) }.getOrNull()
    }

    /** A PC's armed ends, leniently: an entry without an id, a kind or a ready time is dropped; a value that isn't a list reads as none. */
    fun readArmedEnds(value: JsonElement?): List<SyncArmedEnd>? {
        val list = value as? JsonArray ?: return null
        return list.mapNotNull { element ->
            val end = element as? JsonObject ?: return@mapNotNull null
            runCatching { SyncArmedEnd(end.requiredString("id"), end.requiredString("kind"), end.requiredTime("readyAt")) }.getOrNull()
        }
    }

    /** Work ended early in the PC's shape: {date: "yyyy-MM-dd", windows: [{start, end}], editedAt}. */
    fun writeWorkEnded(ended: SyncWorkEnded): JsonObject = buildJsonObject {
        put("date", ended.date.toString())
        put("windows", JsonArray(ended.windows.map { window ->
            buildJsonObject {
                put("start", writeTime(window.start))
                put("end", writeTime(window.end))
            }
        }))
        put("editedAt", writeTime(ended.editedAt))
    }

    /** Work ended early, leniently: a missing date or edit time leaves it out; a window that can't be read or has no length is dropped. */
    fun readWorkEnded(value: JsonElement?): SyncWorkEnded? {
        val ended = value as? JsonObject ?: return null
        return runCatching {
            val date = java.time.LocalDate.parse(ended.requiredString("date"))
            val editedAt = ended.requiredTime("editedAt")
            val windows = (ended["windows"] as? JsonArray).orEmpty().mapNotNull { element ->
                val window = element as? JsonObject ?: return@mapNotNull null
                runCatching { SyncWorkEndedWindow(window.requiredTime("start"), window.requiredTime("end")) }.getOrNull()
                    ?.takeIf { it.end.isAfter(it.start) }
            }
            SyncWorkEnded(date, windows, editedAt)
        }.getOrNull()
    }

    /** A phone's step counts in the PC's shape: {goal, readAt, days: [{date: "yyyy-MM-dd", count}]}. */
    fun writeSteps(steps: SyncSteps): JsonObject = buildJsonObject {
        put("goal", steps.goal)
        put("readAt", writeTime(steps.readAt))
        put("days", JsonArray(steps.days.map { day ->
            buildJsonObject {
                put("date", day.date.toString())
                put("count", day.count)
            }
        }))
    }

    /**
     * Step counts leniently: anything that can't be read (not an object, no goal or time, a day with a bad date or count) is left
     * out rather than failing the file; at most [SyncSteps.MAX_DAYS] days, the newest, oldest first.
     */
    fun readSteps(value: JsonElement?): SyncSteps? {
        val steps = value as? JsonObject ?: return null
        return runCatching {
            val goal = steps.requiredInt("goal")
            val readAt = steps.requiredTime("readAt")
            val days = (steps["days"] as? JsonArray).orEmpty().mapNotNull { element ->
                val day = element as? JsonObject ?: return@mapNotNull null
                runCatching {
                    val count = day.requiredInt("count")
                    if (count < 0) null else SyncStepDay(java.time.LocalDate.parse(day.requiredString("date")), count)
                }.getOrNull()
            }.distinctBy { it.date }.sortedBy { it.date }.takeLast(SyncSteps.MAX_DAYS)
            if (goal in 1..SyncSteps.MAX_GOAL) SyncSteps(goal, readAt, days) else null
        }.getOrNull()
    }

    /** The next session's tasks as the sync file carries them (ADR 48), in the PC's shape (camelCase, nulls left out, tombstones with no text). */
    fun writeNextTasks(list: List<SyncNextTask>): JsonArray = JsonArray(list.map { task ->
        buildJsonObject {
            put("id", task.id)
            put("title", task.title)
            put("doneAt", task.doneAt?.let(::writeTime))
            task.category?.let { put("category", it) }
            task.categoryColor?.let { put("categoryColor", it) }
            task.subtasks?.let { put("subtasks", SessionTaskItem.write(it, ::writeTime)) }
            put("editedAt", writeTime(task.editedAt))
            task.deletedAt?.let { put("deletedAt", writeTime(it)) }
            put("position", task.position)
            task.estimateMinutes?.let { put("estimateMinutes", it) }
            task.note?.let { put("note", it) }
            task.plannedFor?.let { put("plannedFor", writePlannedFor(it)) }
            task.labels?.let { put("labels", writeLabels(it)) }
            task.localTo?.let { put("localTo", it) }
        }
    })

    /** An optional list; an entry that can't be read is left out rather than failing the file. */
    fun readNextTasks(value: JsonElement?): List<SyncNextTask>? {
        val array = value as? JsonArray ?: return null
        return array.mapNotNull { element ->
            val item = element as? JsonObject ?: return@mapNotNull null
            runCatching {
                SyncNextTask(
                    item.requiredId("id"),
                    item.optionalString("title") ?: "",
                    item.optionalTime("doneAt"),
                    item.optionalString("category"),
                    item.optionalString("categoryColor"),
                    (item["subtasks"] as? JsonArray)?.let { steps -> SessionTaskItem.read(steps).filter { it.id != null } },
                    item.requiredTime("editedAt"),
                    item.optionalTime("deletedAt"),
                    item.position(),
                    item.optionalInt("estimateMinutes"),
                    item.optionalString("note"),
                    readPlannedFor(item["plannedFor"]),
                    readLabels(item["labels"]),
                    item.optionalString("localTo"),
                )
            }.getOrNull()
        }
    }

    /** The Later list as the sync file carries it (ADR 50), in the PC's shape (camelCase, nulls left out, tombstones with no text). */
    fun writeLater(list: List<SyncLaterItem>): JsonArray = JsonArray(list.map { item ->
        buildJsonObject {
            put("id", item.id)
            put("title", item.title)
            item.subtasks?.let { put("subtasks", SessionTaskItem.write(it, ::writeTime)) }
            item.category?.let { put("category", it) }
            item.categoryColor?.let { put("categoryColor", it) }
            item.estimateMinutes?.let { put("estimateMinutes", it) }
            item.note?.let { put("note", it) }
            item.dueOn?.let { put("dueOn", it) }
            put("editedAt", writeTime(item.editedAt))
            item.deletedAt?.let { put("deletedAt", writeTime(it)) }
            put("position", item.position)
            item.plannedFor?.let { put("plannedFor", writePlannedFor(it)) }
            item.doneAt?.let { put("doneAt", writeTime(it)) }
            item.labels?.let { put("labels", writeLabels(it)) }
            item.localTo?.let { put("localTo", it) }
            // ADR 76's marker for a newer PC's Next bin (Q10): passed on as it came.
            item.bin?.let { put("bin", it) }
        }
    })

    /** A device's task categories as the sync file carries them, in the PC's shape (camelCase). */
    fun writeCategories(list: List<SyncCategory>): JsonArray = JsonArray(list.map { category ->
        buildJsonObject {
            put("name", category.name)
            put("color", category.color)
            category.colorEditedAt?.let { put("colorEditedAt", writeTime(it)) }
        }
    })

    /**
     * An optional list; an entry with no usable name is left out rather than failing the file, a colour that isn't "#RRGGBB" becomes
     * [FALLBACK_CATEGORY_COLOR], and at most [MAX_CATEGORIES] are kept (as the PC reads them).
     */
    fun readCategories(value: JsonElement?): List<SyncCategory>? {
        val array = value as? JsonArray ?: return null
        return array.mapNotNull { element ->
            val item = element as? JsonObject ?: return@mapNotNull null
            val name = item.optionalString("name")?.trim()?.takeIf { it.isNotEmpty() && it.length <= MAX_CATEGORY_NAME_LENGTH } ?: return@mapNotNull null
            val color = item.optionalString("color")?.takeIf { it.matches(CATEGORY_COLOR) } ?: FALLBACK_CATEGORY_COLOR
            // A stamp that isn't a time counts as none.
            SyncCategory(name, color, runCatching { item.optionalTime("colorEditedAt") }.getOrNull())
        }.take(MAX_CATEGORIES)
    }

    private const val MAX_CATEGORIES = 100
    private const val MAX_CATEGORY_NAME_LENGTH = 500
    private const val FALLBACK_CATEGORY_COLOR = "#2563EB"
    private val CATEGORY_COLOR = Regex("#[0-9A-Fa-f]{6}")

    /** The past group keys as the sync file carries them (ADR 56), in the PC's shape (camelCase). */
    fun writePastKeys(list: List<SyncPastKey>): JsonArray = JsonArray(list.map { key ->
        buildJsonObject {
            put("groupId", key.groupId)
            put("key", key.key)
            put("retiredAt", writeTime(key.retiredAt))
        }
    })

    /** An optional list; an entry that can't be read is left out rather than failing the file. */
    fun readPastKeys(value: JsonElement?): List<SyncPastKey>? {
        val array = value as? JsonArray ?: return null
        return array.mapNotNull { element ->
            val item = element as? JsonObject ?: return@mapNotNull null
            runCatching {
                SyncPastKey(item.optionalString("groupId")!!, item.optionalString("key")!!, item.requiredTime("retiredAt"))
            }.getOrNull()
        }
    }

    /** An optional list; an entry that can't be read is left out rather than failing the file. */
    fun readLater(value: JsonElement?): List<SyncLaterItem>? {
        val array = value as? JsonArray ?: return null
        return array.mapNotNull { element ->
            val item = element as? JsonObject ?: return@mapNotNull null
            runCatching {
                SyncLaterItem(
                    item.requiredId("id"),
                    item.optionalString("title") ?: "",
                    (item["subtasks"] as? JsonArray)?.let { steps -> SessionTaskItem.read(steps).filter { it.id != null } },
                    item.optionalString("category"),
                    item.optionalString("categoryColor"),
                    item.optionalInt("estimateMinutes"),
                    item.optionalString("note"),
                    item.optionalString("dueOn"),
                    item.requiredTime("editedAt"),
                    item.optionalTime("deletedAt"),
                    item.position(),
                    readPlannedFor(item["plannedFor"]),
                    item.optionalTime("doneAt"),
                    readLabels(item["labels"]),
                    item.optionalString("localTo"),
                    item.optionalString("bin"),
                )
            }.getOrNull()
        }
    }

    // The day part a task is planned for (ADR 50): kept as the PC wrote it, so it comes back out unchanged. Not an object with all three texts: none.
    private fun writePlannedFor(slot: TaskPlannedFor): JsonObject = buildJsonObject {
        put("date", slot.date)
        put("partId", slot.partId)
        put("start", slot.start)
    }

    private fun readPlannedFor(value: JsonElement?): TaskPlannedFor? {
        val json = value as? JsonObject ?: return null
        return runCatching { TaskPlannedFor(json.requiredString("date"), json.requiredString("partId"), json.requiredString("start")) }.getOrNull()
    }

    /** The come-backs as the sync file carries them (ADR 48). */
    fun writeParked(list: List<SyncParked>): JsonArray = JsonArray(list.map { parked ->
        buildJsonObject {
            put("id", parked.id)
            put("text", parked.text)
            put("createdAt", writeTime(parked.createdAt))
            parked.doneAt?.let { put("doneAt", writeTime(it)) }
            put("editedAt", writeTime(parked.editedAt))
            parked.deletedAt?.let { put("deletedAt", writeTime(it)) }
            put("position", parked.position)
            parked.category?.let { put("category", it) }
            parked.categoryColor?.let { put("categoryColor", it) }
            parked.labels?.let { put("labels", writeLabels(it)) }
            parked.localTo?.let { put("localTo", it) }
        }
    })

    /** An optional list; an entry that can't be read is left out rather than failing the file. */
    fun readParked(value: JsonElement?): List<SyncParked>? {
        val array = value as? JsonArray ?: return null
        return array.mapNotNull { element ->
            val item = element as? JsonObject ?: return@mapNotNull null
            runCatching {
                SyncParked(
                    item.requiredId("id"),
                    item.optionalString("text") ?: "",
                    item.requiredTime("createdAt"),
                    item.optionalTime("doneAt"),
                    item.requiredTime("editedAt"),
                    item.optionalTime("deletedAt"),
                    item.position(),
                    item.optionalString("category"),
                    item.optionalString("categoryColor"),
                    readLabels(item["labels"]),
                    item.optionalString("localTo"),
                )
            }.getOrNull()
        }
    }

    // A shared item's id: the 36-character form the PC reads a Guid in, kept as written.
    private fun JsonObject.requiredId(name: String): String =
        requiredString(name).also { if (!deviceIdForm.matches(it)) throw NotASyncFileException() }

    // A position: a number; anything else (or not finite) is 0, so the order is the same on every device.
    private fun JsonObject.position(): Double =
        (this["position"] as? JsonPrimitive)?.takeIf { it !is JsonNull && !it.isString }?.doubleOrNull?.takeIf { it.isFinite() } ?: 0.0

    // Phase 11b: a placement that can't be read is left out rather than failing the file.
    private fun readPlacement(value: JsonElement?): SyncPlacement? {
        val placement = value as? JsonObject ?: return null
        return runCatching {
            SyncPlacement(
                optionalText(placement, "state") ?: SyncPlacement.UNKNOWN,
                placement.requiredTime("since"),
                placement.optionalTime("workUseUntil"),
                ((placement["outCount"] as? JsonPrimitive)?.takeIf { !it.isString }?.intOrNull ?: 0).coerceAtLeast(0),
                ((placement["pocketMinutes"] as? JsonPrimitive)?.takeIf { !it.isString }?.intOrNull ?: 0).coerceAtLeast(0),
                placement.requiredTime("sessionStart"),
            )
        }.getOrNull()
    }

    // ADR 42, 36: a noise player that can't be read is left out rather than failing the file.
    private fun readNoise(value: JsonElement?): SyncNoise? {
        val noise = value as? JsonObject ?: return null
        return runCatching {
            SyncNoise(
                (noise["playing"] as? JsonPrimitive)?.takeIf { !it.isString }?.booleanOrNull ?: false,
                optionalText(noise, "name"),
                ((noise["volume"] as? JsonPrimitive)?.takeIf { !it.isString }?.doubleOrNull ?: 0.0).coerceIn(0.0, 1.0),
                (noise["locked"] as? JsonPrimitive)?.takeIf { !it.isString }?.booleanOrNull ?: false,
                noise.requiredTime("at"),
                readHeadphone(noise["headphone"]),
            )
        }.getOrNull()
    }

    /** ADR 96: `{ "id", "connectedAt" }`, in a file's `noise.headphone` and in a takeover pause's request. */
    fun writeHeadphone(headphone: SyncHeadphone): JsonObject = buildJsonObject {
        put("id", headphone.id)
        put("connectedAt", writeTime(headphone.connectedAt))
    }

    /**
     * ADR 96: headphones that can't be read (not 32 hex characters, no time) are left out, never failing the rest. Upper-case hex is read
     * as lower case.
     */
    fun readHeadphone(value: JsonElement?): SyncHeadphone? {
        val headphone = value as? JsonObject ?: return null
        return runCatching {
            val id = headphone.requiredString("id").lowercase(Locale.ROOT)
            if (id.length != HEADPHONE_ID_LENGTH || !id.all { it in '0'..'9' || it in 'a'..'f' }) {
                return null
            }

            SyncHeadphone(id, headphone.requiredTime("connectedAt"))
        }.getOrNull()
    }

    // ADR 42: an optional list; an entry that can't be read is left out rather than failing the file.
    private fun readActionResults(value: JsonElement?): List<SyncActionResult>? {
        val array = value as? JsonArray ?: return null
        return array.mapNotNull { element ->
            val item = element as? JsonObject ?: return@mapNotNull null
            runCatching {
                SyncActionResult(
                    item.requiredString("id"),
                    (item["ok"] as? JsonPrimitive)?.takeIf { !it.isString }?.booleanOrNull ?: false,
                    // A result without a status (shouldn't happen) reads by its ok flag.
                    optionalText(item, "status") ?: if ((item["ok"] as? JsonPrimitive)?.booleanOrNull == true) SyncActionResult.STATUS_APPLIED else SyncActionResult.STATUS_REFUSED,
                    optionalText(item, "message"),
                    optionalText(item, "planVersion"),
                    item.optionalTime("planEditedAt"),
                )
            }.getOrNull()
        }
    }

    // ADR 42: an offer that can't be read is left out rather than failing the file.
    private fun readEndEarly(value: JsonElement?): SyncEndEarlyOffer? {
        val offer = value as? JsonObject ?: return null
        return runCatching {
            SyncEndEarlyOffer(
                offer.requiredString("requestId"),
                offer.requiredTime("phaseStartedAt"),
                offer.requiredTime("allowedFrom"),
                (offer["minReasonLength"] as? JsonPrimitive)?.intOrNull ?: 0,
                optionalText(offer, "note"),
            )
        }.getOrNull()
    }

    /** An optional string field; anything that isn't a string reads as null. */
    private fun optionalText(json: JsonObject, name: String): String? =
        (json[name] as? JsonPrimitive)?.takeIf { it !is JsonNull && it.isString }?.content

    // ADR 43: an optional list; an entry that can't be read is left out rather than failing the file.
    private fun readBeeminder(value: kotlinx.serialization.json.JsonElement?): List<SyncBeeminderGoal>? {
        val array = value as? JsonArray ?: return null
        return array.mapNotNull { element ->
            val item = element as? JsonObject ?: return@mapNotNull null
            runCatching {
                SyncBeeminderGoal(
                    item.requiredString("title"),
                    (item["needed"] as? JsonPrimitive)?.takeIf { it.isString }?.content ?: "",
                    (item["safeDays"] as? JsonPrimitive)?.content?.toIntOrNull() ?: 0,
                    item.requiredTime("dueAt"),
                )
            }.getOrNull()
        }
    }

    private fun writeSmartLevel(level: SyncSmartLevel): JsonObject = buildJsonObject {
        level.levelMinutes?.let { put("levelMinutes", it) }
        put("nights", level.nights)
        put("latencyMinutes", level.latencyMinutes)
        level.averageAsleep?.let { put("averageAsleep", it) }
        level.averageSleptMinutes?.let { put("averageSleptMinutes", it) }
        put("madeThisWeek", level.madeThisWeek)
        put("askedThisWeek", level.askedThisWeek)
    }

    // ADR 34: a part that can't be read is left out rather than failing the file.
    private fun readSmartLevel(json: JsonObject): SyncSmartLevel? = runCatching {
        fun int(key: String): Int? = (json[key] as? kotlinx.serialization.json.JsonPrimitive)?.content?.toIntOrNull()
        SyncSmartLevel(
            int("levelMinutes"), int("nights") ?: 0, int("latencyMinutes") ?: 15,
            (json["averageAsleep"] as? kotlinx.serialization.json.JsonPrimitive)?.takeIf { it.isString }?.content,
            int("averageSleptMinutes"), int("madeThisWeek") ?: 0, int("askedThisWeek") ?: 0,
        )
    }.getOrNull()

    // ADR 26: an optional list; an entry that can't be read is left out rather than failing the file.
    private fun readActions(value: kotlinx.serialization.json.JsonElement?): List<SyncAction>? {
        val array = value as? JsonArray ?: return null
        return array.mapNotNull { element ->
            val item = element as? JsonObject ?: return@mapNotNull null
            runCatching {
                SyncAction(
                    item.requiredString("id"), item.requiredString("kind"), readDeviceId(item.requiredString("target")),
                    (item["item"] as? kotlinx.serialization.json.JsonPrimitive)?.takeIf { it.isString }?.content,
                    (item["text"] as? kotlinx.serialization.json.JsonPrimitive)?.takeIf { it.isString }?.content,
                    item.requiredTime("at"),
                )
            }.getOrNull()
        }
    }

    // ADR 30: an optional list; an entry that can't be read is left out rather than failing the file.
    private fun readComebacks(value: kotlinx.serialization.json.JsonElement?): List<SyncComeback>? {
        val array = value as? JsonArray ?: return null
        return array.mapNotNull { element ->
            val item = element as? JsonObject ?: return@mapNotNull null
            runCatching { SyncComeback(item.requiredString("id"), item.requiredString("text"), item.requiredTime("createdAt")) }.getOrNull()
        }
    }

    // ADR 26: an optional list; an entry that can't be read is left out rather than failing the file.
    private fun readPickups(value: kotlinx.serialization.json.JsonElement?): List<SyncPickup>? {
        val array = value as? JsonArray ?: return null
        return array.mapNotNull { element ->
            val item = element as? JsonObject ?: return@mapNotNull null
            runCatching {
                SyncPickup(
                    readDeviceId(item.requiredString("deviceId")), item.requiredTime("sessionStart"), item.requiredInt("count"),
                    item.requiredInt("longestDownMinutes"), item.requiredTime("countedUntil"),
                    (item["emergencyMinutes"] as? kotlinx.serialization.json.JsonPrimitive)?.content?.toIntOrNull() ?: 0,
                )
            }.getOrNull()
        }
    }

    private fun readDevice(json: JsonObject): SyncDeviceCard {
        val deviceId = readDeviceId(json.requiredString("deviceId"))
        if (deviceId == emptyDeviceId) {
            throw NotASyncFileException()
        }

        return SyncDeviceCard(
            deviceId,
            json.requiredString("name"),
            json.requiredString("kind"),
            json.requiredString("appVersion"),
            json.requiredTime("writtenAt"),
            json.requiredStrings("methods"),
            json.flag("historyOff"),
            json.requiredObject("seen").entries.associate { (id, seen) -> readDeviceId(id) to readTime(stringOf(seen)) },
            (json["companions"] as? JsonArray).orEmpty().map { element ->
                val companion = element as? JsonObject ?: throw NotASyncFileException()
                SyncCompanion(
                    companion.requiredString("name"),
                    companion.requiredString("kind"),
                    companion.flag("linked"),
                    companion.optionalTime("lastHeard"),
                )
            },
            json.optionalTime("nextAlarm"),
            json.optionalString("publicKey"),
        )
    }

    private fun readSession(json: JsonObject): SyncSession = SyncSession(
        json.requiredTime("start"),
        json.optionalTime("end"),
        json.optionalString("profile"),
        json.flag("added"),
        SessionTaskItem.read(json["tasks"] as? JsonArray),
        json.optionalInt("offMinutesBefore"),
    )

    private fun readDrift(json: JsonObject): SyncDrift = SyncDrift(
        json.requiredTime("start"),
        json.requiredTime("end"),
        json.requiredString("app"),
        json.optionalString("site"),
        json.optionalString("section"),
    )

    private fun readDayPlan(json: JsonObject): SyncDayPlan = SyncDayPlan(
        json.requiredString("planJson"),
        json.requiredString("version"),
        json.requiredTime("editedAt"),
        json.optionalString("basedOn"),
    )

    private fun readDocument(json: JsonObject): SyncDocument = SyncDocument(
        json.requiredString("key"),
        json.requiredString("json"),
        json.requiredTime("editedAt"),
    )

    // The PC reads a Guid only in its 36-character form (upper or lower case); java.util.UUID would take shorter ones.
    private fun readDeviceId(text: String): UUID =
        if (deviceIdForm.matches(text)) UUID.fromString(text) else throw NotASyncFileException()

    private fun readTime(text: String): Instant = try {
        OffsetDateTime.parse(com.accountabilibuddy.shared.goals.GoalJson.unmark(text)).toInstant()
    } catch (e: DateTimeParseException) {
        throw NotASyncFileException()
    }

    /** A JSON string's text; anything else (null, a number, an object) isn't. */
    private fun stringOf(value: JsonElement?): String =
        (value as? JsonPrimitive)?.takeIf { it !is JsonNull && it.isString }?.content ?: throw NotASyncFileException()

    private fun JsonObject.requiredString(name: String): String = stringOf(this[name])

    private fun JsonObject.optionalString(name: String): String? = when (val value = this[name]) {
        null, JsonNull -> null
        else -> stringOf(value)
    }

    private fun JsonObject.requiredTime(name: String): Instant = readTime(requiredString(name))

    // A whole number, or none when it is missing, null or not a number (an optional extra the PC may send).
    private fun JsonObject.optionalInt(name: String): Int? = (this[name] as? JsonPrimitive)?.takeIf { it !is JsonNull }?.intOrNull

    private fun JsonObject.optionalTime(name: String): Instant? = optionalString(name)?.let(::readTime)

    // As the PC's reader: a number, or a number in a string.
    private fun JsonObject.requiredInt(name: String): Int =
        (this[name] as? JsonPrimitive)?.takeIf { it !is JsonNull }?.intOrNull ?: throw NotASyncFileException()

    // As the PC's reader: missing is false; null or anything but true and false isn't read.
    private fun JsonObject.flag(name: String): Boolean = when (val value = this[name]) {
        null -> false
        is JsonPrimitive -> value.takeIf { it !is JsonNull && !it.isString }?.booleanOrNull ?: throw NotASyncFileException()
        else -> throw NotASyncFileException()
    }

    private fun JsonObject.requiredObject(name: String): JsonObject = this[name] as? JsonObject ?: throw NotASyncFileException()

    private fun JsonObject.optionalObject(name: String): JsonObject? = when (val value = this[name]) {
        null, JsonNull -> null
        is JsonObject -> value
        else -> throw NotASyncFileException()
    }

    private fun JsonObject.requiredArray(name: String): JsonArray = this[name] as? JsonArray ?: throw NotASyncFileException()

    private fun JsonObject.requiredObjects(name: String): List<JsonObject> =
        requiredArray(name).map { it as? JsonObject ?: throw NotASyncFileException() }

    private fun JsonObject.requiredStrings(name: String): List<String> = requiredArray(name).map(::stringOf)

    // ---- ADR 72: labels, history, settle records, Auto-saved, handovers ----

    private fun writeLabels(labels: List<String>): JsonArray = JsonArray(labels.map { JsonPrimitive(it) })

    private fun readLabels(value: JsonElement?): List<String>? =
        TaskLabels.clean((value as? JsonArray)?.mapNotNull { (it as? JsonPrimitive)?.takeIf { primitive -> primitive.isString }?.content })

    private fun writeHistoryTask(task: SyncHistoryTask): JsonObject = buildJsonObject {
        put("id", task.id)
        put("title", task.title)
        put("doneAt", task.doneAt?.let(::writeTime))
        put("subtasks", SessionTaskItem.write(task.subtasks, ::writeTime))
        task.category?.let { put("category", it) }
        task.categoryColor?.let { put("categoryColor", it) }
        task.estimateMinutes?.let { put("estimateMinutes", it) }
        task.note?.let { put("note", it) }
        task.labels?.let { put("labels", writeLabels(it)) }
        task.localTo?.let { put("localTo", it) }
    }

    private fun readHistoryTask(json: JsonObject): SyncHistoryTask? = runCatching {
        SyncHistoryTask(
            json.requiredId("id"),
            json.optionalString("title") ?: "",
            json.optionalTime("doneAt"),
            SessionTaskItem.read(json["subtasks"] as? JsonArray),
            json.optionalString("category"),
            json.optionalString("categoryColor"),
            json.optionalInt("estimateMinutes"),
            json.optionalString("note"),
            readLabels(json["labels"]),
            json.optionalString("localTo"),
        )
    }.getOrNull()

    fun writeTaskHistory(list: List<SyncTaskHistoryEntry>): JsonArray = JsonArray(list.map { entry ->
        buildJsonObject {
            entry.sessionStart?.let { put("sessionStart", writeTime(it)) }
            put("tasks", JsonArray(entry.tasks.map(::writeHistoryTask)))
            if (entry.outside) put("outside", true)
            entry.deleted?.let { gone ->
                put("deleted", JsonArray(gone.map { item ->
                    buildJsonObject {
                        put("task", writeHistoryTask(item.task))
                        put("deletedAt", writeTime(item.deletedAt))
                    }
                }))
            }
        }
    })

    fun readTaskHistory(value: JsonElement?): List<SyncTaskHistoryEntry>? {
        val array = value as? JsonArray ?: return null
        return array.mapNotNull { element ->
            val entry = element as? JsonObject ?: return@mapNotNull null
            runCatching {
                SyncTaskHistoryEntry(
                    entry.optionalTime("sessionStart"),
                    (entry["tasks"] as? JsonArray).orEmpty().mapNotNull { (it as? JsonObject)?.let(::readHistoryTask) },
                    (entry["outside"] as? JsonPrimitive)?.booleanOrNull == true,
                    (entry["deleted"] as? JsonArray)?.mapNotNull { element ->
                        val item = element as? JsonObject ?: return@mapNotNull null
                        runCatching {
                            val task = (item["task"] as? JsonObject)?.let(::readHistoryTask) ?: return@mapNotNull null
                            SyncDeletedPastTask(task, item.requiredTime("deletedAt"))
                        }.getOrNull()
                    },
                )
            }.getOrNull()
        }
    }

    fun writePastSettled(list: List<SyncPastSettled>): JsonArray = JsonArray(list.map { record ->
        buildJsonObject {
            put("id", record.id)
            put("state", record.state)
            put("editedAt", writeTime(record.editedAt))
            record.deletedAt?.let { put("deletedAt", writeTime(it)) }
            put("position", record.position)
            record.localTo?.let { put("localTo", it) }
        }
    })

    fun readPastSettled(value: JsonElement?): List<SyncPastSettled>? {
        val array = value as? JsonArray ?: return null
        return array.mapNotNull { element ->
            val item = element as? JsonObject ?: return@mapNotNull null
            runCatching {
                SyncPastSettled(item.requiredId("id"), item.requiredString("state"), item.requiredTime("editedAt"), item.optionalTime("deletedAt"), item.position(), item.optionalString("localTo"))
            }.getOrNull()
        }
    }

    fun writeAutoSaved(list: List<SyncAutoSavedItem>): JsonArray = JsonArray(list.map(::writeAutoSavedItem))

    private fun writeAutoSavedItem(item: SyncAutoSavedItem): JsonObject = buildJsonObject {
        put("id", item.id)
        put("title", item.title)
        put("wrapUpOf", item.wrapUpOf)
        put("savedAt", writeTime(item.savedAt))
        put("editedAt", writeTime(item.editedAt))
        item.deletedAt?.let { put("deletedAt", writeTime(it)) }
        put("position", item.position)
        item.category?.let { put("category", it) }
        item.categoryColor?.let { put("categoryColor", it) }
        item.labels?.let { put("labels", writeLabels(it)) }
        item.localTo?.let { put("localTo", it) }
    }

    private fun readAutoSavedItem(item: JsonObject): SyncAutoSavedItem? = runCatching {
        SyncAutoSavedItem(
            item.requiredId("id"), item.optionalString("title") ?: "", item.optionalString("wrapUpOf") ?: "", item.requiredTime("savedAt"),
            item.requiredTime("editedAt"), item.optionalTime("deletedAt"), item.position(), item.optionalString("category"),
            item.optionalString("categoryColor"), readLabels(item["labels"]), item.optionalString("localTo"),
        )
    }.getOrNull()

    fun readAutoSaved(value: JsonElement?): List<SyncAutoSavedItem>? =
        (value as? JsonArray)?.mapNotNull { (it as? JsonObject)?.let(::readAutoSavedItem) }

    fun writeHandovers(list: List<SyncHandover>): JsonArray = JsonArray(list.map { handover ->
        buildJsonObject {
            put("to", handover.to)
            put("id", handover.id)
            put("list", handover.list)
            put("editedAt", writeTime(handover.editedAt))
            put("sentAt", writeTime(handover.sentAt))
            handover.nextTask?.let { put("nextTask", writeNextTasks(listOf(it))[0]) }
            handover.laterItem?.let { put("laterItem", writeLater(listOf(it))[0]) }
            handover.parkedItem?.let { put("parkedItem", writeParked(listOf(it))[0]) }
            handover.autoSavedItem?.let { put("autoSavedItem", writeAutoSavedItem(it)) }
            handover.pastTask?.let { past ->
                put("pastTask", buildJsonObject {
                    put("sourceDeviceId", past.sourceDeviceId)
                    put("sourceName", past.sourceName)
                    past.sessionStart?.let { put("sessionStart", writeTime(it)) }
                    put("task", writeHistoryTask(past.task))
                    put("editedAt", writeTime(past.editedAt))
                })
            }
        }
    })

    fun readHandovers(value: JsonElement?): List<SyncHandover>? {
        val array = value as? JsonArray ?: return null
        return array.mapNotNull { element ->
            val item = element as? JsonObject ?: return@mapNotNull null
            runCatching {
                val past = (item["pastTask"] as? JsonObject)?.let { json ->
                    val task = (json["task"] as? JsonObject)?.let(::readHistoryTask)
                    task?.let { SyncKeptPast(json.requiredId("sourceDeviceId"), json.optionalString("sourceName") ?: "", json.optionalTime("sessionStart"), it, json.requiredTime("editedAt")) }
                }
                SyncHandover(
                    item.requiredId("to"), item.requiredId("id"), item.requiredString("list"), item.requiredTime("editedAt"), item.requiredTime("sentAt"),
                    readNextTasks(item["nextTask"]?.let { JsonArray(listOf(it)) })?.firstOrNull(),
                    readLater(item["laterItem"]?.let { JsonArray(listOf(it)) })?.firstOrNull(),
                    readParked(item["parkedItem"]?.let { JsonArray(listOf(it)) })?.firstOrNull(),
                    (item["autoSavedItem"] as? JsonObject)?.let(::readAutoSavedItem),
                    past,
                )
            }.getOrNull()
        }
    }

    fun readHandoverAcks(value: JsonElement?): List<SyncHandoverAck>? {
        val array = value as? JsonArray ?: return null
        return array.mapNotNull { element ->
            val item = element as? JsonObject ?: return@mapNotNull null
            runCatching { SyncHandoverAck(item.requiredId("id"), item.requiredTime("editedAt")) }.getOrNull()
        }
    }

    /** Thrown inside [read] at the first thing that can't be read; [read] turns it into null. */
    private class NotASyncFileException : Exception()
}
