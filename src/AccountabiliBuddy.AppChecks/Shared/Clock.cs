namespace AccountabiliBuddy.AppChecks.Shared;

/// <summary>A clock the App checks set by hand.</summary>
internal sealed class Clock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    /// <summary>The zone the local times are shown in (default: this PC's; the AR1c list fixtures set UTC so the phone checks need no zone).</summary>
    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Local;

    public override TimeZoneInfo LocalTimeZone => Zone;

    public override DateTimeOffset GetUtcNow() => Now;
}
