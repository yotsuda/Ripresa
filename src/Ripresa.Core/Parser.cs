using System.Text.RegularExpressions;

namespace Ripresa.Core;

// Line-oriented grammar. Indentation groups clauses under a declaration,
// the way the proposal sketches it:
//
//   film soro-readme
//     title "Soro"
//     format readme-loop 16:9 30s silent
//   scene open-log 4s
//     claim "大きなログを、そのまま開く"
//     do vscode.open "demo/logs/access.log"
//     show grid
//     caption "大きなログを、そのまま開く"
//     expect rows > 1000000
//     camera wide then push grid
//
// Every character of the source lands in exactly one token, so the
// red-green tree round-trips. Unknown lines become Clause nodes with an
// Unknown keyword and a diagnostic, never a crash: the check layer, not
// the parser, decides what is wrong.

public static class Parser
{
    public static readonly string[] TopKeywords = ["film", "scene", "asset", "music"];
    public static readonly string[] FilmClauses = ["title", "audience", "promise", "format", "style", "seed", "freeze", "narrator"];
    public static readonly string[] SceneClauses =
        ["claim", "do", "show", "caption", "voice", "cue", "play", "expect", "camera", "hold", "only", "except"];

    public static SyntaxTree Parse(string text)
    {
        var diags = new List<Diagnostic>();
        var top = new List<GreenNode>();
        List<GreenNode>? currentDecl = null;
        SyntaxKind currentKind = SyntaxKind.Clause;
        var offset = 0;

        void Flush()
        {
            if (currentDecl is null) return;
            top.Add(new GreenBranch(currentKind, currentDecl));
            currentDecl = null;
        }

        foreach (var rawLine in SplitKeepingNewline(text))
        {
            var lineStart = offset;
            offset += rawLine.Length;
            var line = rawLine.TrimEnd('\r', '\n');
            var newline = rawLine[line.Length..];
            var indent = line.Length - line.TrimStart().Length;
            var content = line[indent..];

            if (content.Length == 0 || content.StartsWith('#'))
            {
                // Trivia line: attach to the open declaration, else to root.
                var trivia = new GreenToken(SyntaxKind.Trivia, rawLine);
                if (currentDecl is not null) currentDecl.Add(trivia); else top.Add(trivia);
                continue;
            }

            var keyword = content.Split([' ', '\t'], 2)[0];
            var isTop = indent == 0 && TopKeywords.Contains(keyword);

            if (isTop)
            {
                Flush();
                currentKind = keyword switch
                {
                    "film" => SyntaxKind.FilmDecl,
                    "scene" => SyntaxKind.SceneDecl,
                    _ => SyntaxKind.AssetDecl,
                };
                currentDecl = [TokenizeLine(line, newline, lineStart, diags)];
            }
            else
            {
                if (currentDecl is null)
                {
                    diags.Add(new Diagnostic("ripresa001", Severity.Error,
                        $"'{keyword}' appears before any film/scene declaration.", lineStart + indent, keyword.Length));
                    currentKind = SyntaxKind.Clause;
                    currentDecl = [];
                }
                currentDecl.Add(new GreenBranch(SyntaxKind.Clause,
                    [TokenizeLine(line, newline, lineStart, diags)]));
            }
        }
        Flush();
        return new SyntaxTree(text, new GreenBranch(SyntaxKind.CompilationUnit, top), diags);
    }

    private static IEnumerable<string> SplitKeepingNewline(string text)
    {
        var i = 0;
        while (i < text.Length)
        {
            var nl = text.IndexOf('\n', i);
            if (nl < 0) { yield return text[i..]; yield break; }
            yield return text[i..(nl + 1)];
            i = nl + 1;
        }
    }

    private static readonly Regex ClosedString = new("""^"(?:[^"\\]|\\.)*"$""");
    private static readonly Regex TokenPattern = new(
        """\s+|"(?:[^"\\]|\\.)*"|\d+(?:\.\d+)?s\b|\d+:\d+|\d+(?:\.\d+)?|[^\s"]+|".*""");

    private static GreenBranch TokenizeLine(string line, string newline, int lineStart, List<Diagnostic> diags)
    {
        var tokens = new List<GreenNode>();
        var first = true;
        foreach (Match m in TokenPattern.Matches(line))
        {
            var t = m.Value;
            // The pattern's last form: a quote that nothing closes takes the rest of the line.
            if (t[0] == '"' && !ClosedString.IsMatch(t))
                diags.Add(new Diagnostic("ripresa002", Severity.Error,
                    "This string is not closed: a ' \" ' is missing at its end.", lineStart + m.Index, t.Length));
            SyntaxKind kind;
            if (string.IsNullOrWhiteSpace(t)) kind = SyntaxKind.Trivia;
            else if (first) kind = SyntaxKind.Keyword;
            else if (t.StartsWith('"')) kind = SyntaxKind.StringLiteral;
            else if (Regex.IsMatch(t, @"^\d+(\.\d+)?s$")) kind = SyntaxKind.Duration;
            else if (Regex.IsMatch(t, @"^\d+:\d+$")) kind = SyntaxKind.Aspect;
            else if (Regex.IsMatch(t, @"^\d+(\.\d+)?$")) kind = SyntaxKind.Number;
            else if (t is ">" or "<" or ">=" or "<=" or "=" or "->") kind = SyntaxKind.Punctuation;
            else kind = SyntaxKind.Identifier;
            if (kind != SyntaxKind.Trivia) first = false;
            tokens.Add(new GreenToken(kind, t));
        }
        if (newline.Length > 0) tokens.Add(new GreenToken(SyntaxKind.Trivia, newline));
        return new GreenBranch(SyntaxKind.Clause, tokens);
    }
}
