using System.Diagnostics;

namespace KiCad_MCP_NET.KiCad;

/// <summary>How KiCad was installed. Flatpak and Snap run KiCad in a sandbox, through their own launchers.</summary>
public enum KiCadPackaging { Native, Flatpak, Snap }

/// <summary>A KiCad program to run: the file to start, and the arguments that come before the program's own.</summary>
/// <param name="FileName">The file to start, e.g. /usr/bin/kicad-cli or flatpak.</param>
/// <param name="Prefix">Arguments before the program's own, e.g. run --command=kicad-cli org.kicad.KiCad.</param>
public sealed record KiCadCommand(string FileName, IReadOnlyList<string> Prefix)
{
    public static KiCadCommand Of(string fileName) => new(fileName, []);

    public ProcessStartInfo StartInfo(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(FileName);
        foreach (var a in Prefix.Concat(args)) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>The command as one line, for messages: "flatpak run --command=kicad-cli org.kicad.KiCad".</summary>
    public override string ToString() =>
        string.Join(' ', Prefix.Prepend(FileName).Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
}

/// <summary>Recognizes Flatpak and Snap installs of KiCad from the path of their launcher, and builds their commands.</summary>
public static class KiCadPackages
{
    /// <summary>KiCad's id on Flathub.</summary>
    public const string FlatpakAppId = "org.kicad.KiCad";

    /// <summary>The Snap's name, and the folder its commands are in.</summary>
    public const string SnapName = "kicad";
    public const string SnapBin = "/snap/bin";

    /// <summary>
    /// Flatpak's launchers for KiCad: system-wide installs first, then the user's own
    /// (flatpak install --user). Each runs the KiCad project manager.
    /// </summary>
    public static IEnumerable<string> FlatpakLaunchers(string home) =>
    [
        "/var/lib/flatpak/exports/bin/" + FlatpakAppId,
        home.TrimEnd('/') + "/.local/share/flatpak/exports/bin/" + FlatpakAppId,
    ];

    public static string SnapLauncher => SnapBin + "/" + SnapName;

    /// <summary>What kind of install a kicad launcher path belongs to.</summary>
    public static KiCadPackaging Classify(string? kicadExe)
    {
        if (string.IsNullOrEmpty(kicadExe) || OperatingSystem.IsWindows() && !kicadExe.StartsWith('/')) return KiCadPackaging.Native;
        var path = kicadExe.Replace('\\', '/');
        if (path.EndsWith("/exports/bin/" + FlatpakAppId, StringComparison.Ordinal)) return KiCadPackaging.Flatpak;
        if (path.StartsWith(SnapBin + "/", StringComparison.Ordinal)) return KiCadPackaging.Snap;
        return KiCadPackaging.Native;
    }

    /// <summary>
    /// The command for one of KiCad's programs (kicad, kicad-cli, pcbnew, eeschema) in a Flatpak or Snap install.
    /// A Flatpak program runs through flatpak run; a Snap's are in /snap/bin as kicad.&lt;program&gt;,
    /// except the project manager, which is the Snap's own name.
    /// </summary>
    public static KiCadCommand Command(KiCadPackaging packaging, string kicadExe, string program) => packaging switch
    {
        KiCadPackaging.Flatpak => new KiCadCommand("flatpak",
            ["run", .. FlatpakInstallationOption(kicadExe), "--command=" + FlatpakProgram(program), FlatpakAppId]),
        KiCadPackaging.Snap => KiCadCommand.Of(program == SnapName ? SnapLauncher : $"{SnapBin}/{SnapName}.{program}"),
        _ => throw new ArgumentOutOfRangeException(nameof(packaging), "Native installs run their programs by path."),
    };

    /// <summary>
    /// The folder Flatpak keeps the app's own files in (the sandbox's /app), from its launcher's path:
    /// /var/lib/flatpak/exports/bin/org.kicad.KiCad -> /var/lib/flatpak/app/org.kicad.KiCad/current/active/files.
    /// </summary>
    public static string? FlatpakFiles(string kicadExe)
    {
        var path = kicadExe.Replace('\\', '/');
        var marker = "/exports/bin/" + FlatpakAppId;
        if (!path.EndsWith(marker, StringComparison.Ordinal)) return null;
        return path[..^marker.Length] + "/app/" + FlatpakAppId + "/current/active/files";
    }

    /// <summary>The Snap's own files (its read-only image).</summary>
    public static string SnapFiles => "/snap/" + SnapName + "/current";

    /// <summary>
    /// Where the sandboxed KiCad keeps its settings folder (the one that holds 10.0/kicad_common.json):
    /// Flatpak gives each app its own ~/.var/app/&lt;id&gt;/config, and a Snap its own ~/snap/&lt;name&gt;/current.
    /// Null for a native install.
    /// </summary>
    public static string? SettingsFolder(KiCadPackaging packaging, string home) => packaging switch
    {
        KiCadPackaging.Flatpak => $"{home.TrimEnd('/')}/.var/app/{FlatpakAppId}/config/kicad",
        KiCadPackaging.Snap => $"{home.TrimEnd('/')}/snap/{SnapName}/current/.config/kicad",
        _ => null,
    };

    /// <summary>
    /// A folder for kicad-cli's temporary outputs that the sandboxed KiCad can write to, at the same path on both
    /// sides: the sandbox does not see the host's /tmp. Null for a native install, which uses the temp folder.
    /// </summary>
    public static string? ScratchFolder(KiCadPackaging packaging, string home) => packaging switch
    {
        KiCadPackaging.Flatpak => $"{home.TrimEnd('/')}/.var/app/{FlatpakAppId}/cache/kicad-mcp-net",
        KiCadPackaging.Snap => $"{home.TrimEnd('/')}/snap/{SnapName}/common/kicad-mcp-net",
        _ => null,
    };

    /// <summary>
    /// Where a sandboxed KiCad's API socket appears on the host. KiCad puts it in kicad/ in its temp folder. The
    /// Flatpak sets TMPDIR=/var/tmp, which Flatpak maps to the app's cache/tmp folder, so the host can reach it.
    /// A Snap's temp folder is private to the Snap and not reachable, so it has none. Null for a native install.
    /// </summary>
    public static string? SocketFolder(KiCadPackaging packaging, string home) => packaging switch
    {
        KiCadPackaging.Flatpak => $"{home.TrimEnd('/')}/.var/app/{FlatpakAppId}/cache/tmp/kicad",
        _ => null,
    };

    // The Flatpak starts its GUI programs through wrappers (kicad-startup, pcbnew-startup, eeschema-startup) that
    // set up the ODBC drivers used by database libraries, then run the program. kicad-cli has no wrapper.
    private static string FlatpakProgram(string program) =>
        program is "kicad" or "pcbnew" or "eeschema" ? program + "-startup" : program;

    // A user install must be run with --user when the same app is also installed system-wide, or flatpak picks
    // the system one; and the other way round.
    private static string[] FlatpakInstallationOption(string kicadExe) =>
        kicadExe.Replace('\\', '/').Contains("/.local/share/flatpak/", StringComparison.Ordinal) ? ["--user"] : ["--system"];
}
