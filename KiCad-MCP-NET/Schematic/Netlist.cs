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
/// </summary>
/// <remarks>
/// Results are cached per root schematic, together with the path, size and write time of every sheet file
/// in the design (see <see cref="SchematicHierarchy"/>). A cached netlist is used only while all of those
/// files are unchanged, so an edited, deleted, renamed or restored sheet, including one outside the project
/// folder, causes a new export. Calls for a project that is not cached yet share one export, and only the
/// <see cref="MaxCachedProjects"/> most recently used projects are kept.
/// </remarks>
public sealed class NetlistService
{
    internal const int MaxCachedProjects = 8;

    private sealed class Entry(IReadOnlyList<FileStamp> files, Netlist netlist)
    {
        public IReadOnlyList<FileStamp> Files { get; } = files;
        public Netlist Netlist { get; } = netlist;
        public long LastUsed;
    }

    private readonly Func<string, string, CancellationToken, Task<Netlist>> _export;
    private readonly ConcurrentDictionary<string, Entry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _exporting = new(StringComparer.OrdinalIgnoreCase);
    private long _clock;

    public NetlistService(KiCadCli cli) : this((schematic, dir, ct) => ExportAsync(cli, schematic, dir, ct)) { }

    /// <summary>For tests: <paramref name="export"/> takes the root schematic and project folder.</summary>
    internal NetlistService(Func<string, string, CancellationToken, Task<Netlist>> export) => _export = export;

    public async Task<Netlist> GetAsync(KiCadProject project, CancellationToken ct)
    {
        var schematic = Path.GetFullPath(project.RequireSchematic());
        if (TryGetCurrent(schematic, out var netlist)) return netlist;

        var gate = _exporting.GetOrAdd(schematic, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            // Another call may have exported it while this one waited.
            if (TryGetCurrent(schematic, out netlist)) return netlist;

            // Stamp the files before exporting: a sheet saved during the export makes the next call export again.
            var files = SchematicHierarchy.Files(schematic, project.Directory);
            netlist = await _export(schematic, project.Directory, ct);
            Remember(schematic, new Entry(files, netlist));
            return netlist;
        }
        finally
        {
            gate.Release();
        }
    }

    private bool TryGetCurrent(string schematic, out Netlist netlist)
    {
        if (_cache.TryGetValue(schematic, out var entry) && entry.Files.All(f => f.IsCurrent()))
        {
            Interlocked.Exchange(ref entry.LastUsed, Interlocked.Increment(ref _clock));
            netlist = entry.Netlist;
            return true;
        }
        netlist = null!;
        return false;
    }

    private void Remember(string schematic, Entry entry)
    {
        entry.LastUsed = Interlocked.Increment(ref _clock);
        _cache[schematic] = entry;
        while (_cache.Count > MaxCachedProjects)
        {
            var oldest = _cache.Where(e => e.Key != schematic).MinBy(e => Interlocked.Read(ref e.Value.LastUsed));
            if (oldest.Key is null) break;
            _cache.TryRemove(oldest.Key, out _);
        }
    }

    private static async Task<Netlist> ExportAsync(KiCadCli cli, string schematic, string projectDir, CancellationToken ct)
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"kicad-mcp-net-{Guid.NewGuid():N}.net");
        try
        {
            await cli.RunCheckedAsync(
                ["sch", "export", "netlist", "--format", "kicadsexpr", "--output", tmp, schematic],
                projectDir, cancellationToken: ct);
            return Parse(await File.ReadAllTextAsync(tmp, ct));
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
