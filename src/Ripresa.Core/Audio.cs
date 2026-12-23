using System.Diagnostics;

namespace Ripresa.Core;

// Audio: narration is declared per scene (`voice "..."`), music once at
// the top (`music "file" license "..."`). The renderer synthesises each
// narration line with the OS text-to-speech, places it at its scene's
// start, ducks the music under the voice, and normalises loudness.
// Silent formats get no audio track at all. If no TTS engine exists the
// narration is reported missing, never replaced with silence pretending
// to be speech.

public sealed record VoiceLine(string Scene, double StartSeconds, string Text);

public sealed record AudioPlan(IReadOnlyList<VoiceLine> Lines, string? MusicFile)
{
    public bool HasAudio => Lines.Count > 0 || MusicFile is not null;
}

public interface ITtsEngine
{
    bool TrySynthesize(string text, string wavPath, out string? error);
}

public sealed class OsTts : ITtsEngine
{
    public bool TrySynthesize(string text, string wavPath, out string? error)
    {
        // macOS: say; Linux: espeak-ng / espeak; Windows: PowerShell SAPI.
        var attempts = new (string File, string Args)[]
        {
            ("say", $"-o \"{wavPath}\" --data-format=LEI16@22050 \"{Escape(text)}\""),
            ("espeak-ng", $"-w \"{wavPath}\" \"{Escape(text)}\""),
            ("espeak", $"-w \"{wavPath}\" \"{Escape(text)}\""),
        };
        foreach (var (file, args) in attempts)
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo(file, args)
                    { UseShellExecute = false, RedirectStandardError = true });
                if (p is null) continue;
                p.WaitForExit(60000);
                if (p.ExitCode == 0 && File.Exists(wavPath)) { error = null; return true; }
            }
            catch { /* try the next engine */ }
        }
        error = "no TTS engine found (tried say, espeak-ng, espeak)";
        return false;
    }

    private static string Escape(string s) => s.Replace("\"", "'");
}

public static class AudioPlanner
{
    public static AudioPlan Plan(Storyboard board, string? format)
    {
        var lines = new List<VoiceLine>();
        var start = 0.0;
        foreach (var scene in board.Scenes.Where(s => format is null || s.InFormat(format)))
        {
            foreach (var voice in scene.FindAll("voice"))
                if (voice.FirstString is { } text)
                    lines.Add(new VoiceLine(scene.Name, start, text));
            start += scene.DurationSeconds ?? 0;
        }
        var music = board.Assets.FirstOrDefault(a => a.Keyword == "music")?.FirstString;
        return new AudioPlan(lines, music);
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
