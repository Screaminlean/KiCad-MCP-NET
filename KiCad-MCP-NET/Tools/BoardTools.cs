using System.ComponentModel;
using Google.Protobuf.WellKnownTypes;
using KiCad_MCP_NET.Ipc;
using KiCad_MCP_NET.KiCad;
using Kiapi.Board.Commands;
using Kiapi.Board.Types;
using Kiapi.Common.Commands;
using Kiapi.Common.Types;
using ModelContextProtocol.Server;

namespace KiCad_MCP_NET.Tools;

/// <summary>
/// Live board tools over KiCad's IPC API. They act on the board open in the PCB editor, including unsaved
/// changes, and start KiCad on the project's board when it is not running (autoLaunch).
/// </summary>
[McpServerToolType]
public sealed class BoardTools(KiCadSession session, ProjectLocator locator)
{
    private const double NmPerMm = 1_000_000.0;

    private const string ProjectArg =
        "Project name, folder, or .kicad_pro/.kicad_pcb path. Optional when exactly one board is open in KiCad; " +
        "when KiCad is not running, its board is opened in the PCB editor.";

    [McpServerTool(Name = "kicad_get_board_summary", ReadOnly = true, Idempotent = true)]
    [Description("Summarises the board open in KiCad's PCB editor: size, layers, and counts of footprints, nets, " +
                 "tracks, vias and zones. Includes unsaved changes.")]
    public Task<string> GetBoardSummary(
        [Description(ProjectArg)] string? project = null,
        CancellationToken ct = default)
        => ToolJson.Run(async () =>
        {
            var (doc, connection) = await Board(project, ct);
            var api = session.Api;

            var layers = await api.SendAsync<BoardEnabledLayersResponse>(new GetBoardEnabledLayers { Board = doc }, cancellationToken: ct);
            var nets = await api.SendAsync<NetsResponse>(new GetNets { Board = doc }, cancellationToken: ct);

            var footprints = (await GetItems(doc, ct, KiCadObjectType.KotPcbFootprint)).Select(a => a.Unpack<FootprintInstance>()).ToList();
            var tracks = (await GetItems(doc, ct, KiCadObjectType.KotPcbTrace)).Select(a => a.Unpack<Track>()).ToList();
            var arcs = await GetItems(doc, ct, KiCadObjectType.KotPcbArc);
            var vias = await GetItems(doc, ct, KiCadObjectType.KotPcbVia);
            var zones = await GetItems(doc, ct, KiCadObjectType.KotPcbZone);

            return new
            {
                board = KiCadSession.Describe(doc),
                kicadVersion = connection.Version,
                launchedKiCad = connection.Launched ? true : (bool?)null,
                outline = await BoardOutline(doc, ct),
                copperLayers = layers.CopperLayerCount,
                enabledLayers = layers.Layers.Select(LayerName),
                footprints = new
                {
                    total = footprints.Count,
                    front = footprints.Count(f => f.Layer == BoardLayer.BlFCu),
                    back = footprints.Count(f => f.Layer == BoardLayer.BlBCu),
                    locked = footprints.Count(f => f.Locked == LockedState.LsLocked),
                    dnp = footprints.Count(f => f.Attributes?.DoNotPopulate == true),
                },
                nets = nets.Nets.Count(n => n.Name.Length > 0),
                tracks = new
                {
                    segments = tracks.Count,
                    arcs = arcs.Count,
                    totalLengthMm = Math.Round(tracks.Sum(t => Length(t.Start, t.End)) / NmPerMm, 2),
                    byLayer = tracks.GroupBy(t => LayerName(t.Layer)).ToDictionary(g => g.Key, g => g.Count()),
                },
                vias = vias.Count,
                zones = zones.Count,
            };
        });

