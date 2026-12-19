using KiCad_MCP_NET.KiCad;
using static KiCad_MCP_NET.Tests.ConfigEnvironment;

namespace KiCad_MCP_NET.Tests;

[Collection(ConfigEnvironment.Name)]
public sealed class ProjectLocatorTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly string _projects;
    private readonly ProjectLocator _locator;

    public ProjectLocatorTests()
    {
        _projects = _temp.Dir("projects");
        _temp.File("projects/alpha/alpha.kicad_pro", "{}");
        _temp.File("projects/alpha/alpha.kicad_pcb", "(kicad_pcb)");
        _temp.File("projects/alpha/alpha.kicad_sch", "(kicad_sch)");
        _temp.File("projects/alpha/power.kicad_sch", "(kicad_sch)");
        _temp.File("projects/clients/acme/twin/twin.kicad_pro", "{}");
        _temp.File("projects/archive/twin/twin.kicad_pro", "{}");
        _temp.File("projects/pair/one.kicad_pro", "{}");
        _temp.File("projects/pair/two.kicad_pro", "{}");
        _temp.File("projects/build/bin/hidden/hidden.kicad_pro", "{}");
        _temp.File("projects/alpha/alpha-backups/old/old.kicad_pro", "{}");
        _temp.File("projects/a/b/c/d/e/f/g/deep.kicad_pro", "{}");
        _temp.File("elsewhere/outside/outside.kicad_pro", "{}");

        var store = Store(_temp.Dir("home"), $$"""{ "projectsFolders": [ {{Json(_projects)}} ] }""");
        _locator = new ProjectLocator(store);
    }

    public void Dispose() => _temp.Dispose();

    private string P(string relative) => Path.Combine(_temp.Path, relative.Replace('/', Path.DirectorySeparatorChar));

    [Fact]
    public void ABareName_FindsTheProjectInTheProjectsFolders()
    {
        var project = _locator.Resolve("alpha");

        Assert.Equal("alpha", project.Name);
        Assert.Equal(P("projects/alpha/alpha.kicad_pro"), project.ProjectFile);
        Assert.Equal(P("projects/alpha/alpha.kicad_pcb"), project.RequireBoard());
        Assert.Equal(P("projects/alpha/alpha.kicad_sch"), project.RequireSchematic());
    }

    [Fact]
    public void AnAmbiguousName_ListsTheCandidates()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => _locator.Resolve("twin"));
        Assert.Contains("several projects", ex.Message);
        Assert.Contains(P("projects/clients/acme/twin/twin.kicad_pro"), ex.Message);
        Assert.Contains(P("projects/archive/twin/twin.kicad_pro"), ex.Message);
    }

    [Fact]
    public void AnUnknownName_SaysWhereItLooked()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => _locator.Resolve("nope"));
        Assert.Contains(_projects, ex.Message);
    }

    [Theory]
    [InlineData("projects/alpha")]
    [InlineData("projects/alpha/alpha.kicad_pro")]
    [InlineData("projects/alpha/alpha.kicad_pcb")]
    [InlineData("projects/alpha/power.kicad_sch")] // a sub-sheet: the folder's only project
    public void APath_ResolvesToItsProject(string relative)
    {
        Assert.Equal(P("projects/alpha/alpha.kicad_pro"), _locator.Resolve(P(relative)).ProjectFile);
    }

    [Fact]
    public void APathOutsideTheProjectsFolders_StillWorks()
    {
        Assert.Equal("outside", _locator.Resolve(P("elsewhere/outside")).Name);
    }

    [Fact]
    public void AFolderWithSeveralProjects_AsksWhichOne()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => _locator.Resolve(P("projects/pair")));
        Assert.Contains("one.kicad_pro", ex.Message);
        Assert.Contains("two.kicad_pro", ex.Message);
    }

    [Fact]
    public void AFileThatIsNotAKiCadFile_IsRefused()
    {
        var file = _temp.File("projects/alpha/notes.txt", "hi");
        Assert.Throws<InvalidOperationException>(() => _locator.Resolve(file));
    }

    [Fact]
    public void FindAll_SkipsBuildBackupAndTooDeepFolders()
    {
        var names = _locator.FindAll().Select(p => p.Name).ToArray();

        Assert.Equal(new[] { "alpha", "one", "twin", "twin", "two" }, names);
    }

    [Fact]
    public void Variants_AreReadFromTheProjectFile()
    {
        var dir = _temp.CopyFixture("schematic");
        var project = _locator.Resolve(dir);

        Assert.Equal(new[] { "Lite", "Full" }, project.Variants().ToArray());
        Assert.Empty(_locator.Resolve("alpha").Variants()); // "{}" has no variants
    }

    [Fact]
    public void MissingBoardOrSchematic_GivesAClearError()
    {
        var project = _locator.Resolve(P("projects/pair/one.kicad_pro"));
        Assert.Contains("no board file", Assert.Throws<InvalidOperationException>(project.RequireBoard).Message);
        Assert.Contains("no root schematic", Assert.Throws<InvalidOperationException>(project.RequireSchematic).Message);
    }
}
