using System.ComponentModel;
using System.Text.Json.Nodes;
using KiCad_MCP_NET.KiCad;
using ModelContextProtocol.Server;

namespace KiCad_MCP_NET.Tools;

/// <summary>Design rule and electrical rule checks, run by kicad-cli on the saved files.</summary>
[McpServerToolType]
public sealed class CheckTools(ProjectLocator locator, KiCadCli cli)
{
    [McpServerTool(Name = "kicad_run_drc", ReadOnly = true, Idempotent = true)]
    [Description("Runs KiCad's design rules check (DRC) on a project's saved board and returns the violations, " +
                 "unconnected items and (optionally) schematic/board mismatches, grouped and counted. " +
                 "Unsaved changes in an open editor are not seen: save first.")]
    public Task<string> RunDrc(
        [Description("Project name, folder, or .kicad_pro/.kicad_pcb path.")] string project,
        [Description("Also compare the board against the schematic.")] bool schematicParity = true,
        [Description("Refill zones before checking (the file is not saved).")] bool refillZones = false,
        [Description("Which severities to report: all, error, warning.")] string severity = "all",
        [Description("Most violations to list in detail (counts always cover all).")] int maxItems = 100,
        CancellationToken ct = default)
        => ToolJson.Run(async () =>
        {
            var p = locator.Resolve(project);
            var board = p.RequireBoard();

            var args = new List<string> { "pcb", "drc", "--format", "json", "--units", "mm", SeverityArg(severity) };
            if (schematicParity && p.HasSchematic) args.Add("--schematic-parity");
            if (refillZones) args.Add("--refill-zones");

            var report = await RunReport(args, board, p.Directory, ct);

            var violations = Flatten(report["violations"], null);
            var unconnected = Flatten(report["unconnected_items"], null);
            var parity = Flatten(report["schematic_parity"], null);

            return new
            {
                board,
                kicadVersion = (string?)report["kicad_version"],
                passed = violations.Count + unconnected.Count + parity.Count == 0,
                counts = new
                {
                    violations = violations.Count,
                    unconnectedItems = unconnected.Count,
                    schematicParity = parity.Count,
                    bySeverity = CountBy(violations.Concat(unconnected).Concat(parity), v => v.Severity),
                    byType = CountBy(violations.Concat(unconnected).Concat(parity), v => v.Type),
                },
                violations = violations.Take(maxItems),
                unconnectedItems = unconnected.Take(maxItems),
                schematicParity = parity.Take(maxItems),
                truncated = violations.Count > maxItems || unconnected.Count > maxItems || parity.Count > maxItems,
            };
        });

    [McpServerTool(Name = "kicad_run_erc", ReadOnly = true, Idempotent = true)]
    [Description("Runs KiCad's electrical rules check (ERC) on a project's saved schematic (all sheets) and returns " +
                 "the violations, grouped and counted. Unsaved changes in an open editor are not seen: save first.")]
    public Task<string> RunErc(
        [Description("Project name, folder, or .kicad_pro/.kicad_sch path.")] string project,
        [Description("Which severities to report: all, error, warning.")] string severity = "all",
        [Description("Most violations to list in detail (counts always cover all).")] int maxItems = 100,
        CancellationToken ct = default)
        => ToolJson.Run(async () =>
        {
            var p = locator.Resolve(project);
            var schematic = p.RequireSchematic();

            var report = await RunReport(["sch", "erc", "--format", "json", "--units", "mm", SeverityArg(severity)],
                schematic, p.Directory, ct);

            var violations = new List<Violation>();
            foreach (var sheet in report["sheets"]?.AsArray() ?? [])
                violations.AddRange(Flatten(sheet?["violations"], (string?)sheet?["path"]));

            return new
            {
                schematic,
                kicadVersion = (string?)report["kicad_version"],
                passed = violations.Count == 0,
                counts = new
                {
                    violations = violations.Count,
                    bySeverity = CountBy(violations, v => v.Severity),
                    byType = CountBy(violations, v => v.Type),
                },
                violations = violations.Take(maxItems),
                truncated = violations.Count > maxItems,
            };
        });

    public sealed record ViolationItem(string? Description, double? X, double? Y, string? Uuid);

    public sealed record Violation(string Severity, string Type, string Description, string? Sheet, List<ViolationItem> Items);

    private async Task<JsonNode> RunReport(List<string> args, string input, string workDir, CancellationToken ct)
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"kicad-mcp-net-{Guid.NewGuid():N}.json");
        try
        {
            args.AddRange(["--output", tmp, input]);
            var result = await cli.RunAsync(args, workDir, cancellationToken: ct);
            if (!File.Exists(tmp))
                throw new InvalidOperationException($"{result.CommandLine} produced no report (exit code {result.ExitCode}):\n{result.Output}");
            return JsonNode.Parse(await File.ReadAllTextAsync(tmp, ct))
                   ?? throw new InvalidOperationException("kicad-cli wrote an empty report.");
        }
        finally
        {
            try { File.Delete(tmp); } catch (IOException) { }
        }
    }

    private static List<Violation> Flatten(JsonNode? list, string? sheet) =>
        (list?.AsArray() ?? [])
        .Where(v => v is not null)
        .Select(v => new Violation(
            (string?)v!["severity"] ?? "unknown",
            (string?)v["type"] ?? "unknown",
            (string?)v["description"] ?? "",
            sheet,
            (v["items"]?.AsArray() ?? [])
            .Where(i => i is not null)
            .Select(i => new ViolationItem(
                (string?)i!["description"],
                (double?)i["pos"]?["x"],
                (double?)i["pos"]?["y"],
                (string?)i["uuid"]))
            .ToList()))
        .OrderBy(v => v.Severity switch { "error" => 0, "warning" => 1, _ => 2 })
        .ToList();

    private static Dictionary<string, int> CountBy(IEnumerable<Violation> items, Func<Violation, string> key) =>
        items.GroupBy(key).OrderByDescending(g => g.Count()).ToDictionary(g => g.Key, g => g.Count());

    private static string SeverityArg(string severity) => severity.Trim().ToLowerInvariant() switch
    {
        "all" or "" => "--severity-all",
        "error" or "errors" => "--severity-error",
        "warning" or "warnings" => "--severity-warning",
        _ => throw new InvalidOperationException($"Unknown severity '{severity}'. Use all, error or warning."),
    };
}
