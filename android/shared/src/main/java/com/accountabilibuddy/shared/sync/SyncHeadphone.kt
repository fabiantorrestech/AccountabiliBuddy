package com.accountabilibuddy.shared.sync

import java.time.Instant

/**
 * The Bluetooth headphones a device's noise player is on (ADR 96, amends ADR 92), as its file's `noise.headphone` says, as on the PC
 * (Core's SyncHeadphone). Two devices with the same [id] share multipoint headphones: the newest [connectedAt] plays ([HeadphoneHandover]).
 * Absent with no Bluetooth headphones, when the address can't be read, or from an older app.
 *
 * @property id The headphones' Bluetooth address hashed with the group's key ([SyncHeadphoneId]): 32 lower-case hex characters; never
 * the name or the address.
 * @property connectedAt When this device last took the headphones (they connected, or it was asked to play on them), by its trusted clock.
 */
data class SyncHeadphone(val id: String, val connectedAt: Instant)
