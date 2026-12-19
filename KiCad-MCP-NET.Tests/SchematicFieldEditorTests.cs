using KiCad_MCP_NET.KiCad;
using KiCad_MCP_NET.Schematic;
using KiCad_MCP_NET.SExpr;

namespace KiCad_MCP_NET.Tests;

/// <summary>
/// The field editor rewrites .kicad_sch files directly, so these tests check that it changes only what it
/// should and leaves every other byte as KiCad wrote it. The fixture is Fixtures/schematic: R1 (with hidden
/// fields), U1 (two units), C1 (only visible fields), and R201/R301 in sub.kicad_sch, a sheet used twice.
/// </summary>
public sealed class SchematicFieldEditorTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly KiCadProject _project;
    private readonly string _root;
    private readonly string _sub;

    public SchematicFieldEditorTests()
    {
        var dir = _temp.CopyFixture("schematic");
        _project = new KiCadProject("fixture", dir, Path.Combine(dir, "fixture.kicad_pro"));
        _root = Path.Combine(dir, "fixture.kicad_sch");
        _sub = Path.Combine(dir, "sub.kicad_sch");
    }

    public void Dispose() => _temp.Dispose();

    private FieldEditResult Set(string[] refs, string field, string value, bool visible = false, bool dryRun = false, bool kicadRunning = false) =>
        SchematicFieldEditor.SetField(_project, refs, field, value, visible, dryRun, kicadRunning);

    private static SNode Symbol(string file, string reference, int unit = 1) =>
        SNode.Parse(File.ReadAllText(file)).Children("symbol")
            .First(s => s.Children("property").Any(p => p.Arg(1) == "Reference" && p.Arg(2) == reference)
                        && (s.Get("unit") ?? "1") == unit.ToString());

    private static SNode? Property(SNode symbol, string name) =>
        symbol.Children("property").FirstOrDefault(p => p.Arg(1) == name);

    [Fact]
    public void ChangingAValue_ReplacesOnlyThatString()
    {
        var before = File.ReadAllText(_root);

        var result = Set(["R1"], "Value", "4k7");

        var change = Assert.Single(result.Changes);
        Assert.Equal(("R1", "10k", "4k7", false), (change.Reference, change.OldValue, change.NewValue, change.Added));
        Assert.Equal(before.Replace("\"10k\"", "\"4k7\""), File.ReadAllText(_root));
    }

    [Fact]
    public void FieldNamesMatchIgnoringCase_AndKeepTheirOriginalSpelling()
    {
        var result = Set(["r1"], "value", "22k");

        Assert.Equal("Value", Assert.Single(result.Changes).Field);
        Assert.Equal("22k", Property(Symbol(_root, "R1"), "Value")!.Arg(2));
    }

    [Fact]
    public void AddingAField_InsertsOneHiddenBlockAfterTheLastProperty()
    {
        var before = File.ReadAllText(_root);

        var change = Assert.Single(Set(["R1"], "MPN", "RC0603FR-0710KL").Changes);

        Assert.True(change.Added);
        var after = File.ReadAllText(_root);
        var mpn = Property(Symbol(_root, "R1"), "MPN")!;
        Assert.Equal("RC0603FR-0710KL", mpn.Arg(2));
        Assert.NotNull(mpn.Child("hide"));
        Assert.Equal("(at 100 50 0)", after[mpn.Child("at")!.Start..mpn.Child("at")!.End]); // copied from the hidden Datasheet field

        // Everything else is untouched: removing the inserted line block gives back the original file.
        var lineStart = after.LastIndexOf('\n', mpn.Start);
        Assert.Equal(before, after.Remove(lineStart, mpn.End - lineStart));

        // The new block sits right after the Datasheet property, with the same indentation.
        var properties = Symbol(_root, "R1").Children("property").Select(p => p.Arg(1)!).ToArray();
        Assert.Equal(new[] { "Reference", "Value", "Footprint", "Datasheet", "MPN" }, properties);
        Assert.Equal("\n\t\t(property \"MPN\"", after[lineStart..(mpn.Start + 15)]);
    }

    [Fact]
    public void AddingAVisibleField_CopiesTheHiddenTemplateWithoutItsHideLine()
    {
        Set(["R1"], "MPN", "X", visible: true);

        var mpn = Property(Symbol(_root, "R1"), "MPN")!;
        Assert.Null(mpn.Child("hide"));
        Assert.NotNull(mpn.Child("effects"));
    }

    [Fact]
    public void AddingAField_ToASymbolWithOnlyVisibleFields_HidesTheNewOne()
    {
        // C1 has no hidden property to copy, so the editor copies a visible one and adds (hide yes) itself.
        Set(["C1"], "MPN", "GRM155R71C104KA88D");

        var c1 = Symbol(_root, "C1");
        var mpn = Property(c1, "MPN")!;
        Assert.NotNull(mpn.Child("hide"));
        Assert.Null(Property(c1, "Value")!.Child("hide"));
        var text = File.ReadAllText(_root);
        Assert.Contains("(at 162 51 0)\n\t\t\t(hide yes)\n\t\t\t(effects", text[mpn.Start..mpn.End]);
    }

    [Fact]
    public void EveryUnitOfAPart_IsChanged()
    {
        var result = Set(["U1"], "Value", "LM2904");

        Assert.Equal(new[] { 1, 2 }, result.Changes.Select(c => c.Unit).Order().ToArray());
        Assert.Equal("LM2904", Property(Symbol(_root, "U1", unit: 1), "Value")!.Arg(2));
        Assert.Equal("LM2904", Property(Symbol(_root, "U1", unit: 2), "Value")!.Arg(2));
    }

    [Fact]
    public void ASheetUsedTwice_ReportsTheOtherReferencesThatShareTheChange()
    {
        var change = Assert.Single(Set(["R301"], "Value", "10k").Changes);

        Assert.Equal("sub.kicad_sch", change.File);
        Assert.Equal("R301", change.Reference);
        Assert.Equal(new[] { "R201" }, change.SharedWith!);
        Assert.Equal("10k", Property(Symbol(_sub, "R201"), "Value")!.Arg(2));
    }

    [Fact]
    public void SpecialCharacters_AreEscapedAndReadBack()
    {
        const string value = "say \"hi\" \\ µΩ";
        Set(["R1"], "Note", value);
        Assert.Equal(value, Property(Symbol(_root, "R1"), "Note")!.Arg(2));
    }

    [Fact]
    public void SettingTheSameValue_ChangesNothing()
    {
        var before = File.ReadAllBytes(_root);
        var stamp = File.GetLastWriteTimeUtc(_root);

        var result = Set(["R1"], "Value", "10k");

        Assert.Empty(result.Changes);
        Assert.Equal(before, File.ReadAllBytes(_root));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(_root));
    }

    [Fact]
    public void DryRun_ReportsChangesButWritesNothing()
    {
        var before = File.ReadAllBytes(_root);

        var result = Set(["R1", "C1"], "MPN", "X", dryRun: true);

        Assert.True(result.DryRun);
        Assert.Equal(2, result.Changes.Count);
        Assert.Equal(before, File.ReadAllBytes(_root));
    }

    [Fact]
    public void UnknownReferences_AreListedAsNotFound()
    {
        var result = Set(["R1", "R99", "C77"], "Value", "1k");

        Assert.Single(result.Changes);
        Assert.Equal(new[] { "C77", "R99" }, result.NotFound);
    }

    [Fact]
    public void TheReferenceField_CannotBeChanged()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Set(["R1"], "reference", "R2"));
        Assert.Contains("annotate", ex.Message);
    }

    [Theory]
    [InlineData(true, "open in KiCad")]
    [InlineData(false, "lock files")]
    public void ALockedSchematic_IsRefused_WithAMessageThatFitsTheSituation(bool kicadRunning, string message)
    {
        var lockFile = Path.Combine(_project.Directory, "~sub.kicad_sch.lck");
        File.WriteAllText(lockFile, "{}");
        var before = File.ReadAllBytes(_root);

        var ex = Assert.Throws<InvalidOperationException>(() => Set(["R1"], "Value", "1k", kicadRunning: kicadRunning));

        Assert.Contains(message, ex.Message);
        Assert.Contains("sub.kicad_sch", ex.Message);
        if (!kicadRunning) Assert.Contains(lockFile, ex.Message);
        Assert.Equal(before, File.ReadAllBytes(_root)); // nothing written, even to unlocked files
    }

    // ---- Schematics with CRLF line endings ----
    // KiCad writes LF, but Git's autocrlf setting checks the files out with CRLF on Windows. KiCad reads
    // either, and an edit must keep the file's own line ending instead of mixing in LF-only lines.

    private void ConvertFixtureToCrlf()
    {
        foreach (var file in new[] { _root, _sub })
            File.WriteAllText(file, File.ReadAllText(file).Replace("\n", "\r\n"));
    }

    private static void AssertOnlyCrlf(string file)
    {
        var text = File.ReadAllText(file);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n') Assert.True(i > 0 && text[i - 1] == '\r', $"LF without CR at offset {i} in {Path.GetFileName(file)}");
            if (text[i] == '\r') Assert.True(i + 1 < text.Length && text[i + 1] == '\n', $"CR without LF at offset {i} in {Path.GetFileName(file)}");
        }
    }

    [Theory]
    [InlineData("R1", false)] // hidden template, new field hidden
    [InlineData("R1", true)]  // hidden template, its (hide yes) line removed
    [InlineData("C1", false)] // visible template, (hide yes) line added
    public void AddingAField_ToACrlfSchematic_KeepsCrlfLineEndings(string reference, bool visible)
    {
        ConvertFixtureToCrlf();

        Set([reference], "MPN", "X", visible: visible);

        AssertOnlyCrlf(_root);
        var mpn = Property(Symbol(_root, reference), "MPN")!;
        Assert.Equal("X", mpn.Arg(2));
        Assert.Equal(!visible, mpn.Child("hide") is not null);
    }

    [Fact]
    public void ChangingAValue_InACrlfSchematic_ReplacesOnlyThatString()
    {
        ConvertFixtureToCrlf();
        var before = File.ReadAllText(_sub);

        Set(["R201"], "Value", "1k");

        Assert.Equal(before.Replace("\"4k7\"", "\"1k\""), File.ReadAllText(_sub));
    }

    [Fact]
    public void NoTemporaryFilesAreLeftBehind()
    {
        Set(["R1", "R201"], "MPN", "X");
        Assert.Equal(new[] { "fixture.kicad_pro", "fixture.kicad_sch", "sub.kicad_sch" },
            Directory.GetFiles(_project.Directory).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray());
    }
}
