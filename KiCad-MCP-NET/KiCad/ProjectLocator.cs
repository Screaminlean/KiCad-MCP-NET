using KiCad_MCP_NET.Config;

namespace KiCad_MCP_NET.KiCad;

/// <summary>A KiCad project on disk.</summary>
public sealed record KiCadProject(string Name, string Directory, string ProjectFile)
{
    public string BoardFile => Path.Combine(Directory, Name + ".kicad_pcb");
    public string SchematicFile => Path.Combine(Directory, Name + ".kicad_sch");
    public bool HasBoard => File.Exists(BoardFile);
    public bool HasSchematic => File.Exists(SchematicFile);

    /// <summary>Design variants defined in the project (KiCad 10), from schematic.variants in the .kicad_pro file.</summary>
    public List<string> Variants()
    {
        try
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(ProjectFile));
            return (root?["schematic"]?["variants"]?.AsArray() ?? [])
                .Select(v => v is System.Text.Json.Nodes.JsonObject o ? (string?)o["name"] : (string?)v)
                .Where(n => !string.IsNullOrEmpty(n))
                .Select(n => n!)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return [];
        }
    }

    public string RequireBoard() => HasBoard
        ? BoardFile
        : throw new InvalidOperationException($"Project '{Name}' has no board file ({BoardFile}).");

    public string RequireSchematic() => HasSchematic
        ? SchematicFile
        : throw new InvalidOperationException($"Project '{Name}' has no root schematic ({SchematicFile}).");
}

/// <summary>
/// Turns what a user typed ("my_board", a folder, a .kicad_pro/.kicad_pcb/.kicad_sch path)
/// into a <see cref="KiCadProject"/>, searching the configured projects folders for bare names.
/// </summary>
public sealed class ProjectLocator(ConfigStore store)
{
    private const int MaxSearchDepth = 6;

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "bin", "obj", ".history",
    };

    public KiCadProject Resolve(string project)
    {
        if (string.IsNullOrWhiteSpace(project))
            throw new InvalidOperationException("No project given. Pass a project name, folder or file path (kicad_list_projects shows what is available).");

        project = Environment.ExpandEnvironmentVariables(project.Trim().Trim('"'));
        if (project.StartsWith('~'))
            project = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + project[1..];

        if (File.Exists(project)) return FromFile(Path.GetFullPath(project));
        if (Directory.Exists(project)) return FromDirectory(Path.GetFullPath(project));

        // A bare name: look for <name>.kicad_pro in the projects folders.
        var name = Path.GetFileNameWithoutExtension(project);
        var matches = FindAll()
            .Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(Path.GetFileName(p.Directory), project, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new InvalidOperationException(
                $"No project named '{project}' was found in the projects folders ({string.Join("; ", Folders())}). " +
                "Pass a full path, or add its folder with kicad_set_config."),
            _ => throw new InvalidOperationException(
                $"'{project}' matches several projects; pass a full path instead:\n" +
                string.Join("\n", matches.Select(m => "  " + m.ProjectFile))),
        };
    }

    /// <summary>All projects under the configured projects folders.</summary>
    public List<KiCadProject> FindAll()
    {
        var found = new List<KiCadProject>();
        foreach (var folder in Folders().Where(Directory.Exists))
            Walk(folder, 0, found);
        return found
            .DistinctBy(p => p.ProjectFile, StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<string> Folders() => store.Load().ProjectsFolders;

    private static void Walk(string dir, int depth, List<KiCadProject> found)
    {
        try
        {
            foreach (var pro in Directory.EnumerateFiles(dir, "*.kicad_pro"))
                found.Add(FromFile(pro));

            if (depth >= MaxSearchDepth) return;
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(sub);
                if (SkippedFolders.Contains(name) || name.EndsWith("-backups", StringComparison.OrdinalIgnoreCase)) continue;
                Walk(sub, depth + 1, found);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Skip folders we cannot read.
        }
    }

    private static KiCadProject FromFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".kicad_pro" or ".kicad_pcb" or ".kicad_sch"))
            throw new InvalidOperationException($"'{path}' is not a KiCad project, board or schematic file.");

        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);

        // A sub-sheet's name differs from the project's: fall back to the folder's only project.
        var pro = Path.Combine(dir, name + ".kicad_pro");
        if (!File.Exists(pro))
        {
            var pros = Directory.GetFiles(dir, "*.kicad_pro");
            if (pros.Length == 1)
            {
                pro = pros[0];
                name = Path.GetFileNameWithoutExtension(pro);
            }
        }
        return new KiCadProject(name, dir, pro);
    }

    private static KiCadProject FromDirectory(string dir)
    {
        var pros = Directory.GetFiles(dir, "*.kicad_pro");
        return pros.Length switch
        {
            1 => FromFile(pros[0]),
            0 => throw new InvalidOperationException($"No .kicad_pro file in '{dir}'."),
            _ => throw new InvalidOperationException(
                $"'{dir}' contains several projects; pass one of these instead:\n" +
                string.Join("\n", pros.Select(p => "  " + p))),
        };
    }
}
