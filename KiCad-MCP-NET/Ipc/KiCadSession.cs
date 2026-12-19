using KiCad_MCP_NET.Config;
using KiCad_MCP_NET.KiCad;
using Kiapi.Common.Commands;
using Kiapi.Common.Types;

namespace KiCad_MCP_NET.Ipc;

/// <summary>
/// Gets the server to a usable IPC connection: finds a KiCad whose API answers (searching every running
/// instance), starts KiCad when needed (if autoLaunch is on), and finds the open board a tool should act on.
/// </summary>
public sealed class KiCadSession(KiCadApiClient api, KiCadLauncher launcher, ConfigStore store)
{
    public KiCadApiClient Api => api;

    public sealed record ConnectResult(bool Launched, int? LaunchedPid, string Version);

    /// <summary>Makes sure some KiCad's API answers, launching KiCad on <paramref name="openFile"/> when allowed.</summary>
    public async Task<ConnectResult> ConnectAsync(string? openFile, CancellationToken ct)
    {
        if (await api.IsReachableAsync(ct) || await SelectAnyReachableAsync(ct))
            return new ConnectResult(false, null, await VersionAsync(ct));

        var config = store.Load();
        var running = launcher.RunningInstances();

        if (running.Count > 0)
            throw new InvalidOperationException(NotReachableMessage(running));

        if (!config.AutoLaunch)
            throw new InvalidOperationException(
                "KiCad is not running and autoLaunch is off. Start KiCad, call kicad_launch, or turn autoLaunch on with kicad_set_config.");

        if (launcher.IsApiServerEnabled() == false)
            throw new InvalidOperationException(ApiDisabledMessage());

        var pid = launcher.Launch(openFile);
        await WaitForApiAsync(TimeSpan.FromSeconds(config.LaunchTimeoutSeconds), ct);
        return new ConnectResult(true, pid, await VersionAsync(ct));
    }

