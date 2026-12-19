using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KiCad_MCP_NET.KiCad;

/// <summary>A job in a jobset: one kicad-cli export or check.</summary>
public sealed record JobsetJob(string Id, string Type, string? Description);

/// <summary>
/// An output (KiCad calls it a destination) of a jobset: a folder or zip archive that receives the files of
/// its jobs. <see cref="Description"/> is the saved description, or KiCad's default ("Folder", "Archive").
/// </summary>
public sealed record JobsetOutput(
    string Id,
    string Type,
    string Description,
    string? SavedDescription,
    string? OutputPath,
    string? ResolvedPath,
    IReadOnlyList<JobsetJob> Jobs);

public sealed record Jobset(string File, IReadOnlyList<JobsetJob> Jobs, IReadOnlyList<JobsetOutput> Outputs);

/// <summary>Finds and reads KiCad jobset files (<c>.kicad_jobset</c>, JSON).</summary>
public static partial class Jobsets
{
    public const string Extension = ".kicad_jobset";
    private const int MaxSearchDepth = 6;

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "bin", "obj", ".history",
    };

    /// <summary>
    /// The jobsets in the project folder and its subfolders, sorted by path. Skips backups, build folders and
    /// subfolders that are projects of their own.
    /// </summary>
    public static List<string> Find(KiCadProject project)
    {
        var found = new List<string>();
        Walk(project.Directory, 0, isRoot: true, found);
        return found.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void Walk(string dir, int depth, bool isRoot, List<string> found)
    {
        try
        {
            if (!isRoot && Directory.EnumerateFiles(dir, "*.kicad_pro").Any()) return; // another project
            found.AddRange(Directory.EnumerateFiles(dir, "*" + Extension));

            if (depth >= MaxSearchDepth) return;
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(sub);
                if (SkippedFolders.Contains(name) || name.EndsWith("-backups", StringComparison.OrdinalIgnoreCase)) continue;
                Walk(sub, depth + 1, isRoot: false, found);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Skip folders we cannot read.
        }
    }

    /// <summary>The jobset's path relative to the project folder, for messages and lists.</summary>
    public static string Name(KiCadProject project, string file) => Path.GetRelativePath(project.Directory, file);

    /// <summary>
    /// Picks the jobset to use. <paramref name="jobset"/> may be a path (absolute, or relative to the project
    /// folder), with or without the extension, or the file name of a jobset found in a subfolder. With no
    /// name, the project must have exactly one jobset.
    /// </summary>
    public static string Choose(KiCadProject project, string? jobset)
    {
        var available = Find(project);
        string Listing() => string.Join(", ", available.Select(f => Name(project, f)));

        if (string.IsNullOrWhiteSpace(jobset))
        {
            return available.Count switch
            {
                1 => available[0],
                0 => throw new InvalidOperationException(
                    $"Project '{project.Name}' has no {Extension} file. Create one in KiCad (File > Jobsets)."),
                _ => throw new InvalidOperationException($"The project has several jobsets; pass one of: {Listing()}."),
            };
        }

        var withExt = jobset.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? jobset : jobset + Extension;
        foreach (var candidate in new[] { jobset, withExt })
        {
            var full = Path.GetFullPath(Path.IsPathRooted(candidate) ? candidate : Path.Combine(project.Directory, candidate));
            if (File.Exists(full)) return full;
        }

        var byName = available
            .Where(f => string.Equals(Path.GetFileName(f), Path.GetFileName(withExt), StringComparison.OrdinalIgnoreCase))
            .ToList();
        return byName.Count switch
        {
            1 => byName[0],
            0 => throw new InvalidOperationException(available.Count == 0
                ? $"Jobset '{jobset}' does not exist, and project '{project.Name}' has no jobsets."
                : $"Jobset '{jobset}' does not exist. The project has: {Listing()}."),
            _ => throw new InvalidOperationException(
                $"Several jobsets are named '{Path.GetFileName(withExt)}'; pass one of: " +
                string.Join(", ", byName.Select(f => Name(project, f))) + "."),
        };
    }

    /// <summary>Reads a jobset: its jobs, and its outputs with the jobs each one receives.</summary>
    public static Jobset Read(string file, KiCadProject project)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(file), documentOptions: new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Jobset {file} is not valid JSON: {ex.Message}", ex);
        }

        var jobs = Array(root, "jobs")
            .Select(j => new JobsetJob(Str(j, "id") ?? "", Str(j, "type") ?? "", NullIfEmpty(Str(j, "description"))))
            .ToList();

        var outputs = Array(root, "outputs").Select(o =>
        {
            var type = Str(o, "type") ?? "";
            var saved = NullIfEmpty(Str(o, "description"));
            var path = NullIfEmpty(Str(o?["settings"], "output_path"));
            var resolved = path is null ? null : ResolveOutputPath(path, project);
            // KiCad writes an archive to output_path itself, adding .zip if it is missing.
            if (type == "archive" && resolved is not null && !resolved.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                resolved += ".zip";

            // An output with no "only" list receives every job (KiCad: JOBSET_DESTINATION::m_only).
            var only = Array(o, "only").Select(x => x?.GetValue<string>()).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var itsJobs = only.Count == 0 ? jobs : jobs.Where(j => only.Contains(j.Id)).ToList();

            return new JobsetOutput(
                Id: Str(o, "id") ?? "",
                Type: type,
                Description: saved ?? DefaultDescription(type),
                SavedDescription: saved,
                OutputPath: path,
                ResolvedPath: resolved,
                Jobs: itsJobs);
        }).ToList();

        return new Jobset(file, jobs, outputs);
    }

    /// <summary>
    /// The outputs to run. Like kicad-cli, <paramref name="output"/> matches an output's id or its saved
    /// description, and must match exactly one. Checked here because kicad-cli fails without a message.
    /// </summary>
    public static List<JobsetOutput> Select(Jobset jobset, string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return jobset.Outputs.ToList();

        var matches = jobset.Outputs.Where(o => o.Id == output || o.SavedDescription == output).ToList();
        if (matches.Count == 1) return matches;

        var listing = jobset.Outputs.Count == 0
            ? "The jobset has no outputs."
            : "Use an id, or a description saved in the jobset: " +
              string.Join("; ", jobset.Outputs.Select(o => $"{o.Id} ({o.Description})")) + ".";
        throw new InvalidOperationException(matches.Count == 0
            ? $"The jobset has no output '{output}'. {listing}"
            : $"Several outputs of the jobset match '{output}'. {listing}");
    }

    /// <summary>
    /// Resolves an output path as KiCad does: backslashes become slashes, <c>${KIPRJMOD}</c> is the project
    /// folder, <c>${PROJECTNAME}</c> the project name, other <c>${VAR}</c> environment variables, and a
    /// relative path is relative to the project folder. Null if a variable cannot be resolved here (for
    /// example a text variable defined in the project).
    /// </summary>
    public static string? ResolveOutputPath(string path, KiCadProject project)
    {
        var unresolved = false;
        var expanded = Variable().Replace(path.Replace('\\', '/'), m =>
        {
            var name = m.Groups[1].Value;
            if (name == "KIPRJMOD") return project.Directory.Replace('\\', '/');
            if (name == "PROJECTNAME") return project.Name;
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value) return value.Replace('\\', '/');
            unresolved = true;
            return m.Value;
        });
        if (unresolved) return null;

        var native = expanded.Replace('/', Path.DirectorySeparatorChar);
        return Path.GetFullPath(Path.IsPathRooted(native) ? native : Path.Combine(project.Directory, native));
    }

    /// <summary>
    /// The files an output wrote since <paramref name="sinceUtc"/>: for a folder, the files in it (and its
    /// subfolders) modified since then; for an archive, the archive itself if it was.
    /// </summary>
    public static List<string> FilesWrittenSince(JobsetOutput output, DateTime sinceUtc)
    {
        var path = output.ResolvedPath;
        if (path is null) return [];

        if (File.Exists(path))
            return File.GetLastWriteTimeUtc(path) >= sinceUtc ? [path] : [];
        if (!Directory.Exists(path)) return [];

        try
        {
            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                .Where(f => File.GetLastWriteTimeUtc(f) >= sinceUtc)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }

    /// <summary>
    /// Shortens kicad-cli's jobset log: removes terminal colour codes, and the per-file "Plotted to" and
    /// "Created file" lines, which name KiCad's temporary folders (the result lists the files written to the
    /// outputs instead). Line endings become \n and runs of blank lines become one.
    /// </summary>
    public static string CleanLog(string log)
    {
        var lines = AnsiCode().Replace(log, "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
            .Select(l => l.TrimEnd())
            .Where(l => !TempFileLine().IsMatch(l));

        var kept = new List<string>();
        foreach (var line in lines)
        {
            if (line.Length == 0 && (kept.Count == 0 || kept[^1].Length == 0)) continue;
            kept.Add(line);
        }
        return string.Join("\n", kept).Trim();
    }

    private static string DefaultDescription(string type) => type switch
    {
        "folder" => "Folder",
        "archive" => "Archive",
        _ => type,
    };

    private static IEnumerable<JsonNode?> Array(JsonNode? node, string name) =>
        node?[name] is JsonArray array ? array : [];

    private static string? Str(JsonNode? node, string name) =>
        node?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

    [GeneratedRegex(@"\$\{([^}]+)\}")]
    private static partial Regex Variable();

    [GeneratedRegex(@"\x1B\[[0-9;]*[A-Za-z]")]
    private static partial Regex AnsiCode();

    [GeneratedRegex(@"^\s*(Plotted to|Created file) '.*'\.?\s*$")]
    private static partial Regex TempFileLine();
}