    [McpServerTool(Name = "kicad_list_footprints", ReadOnly = true, Idempotent = true)]
    [Description("Lists the footprints on the board open in KiCad: reference, value, library footprint, position (mm), " +
                 "rotation, side, and flags. Includes unsaved changes.")]
    public Task<string> ListFootprints(
        [Description(ProjectArg)] string? project = null,
        [Description("Only footprints whose reference, value or footprint name contains this text. '*' wildcards allowed in references, e.g. \"R*\".")]
        string? filter = null,
        [Description("Only one side: front or back.")] string? side = null,
        CancellationToken ct = default)
        => ToolJson.Run(async () =>
        {
            var (doc, _) = await Board(project, ct);
            var footprints = (await GetItems(doc, ct, KiCadObjectType.KotPcbFootprint))
                .Select(a => a.Unpack<FootprintInstance>())
                .Where(f => Matches(f, filter))
                .Where(f => side is null
                            || (side.StartsWith("f", StringComparison.OrdinalIgnoreCase) && f.Layer == BoardLayer.BlFCu)
                            || (side.StartsWith("b", StringComparison.OrdinalIgnoreCase) && f.Layer == BoardLayer.BlBCu))
                .OrderBy(f => Reference(f), NaturalComparer.Instance)
                .Select(Describe)
                .ToList();

            return new { board = KiCadSession.Describe(doc), count = footprints.Count, footprints };
        });

