using Puck.Commands;
using Puck.Testing;
using Puck.World.Client;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>
/// A full install that moves the state layout (a reload adding or removing a row) hands the in-process presentation a
/// document holding declarations, and the presentation rebuilds its arena from it; the cells the authority carried
/// across reach it in the snapshot that follows the document, whether or not anything writes them again. A cell a rule
/// created at run time therefore reads the authority's value through the presentation's view and its state mirror right
/// after the install, still or moving. Red leg: the tick snapshot carries only the rows its tick wrote, so a still cell
/// reads nothing until its next write.
/// </summary>
public sealed class PresentationReloadMirrorLawTests {
    private const string Focus = "focus";

    // A table authored empty and eased, whose cell "0" one rule creates once at run time and a second, gated on the
    // move slot, steps every tick.
    private static WorldDefinition Document(bool probe) {
        var focus = new WorldStateRow(Name: CellName.Parse(candidate: Focus), Kind: CellKind.Fixed, Capacity: 8, Cells: [],
            Dynamics: new StateDynamics(Row: "along"));
        WorldStateRow[] rows = probe
            ? [StateFixtures.IntSlot(name: "move"), StateFixtures.IntSlot(name: "probe"), focus]
            : [StateFixtures.IntSlot(name: "move"), focus];
        var document = Fixtures.BuildDocument();

        return document.WithWorldState(rows: rows) with {
            DynamicsRaw = [.. document.Dynamics, new DynamicsRow(Name: "along", Frequency: 5f, Damping: 1f, Response: 0f)],
            Rules = [
                new WorldRule(CellName.Parse(candidate: "seed"), [new ActionEffect.SetState(State: Focus, Key: "0", Value: 3m)],
                    Mode: ActionTriggerMode.Edge),
                new WorldRule(CellName.Parse(candidate: "walk"), [new ActionEffect.AddState(State: Focus, Key: "0", Value: 1m)],
                    Gate: StateFixtures.Compare(state: "move", comparison: ExpressionOp.GreaterOrEqual, value: 1m)),
            ],
        };
    }

    [Fact]
    public void AReloadThatMovesTheLayoutKeepsEveryRunTimeCellReadable() {
        using var directory = new TemporaryDirectory(prefix: "puck-reload-mirror-");
        var boot = Document(probe: false);
        using var fixture = Fixtures.FreshServer(definition: boot);
        var presentation = new Presentation(boot: fixture.Server.Definition);
        using var lease = fixture.Server.AttachLocalPresentation(sink: presentation);

        void Reload(WorldDefinition target) {
            var bytes = WorldDefinitionSerialization.Serialize(definition: target);
            var path = directory.PathOf(name: "world.json");

            File.WriteAllBytes(bytes: bytes, path: path);
            fixture.Server.EnqueueRebuild(principal: Principal.Console, request: new WorldRebuildRequest(
                ContentHash: WorldDefinitionFileSource.ComputeContentHash(content: bytes), Definition: target, Force: true,
                Kind: WorldRebuildKind.Reload, Origin: new WorldRebuildOrigin.File(Path: path)));
            fixture.Step();
        }
        void AssertReadsAuthority() {
            var truth = fixture.ReadNumeric(row: Focus, key: "0");

            Assert.Equal(expected: truth, actual: presentation.Stored());
            Assert.Equal(expected: (truth / 65536d), actual: presentation.Presented(), precision: 3);
        }

        fixture.Step();
        fixture.Step();
        AssertReadsAuthority();

        // Still: nothing writes the cell after the install.
        Reload(target: Document(probe: true));
        AssertReadsAuthority();
        Reload(target: Document(probe: false));
        AssertReadsAuthority();

        // Moving: the cell changes every tick across the install.
        fixture.WriteSlot(row: "move", value: 1);
        fixture.Step();
        Reload(target: Document(probe: true));
        Assert.Equal(expected: fixture.ReadNumeric(row: Focus, key: "0"), actual: presentation.Stored());
        fixture.Step();
        Assert.Equal(expected: fixture.ReadNumeric(row: Focus, key: "0"), actual: presentation.Stored());
    }

