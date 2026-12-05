# 96. Multipoint headphones: the latest connect plays

Date: 2026-12-05

## Status

Proposed (written in auto mode overnight 2026-12-05 for AB fixes #41; owner choice "latest connect wins"; waiting for the owner's review and a real multipoint headset test).

Amends [92. Control any own device's noise player through the sync files](0092-control-any-own-devices-noise-player-through-the-sync-files.md).

## Context

The owner's Bluetooth headphones connect to the PC and the phone at once (multipoint). With "Play when headphones connect" on both, both noise players start, and the headphones mix two sounds. The owner decided the latest connect wins. ADR 92 already lets any device pause another through the sync files, but nothing tells two devices that they share the same headphones, and a plain pause sent by both at the same moment would leave nothing playing.

## Decision

Each device's `noise` object may carry `headphone`: `id`, the headphones' Bluetooth address hashed with the group's key (HMAC-SHA256 keyed by HMAC-SHA256(sync AES key, "ab.headphone.v1"), over the address as "AA:BB:CC:DD:EE:FF", first 16 bytes as lower-case hex), never the name or the address; and `connectedAt`, when this device last took them, by its trusted clock (ADR 70). A device takes them when they connect and when the user starts a play (its buttons, a shortcut, media keys, the headphones' button, a remote play, auto-play), so an explicit play on the other device takes them back. Coming back by itself after a call or another app's sound doesn't take them. Outputs already there at the device's first complete look (app start, or the PC joining a sync group) count as taken long ago (the Unix epoch); headphones back within 60 s of a disconnect keep their time. On the phone the claim is the newest connected Bluetooth output; on the PC it is the Bluetooth headphones that are Windows' default output, and the PC watches only while it is in a sync group.

Among devices whose fresh files (written in the last 15 minutes and at most 5 seconds ahead) show the same id, the newest claim plays, each claim clamped to the time of the file or action that carries it; claims 5 seconds apart or less go to the lower device id (lower-case text, compared ordinally). Auto-play on connect skips when another device plays on the same headphones with a winning claim. A playing device that sees a winning claim pauses itself. A device that plays and sees an older claim playing sends it ADR 92's pause carrying its own claim, once per claim, never replacing the user's own waiting play or pause; the target pauses only if that claim still beats its own (otherwise it answers refused, "<device> took the headphones later, so it kept playing"), and does nothing when it is on other headphones, none, or can't read the claim. These takeovers don't show in the user's remote rows, and a waiting takeover is dropped after 2 minutes, since the target ignores it by then (the user's own commands keep 10). No new cadence: the existing fast sync while noise plays or a noise command waits carries the takeover.

Without the address (phone below Android 9, no "Nearby devices" permission, or Windows not giving it), a device writes no `headphone` and behaves as before. The address is held in memory only: never logged, stored or synced. Nothing new leaves the devices: the id travels only inside sealed sync files, and no connection is added. The claim writer and the takeover check ship together, so an app without them is never sent a takeover.

## Consequences

Powering on multipoint headphones starts the noise on one device only, once the devices have seen each other's files: for a few seconds (relay) to about 30 seconds (Drive) both may play before the losing one pauses. Which device wins a near-simultaneous connect is decided by device id, not by the owner. Older apps write no claim and keep both playing. A new sync key (ADR 54) changes every id, so devices on different keys during a rekey don't recognise their shared headphones until all have switched. The phone watches Bluetooth outputs whenever its noise player has sounds, the PC whenever it is in a sync group, not only when auto-play is on. A blip longer than 60 s counts as a new connect.
