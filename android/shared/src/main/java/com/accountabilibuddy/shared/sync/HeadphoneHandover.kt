package com.accountabilibuddy.shared.sync

import java.time.Duration
import java.time.Instant
import java.util.UUID

/**
 * Who plays on shared multipoint headphones (ADR 96), as on the PC (Core's HeadphoneHandover): the newest claim plays and the others
 * pause. Two claims 5 seconds apart or less tie, and the lower device id (its lower-case text, compared ordinally) wins. Only a
 * fresh file counts: written within [FRESH], the same 15 minutes after which the volume popover shows a device as last seen. Pure.
 */
object HeadphoneHandover {
    /** Claims this close together tie. */
    val TIE: Duration = Duration.ofSeconds(5)

    /** A file older than this says nothing about who plays now. */
    val FRESH: Duration = Duration.ofMinutes(15)

    /** True when [first]'s claim at [firstAt] beats [second]'s at [secondAt]. */
    fun wins(first: UUID, firstAt: Instant, second: UUID, secondAt: Instant): Boolean {
        val gap = Duration.between(secondAt, firstAt)
        return if (gap.abs() <= TIE) {
            first.toString().lowercase() < second.toString().lowercase()
        } else {
            !gap.isNegative
        }
    }

    /** The other devices whose fresh files say they play on the headphones of [claim]. */
    fun playingOnSame(selfId: UUID, claim: SyncHeadphone, others: List<SyncFile>, now: Instant): List<SyncFile> =
        others.filter { file ->
            file.device.deviceId != selfId &&
                file.noise?.playing == true &&
                file.noise.headphone?.id == claim.id &&
                Duration.between(file.device.writtenAt, now) <= FRESH
        }

    /** True when another device plays on the same headphones with a claim that beats [claim]: auto-play skips, and a playing device pauses. */
    fun beaten(selfId: UUID, claim: SyncHeadphone, others: List<SyncFile>, now: Instant): Boolean =
        playingOnSame(selfId, claim, others, now).any { file ->
            wins(file.device.deviceId, file.noise!!.headphone!!.connectedAt, selfId, claim.connectedAt)
        }

    /** The devices playing on the same headphones whose claims lose to [claim]: each is sent a takeover pause. */
    fun losers(selfId: UUID, claim: SyncHeadphone, others: List<SyncFile>, now: Instant): List<UUID> =
        playingOnSame(selfId, claim, others, now)
            .filter { file -> wins(selfId, claim.connectedAt, file.device.deviceId, file.noise!!.headphone!!.connectedAt) }
            .map { it.device.deviceId }
}
