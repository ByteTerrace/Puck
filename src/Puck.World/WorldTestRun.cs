using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Diagnostics;
using Puck.Commands;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

/// <summary>One scheduled command as it landed, wire-shaped to the <c>puck.world.test-run.v1</c> contract.</summary>
internal sealed record WorldTestRunManifestEntry(
    ulong Tick,
    string Principal,
    string Command,
    string Outcome,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Detail
);
/// <summary>One local edit verdict or scoped-replay refusal, as the server's own echo reported it.</summary>
/// <remarks>Carries no tick. An echo reaches this type when the server narrates it, which is not the tick coordinate
/// the edit applied on: the manifest records only facts a rerun of the same document reproduces exactly, so
/// fresh-boot equivalence checks can compare manifests byte for byte.</remarks>
internal sealed record WorldTestRunManifestEcho(bool Rejected, string Message);
/// <summary>One world an armed run exported at the export tick.</summary>
/// <param name="World">The world's name — <see cref="WorldScheduleSection.BootWorldName"/> for the world this
/// process booted with, else the armed instance's own name.</param>
/// <param name="Export">The export's file name beside this manifest.</param>
/// <param name="Tick">The tick this world's export was taken at, on its own authority timeline.</param>
/// <param name="Started">Whether this world is running; a sibling the run could not start exports nothing and
/// carries the reason.</param>
/// <param name="Reason">Why a sibling did not start, or <see langword="null"/>.</param>
/// <param name="Document">The document id of an instance a crossing started, which no schedule armed and whose name
/// is minted by the host; <see langword="null"/> for the booted world and for an armed sibling, which the document
/// names itself.</param>
internal sealed record WorldTestRunManifestWorld(
    string World,
    string Export,
    ulong Tick,
    bool Started,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Document = null
);
/// <summary>The <c>test-run.json</c> document a scheduled run writes beside its state export.</summary>
/// <param name="Schema">The manifest's schema id.</param>
/// <param name="World">The world document's file name.</param>
/// <param name="AuthoredExportTick">The tick the document's own <c>schedule</c> section derives.</param>
/// <param name="ExportTick">The tick the export beside this manifest was actually taken at. Below
/// <paramref name="AuthoredExportTick"/> only for a run that ended early.</param>
/// <param name="Truncated">Whether the run ended before it reached <paramref name="AuthoredExportTick"/>, so the
/// export beside this manifest is what the world reached rather than what it was asked for.</param>
/// <param name="Export">The state export's file name.</param>
/// <param name="Worlds">One entry per world this run exported: the booted one, then each armed instance in
/// declaration order.</param>
/// <param name="Submissions">One entry per DECLARED row, in declaration order, whether or not its tick was ever
/// reached; a row the run never published records <see cref="WorldScheduleSection.OutcomeUnreached"/>.</param>
/// <param name="Echoes">Every local edit verdict and scoped-replay refusal the run recorded.</param>
internal sealed record WorldTestRunManifest(
    string Schema,
    string World,
    ulong AuthoredExportTick,
    ulong ExportTick,
    bool Truncated,
    string Export,
    IReadOnlyList<WorldTestRunManifestWorld> Worlds,
    IReadOnlyList<WorldTestRunManifestEntry> Submissions,
    IReadOnlyList<WorldTestRunManifestEcho> Echoes
);
/// <summary>
/// Adapts a test world's <c>schedule</c> section to <see cref="WorldTickScript"/> and exports the resulting
/// canonical states and per-step answers at the authored export tick. This is test-run bookkeeping, not another
/// scheduler or replay: world.at owns tick dispatch, and replay.* owns recording and re-drive.
/// </summary>
/// <remarks>
/// <para>Each line uses its own seat-bound session and receives that session's settled answer. An unrelated
/// command with identical text cannot claim a test step's result.</para>
/// <para>A refusal is recorded and exported, never thrown: a test world often schedules a command precisely to
/// prove the world refuses it.</para>
/// </remarks>
internal sealed class WorldTestRun {
    public int AuthorityTicks { get; private set; }
    public long ExportTicks { get; private set; }

