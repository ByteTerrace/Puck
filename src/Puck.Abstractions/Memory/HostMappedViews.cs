using System.Collections.Concurrent;

namespace Puck.Abstractions.Memory;

/// <summary>
/// The host views of graphics memory the engine's own backends had a driver map into the process (a Direct3D 12
/// resource's <c>Map</c>, a Vulkan block's <c>vkMapMemory</c>), each named by the memory family the device ledger
/// charges it to. A walk of the process's address space reads it to name the owner of each view it finds, so the walk's
/// mapped and driver-mapped bytes split into the part a ledger already charges and the part no owner of the engine
/// made. Process-wide, as the address space is.
/// <para>
/// Invariant: a view is listed from the call that mapped it until the call that releases the native object it maps.
/// The backends' one map door adds it (<c>DirectXCommandCalls.Map</c>, the Vulkan arena's block mapping) and their one
/// release door removes it (<c>DirectXDeviceMemory.CountReleased</c>, the arena's block release), each keyed by the
/// native object's handle, which the release names.
/// </para>
/// </summary>
public static class HostMappedViews {
    private static readonly ConcurrentDictionary<nint, HostMappedView> Views = [];

    /// <summary>Lists a view a backend mapped, replacing any view listed under the same native object.</summary>
    /// <param name="key">The native object the view maps (a resource, a memory block), whose release removes it.</param>
    /// <param name="address">The view's first host address.</param>
    /// <param name="bytes">The bytes the view spans.</param>
    /// <param name="name">The memory family the ledger charges the object to.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bytes"/> is negative.</exception>
    public static void Add(nint key, nint address, long bytes, string name) {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        if ((key == 0) || (address == 0)) { return; }
        Views[key] = new HostMappedView(Address: address, Bytes: bytes, Name: name);
    }
    /// <summary>Ends the view listed under a native object, as the object is released; nothing when none is.</summary>
    /// <param name="key">The native object.</param>
    public static void Remove(nint key) {
        if ((key != 0) && !Views.IsEmpty) { _ = Views.TryRemove(key: key, value: out _); }
    }
    /// <summary>Reads the views listed now, by address.</summary>
    /// <returns>The views, lowest address first.</returns>
    public static HostMappedView[] Read() {
        var views = Views.Values.ToArray();

        Array.Sort(array: views, comparison: static (left, right) => left.Address.CompareTo(value: right.Address));
        return views;
    }
}
/// <summary>One host view a backend mapped (<see cref="HostMappedViews"/>).</summary>
/// <param name="Address">Its first host address.</param>
/// <param name="Bytes">The bytes it spans.</param>
/// <param name="Name">The memory family the ledger charges it to.</param>
public readonly record struct HostMappedView(nint Address, long Bytes, string Name);
