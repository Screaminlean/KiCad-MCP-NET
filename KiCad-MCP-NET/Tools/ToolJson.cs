using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol;

namespace KiCad_MCP_NET.Tools;

internal static class ToolJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(object value) => JsonSerializer.Serialize(value, Options);

    /// <summary>
    /// Runs a tool body, turning expected failures into MCP errors whose message reaches the model
    /// (other exceptions are reported by the SDK without their message).
    /// </summary>
    public static async Task<string> Run(Func<Task<object>> body)
    {
        try
        {
            var result = await body();
            return result as string ?? Serialize(result);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException
                                       or UnauthorizedAccessException or FormatException
                                       or Ipc.KiCadApiException or Ipc.NngException)
        {
            throw new McpException(ex.Message, ex);
        }
    }

    public static Task<string> Run(Func<object> body) => Run(() => Task.FromResult(body()));
}
