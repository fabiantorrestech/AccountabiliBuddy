using System.Text.Json.Serialization;
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.App.Services.Remote;

/// <summary>
/// ADR 96: the text of a takeover pause, an ADR 92 noise pause carrying the sender's claim on multipoint headphones:
/// <c>{ "op": "pause", "headphone": { "id", "connectedAt" } }</c>, as the phone writes it.
/// </summary>
/// <param name="Op">Always <see cref="SyncNoiseRequest.OpPause"/>.</param>
/// <param name="Headphone">The sender's claim.</param>
public sealed record TakeoverRequest(
    [property: JsonPropertyName("op")] string Op,
    [property: JsonPropertyName(TakeoverRequest.HeadphoneKey)] SyncHeadphone Headphone)
{
    /// <summary>The request's key for the claim; its presence in a pause makes it a takeover.</summary>
    public const string HeadphoneKey = "headphone";
}
