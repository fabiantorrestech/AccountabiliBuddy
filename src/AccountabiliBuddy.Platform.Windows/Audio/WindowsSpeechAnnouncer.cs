using System.Globalization;
using AccountabiliBuddy.Core.Ports;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;

namespace AccountabiliBuddy.Platform.Windows.Audio;

/// <summary>
/// Says a phrase with Windows' own speech synthesis (Windows.Media.SpeechSynthesis), using only the voices installed on this PC
/// (they synthesise locally; nothing goes over the network). English first, since the phrase is English; else Windows' default
/// voice; with none, nothing is said. The sound plays through Windows' default output as media, on its own player, which is
/// thrown away once it is said.
/// </summary>
public sealed class WindowsSpeechAnnouncer : ISpeechAnnouncer
{
    public async Task<bool> HasOfflineVoiceAsync() => await Task.Run(PickVoice).ConfigureAwait(false) is not null;

    public async Task<bool> SayAsync(string text, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(text) || token.IsCancellationRequested)
        {
            return false;
        }

        VoiceInformation? voice = await Task.Run(PickVoice).ConfigureAwait(false);
        if (voice is null)
        {
            return false;
        }

        try
        {
            using var synthesizer = new SpeechSynthesizer { Voice = voice };
            using SpeechSynthesisStream stream = await synthesizer.SynthesizeTextToStreamAsync(text).AsTask(token).ConfigureAwait(false);
            return await PlayAsync(stream, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    private static async Task<bool> PlayAsync(SpeechSynthesisStream stream, CancellationToken token)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var player = new MediaPlayer { AutoPlay = false, AudioCategory = MediaPlayerAudioCategory.Media };
        // Stays out of the media keys and Windows' media pop-up.
        player.CommandManager.IsEnabled = false;
        player.MediaEnded += (_, _) => done.TrySetResult(true);
        player.MediaFailed += (_, _) => done.TrySetResult(false);
        using MediaSource source = MediaSource.CreateFromStream(stream, stream.ContentType);
        player.Source = source;
        using (token.Register(() =>
        {
            // The headphones went or it took too long: the sound stops at once.
            player.Pause();
            done.TrySetResult(false);
        }))
        {
            if (!done.Task.IsCompleted)
            {
                player.Play();
            }

            bool said = await done.Task.ConfigureAwait(false);
            player.Source = null;
            return said;
        }
    }

    // An installed voice: Windows' default when it is English, else an English one (this PC's region first), else the default; none
    // when there are no voices or they can't be read.
    private static VoiceInformation? PickVoice()
    {
        try
        {
            IReadOnlyList<VoiceInformation> voices = SpeechSynthesizer.AllVoices;
            if (voices.Count == 0)
            {
                return null;
            }

            VoiceInformation? fallback = SpeechSynthesizer.DefaultVoice;
            if (fallback is not null && IsEnglish(fallback))
            {
                return fallback;
            }

            string region = RegionInfo.CurrentRegion.TwoLetterISORegionName;
            List<VoiceInformation> english = voices.Where(IsEnglish).ToList();
            return english.FirstOrDefault(voice => voice.Language.EndsWith("-" + region, StringComparison.OrdinalIgnoreCase))
                ?? english.FirstOrDefault()
                ?? fallback
                ?? voices[0];
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static bool IsEnglish(VoiceInformation voice) =>
        voice.Language.Equals("en", StringComparison.OrdinalIgnoreCase) || voice.Language.StartsWith("en-", StringComparison.OrdinalIgnoreCase);
}
