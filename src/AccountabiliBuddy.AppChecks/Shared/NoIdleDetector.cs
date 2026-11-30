namespace AccountabiliBuddy.AppChecks.Shared;

/// <summary>R2a: the step-away service's ports, never reading the real machine.</summary>
internal sealed class NoIdleDetector : AccountabiliBuddy.Core.Ports.IUserIdleDetector
{
    public TimeSpan GetIdleTime() => TimeSpan.Zero;
}
