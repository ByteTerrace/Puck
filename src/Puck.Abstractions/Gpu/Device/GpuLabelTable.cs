using System.Collections.Concurrent;

namespace Puck.Abstractions.Gpu;

/// <summary>
/// Numbers a device's command-scope labels (<see cref="IGpuRecorder.BeginDebugGroup"/>) for markers the device writes
/// as 32-bit values: a queue's breadcrumbs (<see cref="GpuQueueBreadcrumbs"/>) and a Vulkan device's loss checkpoints.
/// A label keeps the number it was first given, from one up; zero names no label. Labels are the passes' own names, a
/// set that a device's lifetime bounds. Thread-safe; a label already numbered is looked up without a lock.
/// </summary>
public sealed class GpuLabelTable {
    private readonly ConcurrentDictionary<string, uint> m_numbers = new(comparer: StringComparer.Ordinal);
    private readonly List<string> m_labels = [];
    private readonly Lock m_gate = new();

    /// <summary>Returns a label's number, giving it the next one the first time it is seen.</summary>
    /// <param name="label">The label.</param>
    /// <returns>The label's number, one or more.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="label"/> is <see langword="null"/>.</exception>
    public uint Number(string label) {
        ArgumentNullException.ThrowIfNull(argument: label);

        if (m_numbers.TryGetValue(key: label, value: out var number)) { return number; }
        lock (m_gate) {
            if (m_numbers.TryGetValue(key: label, value: out number)) { return number; }
            m_labels.Add(item: label);
            number = ((uint)m_labels.Count);
            // Published after the list holds the label, so a number read from the map always names a label.
            m_numbers[label] = number;

            return number;
        }
    }
    /// <summary>Returns the label a number was given.</summary>
    /// <param name="number">The number, as <see cref="Number"/> returned it or as a device wrote it.</param>
    /// <returns>The label, or <see langword="null"/> for zero or a number never given.</returns>
    public string? Label(uint number) {
        lock (m_gate) {
            return (((number > 0) && (number <= m_labels.Count)) ? m_labels[((int)(number - 1))] : null);
        }
    }
}
