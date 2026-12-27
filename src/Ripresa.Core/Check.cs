using System.Text.RegularExpressions;

namespace Ripresa.Core;

// The resident check: what makes this more than a storyboard text file.
// Rules guard the correspondence between what the video claims and what
// the screen will actually show, plus the mechanics of reading it.

public static class Check
{
    // Rough comfortable caption reading speed for Japanese captions.
    private const double MaxCaptionCharsPerSecond = 12.0;

    // A label with a value after it, or the shape of a known key. A label alone ("API key: ", a prompt) and a
    // value shown as asterisks are no secret.
    internal static readonly Regex SecretPattern = new(
        @"(?i)(password|passwd|api[\s_-]?key|secret|token)\s*[:=]\s*[^\s""'*]|AKIA[0-9A-Z]{16}|ghp_[A-Za-z0-9]{20,}|\bsk-[A-Za-z0-9_-]{20,}");

    // Personal data that must not be filmed either: mail addresses and
    // home-directory paths name a real person and a real machine.
    internal static readonly Regex PersonalPattern = new(
        @"[\w.+-]+@[\w-]+\.[\w.]+|/(Users|home)/[^/\s""]+|[A-Za-z]:\\Users\\[^\\\s""]+");

    private static readonly Regex SuperlativePattern = new(
        @"(?i)最速|最強|世界初|No\.?\s?1|fastest|best-in-class|#1\b");

    private static readonly string[] KnownShows =
        ["grid", "preview", "diagnostics", "title", "terminal", "browser", "editor", "chart", "table", "words"];
    private static readonly string[] KnownCameraMoves =
        ["wide", "push", "hold", "follow", "pull", "then"];
    private static readonly Regex KnownExpect = new(
        @"^(check passes|diagnostic contains ""[^""]*""|rows\s*[<>]=?\s*\d+|notes\s*>\s*\d+|slides\s*>\s*\d+|audio audible|audio changed|title visible|recalculated < total|text ""[^""]*"" visible)$");

