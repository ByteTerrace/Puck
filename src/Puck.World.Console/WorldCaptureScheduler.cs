using Puck.Abstractions;
using Puck.Confinement;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Abstractions.Sources;
using Puck.Assets;
using Puck.Maths;
using Puck.World.Client;
using Puck.World.Server;

namespace Puck.World;

/// <summary>Why a scheduled capture wrote no frame.</summary>
public enum WorldCaptureRefusal : byte {
    /// <summary>The camera sat inside geometry (<c>map(cameraPos) &lt;= 0</c>) at the armed tick.</summary>
    CameraInside,
    /// <summary>Another capture still held the render chain at the armed tick.</summary>
    Busy,
    /// <summary>The frame that served the capture showed a tick other than the armed one.</summary>
    Stale,
    /// <summary>The readback, the PNG write, or the PNG's decode failed.</summary>
    Failed,
    /// <summary>No frame served the capture: the run ended first, or a host holding its clock for it spent a hold
    /// budget first, and the detail names why the render chain could not serve it, naming the engine's pipeline build
    /// while the engine was not ready.</summary>
    Unserved,
    /// <summary>The graphics device was lost while the capture was armed or being read back; the host rebuilt the
    /// device and ran on, and the detail carries the loss's reason.</summary>
    DeviceLost,
}
/// <summary>One scheduled capture's outcome, wire-shaped to the <c>puck.parity.manifest.v1</c> contract: either a
/// frame and its census, or a refusal and its detail, never both and never neither.</summary>
/// <param name="Station">The capture row's station name.</param>
/// <param name="Tick">The simulation tick the capture was armed for.</param>
/// <param name="RegionTick">The simulation tick of the state the image that served the capture was rendered from, which
/// equals <paramref name="Tick"/> for a frame composed at the armed tick, or <see langword="null"/> when refused or when
/// the serving node names none.</param>
/// <param name="Frame">The PNG file name inside the capture directory, or <see langword="null"/> when refused.</param>
/// <param name="StateHash">The capture-scope state hash at <paramref name="Tick"/>, as 16 lower-case hex digits.</param>
/// <param name="Census">The per-material pixel census of the frame, or <see langword="null"/> when refused.</param>
/// <param name="Refusal">Why no frame was written, or <see langword="null"/> when the frame landed.</param>
/// <param name="Detail">The refusal's prose, naming the ticks involved, or <see langword="null"/> when the frame
/// landed.</param>
/// <param name="SourceVerdict">The exact verdict of a landed capture of a source instance whose source states the image
/// it shows, or <see langword="null"/> for any other capture.</param>
/// <param name="Settled">The host's settled-state stamp (<see cref="MeasurementState.Stamp"/>) when the capture was
/// taken, or <see langword="null"/> when refused or unrecorded.</param>
public sealed record WorldCaptureManifestEntry(
    string Station,
    ulong Tick,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ulong? RegionTick,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Frame,
    [property: JsonPropertyName("stateHash")] string StateHash,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, long>? Census,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldCaptureRefusal? Refusal,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Detail,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldCaptureSourceVerdict? SourceVerdict = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Settled = null
);
/// <summary>The exact verdict a landed capture of a source instance gets against the image its source states it shows
/// (<see cref="ImageSourceVerdict"/>): whether every pixel matched, and the verdict or the reason none could be
/// reached.</summary>
/// <param name="Holds">Whether the capture shows exactly the source's reference, of the tick the capture was rendered
/// at.</param>
/// <param name="Detail">The verdict's prose: the producer, the extent and <c>exact</c>, the count and first of the
/// differing pixels, or why the source's reference could not be compared.</param>
public sealed record WorldCaptureSourceVerdict(bool Holds, string Detail);
/// <summary>The <c>manifest.json</c> document a capture run writes into its output directory.</summary>
/// <param name="Schema">The manifest schema identifier, <see cref="SchemaId"/>.</param>
/// <param name="Backend">The graphics backend that rendered the frames: <c>vulkan</c> or <c>directx</c>.</param>
/// <param name="World">The booted world document's file name.</param>
/// <param name="Captures">Every armed capture's outcome, in the order each was decided.</param>
public sealed record WorldCaptureManifest(string Schema, string Backend, string World, IReadOnlyList<WorldCaptureManifestEntry> Captures) {
    /// <summary>The manifest schema identifier.</summary>
    public const string SchemaId = "puck.parity.manifest.v1";
}
/// <summary>
/// Arms captures at the document's scheduled authority ticks and accounts for every one of them: each armed capture
/// becomes exactly one manifest entry, either the frame that showed its tick or a named
/// <see cref="WorldCaptureRefusal"/>. A capture is armed when its tick is published and served by the next composed
/// frame. While it waits, <see cref="AwaitsFrame"/> asks the fixed-step host to compose that frame before the next
/// step, so a catch-up burst cannot carry the simulation past the armed tick first; the frame then shows exactly the
/// state the entry's state hash describes. A frame that served the capture after a later tick had completed is
/// refused as <see cref="WorldCaptureRefusal.Stale"/>, naming the armed tick and the tick shown.
/// <para>
/// A host that holds its clock (both rendered hosts, windowed and offscreen) goes further: <see cref="HoldsClock"/> withholds every step while
/// a capture armed at the last published tick is neither served nor refused, whatever keeps the render chain from
/// serving it, so no tick past the armed one runs before the capture is decided. The capture hold counts from
/// readiness: host time held while the engine is not ready (<see cref="IWorldEngineReadiness"/>: its pipeline set not
/// yet installed, or no frame produced from it) is spent from <see cref="BuildHoldBudgetSeconds"/>, and only time held
/// while it is ready from <see cref="HoldBudgetSeconds"/>. Past either budget the capture is refused by name, naming
/// the build when the build spent it, and the run steps on. A capture a script arms on the render chain
/// (<c>world.screenshot</c>, <see cref="ArmUnscheduled"/>) is held for the same way, from the same budgets, at the tick
/// it was armed after, so a script's tick-counted wait after it has the capture's frame behind it. <see cref="Drain"/>
/// decides whatever is still owed a frame as the run ends, before the render chain is disposed. The scheduler counts
/// what it sees under <see cref="WorkSourceName"/>: <see cref="TicksWhileArmed"/>, the ticks published while a
/// scheduled capture armed at an earlier tick was still unserved, which a holding host keeps at zero, and
/// <see cref="HeldTicks"/>, the host time withheld.
/// </para>
/// <para>
/// A capture of a source instance (a row naming a screen, or an instance that is an uploaded source) whose source states
/// the image it shows (<see cref="IImageSourceReference"/>) gets the exact verdict too (<see cref="ImageSourceVerdict"/>):
/// the landed frame against the source's reference, which must state the tick the frame was rendered at. The capture
/// holds the reference its source had when it was armed, which states its last write whatever the source declares or
/// whichever source replaces it afterwards, and is judged against the one source now running only when the held one
/// states another tick (a source rebuilt between arming and serving). The entry
/// records it (<see cref="WorldCaptureManifestEntry.SourceVerdict"/>), and stderr narrates it as
/// <c>[captures] &lt;station&gt; tick &lt;tick&gt;: verdict &lt;detail&gt;</c>.
/// </para>
/// </summary>
/// <remarks>
/// The camera-inside check reads <see cref="WorldServer.SolidField"/> — the same field <c>world.collision.probe</c>
/// reads — never the full decorative render composition, which no CPU-side evaluator walks. A world authoring no
/// field-selecting <c>collision.requirements</c> (so <see cref="WorldServer.SolidField"/> is <see langword="null"/>)
/// gets an honestly UNCHECKED inside-check (narrated, never refused) rather than a crash or a silent wrong answer.
/// Every member runs on the host pump.
/// </remarks>
public sealed class WorldCaptureScheduler {
    private readonly record struct Pending(CellName Station, ulong Tick, string Path, string FrameName, FrameCaptureRequest Request, ulong StateHash, IReadOnlyList<WorldCapturePaletteEntry> Palette, string? Instance, IImageSourceReference? Reference);
    // A capture armed outside the schedule, and the last published tick when it was armed, whose frame serves it.
    private readonly record struct Unscheduled(FrameCaptureRequest Request, ulong? Tick);

