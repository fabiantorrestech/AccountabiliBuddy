using System.Text.Json.Serialization;

namespace AccountabiliBuddy.Core.Sync;

/// <summary>
/// The Bluetooth headphones a device's noise player is on (ADR 96, amends ADR 92), as its file's <c>noise.headphone</c> says:
/// <c>{ "id", "connectedAt" }</c>, the same on the phone (android/shared SyncHeadphone). Two devices with the same <see cref="Id"/>
/// share multipoint headphones: the newest <see cref="ConnectedAt"/> plays (<see cref="HeadphoneHandover"/>). Absent without Bluetooth
/// headphones, when the address can't be read, or from an older app. Read leniently (<see cref="SyncHeadphoneConverter"/>): one that
/// can't be read is null, never failing the noise player or the file.
/// </summary>
/// <param name="Id">
/// The headphones' Bluetooth address hashed with the group's key (<see cref="SyncHeadphoneId"/>): 32 lower-case hex characters; never
/// the name or the address.
/// </param>
/// <param name="ConnectedAt">When this device last took the headphones (they connected, or a play started on them), by its trusted clock.</param>
[JsonConverter(typeof(SyncHeadphoneConverter))]
public sealed record SyncHeadphone(string Id, DateTimeOffset ConnectedAt);
