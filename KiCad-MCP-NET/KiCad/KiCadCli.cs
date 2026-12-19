using System.Diagnostics;
using System.Text;

namespace KiCad_MCP_NET.KiCad;

public sealed record CliResult(int ExitCode, string StdOut, string StdErr, string CommandLine)
{
    public string Output => (StdOut + "\n" + StdErr).Trim();

    /// <summary>
    /// What kicad-cli reported besides progress lines, e.g. "Invalid layer name 'X'". kicad-cli often reports
    /// a problem like that and still exits with 0. Font substitutions are left out: they are harmless.
    /// </summary>
    public List<string> Notices() => Output
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"^\d\d:\d\d:\d\d:\s*", ""))
        .Where(l => !l.StartsWith("Plotted to", StringComparison.OrdinalIgnoreCase)
                    && !l.StartsWith("Wrote ", StringComparison.OrdinalIgnoreCase)
                    && !l.StartsWith("Created ", StringComparison.OrdinalIgnoreCase)
                    && !l.StartsWith("Saved ", StringComparison.OrdinalIgnoreCase)
                    && !l.StartsWith("Loading ", StringComparison.OrdinalIgnoreCase)
                    && !l.StartsWith("Done", StringComparison.OrdinalIgnoreCase)
                    && !(l.StartsWith("Font '", StringComparison.Ordinal) && l.Contains("substituting")))
        .Distinct()
        .ToList();
}

/// <summary>Runs kicad-cli. Commands work on the saved files, not on unsaved edits in an open editor.</summary>
public sealed class KiCadCli(KiCadInstall install)
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);

    /// <summary>
    /// A path for a temporary file or folder that kicad-cli can write: the temp folder, or for a Flatpak or Snap
    /// KiCad, a folder inside its sandbox's share of the home folder.
    /// </summary>
    public string TempPath(string name)
    {
        string? dir = null;
        try
        {
            dir = KiCadPackages.ScratchFolder(install.Packaging, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        }
        catch (InvalidOperationException)
        {
            // KiCad not found: running kicad-cli will report that.
        }
        if (dir is null) return Path.Combine(Path.GetTempPath(), name);
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    public async Task<CliResult> RunAsync(IEnumerable<string> args, string? workingDirectory = null,
        TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var command = install.KiCadCli;
        var argList = args.ToList();
        var psi = command.StartInfo(argList);
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.RedirectStandardInput = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardErrorEncoding = Encoding.UTF8;
        psi.WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory;

        var commandLine = "kicad-cli " + string.Join(' ', argList.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start kicad-cli.");
        process.StandardInput.Close();

        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout ?? DefaultTimeout);
        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            if (cancellationToken.IsCancellationRequested) throw;
            throw new TimeoutException($"{commandLine} did not finish within {(timeout ?? DefaultTimeout).TotalMinutes:0.#} minutes.");
        }

        return new CliResult(process.ExitCode, await stdout, await stderr, commandLine);
    }

    /// <summary>Runs a command and throws if kicad-cli reports failure.</summary>
    public async Task<CliResult> RunCheckedAsync(IEnumerable<string> args, string? workingDirectory = null,
        TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(args, workingDirectory, timeout, cancellationToken);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"{result.CommandLine} failed with exit code {result.ExitCode}:\n{result.Output}");
        return result;
    }
}