    private static readonly JsonSerializerOptions ManifestSerializerOptions = new() {
        Converters = { new JsonStringEnumConverter(namingPolicy: JsonNamingPolicy.CamelCase) },
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NewLine = "\n",
        WriteIndented = true,
    };

    private readonly string m_backend;
    private readonly Func<string?, ICaptureRequestTarget?>? m_captureTarget;
    private readonly string m_directory;

    private readonly List<WorldCaptureManifestEntry> m_landed = [];
    private readonly WorldTickSchedule<WorldCaptureRow> m_schedule = new();

    // The state mirror a camera program's bound select key reads through, over the server's own document, installed at
    // each armed tick: the value the offscreen presentation's mirror presents at that tick with the fraction pinned.
    private readonly WorldStateMirror m_state;
    private readonly WorldServer m_server;
    private readonly IWorldEngineReadiness? m_readiness;
    private readonly IWorldCaptureSources? m_sources;
    private readonly Func<int>? m_stillSamples;
    private readonly IMeasurementState? m_measurement;
    private readonly string m_worldFile;

    private readonly WorkCounterSet m_work = new(
        kinds: [TicksWhileArmed, HeldTicks],
        name: WorkSourceName
    );

    // The host time a holding host has withheld steps for this request: while the engine was not ready, against
    // BuildHoldBudgetTicks, and while it was ready, against HoldBudgetTicks.
    private ulong m_buildHeldTicks;
    private ulong m_heldTicks;
    private FrameCaptureRequest? m_heldRequest;
    private ulong? m_lastPublishedTick;
    private Pending? m_pending;
    private Unscheduled? m_unscheduled;

    /// <summary>Initializes a new instance of the <see cref="WorldCaptureScheduler"/> class over the server's
    /// authored <c>captures</c> rows.</summary>
    /// <param name="server">The authoritative server whose ticks are published here.</param>
    /// <param name="directory">The resolved capture output directory, or the empty string when none resolved.</param>
    /// <param name="backend">The manifest's backend name: <c>vulkan</c> or <c>directx</c>.</param>
    /// <param name="worldFile">The booted world document's file name.</param>
    /// <param name="captureTarget">Returns the target a row's capture is armed on, given the render-graph instance the
    /// row names (<see cref="WorldCaptureRow.Instance"/>, <see langword="null"/> for the root), or
    /// <see langword="null"/> while no renderer is composed; it throws <see cref="ArgumentException"/> for an instance the
    /// render graph does not have. <see langword="null"/> itself for a boot that composes no renderer.</param>
    /// <param name="readiness">The engine readiness a hold reads: time held while it is not ready is spent from the
    /// pipeline-build budget, and a capture refused then names its reason. <see langword="null"/> for a boot that
    /// composes no renderer, whose holds all count as ready.</param>
    /// <param name="sources">The source instance each screen reads, which a row naming a screen captures, and the images
    /// deterministic sources state they show, which a capture of one is held to; <see langword="null"/> for a boot that
    /// composes no renderer, where a row naming a screen captures nothing.</param>
    /// <param name="stillSamples">The temporal samples an ordinary settled still armed outside the schedule converges
    /// over (<see cref="FrameCaptureRequest.ConvergeOver"/>), read as it arms: positive under lockstep presentation, zero
    /// to observe the next normal sample; <see langword="null"/> is always zero.</param>
    /// <param name="measurement">The host's settled-state answer stamped on every capture, or <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="server"/>, <paramref name="directory"/>,
    /// <paramref name="backend"/>, or <paramref name="worldFile"/> is <see langword="null"/>.</exception>
    public WorldCaptureScheduler(WorldServer server, string directory, string backend, string worldFile, Func<string?, ICaptureRequestTarget?>? captureTarget, IWorldEngineReadiness? readiness = null, IWorldCaptureSources? sources = null, Func<int>? stillSamples = null, IMeasurementState? measurement = null) {
        ArgumentNullException.ThrowIfNull(argument: server);
        ArgumentNullException.ThrowIfNull(argument: directory);
        ArgumentNullException.ThrowIfNull(argument: backend);
        ArgumentNullException.ThrowIfNull(argument: worldFile);

        m_server = server;
        m_directory = directory;
        m_backend = backend;
        m_worldFile = worldFile;
        m_captureTarget = captureTarget;
        m_readiness = readiness;
        m_sources = sources;
        m_stillSamples = stillSamples;
        m_measurement = measurement;
        m_state = new WorldStateMirror(view: new WorldDocumentStateView(definition: () => server.Definition));

        if (server.Definition.Captures is not { Rows: { } rows }) {
            return;
        }

        foreach (var row in rows) {
            if (row is null) {
                continue;
            }

            foreach (var tick in row.Ticks) {
                m_schedule.Add(
                    row: row,
                    tick: tick
                );
            }
        }
    }