    [McpServerTool(Name = "kicad_move_footprint", Destructive = false)]
    [Description("Moves and/or rotates a footprint on the board open in KiCad, as one undoable step. Give x/y for " +
                 "an absolute position or dx/dy to nudge (mm, KiCad's coordinate system: y grows downward); rotation " +
                 "sets the angle, rotateBy adds to it (degrees, counter-clockwise). Pads, graphics and texts move with " +
                 "it. Tracks do not follow: moving a routed part can leave tracks on the wrong pads, and KiCad may " +
                 "reassign their nets, so run kicad_run_drc after saving. The board is not saved: use " +
                 "kicad_save_board or save in KiCad.")]
    public Task<string> MoveFootprint(
        [Description("Footprint reference, e.g. \"U3\".")] string reference,
        [Description(ProjectArg)] string? project = null,
        [Description("New X position in mm.")] double? x = null,
        [Description("New Y position in mm.")] double? y = null,
        [Description("Move by this many mm in X.")] double? dx = null,
        [Description("Move by this many mm in Y.")] double? dy = null,
        [Description("New rotation in degrees.")] double? rotation = null,
        [Description("Rotate by this many degrees.")] double? rotateBy = null,
        [Description("Move it even if it is locked.")] bool ignoreLock = false,
        CancellationToken ct = default)
        => ToolJson.Run(async () =>
        {
            if (x is null && y is null && dx is null && dy is null && rotation is null && rotateBy is null)
                throw new InvalidOperationException("Nothing to do: give x/y, dx/dy, rotation or rotateBy.");
            if ((x is not null || y is not null) && (dx is not null || dy is not null))
                throw new InvalidOperationException("Give either x/y (absolute) or dx/dy (relative), not both.");
            if (rotation is not null && rotateBy is not null)
                throw new InvalidOperationException("Give either rotation or rotateBy, not both.");

            var (doc, _) = await Board(project, ct);
            var matches = (await GetItems(doc, ct, KiCadObjectType.KotPcbFootprint))
                .Select(a => a.Unpack<FootprintInstance>())
                .Where(f => string.Equals(Reference(f), reference.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();

            var fp = matches.Count switch
            {
                1 => matches[0],
                0 => throw new InvalidOperationException($"No footprint '{reference}' on {KiCadSession.Describe(doc)}."),
                _ => throw new InvalidOperationException($"{matches.Count} footprints are called '{reference}'; annotate the board first."),
            };

            if (fp.Locked == LockedState.LsLocked && !ignoreLock)
                throw new InvalidOperationException($"{reference} is locked. Pass ignoreLock=true to move it anyway.");

            var before = Describe(fp);
            var pos = fp.Position ?? new Vector2();
            var newX = x is not null ? Nm(x.Value) : pos.XNm + Nm(dx ?? 0);
            var newY = y is not null ? Nm(y.Value) : pos.YNm + Nm(dy ?? 0);
            var angle = rotation ?? (fp.Orientation?.ValueDegrees ?? 0) + (rotateBy ?? 0);

            // Moves the pads, graphics and texts too; KiCad rebuilds them from the message as sent.
            FootprintTransform.Apply(fp, new Vector2 { XNm = newX, YNm = newY }, angle);

            var api = session.Api;
            var commit = await api.SendAsync<BeginCommitResponse>(
                new BeginCommit { Header = new ItemHeader { Document = doc } }, cancellationToken: ct);
            UpdateItemsResponse update;
            try
            {
                update = await api.SendAsync<UpdateItemsResponse>(
                    new UpdateItems { Header = new ItemHeader { Document = doc }, Items = { Any.Pack(fp) } }, cancellationToken: ct);
            }
            catch
            {
                await api.SendAsync<EndCommitResponse>(
                    new EndCommit { Id = commit.Id, Action = CommitAction.CmaDrop, Header = new ItemHeader { Document = doc } },
                    cancellationToken: CancellationToken.None);
                throw;
            }

            var result = update.UpdatedItems.FirstOrDefault();
            var ok = update.Status == ItemRequestStatus.IrsOk && result?.Status?.Code == ItemStatusCode.IscOk;

            await api.SendAsync<EndCommitResponse>(new EndCommit
            {
                Id = commit.Id,
                Action = ok ? CommitAction.CmaCommit : CommitAction.CmaDrop,
                Message = $"Move {reference} (kicad-mcp-net)",
                Header = new ItemHeader { Document = doc },
            }, cancellationToken: ct);

            if (!ok)
                throw new InvalidOperationException(
                    $"KiCad did not move {reference}: {update.Status} / {result?.Status?.Code} {result?.Status?.ErrorMessage}".TrimEnd());

            var after = result!.Item is { } item && item.Is(FootprintInstance.Descriptor)
                ? Describe(item.Unpack<FootprintInstance>())
                : Describe(fp);
            return new { moved = reference, before, after, saved = false };
        });

    [McpServerTool(Name = "kicad_save_board", Idempotent = true)]
    [Description("Saves the board open in KiCad's PCB editor to disk.")]
    public Task<string> SaveBoard(
        [Description(ProjectArg)] string? project = null,
        CancellationToken ct = default)
        => ToolJson.Run(async () =>
        {
            var (doc, _) = await Board(project, ct);
            await session.Api.SendRawAsync(new SaveDocument { Document = doc }, cancellationToken: ct);
            return new { saved = KiCadSession.Describe(doc) };
        });

    // ---- helpers ----

    private async Task<(DocumentSpecifier Doc, KiCadSession.ConnectResult Connection)> Board(string? project, CancellationToken ct)
    {
        var p = project is null ? null : locator.Resolve(project);
        var ctx = await session.GetBoardAsync(p, ct);
        return (ctx.Document, ctx.Connection);
    }

    private async Task<List<Any>> GetItems(DocumentSpecifier doc, CancellationToken ct, params KiCadObjectType[] types)
    {
        var response = await session.Api.SendAsync<GetItemsResponse>(
            new GetItems { Header = new ItemHeader { Document = doc }, Types_ = { types } }, cancellationToken: ct);
        if (response.Status != ItemRequestStatus.IrsOk)
            throw new InvalidOperationException($"KiCad could not list {string.Join(", ", types)}: {response.Status}");
        return response.Items.ToList();
    }

    /// <summary>Bounding box of the Edge.Cuts shapes, in mm.</summary>
    private async Task<object?> BoardOutline(DocumentSpecifier doc, CancellationToken ct)
    {
        var edges = (await GetItems(doc, ct, KiCadObjectType.KotPcbShape))
            .Where(a => a.Is(BoardGraphicShape.Descriptor))
            .Select(a => a.Unpack<BoardGraphicShape>())
            .Where(s => s.Layer == BoardLayer.BlEdgeCuts)
            .Select(s => s.Id)
            .ToList();
        if (edges.Count == 0) return null;

        var boxes = await session.Api.SendAsync<GetBoundingBoxResponse>(new GetBoundingBox
        {
            Header = new ItemHeader { Document = doc },
            Items = { edges },
            Mode = BoundingBoxMode.BbmItemOnly,
        }, cancellationToken: ct);
        if (boxes.Boxes.Count == 0) return null;

        var minX = boxes.Boxes.Min(b => b.Position.XNm);
        var minY = boxes.Boxes.Min(b => b.Position.YNm);
        var maxX = boxes.Boxes.Max(b => b.Position.XNm + b.Size.XNm);
        var maxY = boxes.Boxes.Max(b => b.Position.YNm + b.Size.YNm);
        return new
        {
            widthMm = Mm(maxX - minX),
            heightMm = Mm(maxY - minY),
            topLeftMm = new { x = Mm(minX), y = Mm(minY) },
            edgeCutsShapes = edges.Count,
        };
    }

    private static object Describe(FootprintInstance f) => new
    {
        reference = Reference(f),
        value = f.ValueField?.Text?.Text?.Text_,
        footprint = f.Definition?.Id is { } id ? $"{id.LibraryNickname}:{id.EntryName}" : null,
        x = Mm(f.Position?.XNm ?? 0),
        y = Mm(f.Position?.YNm ?? 0),
        rotation = Math.Round(f.Orientation?.ValueDegrees ?? 0, 3),
        side = f.Layer == BoardLayer.BlBCu ? "back" : "front",
        locked = f.Locked == LockedState.LsLocked ? true : (bool?)null,
        dnp = f.Attributes?.DoNotPopulate == true ? true : (bool?)null,
        sheet = string.IsNullOrEmpty(f.SymbolSheetName) ? null : f.SymbolSheetName,
        id = f.Id?.Value,
    };

    private static string Reference(FootprintInstance f) => f.ReferenceField?.Text?.Text?.Text_ ?? "";

    private static bool Matches(FootprintInstance f, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return true;
        var reference = Reference(f);
        if (filter.Contains('*'))
        {
            var regex = "^" + System.Text.RegularExpressions.Regex.Escape(filter).Replace("\\*", ".*") + "$";
            return System.Text.RegularExpressions.Regex.IsMatch(reference, regex, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }
        return reference.Contains(filter, StringComparison.OrdinalIgnoreCase)
               || (f.ValueField?.Text?.Text?.Text_ ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase)
               || (f.Definition?.Id?.EntryName ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private static long Nm(double mm) => (long)Math.Round(mm * NmPerMm);
    private static double Mm(long nm) => Math.Round(nm / NmPerMm, 4);

    private static double Length(Vector2? a, Vector2? b) =>
        a is null || b is null ? 0 : Math.Sqrt(Math.Pow(b.XNm - a.XNm, 2) + Math.Pow(b.YNm - a.YNm, 2));

    /// <summary>KiCad's canonical layer name, e.g. BL_F_SilkS -> F.Silkscreen.</summary>
    public static string LayerName(BoardLayer layer)
    {
        var raw = BoardTypesReflection.Descriptor.EnumTypes.First(e => e.Name == "BoardLayer")
            .FindValueByNumber((int)layer)?.Name ?? layer.ToString();
        var name = raw.StartsWith("BL_") ? raw[3..] : raw;
        return name switch
        {
            "F_SilkS" => "F.Silkscreen", "B_SilkS" => "B.Silkscreen",
            "F_Adhes" => "F.Adhesive", "B_Adhes" => "B.Adhesive",
            "F_CrtYd" => "F.Courtyard", "B_CrtYd" => "B.Courtyard",
            "Dwgs_User" => "User.Drawings", "Cmts_User" => "User.Comments",
            "Eco1_User" => "User.Eco1", "Eco2_User" => "User.Eco2",
            _ => name.Replace('_', '.'),
        };
    }
}

/// <summary>Orders R2 before R10.</summary>
internal sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? a, string? b)
    {
        a ??= ""; b ??= "";
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                var si = i; while (i < a.Length && char.IsDigit(a[i])) i++;
                var sj = j; while (j < b.Length && char.IsDigit(b[j])) j++;
                var na = a[si..i].TrimStart('0'); var nb = b[sj..j].TrimStart('0');
                var c = na.Length != nb.Length ? na.Length.CompareTo(nb.Length) : string.CompareOrdinal(na, nb);
                if (c != 0) return c;
            }
            else
            {
                var c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}
