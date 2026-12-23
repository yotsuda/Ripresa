namespace Ripresa.Core;

// Audio: narration is declared per scene (`voice "..."`), music once at
// the top (`music "file" license "..."`). The renderer has each narration
// line spoken (Voice.cs), starts it with the gesture it is written before, ducks the music under the voice, and normalises loudness.
// Silent formats get no audio track at all. If no TTS engine exists the
// narration is reported missing, never replaced with silence pretending
// to be speech.

// EndOfScene: a line has to be said by then.
public sealed record VoiceLine(string Scene, double StartSeconds, string Text, double EndOfScene = double.MaxValue);

public sealed record AudioPlan(IReadOnlyList<VoiceLine> Lines, string? MusicFile)
{
    public bool HasAudio => Lines.Count > 0 || MusicFile is not null;
}

public static class AudioPlanner
{
    public static AudioPlan Plan(Storyboard board, string? format)
    {
        const double lead = 0.3;             // a breath after the cut
        var lines = new List<VoiceLine>();
        var start = 0.0;
        foreach (var scene in board.Scenes.Where(s => format is null || s.InFormat(format)))
        {
            var seconds = scene.DurationSeconds ?? 0;
            var beats = GestureTiming.Schedule(
                scene.FindAll("do").Select(Gesture.Of).OfType<Gesture>().ToList(), seconds);
            var done = 0;                    // gestures written before this line
            foreach (var clause in scene.Clauses)
            {
                if (clause.Keyword == "do" && Gesture.Of(clause) is not null) done++;
                if (clause.Keyword != "voice" || clause.FirstString is not { } text) continue;
                var at = done == 0 ? lead : done < beats.Count ? beats[done][0] : beats[^1][^1] + lead;
                lines.Add(new VoiceLine(scene.Name, start + at, text, start + seconds));
            }
            start += seconds;
        }
        var music = board.Assets.FirstOrDefault(a => a.Keyword == "music")?.FirstString;
        return new AudioPlan(lines, music);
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

    // ffmpeg filter graph: voice clips delayed to their scene starts and
    // mixed; music looped, ducked under the voice by sidechain
    // compression, mixed in; loudness normalised to -16 LUFS (web video).
    // Input indices: 0..voiceCount-1 are voice clips, voiceCount is music
    // when present. Output label is [aout].
    public static string FilterGraph(AudioPlan plan, double totalSeconds, int inputOffset = 0)
    {
        var parts = new List<string>();
        for (var i = 0; i < plan.Lines.Count; i++)
        {
            var delayMs = (int)(plan.Lines[i].StartSeconds * 1000);
            parts.Add($"[{inputOffset + i}:a]adelay={delayMs}|{delayMs}[v{i}]");
        }
        string voiceLabel;
        if (plan.Lines.Count > 1)
        {
            parts.Add(string.Join("", Enumerable.Range(0, plan.Lines.Count)
                .Select(i => $"[v{i}]")) +
                $"amix=inputs={plan.Lines.Count}:normalize=0[voice]");
            voiceLabel = "[voice]";
        }
        else voiceLabel = plan.Lines.Count == 1 ? "[v0]" : "";

        if (plan.MusicFile is not null)
        {
            var musicIndex = inputOffset + plan.Lines.Count;
            parts.Add($"[{musicIndex}:a]aloop=loop=-1:size=2e9," +
                      $"atrim=0:{totalSeconds:0.#},volume=0.5[music]");
            if (plan.Lines.Count > 0)
            {
                parts.Add($"{voiceLabel}asplit=2[voice1][voice2]");
                parts.Add("[music][voice2]sidechaincompress=" +
                          "threshold=0.02:ratio=8:attack=50:release=400[ducked]");
                parts.Add("[voice1][ducked]amix=inputs=2:normalize=0[mixed]");
            }
            else parts.Add("[music]anull[mixed]");
        }
        else parts.Add($"{voiceLabel}anull[mixed]");

        parts.Add("[mixed]loudnorm=I=-16:TP=-1.5:LRA=11[aout]");
        return string.Join(";", parts);
    }
}