    public event Action? FirstTick;

    private sealed record Landed(string PrincipalLabel, WorldTickScript.Line Line);

    /// <summary>The bound on recorded edit echoes, so a long run cannot grow the manifest without limit.</summary>
    public const int MaxEchoes = 256;

    // Relaxed escaping so an authored command line reads back as the author wrote it: a transform payload is all
    // quotes, and escaping every one of them makes the manifest unreadable for its one human audience.
    private static readonly JsonSerializerOptions ManifestSerializerOptions = new() {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NewLine = "\n",
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private string m_directory = string.Empty;
    private readonly List<WorldTestRunManifestEcho> m_echoes = [];

    private ulong m_exportTick;

    private readonly WorldInstanceHost m_instances;

    private readonly List<Landed> m_landed = [];

    private readonly WorldServer m_server;

    // One entry per world this run exports, in the order the manifest lists them: the booted world first, then each
    // armed sibling. A sibling that refused to start keeps its entry so the manifest says why rather than dropping
    // the world the document asked for.
    private readonly List<WorldTestRunManifestWorld> m_worlds = [];
    private string m_worldDirectory = string.Empty;
    private string m_worldFile = string.Empty;

    private readonly bool m_armed;

    private bool m_armedInstances;
    private bool m_exported;

    private readonly WorldTickScript m_tickScript;
    private readonly Func<InputRouter> m_router;

    public event Action? Exported;
    /// <summary>The completed ticks between two progress reports of a run or its replay: few enough that a world of
    /// thousands of bodies on a loaded machine reports well inside the test runner's progress budget.</summary>
    public const int ProgressTicks = 30;

    public event Action<ulong>? Progress;
    /// <summary>Raised at every completed tick of an armed run, before the export it may take.</summary>
    public event Action<ulong>? Ticked;

    /// <summary>Gets each declared schedule row's principal and its armed line, in declaration order.</summary>
    public IEnumerable<(string Principal, WorldTickScript.Line Line)> Lines => m_landed.Select(selector: static landed => (landed.PrincipalLabel, landed.Line));

    public WorldTestRun(WorldServer server, WorldDefinitionSource definitionSource, WorldTickScript tickScript, Func<InputRouter> router, WorldInstanceHost instances, WorldScheduleRoot scheduleRoot) {
        ArgumentNullException.ThrowIfNull(argument: server);
        ArgumentNullException.ThrowIfNull(argument: scheduleRoot);
        ArgumentNullException.ThrowIfNull(argument: definitionSource);
        ArgumentNullException.ThrowIfNull(argument: instances);
        ArgumentNullException.ThrowIfNull(argument: tickScript);
        ArgumentNullException.ThrowIfNull(argument: router);

        m_instances = instances;
        m_armed = scheduleRoot.IsArmed;

        m_server = server;
        m_tickScript = tickScript;
        m_router = router;
        Reset(definitionSource.SourcePath, (m_armed ? scheduleRoot.Directory : string.Empty));
    }

    public void Reset(string sourcePath, string directory) {
        ExportTicks = 0;
        AuthorityTicks = 0;
        m_tickScript.Clear();
        m_echoes.Clear();
        m_landed.Clear();
        m_worlds.Clear();
        m_armedInstances = false;
        m_exported = false;

        m_worldDirectory = WorldDocumentPaths.DirectoryOf(documentPath: sourcePath);
        m_worldFile = Path.GetFileName(path: sourcePath);

        var schedule = m_server.Configuration.Schedule;

        m_directory = (((schedule is not null) && m_armed)
            ? directory
            : string.Empty
        );
        m_exportTick = (schedule?.ExportTick ?? 0UL);

        if (schedule is not { Rows: { } rows }) {
            return;
        }

        if (!m_armed) {
            Console.Error.WriteLine(value: $"[test.run] {m_worldFile} authors a schedule ({rows.Count} row(s), export tick {m_exportTick}) and this boot did not arm it — no row is submitted and no export is written. Pass --schedule-dir <directory> to run it.");

            return;
        }

        // Every declared row gets its manifest entry HERE, not at submission, so the manifest is total over the
        // document's rows: a row whose tick the run never reached records itself as unreached rather than going
        // missing, which is the difference between a dropped step and a silent one.
        foreach (var row in rows) {
            if (row is null) {
                continue;
            }

            _ = PrincipalTokens.TryParse(principal: out var principal, token: row.Principal);
            if (m_tickScript.ArmSeat(
                tick: row.Tick,
                text: WorldScheduleCommands.EffectiveCommand(row: row),
                slot: principal.Index,
                router: m_router,
                line: out var line
            ) is { } refusal) {
                throw new InvalidOperationException(message: $"test step could not arm: {refusal}");
            }
            m_landed.Add(item: new Landed(PrincipalLabel: row.Principal, Line: line));
        }
    }

    /// <summary>Gets a value indicating whether this run submits the document's schedule: the document authors one
    /// and the boot armed it with <c>--schedule-dir</c>.</summary>
    public bool IsArmed => (m_armed && (m_server.Configuration.Schedule is not null));

    private void Export(ulong tick, bool truncated) {
        var exportStarted = Stopwatch.GetTimestamp();

        m_exported = true;

        if (m_directory.Length == 0) {
            Console.Error.WriteLine(value: $"[test.run] tick {tick}: no schedule directory was armed — nothing written.");

            return;
        }

        try {
            _ = Directory.CreateDirectory(path: m_directory);

            var exportPath = Path.Combine(
                path1: m_directory,
                path2: WorldScheduleSection.ExportFileName
            );

            File.WriteAllBytes(
                bytes: WorldStateExport.ToCanonicalJson(server: m_server),
                path: exportPath
            );

            // Every armed sibling is exported at this same host step, so the set of exports describes one moment of
            // the composed run rather than each world's own idea of when it was asked.
            var worlds = new List<WorldTestRunManifestWorld>(capacity: (m_worlds.Count + 1)) {
                new(
                Export: WorldScheduleSection.ExportFileName,
                Reason: null,
                Started: true,
                Tick: tick,
                World: WorldScheduleSection.BootWorldName
            ),
            };

            foreach (var sibling in m_worlds) {
                worlds.Add(item: ((m_instances.TryGet(
                    instance: out var instance,
                    name: sibling.World
                ) && (instance is { } running))
                    ? ExportInstance(
                        instance: running,
                        sibling: sibling,
                        tick: tick
                    )
                    : (sibling with { Started = false, Reason = (sibling.Reason ?? "the instance is no longer admitted") })
                ));
            }
            // A crossing starts instances no schedule armed, under names the host mints. Each one that judges something
            // (its document carries a verdict row) is exported too, so a verdict written into the document a body crosses
            // into is read from the world it names.
            foreach (var name in m_instances.Names) {
                if (
                    m_worlds.Exists(match: armed => string.Equals(a: armed.World, b: name, comparisonType: StringComparison.Ordinal)) ||
                    !m_instances.TryGet(instance: out var started, name: name) ||
                    (started is not { } running) ||
                    WorldDefinitionLoader.IsBootInstance(name: name) ||
                    !running.Server.Configuration.State.Any(predicate: static row => (row?.Verdict is not null))
                ) {
                    continue;
                }

                worlds.Add(item: ExportInstance(
                    instance: running,
                    sibling: new WorldTestRunManifestWorld(
                        Document: DocumentOf(instance: running),
                        Export: WorldScheduleSection.ExportFileNameFor(world: name),
                        Reason: null,
                        Started: true,
                        Tick: 0UL,
                        World: name
                    ),
                    tick: tick
                ));
            }
            File.WriteAllText(
                contents: JsonSerializer.Serialize(
                    options: ManifestSerializerOptions,
                    value: new WorldTestRunManifest(
                        AuthoredExportTick: m_exportTick,
                        Export: WorldScheduleSection.ExportFileName,
                        ExportTick: tick,
                        Truncated: truncated,
                        Echoes: m_echoes,
                        Schema: WorldScheduleSection.ManifestSchemaId,
                        Submissions: [.. m_landed.Select(selector: static landed => new WorldTestRunManifestEntry(
                            Command: landed.Line.Text,
                            Detail: ((landed.Line.Answer.Length == 0) ? null : landed.Line.Answer),
                            Outcome: ((landed.Line.Outcome == "ran") ? WorldScheduleSection.OutcomeSubmitted : landed.Line.Outcome),
                            Principal: landed.PrincipalLabel,
                            Tick: landed.Line.Tick
                        ))],
                        World: m_worldFile,
                        Worlds: worlds
                    )
                ),
                path: Path.Combine(
                    path1: m_directory,
                    path2: WorldScheduleSection.ManifestFileName
                )
            );
            Console.Error.WriteLine(value: $"[test.run] tick {tick}: export -> {exportPath}");
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or NotSupportedException)) {
            Console.Error.WriteLine(value: $"[test.run] tick {tick}: the export could not be written: {exception.Message}");
        } finally {
            ExportTicks += (Stopwatch.GetTimestamp() - exportStarted);
        }
    }
    // The id the instance's document authors, which is the name a test addresses it by; the instance's own name for a
    // document that authors none.
    private static string DocumentOf(WorldInstance instance) => ((instance.Server.Configuration.DocumentId is { Length: > 0 } id)
        ? id
        : instance.Name);
    private WorldTestRunManifestWorld ExportInstance(WorldInstance instance, WorldTestRunManifestWorld sibling, ulong tick) {
        var server = instance.Server;
        var exportPath = Path.Combine(
            path1: m_directory,
            path2: sibling.Export
        );

        File.WriteAllBytes(
            bytes: WorldStateExport.ToCanonicalJson(server: server),
            path: exportPath
        );
        Console.Error.WriteLine(value: $"[test.run] tick {tick}: export '{sibling.World}' -> {exportPath}");

        return (sibling with { Started = true, Tick = (server.NextInputTick - 1UL) });
    }

