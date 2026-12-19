using System.Collections.Concurrent;
using KiCad_MCP_NET.KiCad;
using KiCad_MCP_NET.SExpr;

namespace KiCad_MCP_NET.Schematic;

public sealed record NetlistComponent(
    string Reference,
    string Value,
    string? Footprint,
    string? LibId,
    string Sheet,
    bool Dnp,
    bool ExcludeFromBom,
    bool ExcludeFromBoard,
    Dictionary<string, string> Fields);

public sealed record NetlistNode(string Reference, string Pin, string? PinFunction, string? PinType);

public sealed record NetlistNet(string Name, string? NetClass, List<NetlistNode> Nodes);

public sealed record Netlist(List<NetlistComponent> Components, List<NetlistNet> Nets, DateTime GeneratedUtc);

/// <summary>
/// Reads the schematic's connectivity by having kicad-cli export a KiCad S-expression netlist.
/// KiCad does the net resolution (wires, labels, hierarchy, power symbols), so results match the editor.
/// Results are cached until a schematic file in the project folder changes.
/// </summary>
public sealed class NetlistService(KiCadCli cli)
{
    private readonly ConcurrentDictionary<string, (DateTime Stamp, Netlist Netlist)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public async Task<Netlist> GetAsync(KiCadProject project, CancellationToken ct)
    {
        var schematic = project.RequireSchematic();
        var stamp = Directory.EnumerateFiles(project.Directory, "*.kicad_sch", SearchOption.AllDirectories)
            .Select(File.GetLastWriteTimeUtc)
            .DefaultIfEmpty(DateTime.MinValue)
            .Max();

        if (_cache.TryGetValue(schematic, out var cached) && cached.Stamp == stamp)
            return cached.Netlist;

        var tmp = Path.Combine(Path.GetTempPath(), $"kicad-mcp-net-{Guid.NewGuid():N}.net");
        try
        {
            await cli.RunCheckedAsync(
                ["sch", "export", "netlist", "--format", "kicadsexpr", "--output", tmp, schematic],
                project.Directory, cancellationToken: ct);
            var netlist = Parse(await File.ReadAllTextAsync(tmp, ct));
            _cache[schematic] = (stamp, netlist);
            return netlist;
        }
        finally
        {
            try { File.Delete(tmp); } catch (IOException) { }
        }
    }

    public static Netlist Parse(string text)
    {
        var root = SNode.Parse(text);
        var components = new List<NetlistComponent>();
        var nets = new List<NetlistNet>();

        foreach (var comp in root.Child("components")?.Children("comp") ?? [])
        {
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in comp.Child("fields")?.Children("field") ?? [])
            {
                var name = field.Child("name")?.Arg(1);
                if (name is null) continue;
                fields[name] = field.Items.Count > 2 ? field.Arg(2) ?? "" : "";
            }

            var props = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in comp.Children("property"))
                if (p.Child("name")?.Arg(1) is { } n)
                    props[n] = p.Child("value")?.Arg(1);

            var lib = comp.Child("libsource");
            var libId = lib is null ? null : $"{lib.Get("lib")}:{lib.Get("part")}";

            components.Add(new NetlistComponent(
                Reference: comp.Get("ref") ?? "?",
                Value: comp.Get("value") ?? "",
                Footprint: NullIfEmpty(comp.Get("footprint")),
                LibId: libId,
                Sheet: comp.Child("sheetpath")?.Get("names") ?? "/",
                Dnp: props.ContainsKey("dnp"),
                ExcludeFromBom: props.ContainsKey("exclude_from_bom"),
                ExcludeFromBoard: props.ContainsKey("exclude_from_board"),
                Fields: fields
                    .Where(f => f.Key is not ("Footprint" or "Datasheet" or "Description") || f.Value.Length > 0)
                    .ToDictionary(StringComparer.OrdinalIgnoreCase)));
        }

        foreach (var net in root.Child("nets")?.Children("net") ?? [])
        {
            nets.Add(new NetlistNet(
                net.Get("name") ?? "",
                NullIfEmpty(net.Get("class")),
                net.Children("node")
                    .Select(n => new NetlistNode(n.Get("ref") ?? "?", n.Get("pin") ?? "?",
                        NullIfEmpty(n.Get("pinfunction")), NullIfEmpty(n.Get("pintype"))))
                    .ToList()));
        }

        return new Netlist(components, nets, DateTime.UtcNow);
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;
}
