using System.Text.Json;
using Puck.Abstractions;
using Puck.Confinement;
using Puck.World.Client;

namespace Puck.World;

/// <summary>Publishes the presentation observation (<see cref="WorldPresentationProbe"/>) as its one versioned document,
/// <c>puck.presentation.trace.v1</c>: the single writer behind <c>world.view.trace write</c> and the camera track
/// <c>capture.start</c> writes beside its video.</summary>
internal static class WorldPresentationTraceFile {
    /// <summary>Atomically writes the observation's latest snapshot to a file, replacing any there.</summary>
    /// <param name="probe">The probe whose latest observation is written.</param>
    /// <param name="path">The destination, a file on this machine; its parent directory is created.</param>
    /// <param name="samples">The number of samples written, zero when nothing was written.</param>
    /// <param name="problem">Why nothing was written, or null.</param>
    /// <returns>The normalized path written, or null when nothing was.</returns>
    public static string? TryWrite(WorldPresentationProbe probe, string path, out int samples, out string? problem) {
        samples = 0;
        problem = null;

        if (probe.Read() is not { } trace) {
            problem = "no observation was armed";

            return null;
        }

        try {
            var full = PuckPaths.Normalize(path: path);

            AtomicFile.WriteAllText(
                contents: $"{JsonSerializer.Serialize(value: trace, jsonTypeInfo: WorldPresentationTraceJsonContext.Default.WorldPresentationTrace)}\n",
                path: full
            );
            samples = trace.SampleCount;

            return full;
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
            problem = exception.Message;

            return null;
        }
    }
}