    public async Task WaitForApiAsync(TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await api.IsReachableAsync(ct) || await SelectAnyReachableAsync(ct)) return;
            await Task.Delay(1000, ct);
        }
        throw new TimeoutException(
            $"KiCad was started but its API did not answer at {api.SocketUrl} within {timeout.TotalSeconds:0} s. " +
            "It may be waiting on a dialog (first-run setup, file recovery). Check the KiCad window, then retry.");
    }

    public sealed record BoardContext(DocumentSpecifier Document, ConnectResult Connection);

    /// <summary>
    /// The open board to work on. With a project, the instance that has its board open is used; when no
    /// instance has it and autoLaunch is on, it is opened in a new PCB editor. Without a project, the
    /// single open board is used.
    /// </summary>
    public async Task<BoardContext> GetBoardAsync(KiCadProject? project, CancellationToken ct)
    {
        var connection = await ConnectAsync(project?.RequireBoard(), ct);
        var timeout = TimeSpan.FromSeconds(store.Load().LaunchTimeoutSeconds);

        // A freshly launched editor may take a moment to finish loading the board.
        var deadline = DateTime.UtcNow + (connection.Launched ? timeout : TimeSpan.Zero);
        var launchedForBoard = false;

        while (true)
        {
            var (match, all) = await FindBoardAsync(project, ct);
            if (match is not null) return new BoardContext(match, connection);

            if (project is null && all.Count > 1)
                throw new InvalidOperationException("Several boards are open; pass the project. Open: " +
                                                    string.Join(", ", all.Select(Describe)));

            // KiCad runs, but not with this board: open it in its own PCB editor.
            if (project is not null && !connection.Launched && !launchedForBoard && CanLaunchFor(project, out var refusal))
            {
                var pid = launcher.Launch(project.BoardFile);
                launchedForBoard = true;
                connection = connection with { Launched = true, LaunchedPid = pid };
                deadline = DateTime.UtcNow + timeout;
                await Task.Delay(1000, ct);
                continue;
            }

            if (DateTime.UtcNow >= deadline)
            {
                var open = all.Count == 0 ? "No board is open in KiCad." : "Open boards: " + string.Join(", ", all.Select(Describe)) + ".";
                if (all.Count == 0 && launcher.RunningInstances().All(r => r.Name == "kicad"))
                    open += " Only the project manager is running; KiCad 10's API cannot open the PCB editor from it.";

                string advice;
                if (project is null)
                    advice = " Open one in the PCB editor, or pass a project.";
                else if (launchedForBoard)
                    advice = $" A PCB editor was started for {project.BoardFile}, but the board did not appear within " +
                             $"{timeout.TotalSeconds:0} s. It may be waiting on a dialog; check the KiCad window.";
                else
                    advice = " " + (CanLaunchFor(project, out var why) ? $"Open {project.BoardFile} in KiCad's PCB editor and retry." : why);
                throw new InvalidOperationException(open + advice);
            }
            await Task.Delay(1000, ct);
        }
    }

    /// <summary>
    /// Looks for the board in the current instance, then in every other running instance, and switches
    /// to the instance that has it. Returns every open board seen, for messages.
    /// </summary>
    private async Task<(DocumentSpecifier? Match, List<DocumentSpecifier> All)> FindBoardAsync(KiCadProject? project, CancellationToken ct)
    {
        var current = api.SocketUrl;
        var candidates = new List<string> { current };
        if (api.PinnedSocket is null)
            candidates.AddRange(KiCadApiClient.DiscoverSockets().Where(s => !string.Equals(s, current, StringComparison.OrdinalIgnoreCase)));

        var all = new List<DocumentSpecifier>();
        DocumentSpecifier? match = null;
        string? matchSocket = null;

        foreach (var socket in candidates)
        {
            if (api.PinnedSocket is null) api.UseSocket(SocketOrDefault(socket));
            if (!await api.IsReachableAsync(ct)) continue;

            var docs = await OpenBoardsAsync(ct);
            all.AddRange(docs);
            if (project is not null && match is null && docs.FirstOrDefault(d => IsBoardOf(d, project)) is { } m)
            {
                (match, matchSocket) = (m, socket);
            }
            else if (project is null && docs.Count > 0 && matchSocket is null)
            {
                (match, matchSocket) = (docs[0], socket);
            }
        }

        if (project is null && all.Count != 1) match = null;
        if (api.PinnedSocket is null) api.UseSocket(SocketOrDefault(matchSocket ?? current));
        return (match, all);
    }

    /// <summary>Switches to the first running instance that answers, if any.</summary>
    private async Task<bool> SelectAnyReachableAsync(CancellationToken ct)
    {
        if (api.PinnedSocket is not null) return false;
        var original = api.SocketUrl;
        foreach (var socket in KiCadApiClient.DiscoverSockets())
        {
            api.UseSocket(SocketOrDefault(socket));
            if (await api.IsReachableAsync(ct)) return true;
        }
        api.UseSocket(SocketOrDefault(original));
        return false;
    }

    private static string? SocketOrDefault(string socket) =>
        string.Equals(socket, KiCadApiClient.DefaultSocketUrl, StringComparison.OrdinalIgnoreCase) ? null : socket;

    /// <summary>Whether a new PCB editor may be started for the project's board.</summary>
    private bool CanLaunchFor(KiCadProject project, out string refusal)
    {
        refusal = "";
        if (!store.Load().AutoLaunch)
        {
            refusal = $"Open {project.BoardFile} in KiCad's PCB editor and retry (autoLaunch is off).";
            return false;
        }
        if (launcher.IsApiServerEnabled() == false)
        {
            refusal = ApiDisabledMessage();
            return false;
        }
        if (OperatingSystem.IsWindows() && launcher.IsRunning)
        {
            // KiCad 10 names a second instance's socket api-<pid>.sock only if api.sock exists as a file.
            // On Windows the socket is a named pipe, so the check fails and the second instance gets no API.
            refusal = $"Open {project.BoardFile} in the KiCad that is already running, or close KiCad and retry. " +
                      "On Windows only the first KiCad instance serves the API, so a second PCB editor could not be controlled.";
            return false;
        }
        var lockFile = Path.Combine(project.Directory, "~" + Path.GetFileName(project.BoardFile) + ".lck");
        if (File.Exists(lockFile))
        {
            refusal = $"{project.BoardFile} is open in a KiCad whose API this server cannot reach (or a crashed KiCad " +
                      $"left the lock file {lockFile}). Enable the API in that KiCad, or close it and retry.";
            return false;
        }
        return true;
    }

    /// <summary>Open boards. Empty when no PCB editor is open (KiCad then reports the request as unhandled).</summary>
    public async Task<List<DocumentSpecifier>> OpenBoardsAsync(CancellationToken ct)
    {
        try
        {
            var response = await api.SendAsync<GetOpenDocumentsResponse>(
                new GetOpenDocuments { Type = DocumentType.DoctypePcb }, cancellationToken: ct);
            return response.Documents.ToList();
        }
        catch (KiCadApiException ex) when (ex.Status == Kiapi.Common.ApiStatusCode.AsUnhandled)
        {
            return [];
        }
    }

    /// <summary>Open boards across every reachable KiCad instance.</summary>
    public async Task<List<DocumentSpecifier>> AllOpenBoardsAsync(CancellationToken ct) => (await FindBoardAsync(null, ct)).All;

    public static string Describe(DocumentSpecifier doc) =>
        doc.Project is { Path.Length: > 0 } p
            ? Path.Combine(p.Path, doc.BoardFilename)
            : doc.BoardFilename;

    private static bool IsBoardOf(DocumentSpecifier doc, KiCadProject project)
    {
        var fileName = Path.GetFileName(doc.BoardFilename);
        if (!string.Equals(fileName, Path.GetFileName(project.BoardFile), StringComparison.OrdinalIgnoreCase)) return false;
        if (doc.Project is not { Path.Length: > 0 } p) return true;
        return string.Equals(Path.GetFullPath(p.Path).TrimEnd('\\', '/'), project.Directory.TrimEnd('\\', '/'),
            StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string> VersionAsync(CancellationToken ct)
    {
        var v = await api.SendAsync<GetVersionResponse>(new GetVersion(), cancellationToken: ct);
        return v.Version?.FullVersion ?? $"{v.Version?.Major}.{v.Version?.Minor}.{v.Version?.Patch}";
    }

    public string NotReachableMessage(IReadOnlyList<KiCadLauncher.RunningKiCad> running)
    {
        var who = string.Join(", ", running.Select(r => $"{r.Name} (pid {r.Pid})"));
        var enabled = launcher.IsApiServerEnabled();

        if (enabled == false)
            return $"KiCad is running ({who}) but its API server is off. In KiCad open Preferences > Plugins, " +
                   "tick \"Enable KiCad API\", then restart KiCad. (Or close KiCad and call kicad_enable_api_server.)";

        var msg = $"KiCad is running ({who}) but its API did not answer";
        msg += api.PinnedSocket is not null
            ? $" at the configured socket {api.PinnedSocket}. Check apiSocket in the config, or clear it to search all instances."
            : ". If \"Enable KiCad API\" was only just ticked, restart KiCad.";
        return msg;
    }

    public string ApiDisabledMessage() =>
        $"KiCad's API server is turned off ({launcher.CommonSettingsPath}: api.enable_server = false), so a launched " +
        "KiCad could not be controlled. Call kicad_enable_api_server, or tick Preferences > Plugins > \"Enable KiCad API\" in KiCad.";
}
