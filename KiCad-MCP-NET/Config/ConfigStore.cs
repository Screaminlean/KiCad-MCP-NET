using System.Text.Json;
using System.Text.Json.Serialization;
using KiCad_MCP_NET.KiCad;

namespace KiCad_MCP_NET.Config;

/// <summary>
/// Loads and saves the config file. The file is re-read on every <see cref="Load"/> so that
/// hand edits take effect without restarting the server.
/// </summary>
public sealed class ConfigStore
{
    /// <summary>Overrides the config folder (mainly for testing).</summary>
    public const string HomeEnvVar = "KICAD_MCP_NET_HOME";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly Lock _lock = new();

    public string ConfigDirectory { get; } =
        Environment.GetEnvironmentVariable(HomeEnvVar) is { Length: > 0 } home
            ? Path.GetFullPath(home)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "kicad-mcp-net");

    public string ConfigPath => Path.Combine(ConfigDirectory, "config.json");

    /// <summary>Reads the config, creating it with detected defaults the first time.</summary>
    public KiCadMcpConfig Load()
    {
        lock (_lock)
        {
            if (!File.Exists(ConfigPath))
            {
                var created = CreateDefault();
                SaveUnlocked(created);
                return created;
            }

            try
            {
                // An editor may be saving the file at this moment: it can be locked, briefly missing, or
                // half written. Try again a few times before reporting it.
                var config = WithRetry(() =>
                    JsonSerializer.Deserialize<KiCadMcpConfig>(ReadShared(ConfigPath), JsonOptions)
                    ?? new KiCadMcpConfig(), retryInvalidJson: true);
                config.ProjectsFolders ??= [];
                config.SourcePath = ConfigPath;
                return config;
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException($"Config file {ConfigPath} is not valid JSON: {ex.Message}", ex);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"Could not read config file {ConfigPath}: {ex.Message}", ex);
            }
        }
    }

    public void Save(KiCadMcpConfig config)
    {
        lock (_lock) SaveUnlocked(config);
    }

    private void SaveUnlocked(KiCadMcpConfig config)
    {
        Directory.CreateDirectory(ConfigDirectory);
        var tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(config, JsonOptions));
        try
        {
            // Replacing the file fails while another program has it open without delete sharing.
            WithRetry(() => { File.Move(tmp, ConfigPath, overwrite: true); return true; });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(tmp); } catch (IOException) { }
            throw new InvalidOperationException(
                $"Could not save config file {ConfigPath}, because another program has it open: {ex.Message}", ex);
        }
        config.SourcePath = ConfigPath;
    }

    /// <summary>Delays between attempts; one more attempt follows the last delay.</summary>
    private static readonly int[] RetryDelaysMs = [50, 100, 200, 400];

    /// <summary>
    /// Runs <paramref name="action"/>, trying again after a short delay if the file is in use
    /// (or, with <paramref name="retryInvalidJson"/>, does not parse yet).
    /// </summary>
    private static T WithRetry<T>(Func<T> action, bool retryInvalidJson = false)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return action();
            }
            catch (Exception ex) when (attempt < RetryDelaysMs.Length &&
                                       (ex is IOException or UnauthorizedAccessException ||
                                        (retryInvalidJson && ex is JsonException)))
            {
                Thread.Sleep(RetryDelaysMs[attempt]);
            }
        }
    }

    /// <summary>Reads the file without blocking an editor that has it open, or that replaces it.</summary>
    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static KiCadMcpConfig CreateDefault()
    {
        var config = new KiCadMcpConfig { KiCadExe = KiCadInstall.DetectKiCadExe() };

        // KiCad's own default projects folder, e.g. Documents\KiCad\10.0\projects.
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var kicadDocs = Path.Combine(documents, "KiCad");
        if (Directory.Exists(kicadDocs))
        {
            var newest = Directory.GetDirectories(kicadDocs)
                .Select(d => (dir: d, ver: Version.TryParse(Path.GetFileName(d), out var v) ? v : null))
                .Where(x => x.ver is not null)
                .OrderByDescending(x => x.ver)
                .Select(x => Path.Combine(x.dir, "projects"))
                .FirstOrDefault(Directory.Exists);
            if (newest is not null) config.ProjectsFolders.Add(newest);
        }

        return config;
    }
}
