using System.Text.Json.Serialization;

namespace KiCad_MCP_NET.Config;

/// <summary>
/// User settings, stored as JSON in ~/kicad-mcp-net/config.json.
/// Every property is optional: anything left null is detected at run time.
/// </summary>
public sealed class KiCadMcpConfig
{
    /// <summary>Full path to kicad.exe (the project manager). kicad-cli, pcbnew and the NNG library are looked up next to it.</summary>
    [JsonPropertyName("kicadExe")]
    public string? KiCadExe { get; set; }

    /// <summary>Full path to kicad-cli. Null means "next to KiCadExe".</summary>
    [JsonPropertyName("kicadCli")]
    public string? KiCadCli { get; set; }

    /// <summary>
    /// Full path to the NNG library KiCad's API uses (nng.dll, libnng.dylib or libnng.so.1).
    /// Null means: look next to KiCad, then in the system library folders.
    /// </summary>
    [JsonPropertyName("nngLibrary")]
    public string? NngLibrary { get; set; }

    /// <summary>Folders searched (recursively) when a project is given by name instead of by path.</summary>
    public List<string> ProjectsFolders { get; set; } = [];

    /// <summary>Start KiCad automatically when a tool needs the IPC API and no KiCad is running.</summary>
    public bool AutoLaunch { get; set; } = true;

    /// <summary>How long to wait for a launched KiCad to answer API requests.</summary>
    public int LaunchTimeoutSeconds { get; set; } = 90;

    /// <summary>
    /// IPC API socket URL, e.g. "ipc://C:\Users\me\AppData\Local\Temp\kicad\api.sock".
    /// Null means: KICAD_API_SOCKET if set, otherwise KiCad's default location.
    /// </summary>
    public string? ApiSocket { get; set; }

    /// <summary>Where fabrication outputs go. Relative paths are resolved against the project folder. Default "fab".</summary>
    public string FabOutputFolder { get; set; } = "fab";

    [JsonIgnore]
    public string? SourcePath { get; set; }
}
