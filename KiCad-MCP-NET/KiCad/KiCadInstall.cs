using KiCad_MCP_NET.Config;

namespace KiCad_MCP_NET.KiCad;

/// <summary>Resolves the paths of KiCad's executables from the config, falling back to detection.</summary>
public sealed class KiCadInstall(ConfigStore store)
{
    private static string Exe(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    /// <summary>The configured or detected kicad executable. Throws with a helpful message if none is found.</summary>
    public string KiCadExe
    {
        get
        {
            var config = store.Load();
            var exe = config.KiCadExe;
            if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe)) return exe;

            var detected = DetectKiCadExe();
            if (detected is not null) return detected;

            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(exe)
                    ? $"KiCad was not found. Set kicadExe to the path of kicad.exe in {store.ConfigPath}."
                    : $"The configured kicadExe '{exe}' does not exist. Fix kicadExe in {store.ConfigPath}, or set it to null to auto-detect.");
        }
    }

    public string BinDirectory => Path.GetDirectoryName(KiCadExe)!;

    public string KiCadCli
    {
        get
        {
            var configured = store.Load().KiCadCli;
            if (!string.IsNullOrWhiteSpace(configured))
            {
                if (File.Exists(configured)) return configured;
                throw new InvalidOperationException($"The configured kicadCli '{configured}' does not exist.");
            }
            var path = Path.Combine(BinDirectory, Exe("kicad-cli"));
            if (File.Exists(path)) return path;
            throw new InvalidOperationException($"kicad-cli was not found next to {KiCadExe}. Set kicadCli to its path in {store.ConfigPath}.");
        }
    }

    /// <summary>The standalone PCB editor (pcbnew), next to kicad.exe.</summary>
    public string PcbEditorExe => Path.Combine(BinDirectory, Exe("pcbnew"));

    /// <summary>The NNG library used for the IPC API, or null if it was not found.</summary>
    public string? NngLibrary => FindNngLibrary().Path;

    /// <summary>
    /// Looks for the NNG library: nngLibrary from the config, otherwise next to KiCad, in the macOS app bundle's
    /// Frameworks folder, and in the system library folders (where Linux packages of KiCad get it from).
    /// </summary>
    public NngLookup FindNngLibrary()
    {
        string? kicadExe;
        try { kicadExe = KiCadExe; }
        catch (InvalidOperationException) { kicadExe = null; }

        return NngLibrarySearch.Find(store.Load().NngLibrary, kicadExe, NngLibrarySearch.Current,
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture, File.Exists);
    }

    /// <summary>Looks for the newest KiCad install in the usual places.</summary>
    public static string? DetectKiCadExe()
    {
        var candidates = new List<string>();

        if (OperatingSystem.IsWindows())
        {
            foreach (var root in new[]
                     {
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                         Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                     })
            {
                var kicadRoot = Path.Combine(root, "KiCad");
                if (!Directory.Exists(kicadRoot)) continue;
                candidates.AddRange(Directory.GetDirectories(kicadRoot)
                    .Select(d => (dir: d, ver: Version.TryParse(Path.GetFileName(d), out var v) ? v : new Version(0, 0)))
                    .OrderByDescending(x => x.ver)
                    .Select(x => Path.Combine(x.dir, "bin", "kicad.exe")));
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            candidates.Add("/Applications/KiCad/KiCad.app/Contents/MacOS/kicad");
        }
        else
        {
            candidates.Add("/usr/bin/kicad");
            candidates.Add("/usr/local/bin/kicad");
        }

        // Finally, anything on PATH.
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator,
                     StringSplitOptions.RemoveEmptyEntries))
        {
            candidates.Add(Path.Combine(dir.Trim(), Exe("kicad")));
        }

        return candidates.FirstOrDefault(File.Exists);
    }
}
