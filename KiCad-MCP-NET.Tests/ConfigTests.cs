using System.Reflection;
using System.Text.Json.Nodes;
using KiCad_MCP_NET.Config;
using KiCad_MCP_NET.Ipc;
using KiCad_MCP_NET.KiCad;
using KiCad_MCP_NET.Tools;
using ModelContextProtocol;
using static KiCad_MCP_NET.Tests.ConfigEnvironment;

namespace KiCad_MCP_NET.Tests;

[Collection(ConfigEnvironment.Name)]
public sealed class ConfigStoreTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void TheFirstLoad_CreatesTheConfigFile()
    {
        var home = Path.Combine(_temp.Path, "home");
        var store = Store(home);

        var config = store.Load();

        Assert.True(File.Exists(Path.Combine(home, "config.json")));
        Assert.Equal(Path.Combine(home, "config.json"), store.ConfigPath);
        Assert.True(config.AutoLaunch);
        Assert.Equal("fab", config.FabOutputFolder);
    }

    [Fact]
    public void ARelativeHome_IsMadeAbsolute()
    {
        var store = Store("relative-home");
        Assert.True(Path.IsPathFullyQualified(store.ConfigDirectory));
        Assert.Equal(Path.GetFullPath("relative-home"), store.ConfigDirectory);
    }

    [Fact]
    public void HandEdits_AreReadOnTheNextLoad_IncludingCommentsAndTrailingCommas()
    {
        var home = _temp.Dir("home");
        var store = Store(home, """{ "autoLaunch": true }""");
        Assert.True(store.Load().AutoLaunch);

        File.WriteAllText(store.ConfigPath, """
            {
              // edited by hand
              "autoLaunch": false,
              "launchTimeoutSeconds": 30,
            }
            """);

        var config = store.Load();
        Assert.False(config.AutoLaunch);
        Assert.Equal(30, config.LaunchTimeoutSeconds);
        Assert.Empty(config.ProjectsFolders);
    }

    [Fact]
    public void InvalidJson_GivesAnErrorNamingTheFile()
    {
        var store = Store(_temp.Dir("home"), "{ not json");
        var ex = Assert.Throws<InvalidOperationException>(() => store.Load());
        Assert.Contains(store.ConfigPath, ex.Message);
    }

    [Fact]
    public void Save_WritesTheFileAndLeavesNoTemporaryFile()
    {
        var store = Store(_temp.Dir("home"), "{}");
        var config = store.Load();
        config.FabOutputFolder = "out";

        store.Save(config);

        Assert.Equal("out", store.Load().FabOutputFolder);
        Assert.Equal(new[] { "config.json" }, Directory.GetFiles(store.ConfigDirectory).Select(f => Path.GetFileName(f)).ToArray());
    }

    // An editor saving config.json at the same moment as a tool call: the server waits briefly for it.

    [Fact]
    public async Task Load_WaitsForAFileThatIsBrieflyLocked()
    {
        var store = Store(_temp.Dir("home"), """{ "launchTimeoutSeconds": 42 }""");
        var held = LockFor(store.ConfigPath, TimeSpan.FromMilliseconds(150));

        Assert.Equal(42, store.Load().LaunchTimeoutSeconds);
        await held;
    }

    [Fact]
    public async Task Load_WaitsForAFileThatIsHalfWritten()
    {
        var store = Store(_temp.Dir("home"), """{ "launchTimeoutSeconds": 4""");
        var finished = Task.Run(async () =>
        {
            await Task.Delay(150);
            File.WriteAllText(store.ConfigPath, """{ "launchTimeoutSeconds": 42 }""");
        });

        Assert.Equal(42, store.Load().LaunchTimeoutSeconds);
        await finished;
    }

    [Fact]
    public void Load_ReportsAFileThatStaysLocked()
    {
        var store = Store(_temp.Dir("home"), "{}");
        using (new FileStream(store.ConfigPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var ex = Assert.Throws<InvalidOperationException>(() => store.Load());
            Assert.Contains(store.ConfigPath, ex.Message);
        }
    }

    [Fact]
    public async Task Save_WaitsForAFileThatIsBrieflyLocked()
    {
        var store = Store(_temp.Dir("home"), "{}");
        var config = store.Load();
        config.FabOutputFolder = "out";
        var held = LockFor(store.ConfigPath, TimeSpan.FromMilliseconds(150));

        store.Save(config);
        await held;

        Assert.Equal("out", store.Load().FabOutputFolder);
    }

    // On Linux and macOS a file can be replaced while another program has it open, so saving succeeds there.
    [WindowsFact("only Windows stops a file from being replaced while another program has it open.")]
    public void Save_ReportsAFileThatStaysLocked_AndLeavesNoTemporaryFile()
    {
        var store = Store(_temp.Dir("home"), "{}");
        var config = store.Load();
        config.FabOutputFolder = "out";

        using (new FileStream(store.ConfigPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var ex = Assert.Throws<InvalidOperationException>(() => store.Save(config));
            Assert.Contains("another program has it open", ex.Message);
        }

        Assert.Equal("fab", store.Load().FabOutputFolder);
        Assert.Equal(new[] { "config.json" }, Directory.GetFiles(store.ConfigDirectory).Select(f => Path.GetFileName(f)).ToArray());
    }

    [UnixFact("Windows stops a file from being replaced while another program has it open.")]
    public void Save_ReplacesAFileThatAnotherProgramHasOpen()
    {
        var store = Store(_temp.Dir("home"), "{}");
        var config = store.Load();
        config.FabOutputFolder = "out";

        using (new FileStream(store.ConfigPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            store.Save(config);

        Assert.Equal("out", store.Load().FabOutputFolder);
        Assert.Equal(new[] { "config.json" }, Directory.GetFiles(store.ConfigDirectory).Select(f => Path.GetFileName(f)).ToArray());
    }

    /// <summary>Opens the file with no sharing now, and closes it after <paramref name="duration"/>.</summary>
    private static Task LockFor(string path, TimeSpan duration)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        return Task.Run(async () =>
        {
            await Task.Delay(duration);
            await stream.DisposeAsync();
        });
    }
}

[Collection(ConfigEnvironment.Name)]
public sealed class SetConfigToolTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly ConfigStore _store;
    private readonly SetupTools _tools;

    public SetConfigToolTests()
    {
        _store = Store(_temp.Dir("home"), "{}");
        var install = new KiCadInstall(_store);
        var launcher = new KiCadLauncher(install);
        _tools = new SetupTools(_store, install, new ProjectLocator(_store), launcher,
            new KiCadSession(new KiCadApiClient(_store, install), launcher, _store));
    }

    public void Dispose() => _temp.Dispose();

    private Task<string> Set(string[]? projectsFolders = null, string? addProjectsFolder = null, string? removeProjectsFolder = null,
        bool? autoLaunch = null, int? launchTimeoutSeconds = null, string? apiSocket = null, string? fabOutputFolder = null) =>
        _tools.SetConfig(projectsFolders, addProjectsFolder, removeProjectsFolder, autoLaunch, launchTimeoutSeconds, apiSocket, fabOutputFolder);

    private JsonNode SavedFile() => JsonNode.Parse(File.ReadAllText(_store.ConfigPath))!;

    [Fact]
    public void TheExecutableAndLibraryPaths_CannotBeSetThroughTheTool()
    {
        // The server runs or loads these files, so only the user may change them, by editing config.json.
        var parameters = typeof(SetupTools).GetMethod(nameof(SetupTools.SetConfig))!.GetParameters().Select(p => p.Name).ToArray();
        Assert.DoesNotContain(parameters, p => p!.Contains("exe", StringComparison.OrdinalIgnoreCase)
                                                || p.Contains("cli", StringComparison.OrdinalIgnoreCase)
                                                || p.Contains("nng", StringComparison.OrdinalIgnoreCase)
                                                || p.Contains("lib", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SetConfig_KeepsAnNngLibraryTheUserSet()
    {
        File.WriteAllText(_store.ConfigPath, """{ "nngLibrary": "/opt/nng/libnng.so.1" }""");
        await Set(autoLaunch: false);
        Assert.Equal("/opt/nng/libnng.so.1", (string?)SavedFile()["nngLibrary"]);
    }

    [Theory]
    [InlineData("tcp://10.0.0.5:5555")]
    [InlineData("ws://example.com/api")]
    [InlineData("inproc://kicad")]
    [InlineData("C:\\temp\\kicad\\api.sock")]
    public async Task ANonLocalApiSocket_IsRefused(string socket)
    {
        var ex = await Assert.ThrowsAsync<McpException>(() => Set(apiSocket: socket));
        Assert.Contains("ipc://", ex.Message);
        Assert.Null(_store.Load().ApiSocket);
    }

    [Fact]
    public async Task AnIpcSocket_IsSaved_AndAnEmptyStringClearsIt()
    {
        await Set(apiSocket: "IPC://C:/temp/kicad/api.sock");
        Assert.Equal("IPC://C:/temp/kicad/api.sock", _store.Load().ApiSocket);

        await Set(apiSocket: "");
        Assert.Null(_store.Load().ApiSocket);
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(45, 45)]
    [InlineData(100_000, 600)]
    public async Task TheLaunchTimeout_IsKeptWithinLimits(int requested, int saved)
    {
        await Set(launchTimeoutSeconds: requested);
        Assert.Equal(saved, _store.Load().LaunchTimeoutSeconds);
    }

    [Fact]
    public async Task ProjectsFolders_CanBeAddedReplacedAndRemoved()
    {
        var a = _temp.Dir("a");
        var b = _temp.Dir("b");

        await Set(addProjectsFolder: a);
        await Set(addProjectsFolder: a + Path.DirectorySeparatorChar); // already there
        Assert.Equal(new[] { a }, _store.Load().ProjectsFolders.ToArray());

        await Set(projectsFolders: [a, b, b]);
        Assert.Equal(new[] { a, b }, _store.Load().ProjectsFolders.ToArray());

        await Set(removeProjectsFolder: a + Path.DirectorySeparatorChar);
        Assert.Equal(new[] { b }, _store.Load().ProjectsFolders.ToArray());
    }

    [Fact]
    public async Task AMissingProjectsFolder_IsRefused()
    {
        var missing = Path.Combine(_temp.Path, "missing");
        var ex = await Assert.ThrowsAsync<McpException>(() => Set(addProjectsFolder: missing));
        Assert.Contains("does not exist", ex.Message);
        Assert.Empty(_store.Load().ProjectsFolders);
    }

    [Fact]
    public async Task OnlyTheArgumentsGiven_AreChanged()
    {
        File.WriteAllText(_store.ConfigPath, """{ "kicadExe": "C:\\KiCad\\bin\\kicad.exe", "autoLaunch": true, "fabOutputFolder": "gerbers" }""");

        await Set(autoLaunch: false);

        var saved = SavedFile();
        Assert.Equal("C:\\KiCad\\bin\\kicad.exe", (string?)saved["kicadExe"]);
        Assert.False((bool)saved["autoLaunch"]!);
        Assert.Equal("gerbers", (string?)saved["fabOutputFolder"]);
    }

    [Fact]
    public async Task AnEmptyFabOutputFolder_ResetsToTheDefault()
    {
        await Set(fabOutputFolder: "out");
        await Set(fabOutputFolder: "");
        Assert.Equal("fab", _store.Load().FabOutputFolder);
    }
}
