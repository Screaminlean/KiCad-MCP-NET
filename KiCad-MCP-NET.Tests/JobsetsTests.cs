using KiCad_MCP_NET.KiCad;

namespace KiCad_MCP_NET.Tests;

public sealed class JobsetsTests : IDisposable
{
    private const string GerbersJob = "11111111-1111-1111-1111-111111111111";
    private const string DrillJob = "22222222-2222-2222-2222-222222222222";
    private const string FolderOut = "aaaaaaaa-0000-0000-0000-000000000001";
    private const string ArchiveOut = "aaaaaaaa-0000-0000-0000-000000000002";

    /// <summary>A jobset in KiCad 10's format: two jobs, a folder output for both, and a zip of the Gerbers.</summary>
    private static readonly string FabJobset = $$"""
        {
          "jobs": [
            { "id": "{{GerbersJob}}", "type": "pcb_export_gerbers", "description": "Gerbers", "settings": { "output_dir": "gerbers" } },
            { "id": "{{DrillJob}}", "type": "pcb_export_drill", "description": "", "settings": { "output_dir": "drill" } }
          ],
          "meta": { "version": 1 },
          "outputs": [
            { "id": "{{FolderOut}}", "type": "folder", "description": "Fab folder", "only": [],
              "settings": { "output_path": "${KIPRJMOD}/out/fab" } },
            { "id": "{{ArchiveOut}}", "type": "archive", "description": "", "only": [ "{{GerbersJob}}" ],
              "settings": { "output_path": "out\\${PROJECTNAME}-gerbers", "format": "zip" } }
          ]
        }
        """;

    private readonly TempDir _temp = new();
    private readonly KiCadProject _project;

