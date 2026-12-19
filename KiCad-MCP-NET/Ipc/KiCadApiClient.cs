using System.Runtime.InteropServices;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using KiCad_MCP_NET.Config;
using KiCad_MCP_NET.KiCad;
using Kiapi.Common;

namespace KiCad_MCP_NET.Ipc;

/// <summary>KiCad answered, but with an error status.</summary>
public sealed class KiCadApiException(ApiStatusCode status, string message) : Exception(message)
{
    public ApiStatusCode Status { get; } = status;
}

/// <summary>
/// Client for KiCad's IPC API: protobuf ApiRequest/ApiResponse envelopes over an NNG REQ socket.
/// A fresh socket is used per request, so a restarted KiCad is picked up without reconnect logic.
/// Only a running KiCad GUI serves the API, and only when "Enable KiCad API" is on in Preferences.
/// </summary>
public sealed class KiCadApiClient
{
    private readonly ConfigStore _store;
    private readonly KiCadInstall _install;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _clientName = $"kicad-mcp-net-{Environment.ProcessId}";
    private string _kicadToken = "";

    public KiCadApiClient(ConfigStore store, KiCadInstall install)
    {
        _store = store;
        _install = install;
        Nng.LibraryLocator = () => install.NngLibrary;
        Nng.InstallResolver();
    }

    private volatile string? _selectedSocket;

    /// <summary>
    /// The socket URL in use: config, then KICAD_API_SOCKET, then the instance selected with
    /// <see cref="UseSocket"/>, then KiCad's default.
    /// </summary>
    public string SocketUrl => PinnedSocket ?? _selectedSocket ?? DefaultSocketUrl;

    /// <summary>A socket fixed by config or KICAD_API_SOCKET; when set, other instances are never searched.</summary>
    public string? PinnedSocket
    {
        get
        {
            var configured = _store.Load().ApiSocket;
            if (!string.IsNullOrWhiteSpace(configured)) return configured;
            var env = Environment.GetEnvironmentVariable("KICAD_API_SOCKET");
            return string.IsNullOrWhiteSpace(env) ? null : env;
        }
    }

    /// <summary>Talks to another KiCad instance from now on (null = KiCad's default socket).</summary>
    public void UseSocket(string? url)
    {
        if (!string.Equals(url, _selectedSocket, StringComparison.OrdinalIgnoreCase))
            _kicadToken = ""; // a different instance has a different token
        _selectedSocket = url;
    }

    /// <summary>
    /// KiCad's default socket. KiCad puts it in a kicad folder in its temp folder: %TEMP% on Windows, /tmp on
    /// macOS and Linux, and for a Flatpak the sandbox's own temp folder, which the host sees in the app's cache.
    /// </summary>
    public string DefaultSocketUrl => "ipc://" + Path.Combine(SocketFolder(), "api.sock");

    private string SocketFolder()
    {
        if (OperatingSystem.IsWindows()) return Path.Combine(Path.GetTempPath(), "kicad");
        try
        {
            if (KiCadPackages.SocketFolder(_install.Packaging,
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) is { } sandboxed)
                return sandboxed;
        }
        catch (InvalidOperationException)
        {
            // KiCad not found: use the usual place.
        }
        return "/tmp/kicad";
    }

