using Puck.Assets.Documents;
using Puck.World.Client;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>
/// Laws for lattice runs keyed by field ordinal: a sparse and a dense run round-trip the federation wire exactly, whole
/// image digest included, and land in a reader the cells the runs carried; a stream sends its catalog only when it is
/// owed; and the authority's own runs are applied once however many views in one process are handed them.
/// </summary>
public sealed class WorldFieldRunLawTests {
    private const long One = 65536L;
    private const int Width = 32;
    private const int Depth = 4;

    private static readonly WorldFieldCatalog Catalog = new(addresses: [new WorldFieldAddress(Region: "world", Field: "heat"), new WorldFieldAddress(Region: "world", Field: "flow")]);

    private static WorldDefinition Document() => Fixtures.BuildDocument() with {
        StateRaw = WorldFieldsSection.ToStateSection(composite: [new WorldFieldsSection(Name: "world",
            Lattice: new WorldFieldLatticeDefinition(Origin: new DocumentVector3(x: 0f, y: 0f, z: 0f), CellSize: 1f, Width: Width, Depth: Depth),
            Fields: [new WorldFieldRow(Name: "heat", Max: 1000f), new WorldFieldRow(Name: "flow", Min: -1000f, Max: 1000f)])]),
    };
    // A dense plane of heat (a smooth ramp, so its differences are small) and a sparse run of flow cells that are far
    // apart and carry values of both signs, a large one included.
    private static WorldFieldChanges Changes(bool full) {
        var buffer = new WorldFieldChangeBuffer();
        var heat = buffer.AppendDense(count: (Width * Depth), field: 0);

        for (var cell = 0; (cell < heat.Length); cell++) { heat[cell] = ((cell * One) / 8L); }

        var flow = buffer.AppendSparse(cells: out var cells, count: 4, field: 1);

        cells[0] = 0; flow[0] = -3L * One;
        cells[1] = 1; flow[1] = (One / 3L);
        cells[2] = 70; flow[2] = (999L * One);
        cells[3] = 127; flow[3] = -1L;
        return buffer.ToChanges(catalog: Catalog, full: full);
    }
    private static float[] Values(WorldDocumentStateView view, string row) => Assert.IsType<WorldFieldCells>(@object: view.FieldCells(region: "world", row: row)).Values.ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SparseAndDenseRunsRoundTripTheWireAndLandTheSameCells(bool full) {
        var fields = Changes(full: full);
        var snapshot = new WorldSnapshot(Tick: 3UL, Revision: 0, StepTicks: 1UL, Entries: default, Authority: "wire", Fields: fields);
        var encoded = WorldFederationCodec.EncodeSnapshot(snapshot: in snapshot);

        Assert.True(condition: WorldFederationCodec.TryDecodeSnapshot(body: encoded, failure: out var failure, snapshot: out var decoded), userMessage: failure.ToString());
        Assert.Equal(expected: full, actual: decoded.Fields.Full);
        Assert.Equal(expected: Catalog.Addresses.ToArray(), actual: decoded.Fields.Catalog!.Addresses.ToArray());
        Assert.Equal(expected: fields.Runs.ToArray(), actual: decoded.Fields.Runs.ToArray());
        Assert.Equal(expected: fields.Cells.ToArray(), actual: decoded.Fields.Cells.ToArray());
        Assert.Equal(expected: fields.Values.ToArray(), actual: decoded.Fields.Values.ToArray());
        Assert.Equal(expected: WorldFederationCodec.SnapshotDigest(snapshot: in snapshot), actual: WorldFederationCodec.SnapshotDigest(snapshot: in decoded));
        // The ramp's differences take a few bytes a cell, far below a cell's raw width.
        Assert.True(condition: (encoded.Length < (((Width * Depth) * 3) + 256)), userMessage: $"{encoded.Length} bytes");

        var document = Document();
        var sent = new WorldDocumentStateView(definition: () => document);
        var received = new WorldDocumentStateView(definition: () => document);
        var moved = new int[StateCapacity.MaxRows];

        _ = sent.ApplyCells(cells: [], fields: in fields, moved: moved);
        _ = received.ApplyCells(cells: [], fields: decoded.Fields, moved: moved);
        Assert.Equal(expected: Values(view: sent, row: "heat"), actual: Values(view: received, row: "heat"));
        Assert.Equal(expected: Values(view: sent, row: "flow"), actual: Values(view: received, row: "flow"));
        Assert.Equal(expected: 999f, actual: Values(view: received, row: "flow")[70]);
        Assert.Equal(expected: (127f / 8f), actual: Values(view: received, row: "heat")[127]);
        // The value a float cannot hold exactly reads back exact.
        var flowCells = Assert.IsType<WorldFieldCells>(@object: received.FieldCells(region: "world", row: "flow"));

        using (flowCells.EnterRead()) { Assert.Equal(expected: -1L, actual: flowCells.ReadRaw(cell: 127)); }
    }
    /// <summary>A snapshot without a catalog names the catalog the reader holds: runs after the first resolve through
    /// it, and a run naming an ordinal the catalog lacks is ignored.</summary>
    [Fact]
    public void RunsWithoutACatalogResolveThroughTheOneTheReaderHolds() {
        var document = Document();
        var view = new WorldDocumentStateView(definition: () => document);
        var moved = new int[StateCapacity.MaxRows];
        var first = Changes(full: true);

        _ = view.ApplyCells(cells: [], fields: in first, moved: moved);

        var later = new WorldFieldChanges(Catalog: null, Cells: new[] { 5 }, Runs: new[] { new WorldFieldRun(CellStart: 0, Count: 1, Field: 1, ValueStart: 0), new WorldFieldRun(Count: 1, Field: 9, ValueStart: 1, CellStart: 0) },
            Values: new[] { (7L * One), One });
        var count = view.ApplyCells(cells: [], fields: in later, moved: moved);

        Assert.Equal(expected: 1, actual: count);
        Assert.Equal(expected: 7f, actual: Values(view: view, row: "flow")[5]);
    }
    /// <summary>Two views handed the same authority runs share each field's row and apply each take once: the view
    /// behind finds the runs already written, names their rows moved without writing, and reads the shared values; a
    /// stream that stops carrying the authority's runs gives the view a row of its own.</summary>
    [Fact]
    public void TheAuthoritysRunsAreAppliedOnceForEveryViewHandedThem() {
        var document = Document();
        var catalog = new WorldFieldCatalog(addresses: Catalog.Addresses);
        var client = new WorldDocumentStateView(definition: () => document);
        var portal = new WorldDocumentStateView(definition: () => document);
        var moved = new int[StateCapacity.MaxRows];
        var primer = Changes(full: true) with { Catalog = catalog, Sequence = 1L, Serial = 1L };

        _ = client.ApplyCells(cells: [], fields: in primer, moved: moved);
        _ = portal.ApplyCells(cells: [], fields: in primer, moved: moved);
        var shared = Assert.IsType<WorldFieldCells>(@object: client.FieldCells(region: "world", row: "flow"));

        Assert.Same(expected: shared, actual: portal.FieldCells(region: "world", row: "flow"));

        var take = new WorldFieldChanges(Catalog: catalog, Cells: new[] { 9 }, Runs: new[] { new WorldFieldRun(CellStart: 0, Count: 1, Field: 1, ValueStart: 0) },
            Serial: 2L, Values: new[] { (5L * One) });

        Assert.Equal(expected: 1, actual: client.ApplyCells(cells: [], fields: in take, moved: moved));
        var version = shared.Version;

        // The portal's copy of the same take finds it written: its row moves for the portal, the cells do not.
        Assert.Equal(expected: 1, actual: portal.ApplyCells(cells: [], fields: in take, moved: moved));
        Assert.Equal(expected: version, actual: shared.Version);
        Assert.Equal(expected: 5f, actual: Values(view: portal, row: "flow")[9]);
        // A typed read of the shared row takes the row's own lock (a read outside it is refused).
        Assert.True(condition: portal.TryResolveRow(ordinal: out var flowRow, rowName: "flow"));
        Assert.True(condition: portal.TryRead(engineTick: 0UL, key: "9", ordinal: flowRow, sample: out var sample, target: false, tick: 0UL));
        Assert.Equal(expected: 5L * One, actual: sample.Value.Raw);

        // A disclosed stream's runs carry no serial: the portal takes a row of its own before writing them.
        var disclosed = take with { Serial = 0L, Values = new[] { (6L * One) } };

        _ = portal.ApplyCells(cells: [], fields: in disclosed, moved: moved);
        Assert.NotSame(expected: shared, actual: portal.FieldCells(region: "world", row: "flow"));
        Assert.Equal(expected: 6f, actual: Values(view: portal, row: "flow")[9]);
        Assert.Equal(expected: 5f, actual: Values(view: client, row: "flow")[9]);

        // A take that skips one the shared row never received is not written into it: the view takes a row of its own.
        var skipping = take with { Serial = 4L, Values = new[] { (8L * One) } };

        _ = client.ApplyCells(cells: [], fields: in skipping, moved: moved);
        Assert.NotSame(expected: shared, actual: client.FieldCells(region: "world", row: "flow"));
        Assert.Equal(expected: 8f, actual: Values(view: client, row: "flow")[9]);
        Assert.Equal(expected: 5f, actual: shared.Values[9]);
    }
    /// <summary>Two full images at one serial are told apart by the authority's primer sequence: a primer taken
    /// after a restore (or after writes since the last take) replaces the shared row the take at its serial wrote, and an
    /// older primer still queued behind it does not roll the row back.</summary>
    [Fact]
    public void ALaterFullImageAtTheSameSerialReplacesTheSharedRowAndAnOlderOneDoesNot() {
        var document = Document();
        var catalog = new WorldFieldCatalog(addresses: Catalog.Addresses);
        var client = new WorldDocumentStateView(definition: () => document);
        var portal = new WorldDocumentStateView(definition: () => document);
        var moved = new int[StateCapacity.MaxRows];
        var before = Changes(full: true) with { Catalog = catalog, Sequence = 10L, Serial = 4L };

        _ = client.ApplyCells(cells: [], fields: in before, moved: moved);
        _ = portal.ApplyCells(cells: [], fields: in before, moved: moved);
        Assert.Equal(expected: 999f, actual: Values(view: portal, row: "flow")[70]);

        // The restored image: flow's cell 70 back to zero, at the serial the last take left, a later primer.
        var restoredValues = before.Values.ToArray();
        var flowRun = before.Runs.Span[1];

        restoredValues[(flowRun.ValueStart + 2)] = 0L;
        var restored = before with { Sequence = 12L, Values = restoredValues };

        _ = client.ApplyCells(cells: [], fields: in restored, moved: moved);
        Assert.Equal(expected: 0f, actual: Values(view: portal, row: "flow")[70]);
        Assert.Same(expected: client.FieldCells(region: "world", row: "flow"), actual: portal.FieldCells(region: "world", row: "flow"));

        // The portal's own queue still holds the image from before the restore: it finds the row ahead of it.
        _ = portal.ApplyCells(cells: [], fields: in before, moved: moved);
        Assert.Equal(expected: 0f, actual: Values(view: client, row: "flow")[70]);
    }
    /// <summary>A field not readable whole changes nothing a stream is handed: writes to it (none, 63, or every cell)
    /// leave the runs, bytes and catalog of a stream that reads only the other field alike, with and without a write to
    /// the field it reads.</summary>
    [Fact]
    public void WritesToAFieldNotReadableWholeChangeNothingAStreamIsHanded() {
        var document = Document();
        var catalog = new WorldFieldCatalog(addresses: Catalog.Addresses);
        var heatOnly = new HeatOnly();

        byte[] Handed(int hidden, long visible, out int catalogCount) {
            var lattice = new Puck.Physics.Fields.FieldLattice(input: WorldPopulation.CompileFieldLatticeInput(document: document.FieldRegions[0], program: document.FieldPrograms[0]));
            var stream = new WorldFieldStream();
            var buffer = new WorldFieldChangeBuffer();

            lattice.SettleChanges();
            var written = new long[hidden];

            Array.Fill(array: written, value: (3L * One));
            _ = lattice.RestoreRun(field: 1, raw: written, start: 0);
            if (visible != 0L) { _ = lattice.RestoreRun(field: 0, raw: [visible], start: 0); }

            var take = WorldFieldTakes.Take(buffer: buffer, catalog: catalog, consumes: true, lattices: [lattice], sequence: 0L, serial: 2L);
            var handed = stream.Advance(disclosure: heatOnly, fields: in take);
            var snapshot = new WorldSnapshot(Tick: 2UL, Revision: 0, StepTicks: 1UL, Entries: default, Authority: "wire", Fields: handed);

            catalogCount = (handed.Catalog?.Count ?? 0);
            return WorldFederationCodec.EncodeSnapshot(snapshot: in snapshot);
        }

        var quiet = Handed(hidden: 0, visible: 0L, catalogCount: out var quietCatalog);

        Assert.Equal(expected: quiet, actual: Handed(hidden: 63, visible: 0L, catalogCount: out _));
        Assert.Equal(expected: quiet, actual: Handed(hidden: (Width * Depth), visible: 0L, catalogCount: out var everyCatalog));
        Assert.Equal(expected: 1, actual: quietCatalog);
        Assert.Equal(expected: quietCatalog, actual: everyCatalog);
        var seen = Handed(hidden: 0, visible: (5L * One), catalogCount: out _);

        Assert.Equal(expected: seen, actual: Handed(hidden: (Width * Depth), visible: (5L * One), catalogCount: out _));
        Assert.NotEqual(expected: quiet, actual: seen);
    }

