namespace AccountabiliBuddy.Core.Sync;

/// <summary>
/// Who plays on shared multipoint headphones (ADR 96), the same on the phone (android/shared HeadphoneHandover): the newest claim plays
/// and the others pause. Two claims <see cref="Tie"/> apart or less tie, and the lower device id (its lower-case text, compared
/// ordinally) wins. Only a fresh file counts: written within <see cref="Fresh"/>, the same 15 minutes after which the volume popover
/// shows a device as last seen, and not more than <see cref="Tie"/> ahead of this device's clock. Another device's claim is never later
/// than the file or action carrying it (<see cref="Clamp"/>), so a clock that runs ahead can't keep winning. Pure.
/// </summary>
public static class HeadphoneHandover
{
    /// <summary>Claims this close together tie.</summary>
    public static readonly TimeSpan Tie = TimeSpan.FromSeconds(5);

    /// <summary>A file older than this says nothing about who plays now.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(15);

    /// <summary><paramref name="claim"/> no later than <paramref name="carriedAt"/>, the time of the file or action that carries it.</summary>
    public static SyncHeadphone Clamp(SyncHeadphone claim, DateTimeOffset carriedAt) =>
        claim.ConnectedAt > carriedAt ? claim with { ConnectedAt = carriedAt } : claim;

    /// <summary>The claim in <paramref name="file"/>'s noise player, clamped to when the file was written; null without one.</summary>
    public static SyncHeadphone? ClaimOf(SyncFile file) =>
        file.Noise?.Headphone is SyncHeadphone claim ? Clamp(claim, file.Device.WrittenAt) : null;

    /// <summary>True when a file written at <paramref name="writtenAt"/> still says who plays: within <see cref="Fresh"/> and no more than <see cref="Tie"/> in the future.</summary>
    public static bool IsFresh(DateTimeOffset writtenAt, DateTimeOffset now) =>
        writtenAt <= now + Tie && now - writtenAt <= Fresh;

    /// <summary>True when <paramref name="first"/>'s claim at <paramref name="firstAt"/> beats <paramref name="second"/>'s at <paramref name="secondAt"/>.</summary>
    public static bool Wins(Guid first, DateTimeOffset firstAt, Guid second, DateTimeOffset secondAt)
    {
        TimeSpan gap = firstAt - secondAt;
        if (gap.Duration() <= Tie)
        {
            return string.CompareOrdinal(first.ToString("D").ToLowerInvariant(), second.ToString("D").ToLowerInvariant()) < 0;
        }

        return gap >= TimeSpan.Zero;
    }

    /// <summary>The other devices whose fresh files say they play on the headphones of <paramref name="claim"/>.</summary>
    public static IReadOnlyList<SyncFile> PlayingOnSame(Guid selfId, SyncHeadphone claim, IEnumerable<SyncFile> others, DateTimeOffset now) =>
        others
            .Where(file => file.Device.DeviceId != selfId
                && file.Noise is { Playing: true, Headphone: SyncHeadphone theirs }
                && string.Equals(theirs.Id, claim.Id, StringComparison.Ordinal)
                && IsFresh(file.Device.WrittenAt, now))
            .ToList();

    /// <summary>True when another device plays on the same headphones with a claim that beats <paramref name="claim"/>: auto-play skips, and a playing device pauses.</summary>
    public static bool Beaten(Guid selfId, SyncHeadphone claim, IEnumerable<SyncFile> others, DateTimeOffset now) =>
        PlayingOnSame(selfId, claim, others, now)
            .Any(file => Wins(file.Device.DeviceId, ClaimOf(file)!.ConnectedAt, selfId, claim.ConnectedAt));

    /// <summary>The devices playing on the same headphones whose claims lose to <paramref name="claim"/>: each is sent a takeover pause.</summary>
    public static IReadOnlyList<Guid> Losers(Guid selfId, SyncHeadphone claim, IEnumerable<SyncFile> others, DateTimeOffset now) =>
        PlayingOnSame(selfId, claim, others, now)
            .Where(file => Wins(selfId, claim.ConnectedAt, file.Device.DeviceId, ClaimOf(file)!.ConnectedAt))
            .Select(file => file.Device.DeviceId)
            .ToList();
}
