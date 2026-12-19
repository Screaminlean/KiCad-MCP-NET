using System.Runtime.InteropServices;

namespace KiCad_MCP_NET.KiCad;

/// <summary>The operating systems KiCad runs on, for building search lists without depending on the current one.</summary>
public enum KiCadPlatform { Windows, MacOS, Linux }

/// <summary>Where the NNG library was found, or every place that was tried.</summary>
/// <param name="Path">The library file to load, or null when none was found.</param>
/// <param name="Source">How it was found: "config", "next to KiCad" or "system".</param>
/// <param name="Searched">Every file tried, in order.</param>
/// <param name="Error">Why the configured nngLibrary could not be used, if it could not.</param>
public sealed record NngLookup(string? Path, string? Source, IReadOnlyList<string> Searched, string? Error = null);

/// <summary>
/// Finds the NNG library that KiCad's IPC API needs.
/// Windows and macOS KiCad bundle it; Linux packages link against the distribution's libnng,
/// which is installed under a versioned name (libnng.so.1) in the system library folders.
/// </summary>
public static class NngLibrarySearch
{
    public static KiCadPlatform Current =>
        OperatingSystem.IsWindows() ? KiCadPlatform.Windows
        : OperatingSystem.IsMacOS() ? KiCadPlatform.MacOS
        : KiCadPlatform.Linux;

    /// <summary>File names of the library, most specific first.</summary>
    public static string[] FileNames(KiCadPlatform platform) => platform switch
    {
        KiCadPlatform.Windows => ["nng.dll"],
        KiCadPlatform.MacOS => ["libnng.dylib", "libnng.1.dylib"],
        _ => ["libnng.so.1", "libnng.so"],
    };

    /// <summary>
    /// The files to try, in order: next to KiCad first (and, on macOS, in the app bundle's Frameworks folder),
    /// then the system library folders.
    /// </summary>
    /// <param name="kicadExe">The kicad executable, or null if it was not found.</param>
    public static List<string> Candidates(string? kicadExe, KiCadPlatform platform, Architecture architecture)
    {
        var dirs = new List<string>();
        var bin = kicadExe is null ? null : Parent(kicadExe, platform);

        // A Flatpak or Snap KiCad brings its own library, inside the app's files.
        if (platform == KiCadPlatform.Linux && kicadExe is not null)
        {
            switch (KiCadPackages.Classify(kicadExe))
            {
                case KiCadPackaging.Flatpak:
                    dirs.Add(KiCadPackages.FlatpakFiles(kicadExe) + "/lib");
                    bin = null; // the launcher's folder holds only launchers
                    break;
                case KiCadPackaging.Snap:
                    if (MultiarchTriplet(architecture) is { } snapTriplet) dirs.Add(KiCadPackages.SnapFiles + "/usr/lib/" + snapTriplet);
                    dirs.Add(KiCadPackages.SnapFiles + "/usr/lib");
                    bin = null;
                    break;
            }
        }

        if (bin is not null)
        {
            dirs.Add(bin);
            var root = Parent(bin, platform);
            if (root is not null)
            {
                switch (platform)
                {
                    case KiCadPlatform.MacOS:
                        // KiCad.app/Contents/MacOS/kicad -> KiCad.app/Contents/Frameworks
                        dirs.Add(Join(root, "Frameworks", platform));
                        break;
                    case KiCadPlatform.Linux:
                        // A KiCad installed under a prefix, e.g. /opt/kicad/bin/kicad -> /opt/kicad/lib
                        dirs.Add(Join(root, "lib", platform));
                        if (MultiarchTriplet(architecture) is { } t) dirs.Add(Join(Join(root, "lib", platform), t, platform));
                        dirs.Add(Join(root, "lib64", platform));
                        break;
                }
            }
        }

        switch (platform)
        {
            case KiCadPlatform.MacOS:
                dirs.Add("/opt/homebrew/lib");
                dirs.Add("/usr/local/lib");
                break;
            case KiCadPlatform.Linux:
                if (MultiarchTriplet(architecture) is { } triplet) dirs.Add("/usr/lib/" + triplet);
                dirs.Add("/usr/lib64");
                dirs.Add("/usr/lib");
                dirs.Add("/usr/local/lib");
                break;
        }

        var comparer = platform == KiCadPlatform.Windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        return dirs.Distinct(comparer)
            .SelectMany(d => FileNames(platform).Select(n => Join(d, n, platform)))
            .Distinct(comparer)
            .ToList();
    }