    public static IReadOnlyList<Diagnostic> Run(SyntaxTree tree)
    {
        var diags = new List<Diagnostic>(tree.ParseDiagnostics);
        var board = Model.Build(tree);

        if (board.Film is null)
            diags.Add(new("ripresa101", Severity.Warning, "No film declaration.", 0, 0));
        if (board.Scenes.Count == 0)
            diags.Add(new("ripresa102", Severity.Warning, "No scenes yet.", 0, 0));

        foreach (var group in board.Scenes.GroupBy(s => s.Name).Where(g => g.Count() > 1))
            foreach (var scene in group.Skip(1))
                diags.Add(At(scene.Node, "ripresa110", Severity.Error,
                    $"Duplicate scene name '{scene.Name}'. Scene names are how takes refer to each other."));

        var consoles = ConsoleStage.Names(board);
        foreach (var scene in board.Scenes)
        {
            foreach (var clause in scene.Clauses)
                if (!Parser.SceneClauses.Contains(clause.Keyword))
                    diags.Add(At(clause.Node, "ripresa120", Severity.Error,
                        $"Unknown scene clause '{clause.Keyword}'. Known: {string.Join(", ", Parser.SceneClauses)}."));

            if (scene.DurationSeconds is null or <= 0)
                diags.Add(At(scene.Node, "ripresa130", Severity.Error,
                    $"Scene '{scene.Name}' has no duration. Write e.g. 'scene {scene.Name} 4s'."));

            var claim = scene.Find("claim");
            // What a scene waits for after doing something is seen in the window, or it is not filmed.
            if (claim is not null && scene.Find("expect") is null && Gesture.In(scene).All(g => g.Pause + g.After == 0))
                diags.Add(At(claim.Node, "ripresa140", Severity.Error,
                    "This scene claims something but never checks the screen shows it. Add an 'expect' clause, or wait for what it brings about."));
            if (claim is not null && scene.Find("show") is null)
                diags.Add(At(claim.Node, "ripresa141", Severity.Warning,
                    "Claim without a 'show' clause: what is on screen while this is claimed?"));

            if (claim?.FirstString is { } claimText && SuperlativePattern.IsMatch(claimText)
                && scene.Find("expect") is not null)
                diags.Add(At(claim.Node, "ripresa142", Severity.Warning,
                    "Superlative claim. Film the condition it holds under, or soften the claim."));

            foreach (var show in scene.FindAll("show"))
                if (!KnownShows.Any(k => show.RestText.Contains(k)))
                    diags.Add(At(show.Node, "ripresa143", Severity.Warning,
                        $"Unknown show target '{show.RestText}'. Known: {string.Join(", ", KnownShows)}."));

            foreach (var show in scene.FindAll("show"))
                if (show.RestText.Split(' ')[0] == "words" && show.Strings.All(string.IsNullOrWhiteSpace))
                    diags.Add(At(show.Node, "ripresa154", Severity.Error, "Which words? Write show words \"One question.\" \"How is each region doing?\"; each is shown by itself, one after the other."));

            foreach (var camera in scene.FindAll("camera"))
            {
                var words = camera.RestText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var unknown = words.Where(w => !KnownCameraMoves.Contains(w)
                    && !KnownShows.Any(k => w.Contains(k))).ToList();
                if (unknown.Count > 0)
                    diags.Add(At(camera.Node, "ripresa144", Severity.Warning,
                        $"Camera move mentions '{string.Join(", ", unknown)}', which is neither a known move nor a shown surface."));
            }

            foreach (var expect in scene.FindAll("expect"))
                if (!KnownExpect.IsMatch(expect.RestText.Trim()))
                    diags.Add(At(expect.Node, "ripresa145", Severity.Warning,
                        $"Expect '{expect.RestText}' is not a form any adapter can observe yet."));

            // Ripresa draws the title card itself, so this expect always holds:
            // it is evidence of nothing but the title.
            foreach (var expect in scene.FindAll("expect"))
                if (expect.RestText.Trim() == "title visible"
                    && !scene.FindAll("show").Any(s => s.RestText.Contains("title")))
                    diags.Add(At(expect.Node, "ripresa149", Severity.Error,
                        "'expect title visible' only backs a scene that shows the title. Expect something of the product."));

            var chosen = false;                  // a place, by select or go
            foreach (var action in scene.FindAll("do"))
            {
                var verb = action.Tokens.SkipWhile(x => x.Kind == SyntaxKind.Trivia).Skip(1)
                    .FirstOrDefault(x => x.Kind == SyntaxKind.Identifier)?.TokenText ?? "";
                if (!FileSystemAdapter.KnownActions.Contains(verb))
                    diags.Add(At(action.Node, "ripresa146", Severity.Error,
                        $"Unknown action '{verb}'. No adapter can film it. Known: {string.Join(", ", FileSystemAdapter.KnownActions)}."));
                if (Gesture.Actions.Contains(verb))
                {
                    if (Gesture.Of(action) is not { } gesture)
                        diags.Add(At(action.Node, "ripresa190", Severity.Error,
                            "Write it as: select \"text\", select line \"text\", go after \"text\", go before \"text\", go to terminal \"name\", go to console \"name\", type \"text\", press \"ctrl+x\", press \"ctrl+x\" 3 times, point at \"text\" in preview, point at column \"name\" in preview, point at \"text\" to \"text\" in preview, click \"text\" beside \"text\" in preview, right-click \"text\", or choose \"text\" from \"what the list shows\" in preview."));
                    else if (gesture.ChoosesPlace) chosen = true;
                    else if (!chosen && !gesture.InWindow)
                        diags.Add(At(action.Node, "ripresa191", Severity.Error,
                            $"Where? Choose the place in this scene first: do select \"...\" or do go after \"...\". A scene is filmed again on its own."));
                }
                if (verb is "terminal.open" or "console.open" && action.Tokens.Count(x => x.Kind == SyntaxKind.StringLiteral) < 2)
                    diags.Add(At(action.Node, "ripresa190", Severity.Error, $"Write it as: {verb} \"name\" \"program\" \"argument\" …"));
                if ((Gesture.Of(action) is { Target: "to console" } goes ? goes.Text : (Gesture.Of(action) ?? Awaited.Of(action.RestText))?.Console) is { } console
                    && !consoles.Contains(console))
                    diags.Add(At(action.Node, "ripresa193", Severity.Error,
                        $"No console \"{console}\" is there. Open it with console.open \"{console}\" \"program\", or write wait for console \"{console}\" for one that a program opens."));
                if (verb == "wait" && Awaited.Of(action.RestText) is null)
                    diags.Add(At(action.Node, "ripresa190", Severity.Error, "Write it as: wait for \"text\", in editor, in preview or in console \"name\"; or wait for console \"name\"."));
                if (Regex.IsMatch(action.RestText, @"\bat\s+\d+\s*,\s*\d+"))
                    diags.Add(At(action.Node, "ripresa147", Severity.Warning,
                        "Coordinate click. Name the target instead; coordinates break when the product moves."));
            }

            var gestures = Gesture.In(scene);
            if (gestures.Count > 0 && scene.DurationSeconds is { } filmed and > 0
                && GestureTiming.Beat(gestures, filmed) < 0.35)
                diags.Add(At(scene.Node, "ripresa192", Severity.Warning,
                    $"Scene '{scene.Name}' does more than can be followed in {filmed:0.#}s. Lengthen it or do less."));

            if (scene.DurationSeconds is > 15)
                diags.Add(At(scene.Node, "ripresa148", Severity.Warning,
                    $"Scene '{scene.Name}' holds {scene.DurationSeconds:0.#}s. Long holds lose viewers; split it or justify it."));

            foreach (var caption in scene.FindAll("caption"))
            {
                var text = caption.FirstString ?? "";
                if (scene.DurationSeconds is { } d and > 0 &&
                    text.Length / d > MaxCaptionCharsPerSecond)
                    diags.Add(At(caption.Node, "ripresa150", Severity.Warning,
                        $"Caption needs {text.Length / d:F1} chars/sec to read; " +
                        $"{MaxCaptionCharsPerSecond:F0} is comfortable. Lengthen the scene or shorten the caption."));
            }

            foreach (var cue in scene.FindAll("cue").Where(c => string.IsNullOrWhiteSpace(c.FirstString)))
                diags.Add(At(cue.Node, "ripresa155", Severity.Error,
                    "Which moment? Write cue \"the chart is there\" before the gesture it is seen with, or first in the scene."));

            foreach (var play in scene.FindAll("play").Where(c => string.IsNullOrWhiteSpace(c.FirstString)))
                diags.Add(At(play.Node, "ripresa156", Severity.Error,
                    "Play what? Write play \"song.mp3\" [from 8s] [for 12s] [after 0.4s] before the gesture it is heard with."));

            foreach (var voice in scene.FindAll("voice"))
            {
                var text = voice.FirstString ?? "";
                // Letters of an alphabet are said faster than Japanese characters.
                var pace = KokoroVoice.CanRead(text) ? 17.0 : 9.0;
                if (scene.DurationSeconds is { } d and > 0 && text.Length / d > pace)
                    diags.Add(At(voice.Node, "ripresa151", Severity.Warning,
                        $"Narration needs {text.Length / d:F1} chars/sec; about {pace:F0} is a calm speaking pace."));
            }

        }

        // What is on film: every clause and asset, the film's own included.
        foreach (var clause in (board.Film?.Clauses ?? []).Concat(board.Scenes.SelectMany(s => s.Clauses)).Concat(board.Assets))
        {
            var text = clause.RestText;
            if (PersonalPattern.IsMatch(text))
                diags.Add(At(clause.Node, "ripresa161", Severity.Error,
                    "This looks like personal data (mail address or home path). It would be filmed; use synthetic data."));
            if (SecretPattern.IsMatch(text))
                diags.Add(At(clause.Node, "ripresa160", Severity.Error,
                    "This looks like a secret. It would be filmed. Remove it before shooting."));
        }

        if (board.Film is { } film)
        {
            foreach (var clause in film.Clauses)
                if (!Parser.FilmClauses.Contains(clause.Keyword))
                    diags.Add(At(clause.Node, "ripresa121", Severity.Error,
                        $"Unknown film clause '{clause.Keyword}'. Known: {string.Join(", ", Parser.FilmClauses)}."));
            if (film.Clauses.FirstOrDefault(c => c.Keyword == "narrator") is { } narrator
                && !Narrator.Names.Contains(film.Narrator))
                diags.Add(At(narrator.Node, "ripresa152", Severity.Error,
                    $"Unknown narrator '{film.Narrator}'. Known: {string.Join(", ", Narrator.Names)}."));
            // One storyboard may have silent and narrated formats; narration is wrong
            // only where no format would let it be heard.
            foreach (var scene in board.Scenes)
                if (scene.Find("voice") is { } unheard && film.Formats.Count > 0
                    && !film.Formats.Any(f => !f.Silent && scene.InFormat(f.Name)))
                    diags.Add(At(unheard.Node, "ripresa174", Severity.Error,
                        $"Scene '{scene.Name}' declares narration, but every format it is in is silent."));

            foreach (var format in film.Formats)
            {
                var shown = board.Scenes.Where(s => s.InFormat(format.Name)).ToList();
                var total = shown.Sum(s => s.DurationSeconds ?? 0);
                if (format.DurationSeconds is { } budget && Math.Abs(total - budget) > 0.5)
                    diags.Add(At(film.Node, "ripresa170", Severity.Warning,
                        $"Scenes in format '{format.Name}' total {total:F1}s but it budgets {budget:F1}s."));
            }
            foreach (var format in film.Formats)
            {
                var shown = board.Scenes.Where(s => s.InFormat(format.Name)).ToList();
                if (format.Aspect is not ("16:9" or "9:16" or "1:1" or "4:3"))
                    diags.Add(At(film.Node, "ripresa172", Severity.Warning,
                        $"Format '{format.Name}' aspect '{format.Aspect}' is not a common delivery aspect."));
                if (format.Name.Contains("loop") && format.DurationSeconds is > 60)
                    diags.Add(At(film.Node, "ripresa173", Severity.Warning,
                        $"Loop format '{format.Name}' budgets {format.DurationSeconds:0.#}s; README loops live under a minute."));
                if (format.Silent)
                    foreach (var scene in shown.Where(s => s.Find("caption") is null
                        // The title card shows the claim itself.
                        && !(s.Find("show")?.RestText.Trim() == "title" && s.Find("claim") is not null)))
                        diags.Add(At(scene.Node, "ripresa175", Severity.Warning,
                            $"Silent format, but scene '{scene.Name}' has no caption: nothing to read."));
                // Caption width: at a readable size, a 9:16 frame holds far
                // fewer characters per line than 16:9. Two lines is the cap.
                var charsPerLine = format.Aspect switch
                {
                    "9:16" => 14, "1:1" => 20, "4:3" => 24, _ => 32,
                };
                foreach (var scene in board.Scenes.Where(s => s.InFormat(format.Name)))
                    foreach (var caption in scene.FindAll("caption"))
                        if ((caption.FirstString?.Length ?? 0) > charsPerLine * 2)
                            diags.Add(At(caption.Node, "ripresa178", Severity.Warning,
                                $"Caption is {caption.FirstString!.Length} chars; format '{format.Name}' ({format.Aspect}) fits about {charsPerLine * 2} in two readable lines."));
                if (format.Aspect == "9:16")
                    foreach (var scene in board.Scenes.Where(s => s.InFormat(format.Name)
                                 && s.Find("show")?.RestText.Contains("title") == true
                                 && s.Find("caption") is null))
                        diags.Add(At(scene.Node, "ripresa179", Severity.Information,
                            "9:16 title scene without caption: keep the title inside the safe area (middle 60%)."));
                if (format.Name.Contains("loop") && shown.Count > 0
                    && shown[^1].Find("show")?.RestText.Contains("title") != true)
                    diags.Add(At(shown[^1].Node, "ripresa176", Severity.Warning,
                        "Loop format, but the last scene does not show the title: the loop will not close."));
            }
            if (film.Seed is null)
                diags.Add(At(film.Node, "ripresa180", Severity.Information,
                    "No seed: demo data may differ on every shoot. Declare 'seed 42'."));
            if (film.Promise is null)
                diags.Add(At(film.Node, "ripresa171", Severity.Information,
                    "No promise: the one sentence the viewer should take home."));
        }

        if (board.Film is { } f2)
            foreach (var scene in board.Scenes)
                foreach (var clause in scene.Clauses.Where(c => c.Keyword is "only" or "except"))
                    if (!f2.Formats.Any(f => f.Name == clause.RestText.Trim()))
                        diags.Add(At(clause.Node, "ripresa177", Severity.Error,
                            $"'{clause.Keyword} {clause.RestText.Trim()}' names no declared format."));

        foreach (var asset in board.Assets)
        {
            if (asset.Keyword == "music" && !asset.RestText.Contains("license"))
                diags.Add(At(asset.Node, "ripresa162", Severity.Warning,
                    "Music without a declared license. Declare it: music \"...\" license \"...\"."));
            if (asset.FirstString is { } path && (path.StartsWith('/') || Regex.IsMatch(path, "^[A-Za-z]:")))
                diags.Add(At(asset.Node, "ripresa163", Severity.Warning,
                    $"Asset path '{path}' is absolute; the storyboard will not shoot on another machine."));
        }

        return diags.OrderBy(d => d.Start).ToList();
    }

    private static Diagnostic At(SyntaxNode node, string code, Severity sev, string message)
    {
        var first = node.Tokens().FirstOrDefault(t => t.Kind != SyntaxKind.Trivia);
        return new Diagnostic(code, sev, message, first?.Position ?? node.Position,
            Math.Max(1, first?.Width ?? 1));
    }
}
