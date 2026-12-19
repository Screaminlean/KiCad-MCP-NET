using System.ComponentModel;
using System.Text.RegularExpressions;
using KiCad_MCP_NET.KiCad;
using KiCad_MCP_NET.Schematic;
using ModelContextProtocol.Server;

namespace KiCad_MCP_NET.Tools;

/// <summary>
/// Schematic tools. KiCad 10's IPC API has no schematic commands, so these read the saved schematic
/// (through a kicad-cli netlist export) and edit the .kicad_sch files directly.
/// </summary>
[McpServerToolType]
public sealed class SchematicTools(ProjectLocator locator, NetlistService netlists, KiCadLauncher launcher)
{
    [McpServerTool(Name = "kicad_list_components", ReadOnly = true, Idempotent = true)]
    [Description("Lists the schematic's components (all sheets): reference, value, footprint, library symbol, sheet, " +
                 "DNP/BOM flags and all fields (MPN, manufacturer, ...). Reads the saved schematic.")]
    public Task<string> ListComponents(
        [Description("Project name, folder, or .kicad_pro/.kicad_sch path.")] string project,
        [Description("Only components whose reference, value, footprint or any field contains this text. " +
                     "'*' wildcards match references, e.g. \"C*\".")] string? filter = null,
        [Description("Only components missing this field (or with it empty), e.g. \"MPN\".")] string? missingField = null,
        [Description("Most components to return.")] int maxItems = 500,
        CancellationToken ct = default)
        => ToolJson.Run(async () =>
        {
            var p = locator.Resolve(project);
            var netlist = await netlists.GetAsync(p, ct);

            var list = netlist.Components
                .Where(c => Matches(c, filter))
                .Where(c => missingField is null || !c.Fields.TryGetValue(missingField, out var v) || string.IsNullOrWhiteSpace(v))
                .OrderBy(c => c.Reference, NaturalComparer.Instance)
                .ToList();

            return new
            {
                schematic = p.SchematicFile,
                total = netlist.Components.Count,
                matched = list.Count,
                components = list.Take(maxItems).Select(c => new
                {
                    reference = c.Reference,
                    value = c.Value,
                    footprint = c.Footprint,
                    symbol = c.LibId,
                    sheet = c.Sheet,
                    dnp = c.Dnp ? true : (bool?)null,
                    excludeFromBom = c.ExcludeFromBom ? true : (bool?)null,
                    excludeFromBoard = c.ExcludeFromBoard ? true : (bool?)null,
                    fields = c.Fields.Where(f => f.Key != "Footprint").ToDictionary(),
                }),
                truncated = list.Count > maxItems,
            };
        });

