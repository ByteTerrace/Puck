using Puck.Commands;
using Puck.Maths;
using Puck.World.Interface;
using Puck.World.Machines;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World.Browser.Engine;

/// <summary>The last decision the authority made on a player's write, as <see cref="BrowserTable.LastWrite"/> reads
/// it.</summary>
/// <param name="Applied">Whether the write was applied.</param>
/// <param name="Code">The decision's stable code, or the refusal's.</param>
/// <param name="Detail">The decision's human-readable detail.</param>
public readonly record struct BrowserTableWrite(bool Applied, string Code, string Detail);

/// <summary>A world's authority running in the browser tab for one seat: the server's own <see cref="WorldServer"/>
/// over one document, stepped by the page, read only as the seat's disclosure lets it read, and written only through
/// the server's own submission door under the seat's grants. A table world (a card game's rows, rules and grants, with
/// no bodies) is what it hosts, so a game played here is the game a hosted authority plays: the same rules on the same
/// evaluator, admission, grant checks and disclosure. The seat is fixed when the table opens, so no call reads or
/// writes as anyone else.</summary>
/// <remarks>The runtime is single-threaded, so the server runs every tick phase serially (no job pool) and every
/// submission's completion runs inside the <see cref="Step"/> that drains it.</remarks>
public sealed class BrowserTable : IDisposable {
    private readonly WorldMachineHost m_machines;
    private readonly WorldServer m_server;
    private readonly ulong m_stepTicks;
    private readonly Dictionary<string, InterfaceSurface> m_surfaces = new(comparer: StringComparer.Ordinal);

    private long m_sequence;

    /// <summary>Initializes a new instance of the <see cref="BrowserTable"/> class, booting the authority over
    /// <paramref name="definition"/> with a fresh private draw secret, so its sealed draws are this table's alone.</summary>
    /// <param name="definition">The validated document the table runs.</param>
    /// <param name="seat">The seat the page plays as: every read and write of this table is its.</param>
    /// <param name="stateDirectory">The in-memory directory the authority keeps its owned-world profiles under.</param>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The authority refuses the document.</exception>
    public BrowserTable(WorldDefinition definition, Principal seat, string stateDirectory) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentException.ThrowIfNullOrEmpty(argument: stateDirectory);

        Seat = seat;

        var settled = WorldStateSettlement.SettleBeforeAdmission(definition: definition);

