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

    [McpServerTool(Name = "kicad_list_jobsets")]
    [Description("Lists a project's KiCad jobsets (.kicad_jobset), in its folder and subfolders, without running " +
                 "them. For each jobset: its outputs (id, folder or zip archive, description, where the files go) " +
                 "and the jobs (exports and checks) each output receives. Use it to pick the output to pass to " +
                 "kicad_run_jobset.")]
    public Task<string> ListJobsets(
        [Description("Project name, folder, or .kicad_pro path.")] string project,
        CancellationToken ct = default)
        => ToolJson.Run(() =>
        {
            var p = locator.Resolve(project);
            var jobsets = Jobsets.Find(p).Select(file =>
            {
                try
                {
                    var js = Jobsets.Read(file, p);
                    return (object)new
                    {
                        jobset = Jobsets.Name(p, file),
                        jobs = js.Jobs.Count,
                        outputs = js.Outputs.Select(o => new
                        {
                            id = o.Id,
                            type = o.Type,
                            description = o.Description,
                            path = o.ResolvedPath ?? o.OutputPath,
                            pathAsSaved = o.ResolvedPath is null ? null : o.OutputPath,
                            jobs = o.Jobs.Select(j => new { id = j.Id, type = j.Type, description = j.Description }),
                        }),
                    };
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    return new { jobset = Jobsets.Name(p, file), error = ex.Message };
                }
            }).ToList();

            return Task.FromResult<object>(new
            {
                project = p.Name,
                jobsets,
                note = jobsets.Count == 0 ? "No jobsets. Create one in KiCad (File > Jobsets) and save it in the project folder." : null,
            });
        });

    [McpServerTool(Name = "kicad_run_jobset")]
    [Description("Runs a KiCad jobset (.kicad_jobset): the output recipes saved in the project from KiCad's " +
                 "Jobsets window, e.g. a team's standard fabrication package. Returns each output's folder or " +
                 "zip archive and the files written there. kicad_list_jobsets shows the outputs.")]
    public Task<string> RunJobset(
        [Description("Project name, folder, or .kicad_pro path.")] string project,
        [Description("Jobset file name or path, relative to the project folder; a jobset in a subfolder can be " +
                     "given by file name alone. Optional when the project has exactly one.")] string? jobset = null,
        [Description("Only run this output of the jobset: its id, or its description as saved in the jobset. " +
                     "Default: all outputs.")] string? output = null,
        [Description("Stop at the first failing job.")] bool stopOnError = true,
        CancellationToken ct = default)
        => ToolJson.Run(async () =>
        {
            var p = locator.Resolve(project);
            var file = Jobsets.Choose(p, jobset);
            var js = Jobsets.Read(file, p);
            var selected = Jobsets.Select(js, output);

            var args = new List<string> { "jobset", "run", "--file", file };
            if (stopOnError) args.Add("--stop-on-error");
            if (output is not null) args.AddRange(["--output", selected[0].Id]);
            args.Add(p.ProjectFile);

            // Two seconds of slack for file systems that store write times coarsely.
            var started = DateTime.UtcNow.AddSeconds(-2);
            var result = await cli.RunAsync(args, p.Directory, TimeSpan.FromMinutes(30), ct);

            return new
            {
                jobset = Jobsets.Name(p, file),
                succeeded = result.ExitCode == 0,
                exitCode = result.ExitCode,
                outputs = selected.Select(o =>
                {
                    var files = Jobsets.FilesWrittenSince(o, started);
                    return new
                    {
                        id = o.Id,
                        type = o.Type,
                        description = o.Description,
                        path = o.ResolvedPath ?? o.OutputPath,
                        filesWritten = files.Count,
                        files = files.Take(MaxListedFiles).Select(f => o.Type == "folder" ? Path.GetRelativePath(o.ResolvedPath!, f) : f),
                        note = o.ResolvedPath is null
                            ? "The path uses a variable the server cannot resolve, so the files written are not listed."
                            : files.Count > MaxListedFiles ? $"Only the first {MaxListedFiles} files are listed." : null,
                    };
                }),
                log = Tail(Jobsets.CleanLog(result.Output), 8000),
            };
        });

    private const int MaxListedFiles = 200;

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

    private static string Output(List<string> produced, string dir, string name)
    {
        var path = Path.Combine(dir, name);
        produced.Add(path);
        return path;
    }

    private static string Tail(string s, int max) => s.Length <= max ? s : "...\n" + s[^max..];
}
