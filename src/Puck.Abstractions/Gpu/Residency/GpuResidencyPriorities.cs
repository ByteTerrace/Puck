using System.Collections.Concurrent;

namespace Puck.Abstractions.Gpu;

/// <summary>
/// The residency priority each owner's device memory is created at, kept by one device's memory ledger
/// (<see cref="GpuDeviceMemoryWork.Priorities"/>). It is the one table both backends read: a memory block is made at the
/// priority of the object that prompts it, and the block's key says which priority it holds, so a block never mixes
/// priorities. An owner is the text <see cref="GpuObjectName.MemoryOwnerOf"/> gives, the key the memory account reserves
/// under. Thread-safe.
/// </summary>
public sealed class GpuResidencyPriorities {
    private readonly ConcurrentDictionary<string, GpuResidencyPriority> m_owners = new(comparer: StringComparer.Ordinal);

    /// <summary>Sets the priority an owner's objects are created at from now on; objects it already holds keep theirs.</summary>
    /// <param name="owner">The owner (<see cref="GpuObjectName.MemoryOwner"/>).</param>
    /// <param name="priority">The priority; <see cref="GpuResidencyPriority.Normal"/> returns the owner to the default.</param>
    /// <exception cref="ArgumentException"><paramref name="owner"/> is <see langword="null"/> or empty.</exception>
    public void Prefer(string owner, GpuResidencyPriority priority) {
        ArgumentException.ThrowIfNullOrEmpty(argument: owner);

        if (priority == GpuResidencyPriority.Normal) {
            _ = m_owners.TryRemove(key: owner, value: out _);
        } else {
            m_owners[owner] = priority;
        }
    }
    /// <summary>Returns the priority the objects of a family are created at.</summary>
    /// <param name="family">The family the object's memory is attributed to (<see cref="GpuObjectName.MemoryFamily"/>).</param>
    /// <returns>The priority of the family's owner, <see cref="GpuResidencyPriority.Normal"/> when none was set.</returns>
    public GpuResidencyPriority Of(string family) =>
        ((!m_owners.IsEmpty && m_owners.TryGetValue(key: GpuObjectName.MemoryOwnerOf(family: family), value: out var priority))
            ? priority
            : GpuResidencyPriority.Normal);
}
