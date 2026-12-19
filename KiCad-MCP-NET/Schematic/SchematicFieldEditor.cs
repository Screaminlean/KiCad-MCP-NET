using System.Text;
using KiCad_MCP_NET.KiCad;
using KiCad_MCP_NET.SExpr;

namespace KiCad_MCP_NET.Schematic;

/// <param name="SharedWith">Other references on the same symbol: the sheet file is used more than once in the
/// hierarchy, so the change applies to them too.</param>
public sealed record FieldChange(string File, string Reference, int Unit, string Field, string? OldValue, string NewValue, bool Added,
    List<string>? SharedWith = null);

public sealed record FieldEditResult(List<FieldChange> Changes, List<string> NotFound, bool DryRun);

/// <summary>
/// Sets symbol fields (properties) by editing .kicad_sch files in place. Only the property's value is
/// replaced, or one property block is inserted, so the rest of the file stays as KiCad wrote it.
/// KiCad 10's IPC API has no schematic editing, hence the file route: the schematic must not be open.
/// </summary>
public static class SchematicFieldEditor
{
    /// <summary>Fields this tool will not touch: the reference is tied to annotation and per-sheet instances.</summary>
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase) { "Reference" };

    public static FieldEditResult SetField(KiCadProject project, IReadOnlyCollection<string> references,
        string field, string value, bool visible, bool dryRun, bool kicadRunning)
    {
        if (string.IsNullOrWhiteSpace(field)) throw new InvalidOperationException("Field name is empty.");
        if (Protected.Contains(field))
            throw new InvalidOperationException("Changing the Reference field is not supported; re-annotate in KiCad instead.");
        if (references.Count == 0) throw new InvalidOperationException("No references given.");

        var files = Directory.GetFiles(project.Directory, "*.kicad_sch", SearchOption.AllDirectories);
        var locked = files.Where(IsOpenInKiCad).ToList();
        if (locked.Count > 0)
            throw new InvalidOperationException(kicadRunning
                ? "These schematics are open in KiCad, which would overwrite the change on its next save: " +
                  string.Join(", ", locked.Select(Path.GetFileName)) + ". Save and close the schematic editor, then retry."
                : "No KiCad is running, but these schematics have lock files, probably left by a KiCad that closed " +
                  "unexpectedly. If KiCad is not open on another computer, delete the lock files and retry: " +
                  string.Join(", ", locked.Select(f => Path.Combine(Path.GetDirectoryName(f)!, "~" + Path.GetFileName(f) + ".lck"))));

        var wanted = new HashSet<string>(references.Select(r => r.Trim()), StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changes = new List<FieldChange>();
        var newContents = new Dictionary<string, string>();

        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            var root = SNode.Parse(text);
            var edits = new TextEdits(text);
            // KiCad writes LF, but a checkout with Git's autocrlf turns it into CRLF: match the file.
            var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

            // Placed symbols are direct children of (kicad_sch ...); (lib_symbols ...) holds the library copies.
            foreach (var symbol in root.Children("symbol"))
            {
                var refs = ReferencesOf(symbol);
                var match = refs.FirstOrDefault(wanted.Contains);
                if (match is null) continue;
                foreach (var r in refs.Where(wanted.Contains)) seen.Add(r);
                var shared = refs.Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(r => !string.Equals(r, match, StringComparison.OrdinalIgnoreCase)).ToList();
                var sharedWith = shared.Count > 0 ? shared : null;

                var unit = int.TryParse(symbol.Get("unit"), out var u) ? u : 1;
                var props = symbol.Children("property").ToList();
                var existing = props.FirstOrDefault(p => string.Equals(p.Arg(1), field, StringComparison.OrdinalIgnoreCase));

                if (existing is not null)
                {
                    var old = existing.Arg(2) ?? "";
                    if (old == value) continue;
                    var valueNode = existing.Items[2];
                    edits.Replace(valueNode.Start, valueNode.End, SNode.Quote(value));
                    changes.Add(new FieldChange(Rel(project, file), match, unit, existing.Arg(1)!, old, value, false, sharedWith));
                }
                else
                {
                    var template = props.LastOrDefault(p => p.Child("hide") is not null) ?? props.LastOrDefault()
                        ?? throw new InvalidOperationException($"{match} in {Path.GetFileName(file)} has no properties to copy the layout from.");
                    var after = props.Last();
                    var indent = LineIndent(text, after.Start);
                    var block = BuildProperty(text, template, field, value, visible, newline);
                    edits.Insert(after.End, newline + indent + block);
                    changes.Add(new FieldChange(Rel(project, file), match, unit, field, null, value, true, sharedWith));
                }
            }

            if (edits.Count == 0) continue;
            var updated = edits.Apply();
            SNode.Parse(updated); // Never write a file we cannot read back.
            newContents[file] = updated;
        }

        if (!dryRun)
        {
            foreach (var (file, contents) in newContents)
            {
                var tmp = file + ".kicad-mcp-net.tmp";
                File.WriteAllText(tmp, contents, new UTF8Encoding(false));
                File.Move(tmp, file, overwrite: true);
            }
        }

        var notFound = wanted.Where(w => !seen.Contains(w)).OrderBy(x => x).ToList();
        return new FieldEditResult(changes, notFound, dryRun);
    }

    /// <summary>The symbol's references: its Reference property plus every per-sheet instance.</summary>
    private static List<string> ReferencesOf(SNode symbol)
    {
        var refs = new List<string>();
        var reference = symbol.Children("property").FirstOrDefault(p => p.Arg(1) == "Reference")?.Arg(2);
        if (reference is not null) refs.Add(reference);

        foreach (var project in symbol.Child("instances")?.Children("project") ?? [])
            foreach (var path in project.Children("path"))
                if (path.Get("reference") is { } r)
                    refs.Add(r);
        return refs;
    }

    /// <summary>Copies an existing property block, swapping in the new name and value.</summary>
    private static string BuildProperty(string text, SNode template, string field, string value, bool visible, string newline)
    {
        var edits = new TextEdits(text);
        edits.Replace(template.Items[1].Start, template.Items[1].End, SNode.Quote(field));
        edits.Replace(template.Items[2].Start, template.Items[2].End, SNode.Quote(value));

        var hide = template.Child("hide");
        if (visible && hide is not null)
        {
            // Remove the whole "(hide yes)" line, including a CRLF's '\r'.
            var lineStart = text.LastIndexOf('\n', hide.Start - 1);
            if (lineStart > 0 && text[lineStart - 1] == '\r') lineStart--;
            edits.Replace(lineStart, hide.End, "");
        }

        // Apply to the full text, then cut out the template's (shifted) range.
        var full = edits.Apply();
        var delta = full.Length - text.Length;
        var block = full[template.Start..(template.End + delta)];

        if (!visible && hide is null)
        {
            // Template is visible: hide the new field, as KiCad does for user fields by default.
            var atEnd = template.Child("at")!;
            var shift = SNode.Quote(field).Length - (template.Items[1].End - template.Items[1].Start)
                        + SNode.Quote(value).Length - (template.Items[2].End - template.Items[2].Start);
            var insertAt = atEnd.End - template.Start + shift;
            var indent = LineIndent(text, atEnd.Start);
            block = block.Insert(insertAt, newline + indent + "(hide yes)");
        }
        return block;
    }

    private static string LineIndent(string text, int pos)
    {
        var lineStart = text.LastIndexOf('\n', Math.Max(0, pos - 1)) + 1;
        var i = lineStart;
        while (i < pos && (text[i] == ' ' || text[i] == '\t')) i++;
        return text[lineStart..i];
    }

    /// <summary>KiCad keeps a lock file next to a schematic while it is open: ~name.kicad_sch.lck.</summary>
    public static bool IsOpenInKiCad(string schematicFile)
    {
        var dir = Path.GetDirectoryName(schematicFile)!;
        var name = Path.GetFileName(schematicFile);
        return File.Exists(Path.Combine(dir, "~" + name + ".lck"));
    }

    private static string Rel(KiCadProject project, string file) => Path.GetRelativePath(project.Directory, file);
}
