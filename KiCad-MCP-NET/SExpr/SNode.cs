using System.Text;

namespace KiCad_MCP_NET.SExpr;

public enum SKind { List, Symbol, String }

/// <summary>
/// A node of a KiCad S-expression file. Every node keeps its [Start, End) character range in the
/// source text, so files can be edited by splicing small replacements and everything else stays
/// byte-for-byte as KiCad wrote it.
/// </summary>
public sealed class SNode
{
    public SKind Kind { get; init; }
    public int Start { get; init; }
    public int End { get; set; }

    /// <summary>The atom's text (string atoms are unescaped). Null for lists.</summary>
    public string? Value { get; init; }

    public List<SNode> Items { get; } = [];

    public bool IsList => Kind == SKind.List;

    /// <summary>The first atom of a list, e.g. "symbol" for (symbol ...).</summary>
    public string? Head => IsList && Items.Count > 0 && !Items[0].IsList ? Items[0].Value : null;

    /// <summary>The atom at <paramref name="index"/>, or null.</summary>
    public string? Arg(int index) => index < Items.Count && !Items[index].IsList ? Items[index].Value : null;

    /// <summary>Child lists with the given head.</summary>
    public IEnumerable<SNode> Children(string head) => Items.Where(i => i.Head == head);

    public SNode? Child(string head) => Items.FirstOrDefault(i => i.Head == head);

    /// <summary>Value of (head "value"), e.g. Get("ref") on (ref "R1").</summary>
    public string? Get(string head) => Child(head)?.Arg(1);

    public override string ToString() => IsList ? $"({Head} ...)" : Value ?? "";

    // ---- Parsing ----

    public static SNode Parse(string text)
    {
        var pos = 0;
        SkipSpace(text, ref pos);
        if (pos >= text.Length || text[pos] != '(') throw new FormatException("Not an S-expression: expected '(' at the start.");
        var root = ParseNode(text, ref pos);
        return root;
    }

    private static SNode ParseNode(string s, ref int pos)
    {
        var c = s[pos];
        if (c == '(')
        {
            var list = new SNode { Kind = SKind.List, Start = pos };
            pos++;
            while (true)
            {
                SkipSpace(s, ref pos);
                if (pos >= s.Length) throw new FormatException($"Unclosed '(' starting at offset {list.Start}.");
                if (s[pos] == ')')
                {
                    pos++;
                    list.End = pos;
                    return list;
                }
                list.Items.Add(ParseNode(s, ref pos));
            }
        }

        if (c == ')') throw new FormatException($"Unexpected ')' at offset {pos}.");

        if (c == '"')
        {
            var start = pos++;
            var sb = new StringBuilder();
            while (true)
            {
                if (pos >= s.Length) throw new FormatException($"Unterminated string starting at offset {start}.");
                var ch = s[pos++];
                if (ch == '"') break;
                if (ch == '\\' && pos < s.Length)
                {
                    var e = s[pos++];
                    sb.Append(e switch { 'n' => '\n', 'r' => '\r', 't' => '\t', _ => e });
                }
                else sb.Append(ch);
            }
            return new SNode { Kind = SKind.String, Start = start, End = pos, Value = sb.ToString() };
        }

        var symStart = pos;
        while (pos < s.Length && !char.IsWhiteSpace(s[pos]) && s[pos] != '(' && s[pos] != ')') pos++;
        return new SNode { Kind = SKind.Symbol, Start = symStart, End = pos, Value = s[symStart..pos] };
    }

    private static void SkipSpace(string s, ref int pos)
    {
        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
    }

    /// <summary>Quotes a value the way KiCad writes strings.</summary>
    public static string Quote(string value)
    {
        var sb = new StringBuilder(value.Length + 2).Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': break;
                default: sb.Append(ch); break;
            }
        }
        return sb.Append('"').ToString();
    }
}

/// <summary>Collects text replacements and applies them to the source in one pass.</summary>
public sealed class TextEdits(string source)
{
    private readonly List<(int Start, int End, string Text)> _edits = [];

    public int Count => _edits.Count;

    public void Replace(int start, int end, string text) => _edits.Add((start, end, text));

    public void Insert(int at, string text) => _edits.Add((at, at, text));

    public string Apply()
    {
        var ordered = _edits.OrderBy(e => e.Start).ThenBy(e => e.End).ToList();
        for (var i = 1; i < ordered.Count; i++)
            if (ordered[i].Start < ordered[i - 1].End)
                throw new InvalidOperationException("Overlapping edits.");

        var sb = new StringBuilder(source.Length + 256);
        var pos = 0;
        foreach (var (start, end, text) in ordered)
        {
            sb.Append(source, pos, start - pos).Append(text);
            pos = end;
        }
        return sb.Append(source, pos, source.Length - pos).ToString();
    }
}
