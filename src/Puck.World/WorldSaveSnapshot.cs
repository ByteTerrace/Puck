using System.Globalization;
using Puck.Launcher;
using Puck.World.Machines;
using Puck.World.Transpiler;
using Puck.World.Client;
using Puck.World.Server;

namespace Puck.World;

/// <summary>Composes the snapshot the <c>world.save</c> verb and the <c>save</c> rule effect write: the authority half
/// (<see cref="WorldSessionCapture.Capture"/>) folds the session state the server owns, and then
/// <see cref="WorldSessionLevers.Fold"/> folds the presentation levers. Both keep every section the session left alone
/// as its author wrote it, so the snapshot of an untouched world is its authored document.</summary>
internal static class WorldSaveSnapshot {
    /// <summary>Writes a save snapshot, then compacts the journal through <paramref name="compact"/> once the write
    /// succeeded. A target no save may write (<see cref="Puck.Abstractions.WorldFolderTrust.MayWrite"/>) is refused before
    /// anything is written; a source save judges each import it would rewrite the same way.</summary>
    internal static bool TryWrite(WorldDefinition snapshot, string target, WorldDefinitionSource source, Action compact,
        WorldMachineCatalog catalog, string catalogFingerprint, out string result) {
        if (!MayWrite(target: target, source: source, refusal: out result)) { return false; }
        if (target.EndsWith(".puck", StringComparison.OrdinalIgnoreCase)) {
            if (!WorldSourceSave.TrySave(definition: snapshot, path: target, catalog: catalog, catalogFingerprint: catalogFingerprint,
                bytesWritten: out var bytes, written: out var sources, reason: out result)) {
                return false;
            }
            var changes = sources.Count == 0 ? "unchanged" : $"{bytes} bytes in {string.Join(", ", sources.Select(WorldDocumentLabel.Of))}";
            result = $"{target} ({changes}, source preserved)";
        } else {
            var bytes = WorldDefinitionSerialization.SavePreservingImports(definition: snapshot, path: target, catalog: catalog,
                catalogFingerprint: catalogFingerprint, imports: out var imports, note: out var note);
            var derivation = imports.Count > 0
                ? $", imports: {imports.Count.ToString(CultureInfo.InvariantCulture)}" : note.Length > 0 ? $", {note}" : string.Empty;
            result = $"{target} ({bytes} bytes{derivation})";
        }
        Publish(source: source, target: target, result: ref result);
        compact();
        return true;
    }

    /// <summary>Writes the live cells of the named state tables into the loaded <c>.puck</c> source as their seeds
    /// (<see cref="WorldSourceSave.TrySaveStateRows"/>), compacting nothing.</summary>
    internal static bool TryWriteStateRows(WorldDefinition snapshot, string target, IReadOnlySet<string> tables, WorldDefinitionSource source,
        WorldMachineCatalog catalog, string catalogFingerprint, out string result) {
        if (!MayWrite(target: target, source: source, refusal: out result)) { return false; }
        if (!WorldSourceSave.TrySaveStateRows(definition: snapshot, path: target, rows: tables, catalog: catalog, catalogFingerprint: catalogFingerprint,
            bytesWritten: out var bytes, written: out var sources, reason: out result)) {
            return false;
        }
        result = sources.Count == 0 ? $"{target} (unchanged)" : $"{target} ({bytes} bytes in {string.Join(", ", sources.Select(WorldDocumentLabel.Of))})";
        Publish(source: source, target: target, result: ref result);
        return true;
    }

    private static bool MayWrite(string target, WorldDefinitionSource source, out string refusal) =>
        (Puck.Abstractions.WorldFolderTrust.Process.MayWrite(path: target, refusal: out refusal) &&
        ((SavedDocumentOf(source: source, target: target) is not { } saved) || Puck.Abstractions.WorldFolderTrust.Process.MayWrite(path: saved, refusal: out refusal)));
    // The saved document of the composition a target is the staged copy of, where a save of that target lands.
    private static string? SavedDocumentOf(WorldDefinitionSource source, string target) =>
        ((source.CompositionOrigin is { } composition && Puck.Abstractions.PuckPaths.Comparer.Equals(Path.GetFullPath(target), composition.StagedPath)) ? composition.SavedDocument : null);
    // A composition staged for the session saves through its staged copy: the saved document takes what was written.
    private static void Publish(WorldDefinitionSource source, string target, ref string result) {
        if (SavedDocumentOf(source: source, target: target) is { } saved) {
            Puck.Confinement.AtomicFile.WriteAllBytesDurably(saved, File.ReadAllBytes(target));
            result = Puck.Abstractions.PuckPaths.Normalize(saved);
        }
    }

    /// <summary>Composes the save snapshot of <paramref name="server"/>'s live definition.</summary>
    /// <param name="server">The authoritative server whose definition, population, and machines fold.</param>
    /// <param name="tick">The server's completed tick, the instant cycling and easing state settles at.</param>
    /// <param name="render">The live render levers.</param>
    /// <param name="pacing">The live present-rate control.</param>
    /// <param name="audio">The audio director owning the master-volume lever.</param>
    /// <param name="bindingBar">The live per-seat binding-bar visibility overrides.</param>
    /// <returns>The snapshot definition to serialize.</returns>
    public static WorldDefinition Compose(WorldServer server, ulong tick, WorldRenderSettings render, PresentPacingControl pacing, IWorldAudioLever audio, WorldBindingBarVisibility bindingBar) =>
        server.ExecuteAuthorityOperation(() => Fold(
            audio: audio,
            bindingBar: bindingBar,
            authority: WorldSessionCapture.Capture(
                definition: server.Definition,
                engineTick: server.CompletedEngineTicks,
                machines: server.Machines,
                population: server.Population,
                tick: tick
            ),
            pacing: pacing,
            render: render
        ));
    /// <summary>Folds the presentation levers into the authority half of a save snapshot.</summary>
    /// <param name="authority">The authority half (<see cref="WorldSessionCapture.Capture"/>).</param>
    /// <param name="render">The live render levers.</param>
    /// <param name="pacing">The live present-rate control.</param>
    /// <param name="audio">The audio director owning the master-volume lever.</param>
    /// <param name="bindingBar">The live per-seat binding-bar visibility overrides.</param>
    /// <returns>The snapshot definition to serialize.</returns>
    public static WorldDefinition Fold(WorldDefinition authority, WorldRenderSettings render, PresentPacingControl pacing, IWorldAudioLever audio, WorldBindingBarVisibility bindingBar) =>
        WorldSessionLevers.Fold(
            audio: audio,
            bindingBar: bindingBar,
            definition: authority,
            pacing: pacing,
            settings: render
        );
}
