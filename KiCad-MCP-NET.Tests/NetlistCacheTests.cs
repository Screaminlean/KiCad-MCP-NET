using KiCad_MCP_NET.KiCad;
using KiCad_MCP_NET.Schematic;

namespace KiCad_MCP_NET.Tests;

/// <summary>
/// NetlistService with a fake export in place of kicad-cli: these tests count exports to see when the
/// cached netlist is used and when the schematic is exported again.
/// </summary>
public sealed class NetlistCacheTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly TempDir _temp = new();
    private int _exports;
    private readonly NetlistService _service;

    public NetlistCacheTests() => _service = new NetlistService((_, _, _) =>
    {
        Interlocked.Increment(ref _exports);
        return Task.FromResult(NewNetlist());
    });

    public void Dispose() => _temp.Dispose();

    private static Netlist NewNetlist() => new([], [], DateTime.UtcNow);

    private static string Sheet(string file) =>
        $"""(sheet (at 10 10) (size 20 20) (property "Sheetname" "S" (at 10 9 0)) (property "Sheetfile" "{file}" (at 10 31 0)))""";

    private static string Schematic(params string[] sheetFiles) =>
        $"(kicad_sch (version 20250114) (generator \"eeschema\") {string.Join(" ", sheetFiles.Select(Sheet))})";

    /// <summary>Writes a file and gives it a fixed write time, so tests do not depend on clock resolution.</summary>
    private string Write(string relative, string contents, int minutes = 0)
    {
        var path = _temp.File(relative, contents);
        File.SetLastWriteTimeUtc(path, T0.AddMinutes(minutes));
        return path;
    }

    private KiCadProject Project(string name, params string[] sheetFiles)
    {
        Write($"{name}/{name}.kicad_pro", "{}");
        Write($"{name}/{name}.kicad_sch", Schematic(sheetFiles), minutes: 10);
        var dir = Path.Combine(_temp.Path, name);
        return new KiCadProject(name, dir, Path.Combine(dir, name + ".kicad_pro"));
    }

    private async Task<int> ExportsAfterGet(KiCadProject project)
    {
        await _service.GetAsync(project, CancellationToken.None);
        return _exports;
    }

    [Fact]
    public async Task AnUnchangedProject_IsExportedOnce()
    {
        var p = Project("proj", "power.kicad_sch");
        Write("proj/power.kicad_sch", Schematic());

        var first = await _service.GetAsync(p, CancellationToken.None);
        var second = await _service.GetAsync(p, CancellationToken.None);

        Assert.Equal(1, _exports);
        Assert.Same(first, second);
    }

    [Fact]
    public async Task EditingASubSheet_ExportsAgain()
    {
        var p = Project("proj", "power.kicad_sch");
        Write("proj/power.kicad_sch", Schematic());
        Assert.Equal(1, await ExportsAfterGet(p));

        Write("proj/power.kicad_sch", Schematic() + "\n", minutes: 20);

        Assert.Equal(2, await ExportsAfterGet(p));
    }

    [Fact]
    public async Task DeletingASheetThatIsNotTheNewestFile_ExportsAgain()
    {
        var p = Project("proj", "power.kicad_sch");               // root: T0 + 10 min
        var power = Write("proj/power.kicad_sch", Schematic());   // older: T0
        Assert.Equal(1, await ExportsAfterGet(p));

        File.Delete(power);

        Assert.Equal(2, await ExportsAfterGet(p));
    }

    [Fact]
    public async Task RestoringAnOlderCopyOfASheet_ExportsAgain()
    {
        var p = Project("proj", "power.kicad_sch");
        Write("proj/power.kicad_sch", Schematic("a.kicad_sch"));
        Assert.Equal(1, await ExportsAfterGet(p));

        // Same size, older time: a copy brought back from a backup with its original timestamp.
        Write("proj/power.kicad_sch", Schematic("b.kicad_sch"), minutes: -60);

        Assert.Equal(2, await ExportsAfterGet(p));
    }

    [Fact]
    public async Task ASheetOutsideTheProjectFolder_IsWatched()
    {
        var p = Project("proj", "../common/shared.kicad_sch");
        Write("common/shared.kicad_sch", Schematic());
        Assert.Equal(1, await ExportsAfterGet(p));

        Write("common/shared.kicad_sch", Schematic() + "\n", minutes: 20);

        Assert.Equal(2, await ExportsAfterGet(p));
    }

    [Fact]
    public async Task ANestedSheet_IsFoundRelativeToItsParentSheet()
    {
        var p = Project("proj", "sub/a.kicad_sch");
        Write("proj/sub/a.kicad_sch", Schematic("b.kicad_sch"));
        Write("proj/sub/b.kicad_sch", Schematic());
        Assert.Equal(1, await ExportsAfterGet(p));

        Write("proj/sub/b.kicad_sch", Schematic() + "\n", minutes: 20);

        Assert.Equal(2, await ExportsAfterGet(p));
    }

    [Fact]
    public async Task AddingAMissingSheetFile_ExportsAgain()
    {
        var p = Project("proj", "later.kicad_sch");
        Assert.Equal(1, await ExportsAfterGet(p));

        Write("proj/later.kicad_sch", Schematic());

        Assert.Equal(2, await ExportsAfterGet(p));
    }

    [Fact]
    public async Task ASchematicThatIsNotPartOfTheDesign_IsIgnored()
    {
        var p = Project("proj", "power.kicad_sch");
        Write("proj/power.kicad_sch", Schematic());
        Write("proj/old/unused.kicad_sch", Schematic());
        Assert.Equal(1, await ExportsAfterGet(p));

        Write("proj/old/unused.kicad_sch", Schematic() + "\n", minutes: 20);

        Assert.Equal(1, await ExportsAfterGet(p));
    }

    [Fact]
    public async Task CallsThatArriveTogether_ShareOneExport()
    {
        var p = Project("proj");
        var release = new TaskCompletionSource();
        var exports = 0;
        var service = new NetlistService(async (_, _, _) =>
        {
            Interlocked.Increment(ref exports);
            await release.Task;
            return NewNetlist();
        });

        var calls = Enumerable.Range(0, 5).Select(_ => Task.Run(() => service.GetAsync(p, CancellationToken.None))).ToArray();
        await Task.Delay(100);
        release.SetResult();
        var results = await Task.WhenAll(calls);

        Assert.Equal(1, exports);
        Assert.All(results, r => Assert.Same(results[0], r));
    }

    [Fact]
    public async Task AFailedExport_IsNotCached()
    {
        var p = Project("proj");
        var attempts = 0;
        var service = new NetlistService((_, _, _) =>
            ++attempts == 1 ? throw new InvalidOperationException("kicad-cli failed") : Task.FromResult(NewNetlist()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetAsync(p, CancellationToken.None));
        await service.GetAsync(p, CancellationToken.None);
        await service.GetAsync(p, CancellationToken.None);

        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task OnlyTheMostRecentlyUsedProjects_AreKept()
    {
        var projects = Enumerable.Range(0, NetlistService.MaxCachedProjects + 1).Select(i => Project($"p{i}")).ToList();
        foreach (var p in projects) await _service.GetAsync(p, CancellationToken.None);
        Assert.Equal(projects.Count, _exports);

        // The newest is still cached; the oldest was removed to make room for it.
        Assert.Equal(projects.Count, await ExportsAfterGet(projects[^1]));
        Assert.Equal(projects.Count + 1, await ExportsAfterGet(projects[0]));
    }
}

public sealed class SchematicHierarchyTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string Schematic(params string[] sheetFiles) =>
        "(kicad_sch (version 20250114) " + string.Join(" ", sheetFiles.Select(f =>
            $"""(sheet (property "Sheetname" "S" (at 0 0 0)) (property "Sheetfile" "{f}" (at 0 0 0)))""")) + ")";

    [Fact]
    public void Files_ListsEverySheetOnce_AndStopsAtLoops()
    {
        var root = _temp.File("proj/proj.kicad_sch", Schematic("a.kicad_sch", "a.kicad_sch", "sub/b.kicad_sch"));
        _temp.File("proj/a.kicad_sch", Schematic("proj.kicad_sch"));   // refers back to the root
        _temp.File("proj/sub/b.kicad_sch", Schematic());
        var dir = Path.GetDirectoryName(root)!;

        var files = SchematicHierarchy.Files(root, dir);

        Assert.Equal(
            new[] { "proj.kicad_sch", "a.kicad_sch", Path.Combine("sub", "b.kicad_sch") },
            files.Where(f => f.Exists).Select(f => Path.GetRelativePath(dir, f.Path)).ToArray());
        Assert.Equal(files.Count, files.Select(f => f.Path.ToUpperInvariant()).Distinct().Count());
    }

    [Fact]
    public void ARelativeSheetPath_IsStampedAgainstTheParentSheetAndTheProjectFolder()
    {
        var root = _temp.File("proj/proj.kicad_sch", Schematic("sub/a.kicad_sch"));
        _temp.File("proj/sub/a.kicad_sch", Schematic("b.kicad_sch"));
        var dir = Path.GetDirectoryName(root)!;

        var paths = SchematicHierarchy.Files(root, dir).Select(f => Path.GetRelativePath(dir, f.Path)).ToList();

        Assert.Contains(Path.Combine("sub", "b.kicad_sch"), paths);
        Assert.Contains("b.kicad_sch", paths);
    }

    [Fact]
    public void AnUnreadableSheet_IsStampedButNotFollowed()
    {
        var root = _temp.File("proj/proj.kicad_sch", Schematic("broken.kicad_sch"));
        _temp.File("proj/broken.kicad_sch", "(kicad_sch (sheet (property \"Sheetfile\" \"x.kicad_sch\"");
        var dir = Path.GetDirectoryName(root)!;

        var files = SchematicHierarchy.Files(root, dir);

        Assert.Equal(new[] { "proj.kicad_sch", "broken.kicad_sch" }, files.Select(f => Path.GetFileName(f.Path)).ToArray());
        Assert.All(files, f => Assert.True(f.Exists));
    }
}