    // What the in-process presentation holds of state, applied as WorldClient applies its deliveries, and read as a seat's
    // lease reads it: one held slot, acquired again when the mirror installs a document.
    private sealed class Presentation : IClientSink {
        private readonly WorldDocumentStateView m_view;
        private readonly WorldStateMirror m_mirror;
        private readonly int[] m_moved = new int[StateCapacity.MaxRows + WorldDocumentStateView.MaxMovedBodyState];
        private ulong m_tick;
        private ulong m_engineTick;
        private bool m_pendingInstall;
        private Guid m_activation;
        private int m_installs = -1;
        private int m_slot = -1;

        public Presentation(WorldDefinition boot) {
            m_view = new WorldDocumentStateView(clock: () => (m_tick, m_engineTick), delivered: boot);
            m_mirror = new WorldStateMirror(view: m_view);
        }

        // The stored truth of the cell, raw, or long.MinValue when the view holds none.
        public long Stored() {
            Assert.True(m_view.TryResolveRow(rowName: Focus, ordinal: out var ordinal));
            Assert.True(m_view.TryRead(engineTick: m_engineTick, key: "0", ordinal: ordinal, sample: out var sample, target: true, tick: m_tick));
            return (sample.Value.HasValue ? sample.Value.Raw : long.MinValue);
        }
        // The eased value the mirror presents, or NaN when its slot reads none.
        public double Presented() {
            if (m_installs != m_mirror.Installs) {
                if (m_slot >= 0) { m_mirror.Release(slot: m_slot); }
                m_slot = m_mirror.Acquire(binding: new StateBinding(Row: Focus, Key: "0", Target: false), conversion: WorldStateConversion.Number);
                m_installs = m_mirror.Installs;
            }
            return (m_mirror.TryValue(slot: m_slot, value: out var value) ? value : double.NaN);
        }

        public void DeliverDefinition(WorldDefinition definition, WorldDocumentVersion version, in WorldStreamStamp stream) {
            _ = m_view.Adopt(delivered: definition);
            m_activation = version.Activation;
            m_pendingInstall = true;
            m_mirror.Install(engineTick: m_engineTick, tick: m_tick);
        }
        public void DeliverPresentation(WorldPresentationRows rows, WorldDocumentVersion version, in WorldStreamStamp stream) {
            Assert.True(rows.TryApply(m_view.Definition, out var changed));
            _ = m_view.Adopt(delivered: changed, valuesFollow: (version.Activation == m_activation));
        }
        public void DeliverState(WorldDefinition definition, WorldDocumentVersion version, in WorldStateStamp stamp, in WorldStreamStamp stream) {
            _ = m_view.Adopt(delivered: definition, valuesFollow: (stamp.ArenaValues && (version.Activation == m_activation)));
            m_mirror.Refresh(notifyDelivery: false, stamp: in stamp);
        }
        public void DeliverSnapshot(in WorldSnapshot snapshot, in WorldStreamStamp stream) {
            var moved = m_view.ApplyCells(cells: snapshot.DocumentCells.Span, fields: snapshot.Fields, moved: m_moved);

            m_tick = snapshot.Tick;
            m_engineTick = snapshot.EngineTick;
            if (m_pendingInstall) {
                m_pendingInstall = false;
                m_mirror.Install(completingDelivery: true, engineTick: m_engineTick, tick: m_tick);
            } else {
                m_mirror.Advance(engineTick: m_engineTick, moved: m_moved.AsSpan(start: 0, length: moved), tick: m_tick);
            }
        }
        public void DeliverCut(in WorldStreamStamp stream, bool terminal) { }
        public void CloseSpan(ulong stream) { }
        public void DeliverAnswer(in QueryAnswer answer) { }
        public void DeliverComposition(WorldComposition composition) { }
        public void DeliverSessionLever(WorldSessionLever lever) { }
    }
}
