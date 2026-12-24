using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ripresa.Core;

// What was filmed before and still holds. Beside the pictures of a scene stands
// what they were made from (frames/<scene>.take.json): a scene is filmed again only
// when that has changed. What is done in the scenes before counts too, for it is
// what the scene begins with; how long they took does not.
//
// setting: everything outside the storyboard that is seen (the files, the
// product, the editor).
public sealed class Takes(string frames, CapturePlan plan, string setting)
{
    private sealed record Take(string MadeFrom, IReadOnlyList<CaptureEvent> Events);

    private static string FileOf(string frames, string scene) => Path.Combine(frames, scene + ".take.json");

    private string MadeFrom(string scene)
    {
        var all = new StringBuilder(setting).Append('\n');
        foreach (var step in plan.Steps.TakeWhile(s => s.Scene != scene))
            // Pointing changes nothing in the window.
            if (step.Kind == StepKind.Do && step.Gesture?.Action != "point") all.Append(step.Text.Trim()).Append('\n');
        foreach (var step in plan.Steps.Where(s => s.Scene == scene && (s.Kind is StepKind.Do or StepKind.Expect)))
            all.Append(JsonSerializer.Serialize(new { step.Kind, step.Text, step.Beats, step.SceneSeconds })).Append('\n');
        return Hash(all.ToString());
    }

    private Take? Read(string scene)
    {
        try
        {
            var take = JsonSerializer.Deserialize<Take>(File.ReadAllText(FileOf(frames, scene)));
            var filmed = plan.Steps.Any(s => s.Scene == scene && s.Gesture is not null);
            return take?.MadeFrom == MadeFrom(scene) && File.Exists(Path.Combine(frames, scene + ".png"))
                && File.Exists(Path.Combine(frames, scene + ".mp4")) == filmed ? take : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException) { return null; }
    }

    public bool Holds(string scene) => Read(scene) is not null;

    public void Forget(string scene) => File.Delete(FileOf(frames, scene));

    // The scene is filmed, and everything in it went well.
    public void Keep(string scene, IEnumerable<CaptureEvent> events)
    {
        var of = events.Where(e => e.Scene == scene).ToList();
        if (of.Count == plan.Steps.Count(s => s.Scene == scene) && of.All(e => e.Ok))
            File.WriteAllText(FileOf(frames, scene), JsonSerializer.Serialize(new Take(MadeFrom(scene), of)));
    }

    // The log of the whole film, from the scenes' own, with the times they have now.
    public string Log()
    {
        var events = new List<CaptureEvent>();
        foreach (var scene in plan.Steps.GroupBy(s => s.Scene))
        {
            // Only what was done and observed comes from the take: a caption may be another one by now.
            var seen = new Queue<CaptureEvent>((Read(scene.Key)?.Events ?? []).Where(e => e.Kind is "do" or "expect"));
            foreach (var step in scene)
            {
                var message = "recorded";
                if (step.Kind is StepKind.Do or StepKind.Expect)
                {
                    if (!seen.TryDequeue(out var was)) break;
                    message = was.Message;
                }
                events.Add(new(step.Index, step.Scene, step.SceneStartSeconds, step.Kind.ToString().ToLowerInvariant(),
                    step.Action, step.Text, true, message));
            }
        }
        return new CaptureRun(events, true).ToJsonLines() + "\n";
    }

    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    // What a folder holds: every file by its place and its content.
    public static string HashFolder(string folder, Func<string, bool>? skip = null)
    {
        var all = new StringBuilder();
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (skip?.Invoke(file) == true) continue;
            using var content = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            all.Append(Path.GetRelativePath(folder, file)).Append(' ').Append(Convert.ToHexString(SHA256.HashData(content))).Append('\n');
        }
        return Hash(all.ToString());
    }
}
