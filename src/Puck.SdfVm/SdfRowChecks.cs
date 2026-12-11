using Puck.Abstractions.Counting;

namespace Puck.SdfVm;

/// <summary>Opt-in independent row comparisons and the witnesses that force their guarded paths. This diagnostic
/// state belongs to presentation and survives replacement tables after device loss.</summary>
public static class SdfRowChecks {
    private static readonly WorkKindRegistry Registry = new();

    /// <summary>Gets or sets whether all tables run the independent pack, generation, seed and device comparisons.</summary>
    public static bool Enabled { get; set; }
    /// <summary>Requests one canonical start over.</summary>
    public static bool PackRequested { get; set; }
    /// <summary>Requests an expired host cursor.</summary>
    public static bool SkipHostRequested { get; set; }
    /// <summary>Requests an expired irradiance-key cursor.</summary>
    public static bool SkipSceneRequested { get; set; }
    /// <summary>Number of dresses before a forced failure after the first row write; zero disables it.</summary>
    public static int DressFaultAfter { get; set; }

    internal static bool TakePack() { var take = PackRequested; PackRequested = false; return take; }
    internal static bool TakeDressFault() { if (DressFaultAfter <= 0) { return false; } return (--DressFaultAfter == 0); }
    internal static void DressFailure(string message) { ProcessWork.Count(kind: DressMismatch); throw new InvalidOperationException(message: $"Dress comparison: {message}"); }

    /// <summary>Counts live rows compared to the canonical rebuild.</summary>
    public static WorkKind Dress { get; } = Declare(name: "dress.compared");
    /// <summary>Counts dress multiset mismatches.</summary>
    public static WorkKind DressMismatch { get; } = Declare(name: "dress.mismatched");
    /// <summary>Counts starts over requested by packing or the free share.</summary>
    public static WorkKind Packs { get; } = Declare(name: "start-over.pack");
    /// <summary>Counts starts over after a failed publication.</summary>
    public static WorkKind Retry { get; } = Declare(name: "start-over.retry");
    /// <summary>Counts starts over to restore canonical locked ordering.</summary>
    public static WorkKind Locked { get; } = Declare(name: "start-over.locked");
    /// <summary>Counts deliberately skipped host-cursor commits.</summary>
    public static WorkKind HostSkipped { get; } = Declare(name: "cursor.host.skipped");
    /// <summary>Counts host cursor whole answers.</summary>
    public static WorkKind HostWhole { get; } = Declare(name: "cursor.host.whole");
    /// <summary>Counts scene-key cursor whole answers.</summary>
    public static WorkKind SceneWhole { get; } = Declare(name: "cursor.scene.whole");
    /// <summary>Counts deliberately skipped scene-key commits.</summary>
    public static WorkKind SceneSkipped { get; } = Declare(name: "cursor.scene.skipped");
    /// <summary>Counts picks discarded after row reuse or replacement.</summary>
    public static WorkKind PicksDiscarded { get; } = Declare(name: "picks.discarded");
    /// <summary>Counts records compared to a pure packing of the producer row.</summary>
    public static WorkKind Packed { get; } = Declare(name: "pack.compared");
    /// <summary>Counts differing packed records.</summary>
    public static WorkKind PackMismatch { get; } = Declare(name: "pack.mismatched");
    /// <summary>Counts independently checked generation transitions.</summary>
    public static WorkKind Ledger { get; } = Declare(name: "ledger.compared");
    /// <summary>Counts incorrect generation transitions.</summary>
    public static WorkKind LedgerMismatch { get; } = Declare(name: "ledger.mismatched");
    /// <summary>Counts new generations checked for a pending previous-matrix seed.</summary>
    public static WorkKind Seeds { get; } = Declare(name: "seeds.compared");
    /// <summary>Counts missing seeds.</summary>
    public static WorkKind SeedMismatch { get; } = Declare(name: "seeds.mismatched");
    /// <summary>Counts device records compared against the host bytes at recording.</summary>
    public static WorkKind Device { get; } = Declare(name: "device.compared");
    /// <summary>Counts differing device records.</summary>
    public static WorkKind DeviceMismatch { get; } = Declare(name: "device.mismatched");
    /// <summary>Counts rows staged absent for refused geometry.</summary>
    public static WorkKind RefusedAbsent { get; } = Declare(name: "refused.absent");
    /// <summary>Counts meshes a committed mesh exchange reclaimed whose rows a later staging checked for.</summary>
    public static WorkKind Exchanged { get; } = Declare(name: "exchange.compared");
    /// <summary>Counts meshes a committed exchange reclaimed that a row still drew, absent, at the first staging of rows
    /// published after it.</summary>
    public static WorkKind ExchangeMismatch { get; } = Declare(name: "exchange.mismatched");
    /// <summary>Counts look entries returning from absence to show their mesh, each with a new generation.</summary>
    public static WorkKind ReturnedLive { get; } = Declare(name: "absent.returned-live");
    /// <summary>Counts memory trims serviced by tables.</summary>
    public static WorkKind Trims { get; } = Declare(name: "trims");
    /// <summary>Counts mesh regions shrunk after relocation.</summary>
    public static WorkKind Shrinks { get; } = Declare(name: "region.shrinks");
    /// <summary>Counts the chunks a mapped mesh region's fits visited: those whose placement count crossed zero, those a
    /// fit could not back, and every chunk at a new size.</summary>
    public static WorkKind CoverChunks { get; } = Declare(name: "region.cover-chunks");
    /// <summary>Counts the mesh region growths refused that took placements back (<see cref="SdfMeshRegionArena.Clip"/>).</summary>
    public static WorkKind Clips { get; } = Declare(name: "region.clips");
    /// <summary>Counts the mesh region plans whose limit a refused growth held to the bytes the region holds.</summary>
    public static WorkKind RefusalHolds { get; } = Declare(name: "region.refusal-holds");
    /// <summary>Counts look entries compared with an independent rebuild: a dress's entries against the look the bake
    /// shows for their group, and a staging's entry words against a pure packing of the entry's look.</summary>
    public static WorkKind Entries { get; } = Declare(name: "entries.compared");
    /// <summary>Counts entries that differ from their rebuild, in their look, their words, their state (empty against
    /// absent) or their generation's transitions.</summary>
    public static WorkKind EntryMismatch { get; } = Declare(name: "entries.mismatched");
    /// <summary>Counts whole-table cursor answers, including a new table's first answer.</summary>
    public static WorkKind TablesWhole { get; } = Declare(name: "cursor.tables.whole");
    /// <summary>Counts deliberately uncommitted table-consumer windows.</summary>
    public static WorkKind Skipped { get; } = Declare(name: "cursor.tables.skipped");
    /// <summary>Gets all comparison and forcing counts.</summary>
    public static WorkCounterSet ProcessWork { get; } = new("sdf.rows.check", Registry.Kinds);

    private static WorkKind Declare(string name) => Registry.Declare(name: $"sdf.rows.check.{name}", unit: "count", workClass: WorkClass.Pacing);
}

// A diagnostic fault is retried before publishing a frame; ordinary failures remain visible to the caller.
internal sealed class SdfDressFaultException() : InvalidOperationException("Forced dress publication failure after a row write.");
