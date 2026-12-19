using System.ComponentModel;
using System.IO.Compression;
using KiCad_MCP_NET.Config;
using KiCad_MCP_NET.KiCad;
using ModelContextProtocol.Server;

namespace KiCad_MCP_NET.Tools;

/// <summary>Manufacturing outputs, made by kicad-cli from the saved files.</summary>
[McpServerToolType]
public sealed class FabricationTools(ProjectLocator locator, KiCadCli cli, ConfigStore store)
{
    [McpServerTool(Name = "kicad_export_fab_outputs")]
    [Description("Exports a board's fabrication files: Gerbers + Excellon drill files (zipped, ready to upload to a " +
                 "PCB maker), and optionally a pick-and-place CSV, a BOM CSV, a STEP model and a schematic PDF. " +
                 "Works from the saved files; run kicad_run_drc first. Output goes to the configured fab folder " +
                 "(default <project>/fab) unless outputFolder is given.")]
    public Task<string> ExportFabOutputs(
        [Description("Project name, folder, or .kicad_pro/.kicad_pcb path.")] string project,
        [Description("Output folder (absolute, or relative to the project folder). Default from config.")] string? outputFolder = null,
        [Description("Comma-separated layers, e.g. \"F.Cu,B.Cu,F.Mask,B.Mask,F.Silkscreen,B.Silkscreen,Edge.Cuts\". " +
                     "Default: the layers chosen in the board's own Plot dialog settings.")] string? layers = null,
        [Description("Also write the pick-and-place (component position) CSV.")] bool positions = true,
        [Description("Also write a BOM CSV from the schematic, grouped by value and footprint.")] bool bom = true,
        [Description("Leave Do-Not-Populate parts out of the position file and BOM.")] bool excludeDnp = true,
        [Description("Also write a STEP 3D model.")] bool step = false,
        [Description("Also write a PDF of the schematic.")] bool schematicPdf = false,
        [Description("Design variant to output (KiCad 10 variants). Optional.")] string? variant = null,
        CancellationToken ct = default)
        => ToolJson.Run(async () =>
        {
            var p = locator.Resolve(project);
            var board = p.RequireBoard();
            var outDir = ResolveOutput(p, outputFolder);
            var gerberDir = Path.Combine(outDir, "gerbers");
            var assemblyDir = Path.Combine(outDir, "assembly");
            Directory.CreateDirectory(gerberDir);

            if (variant is not null)
            {
                var variants = p.Variants();
                if (!variants.Contains(variant, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException(variants.Count == 0
                        ? $"Project '{p.Name}' defines no variants, so there is no variant '{variant}'."
                        : $"Project '{p.Name}' has no variant '{variant}'. Its variants: {string.Join(", ", variants)}.");
            }

            var log = new List<string>();
            var warnings = new List<string>();
            var produced = new List<string>();
            var variantArgs = variant is null ? Array.Empty<string>() : ["--variant", variant];

            // Gerbers and drill files go to a fresh staging folder first, so the zip never picks up
            // stale files from an earlier export (e.g. a layer that has since been removed).
            var stage = Path.Combine(Path.GetTempPath(), $"kicad-mcp-net-{Guid.NewGuid():N}");
            Directory.CreateDirectory(stage);
            try
            {
                var gerberArgs = new List<string> { "pcb", "export", "gerbers", "--output", stage + Path.DirectorySeparatorChar };
                if (string.IsNullOrWhiteSpace(layers)) gerberArgs.Add("--board-plot-params");
                else gerberArgs.AddRange(["--layers", layers.Replace(" ", "")]);
                gerberArgs.AddRange(variantArgs);
                gerberArgs.Add(board);
                log.Add(Check(warnings, await cli.RunCheckedAsync(gerberArgs, p.Directory, cancellationToken: ct)));

                log.Add(Check(warnings, await cli.RunCheckedAsync(
                    ["pcb", "export", "drill", "--output", stage + Path.DirectorySeparatorChar, "--format", "excellon",
                     "--excellon-units", "mm", "--excellon-separate-th", "--generate-map", "--map-format", "gerberx2", board],
                    p.Directory, cancellationToken: ct)));

                var staged = Directory.GetFiles(stage);
                if (staged.Length == 0)
                    throw new InvalidOperationException("kicad-cli wrote no Gerber files. Check the board's plot settings, or pass layers.");

                foreach (var f in staged)
                {
                    var dest = Path.Combine(gerberDir, Path.GetFileName(f));
                    File.Copy(f, dest, overwrite: true);
                    produced.Add(dest);
                }

                var zip = Path.Combine(outDir, $"{p.Name}-gerbers.zip");
                File.Delete(zip);
                ZipFile.CreateFromDirectory(stage, zip, CompressionLevel.Optimal, includeBaseDirectory: false);
                produced.Add(zip);
            }
            finally
            {
                try { Directory.Delete(stage, recursive: true); } catch (IOException) { }
            }

            if (positions)
            {
                Directory.CreateDirectory(assemblyDir);
                var args = new List<string>
                {
                    "pcb", "export", "pos", "--format", "csv", "--units", "mm", "--side", "both",
                    "--output", Output(produced, assemblyDir, $"{p.Name}-pos.csv"),
                };
                if (excludeDnp) args.Add("--exclude-dnp");
                args.AddRange(variantArgs);
                args.Add(board);
                log.Add(Check(warnings, await cli.RunCheckedAsync(args, p.Directory, cancellationToken: ct)));
            }

            if (bom && p.HasSchematic)
            {
                Directory.CreateDirectory(assemblyDir);
                var args = new List<string>
                {
                    "sch", "export", "bom", "--output", Output(produced, assemblyDir, $"{p.Name}-bom.csv"),
                    "--group-by", "Value,Footprint", "--ref-range-delimiter", "",
                };
                if (excludeDnp) args.Add("--exclude-dnp");
                args.AddRange(variantArgs);
                args.Add(p.SchematicFile);
                log.Add(Check(warnings, await cli.RunCheckedAsync(args, p.Directory, cancellationToken: ct)));
            }

            if (step)
            {
                var args = new List<string>
                    { "pcb", "export", "step", "--force", "--subst-models", "--output", Output(produced, outDir, $"{p.Name}.step") };
                if (excludeDnp) args.Add("--no-dnp");
                args.AddRange(variantArgs);
                args.Add(board);
                log.Add(Check(warnings, await cli.RunCheckedAsync(args, p.Directory, TimeSpan.FromMinutes(20), ct)));
            }

            if (schematicPdf && p.HasSchematic)
            {
                var args = new List<string> { "sch", "export", "pdf", "--output", Output(produced, outDir, $"{p.Name}-schematic.pdf") };
                args.AddRange(variantArgs);
                args.Add(p.SchematicFile);
                log.Add(Check(warnings, await cli.RunCheckedAsync(args, p.Directory, cancellationToken: ct)));
            }

            return new
            {
                outputFolder = outDir,
                files = produced
                    .Where(File.Exists)
                    .Select(f => new { path = Path.GetRelativePath(outDir, f), bytes = new FileInfo(f).Length }),
                warnings = warnings.Count > 0 ? warnings : null,
                commands = log,
                note = bom && !p.HasSchematic ? "No schematic found, so no BOM was written." : null,
            };
        });

    [McpServerTool(Name = "kicad_run_jobset")]
    [Description("Runs a KiCad jobset (.kicad_jobset): the output recipes saved in the project from KiCad's " +
                 "Jobsets window, e.g. a team's standard fabrication package.")]
    public Task<string> RunJobset(
        [Description("Project name, folder, or .kicad_pro path.")] string project,
        [Description("Jobset file name or path. Optional when the project has exactly one.")] string? jobset = null,
        [Description("Only run this output of the jobset (its id or name). Default: all outputs.")] string? output = null,
        [Description("Stop at the first failing job.")] bool stopOnError = true,
        CancellationToken ct = default)
        => ToolJson.Run(async () =>
        {
            var p = locator.Resolve(project);
            var available = Directory.GetFiles(p.Directory, "*.kicad_jobset");

            string file;
            if (jobset is null)
            {
                file = available.Length switch
                {
                    1 => available[0],
                    0 => throw new InvalidOperationException($"Project '{p.Name}' has no .kicad_jobset file. Create one in KiCad (File > Jobsets)."),
                    _ => throw new InvalidOperationException("Several jobsets exist; pass one of: " +
                                                             string.Join(", ", available.Select(Path.GetFileName))),
                };
            }
            else
            {
                file = Path.IsPathRooted(jobset) ? jobset : Path.Combine(p.Directory, jobset);
                if (!file.EndsWith(".kicad_jobset", StringComparison.OrdinalIgnoreCase) && !File.Exists(file)) file += ".kicad_jobset";
                if (!File.Exists(file)) throw new InvalidOperationException($"Jobset '{file}' does not exist.");
            }

            var args = new List<string> { "jobset", "run", "--file", file };
            if (stopOnError) args.Add("--stop-on-error");
            if (output is not null) args.AddRange(["--output", output]);
            args.Add(p.ProjectFile);

            var result = await cli.RunAsync(args, p.Directory, TimeSpan.FromMinutes(30), ct);
            return new
            {
                jobset = file,
                succeeded = result.ExitCode == 0,
                exitCode = result.ExitCode,
                log = Tail(result.Output, 8000),
                // kicad-cli fails silently for an unknown output; show what the jobset has.
                availableOutputs = result.ExitCode != 0 ? JobsetOutputs(file) : null,
            };
        });

    private string ResolveOutput(KiCadProject p, string? outputFolder)
    {
        var folder = outputFolder ?? store.Load().FabOutputFolder;
        var full = Path.GetFullPath(Path.IsPathRooted(folder) ? folder : Path.Combine(p.Directory, folder));
        Directory.CreateDirectory(full);
        return full;
    }

    /// <summary>Records a command and its notices; an invalid layer name is an error, not a notice.</summary>
    private static string Check(List<string> warnings, CliResult result)
    {
        var notices = result.Notices();
        var invalid = notices.Where(n => n.StartsWith("Invalid layer", StringComparison.OrdinalIgnoreCase)).ToList();
        if (invalid.Count > 0)
            throw new InvalidOperationException(string.Join("; ", invalid) +
                ". Use KiCad's layer names, e.g. F.Cu, In1.Cu, B.Cu, F.Mask, B.Mask, F.Silkscreen, B.Silkscreen, F.Paste, Edge.Cuts.");
        warnings.AddRange(notices.Where(n => !warnings.Contains(n)));
        return result.CommandLine;
    }

    /// <summary>The outputs (destinations) a jobset defines: id, type and description.</summary>
    private static object? JobsetOutputs(string file)
    {
        try
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file));
            return (root?["outputs"]?.AsArray() ?? [])
                .Select(o => new { id = (string?)o?["id"], type = (string?)o?["type"], description = (string?)o?["description"] })
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string Output(List<string> produced, string dir, string name)
    {
        var path = Path.Combine(dir, name);
        produced.Add(path);
        return path;
    }

    private static string Tail(string s, int max) => s.Length <= max ? s : "...\n" + s[^max..];
}
