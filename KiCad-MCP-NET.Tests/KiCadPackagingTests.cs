using KiCad_MCP_NET.KiCad;

namespace KiCad_MCP_NET.Tests;

/// <summary>Recognizing Flatpak and Snap installs of KiCad, and how their programs are run (issue #9).</summary>
public sealed class KiCadPackagingTests
{
    private const string SystemFlatpak = "/var/lib/flatpak/exports/bin/org.kicad.KiCad";
    private const string UserFlatpak = "/home/me/.local/share/flatpak/exports/bin/org.kicad.KiCad";

    [Theory]
    [InlineData("/usr/bin/kicad", KiCadPackaging.Native)]
    [InlineData("/opt/kicad/bin/kicad", KiCadPackaging.Native)]
    [InlineData("/Applications/KiCad/KiCad.app/Contents/MacOS/kicad", KiCadPackaging.Native)]
    [InlineData(SystemFlatpak, KiCadPackaging.Flatpak)]
    [InlineData(UserFlatpak, KiCadPackaging.Flatpak)]
    [InlineData("/snap/bin/kicad", KiCadPackaging.Snap)]
    [InlineData(null, KiCadPackaging.Native)]
    public void TheInstallKind_IsJudgedFromTheLauncherPath(string? exe, KiCadPackaging expected) =>
        Assert.Equal(expected, KiCadPackages.Classify(exe));

    [WindowsFact("Windows paths only mean anything on Windows.")]
    public void AWindowsInstall_IsNative() =>
        Assert.Equal(KiCadPackaging.Native, KiCadPackages.Classify(@"C:\Program Files\KiCad\10.0\bin\kicad.exe"));

    [Fact]
    public void AFlatpakProgram_RunsThroughFlatpakRun()
    {
        var cli = KiCadPackages.Command(KiCadPackaging.Flatpak, SystemFlatpak, "kicad-cli");
        Assert.Equal("flatpak", cli.FileName);
        Assert.Equal(["run", "--system", "--command=kicad-cli", "org.kicad.KiCad"], cli.Prefix);
        Assert.Equal("flatpak run --system --command=kicad-cli org.kicad.KiCad", cli.ToString());
    }

    [Fact]
    public void AUserFlatpak_IsRunFromTheUserInstallation()
    {
        // Without --user, flatpak would run a system-wide copy of the same app instead.
        var pcbnew = KiCadPackages.Command(KiCadPackaging.Flatpak, UserFlatpak, "pcbnew");
        Assert.Equal(["run", "--user", "--command=pcbnew-startup", "org.kicad.KiCad"], pcbnew.Prefix);
    }

    [Theory]
    [InlineData("kicad", "--command=kicad-startup")]
    [InlineData("pcbnew", "--command=pcbnew-startup")]
    [InlineData("kicad-cli", "--command=kicad-cli")]
    public void FlatpakGuiPrograms_StartThroughTheAppsStartupWrappers(string program, string expected) =>
        Assert.Contains(expected, KiCadPackages.Command(KiCadPackaging.Flatpak, SystemFlatpak, program).Prefix);

    [Fact]
    public void TheProgramsArguments_ComeAfterThePrefix()
    {
        var psi = KiCadPackages.Command(KiCadPackaging.Flatpak, SystemFlatpak, "kicad-cli")
            .StartInfo(["pcb", "drc", "/home/me/board.kicad_pcb"]);
        Assert.Equal("flatpak", psi.FileName);
        Assert.Equal(["run", "--system", "--command=kicad-cli", "org.kicad.KiCad", "pcb", "drc", "/home/me/board.kicad_pcb"],
            psi.ArgumentList);
    }

    [Theory]
    [InlineData("kicad", "/snap/bin/kicad")]
    [InlineData("kicad-cli", "/snap/bin/kicad.kicad-cli")]
    [InlineData("pcbnew", "/snap/bin/kicad.pcbnew")]
    public void ASnapsPrograms_AreItsCommandsInSnapBin(string program, string expected)
    {
        var command = KiCadPackages.Command(KiCadPackaging.Snap, "/snap/bin/kicad", program);
        Assert.Equal(expected, command.FileName);
        Assert.Empty(command.Prefix);
    }

    [Fact]
    public void ANativeInstall_HasNoSandboxCommand() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => KiCadPackages.Command(KiCadPackaging.Native, "/usr/bin/kicad", "kicad-cli"));

    [Theory]
    [InlineData(KiCadPackaging.Flatpak, "/home/me/.var/app/org.kicad.KiCad/config/kicad")]
    [InlineData(KiCadPackaging.Snap, "/home/me/snap/kicad/current/.config/kicad")]
    [InlineData(KiCadPackaging.Native, null)]
    public void SandboxedKiCad_KeepsItsSettingsInItsOwnFolder(KiCadPackaging packaging, string? expected) =>
        Assert.Equal(expected, KiCadPackages.SettingsFolder(packaging, "/home/me/"));

    [Theory]
    [InlineData(KiCadPackaging.Flatpak, "/home/me/.var/app/org.kicad.KiCad/cache/kicad-mcp-net")]
    [InlineData(KiCadPackaging.Snap, "/home/me/snap/kicad/common/kicad-mcp-net")]
    [InlineData(KiCadPackaging.Native, null)]
    public void SandboxedKiCadCli_WritesItsTemporaryFilesWhereTheSandboxCanReach(KiCadPackaging packaging, string? expected) =>
        Assert.Equal(expected, KiCadPackages.ScratchFolder(packaging, "/home/me"));

    [Theory]
    [InlineData(KiCadPackaging.Flatpak, "/home/me/.var/app/org.kicad.KiCad/cache/tmp/kicad")]
    [InlineData(KiCadPackaging.Snap, null)]
    [InlineData(KiCadPackaging.Native, null)]
    public void AFlatpaksApiSocket_IsInTheAppsCacheFolder(KiCadPackaging packaging, string? expected) =>
        // Seen with KiCad 10.0.9 from Flathub: the sandbox's TMPDIR is /var/tmp, which is the app's cache/tmp.
        Assert.Equal(expected, KiCadPackages.SocketFolder(packaging, "/home/me"));

    [Fact]
    public void TheFlatpaksOwnFiles_AreFoundFromItsLauncher()
    {
        Assert.Equal("/var/lib/flatpak/app/org.kicad.KiCad/current/active/files", KiCadPackages.FlatpakFiles(SystemFlatpak));
        Assert.Equal("/home/me/.local/share/flatpak/app/org.kicad.KiCad/current/active/files", KiCadPackages.FlatpakFiles(UserFlatpak));
        Assert.Null(KiCadPackages.FlatpakFiles("/usr/bin/kicad"));
    }

    [Fact]
    public void FlatpakLaunchers_AreTheSystemThenTheUserInstallation() =>
        Assert.Equal([SystemFlatpak, UserFlatpak], KiCadPackages.FlatpakLaunchers("/home/me"));
}
