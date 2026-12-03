using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using Puck.Vulkan.Interop;

namespace Puck.Vulkan.Tests;

/// <summary>The native entry points a law's fake driver answers with for every name it wires nothing to: an inert one
/// that returns zero, and a fatal one that ends the process, so a law that reaches a command it never wired fails
/// loudly instead of jumping through an address the fake invented.</summary>
internal static unsafe class NativeTraps {
    // Seen by the inert entry point on the thread that observes; a law's fake driver is called on the law's own thread.
    [ThreadStatic]
    private static Action<nint, nint, nint>? Observer;

    /// <summary>Gets an entry point of four pointer-sized arguments that returns zero, telling the thread's observer
    /// (<see cref="Observe"/>) the first three arguments it was called with.</summary>
    public static nint Inert => ((nint)((delegate* unmanaged[Cdecl]<nint, nint, nint, nint, nint>)&Zero));
    /// <summary>Gets an entry point that ends the process on any call.</summary>
    public static nint Fatal => ((nint)((delegate* unmanaged[Cdecl]<void>)&Abort));

    /// <summary>Creates a resolver whose every procedure is <see cref="Inert"/>.</summary>
    /// <returns>The resolver.</returns>
    public static VulkanProcResolver InertProcedures() => new(getDeviceProcAddr: &ResolveInert, getInstanceProcAddr: &ResolveInert);
    /// <summary>Creates a resolver whose every procedure is <see cref="Fatal"/>.</summary>
    /// <returns>The resolver.</returns>
    public static VulkanProcResolver FatalProcedures() => new(getDeviceProcAddr: &ResolveFatal, getInstanceProcAddr: &ResolveFatal);
    /// <summary>Tells <paramref name="observer"/> of every call <see cref="Inert"/> answers on this thread until the
    /// returned scope is disposed.</summary>
    /// <param name="observer">The callback, given the entry point's first three arguments.</param>
    /// <returns>The scope that ends the observation and restores the previous observer.</returns>
    public static IDisposable Observe(Action<nint, nint, nint> observer) {
        var previous = Observer;

        Observer = observer;

        return new Scope(previous: previous);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Abort() => Environment.FailFast(message: "A law reached an unwired native entry point.");
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ResolveFatal(nint handle, byte* name) => Fatal;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ResolveInert(nint handle, byte* name) => Inert;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint Zero(nint first, nint second, nint third, nint fourth) {
        Observer?.Invoke(first, second, third);

        return 0;
    }

    private sealed class Scope(Action<nint, nint, nint>? previous) : IDisposable {
        public void Dispose() => Observer = previous;
    }
}
