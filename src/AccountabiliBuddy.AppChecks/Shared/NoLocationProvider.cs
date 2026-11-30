namespace AccountabiliBuddy.AppChecks.Shared;

/// <summary>R1a: Windows location is never read (After sunset finds no place).</summary>
internal sealed class NoLocationProvider : AccountabiliBuddy.Core.Ports.ILocationProvider
{
    public AccountabiliBuddy.Core.Domain.LocationAccess Access => AccountabiliBuddy.Core.Domain.LocationAccess.Denied;

    public Task<AccountabiliBuddy.Core.Domain.GeoPoint?> GetApproximateAsync(CancellationToken cancellationToken) =>
        Task.FromResult<AccountabiliBuddy.Core.Domain.GeoPoint?>(null);
}