        m_machines = new WorldMachineHost(
            catalog: new WorldMachineCatalog(engines: []),
            screens: settled.Screens
        );
        // A table's draws (a shuffle, a deal) seed from its document and its instance identity, so each table opened
        // takes an identity of its own and deals its own games; the same identity and input replay the same table.
        InstanceIdentity = $"table-{Guid.NewGuid():N}";
        m_server = new WorldServer(
            definition: settled,
            drawKeys: WorldPrivateDrawKeys.Create(),
            envelope: new WorldRenderEnvelope(),
            instanceIdentity: InstanceIdentity,
            machines: m_machines,
            population: new WorldPopulation(definition: settled),
            profiles: new WorldOwnedWorlds(
                directory: stateDirectory,
                machineId: Guid.NewGuid(),
                template: settled
            )
        );
        m_stepTicks = ((settled.SimulationRateHz > 0)
            ? FixedTickConversion.PerRate(ratePerSecond: ((uint)settled.SimulationRateHz))
            : 0UL
        );
        RateHz = settled.SimulationRateHz;
    }

    /// <summary>Gets the ticks a second the document runs at, the rate a page steps the table at; zero for a resident
    /// world, which never advances.</summary>
    public int RateHz { get; }
    /// <summary>Gets the instance identity this table's authority runs under, which its draws fold into their seeds.</summary>
    public string InstanceIdentity { get; }
    /// <summary>Gets the seat the page plays as.</summary>
    public Principal Seat { get; }

    /// <summary>Gets the decision on the most recent write that has drained, or <see langword="null"/> before the
    /// first.</summary>
    public BrowserTableWrite? LastWrite { get; private set; }
    /// <summary>Gets the last tick the authority completed.</summary>
    public ulong Tick => m_server.CompletedTick;

    /// <inheritdoc/>
    public void Dispose() => m_machines.Dispose();
    /// <summary>Hashes the authority's state store, the value two runs of one document and input agree on.</summary>
    /// <returns>The state hash.</returns>
    public ulong StateHash() => m_server.Arena.ComputeHash();
    /// <summary>Advances the authority by whole ticks at the document's own rate.</summary>
    /// <param name="ticks">The ticks to advance, at least one.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="ticks"/> is less than one.</exception>
    public void Step(int ticks) {
        ArgumentOutOfRangeException.ThrowIfLessThan(
            other: 1,
            value: ticks
        );

        for (var index = 0; (index < ticks); index++) {
            m_server.Advance(stepTicks: m_stepTicks);
        }
    }
    /// <summary>Reads rows as the seat may read them: each cell its disclosure admits, a hidden cell as its row's policy
    /// shows it (an anonymous back, or nothing).</summary>
    /// <param name="rows">The rows the seat's presentation reads.</param>
    /// <returns>The observed rows, empty when the document discloses none of them.</returns>
    public IReadOnlyList<WorldObservedRow> View(IReadOnlySet<string> rows) {
        ArgumentNullException.ThrowIfNull(argument: rows);

        return (WorldStateDisclosure.Compose(
            arena: m_server.Arena,
            definition: m_server.Definition,
            presented: rows,
            recipient: Seat
        ) ?? []);
    }
    /// <summary>Lays one of the document's interface surfaces out for a viewport, as the seat is shown it: the surface
    /// reads only the seat's disclosed rows (<see cref="InterfaceView"/>).</summary>
    /// <param name="surfaceId">The surface's id.</param>
    /// <param name="font">The font the surface's text is measured and placed in.</param>
    /// <param name="width">The viewport's width, in the host's units.</param>
    /// <param name="height">The viewport's height, in the host's units.</param>
    /// <returns>The frame, or <see langword="null"/> when the document authors no surface of that id.</returns>
    public InterfaceFrame? Frame(string surfaceId, InterfaceFont font, float width, float height) => (Surface(
        font: font,
        surfaceId: surfaceId
    ) is { } surface)
        ? surface.Lay(
            view: InterfaceView.Read(arena: m_server.Arena, definition: m_server.Definition, reader: Seat, rows: surface.Rows),
            viewportHeight: height,
            viewportWidth: width
        )
        : null;
    /// <summary>Activates a node of a surface as the seat, the one path every activation takes (a tap, a key, a native
    /// control, a headless verb): the node is resolved against the seat's current view, and a button that still stands
    /// submits its filled write through the authority's door as the seat, to apply at the next <see cref="Step"/>.</summary>
    /// <param name="surfaceId">The surface's id.</param>
    /// <param name="font">The surface's font.</param>
    /// <param name="nodeId">The node's instance id, as a frame named it.</param>
    /// <returns><see langword="true"/> when the activation submitted a write; <see langword="false"/> when the surface
    /// or the node no longer stands, or the node dispatches nothing.</returns>
    public bool Activate(string surfaceId, InterfaceFont font, string nodeId) {
        if (Surface(font: font, surfaceId: surfaceId) is not { } surface || surface.Activate(
            nodeId: nodeId,
            view: InterfaceView.Read(arena: m_server.Arena, definition: m_server.Definition, reader: Seat, rows: surface.Rows)
        ) is not { } write) {
            return false;
        }

        Write(key: write.Key, row: write.Row, value: write.Value);

        return true;
    }
    private InterfaceSurface? Surface(string surfaceId, InterfaceFont font) {
        if (m_surfaces.TryGetValue(key: surfaceId, value: out var surface)) {
            return surface;
        }
        if (m_server.Definition.Interface.Surfaces.FirstOrDefault(predicate: authored => string.Equals(a: authored.Id, b: surfaceId, comparisonType: StringComparison.Ordinal)) is not { } authoredSurface) {
            return null;
        }

        surface = new InterfaceSurface(font: font, surface: authoredSurface);
        m_surfaces[surfaceId] = surface;

        return surface;
    }
    /// <summary>Submits one cell write as the seat, through the authority's own door: the seat's Mutate and Edit holds
    /// decide it, as they decide a remote player's write, and it applies at the next <see cref="Step"/>.</summary>
    /// <param name="row">The row's name.</param>
    /// <param name="key">The cell's key.</param>
    /// <param name="value">The value written, in the row's console spelling.</param>
    public void Write(string row, string key, string value) {
        var principal = Seat;
        ArgumentException.ThrowIfNullOrEmpty(argument: row);
        ArgumentException.ThrowIfNullOrEmpty(argument: key);
        ArgumentNullException.ThrowIfNull(argument: value);

        var sequence = ++m_sequence;

        m_server.Submit(
            completion: Record,
            envelope: new SubmissionEnvelope(
                ConnectionId: SubmissionEnvelope.LocalConnectionId,
                CorrelationId: sequence,
                OperationId: Guid.NewGuid(),
                Payload: new WorldSubmissionPayload.Mutation(Value: new WorldMutation.UpsertStateCell(
                    CommandTail: value,
                    Key: key,
                    Kind: WorldDocumentWriteKind.Set,
                    Principal: principal,
                    Row: row,
                    Value: 0L
                )),
                Principal: principal,
                Sequence: sequence,
                SessionGeneration: 0
            )
        );
    }

    private void Record(WorldSubmissionResult result) => LastWrite = result switch {
        WorldSubmissionResult.Mutation mutation => new BrowserTableWrite(
            Applied: mutation.Outcome.Applied,
            Code: mutation.Outcome.Code,
            Detail: mutation.Outcome.Detail
        ),
        WorldSubmissionResult.Refusal refusal => new BrowserTableWrite(
            Applied: false,
            Code: refusal.Code,
            Detail: refusal.Detail
        ),
        _ => LastWrite,
    };
}
