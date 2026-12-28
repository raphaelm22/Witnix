using Witnix.Audio;

namespace Witnix.Host;

/// What the log says of the microphones Teams holds, at each change: when it takes and lets go of
/// one, whether it is muted or at volume zero in the system, and which is the default for calls.
/// With what MicrophoneSound says of Witnix's own, it tells who lost the microphone first when a
/// call goes mute. It only reads, and what fails here fails nothing else: the recording and the
/// meeting check go on without the line.
/// Lock: gate, as the meeting check and the recording's tick both look; no other is taken under it.
sealed class HeldMicrophonesLog(Func<string, string> describe, Func<string?> defaultForCalls, Func<DateTime> utcNow)
{
    /// How often devices that are still the same are looked at again.
    static readonly TimeSpan Again = TimeSpan.FromSeconds(2);

    readonly Lock gate = new();
    string[]? held;
    string? said;
    DateTime looked;

    /// `now`: the ids of the microphones the app is capturing from; null when it could not be read.
    public void Note(IReadOnlyList<string>? now)
    {
        if (now is null) return;
        lock (gate)
        {
            var ids = now.Order(StringComparer.Ordinal).ToArray();
            var at = utcNow();
            if (held is not null && ids.AsSpan().SequenceEqual(held) && at - looked < Again) return;
            if (held is null && ids.Length == 0) return; // nothing to tell yet
            (held, looked) = (ids, at);
            string text;
            try
            {
                var standard = defaultForCalls();
                text = $"{(ids.Length == 0 ? "none" : string.Join(", ", ids.Select(describe)))}; default for calls: {(standard is null ? "none" : describe(standard))}";
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                text = $"{ids.Length}, and their names could not be read ({e.GetType().Name}: {e.Message})";
            }
            if (text == said) return;
            said = text;
            HostLog.Write("microphones Teams is using: " + text);
        }
    }
}

/// Whether sound comes from the microphone Witnix opened, said when that changes.
sealed class MicrophoneSound
{
    static readonly TimeSpan NothingAfter = TimeSpan.FromSeconds(2), ZerosAfter = TimeSpan.FromSeconds(5);
    /// Some microphones send zeros between two sentences: after a sound, only a long run of them says something.
    static readonly TimeSpan QuietAfter = TimeSpan.FromMinutes(1);

    enum Heard { Waiting, Sound, Zeros, Nothing }

    Heard last;

    public void Opened() => last = Heard.Waiting;

    public string? Look(Delivered d)
    {
        var heard = d.SinceAudio > NothingAfter ? Heard.Nothing
            : d.SinceSound > (d.Peak == 0 ? ZerosAfter : QuietAfter) ? Heard.Zeros
            : d.Peak > 0 && d.SinceSound < NothingAfter ? Heard.Sound
            : last;
        if (heard == last) return null;
        last = heard;
        return heard switch
        {
            Heard.Sound => FormattableString.Invariant($"sound is coming ({d.Open.TotalSeconds:0.0} s after opening, first audio after {d.First?.TotalSeconds:0.00} s)"),
            Heard.Zeros => FormattableString.Invariant($"only zeros are coming, for {d.SinceSound.TotalSeconds:0} s"),
            _ => FormattableString.Invariant($"no audio is coming, for {d.SinceAudio.TotalSeconds:0.0} s"),
        };
    }

    /// The whole of it, as the microphone closes.
    public static string Summary(Delivered d) => FormattableString.Invariant($"open for {d.Open.TotalSeconds:0.0} s, ")
        + (d.First is not { } first ? "no audio came"
            : FormattableString.Invariant($"first audio after {first.TotalSeconds:0.00} s, ")
              + (d.Peak == 0 ? "only zeros" : FormattableString.Invariant($"loudest {20 * Math.Log10(d.Peak):0} dB")));
}
