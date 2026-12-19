using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KiCad_MCP_NET.KiCad;

/// <summary>Finds running KiCad processes, starts KiCad, and reads/writes the "Enable KiCad API" setting.</summary>
public sealed class KiCadLauncher(KiCadInstall install)
{
    /// <summary>KiCad GUI processes that can host the IPC API server.</summary>
    private static readonly string[] GuiProcessNames = ["kicad", "pcbnew", "eeschema"];

    public sealed record RunningKiCad(int Pid, string Name, string? MainWindowTitle);

    public List<RunningKiCad> RunningInstances()
    {
        var list = new List<RunningKiCad>();
        foreach (var name in GuiProcessNames)
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                using (p)
                {
                    string? title = null;
                    try { title = p.MainWindowTitle; } catch { /* access denied or exited */ }
                    list.Add(new RunningKiCad(p.Id, name, string.IsNullOrEmpty(title) ? null : title));
                }
            }
        }
        return list;
    }

    public bool IsRunning => RunningInstances().Count > 0;

    /// <summary>
    /// Starts KiCad. A board file opens in the PCB editor; a project file (or nothing) opens the project manager.
    /// </summary>
    public int Launch(string? file)
    {
        var command = install.Program(
            file is not null && file.EndsWith(".kicad_pcb", StringComparison.OrdinalIgnoreCase) ? "pcbnew" : "kicad");

        var psi = command.StartInfo(file is null ? [] : [file]);
        psi.WorkingDirectory = file is not null
            ? Path.GetDirectoryName(file)!
            : install.Packaging == KiCadPackaging.Native
                ? install.BinDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var exe = command.ToString();

        if (OperatingSystem.IsWindows())
        {
            // ShellExecute: KiCad must not inherit this server's stdin/stdout, which carry the MCP protocol.
            psi.UseShellExecute = true;
        }
        else
        {
            psi.UseShellExecute = false;
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
        }

        var process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {exe}.");
        if (!OperatingSystem.IsWindows())
        {
            process.OutputDataReceived += (_, _) => { };
            process.ErrorDataReceived += (_, _) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.StandardInput.Close();
        }
        return process.Id;
    }

    // ---- "Enable KiCad API" (Preferences > Plugins), stored as api.enable_server in kicad_common.json ----

    /// <summary>KiCad's settings file for the installed version, e.g. %APPDATA%\kicad\10.0\kicad_common.json.</summary>
    public string CommonSettingsPath
    {
        get
        {
            var baseDir = Environment.GetEnvironmentVariable("KICAD_CONFIG_HOME") is { Length: > 0 } home
                ? Path.GetFullPath(home)
                : SandboxSettingsFolder() is { } sandboxed
                    ? sandboxed
                : OperatingSystem.IsWindows()
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "kicad")
                    : OperatingSystem.IsMacOS()
                        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Preferences", "kicad")
                        : Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x
                            ? x
                            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "kicad");

            return Path.Combine(baseDir, InstalledMajorMinor() ?? NewestVersionFolder(baseDir) ?? "10.0", "kicad_common.json");
        }
    }

    /// <summary>Null when the settings file does not exist yet (KiCad never run).</summary>
    public bool? IsApiServerEnabled()
    {
        var path = CommonSettingsPath;
        if (!File.Exists(path)) return null;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(path));
            return root?["api"]?["enable_server"]?.GetValue<bool>() ?? false;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Turns the API server setting on or off. KiCad rewrites this file when it exits, so this refuses
    /// while KiCad is running.
    /// </summary>
    public string SetApiServerEnabled(bool enabled)
    {
        if (IsRunning)
            throw new InvalidOperationException(
                "KiCad is running and would overwrite the change when it exits. Close KiCad first, or turn on " +
                "Preferences > Plugins > \"Enable KiCad API\" in KiCad itself and restart it.");

        var path = CommonSettingsPath;
        if (!File.Exists(path))
            throw new InvalidOperationException($"{path} does not exist yet. Start KiCad once so it creates its settings, then close it and retry.");

        var root = JsonNode.Parse(File.ReadAllText(path))?.AsObject()
                   ?? throw new InvalidOperationException($"{path} is empty or not a JSON object.");
        if (root["api"] is not JsonObject api)
        {
            api = new JsonObject();
            root["api"] = api;
        }
        api["enable_server"] = enabled;

        var backup = path + ".kicad-mcp-net.bak";
        File.Copy(path, backup, overwrite: true);
        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return path;
    }

    /// <summary>A Flatpak or Snap KiCad keeps its settings in its own folder; null for a native install.</summary>
    private string? SandboxSettingsFolder()
    {
        try
        {
            return KiCadPackages.SettingsFolder(install.Packaging,
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        }
        catch (InvalidOperationException)
        {
            return null; // KiCad not found
        }
    }

    private string? InstalledMajorMinor()
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(install.KiCadExe);
            if (info.FileMajorPart > 0) return $"{info.FileMajorPart}.0";
            // Fall back to the install folder name, e.g. C:\Program Files\KiCad\10.0\bin.
            var folder = Path.GetFileName(Path.GetDirectoryName(install.BinDirectory));
            return Version.TryParse(folder, out var v) ? $"{v.Major}.0" : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? NewestVersionFolder(string baseDir) =>
        Directory.Exists(baseDir)
            ? Directory.GetDirectories(baseDir)
                .Select(Path.GetFileName)
                .Where(n => Version.TryParse(n, out _))
                .OrderByDescending(n => Version.Parse(n!))
                .FirstOrDefault()
            : null;
}
