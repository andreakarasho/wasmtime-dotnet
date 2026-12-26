using System;
using System.Runtime.InteropServices;
using Wasmtime.Interop;

namespace Wasmtime;

public sealed unsafe class Engine : IDisposable
{
    internal wasm_engine_t* Handle;

    public Engine()
    {
        var config = wasm_config_new();

        // Wasmtime takes the hardware exception of a guest that fails and goes on elsewhere,
        // where shadow stacks end the process. The guest then checks by itself, which is slower.
        // https://github.com/bytecodealliance/wasmtime-dotnet/issues/374
        if (HasShadowStacks())
            wasmtime_config_signals_based_traps_set(config, false);

        // For the async components of WASI 0.3, which are not supported here. On by default, it makes
        // an empty call into a component take twice as long.
        wasmtime_config_concurrency_support_set(config, false);

        Handle = wasm_engine_new_with_config(config);
    }

    // On Windows an .exe of .NET 9 or later has them if the CPU does, but for CETCompat=false.
    private static bool HasShadowStacks()
    {
        const int processUserShadowStackPolicy = 15;
        const uint enableUserShadowStack = 1;

        return RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            && GetProcessMitigationPolicy(GetCurrentProcess(), processUserShadowStackPolicy, out var flags, sizeof(uint))
            && (flags & enableUserShadowStack) != 0;
    }

    [DllImport("kernel32")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessMitigationPolicy(IntPtr process, int policy, out uint flags, nuint length);

    private void ReleaseUnmanagedResources()
    {
        if (Handle != null)
        {
            wasm_engine_delete(Handle);
            Handle = null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        ReleaseUnmanagedResources();
        GC.SuppressFinalize(this);
    }

    ~Engine()
    {
        ReleaseUnmanagedResources();
    }
}