using System.Reflection;
using System.Runtime.InteropServices;

namespace KiCad_MCP_NET.Ipc;

/// <summary>
/// Minimal P/Invoke surface for NNG 1.x, enough for a REQ socket.
/// The library is KiCad's own nng.dll, located through <see cref="LibraryLocator"/>.
/// </summary>
internal static partial class Nng
{
    private const string Lib = "nng";

    public const int FlagAlloc = 1;
    public const int ETimedOut = 5;
    public const int EConnRefused = 6;
    public const int ENoEnt = 3;

    /// <summary>Returns the path of the nng library to load (or null to use the default search).</summary>
    public static Func<string?>? LibraryLocator { get; set; }

    private static int _resolverInstalled;

    public static void InstallResolver()
    {
        if (Interlocked.Exchange(ref _resolverInstalled, 1) == 1) return;
        NativeLibrary.SetDllImportResolver(typeof(Nng).Assembly, Resolve);
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name != Lib) return IntPtr.Zero;

        var path = LibraryLocator?.Invoke();
        if (path is not null && NativeLibrary.TryLoad(path, out var handle)) return handle;

        // Linux distributions install only the versioned name (libnng.so.1) unless the -dev package is there;
        // the dynamic loader still finds it by that name in folders this server does not list.
        if (OperatingSystem.IsLinux() && NativeLibrary.TryLoad("libnng.so.1", out handle)) return handle;
        return NativeLibrary.TryLoad(name, assembly, searchPath, out handle) ? handle : IntPtr.Zero;
    }

    // nng_socket is a struct holding one uint32, passed by value.
    [LibraryImport(Lib, EntryPoint = "nng_req0_open")]
    public static partial int Req0Open(out uint socket);

    [LibraryImport(Lib, EntryPoint = "nng_dial", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int Dial(uint socket, string url, IntPtr dialer, int flags);

    [LibraryImport(Lib, EntryPoint = "nng_socket_set_ms", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int SetMs(uint socket, string option, int milliseconds);

    [LibraryImport(Lib, EntryPoint = "nng_send")]
    public static unsafe partial int Send(uint socket, byte* data, nuint size, int flags);

    [LibraryImport(Lib, EntryPoint = "nng_recv")]
    public static partial int Recv(uint socket, out IntPtr data, ref nuint size, int flags);

    [LibraryImport(Lib, EntryPoint = "nng_free")]
    public static partial void Free(IntPtr data, nuint size);

    [LibraryImport(Lib, EntryPoint = "nng_close")]
    public static partial int Close(uint socket);

    [LibraryImport(Lib, EntryPoint = "nng_strerror")]
    private static partial IntPtr StrError(int error);

    public static string ErrorText(int error) => Marshal.PtrToStringUTF8(StrError(error)) ?? $"NNG error {error}";
}

public sealed class NngException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>The NNG library could not be loaded, so KiCad's API cannot be used at all.</summary>
public sealed class NngLibraryNotFoundException(string message, Exception inner) : InvalidOperationException(message, inner);