    /// <summary>A restore that moves only a field not readable whole changes nothing an established stream is handed:
    /// its runs, full marker, catalog, bytes and digest are those of the execution in which the restore moved nothing.
    /// A restore owes only the cells it moved, never a full image.</summary>
    [Fact]
    public void ARestoreMovingOnlyAFieldNotReadableWholeChangesNothingAStreamIsHanded() {
        var document = Document();
        var catalog = new WorldFieldCatalog(addresses: Catalog.Addresses);
        var heatOnly = new HeatOnly();

        (byte[] Bytes, bool Full, int Catalog, ulong Digest) Last(bool hidden) {
            var lattice = new Puck.Physics.Fields.FieldLattice(input: WorldPopulation.CompileFieldLatticeInput(document: document.FieldRegions[0], program: document.FieldPrograms[0]));
            var stream = new WorldFieldStream();
            var buffer = new WorldFieldChangeBuffer();
            var serial = 1L;
            WorldFieldChanges Take(bool consumes) => WorldFieldTakes.Take(buffer: buffer, catalog: catalog, consumes: consumes, lattices: [lattice],
                sequence: (consumes ? 0L : 1L), serial: (consumes ? ++serial : serial));

            lattice.SettleChanges();
            // The stream starts from a primer, then sees a tick in which a cell of the field it does not read moved, or not.
            var primer = Take(consumes: false);

            _ = stream.Advance(disclosure: heatOnly, fields: in primer);
            var checkpoint = lattice.Capture();

            if (hidden) { _ = lattice.RestoreRun(field: 1, raw: [(3L * One)], start: 5); }
            var tick = Take(consumes: true);

            _ = stream.Advance(disclosure: heatOnly, fields: in tick);
            // A restore of the checkpoint in both executions, which moves that cell back only in one.
            lattice.Restore(checkpoint: checkpoint);
            var after = Take(consumes: true);
            var handed = stream.Advance(disclosure: heatOnly, fields: in after);
            var snapshot = new WorldSnapshot(Tick: 3UL, Revision: 0, StepTicks: 1UL, Entries: default, Authority: "wire", Fields: handed);

            return (WorldFederationCodec.EncodeSnapshot(snapshot: in snapshot), handed.Full, (handed.Catalog?.Count ?? 0), WorldFederationCodec.SnapshotDigest(snapshot: in snapshot));
        }

        var moved = Last(hidden: true);
        var still = Last(hidden: false);

        Assert.Equal(expected: still.Bytes, actual: moved.Bytes);
        Assert.Equal(expected: still.Full, actual: moved.Full);
        Assert.False(condition: moved.Full);
        Assert.Equal(expected: still.Catalog, actual: moved.Catalog);
        Assert.Equal(expected: still.Digest, actual: moved.Digest);
    }

    /// <summary>A field grid is disclosed whole or not at all, so the validator refuses a cell policy on a field row,
    /// naming it, where it would otherwise withhold the whole field while reading as per-cell disclosure.</summary>
    [Fact]
    public void AFieldRowRefusesCellVisibility() {
        var document = Document();
        var withCells = document with {
            StateRaw = document.StateRaw! with { World = [.. document.StateRaw!.World!.Select(row => (row.Name.Value == "flow") ? row with { CellVisibility = true } : row)] },
        };

        Assert.True(condition: WorldDefinitionValidator.TryValidateLocally(definition: document, reason: out var accepted), userMessage: accepted);
        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(definition: withCells, reason: out var reason));
        Assert.Contains(actualString: reason, expectedSubstring: "state row 'flow': a field row is disclosed whole or not at all");
    }

    // A recipient that reads heat whole and nothing of flow.
    private sealed class HeatOnly : IWorldFieldDisclosure {
        public bool ReadsWhole(string row) => (row == "heat");
    }
}