    /// <summary>Gets whether a capture armed at the last published tick, scheduled or armed outside the schedule
    /// (<see cref="ArmUnscheduled"/>), still waits for the frame that shows it, or a presented capture that has taken
    /// its last frame still waits for its files. The fixed-step host composes a frame before its next step while this
    /// holds.</summary>
    public bool AwaitsFrame => (ScheduledAwaitsFrame || UnscheduledAwaitsFrame);

    private bool ScheduledAwaitsFrame => (
        (m_pending is { } pending) &&
        (m_lastPublishedTick == pending.Tick) &&
        !pending.Request.Completion.IsCompleted
    );
    // A settled capture waits for the frame of the tick it was armed after. A presented one waits for nothing while it
    // takes frames; once it has taken its last (Claimed) it waits only for its encodes, so the tick after its last
    // frame finds the render chain free whatever the encodes cost.
    private bool UnscheduledAwaitsFrame => (
        (m_unscheduled is { } unscheduled) &&
        !unscheduled.Request.Completion.IsCompleted &&
        ((unscheduled.Request.Mode == FrameCaptureMode.Settled)
            ? (m_lastPublishedTick == unscheduled.Tick)
            : unscheduled.Request.Claimed)
    );

    /// <summary>Returns whether completing a tick arms a scheduled capture, known before the tick is stepped: a host
    /// that would otherwise produce its frame beside the tick waits for it, so the capture is served by the frame of
    /// the iteration that stepped it.</summary>
    /// <param name="tick">The tick about to be stepped.</param>
    /// <returns><see langword="true"/> when the schedule holds a row at <paramref name="tick"/>.</returns>
    public bool ArmsAt(ulong tick) => m_schedule.Holds(tick: tick);
    /// <summary>Returns the earliest tick after <paramref name="completedTick"/> a capture must be served on: the next
    /// tick that holds a capture row, or the tick right after it while a capture armed at the last published tick
    /// still waits for its frame, so a fast-forwarding drive's burst steps no tick past one that owes a frame.</summary>
    /// <param name="completedTick">The last completed tick, in the coordinate <see cref="PublishTick"/> takes.</param>
    /// <returns>The earliest such tick, or <see langword="null"/> when no capture is owed past
    /// <paramref name="completedTick"/>.</returns>
    public ulong? NextBarrier(ulong completedTick) => (AwaitsFrame
        ? (completedTick + 1UL)
        : m_schedule.NextAfter(tick: completedTick));

    /// <summary>Gets every capture outcome recorded so far, in the order each was decided.</summary>
    public IReadOnlyList<WorldCaptureManifestEntry> Entries => m_landed;

    /// <summary>Arms a capture requested outside the schedule (<c>world.screenshot</c>) on the render chain's target, for
    /// the frame of the last published tick. The host holds for a settled one as for a scheduled capture
    /// (<see cref="AwaitsFrame"/>, <see cref="HoldsClock"/>, from the same budgets); a presented one
    /// (<see cref="FrameCaptureMode.Presented"/>) holds nothing while it takes frames, so the frames it reads are the
    /// ones the running world presents, and holds the same way only from its last frame until its files are written, so
    /// a capture armed at any later tick is never refused for encodes still running. <see cref="Drain"/> refuses either by name when the run ends before its frames are served. It writes no
    /// manifest entry: its outcome is its request's own, a refusal an <see cref="OperationCanceledException"/> naming
    /// why no frame served it.</summary>
    /// <param name="request">The unserved request.</param>
    /// <param name="target">The render chain's capture target.</param>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> or <paramref name="target"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The target already holds a capture, or the request is
    /// terminal.</exception>
    public void ArmUnscheduled(FrameCaptureRequest request, ICaptureRequestTarget target) {
        ArgumentNullException.ThrowIfNull(argument: request);
        ArgumentNullException.ThrowIfNull(argument: target);

        // An ordinary still under lockstep converges over a fresh sequence of temporal samples, so it never carries the
        // history the frames before it built, whose count follows the display rather than the ticks.
        if (
            (request.Mode == FrameCaptureMode.Settled) &&
            (request.Converge == 0) &&
            ((m_stillSamples?.Invoke() ?? 0) is > 0 and var samples)
        ) {
            request.ConvergeOver(samples: samples);
        }

        request.Measurement ??= m_measurement;
        target.RequestCapture(request: request);
        m_unscheduled = new Unscheduled(
            Request: request,
            Tick: m_lastPublishedTick
        );

        if (
            (request.Mode == FrameCaptureMode.Settled) &&
            (m_lastPublishedTick is { } tick)
        ) {
            Stamp(
                request: request,
                tick: tick
            );
        }
    }

