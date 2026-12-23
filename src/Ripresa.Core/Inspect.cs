using System.ComponentModel;
using System.Text.RegularExpressions;

namespace Ripresa.Core;

// Frame inspection: the storyboard check reads what the author wrote;
// this reads what the camera actually saw. OCR each recorded frame, and
// each recorded clip once a second, and stop on secrets or personal data in
// the picture itself, and check that numbers claimed in the storyboard are
// visible on screen. Something shown for less than a second in a clip can be
// missed.

public interface IOcrEngine
{
    // Returns the recognised text, or null with a reason in Error.
    string? Recognize(string imagePath, out string? error);
}

public sealed class TesseractOcr : IOcrEngine
{
    public string? Recognize(string imagePath, out string? error)
    {
        try
        {
            var run = Processes.Run("tesseract", [imagePath, "stdout", "--psm", "6"], TimeSpan.FromMinutes(1));
            error = run.TimedOut ? "tesseract timed out" : run.ExitCode != 0 ? run.Error.Trim() : null;
            return error is null ? run.Output : null;
        }
        catch (Win32Exception ex)
        {
            error = $"OCR unavailable ({ex.Message}). Install tesseract to inspect frames.";
            return null;
        }
    }
}

public interface IClipSampler
{
    // Writes pictures of the clip into the folder; returns why it could not, or null.
    string? Sample(string clipPath, string folder);
}

public sealed class FfmpegClipSampler : IClipSampler
{
    public string? Sample(string clipPath, string folder)
    {
        try
        {
            var run = Processes.Run("ffmpeg", ["-nostdin", "-loglevel", "error", "-i", clipPath,
                "-vf", "fps=1:round=up", Path.Combine(folder, "%05d.png")], TimeSpan.FromMinutes(5));
            return run.TimedOut ? $"ffmpeg timed out on {clipPath}"
                : run.ExitCode != 0 ? run.Error.Trim() : null;
        }
        catch (Win32Exception ex)
        {
            return $"cannot look into {Path.GetFileName(clipPath)} ({ex.Message}). Install ffmpeg to inspect clips.";
        }
    }
}

public sealed record FrameFinding(string Scene, string Kind, string Detail);

public static class FrameInspector
{
    private static readonly Regex NumberPattern = new(@"\d[\d,]*");

    public static (IReadOnlyList<FrameFinding> Findings, string? Error) Inspect(
        Storyboard board, string framesDir, IOcrEngine ocr, IClipSampler? sampler = null)
    {
        var findings = new List<FrameFinding>();
        foreach (var scene in board.Scenes)
        {
            // Everything the renderer could take for this scene.
            var media = Renderer.MediaOf(framesDir, scene.Name);
            if (media.Count == 0)
            {
                findings.Add(new(scene.Name, "missing-frame",
                    "no recorded frame to inspect"));
                continue;
            }
            var texts = new List<string>();
            foreach (var file in media)
            {
                var error = Read(file, ocr, sampler ?? new FfmpegClipSampler(), texts);
                if (error is not null) return (findings, error);
            }
            var text = string.Join("\n", texts);
            if (Check.SecretPattern.IsMatch(text))
                findings.Add(new(scene.Name, "secret-in-frame",
                    "the picture itself contains something that looks like a secret"));
            if (Check.PersonalPattern.IsMatch(text))
                findings.Add(new(scene.Name, "personal-in-frame",
                    "the picture itself contains personal data (mail address or home path)"));
            // A number in the claim should be visible in the scene that claims it.
            var claim = scene.Find("claim")?.FirstString;
            if (claim is not null)
                foreach (Match m in NumberPattern.Matches(claim))
                {
                    var digits = m.Value.Replace(",", "");
                    if (digits.Length >= 2 && !text.Replace(",", "").Contains(digits))
                        findings.Add(new(scene.Name, "claim-number-not-visible",
                            $"claim mentions {m.Value} but it is not visible in the frame"));
                }
        }
        return (findings, null);
    }

    private static string? Read(string file, IOcrEngine ocr, IClipSampler sampler, List<string> texts)
    {
        if (!Renderer.IsClip(file)) return ReadPicture(file, ocr, texts);
        var folder = Directory.CreateTempSubdirectory("ripresa-clip-").FullName;
        try
        {
            if (sampler.Sample(file, folder) is { } problem) return problem;
            var pictures = Directory.GetFiles(folder);
            if (pictures.Length == 0) return $"no picture could be taken from {file}";
            return pictures.Order().Select(p => ReadPicture(p, ocr, texts)).FirstOrDefault(e => e is not null);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static string? ReadPicture(string picture, IOcrEngine ocr, List<string> texts)
    {
        var text = ocr.Recognize(picture, out var error);
        if (text is null) return error ?? "OCR failed";
        texts.Add(text);
        return null;
    }
}
