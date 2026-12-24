using System.Globalization;

namespace Ripresa.Core;

// Audio: narration is declared per scene (`voice "..."`), music once at
// the top (`music "file" license "..."`, Music.cs). The renderer has each narration
// line spoken (Voice.cs), starts it with the gesture it is written before, ducks the music under the voice, and normalises loudness.
// Silent formats get no audio track at all. If no TTS engine exists the
// narration is reported missing, never replaced with silence pretending
// to be speech.

// EndOfScene: a line has to be said by then.
public sealed record VoiceLine(string Scene, double StartSeconds, string Text, double EndOfScene = double.MaxValue);

public sealed record AudioPlan(IReadOnlyList<VoiceLine> Lines, Music? Music)
{
    public IReadOnlyList<Sound> Sounds { get; init; } = [];
    public bool HasAudio => Lines.Count > 0 || Music is not null || Sounds.Count > 0;
}

// `play "file" [from 8s] [for 12s] [after 0.4s] [volume -3dB]`: what the product
// is heard to play. It begins with the gesture it is written before (or so long
// after it, when the product takes a moment), and lasts to the end of its scene.
public sealed record Sound(Music Source, double StartSeconds, double Seconds, double From = 0)
{
    public static Sound? Of(Clause clause, double at, double endOfScene)
    {
        if (Music.Of(clause) is not { } source) return null;
        var words = System.Text.RegularExpressions.Regex.Replace(clause.RestText, "\"(?:[^\"\\\\]|\\\\.)*\"", "");
        double? Said(string word) => System.Text.RegularExpressions.Regex.Match(words, $@"\b{word}\s+(\d+(?:\.\d+)?)\s*s\b") is { Success: true } m
            ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
        var start = at + (Said("after") ?? 0);
        return new Sound(source, start, Math.Max(0.1, Said("for") ?? endOfScene - start), Said("from") ?? 0);
    }
}

public static class AudioPlanner
{
    public static AudioPlan Plan(Storyboard board, string? format, string? framesDirectory = null)
    {
        const double lead = 0.3;             // a breath after the cut
        var (lines, sounds) = (new List<VoiceLine>(), new List<Sound>());
        var start = 0.0;
        foreach (var scene in board.Scenes.Where(s => format is null || s.InFormat(format)))
        {
            var seconds = scene.DurationSeconds ?? 0;
            var beats = GestureTiming.Schedule(
                scene.FindAll("do").Select(Gesture.Of).OfType<Gesture>().ToList(), seconds);
            var (real, _) = GestureTiming.Of(scene, framesDirectory);
            var done = 0;                    // gestures written before this line
            foreach (var clause in scene.Clauses)
            {
                if (clause.Keyword == "do" && Gesture.Of(clause) is not null) done++;
                if (clause.Keyword == "play" && Sound.Of(clause, start
                    + (done == 0 ? 0 : done < real.Count ? real[done][0] : real[^1][^1]), start + seconds) is { } sound) sounds.Add(sound);
                if (clause.Keyword != "voice" || clause.FirstString is not { } text) continue;
                var at = done == 0 ? lead : done < beats.Count ? beats[done][0] : beats[^1][^1] + lead;
                lines.Add(new VoiceLine(scene.Name, start + at, text, start + seconds));
            }
            start += seconds;
        }
        return new AudioPlan(lines, Music.Of(board.Assets.FirstOrDefault(a => a.Keyword == "music"))) { Sounds = sounds };
    }

    // The lines one after the other, by how long each takes to say; and what does
    // not fit its scene, for that is heard over the next one.
    public static (IReadOnlyList<VoiceLine> Lines, IReadOnlyList<string> Problems) Settle(
        IReadOnlyList<VoiceLine> lines, IReadOnlyList<double> seconds)
    {
        const double pause = 0.15;
        var (settled, problems, free) = (new List<VoiceLine>(), new List<string>(), 0.0);
        foreach (var (line, length) in lines.Zip(seconds))
        {
            var at = Math.Max(line.StartSeconds, free);
            free = at + length + pause;
            settled.Add(line with { StartSeconds = at });
            if (at + length > line.EndOfScene)
                problems.Add(FormattableString.Invariant(
                    $"scene '{line.Scene}' ends {at + length - line.EndOfScene:0.0}s before \"{line.Text}\" is said. Lengthen the scene, say less, or say it earlier."));
        }
        return (settled, problems);
    }