    // Records the tick a settled capture is held at and the state hashes of that tick (the capture scope world.state.hash
    // reads by default, and the tick-free pose scope), and narrates the still once it lands, with the tick its frame shows.
    private void Stamp(FrameCaptureRequest request, ulong tick) {
        var stamp = string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"tick={tick} hash={ComputeStateHash(server: m_server, tick: tick):x16} pose={WorldStateHashComposition.Hash(scope: WorldStateHashScope.Pose, server: m_server, tick: tick):x16}"
        );

        request.StateStamp = stamp;
        request.StateTick = tick;
        _ = request.Completion.ContinueWith(
            continuationAction: static (completed, state) => {
                var (stamp, tick) = (((string Stamp, ulong Tick))state!);
                var result = completed.Result;

                if (result.Succeeded) {
                    var settled = (result.MeasurementStamp ?? MeasurementState.Unknown);

                    EngineDiagnostics.For(source: "Puck.World.Console")?.WriteLine(value: string.Create(
                        provider: CultureInfo.InvariantCulture,
                        handler: $"[still] {result.Path} {stamp} shown={TickText(tick: result.Tick)} {settled}{((result.Tick == tick) ? string.Empty : " (the frame shows another tick)")}"
                    ));
                }
            },
            scheduler: TaskScheduler.Default,
            state: (stamp, tick)
        );
    }

    /// <summary>Gets the kind counting the host time a holding host withheld steps for while a capture was owed, in
    /// engine ticks: <c>world.captures.held</c>. Paced by the wall clock, so two runs may differ.</summary>
    public static WorkKind HeldTicks { get; } = new(name: "world.captures.held", unit: "engine-ticks", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting ticks published while a scheduled capture armed at an earlier tick was still
    /// neither served nor refused: <c>world.captures.ticks-while-armed</c>. A host that holds its clock, as both rendered
    /// hosts do, keeps it at zero; a pump that does not hold steps on and counts whatever its frames were late
    /// for.</summary>
    public static WorkKind TicksWhileArmed { get; } = new(name: "world.captures.ticks-while-armed", unit: "count", workClass: WorkClass.Pacing);

    /// <summary>Gets the scheduler's counters, under <see cref="WorkSourceName"/>.</summary>
    public IWorkCounterSource Work => m_work;

    /// <summary>The name a counters report heads the scheduler's section with.</summary>
    public const string WorkSourceName = "world.captures";
    /// <summary>The host time, in seconds, one capture may hold the clock while the engine is ready.</summary>
    public const int HoldBudgetSeconds = 60;
    /// <summary><see cref="HoldBudgetSeconds"/> in engine ticks, the unit a holding host withholds time in.</summary>
    public const ulong HoldBudgetTicks = (HoldBudgetSeconds * FixedTickConversion.TicksPerSecond);
    /// <summary>The host time, in seconds, one capture may hold the clock while the engine is not ready:
    /// pipelines building, geometry uploading, or probe lighting converging.
    /// The calling gate separately bounds the whole run.</summary>
    public const int BuildHoldBudgetSeconds = 180;
    /// <summary><see cref="BuildHoldBudgetSeconds"/> in engine ticks.</summary>
    public const ulong BuildHoldBudgetTicks = (BuildHoldBudgetSeconds * FixedTickConversion.TicksPerSecond);

    /// <summary>Answers a host that holds its clock: whether to withhold its next step because a capture armed at the
    /// last published tick is still neither served nor refused. The render chain may not be able to serve it yet for
    /// any reason (the engine's pipelines not yet installed, a device being rebuilt); the answer is the same. The hold is
    /// bounded, and counts from readiness: time withheld while the engine is not ready is spent from
    /// <see cref="BuildHoldBudgetSeconds"/>, and time withheld while it is ready from <see cref="HoldBudgetSeconds"/>, each
    /// summed for this request. Once the budget the current hold draws on is spent, the capture is refused as
    /// <see cref="WorldCaptureRefusal.Unserved"/>, naming the current readiness blocker, and withdrawn from the chain,
    /// so the host steps on and a later capture can arm; a capture armed outside the
    /// schedule is refused through its request, with the same detail. A capture that cannot be served after its budget
    /// is spent is refused the same way at once. Each later accepted request receives its own budgets.</summary>
    /// <param name="withheldTicks">The host time withheld when the answer is <see langword="true"/>, counted under
    /// <see cref="HeldTicks"/>.</param>
    /// <returns><see langword="true"/> to withhold the step.</returns>
    public bool HoldsClock(ulong withheldTicks) {
        if (!AwaitsFrame) {
            return false;
        }

        var tick = (ScheduledAwaitsFrame
            ? m_pending!.Value.Tick
            : m_unscheduled!.Value.Tick);
        var request = (ScheduledAwaitsFrame ? m_pending!.Value.Request : m_unscheduled!.Value.Request);

        if (!ReferenceEquals(objA: m_heldRequest, objB: request)) {
            m_heldRequest = request;
            m_buildHeldTicks = 0;
            m_heldTicks = 0;
        }

        if (m_readiness is { IsReady: false } readiness) {
            if (m_buildHeldTicks >= BuildHoldBudgetTicks) {
                WithdrawAwaited(detail: $"{(readiness.NotReadyReason ?? "the engine was not ready")} (the host held its clock at tick {TickText(tick: tick)} while waiting for renderer readiness, until its {BuildHoldBudgetSeconds}-second readiness hold budget was spent)");

                return false;
            }

            m_buildHeldTicks = Spend(
                budget: BuildHoldBudgetTicks,
                held: m_buildHeldTicks,
                withheld: withheldTicks
            );
        } else {
            if (m_heldTicks >= HoldBudgetTicks) {
                WithdrawAwaited(detail: $"no frame served it (the host held its clock at tick {TickText(tick: tick)} until its {HoldBudgetSeconds}-second capture hold budget was spent)");

                return false;
            }

            m_heldTicks = Spend(
                budget: HoldBudgetTicks,
                held: m_heldTicks,
                withheld: withheldTicks
            );
        }

        m_work.Add(
            amount: ((long)Math.Min(
                val1: withheldTicks,
                val2: long.MaxValue
            )),
            kind: HeldTicks
        );

        return true;
    }

    // Spells a tick a capture was armed at; a capture armed before the first published tick names none.
    private static string TickText(ulong? tick) => (tick?.ToString(provider: CultureInfo.InvariantCulture) ?? "none");
    // Withdraws the capture the host holds for once its budget is spent: the scheduled one, which the manifest records as
    // Unserved, or the one armed outside the schedule, whose request carries the refusal.
    private void WithdrawAwaited(string detail) {
        if (ScheduledAwaitsFrame) {
            Withdraw(
                detail: detail,
                pending: m_pending!.Value
            );
        } else {
            WithdrawUnscheduled(detail: detail);
        }
    }
    // Refuses the capture armed outside the schedule and withdraws its request from the render chain, which then drops
    // it, so no later frame writes it and the disposal of the node holding it refuses nothing.
    private void WithdrawUnscheduled(string detail) {
        if (m_unscheduled is { } unscheduled) {
            m_unscheduled = null;
            _ = unscheduled.Request.TryFail(error: new OperationCanceledException(message: detail));
        }
    }
    // Adds withheld host time to a hold budget's spent time, saturating at the budget.
    private static ulong Spend(ulong budget, ulong held, ulong withheld) =>
        (((budget - held) > withheld)
            ? (held + withheld)
            : budget
        );
    private void Arm(WorldCaptureRow row, ulong tick) {
        if (string.IsNullOrEmpty(value: m_directory)) {
            EngineDiagnostics.For(source: "Puck.World.Console")?.WriteLine(value: $"[captures] {row.Station} tick {tick}: captures.directory did not resolve — skipping.");

            return;
        }

        var stateHash = ComputeStateHash(
            server: m_server,
            tick: tick
        );

        var (cameraInside, narration) = ProbeCameraInside();

        if (narration is { Length: > 0 }) {
            EngineDiagnostics.For(source: "Puck.World.Console")?.WriteLine(value: $"[captures] {row.Station} tick {tick}: {narration}");
        }

        if (cameraInside) {
            Refuse(
                detail: "the camera is inside geometry (map(cameraPos) <= 0); no frame written",
                refusal: WorldCaptureRefusal.CameraInside,
                stateHash: stateHash,
                station: row.Station,
                tick: tick
            );

            return;
        }

        ICaptureRequestTarget? target;
        var instance = row.Instance;

        try {
            if (
                (m_captureTarget is not null) &&
                (row.Screen is { } screen)
            ) {
                instance = (m_sources?.InstanceOf(screen: screen) ?? throw new ArgumentException(message: $"screen {screen} reads no source instance"));
            }

            target = m_captureTarget?.Invoke(arg: instance);
        } catch (ArgumentException exception) {
            Refuse(
                detail: $"the render graph cannot capture {((row.Screen is { } named) ? $"screen {named}'s source" : $"instance '{row.Instance}'")} ({exception.Message})",
                refusal: WorldCaptureRefusal.Failed,
                stateHash: stateHash,
                station: row.Station,
                tick: tick
            );

            return;
        }

        if (target is null) {
            EngineDiagnostics.For(source: "Puck.World.Console")?.WriteLine(value: $"[captures] {row.Station} tick {tick}: no renderer is composed — captures need host.presentation offscreen or windowed.");

            return;
        }

        try {
            Directory.CreateDirectory(path: m_directory);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or NotSupportedException)) {
            EngineDiagnostics.For(source: "Puck.World.Console")?.WriteLine(value: $"[captures] {row.Station} tick {tick}: could not create {m_directory} ({exception.Message}).");

            return;
        }

        if (m_pending is { } outstanding) {
            Refuse(
                detail: $"{outstanding.Station} tick {outstanding.Tick} still holds the render chain",
                refusal: WorldCaptureRefusal.Busy,
                stateHash: stateHash,
                station: row.Station,
                tick: tick
            );

            return;
        }

        if (target.PendingCapturePath is { } busyPath) {
            Refuse(
                detail: $"a capture of {busyPath} still holds the render chain",
                refusal: WorldCaptureRefusal.Busy,
                stateHash: stateHash,
                station: row.Station,
                tick: tick
            );

            return;
        }

        var frameName = string.Concat(
            str0: WorldCaptureRow.CaptureName(
                station: row.Station.Value,
                tick: tick
            ),
            str1: ".png"
        );
        var path = Path.Combine(
            path1: m_directory,
            path2: frameName
        );
        var request = new FrameCaptureRequest(path: path, converge: row.Converge) {
            Measurement = m_measurement,
        };

        try {
            target.RequestCapture(request: request);
        } catch (Exception exception) when ((exception is InvalidOperationException or ObjectDisposedException)) {
            Refuse(
                detail: $"the render chain refused the request ({exception.Message})",
                refusal: WorldCaptureRefusal.Failed,
                stateHash: stateHash,
                station: row.Station,
                tick: tick
            );

            return;
        }

        m_pending = new Pending(
            FrameName: frameName,
            Instance: instance,
            Palette: row.Palette,
            Reference: ((instance is null)
                ? null
                : m_sources?.ReferenceOf(instance: instance)),
            Path: path,
            Request: request,
            StateHash: stateHash,
            Station: row.Station,
            Tick: tick
        );
    }
    private static ulong ComputeStateHash(WorldServer server, ulong tick) => WorldStateHashComposition.Hash(
        scope: WorldStateHashScope.Capture,
        server: server,
        tick: tick
    );
    // Nearest-color match against the station's own authored palette — the mechanically honest census the render
    // path supports: the composed frame is a flat color surface, carrying no per-pixel material-id buffer to read.
    private static Dictionary<string, long> ComputeCensus(PngImage image, IReadOnlyList<WorldCapturePaletteEntry> palette) {
        var swatchMaterial = new int[palette.Count];
        var swatchR = new byte[palette.Count];
        var swatchG = new byte[palette.Count];
        var swatchB = new byte[palette.Count];

        for (var index = 0; (index < palette.Count); index++) {
            _ = HexColor.TryParseRgba(
                color: out var color,
                value: palette[index].Color
            );
            var rgba = color.Rgba;

            swatchMaterial[index] = palette[index].Material;
            swatchR[index] = ((byte)MathF.Round(x: (rgba.X * 255f)));
            swatchG[index] = ((byte)MathF.Round(x: (rgba.Y * 255f)));
            swatchB[index] = ((byte)MathF.Round(x: (rgba.Z * 255f)));
        }

        var counts = new Dictionary<string, long>();
        var pixels = image.RgbaPixels;
        var pixelCount = (image.Width * image.Height);

        for (var pixel = 0; (pixel < pixelCount); pixel++) {
            var offset = (pixel * 4);
            var r = pixels[offset];
            var g = pixels[(offset + 1)];
            var b = pixels[(offset + 2)];
            var bestIndex = 0;
            var bestDistance = long.MaxValue;

            for (var swatch = 0; (swatch < swatchMaterial.Length); swatch++) {
                var dr = (r - swatchR[swatch]);
                var dg = (g - swatchG[swatch]);
                var db = (b - swatchB[swatch]);
                var distance = (((((long)dr) * dr) + (((long)dg) * dg)) + (((long)db) * db));

                if (distance < bestDistance) {
                    bestDistance = distance;
                    bestIndex = swatch;
                }
            }

            var key = swatchMaterial[bestIndex].ToString(provider: CultureInfo.InvariantCulture);

            counts[key] = (counts.TryGetValue(
                key: key,
                value: out var existing
            )
                ? (existing + 1)
                : 1
            );
        }

        return counts;
    }
    // The camera position feeding the inside-check is read straight off the document — the same worldPoint a
    // 'select' op's winning case's program anchors at — rather than the compiled render rig, so this needs nothing
    // client-side. Every authored station camera therefore needs a leading 'anchor' op naming a worldPoint subject
    // (directly, or transitively through 'select'); anything else is an honest "cannot resolve" narration.
    private (bool Inside, string? Narration) ProbeCameraInside() {
        if (!TryResolveCameraPosition(
            position: out var position,
            reason: out var reason
        )) {
            return (false, $"could not resolve the active camera position ({reason}) — inside-check unchecked.");
        }

        if (m_server.SolidField is not { } field) {
            return (false, "no field-selecting collision provider is live — inside-check unchecked.");
        }

        var fixedPosition = FixedVector3.FromVector3(value: position);

        if (!field.Probe(
            distance: out var distance,
            gradient: out _,
            material: out _,
            position: in fixedPosition
        )) {
            return (false, "the field has no geometry to answer against — inside-check unchecked.");
        }

        return ((distance <= FixedQ4816.Zero), null);
    }
    private static bool TryFindCameraProgram(WorldDefinition definition, string name, out WorldCameraProgram program) {
        program = WorldCameraPrograms.Find(definition, name)!;
        return program is not null;
    }

    /// <summary>Resolves the position of the camera the first authored layout slot names, as the inside-check of a
    /// capture armed now reads it: the program's <c>anchor.worldPoint</c>, followed through <c>select</c> ops whose
    /// key reads the server's rows through a state mirror at the tick a capture arms at — the server's last completed
    /// tick, and the engine tick it completed at.</summary>
    /// <param name="position">The resolved world position, or zero when it does not resolve.</param>
    /// <param name="reason">Why the position does not resolve, or the empty string when it does.</param>
    /// <returns><see langword="true"/> when the position resolves.</returns>
    public bool TryResolveCameraPosition(out Vector3 position, out string reason) {
        var definition = m_server.Definition;

        position = default;
        m_state.Install(
            engineTick: m_server.CompletedEngineTicks,
            tick: ((m_server.NextInputTick > 0UL)
                ? (m_server.NextInputTick - 1UL)
                : 0UL)
        );

        if (definition.ViewsRaw is not { } views) {
            reason = "the document authors no views section";

            return false;
        }

        string? cameraName = null;

        foreach (var layout in views.Layouts) {
            foreach (var slot in (layout?.Slots ?? [])) {
                if (slot.Camera is { Length: > 0 } named) {
                    cameraName = named;

                    break;
                }
            }

            if (cameraName is not null) {
                break;
            }
        }

        if (cameraName is null) {
            reason = "no authored views.layouts slot names a camera";

            return false;
        }

        return TryResolveProgramPosition(
            definition: definition,
            depth: 0,
            position: out position,
            programName: cameraName,
            reason: out reason
        );
    }

    private bool TryResolveProgramPosition(WorldDefinition definition, string programName, int depth, out Vector3 position, out string reason) {
        position = default;

        if (depth > 8) {
            reason = $"'{programName}' resolves through more than 8 select/blend hops";

            return false;
        }

        if (!TryFindCameraProgram(
            definition: definition,
            name: programName,
            program: out var program
        )) {
            reason = $"camera program '{programName}' names no declared camera";

            return false;
        }

        if (program.AnchorOp?.Subject is WorldCameraSubject.WorldPoint worldPoint) {
            position = worldPoint.Point.Value;
            reason = string.Empty;

            return true;
        }

        if (program.SelectOp is { } select) {
            // Read as the presentation's camera reads it: the bound slot's value, eased unless the token asks for
            // .$target, at the armed tick.
            var key = ((long)MathF.Round(x: m_state.Scalar(
                fallback: 0f,
                scalar: select.Key
            )));
            var target = select.Default;

            foreach (var candidate in (select.Cases ?? [])) {
                if (candidate.Value == key) {
                    target = candidate.Program;

                    break;
                }
            }

            return TryResolveProgramPosition(
                definition: definition,
                depth: (depth + 1),
                position: out position,
                programName: target,
                reason: out reason
            );
        }

        reason = $"camera program '{programName}' authors neither an anchor.worldPoint nor a select op";

        return false;
    }
    // A served request lands only when the frame that served it showed the armed tick. Frames are composed between
    // steps, so the frame that completed the request showed the last tick published before completion was observed.
    private void Finalize(Pending pending, ulong? shownTick) {
        // Finalized only once the request has completed (a settle saw it, or a withdrawal found it already served), so its
        // result is read and never waited for.
        if (!pending.Request.Completion.IsCompleted) {
            throw new InvalidOperationException(message: "A capture was finalized before its request completed.");
        }

        var result = pending.Request.Completion.GetAwaiter().GetResult();

        if (result.Error is DeviceLostException deviceLost) {
            Refuse(
                detail: deviceLost.Message,
                refusal: WorldCaptureRefusal.DeviceLost,
                stateHash: pending.StateHash,
                station: pending.Station,
                tick: pending.Tick
            );

            return;
        }

        if (result.Error is { } error) {
            Refuse(
                detail: $"the capture failed ({error.Message})",
                refusal: WorldCaptureRefusal.Failed,
                stateHash: pending.StateHash,
                station: pending.Station,
                tick: pending.Tick
            );

            return;
        }

        if (shownTick != pending.Tick) {
            // The file on disk shows another tick under this capture's name; remove it so nothing reads it as this one.
            TryDelete(path: pending.Path);
            Refuse(
                detail: $"armed at tick {pending.Tick}, but the frame that served it showed tick {(shownTick?.ToString(provider: CultureInfo.InvariantCulture) ?? "none")}",
                refusal: WorldCaptureRefusal.Stale,
                stateHash: pending.StateHash,
                station: pending.Station,
                tick: pending.Tick
            );

            return;
        }

        byte[] bytes;

        try {
            bytes = File.ReadAllBytes(path: pending.Path);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            Refuse(
                detail: $"the capture completed but {pending.Path} could not be read ({exception.Message})",
                refusal: WorldCaptureRefusal.Failed,
                stateHash: pending.StateHash,
                station: pending.Station,
                tick: pending.Tick
            );

            return;
        }

        PngImage image;

        try {
            image = PngDecoder.Decode(pngBytes: bytes);
        } catch (Exception exception) when ((exception is InvalidDataException or EndOfStreamException)) {
            Refuse(
                detail: $"{pending.Path} did not decode as PNG ({exception.Message})",
                refusal: WorldCaptureRefusal.Failed,
                stateHash: pending.StateHash,
                station: pending.Station,
                tick: pending.Tick
            );

            return;
        }

        var verdict = Judge(
            image: image,
            pending: pending,
            regionTick: result.Tick
        );

        Record(entry: new WorldCaptureManifestEntry(
            Census: ComputeCensus(
                image: image,
                palette: pending.Palette
            ),
            Detail: null,
            Frame: pending.FrameName,
            RegionTick: result.Tick,
            Refusal: null,
            Settled: (result.MeasurementStamp ?? MeasurementState.Stamp(state: m_measurement)),
            SourceVerdict: verdict,
            StateHash: pending.StateHash.ToString(format: "x16", provider: CultureInfo.InvariantCulture),
            Station: pending.Station.Value,
            Tick: pending.Tick
        ));
    }
    // Holds a landed capture of a source instance to the image its source states it shows, when the source states one:
    // the reference must state the tick the frame was rendered at, and every pixel must match it exactly.
    private WorldCaptureSourceVerdict? Judge(Pending pending, PngImage image, ulong? regionTick) {
        if (pending.Instance is not { } instance) {
            return null;
        }

        var current = m_sources?.ReferenceOf(instance: instance);
        var reference = (pending.Reference ?? current);

        if (reference is null) {
            return null;
        }

        var descriptor = reference.Descriptor;
        var expected = new byte[checked((int)((((ulong)descriptor.Width) * descriptor.Height) * 4UL))];
        var stated = reference.TryWriteReference(
            rgba: expected,
            stamp: out var stamp
        );

        // The source running now, when the one held at arming states another tick: a source rebuilt before it served.
        if (
            (stamp.Tick != regionTick) &&
            (current is not null) &&
            !ReferenceEquals(
                objA: current,
                objB: reference
            )
        ) {
            reference = current;
            descriptor = reference.Descriptor;
            expected = new byte[checked((int)((((ulong)descriptor.Width) * descriptor.Height) * 4UL))];
            stated = reference.TryWriteReference(
                rgba: expected,
                stamp: out stamp
            );
        }

        WorldCaptureSourceVerdict verdict;

        if (!stated) {
            verdict = new(
                Detail: $"source '{instance}' states no image",
                Holds: false
            );
        } else if (stamp.Tick != regionTick) {
            verdict = new(
                Detail: $"source '{instance}' states the image of tick {stamp.Tick}, and the capture shows tick {(regionTick?.ToString(provider: CultureInfo.InvariantCulture) ?? "none")}",
                Holds: false
            );
        } else if (
            (image.Width != descriptor.Width) ||
            (image.Height != descriptor.Height)
        ) {
            verdict = new(
                Detail: $"the capture is {image.Width}x{image.Height}, and source '{instance}' is {descriptor.Width}x{descriptor.Height}",
                Holds: false
            );
        } else {
            var result = ImageSourceVerdict.Compare(
                actual: image.RgbaPixels,
                descriptor: descriptor,
                expected: expected
            );

            verdict = new(
                Detail: result.ToString(),
                Holds: result.Holds
            );
        }

        EngineDiagnostics.For(source: "Puck.World.Console")?.WriteLine(value: $"[captures] {pending.Station} tick {pending.Tick}: verdict {verdict.Detail}.");

        return verdict;
    }
    private void Record(WorldCaptureManifestEntry entry) {
        m_landed.Add(item: entry);
        WriteManifest();
    }
    private void Refuse(CellName station, ulong tick, ulong stateHash, WorldCaptureRefusal refusal, string detail) {
        var kind = JsonNamingPolicy.CamelCase.ConvertName(name: refusal.ToString());

        EngineDiagnostics.For(source: "Puck.World.Console")?.WriteLine(value: $"[captures] {station} tick {tick}: REFUSED {kind} — {detail}.");
        Record(entry: new WorldCaptureManifestEntry(
            Census: null,
            Detail: detail,
            Frame: null,
            RegionTick: null,
            Refusal: refusal,
            StateHash: stateHash.ToString(format: "x16", provider: CultureInfo.InvariantCulture),
            Station: station.Value,
            Tick: tick
        ));
    }
    // Observes the outstanding capture at a step boundary. A completed request is settled against the tick its frame
    // showed; an uncompleted one stays armed on the render chain, since only serving or disposal can release it.
    private void Settle() {
        if (
            (m_pending is not { } pending) ||
            !pending.Request.Completion.IsCompleted
        ) {
            return;
        }

        m_pending = null;
        Finalize(
            pending: pending,
            shownTick: m_lastPublishedTick
        );
    }
    private static void TryDelete(string path) {
        if (!FileRemoval.TryDelete(failure: out var failure, path: path)) {
            EngineDiagnostics.For(source: "Puck.World.Console")?.WriteLine(value: $"[captures] could not remove {path} ({failure.Message}).");
        }
    }
    private void WriteManifest() {
        var manifest = new WorldCaptureManifest(
            Backend: m_backend,
            Captures: m_landed,
            Schema: WorldCaptureManifest.SchemaId,
            World: m_worldFile
        );
        var path = Path.Combine(
            path1: m_directory,
            path2: "manifest.json"
        );

        try {
            Directory.CreateDirectory(path: m_directory);
            File.WriteAllText(
                contents: JsonSerializer.Serialize(
                    options: ManifestSerializerOptions,
                    value: manifest
                ),
                path: path
            );
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            EngineDiagnostics.For(source: "Puck.World.Console")?.WriteLine(value: $"[captures] could not write {path} ({exception.Message}).");
        }
    }
    // Refuses an unserved capture as Unserved and withdraws its request from the render chain, which then drops it, so
    // no later frame writes it and a later capture can arm. A request a frame completed first is settled instead.
    private void Withdraw(Pending pending, string detail) {
        m_pending = null;

        if (!pending.Request.TryFail(error: new OperationCanceledException(message: detail))) {
            Finalize(
                pending: pending,
                shownTick: m_lastPublishedTick
            );

            return;
        }

        Refuse(
            detail: detail,
            refusal: WorldCaptureRefusal.Unserved,
            stateHash: pending.StateHash,
            station: pending.Station,
            tick: pending.Tick
        );
    }

    /// <summary>Settles the outstanding capture as the run ends: after the host's last produced frame, and before it
    /// disposes the render chain, so the capture is decided while the chain that would have served it is alive. A
    /// served request is recorded exactly as a later step boundary would record it; an unserved one is refused as
    /// <see cref="WorldCaptureRefusal.Unserved"/> and withdrawn, since no frame will ever serve it. An unserved capture
    /// armed outside the schedule is refused through its request and withdrawn the same way, so the disposal of the node
    /// holding it refuses nothing.</summary>
    public void Drain() {
        if (m_unscheduled is { } unscheduled) {
            if (unscheduled.Request.Completion.IsCompleted) {
                m_unscheduled = null;
            } else {
                WithdrawUnscheduled(detail: $"the run ended before any frame served it (armed after tick {TickText(tick: unscheduled.Tick)}, last completed tick {TickText(tick: m_lastPublishedTick)}){NotReadyText()}");
            }
        }

        if (m_pending is not { } pending) {
            return;
        }

        if (pending.Request.Completion.IsCompleted) {
            Settle();

            return;
        }

        Withdraw(
            detail: $"the run ended before any frame served it (last completed tick {TickText(tick: m_lastPublishedTick)}){NotReadyText()}",
            pending: pending
        );
    }

    // The engine's not-ready reason a refusal at the run's end appends, or nothing while it is ready.
    private string NotReadyText() => ((m_readiness is { IsReady: false } readiness)
        ? $"; {readiness.NotReadyReason}"
        : "");

    /// <summary>The authority tick-complete hook: settles the outstanding capture against the frames composed since
    /// the previous tick, then arms every row scheduled at <paramref name="tick"/>. A tick published twice (a rewound
    /// authority timeline) arms nothing the second time.</summary>
    /// <param name="tick">The just-completed simulation tick.</param>
    public void PublishTick(ulong tick) {
        Settle();

        if (m_unscheduled is { Request.Completion.IsCompleted: true }) {
            m_unscheduled = null;
        }

        // Still armed after settling: this tick was stepped while an earlier tick's capture was owed its frame.
        if (m_pending is not null) {
            m_work.Count(kind: TicksWhileArmed);
        }

        m_lastPublishedTick = tick;

        _ = m_schedule.Publish(
            fire: static (armed, row) => armed.Scheduler.Arm(
                row: row,
                tick: armed.Tick
            ),
            state: (Scheduler: this, Tick: tick),
            tick: tick
        );
    }
}
