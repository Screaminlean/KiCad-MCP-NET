using System.Runtime.InteropServices;
using KiCad_MCP_NET.KiCad;

namespace KiCad_MCP_NET.Tests;

/// <summary>The NNG library search list, built for each platform without loading anything (issue #8).</summary>
public sealed class NngLibrarySearchTests
{
    private static NngLookup Find(KiCadPlatform platform, string? kicadExe, params string[] existing) =>
        NngLibrarySearch.Find(null, kicadExe, platform, Architecture.X64, existing.Contains);

    [Fact]
    public void Windows_UsesTheDllNextToKiCad()
    {
        var candidates = NngLibrarySearch.Candidates(@"C:\Program Files\KiCad\10.0\bin\kicad.exe",
            KiCadPlatform.Windows, Architecture.X64);
        Assert.Equal([@"C:\Program Files\KiCad\10.0\bin\nng.dll"], candidates);
    }

    [Fact]
    public void Linux_FindsTheVersionedLibraryInTheMultiarchFolder()
    {
        // What Ubuntu's KiCad package uses: libnng1 installs only libnng.so.1 (issue #8).
        var lookup = Find(KiCadPlatform.Linux, "/usr/bin/kicad", "/usr/lib/x86_64-linux-gnu/libnng.so.1");
        Assert.Equal("/usr/lib/x86_64-linux-gnu/libnng.so.1", lookup.Path);
        Assert.Equal("system", lookup.Source);
    }

    [Fact]
    public void Linux_TriesTheVersionedNameBeforeThePlainOne_InEachFolder()
    {
        var candidates = NngLibrarySearch.Candidates("/usr/bin/kicad", KiCadPlatform.Linux, Architecture.X64);
        Assert.Equal("/usr/bin/libnng.so.1", candidates[0]);
        Assert.Equal("/usr/bin/libnng.so", candidates[1]);
        Assert.Contains("/usr/lib/x86_64-linux-gnu/libnng.so.1", candidates);
        Assert.Contains("/usr/lib64/libnng.so.1", candidates);
        Assert.Contains("/usr/lib/libnng.so.1", candidates);
        Assert.Contains("/usr/local/lib/libnng.so", candidates);
        Assert.Equal(candidates.Count, candidates.Distinct().Count());
        Assert.All(candidates, c => Assert.DoesNotContain('\\', c));
    }

    [Fact]
    public void Linux_LooksInAPrefixInstallsOwnLibFolder_First()
    {
        var candidates = NngLibrarySearch.Candidates("/opt/kicad/bin/kicad", KiCadPlatform.Linux, Architecture.Arm64);
        var prefix = candidates.IndexOf("/opt/kicad/lib/libnng.so.1");
        var system = candidates.IndexOf("/usr/lib/aarch64-linux-gnu/libnng.so.1");
        Assert.True(prefix >= 0 && system > prefix, string.Join(", ", candidates));
        Assert.Contains("/opt/kicad/lib/aarch64-linux-gnu/libnng.so.1", candidates);
    }

    [Fact]
    public void Linux_WithoutKiCad_StillSearchesTheSystemFolders()
    {
        var lookup = Find(KiCadPlatform.Linux, null, "/usr/lib64/libnng.so.1");
        Assert.Equal("/usr/lib64/libnng.so.1", lookup.Path);
    }

    [Fact]
    public void MacOS_LooksInTheAppBundlesFrameworksFolder()
    {
        const string exe = "/Applications/KiCad/KiCad.app/Contents/MacOS/kicad";
        var candidates = NngLibrarySearch.Candidates(exe, KiCadPlatform.MacOS, Architecture.Arm64);
        Assert.Equal("/Applications/KiCad/KiCad.app/Contents/MacOS/libnng.dylib", candidates[0]);
        Assert.Contains("/Applications/KiCad/KiCad.app/Contents/Frameworks/libnng.dylib", candidates);
        Assert.Contains("/Applications/KiCad/KiCad.app/Contents/Frameworks/libnng.1.dylib", candidates);
        Assert.Contains("/opt/homebrew/lib/libnng.dylib", candidates);

        var lookup = Find(KiCadPlatform.MacOS, exe, "/Applications/KiCad/KiCad.app/Contents/Frameworks/libnng.1.dylib");
        Assert.Equal("/Applications/KiCad/KiCad.app/Contents/Frameworks/libnng.1.dylib", lookup.Path);
    }