    public JobsetsTests()
    {
        var pro = F("board/board.kicad_pro", "{}");
        _project = new KiCadProject("board", Path.GetDirectoryName(pro)!, pro);
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>Writes a test file and returns its full, normalised path.</summary>
    private string F(string relative, string contents) => Path.GetFullPath(_temp.File(relative, contents));

    private string InProject(string relative) => Path.Combine(_project.Directory, relative);

    // ---- Finding and choosing

    [Fact]
    public void Find_LooksInSubfolders_ButSkipsBackupsBuildFoldersAndOtherProjects()
    {
        F("board/fab.kicad_jobset", "{}");
        F("board/jobsets/assembly.kicad_jobset", "{}");
        F("board/board-backups/old.kicad_jobset", "{}");
        F("board/bin/built.kicad_jobset", "{}");
        F("board/panel/panel.kicad_pro", "{}");
        F("board/panel/panel.kicad_jobset", "{}");

        var names = Jobsets.Find(_project).Select(f => Jobsets.Name(_project, f)).ToArray();

        Assert.Equal(new[] { "fab.kicad_jobset", Path.Combine("jobsets", "assembly.kicad_jobset") }, names);
    }

    [Fact]
    public void Choose_WithNoName_UsesTheOnlyJobset()
    {
        var file = F("board/jobsets/fab.kicad_jobset", "{}");
        Assert.Equal(file, Jobsets.Choose(_project, null));
    }

    [Fact]
    public void Choose_WithNoName_AndNoJobsets_SaysHowToMakeOne()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Jobsets.Choose(_project, null));
        Assert.Contains("File > Jobsets", ex.Message);
    }

    [Fact]
    public void Choose_WithNoName_AndSeveralJobsets_ListsThem()
    {
        F("board/fab.kicad_jobset", "{}");
        F("board/jobsets/assembly.kicad_jobset", "{}");

        var ex = Assert.Throws<InvalidOperationException>(() => Jobsets.Choose(_project, null));

        Assert.Contains("fab.kicad_jobset", ex.Message);
        Assert.Contains(Path.Combine("jobsets", "assembly.kicad_jobset"), ex.Message);
    }

    [Theory]
    [InlineData("jobsets/fab.kicad_jobset")]
    [InlineData("jobsets/fab")]
    [InlineData("fab")]                 // a file name alone finds it in a subfolder
    [InlineData("fab.kicad_jobset")]
    public void Choose_FindsAJobsetByPathOrName(string name)
    {
        var file = F("board/jobsets/fab.kicad_jobset", "{}");
        F("board/other.kicad_jobset", "{}");

        Assert.Equal(file, Jobsets.Choose(_project, name));
    }

    [Fact]
    public void Choose_AnAbsolutePath_IsUsedAsGiven()
    {
        var file = F("shared/team.kicad_jobset", "{}");
        Assert.Equal(file, Jobsets.Choose(_project, file));
    }

    [Fact]
    public void Choose_AnUnknownName_ListsTheJobsets()
    {
        F("board/fab.kicad_jobset", "{}");
        var ex = Assert.Throws<InvalidOperationException>(() => Jobsets.Choose(_project, "nope"));
        Assert.Contains("fab.kicad_jobset", ex.Message);
    }

    [Fact]
    public void Choose_AFileNameInSeveralSubfolders_IsAmbiguous()
    {
        F("board/a/fab.kicad_jobset", "{}");
        F("board/b/fab.kicad_jobset", "{}");

        var ex = Assert.Throws<InvalidOperationException>(() => Jobsets.Choose(_project, "fab"));

        Assert.Contains(Path.Combine("a", "fab.kicad_jobset"), ex.Message);
        Assert.Contains(Path.Combine("b", "fab.kicad_jobset"), ex.Message);
    }

    // ---- Reading

    [Fact]
    public void Read_GivesTheOutputs_WithTheirJobsAndResolvedPaths()
    {
        var js = Jobsets.Read(F("board/fab.kicad_jobset", FabJobset), _project);

        Assert.Equal(2, js.Jobs.Count);
        Assert.Equal(2, js.Outputs.Count);

        var folder = js.Outputs[0];
        Assert.Equal((FolderOut, "folder", "Fab folder"), (folder.Id, folder.Type, folder.Description));
        Assert.Equal(InProject(Path.Combine("out", "fab")), folder.ResolvedPath);
        Assert.Equal(new[] { GerbersJob, DrillJob }, folder.Jobs.Select(j => j.Id).ToArray()); // empty "only": every job

        var archive = js.Outputs[1];
        Assert.Equal("Archive", archive.Description);       // KiCad's default when none is saved
        Assert.Null(archive.SavedDescription);
        Assert.Equal(InProject(Path.Combine("out", "board-gerbers.zip")), archive.ResolvedPath);
        Assert.Equal(new[] { GerbersJob }, archive.Jobs.Select(j => j.Id).ToArray());

        Assert.Null(js.Jobs[1].Description);                 // empty description
    }

    [Fact]
    public void Read_InvalidJson_NamesTheFile()
    {
        var file = F("board/bad.kicad_jobset", "{ \"jobs\": [");
        var ex = Assert.Throws<InvalidOperationException>(() => Jobsets.Read(file, _project));
        Assert.Contains(file, ex.Message);
    }

    [Fact]
    public void Read_AJobsetWithNothingInIt_HasNoJobsOrOutputs()
    {
        var js = Jobsets.Read(F("board/empty.kicad_jobset", "{}"), _project);
        Assert.Empty(js.Jobs);
        Assert.Empty(js.Outputs);
    }

    // ---- Selecting an output

    [Fact]
    public void Select_WithNoOutput_GivesThemAll()
    {
        var js = Jobsets.Read(F("board/fab.kicad_jobset", FabJobset), _project);
        Assert.Equal(2, Jobsets.Select(js, null).Count);
    }

    [Theory]
    [InlineData(FolderOut, FolderOut)]
    [InlineData("Fab folder", FolderOut)]    // the saved description
    [InlineData(ArchiveOut, ArchiveOut)]
    public void Select_MatchesAnIdOrASavedDescription(string output, string expectedId)
    {
        var js = Jobsets.Read(F("board/fab.kicad_jobset", FabJobset), _project);
        Assert.Equal(expectedId, Assert.Single(Jobsets.Select(js, output)).Id);
    }

    [Theory]
    [InlineData("Archive")]    // only KiCad's default description, not saved: kicad-cli would not match it
    [InlineData("nope")]
    public void Select_AnUnknownOutput_ListsTheOutputs(string output)
    {
        var js = Jobsets.Read(F("board/fab.kicad_jobset", FabJobset), _project);

        var ex = Assert.Throws<InvalidOperationException>(() => Jobsets.Select(js, output));

        Assert.Contains(FolderOut, ex.Message);
        Assert.Contains(ArchiveOut, ex.Message);
    }

    [Fact]
    public void Select_ADescriptionSharedByTwoOutputs_IsAmbiguous()
    {
        var js = Jobsets.Read(F("board/fab.kicad_jobset", FabJobset.Replace("\"description\": \"\", \"only\"", "\"description\": \"Fab folder\", \"only\"")), _project);

        var ex = Assert.Throws<InvalidOperationException>(() => Jobsets.Select(js, "Fab folder"));

        Assert.Contains("Several outputs", ex.Message);
    }

    // ---- Output paths

    [Fact]
    public void ResolveOutputPath_FollowsKiCadsRules()
    {
        Assert.Equal(InProject("fab"), Jobsets.ResolveOutputPath("fab", _project));
        Assert.Equal(InProject(Path.Combine("out", "fab")), Jobsets.ResolveOutputPath("out\\fab", _project));
        Assert.Equal(InProject(Path.Combine("out", "board")), Jobsets.ResolveOutputPath("${KIPRJMOD}/out/${PROJECTNAME}", _project));

        var absolute = Path.Combine(_temp.Path, "elsewhere");
        Assert.Equal(absolute, Jobsets.ResolveOutputPath(absolute, _project));
    }

    [Fact]
    public void ResolveOutputPath_UsesEnvironmentVariables_AndGivesUpOnUnknownOnes()
    {
        var name = "KICAD_MCP_NET_TEST_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(name, _temp.Path);
        try
        {
            Assert.Equal(Path.Combine(_temp.Path, "out"), Jobsets.ResolveOutputPath($"${{{name}}}/out", _project));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }

        Assert.Null(Jobsets.ResolveOutputPath("${SOME_PROJECT_TEXT_VARIABLE}/out", _project));
    }

    // ---- Files written

    [Fact]
    public void FilesWrittenSince_ListsOnlyNewFilesInAFolderOutput()
    {
        var since = DateTime.UtcNow.AddMinutes(-5);
        var old = F("board/out/fab/old.gbr", "");
        File.SetLastWriteTimeUtc(old, since.AddHours(-1));
        var top = F("board/out/fab/board-F_Cu.gtl", "");
        var nested = F("board/out/fab/drill/board.drl", "");
        var output = new JobsetOutput(FolderOut, "folder", "Fab folder", "Fab folder", "out/fab", InProject(Path.Combine("out", "fab")), []);

        var files = Jobsets.FilesWrittenSince(output, since);

        Assert.Equal(new[] { top, nested }.Order(StringComparer.OrdinalIgnoreCase).ToArray(), files.ToArray());
    }

    [Fact]
    public void FilesWrittenSince_GivesTheArchiveIfItWasWritten()
    {
        var zip = F("board/out/board-gerbers.zip", "zip");
        var output = new JobsetOutput(ArchiveOut, "archive", "Archive", null, "out/board-gerbers", zip, []);

        Assert.Equal(new[] { zip }, Jobsets.FilesWrittenSince(output, DateTime.UtcNow.AddMinutes(-5)).ToArray());
        Assert.Empty(Jobsets.FilesWrittenSince(output, DateTime.UtcNow.AddMinutes(5)));
    }

    [Fact]
    public void FilesWrittenSince_AnOutputThatWroteNothing_IsEmpty()
    {
        var output = new JobsetOutput(FolderOut, "folder", "Fab folder", null, "missing", InProject("missing"), []);
        Assert.Empty(Jobsets.FilesWrittenSince(output, DateTime.UtcNow.AddMinutes(-5)));
        Assert.Empty(Jobsets.FilesWrittenSince(output with { ResolvedPath = null }, DateTime.UtcNow.AddMinutes(-5)));
    }

    // ---- Log

    [Fact]
    public void CleanLog_DropsColourCodesAndTemporaryFileLines()
    {
        const string log =
            "| Running job 1: Gerbers\r\n" +
            "Plotted to 'C:\\Temp\\0b2f\\board-F_Cu.gtl'.\r\n" +
            "Created file 'C:\\Temp\\0b2f\\drill\\board.drl'\r\n" +
            "\u001B[32;1mJob successful\u001B[0m\r\n\r\n\r\n\r\n" +
            "\u001B[33;1m1 jobs succeeded, 0 job failed\u001B[0m\r\n" +
            "11:10:02: Font 'Ubuntu' not found; substituting 'Verdana Bold'.\r\n";

        Assert.Equal(
            "| Running job 1: Gerbers\nJob successful\n\n1 jobs succeeded, 0 job failed\n" +
            "11:10:02: Font 'Ubuntu' not found; substituting 'Verdana Bold'.",
            Jobsets.CleanLog(log));
    }
}
