using System.ComponentModel;
using KiCad_MCP_NET.Config;
using KiCad_MCP_NET.Ipc;
using KiCad_MCP_NET.KiCad;
using ModelContextProtocol.Server;

namespace KiCad_MCP_NET.Tools;

/// <summary>Configuration, project discovery, and starting KiCad.</summary>
[McpServerToolType]
public sealed class SetupTools(
    ConfigStore store,
    KiCadInstall install,
    ProjectLocator locator,
    KiCadLauncher launcher,
    KiCadSession session)
{
    [McpServerTool(Name = "kicad_get_config", ReadOnly = true, Idempotent = true)]
    [Description("Shows this server's settings (stored in ~/kicad-mcp-net/config.json), the KiCad paths in use, " +
                 "and whether KiCad is running with its API reachable.")]
    public Task<string> GetConfig(CancellationToken ct) => ToolJson.Run(async () =>
    {
        var config = store.Load();
        string? Try(Func<string> f) { try { return f(); } catch (InvalidOperationException ex) { return "ERROR: " + ex.Message; } }

        var running = launcher.RunningInstances();
        var nng = install.FindNngLibrary();
        object apiReachable;
        try { apiReachable = await session.Api.IsReachableAsync(ct); }
        catch (NngLibraryNotFoundException ex) { apiReachable = "ERROR: " + ex.Message; }

        return new
        {
            configFile = store.ConfigPath,
            config,
            resolved = new
            {
                kicadExe = Try(() => install.KiCadExe),
                kicadPackaging = Try(() => install.Packaging.ToString()),
                kicadCli = Try(() => install.KiCadCli.ToString()),
                nngLibrary = nng.Path is not null
                    ? (object)new { path = nng.Path, foundBy = nng.Source }
                    : new { path = (string?)null, error = nng.Error ?? "Not found.", searched = nng.Searched },
                apiSocket = session.Api.SocketUrl,
            },
            kicad = new
            {
                running = running.Select(r => new { r.Pid, r.Name, window = r.MainWindowTitle }),
                apiServerEnabledInSettings = launcher.IsApiServerEnabled(),
                kicadSettingsFile = launcher.CommonSettingsPath,
                apiReachable,
                apiSocketsFound = session.Api.DiscoverSockets(),
            },
        };
    });

    [McpServerTool(Name = "kicad_set_config", Idempotent = true)]
    [Description("Changes settings in ~/kicad-mcp-net/config.json. Only the arguments given are changed. " +
                 "The KiCad and kicad-cli executable paths and the NNG library path cannot be changed here, because " +
                 "the server runs or loads those files: they are auto-detected, and the user can set kicadExe, " +
                 "kicadCli and nngLibrary by editing config.json.")]
    public Task<string> SetConfig(
        [Description("Replaces the list of folders searched for projects.")] string[]? projectsFolders = null,
        [Description("Adds one folder to the projects folders.")] string? addProjectsFolder = null,
        [Description("Removes one folder from the projects folders.")] string? removeProjectsFolder = null,
        [Description("Start KiCad automatically when a tool needs it and it is not running.")] bool? autoLaunch = null,
        [Description("Seconds to wait for a launched KiCad to answer.")] int? launchTimeoutSeconds = null,
        [Description("KiCad API socket, a local ipc:// URL only. Empty string = default.")] string? apiSocket = null,
        [Description("Fabrication output folder, relative to the project folder or absolute.")] string? fabOutputFolder = null)
        => ToolJson.Run(() =>
        {
            var config = store.Load();

            if (projectsFolders is not null)
            {
                config.ProjectsFolders = projectsFolders.Select(CheckFolder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            if (addProjectsFolder is not null)
            {
                var folder = CheckFolder(addProjectsFolder);
                if (!config.ProjectsFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) config.ProjectsFolders.Add(folder);
            }
            if (removeProjectsFolder is not null)
            {
                var full = Path.GetFullPath(removeProjectsFolder).TrimEnd('\\', '/');
                config.ProjectsFolders.RemoveAll(f => string.Equals(f.TrimEnd('\\', '/'), full, StringComparison.OrdinalIgnoreCase));
            }
            if (autoLaunch is not null) config.AutoLaunch = autoLaunch.Value;
            if (launchTimeoutSeconds is not null) config.LaunchTimeoutSeconds = Math.Clamp(launchTimeoutSeconds.Value, 5, 600);
            if (apiSocket is not null)
            {
                // Only local sockets: NNG also dials tcp:// and other transports, which would send board
                // data to another machine and trust its replies.
                if (apiSocket.Length > 0 && !apiSocket.StartsWith("ipc://", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        $"'{apiSocket}' is not a local socket. The API socket must be an ipc:// URL, e.g. ipc://{Path.Combine(Path.GetTempPath(), "kicad", "api.sock")}.");
                config.ApiSocket = apiSocket.Length > 0 ? apiSocket : null;
            }
            if (fabOutputFolder is not null) config.FabOutputFolder = fabOutputFolder.Length > 0 ? fabOutputFolder : "fab";

            store.Save(config);
            return new { saved = store.ConfigPath, config };
        });

    [McpServerTool(Name = "kicad_list_projects", ReadOnly = true, Idempotent = true)]
    [Description("Lists the KiCad projects in the configured projects folders, newest first.")]
    public Task<string> ListProjects(
        [Description("Only projects whose name or path contains this text.")] string? filter = null)
        => ToolJson.Run(() =>
        {
            var folders = locator.Folders();
            if (folders.Count == 0)
                throw new InvalidOperationException("No projects folders are configured. Add one with kicad_set_config (addProjectsFolder).");

            var projects = locator.FindAll()
                .Where(p => filter is null || p.ProjectFile.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .Select(p => new
                {
                    name = p.Name,
                    projectFile = p.ProjectFile,
                    hasBoard = p.HasBoard,
                    hasSchematic = p.HasSchematic,
                    jobsets = Jobsets.Find(p).Select(f => Jobsets.Name(p, f)).ToArray(),
                    variants = p.Variants(),
                    modified = new[] { p.ProjectFile, p.BoardFile, p.SchematicFile }
                        .Where(File.Exists).Select(File.GetLastWriteTime).Max(),
                })
                .OrderByDescending(p => p.modified)
                .ToList();
            return new { folders, count = projects.Count, projects };
        });

    [McpServerTool(Name = "kicad_launch")]
    [Description("Starts KiCad if it is not running and waits until its API answers. With a project, its board opens " +
                 "in the PCB editor (or the project in the project manager if openBoard is false).")]
    public Task<string> Launch(
        [Description("Project name, folder, or .kicad_pro/.kicad_pcb path. Optional.")] string? project = null,
        [Description("Open the project's board in the PCB editor (needed by the board tools).")] bool openBoard = true,
        CancellationToken ct = default)
        => ToolJson.Run(async () =>
        {
            var p = project is null ? null : locator.Resolve(project);
            var running = launcher.RunningInstances();

            if (running.Count > 0)
            {
                // Throws with an explanation when no running instance's API answers.
                await session.ConnectAsync(null, ct);

                var launched = false;
                if (p is not null && openBoard && p.HasBoard)
                {
                    // Uses the instance that has the board open, or opens it in a new PCB editor.
                    launched = (await session.GetBoardAsync(p, ct)).Connection.Launched;
                }

                return new
                {
                    launched,
                    message = launched
                        ? $"KiCad was already running; {p!.BoardFile} was opened in a new PCB editor."
                        : "KiCad is already running and its API answers.",
                    running = launcher.RunningInstances().Select(r => new { r.Pid, r.Name, window = r.MainWindowTitle }),
                    openBoards = (await session.AllOpenBoardsAsync(ct)).Select(KiCadSession.Describe),
                };
            }

            var file = p is null ? null : openBoard && p.HasBoard ? p.BoardFile : p.ProjectFile;
            var apiEnabled = launcher.IsApiServerEnabled();
            var pid = launcher.Launch(file);

            if (apiEnabled == false)
            {
                return new
                {
                    launched = true,
                    pid,
                    opened = file,
                    apiReachable = false,
                    message = "KiCad was started, but its API server is off, so the board tools cannot control it. " +
                              "Tick Preferences > Plugins > \"Enable KiCad API\" and restart KiCad.",
                };
            }

            await session.WaitForApiAsync(TimeSpan.FromSeconds(store.Load().LaunchTimeoutSeconds), ct);
            return new { launched = true, pid, opened = file, apiReachable = true };
        });

    [McpServerTool(Name = "kicad_enable_api_server", Destructive = false, Idempotent = true)]
    [Description("Turns on KiCad's \"Enable KiCad API\" setting (Preferences > Plugins) in KiCad's settings file, so this " +
                 "server can control the editors. KiCad must be closed. A backup of the settings file is kept.")]
    public Task<string> EnableApiServer(
        [Description("True to enable (default), false to disable.")] bool enable = true)
        => ToolJson.Run(() =>
        {
            var path = launcher.SetApiServerEnabled(enable);
            return new { settingsFile = path, apiServerEnabled = enable, backup = path + ".kicad-mcp-net.bak" };
        });

    private static string CheckFolder(string folder)
    {
        // Without a trailing separator, so "C:\a\" and "C:\a" are the same folder (a root keeps its separator).
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.ExpandEnvironmentVariables(folder)));
        if (!Directory.Exists(full)) throw new InvalidOperationException($"Folder '{full}' does not exist.");
        return full;
    }
}
