using KiCad_MCP_NET.KiCad;
using KiCad_MCP_NET.Schematic;

namespace KiCad_MCP_NET.Tests;

public class NetlistParseTests
{
    private static readonly Netlist Netlist =
        NetlistService.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "netlist", "fixture.net")));

    private static NetlistComponent Component(string reference) => Netlist.Components.Single(c => c.Reference == reference);

    [Fact]
    public void Components_AreReadWithTheirMainProperties()
    {
        Assert.Equal(new[] { "R1", "U1", "R201" }, Netlist.Components.Select(c => c.Reference).ToArray());

        var r1 = Component("R1");
        Assert.Equal("10k", r1.Value);
        Assert.Equal("Resistor_SMD:R_0603_1608Metric", r1.Footprint);
        Assert.Equal("Device:R", r1.LibId);
        Assert.Equal("/", r1.Sheet);
    }

    [Fact]
    public void Fields_KeepValuesAndDropEmptyStandardFields()
    {
        var r1 = Component("R1");
        Assert.Equal("RC0603FR-0710KL", r1.Fields["mpn"]); // field names ignore case
        Assert.Equal("Resistor_SMD:R_0603_1608Metric", r1.Fields["Footprint"]);
        Assert.False(r1.Fields.ContainsKey("Datasheet"));   // empty standard fields are left out
        Assert.False(r1.Fields.ContainsKey("Description"));

        Assert.Equal("http://www.ti.com/lit/ds/symlink/lm358.pdf", Component("U1").Fields["Datasheet"]);
    }

    [Fact]
    public void Flags_ComeFromTheComponentProperties()
    {
        var r1 = Component("R1");
        Assert.True(r1.Dnp);
        Assert.False(r1.ExcludeFromBom);

        var u1 = Component("U1");
        Assert.False(u1.Dnp);
        Assert.True(u1.ExcludeFromBom);
        Assert.True(u1.ExcludeFromBoard);
    }

    [Fact]
    public void AComponentWithFewDetails_GetsSafeDefaults()
    {
        var r201 = Component("R201");
        Assert.Null(r201.Footprint);
        Assert.Null(r201.LibId);
        Assert.Equal("/Amplifier A/", r201.Sheet);
        Assert.Empty(r201.Fields);
    }

    [Fact]
    public void Nets_ListTheirPins()
    {
        var gnd = Netlist.Nets.Single(n => n.Name == "GND");
        Assert.Equal("Power", gnd.NetClass);
        Assert.Equal(2, gnd.Nodes.Count);
        Assert.Equal(new NetlistNode("U1", "4", "V-", "power_in"), gnd.Nodes[1]);
        Assert.Equal(new NetlistNode("R1", "2", null, "passive"), gnd.Nodes[0]);

        var output = Netlist.Nets.Single(n => n.Name == "/Amplifier A/OUT");
        Assert.Null(output.NetClass);
        Assert.Equal("R201", Assert.Single(output.Nodes).Reference);
    }

    [Fact]
    public void AnEmptyExport_GivesNoComponentsOrNets()
    {
        var empty = NetlistService.Parse("(export (version \"E\"))");
        Assert.Empty(empty.Components);
        Assert.Empty(empty.Nets);
    }
}

public class CliResultTests
{
    [Fact]
    public void Notices_KeepProblemsAndDropProgressLines()
    {
        var result = new CliResult(0,
            StdOut: """
                09:12:01: Loading board
                Plotted to 'C:\out\board-F_Cu.gbr'.
                Invalid layer name 'F.Silk'
                Wrote drill files.
                Created file C:\out\board.zip
                Saved report to drc.json
                Done.
                """,
            StdErr: """
                Font 'Arial' not found; substituting for default font.
                12:00:00: Invalid layer name 'F.Silk'
                Some other warning
                """,
            CommandLine: "kicad-cli pcb export gerbers");

        Assert.Equal(new[] { "Invalid layer name 'F.Silk'", "Some other warning" }, result.Notices().ToArray());
    }

    [Fact]
    public void Output_JoinsStdoutAndStderr()
    {
        Assert.Equal("out\nerr", new CliResult(1, "out", "err", "kicad-cli x").Output);
        Assert.Equal("out", new CliResult(0, "out\n", "", "kicad-cli x").Output);
        Assert.Equal("err", new CliResult(1, "", "err", "kicad-cli x").Output);
    }
}
