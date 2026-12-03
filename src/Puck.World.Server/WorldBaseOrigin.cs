using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>What put the journal base where it is.</summary>
public enum WorldBaseOriginKind : byte {
    /// <summary>The document the activation booted on.</summary>
    Boot,
    /// <summary>The last <c>world.save</c>, which compacted the journal into the base.</summary>
    Save,
    /// <summary>A load of another document.</summary>
    Load,
    /// <summary>A reload of the current document.</summary>
    Reload,
    /// <summary>The journal folding into the base the entries no undo reaches: the oldest past the depth horizon, and the
    /// World's own entries ahead of the first edit.</summary>
    JournalFold,
}
/// <summary>Where the journal base came from — what <c>world.reset</c> names when it lands on the base.</summary>
/// <param name="Kind">What put the base there.</param>
/// <param name="Source">Where a load or reload read its document — a file or a hosted world's store — or
/// <see langword="null"/> for every other kind. In memory a file is the path the rebuild read; a checkpoint writes it
/// relative to the world's document directory, and writes a store as it is.</param>
/// <param name="Depth">The <c>host.journalDepth</c> a journal fold held to, or zero for every other kind.</param>
[WireRecord(Check = nameof(CheckOrigin))]
public readonly partial record struct WorldBaseOrigin([WireSent] WorldBaseOriginKind Kind, [WireSent] WorldRebuildOrigin? Source = null, [WireSent] int Depth = 0) {
    /// <summary>Gets the origin of a boot document.</summary>
    public static WorldBaseOrigin Boot { get; } = new(Kind: WorldBaseOriginKind.Boot);

    // A base origin names a loaded file only relative to the world's document directory, the root the restoring host
    // supplies, so a decoded file path is forward-slashed, not rooted, and never climbs out of that root. A store origin
    // resolves against nothing and is decoded as it was written.
    private static void CheckOrigin(ref WireReader reader, in WorldBaseOrigin origin) {
        var loaded = (origin.Kind is WorldBaseOriginKind.Load or WorldBaseOriginKind.Reload);

        if ((loaded != (origin.Source is not null)) ||
            ((origin.Source is WorldRebuildOrigin.File { Path: var path }) && ((path.Length == 0) || !WorldCheckpointPaths.IsRelativeUnderRoot(path: path))) ||
            (origin.Depth < 0)) {
            reader.Fail(detail: $"server base origin (kind {origin.Kind}, '{origin.Source}', depth {origin.Depth}) is not a loaded file named under its root or a store", refusal: WireRefusal.PayloadMalformed);
        }
    }

    /// <summary>Returns the origin as a builder reads it.</summary>
    /// <returns>The description.</returns>
    public override string ToString() => (Kind switch {
        WorldBaseOriginKind.Save => "the last world.save",
        WorldBaseOriginKind.Load => $"'{Source}' (world.load)",
        WorldBaseOriginKind.Reload => $"'{Source}' (world.reload)",
        WorldBaseOriginKind.JournalFold => $"the journal's folded entries (host.journalDepth {Depth})",
        _ => "the boot document",
    });
}
