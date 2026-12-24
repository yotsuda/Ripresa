using System.Globalization;
using System.Text.RegularExpressions;

namespace Ripresa.Core;

// Semantic view over the syntax tree: what the check, the preview and the
// language server actually talk about. Positions point back into the tree.

public sealed record Clause(string Keyword, IReadOnlyList<SyntaxNode> Tokens, SyntaxNode Node)
{
    public string? FirstString => Tokens.FirstOrDefault(t => t.Kind == SyntaxKind.StringLiteral)
        ?.TokenText is { } text ? Unquote(text) : null;

    public IReadOnlyList<string> Strings => Tokens.Where(t => t.Kind == SyntaxKind.StringLiteral).Select(t => Unquote(t.TokenText!)).ToList();

    // The text a string literal stands for: \" is a quote and \\ a backslash;
    // any other backslash is itself (a Windows path reads as it is written).
    public static string Unquote(string literal)
    {
        var closed = literal.Length > 1 && literal[^1] == '"';
        return Regex.Replace(literal[1..(closed ? ^1 : ^0)], """\\(["\\])""", "$1");
    }
    public string RestText => string.Join(" ", Tokens.SkipWhile(t => t.Kind == SyntaxKind.Trivia).Skip(1)
        .Where(t => t.Kind != SyntaxKind.Trivia).Select(t => t.TokenText));
    public double? FirstDuration => Tokens.FirstOrDefault(t => t.Kind == SyntaxKind.Duration)
        is { TokenText: { } s } ? double.Parse(s[..^1], CultureInfo.InvariantCulture) : null;
}

public sealed record Scene(string Name, double? DurationSeconds, IReadOnlyList<Clause> Clauses, SyntaxNode Node)
{
    public Clause? Find(string keyword) => Clauses.FirstOrDefault(c => c.Keyword == keyword);
    public IEnumerable<Clause> FindAll(string keyword) => Clauses.Where(c => c.Keyword == keyword);

    // One storyboard, several formats: `only <format>` keeps a scene in
    // that format alone, `except <format>` drops it there. No clause
    // means the scene is in every format.
    public bool InFormat(string format)
    {
        var only = FindAll("only").Select(c => c.RestText.Trim()).ToList();
        if (only.Count > 0 && !only.Contains(format)) return false;
        return !FindAll("except").Any(c => c.RestText.Trim() == format);
    }
}

public sealed record FilmFormat(string Name, string? Aspect, double? DurationSeconds, bool Silent,
    long? MaxBytes = null)
{
    // The size in pixels a format is rendered at.
    public (int Width, int Height) Size => Aspect switch
    {
        "9:16" => (720, 1280),
        "1:1" => (1080, 1080),
        "4:3" => (960, 720),
        _ => (1920, 1080),
    };
}

public sealed record Film(string Name, IReadOnlyList<Clause> Clauses,
    IReadOnlyList<FilmFormat> Formats, SyntaxNode Node)
{
    public string? Title => Clauses.FirstOrDefault(c => c.Keyword == "title")?.FirstString;
    public string? Promise => Clauses.FirstOrDefault(c => c.Keyword == "promise")?.FirstString;
    // Determinism: a fixed seed and a frozen clock, so re-shooting the
    // same storyboard shows the same screen. Adapters pass them to the
    // product as RIPRESA_SEED / RIPRESA_FROZEN_AT environment variables.
    public string? Seed => Clauses.FirstOrDefault(c => c.Keyword == "seed")?.RestText.Trim();
    // Who reads the voice lines; one of Voice.cs's Narrator.Names.
    public string? Narrator => Clauses.FirstOrDefault(c => c.Keyword == "narrator")?.RestText.Trim();
    public string? FrozenAt => Clauses.FirstOrDefault(c => c.Keyword == "freeze")?.FirstString;
}

public sealed record Storyboard(Film? Film, IReadOnlyList<Scene> Scenes, IReadOnlyList<Clause> Assets);

public static class Model
{
    public static Storyboard Build(SyntaxTree tree)
    {
        Film? film = null;
        var scenes = new List<Scene>();
        var assets = new List<Clause>();

        foreach (var decl in tree.Root.Children())
        {
            var clauses = ClausesOf(decl);
            if (clauses.Count == 0) continue;
            var head = clauses[0];
            switch (decl.Kind)
            {
                case SyntaxKind.FilmDecl:
                    var formats = clauses.Where(c => c.Keyword == "format").Select(ParseFormat).ToList();
                    film = new Film(NameOf(head), clauses.Skip(1).ToList(), formats, decl);
                    break;
                case SyntaxKind.SceneDecl:
                    scenes.Add(new Scene(NameOf(head), head.FirstDuration,
                        clauses.Skip(1).ToList(), decl));
                    break;
                case SyntaxKind.AssetDecl:
                    assets.Add(head);
                    break;
            }
        }
        return new Storyboard(film, scenes, assets);
    }

    private static string NameOf(Clause head) =>
        head.Tokens.Skip(1).FirstOrDefault(t => t.Kind == SyntaxKind.Identifier)?.TokenText ?? "(unnamed)";

    private static FilmFormat ParseFormat(Clause c)
    {
        var ids = c.Tokens.Where(t => t.Kind == SyntaxKind.Identifier).Select(t => t.TokenText!).ToList();
        var aspect = c.Tokens.FirstOrDefault(t => t.Kind == SyntaxKind.Aspect)?.TokenText;
        // Optional size budget: `format readme-loop 16:9 30s silent max10MB`
        long? maxBytes = null;
        foreach (var id in ids)
            if (id.StartsWith("max") && id.EndsWith("MB")
                && long.TryParse(id[3..^2], out var mb))
                maxBytes = mb * 1024 * 1024;
        return new FilmFormat(ids.FirstOrDefault() ?? "(format)", aspect,
            c.FirstDuration, ids.Contains("silent"), maxBytes);
    }

    private static List<Clause> ClausesOf(SyntaxNode decl)
    {
        var result = new List<Clause>();
        foreach (var child in decl.Children())
        {
            // Declaration head is a Clause branch; body clauses wrap one.
            var clauseNode = child.Kind == SyntaxKind.Clause && child.Children().Any()
                && child.Children().First().Kind == SyntaxKind.Clause
                ? child.Children().First() : child;
            var tokens = clauseNode.Children().Where(t => t.IsToken).ToList();
            var keyword = tokens.FirstOrDefault(t => t.Kind == SyntaxKind.Keyword)?.TokenText;
            if (keyword is not null) result.Add(new Clause(keyword, tokens, clauseNode));
        }
        return result;
    }
}
