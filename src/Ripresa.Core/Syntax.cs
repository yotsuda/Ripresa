namespace Ripresa.Core;

// Red-green tree, after Roslyn / rust-analyzer:
//  - Green nodes are immutable, position-free, and shareable. A green node
//    knows only its kind, its children, and its total width.
//  - Red nodes are lightweight wrappers created on demand while walking;
//    they add parent and absolute position.
// The tree is full-fidelity: concatenating every token's text in order
// reproduces the source exactly, trivia included.

public enum SyntaxKind
{
    CompilationUnit, FilmDecl, SceneDecl, AssetDecl, Clause,
    Keyword, Identifier, StringLiteral, Number, Duration, Aspect,
    Punctuation, Trivia, Unknown,
}

public abstract class GreenNode
{
    public SyntaxKind Kind { get; }
    public int Width { get; }
    protected GreenNode(SyntaxKind kind, int width) { Kind = kind; Width = width; }
    public abstract bool IsToken { get; }
}

public sealed class GreenToken : GreenNode
{
    public string Text { get; }
    public GreenToken(SyntaxKind kind, string text) : base(kind, text.Length) => Text = text;
    public override bool IsToken => true;
}

public sealed class GreenBranch : GreenNode
{
    public IReadOnlyList<GreenNode> Children { get; }
    public GreenBranch(SyntaxKind kind, IReadOnlyList<GreenNode> children)
        : base(kind, children.Sum(c => c.Width)) => Children = children;
    public override bool IsToken => false;
}

public sealed class SyntaxNode
{
    public GreenNode Green { get; }
    public SyntaxNode? Parent { get; }
    public int Position { get; }              // absolute offset of this node
    public SyntaxKind Kind => Green.Kind;
    public int Width => Green.Width;
    public int End => Position + Width;
    public bool IsToken => Green.IsToken;
    public string? TokenText => (Green as GreenToken)?.Text;

    internal SyntaxNode(GreenNode green, SyntaxNode? parent, int position)
    { Green = green; Parent = parent; Position = position; }

    public IEnumerable<SyntaxNode> Children()
    {
        if (Green is not GreenBranch branch) yield break;
        var pos = Position;
        foreach (var child in branch.Children)
        {
            yield return new SyntaxNode(child, this, pos);
            pos += child.Width;
        }
    }

    public IEnumerable<SyntaxNode> DescendantsAndSelf()
    {
        yield return this;
        foreach (var child in Children())
            foreach (var d in child.DescendantsAndSelf())
                yield return d;
    }

    public IEnumerable<SyntaxNode> Tokens() =>
        DescendantsAndSelf().Where(n => n.IsToken);

    /// Full-fidelity check: token texts concatenate back to the source.
    public string ToFullText() => string.Concat(Tokens().Select(t => t.TokenText));

    public SyntaxNode? TokenAt(int offset) =>
        Tokens().FirstOrDefault(t => offset >= t.Position && offset < t.End)
        ?? Tokens().LastOrDefault(t => t.Position <= offset);
}

public sealed class SyntaxTree
{
    public string Text { get; }
    public SyntaxNode Root { get; }
    public IReadOnlyList<Diagnostic> ParseDiagnostics { get; }

    internal SyntaxTree(string text, GreenBranch root, IReadOnlyList<Diagnostic> diags)
    {
        Text = text;
        Root = new SyntaxNode(root, null, 0);
        ParseDiagnostics = diags;
    }

    public (int Line, int Column) LineColumn(int offset)
    {
        var line = 0; var lineStart = 0;
        for (var i = 0; i < offset && i < Text.Length; i++)
            if (Text[i] == '\n') { line++; lineStart = i + 1; }
        return (line, offset - lineStart);
    }
}

public enum Severity { Error, Warning, Information }

public sealed record Diagnostic(string Code, Severity Severity, string Message, int Start, int Length)
{
    public int End => Start + Length;
}