    /// <summary>
    /// Finds the library: the configured nngLibrary if set, otherwise the first candidate that exists.
    /// A configured path that does not exist is reported, not silently replaced by a search.
    /// </summary>
    public static NngLookup Find(string? configured, string? kicadExe, KiCadPlatform platform,
        Architecture architecture, Func<string, bool> exists)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return exists(configured)
                ? new NngLookup(configured, "config", [configured])
                : new NngLookup(null, null, [configured],
                    $"The configured nngLibrary '{configured}' does not exist. Fix it, or set it to null to search for the library.");
        }

        var candidates = Candidates(kicadExe, platform, architecture);
        var bin = kicadExe is null ? null : Parent(kicadExe, platform);
        foreach (var path in candidates)
        {
            if (!exists(path)) continue;
            var nextToKiCad = bin is not null && Parent(path, platform) is { } dir
                              && string.Equals(dir, bin, platform == KiCadPlatform.Windows
                                  ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            var source = nextToKiCad ? "next to KiCad"
                : platform == KiCadPlatform.Linux && KiCadPackages.Classify(kicadExe) is var kind && kind != KiCadPackaging.Native
                  && path.StartsWith(kind == KiCadPackaging.Flatpak ? KiCadPackages.FlatpakFiles(kicadExe!)! : KiCadPackages.SnapFiles, StringComparison.Ordinal)
                    ? "inside the " + kind
                    : "system";
            return new NngLookup(path, source, candidates);
        }
        return new NngLookup(null, null, candidates);
    }

    /// <summary>Debian/Ubuntu's multiarch folder name for the architecture, e.g. x86_64-linux-gnu.</summary>
    public static string? MultiarchTriplet(Architecture architecture) => architecture switch
    {
        Architecture.X64 => "x86_64-linux-gnu",
        Architecture.Arm64 => "aarch64-linux-gnu",
        Architecture.Arm => "arm-linux-gnueabihf",
        Architecture.X86 => "i386-linux-gnu",
        Architecture.RiscV64 => "riscv64-linux-gnu",
        Architecture.Ppc64le => "powerpc64le-linux-gnu",
        Architecture.S390x => "s390x-linux-gnu",
        _ => null,
    };

    // Paths for another platform are built by hand: Path.Combine and Path.GetDirectoryName use the current
    // platform's separators, which would turn /usr/bin into \usr\bin when the Linux list is built on Windows.
    private static char Separator(KiCadPlatform platform) => platform == KiCadPlatform.Windows ? '\\' : '/';

    private static string Join(string dir, string name, KiCadPlatform platform)
    {
        var sep = Separator(platform);
        return dir.EndsWith(sep) || (platform == KiCadPlatform.Windows && dir.EndsWith('/'))
            ? dir + name
            : dir + sep + name;
    }

    private static string? Parent(string path, KiCadPlatform platform)
    {
        var trimmed = path.TrimEnd(platform == KiCadPlatform.Windows ? ['\\', '/'] : ['/']);
        var i = platform == KiCadPlatform.Windows ? trimmed.LastIndexOfAny(['\\', '/']) : trimmed.LastIndexOf('/');
        if (i < 0) return null;
        if (i == 0) return trimmed[..1]; // "/"
        if (platform == KiCadPlatform.Windows && i == 2 && trimmed[1] == ':') return trimmed[..3]; // "C:\"
        return trimmed[..i];
    }
}