    [McpServerTool(Name = "kicad_get_connectivity", ReadOnly = true, Idempotent = true)]
    [Description("Answers connectivity questions from the schematic. With a reference: each pin of that part and the " +
                 "net it is on, with what else is on the net. With a net name: every pin on that net (partial names " +
                 "match, e.g. \"VBUS\" finds \"/USB/VBUS\"). Reads the saved schematic; net resolution is KiCad's own.")]
    public Task<string> GetConnectivity(
        [Description("Project name, folder, or .kicad_pro/.kicad_sch path.")] string project,
        [Description("A component reference, e.g. \"U1\".")] string? reference = null,
        [Description("A net name, or part of one.")] string? net = null,
        [Description("Most other pins to list per net when querying a reference.")] int maxPeers = 12,
        CancellationToken ct = default)
        => ToolJson.Run(async () =>
        {
            if (reference is null == (net is null))
                throw new InvalidOperationException("Give either reference or net.");

            var p = locator.Resolve(project);
            var netlist = await netlists.GetAsync(p, ct);

            if (reference is not null)
            {
                var comp = netlist.Components.FirstOrDefault(c => string.Equals(c.Reference, reference.Trim(), StringComparison.OrdinalIgnoreCase))
                           ?? throw new InvalidOperationException($"No component '{reference}' in {p.SchematicFile}.");

                var pins = netlist.Nets
                    .SelectMany(n => n.Nodes
                        .Where(node => string.Equals(node.Reference, comp.Reference, StringComparison.OrdinalIgnoreCase))
                        .Select(node => (net: n, node)))
                    .OrderBy(x => x.node.Pin, NaturalComparer.Instance)
                    .Select(x =>
                    {
                        var peers = x.net.Nodes.Where(o => o != x.node).ToList();
                        return new
                        {
                            pin = x.node.Pin,
                            function = x.node.PinFunction,
                            type = x.node.PinType,
                            net = x.net.Name,
                            unconnected = x.net.Name.StartsWith("unconnected-", StringComparison.OrdinalIgnoreCase) ? true : (bool?)null,
                            connectedTo = peers.Take(maxPeers).Select(o => $"{o.Reference}.{o.Pin}" + (o.PinFunction is null ? "" : $" ({o.PinFunction})")),
                            morePins = peers.Count > maxPeers ? peers.Count - maxPeers : (int?)null,
                        };
                    })
                    .ToList();

                return new { reference = comp.Reference, value = comp.Value, footprint = comp.Footprint, sheet = comp.Sheet, pins };
            }

            var wanted = net!.Trim();
            var exact = netlist.Nets.Where(n => string.Equals(n.Name, wanted, StringComparison.OrdinalIgnoreCase)
                                                || string.Equals(n.Name.TrimStart('/'), wanted.TrimStart('/'), StringComparison.OrdinalIgnoreCase)).ToList();
            var nets = exact.Count > 0 ? exact : netlist.Nets.Where(n => n.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            if (nets.Count == 0)
                throw new InvalidOperationException($"No net matching '{net}'. The schematic has {netlist.Nets.Count} nets.");

            return new
            {
                matchedNets = nets.Count,
                nets = nets.Take(25).Select(n => new
                {
                    name = n.Name,
                    netClass = n.NetClass,
                    pinCount = n.Nodes.Count,
                    pins = n.Nodes
                        .OrderBy(o => o.Reference, NaturalComparer.Instance)
                        .Select(o => new { reference = o.Reference, pin = o.Pin, function = o.PinFunction, type = o.PinType }),
                }),
                truncated = nets.Count > 25 ? true : (bool?)null,
            };
        });

    [McpServerTool(Name = "kicad_set_symbol_field", Destructive = true)]
    [Description("Sets a field (property) on schematic symbols, e.g. MPN, Manufacturer, Value, Footprint, Datasheet, " +
                 "on every unit of each given reference across all sheets. Adds the field if missing (hidden by " +
                 "default). Edits the .kicad_sch files directly, so the schematic must not be open in KiCad. " +
                 "Use dryRun to preview.")]
    public Task<string> SetSymbolField(
        [Description("Project name, folder, or .kicad_pro/.kicad_sch path.")] string project,
        [Description("References to change, e.g. [\"R1\",\"R2\"].")] string[] references,
        [Description("Field name, e.g. \"MPN\".")] string field,
        [Description("New value.")] string value,
        [Description("Show a newly added field on the schematic.")] bool visible = false,
        [Description("Only report what would change.")] bool dryRun = false)
        => ToolJson.Run(() =>
        {
            var p = locator.Resolve(project);
            var refs = references.SelectMany(r => r.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();
            var result = SchematicFieldEditor.SetField(p, refs, field, value, visible, dryRun, launcher.IsRunning);
            return new
            {
                dryRun = result.DryRun,
                changed = result.Changes.Count,
                changes = result.Changes,
                notFound = result.NotFound.Count > 0 ? result.NotFound : null,
                note = string.Join(" ", new[]
                {
                    result.Changes.Count > 0 && !dryRun
                        ? "Saved to disk. If the board is open in KiCad, run Update PCB from Schematic to carry footprint/value changes over."
                        : null,
                    result.Changes.Any(c => c.SharedWith is not null)
                        ? "Some symbols are in a sheet used more than once, so the change also applies to the references in sharedWith."
                        : null,
                }.Where(n => n is not null)) is { Length: > 0 } n ? n : null,
            };
        });

    private static bool Matches(NetlistComponent c, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return true;
        if (filter.Contains('*'))
            return Regex.IsMatch(c.Reference, "^" + Regex.Escape(filter).Replace("\\*", ".*") + "$", RegexOptions.IgnoreCase);
        return c.Reference.Contains(filter, StringComparison.OrdinalIgnoreCase)
               || c.Value.Contains(filter, StringComparison.OrdinalIgnoreCase)
               || (c.Footprint ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase)
               || c.Fields.Values.Any(v => v.Contains(filter, StringComparison.OrdinalIgnoreCase));
    }
}