    /// <summary>Starts every sibling world the armed document declares, the way <c>world.instance.start</c> starts
    /// one: its own document and authority, stepped in this host's own fixed step and exported at the same tick.
    /// A no-op on an unarmed boot and on a document declaring none.</summary>
    /// <remarks>Called once, after the container is built and the boot row is admitted — an instance cannot start
    /// before the host holds the world this process booted with.</remarks>
    public void ArmInstances() {
        if (
            m_armedInstances ||
            !IsArmed ||
            (m_server.Configuration.Schedule?.Instances is not { Count: > 0 } declared)
        ) {
            return;
        }

        m_armedInstances = true;

        foreach (var instance in declared) {
            if (instance is null) {
                continue;
            }

            // A sibling is named the way a `references` row names one: relative to the document that declared it,
            // so an armed set travels as one directory rather than binding to the process's launch directory.
            var started = m_instances.TryStart(
                instance: out var row,
                name: instance.Name,
                path: WorldDocumentPaths.Resolve(
                    documentDirectory: m_worldDirectory,
                    path: WorldDocumentName.DocumentFile(name: instance.Document)
                ),
                reason: out var reason
            );

            // Every world is exported at the host step boot's export tick falls on, so an instance running at
            // another rate would be exported at whatever tick its own accumulator had reached — a coordinate the
            // document never named. Refused rather than exported under a tick nobody asked for.
            if (
                started &&
                (row is { } admitted) &&
                (admitted.Server.Configuration.SimulationRateHz != m_server.Configuration.SimulationRateHz)
            ) {
                started = false;
                reason = $"its simulation.rateHz {admitted.Server.Configuration.SimulationRateHz} differs from the booted world's {m_server.Configuration.SimulationRateHz} — an armed run exports every world at one host step, which is a coordinate only worlds sharing a rate reach together";

                _ = m_instances.TryRetire(
                    name: instance.Name,
                    reason: out _
                );
            }

            m_worlds.Add(item: new WorldTestRunManifestWorld(
                Export: WorldScheduleSection.ExportFileNameFor(world: instance.Name),
                Reason: (started
                    ? null
                    : reason),
                Started: started,
                Tick: 0UL,
                World: instance.Name
            ));
            Console.Error.WriteLine(value: (started
                ? $"[test.run] armed '{instance.Name}' from {instance.Document}"
                : $"[test.run] '{instance.Name}' did not start — {reason}"
            ));
        }
    }
    /// <summary>Records a truncated run when the run ended before the authored export tick: the export beside the
    /// manifest is what the world reached, and the manifest says so rather than presenting it as the export.</summary>
    public void Drain() {
        if (
            !IsArmed ||
            m_exported
        ) {
            return;
        }

        var reached = ((m_server.NextInputTick > 0UL)
            ? (m_server.NextInputTick - 1UL)
            : 0UL
        );

        Console.Error.WriteLine(value: $"[test.run] the run ended at tick {reached} before the export tick {m_exportTick} — recording a truncated run, not an export.");
        Export(
            tick: reached,
            truncated: true
        );
    }
    /// <summary>Records one local edit verdict or scoped-replay refusal the server echoed — the door a buffered mutation's accept or
    /// refuse arrives through, which no command result carries.</summary>
    /// <param name="rejected">Whether the edit was refused.</param>
    /// <param name="message">The server's own reason or confirmation.</param>
    /// <remarks>Recorded rather than attributed to a row: a verb registers its correlation id inside its own
    /// submission, so nothing here can say which scheduled row an echo answers without guessing. A test world
    /// scheduling a command the world must refuse reads the refusal here, beside the row that submitted it.</remarks>
    public void NoteEcho(bool rejected, string message) {
        if (
            !IsArmed ||
            (m_echoes.Count >= MaxEchoes)
        ) {
            return;
        }

        m_echoes.Add(item: new WorldTestRunManifestEcho(
            Message: message,
            Rejected: rejected
        ));
    }
    /// <summary>Returns the authored export tick while the armed run has not exported and it lies after
    /// <paramref name="completedTick"/>: the tick a fast-forwarding drive's burst ends on, so the run stops stepping at
    /// its export. The schedule's seat steps are armed on <see cref="WorldTickScript"/> and answer there.</summary>
    /// <param name="completedTick">The boot authority's last completed tick, the coordinate <see cref="PublishTick"/>
    /// takes.</param>
    /// <returns>The export tick, or <see langword="null"/>.</returns>
    public ulong? NextBarrier(ulong completedTick) => ((IsArmed && !m_exported && (m_exportTick > completedTick))
        ? m_exportTick
        : null);
    /// <summary>Writes the test result when the completed tick reaches the authored export tick.</summary>
    /// <param name="tick">The completed tick.</param>
    public void PublishTick(ulong tick) {
        if (!IsArmed || m_exported) {
            return;
        }
        if (AuthorityTicks == 0) { FirstTick?.Invoke(); }
        if ((tick % ProgressTicks) == 0) { Progress?.Invoke(tick); }
        Ticked?.Invoke(tick);
        // Replay probes own per-authority tick hashes. A verdict-only run needs only the export and answers;
        // hashing again here duplicates the probe during reproduction and serves no manifest reader.
        AuthorityTicks++;
        foreach (var name in m_instances.Names) {
            if ((name != WorldInstanceHost.BootInstanceName) &&
                m_instances.TryGet(instance: out var instance, name: name) && (instance is not null)) {
                AuthorityTicks++;
            }
        }
        if (tick >= m_exportTick) {
            Export(
                tick: tick,
                truncated: false
            );
            Exported?.Invoke();
        }
    }
}
