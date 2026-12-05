namespace AccountabiliBuddy.Core.Ports;

/// <summary>
/// Says a short phrase out loud through the default sound output, with a voice installed on this device only (never one that needs
/// the network). Used to say the headphones' name before auto-play ("Noise on Pixel Buds"). The text is never sent anywhere.
/// </summary>
public interface ISpeechAnnouncer
{
    /// <summary>Whether an installed voice is there to speak with. False when there is none or it can't be read; never throws.</summary>
    Task<bool> HasOfflineVoiceAsync();

    /// <summary>
    /// Says <paramref name="text"/> and completes once it is said. False when nothing was said in full: no installed voice, a failure,
    /// or <paramref name="token"/> stopped it (which stops the sound at once). Never throws for those.
    /// </summary>
    Task<bool> SayAsync(string text, CancellationToken token);
}
