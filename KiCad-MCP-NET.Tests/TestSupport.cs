using KiCad_MCP_NET.Config;

namespace KiCad_MCP_NET.Tests;

/// <summary>A fresh folder under the system temp directory, deleted on dispose.</summary>
public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "kicad-mcp-net-tests-" + Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public string File(string relative, string contents)
    {
        var full = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, contents);
        return full;
    }

    public string Dir(string relative) => Directory.CreateDirectory(System.IO.Path.Combine(Path, relative)).FullName;

    /// <summary>Copies a folder from Fixtures/ into this temp folder, so tests can change the copy.</summary>
    public string CopyFixture(string name)
    {
        var source = System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
        var target = System.IO.Path.Combine(Path, name);
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var dest = System.IO.Path.Combine(target, System.IO.Path.GetRelativePath(source, file));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
            System.IO.File.Copy(file, dest);
        }
        return target;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Tests that create a <see cref="ConfigStore"/> point it at a temp folder through the process-wide
/// KICAD_MCP_NET_HOME variable, so they must not run in parallel with each other.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ConfigEnvironment
{
    public const string Name = "Config environment";

    /// <summary>A ConfigStore whose folder is <paramref name="home"/>, optionally with a config file written first.</summary>
    public static ConfigStore Store(string home, string? configJson = null)
    {
        if (configJson is not null)
        {
            Directory.CreateDirectory(home);
            File.WriteAllText(Path.Combine(home, "config.json"), configJson);
        }

        var previous = Environment.GetEnvironmentVariable(ConfigStore.HomeEnvVar);
        Environment.SetEnvironmentVariable(ConfigStore.HomeEnvVar, home);
        try
        {
            return new ConfigStore(); // reads the variable once, in its constructor
        }
        finally
        {
            Environment.SetEnvironmentVariable(ConfigStore.HomeEnvVar, previous);
        }
    }

    /// <summary>JSON string literal for a path, for building config files.</summary>
    public static string Json(string value) => System.Text.Json.JsonSerializer.Serialize(value);
}

/// <summary>
/// A test that only applies on Windows. It is reported as skipped elsewhere, with <paramref name="reason"/>.
/// </summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute(string reason)
    {
        if (!OperatingSystem.IsWindows()) Skip = "Windows only: " + reason;
    }
}

/// <summary>
/// A test that only applies on Linux and macOS. It is reported as skipped on Windows, with <paramref name="reason"/>.
/// </summary>
public sealed class UnixFactAttribute : FactAttribute
{
    public UnixFactAttribute(string reason)
    {
        if (OperatingSystem.IsWindows()) Skip = "Linux and macOS only: " + reason;
    }
}