    /// <summary>
    /// API sockets that exist right now. On Windows NNG's ipc transport uses named pipes, so they can be listed.
    /// A second KiCad instance listens on api-&lt;pid&gt;.sock.
    /// </summary>
    public List<string> DiscoverSockets()
    {
        var found = new List<string>();
        try
        {
            if (OperatingSystem.IsWindows())
            {
                found.AddRange(Directory.GetFiles(@"\\.\pipe\")
                    .Select(p => p[@"\\.\pipe\".Length..])
                    .Where(p => p.Contains(@"\kicad\api", StringComparison.OrdinalIgnoreCase)
                                && p.EndsWith(".sock", StringComparison.OrdinalIgnoreCase))
                    .Select(p => "ipc://" + p));
            }
            else if (Directory.Exists(SocketFolder()))
            {
                found.AddRange(Directory.GetFiles(SocketFolder(), "api*.sock").Select(p => "ipc://" + p));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return found;
    }

    /// <summary>Sends one command and unpacks the reply as <typeparamref name="TResponse"/>.</summary>
    public async Task<TResponse> SendAsync<TResponse>(IMessage command, TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
        where TResponse : IMessage<TResponse>, new()
    {
        var response = await SendRawAsync(command, timeout, cancellationToken);
        if (response.Message is null || response.Message.TypeUrl.Length == 0)
            return new TResponse();
        if (!response.Message.Is(new TResponse().Descriptor))
            throw new InvalidOperationException(
                $"KiCad replied with {response.Message.TypeUrl}, expected {new TResponse().Descriptor.FullName}.");
        return response.Message.Unpack<TResponse>();
    }

    /// <summary>Sends a command, retrying while KiCad reports it is busy or still starting.</summary>
    public async Task<ApiResponse> SendRawAsync(IMessage command, TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var request = new ApiRequest
        {
            Header = new ApiRequestHeader { ClientName = _clientName, KicadToken = _kicadToken },
            Message = Any.Pack(command),
        };
        var bytes = request.ToByteArray();
        var url = SocketUrl;
        var timeoutMs = (int)(timeout ?? TimeSpan.FromSeconds(30)).TotalMilliseconds;

        for (var attempt = 0; ; attempt++)
        {
            ApiResponse response;
            await _gate.WaitAsync(cancellationToken);
            try
            {
                var reply = await Task.Run(() => Exchange(url, bytes, timeoutMs), cancellationToken);
                response = ApiResponse.Parser.ParseFrom(reply);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                throw LibraryNotFound(ex);
            }
            finally
            {
                _gate.Release();
            }

            var status = response.Status?.Status ?? ApiStatusCode.AsUnknown;
            if (status == ApiStatusCode.AsOk)
            {
                // Remember which KiCad instance answered; requests are then rejected if another one takes over.
                if (response.Header?.KicadToken is { Length: > 0 } token) _kicadToken = token;
                return response;
            }

            if (status == ApiStatusCode.AsTokenMismatch && _kicadToken.Length > 0)
            {
                // KiCad was restarted. Forget the old instance and retry once.
                _kicadToken = "";
                request.Header.KicadToken = "";
                bytes = request.ToByteArray();
                continue;
            }

            if (status is ApiStatusCode.AsBusy or ApiStatusCode.AsNotReady && attempt < 20)
            {
                await Task.Delay(500, cancellationToken);
                continue;
            }

            throw new KiCadApiException(status,
                $"KiCad rejected {command.Descriptor.Name}: {status}" +
                (string.IsNullOrEmpty(response.Status?.ErrorMessage) ? "" : $" - {response.Status.ErrorMessage}"));
        }
    }

    private NngLibraryNotFoundException LibraryNotFound(Exception ex)
    {
        var lookup = _install.FindNngLibrary();
        var message = lookup switch
        {
            { Error: { } error } => error,
            { Path: { } path } => $"KiCad's NNG library {path} could not be loaded: {ex.Message}",
            _ => "KiCad's NNG library, which the board tools need to talk to KiCad, was not found. Looked for: " +
                 string.Join(", ", lookup.Searched) + ".",
        };
        return new NngLibraryNotFoundException(
            message + $" Set nngLibrary to the library's full path in {_store.ConfigPath}.", ex);
    }

    /// <summary>True if something answers on the API socket.</summary>
    public async Task<bool> IsReachableAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await SendAsync<Kiapi.Common.Commands.GetVersionResponse>(new Kiapi.Common.Commands.GetVersion(),
                TimeSpan.FromSeconds(3), cancellationToken);
            return true;
        }
        catch (NngException)
        {
            return false;
        }
        catch (KiCadApiException ex) when (ex.Status == ApiStatusCode.AsNotReady)
        {
            return false;
        }
    }

    private static unsafe byte[] Exchange(string url, byte[] request, int timeoutMs)
    {
        Check(Nng.Req0Open(out var socket), "open socket", url);
        try
        {
            Nng.SetMs(socket, "send-timeout", timeoutMs);
            Nng.SetMs(socket, "recv-timeout", timeoutMs);
            Check(Nng.Dial(socket, url, IntPtr.Zero, 0), "connect to", url);

            fixed (byte* p = request)
                Check(Nng.Send(socket, p, (nuint)request.Length, 0), "send to", url);

            nuint size = 0;
            Check(Nng.Recv(socket, out var data, ref size, Nng.FlagAlloc), "receive from", url);
            try
            {
                var reply = new byte[(int)size];
                Marshal.Copy(data, reply, 0, reply.Length);
                return reply;
            }
            finally
            {
                Nng.Free(data, size);
            }
        }
        finally
        {
            Nng.Close(socket);
        }
    }

    private static void Check(int rc, string what, string url)
    {
        if (rc != 0)
            throw new NngException(rc, $"Could not {what} KiCad's API socket {url}: {Nng.ErrorText(rc)}");
    }
}