    [Fact]
    public void AFlatpakKiCad_UsesTheLibraryInsideTheApp_First()
    {
        // The Flathub app ships libnng.so.1 in /app/lib, which the host sees under the installation's app folder.
        var candidates = NngLibrarySearch.Candidates("/var/lib/flatpak/exports/bin/org.kicad.KiCad",
            KiCadPlatform.Linux, Architecture.X64);
        Assert.Equal("/var/lib/flatpak/app/org.kicad.KiCad/current/active/files/lib/libnng.so.1", candidates[0]);
        Assert.DoesNotContain(candidates, c => c.StartsWith("/var/lib/flatpak/exports/"));
        Assert.Contains("/usr/lib/x86_64-linux-gnu/libnng.so.1", candidates);

        var lookup = Find(KiCadPlatform.Linux, "/var/lib/flatpak/exports/bin/org.kicad.KiCad",
            "/var/lib/flatpak/app/org.kicad.KiCad/current/active/files/lib/libnng.so.1");
        Assert.Equal("inside the Flatpak", lookup.Source);
    }

    [Fact]
    public void ASnapKiCad_LooksInsideTheSnap_First()
    {
        var candidates = NngLibrarySearch.Candidates("/snap/bin/kicad", KiCadPlatform.Linux, Architecture.X64);
        Assert.Equal("/snap/kicad/current/usr/lib/x86_64-linux-gnu/libnng.so.1", candidates[0]);
        Assert.DoesNotContain(candidates, c => c.StartsWith("/snap/bin/"));
    }

    [Fact]
    public void ALibraryNextToKiCad_IsReportedAsSuch()
    {
        var lookup = Find(KiCadPlatform.Windows, @"C:\KiCad\bin\kicad.exe", @"C:\KiCad\bin\nng.dll");
        Assert.Equal(@"C:\KiCad\bin\nng.dll", lookup.Path);
        Assert.Equal("next to KiCad", lookup.Source);
    }

    [Fact]
    public void NothingFound_ListsEveryPlaceTried()
    {
        var lookup = Find(KiCadPlatform.Linux, "/usr/bin/kicad");
        Assert.Null(lookup.Path);
        Assert.Null(lookup.Error);
        Assert.Equal(NngLibrarySearch.Candidates("/usr/bin/kicad", KiCadPlatform.Linux, Architecture.X64), lookup.Searched);
    }

    [Fact]
    public void TheConfiguredLibrary_IsUsedWithoutSearching()
    {
        var lookup = NngLibrarySearch.Find("/opt/nng/libnng.so.1", "/usr/bin/kicad", KiCadPlatform.Linux,
            Architecture.X64, p => true);
        Assert.Equal("/opt/nng/libnng.so.1", lookup.Path);
        Assert.Equal("config", lookup.Source);
    }

    [Fact]
    public void AConfiguredLibraryThatDoesNotExist_IsReported_NotReplaced()
    {
        // Silently loading another library would hide the user's mistake.
        var lookup = NngLibrarySearch.Find("/opt/nng/libnng.so.1", "/usr/bin/kicad", KiCadPlatform.Linux,
            Architecture.X64, p => p != "/opt/nng/libnng.so.1");
        Assert.Null(lookup.Path);
        Assert.Contains("nngLibrary", lookup.Error);
        Assert.Equal(["/opt/nng/libnng.so.1"], lookup.Searched);
    }

    [Theory]
    [InlineData(Architecture.X64, "x86_64-linux-gnu")]
    [InlineData(Architecture.Arm64, "aarch64-linux-gnu")]
    [InlineData(Architecture.Arm, "arm-linux-gnueabihf")]
    public void TheMultiarchFolder_MatchesDebianNames(Architecture architecture, string triplet) =>
        Assert.Equal(triplet, NngLibrarySearch.MultiarchTriplet(architecture));
}
