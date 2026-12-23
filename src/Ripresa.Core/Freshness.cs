using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ripresa.Core;

// Freshness: is the published video still true? Re-shoot the storyboard
// against the current product and compare the event log with the baseline
// taken when the video was made. A scene is stale when a step that used to
// pass now fails, when the evidence message changed (the screen now says
// something else), or when the scene vanished from the storyboard.
// The result names the scenes to re-shoot; everything else stands.

public sealed record StaleScene(string Scene, IReadOnlyList<string> Reasons);

public sealed record FreshnessReport(
    bool Fresh, IReadOnlyList<StaleScene> Stale, bool StoryboardChanged)
{
    public string ToText() => (Fresh
        ? "fresh: every scene still shoots as recorded."
        : string.Join("\n", Stale.Select(s =>
            $"stale: {s.Scene}\n" + string.Join("\n", s.Reasons.Select(r => $"  - {r}")))))
          + (StoryboardChanged ? "\nnote: the storyboard itself changed since the baseline." : "");
}

public static class Freshness
{
    public static string StoryboardHash(string storyboardText) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(storyboardText)))
            .ToLowerInvariant();

    public static IReadOnlyList<CaptureEvent> ReadEvents(string jsonLines)
    {
        var events = new List<CaptureEvent>();
        foreach (var line in jsonLines.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            string Get(string name) => r.TryGetProperty(name, out var v) ? v.GetString() ?? "" : "";
            events.Add(new CaptureEvent(
                r.TryGetProperty("index", out var idx) ? idx.GetInt32() : events.Count,
                Get("scene"),
                r.TryGetProperty("atSeconds", out var at) ? at.GetDouble() : 0,
                Get("kind"), Get("action"), Get("text"),
                r.TryGetProperty("ok", out var ok) && ok.GetBoolean(),
                Get("message")));
        }
        return events;
    }

    public static FreshnessReport Compare(
        IReadOnlyList<CaptureEvent> baseline, IReadOnlyList<CaptureEvent> current,
        string? baselineStoryboardHash = null, string? currentStoryboardHash = null)
    {
        var stale = new Dictionary<string, List<string>>();
        void Mark(string scene, string reason)
        {
            if (!stale.TryGetValue(scene, out var list)) stale[scene] = list = [];
            if (!list.Contains(reason)) list.Add(reason);
        }
        var currentByKey = current
            .GroupBy(e => (e.Scene, e.Kind, e.Text))
            .ToDictionary(g => g.Key, g => g.First());
        foreach (var before in baseline)
        {
            if (!currentByKey.TryGetValue((before.Scene, before.Kind, before.Text), out var now))
            {
                Mark(before.Scene, $"{before.Kind} '{before.Text}' is gone from the new shoot");
                continue;
            }
            if (before.Ok && !now.Ok)
                Mark(before.Scene, $"{before.Kind} '{before.Text}' now fails: {now.Message}");
            else if (before.Ok && now.Ok && before.Kind == "expect"
                     && before.Message != now.Message
                     && !before.Message.StartsWith("pending")
                     && !now.Message.StartsWith("pending"))
                Mark(before.Scene,
                    $"evidence changed for '{before.Text}': was '{before.Message}', now '{now.Message}'");
        }
        var storyboardChanged = baselineStoryboardHash is not null
            && currentStoryboardHash is not null
            && baselineStoryboardHash != currentStoryboardHash;
        var staleList = stale
            .Select(kv => new StaleScene(kv.Key, kv.Value)).ToList();
        return new FreshnessReport(staleList.Count == 0, staleList, storyboardChanged);
    }
}
