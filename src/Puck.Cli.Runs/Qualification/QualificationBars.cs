using System.Diagnostics.CodeAnalysis;
using Puck.World;

namespace Puck.Cli.Qualification;

/// <summary>
/// Turns a threshold that names a device into the bound that device's memory bar gives, read from the
/// <c>render.devices</c> of the world the workload boots. The bar is authored once, in the world; the release profile
/// names the device and never retypes the figure, so the two cannot drift.
/// </summary>
public static class QualificationBars {
    /// <summary>Reads the device profiles a world authors, once its imports are composed: the standard package, not the
    /// entry document, carries them.</summary>
    /// <param name="worldPath">The world's compiled document inside the package, which composes the neighbour documents
    /// beside it.</param>
    /// <param name="devices">The world's <c>render.devices</c> rows, or <see langword="null"/> when the method returns
    /// <see langword="false"/>.</param>
    /// <param name="reason">Why the world cannot be loaded, or empty.</param>
    /// <returns><see langword="true"/> when the world loads; a world that authors no device profile gives an empty
    /// list.</returns>
    public static bool TryReadDevices(string worldPath, [NotNullWhen(returnValue: true)] out IReadOnlyList<WorldDeviceProfile>? devices, out string reason) {
        devices = null;

        if (!CliWorldDocuments.TryLoad(
            definition: out var definition,
            fullPath: out _,
            path: worldPath,
            reason: out reason
        )) {
            return false;
        }

        devices = (definition.Render.Devices ?? []);

        return true;
    }
    /// <summary>Resolves a threshold's device to the device-local bound of its memory bar.</summary>
    /// <param name="threshold">The threshold row; one that names no device resolves to itself.</param>
    /// <param name="devices">The <c>render.devices</c> rows of the world its workload boots.</param>
    /// <param name="resolved">The row with <see cref="QualificationThreshold.PeakDeviceLocalBytes"/> set to the device's
    /// bar, or <see langword="null"/> when the method returns <see langword="false"/>.</param>
    /// <param name="reason">Why the device cannot bound the cell, or empty.</param>
    /// <returns><see langword="true"/> when the row needs no device or the device is a profile of the world that states a
    /// memory bar and a frame bar at the cell's resolution.</returns>
    public static bool TryResolve(QualificationThreshold threshold, IReadOnlyList<WorldDeviceProfile> devices, [NotNullWhen(returnValue: true)] out QualificationThreshold? resolved, out string reason) {
        resolved = null;

        if (threshold.Device is not { } name) {
            resolved = threshold;
            reason = string.Empty;

            return true;
        }

        var profile = devices.FirstOrDefault(predicate: candidate => string.Equals(a: candidate.Name, b: name, comparisonType: StringComparison.Ordinal));

        if (profile is null) {
            reason = $"the world authors no render.devices profile '{name}' (it authors {(devices.Count == 0 ? "none" : string.Join(separator: ", ", values: devices.Select(selector: static candidate => candidate.Name)))})";

            return false;
        }
        if (profile.FrameBar is not { } frameBar) {
            reason = $"the device '{name}' authors no frame bar, so no cell stands for it";

            return false;
        }
        if ((frameBar.Width != threshold.Width) || (frameBar.Height != threshold.Height)) {
            reason = $"the cell is {threshold.Width}x{threshold.Height} but the device '{name}' is judged at {frameBar.Width}x{frameBar.Height}, so the cell does not stand for it";

            return false;
        }
        if ((profile.DeviceMemoryBytes ?? profile.HostMemoryBytes) is not { } bytes) {
            reason = $"the device '{name}' authors neither a device nor a host memory bar";

            return false;
        }

        resolved = (threshold with { PeakDeviceLocalBytes = bytes });
        reason = string.Empty;

        return true;
    }
}
