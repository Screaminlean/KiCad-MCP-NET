using KiCad_MCP_NET.SExpr;

namespace KiCad_MCP_NET.Schematic;

/// <summary>A file's path, and its size and write time if it exists, for noticing changes.</summary>
public readonly record struct FileStamp(string Path, bool Exists, long Length, DateTime WriteTimeUtc)
{
    public static FileStamp Of(string path)
    {
        var info = new FileInfo(path);
        return info.Exists
            ? new FileStamp(path, true, info.Length, info.LastWriteTimeUtc)
            : new FileStamp(path, false, 0, default);
    }

    /// <summary>True while the file is as it was when this stamp was taken (still missing, if it was).</summary>
    public bool IsCurrent() => Of(Path) == this;
}

/// <summary>Finds the sheet files that make up a schematic design, starting from its root sheet.</summary>
public static class SchematicHierarchy
{
    /// <summary>
    /// Stamps the root schematic and every sheet file it uses, directly or through other sheets, wherever
    /// they are. A relative sheet path is stamped both against the referring sheet's folder and against the
    /// project folder, so a missing or later-added file at either place is noticed. A sheet that cannot be
    /// read or parsed is stamped, but its own sheets are not followed.
    /// </summary>
    public static List<FileStamp> Files(string rootSchematic, string projectDirectory)
    {
        var stamps = new List<FileStamp>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>();
        pending.Enqueue(Path.GetFullPath(rootSchematic));

        while (pending.Count > 0)
        {
            var path = pending.Dequeue();
            if (!seen.Add(path)) continue;

            // Stamp before reading: if the file changes in between, the stamp is the older one, so the
            // next check sees a change and nothing is missed.
            var stamp = FileStamp.Of(path);
            stamps.Add(stamp);
            if (!stamp.Exists) continue;

            foreach (var sheetFile in SheetFiles(path))
            {
                if (Path.IsPathRooted(sheetFile))
                {
                    pending.Enqueue(Path.GetFullPath(sheetFile));
                    continue;
                }
                pending.Enqueue(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, sheetFile)));
                pending.Enqueue(Path.GetFullPath(Path.Combine(projectDirectory, sheetFile)));
            }
        }
        return stamps;
    }

    /// <summary>The file names of the sheets placed in one schematic file, as written there.</summary>
    internal static IEnumerable<string> SheetFiles(string schematicPath)
    {
        SNode root;
        try
        {
            using var stream = new FileStream(schematicPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            root = SNode.Parse(reader.ReadToEnd());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return [];
        }

        // (sheet ... (property "Sheetfile" "power.kicad_sch" ...) ...); KiCad 6 wrote "Sheet file".
        return root.Children("sheet")
            .SelectMany(sheet => sheet.Children("property"))
            .Where(p => p.Arg(1) is "Sheetfile" or "Sheet file")
            .Select(p => p.Arg(2))
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f!.Replace('/', Path.DirectorySeparatorChar))
            .ToList();
    }
}