    // ffmpeg filter graph: the voice clips stand where their scenes have them
    // and are brought to -16 LUFS; the music is a good deal softer, gives way
    // a little more while somebody speaks, and fades out with the film. What a
    // scene plays is as loud as the voice, gives way to it, and has the music
    // silent while it lasts.
    // Input indices: 0..voiceCount-1 are voice clips, then the music when there
    // is one, then what the scenes play. Output label is [aout].
    public static string FilterGraph(AudioPlan plan, double totalSeconds, int inputOffset = 0)
    {
        const string alike = "aresample=48000,aformat=channel_layouts=stereo";
        const double fade = 2.5;
        var total = totalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        var parts = new List<string>();
        void Part(FormattableString part) => parts.Add(FormattableString.Invariant(part));
        for (var i = 0; i < plan.Lines.Count; i++)
        {
            var delayMs = (int)(plan.Lines[i].StartSeconds * 1000);
            Part($"[{inputOffset + i}:a]adelay={delayMs}|{delayMs}[v{i}]");
        }
        var spoken = plan.Lines.Count > 0;
        var others = new List<string>();         // what is heard beside the voice
        if (plan.Music is not null) others.Add("music");
        if (plan.Sounds.Count > 0) others.Add("played");
        if (spoken)
        {
            Part($"{string.Concat(Enumerable.Range(0, plan.Lines.Count).Select(i => $"[v{i}]"))}{(plan.Lines.Count > 1 ? $"amix=inputs={plan.Lines.Count}:normalize=0," : "")}loudnorm=I={Music.Full}:TP=-1.5:LRA=11{(others.Count == 0 ? "[aout]" : $",{alike}[voice]")}");
            if (others.Count == 0) return string.Join(";", parts);
            // The voice is silent and not over when its last line is said: the music goes on.
            Part($"[voice]apad,atrim=0:{total},asplit={others.Count + 1}[said]{string.Concat(others.Select(o => $"[{o}_heard]"))}");
        }

        if (plan.Music is { } music)
        {
            var plays = music.Plays(totalSeconds);
            var gone = string.Join("*", plan.Sounds.Select(s => FormattableString.Invariant(
                $"clip(max(({s.StartSeconds:0.###}-t)/0.6,(t-{s.StartSeconds + s.Seconds:0.###})/1.2),0,1)")));
            Part($"[{inputOffset + plan.Lines.Count}:a]{alike},{(plays > 1 ? $"aloop=loop={plays - 1}:size=2e9," : "")}volume={music.Gain(spoken):0.##}dB,{(gone.Length > 0 ? $"volume='{gone}':eval=frame," : "")}atrim=0:{total},afade=t=out:st={Math.Max(0, totalSeconds - fade):0.###}:d={fade}[music]");
        }
        var first = inputOffset + plan.Lines.Count + (plan.Music is null ? 0 : 1);
        for (var i = 0; i < plan.Sounds.Count; i++)
        {
            var s = plan.Sounds[i];
            var (delay, away) = ((int)(s.StartSeconds * 1000), Math.Min(0.8, s.Seconds / 4));
            Part($"[{first + i}:a]{alike},atrim={s.From:0.###}:{s.From + s.Seconds:0.###},asetpts=PTS-STARTPTS,volume={s.Source.Gain(false):0.##}dB,afade=t=out:st={s.Seconds - away:0.###}:d={away:0.###},adelay={delay}|{delay}[p{i}]");
        }
        if (plan.Sounds.Count > 0)
            Part($"{string.Concat(plan.Sounds.Select((_, i) => $"[p{i}]"))}{(plan.Sounds.Count > 1 ? $"amix=inputs={plan.Sounds.Count}:normalize=0," : "")}apad,atrim=0:{total}[played]");

        var mixed = others;
        if (spoken)
        {
            foreach (var other in others)
                Part($"[{other}][{other}_heard]sidechaincompress={(other == "music" ? "threshold=0.05:ratio=2.5:attack=80:release=900" : "threshold=0.02:ratio=6:attack=60:release=700")}[{other}_under]");
            mixed = [.. others.Select(o => o + "_under").Prepend("said")];
        }
        Part($"{string.Concat(mixed.Select(m => $"[{m}]"))}{(mixed.Count > 1 ? $"amix=inputs={mixed.Count}:normalize=0," : "")}alimiter=limit=0.84:level=0[aout]");
        return string.Join(";", parts);
    }
}
