using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

/// <summary>A live drive's read-back (<c>replay.status</c>): which tape is being driven, how far it has come, where
/// it stops, and whether it hands over to a recording there.</summary>
/// <param name="SourceName">The tape being driven.</param>
/// <param name="Cursor">The number of recorded ticks already stepped into the live session.</param>
/// <param name="Target">The recorded tick count the drive stops at (the <c>to</c> tick, or the tape's end).</param>
/// <param name="TapeTicks">The tape's own recorded tick count.</param>
/// <param name="ForkName">The recording the drive hands over to at <see cref="Target"/>, or <see langword="null"/>
/// for a plain drive.</param>
/// <param name="FastForward">Whether the drive steps as many recorded ticks per host step as the shell allows
/// rather than one per live tick.</param>
/// <param name="DivergedAt">The first driven tick whose live authoritative hash disagreed with the recording, or <c>-1</c>
/// while every driven tick has matched.</param>
public readonly record struct WorldReplayDriveProgress(string SourceName, int Cursor, int Target, int TapeTicks, string? ForkName, bool FastForward, int DivergedAt);
public sealed partial class WorldReplayTape {
    private DriveState? m_drive;

    /// <summary>Raised after a live drive installs its starting authority timeline. The composition root refreshes
    /// local route epochs so input deduplication and presentation do not retain the replaced timeline's cursor.</summary>
    public event Action? TimelineRestored;

    // The history's seek installs a past timeline through the same subscribers a drive's boot image reaches.
    internal void RaiseTimelineRestored() => TimelineRestored?.Invoke();

    // One live drive's whole mutable state — dropped the instant the drive ends, so no field of it can leak into
    // the recording a fork hands over to.
    private sealed class DriveState {
        public int Cursor { get; set; }
        public bool FastForward { get; init; }
        public string? ForkName { get; init; }
        // Set by InjectDriveTick, cleared by NoteDriveTick: the recorded tick at Cursor is in the server's doors and
        // the next step consumes it. Guards a shell that steps without injecting (or injects twice).
        public bool Injected { get; set; }
        public required WorldReplaySnapshot Source { get; init; }
        public required string SourceName { get; init; }
        public required int Target { get; init; }

        public int DivergedAt { get; set; } = -1;
        public List<ulong> LiveHashes { get; } = [];
        public List<ulong> LiveAuthoritativeHashes { get; } = [];
        public List<ulong[]> LiveComponentHashes { get; } = [];
        public List<bool> ExpectedMutationOutcomes { get; } = [];
        public Queue<bool> ReplayedMutationOutcomes { get; } = new();
    }

    /// <summary>Gets the live drive in progress, or <see langword="null"/> while <see cref="Mode"/> is not
    /// <see cref="WorldReplayMode.Replaying"/>.</summary>
    public WorldReplayDriveProgress? DriveProgress => ((m_drive is { } drive)
        ? new WorldReplayDriveProgress(
            Cursor: drive.Cursor,
            DivergedAt: drive.DivergedAt,
            FastForward: drive.FastForward,
            ForkName: drive.ForkName,
            SourceName: drive.SourceName,
            TapeTicks: drive.Source.TickCount,
            Target: drive.Target
        )
        : null
    );
    /// <summary>Gets the most recorded ticks a fast-forwarding drive may step inside one shell call — two seconds of
    /// the tape's own simulation time. Pacing only: it bounds how long one host frame stalls, and the next call
    /// resumes at the cursor this one left.</summary>
    public int FastForwardBurst => ((m_drive is { } drive)
        ? Math.Max(
            val1: 1,
            val2: ((int)Math.Min(
                val1: (drive.Source.SimulationRate * 2UL),
                val2: int.MaxValue
            ))
        )
        : 1
    );
    /// <summary>Returns the most ticks a fast-forwarding drive may step in one host step from
    /// <paramref name="completedTick"/>: <see cref="FastForwardBurst"/>, cut at the next barrier, so the burst ends on
    /// the barrier's own tick and the host's control phase and frame run before the tick after it. A barrier is a tick
    /// at which a hook the host publishes each completed tick to must fire on its exact tick: a <c>world.at</c> or
    /// schedule line, a <c>world.wait</c> release, a capture row, a test run's export. Pacing only, as the burst is:
    /// what each tick computes never depends on it.</summary>
    /// <param name="completedTick">The tick completed before the burst's first tick, in the caller's coordinate.</param>
    /// <param name="nextBarrier">The earliest barrier after <paramref name="completedTick"/>, in the same coordinate,
    /// asked before the burst's first tick, or <see langword="null"/> when none is armed.</param>
    /// <returns><c>min(FastForwardBurst, nextBarrier - completedTick)</c>, and at least one.</returns>
    public int FastForwardBurstBefore(ulong completedTick, ulong? nextBarrier) {
        var burst = FastForwardBurst;

        if (nextBarrier is not { } barrier) {
            return burst;
        }
        if (barrier <= completedTick) {
            return 1;
        }
        return ((int)Math.Min(val1: (barrier - completedTick), val2: ((ulong)burst)));
    }
    /// <summary>Gets a value indicating whether the shell should step the live server again inside the same call —
    /// a fast-forwarding drive that has not reached its target yet.</summary>
    public bool WantsFastForwardStep => ((m_drive is { FastForward: true } drive) && (drive.Cursor < drive.Target));

    // Every live drive ends here: seats return to live input, a completed fork hands its prefix over to a fresh
    // recording, and anything else — a plain drive's end, or a cancel — leaves the tape Idle. Either way the sessions the
    // drive restored that no observer holds end last, where a fork's recording captures their ends.
    private void EndDrive(bool completed) {
        m_liveServer.DrawKeys.AdvanceGeneration();
        EndDriveCore(completed: completed);
        m_liveServer.EndUnobservedSessions();
    }
    // A drive seats each profiled seat on a detached copy of the identity its tape pinned, so a replayed identity write
    // lands on the copy and never in the catalog. When the drive ends the copy is discarded: a seat this authority's own
    // catalog owns returns to the live owned identity, where a later write is saved again, and where the copy differs from
    // it the difference is narrated as drift. A seat the catalog does not own (a visitor, or an id it holds no document
    // for) keeps what it carries.
    private HashSet<int> RebindOwnedSeats() {
        var population = m_liveServer.Population;
        var profiles = m_liveServer.Profiles;
        var rebound = new HashSet<int>();

        for (var slot = 0; (slot < population.LocalSeatCount); slot++) {
            if (
                !population.IsActive(index: slot) ||
                (population.EntryBody(index: slot)?.Profile is not { } detached) ||
                profiles.Owns(identity: detached) ||
                (m_liveServer.HomeSeatIdentity(
                    id: detached.Id,
                    mobility: population.CurrentMobility(index: slot),
                    slot: slot
                ) is not { } live)
            ) {
                continue;
            }

            WorldReplaySnapshot.ReportAdoptionDrift(
                current: live,
                narrationHub: profiles.NarrationHub,
                taped: detached,
                used: WorldReplaySnapshot.DriveEndTapedUsed
            );

            var color = population.BodyColor(index: slot);

            population.SetSeatProfile(
                profile: live,
                slot: slot
            );
            population.SetBodyColor(
                color: color,
                slot: slot
            );
            _ = rebound.Add(item: slot);
        }

        return rebound;
    }
    private void EndDriveCore(bool completed) {
        var drive = m_drive!;

        m_drive = null;
        m_liveServer.Extensions.CompleteReplay();
        m_transport.InputMasked = false;
        var rebound = RebindOwnedSeats();

        var verdict = ((drive.DivergedAt < 0)
            ? "every driven tick matched the recording"
            : $"first divergence at tick {drive.DivergedAt}"
        );

        // A drive that reached the tape's end stands where the recording stopped, so the live cores are read against
        // the digests the tape pins there; the capture drains every queued machine once.
        if (
            completed &&
            (drive.Target == drive.Source.TickCount) &&
            (drive.Source.RecordedMachineDigests.Count > 0)
        ) {
            var live = WorldReplaySnapshot.MachineDigests(machines: m_liveServer.Machines);

            verdict += ((live.Count == 0)
                ? "; machine cores not compared (the live host cannot capture them)"
                : ((WorldReplaySnapshot.DescribeMachineDivergence(recorded: drive.Source.RecordedMachineDigests, replayed: live) is { } divergence)
                    ? $"; {divergence}"
                    : $"; machine cores matched ({drive.Source.RecordedMachineDigests.Count})"));
        }

        if (m_liveServer.Output.HasNarrationSink) {
            m_liveServer.Output.Narrate(
                channel: "replay.drive",
                text: $"[replay.drive: '{drive.SourceName}' {(completed
                ? "reached"
                : "cancelled at")} tick {drive.Cursor} of {drive.Target} — {verdict}; local seats returned to live input]"
            );
        }

        if (
            !completed ||
            (drive.ForkName is not { } forkName)
        ) {
            SetMode(mode: WorldReplayMode.Idle);
            RefreshCapture();

            return;
        }

        var source = drive.Source;
        var prefix = new List<WorldReplayTickInput>(capacity: drive.Target);

        for (var tick = 0; (tick < drive.Target); tick++) {
            prefix.Add(item: source.Ticks[tick]);
        }

        m_recordName = forkName;
        m_definitionJson = source.DefinitionJson;
        m_startCheckpoint = source.StartCheckpoint;
        m_recordRateHz = source.SimulationRate;
        m_pipelineSourceDirectory = source.PipelineSourceDirectory;
        m_documentDirectory = source.DocumentDirectory;
        m_mountedAddons = [.. source.MountedAddons];
        m_seats = [.. source.Seats];
        m_ticks = prefix;
        m_liveHashes.Clear();
        m_liveAuthoritativeHashes.Clear();
        m_liveComponentHashes.Clear();
        // The child's prefix hashes are what the live session reached while re-driving the parent — identical to
        // the parent's on a matching drive, and the honest live trace on a diverged one. A parent with no
        // per-component trace leaves the child without one.
        m_liveHashes.AddRange(collection: drive.LiveHashes);
        m_liveAuthoritativeHashes.AddRange(collection: drive.LiveAuthoritativeHashes);
        if (source.RecordedComponentHashes.Count == source.TickCount) {
            m_liveComponentHashes.AddRange(collection: drive.LiveComponentHashes);
        }
        m_forkedFrom = new WorldReplayForkProvenance(
            ParentName: drive.SourceName,
            Tick: drive.Target
        );
        // The seats the drive rebound continue as the live owned identity, which is not the identity this recording's boot
        // image pins: the fork's own tape switches them at the head of its first tick, where the live fork switched.
        foreach (var slot in rebound.Order()) {
            if (m_liveServer.Body(index: slot)?.Profile?.Project() is { } continued) {
                m_recordPrefix.Add(item: new WorldReplayEntry.SeatIdentity(
                    Profile: continued,
                    Slot: slot
                ));
            }
        }

        SetMode(mode: WorldReplayMode.Recording);
        RefreshCapture();
        if (m_liveServer.Output.HasNarrationSink) {
            m_liveServer.Output.Narrate(
                channel: "replay.fork",
                text: $"[replay.fork: recording '{forkName}' from tick {drive.Target} — ticks 0..{(drive.Target - 1)} copied from '{drive.SourceName}'; replay.stop persists it, replay.cancel drops it]"
            );
        }
    }
    // Narrates a recorded Load/Reload whose pinned file no longer reads to the recorded bytes, then lets the live
    // rebuild apply whatever the file now holds: a pin that refused from inside the live step would throw out of the
    // running session, and the hash comparison that follows reports the resulting divergence honestly.
    private string? NarrateRebuildContentPin(WorldReplayEntry.Rebuild rebuild) {
        if (
            (rebuild.Origin is WorldRebuildOrigin.File { Path: var path }) &&
            (m_drive is { } drive)
        ) {
            if (!WorldDefinitionFileSource.TryReadContentPin(
                contentHash: out var contentHash,
                documents: m_liveServer.RebuildDocuments,
                path: path,
                reason: out var reason
            )) {
                if (m_liveServer.Output.HasNarrationSink) {
                    m_liveServer.Output.Narrate(
                        channel: "replay.drive",
                        text: $"[replay.drive: tick {drive.Cursor} — the recorded rebuild's pinned file '{path}' cannot be re-read ({reason}); the live rebuild will refuse it]"
                    );
                }
            } else if (!string.Equals(
                a: contentHash,
                b: rebuild.ContentHash,
                comparisonType: StringComparison.Ordinal
            )) {
                if (m_liveServer.Output.HasNarrationSink) {
                    m_liveServer.Output.Narrate(
                        channel: "replay.drive",
                        text: $"[replay.drive: tick {drive.Cursor} — '{path}' now reads {contentHash}, the recording pinned {rebuild.ContentHash}; driving the file as it stands]"
                    );
                }
            }
        }

        return null;
    }
    // The live drive's per-tick close, from NoteTick: sample the live pose and authoritative hashes the step just produced, compare the authoritative one
    // (and the tick's mutation outcomes) against the recording, and advance the cursor — ending the drive at its
    // target.
    private void NoteDriveTick() {
        if (m_drive is not { Injected: true } drive) {
            return;
        }

        var tick = drive.Cursor;
        var liveHash = WorldReplaySnapshot.HashState(population: m_liveServer.Population);
        var liveComponents = WorldStateHashComposition.AuthoritativeComponents(
            server: m_liveServer,
            tick: (m_liveServer.NextInputTick - 1UL)
        );
        var liveAuthoritativeHash = WorldStateHashComposition.HashOf(components: liveComponents);

        drive.LiveHashes.Add(item: liveHash);
        drive.LiveAuthoritativeHashes.Add(item: liveAuthoritativeHash);
        drive.LiveComponentHashes.Add(item: liveComponents);
        drive.Injected = false;

        try {
            WorldReplaySnapshot.VerifyRecordedMutationOutcomes(
                expected: drive.ExpectedMutationOutcomes,
                replayed: drive.ReplayedMutationOutcomes,
                tick: tick
            );
        } catch (InvalidDataException exception) {
            drive.ReplayedMutationOutcomes.Clear();
            if (m_liveServer.Output.HasNarrationSink) {
                m_liveServer.Output.Narrate(
                    channel: "replay.drive",
                    text: $"[replay.drive: {exception.Message}]"
                );
            }

            if (drive.DivergedAt < 0) {
                drive.DivergedAt = tick;
            }
        }

        var recordedHash = drive.Source.RecordedAuthoritativeHashes[tick];

        if (
            (liveAuthoritativeHash != recordedHash) &&
            (drive.DivergedAt < 0)
        ) {
            drive.DivergedAt = tick;
            if (m_liveServer.Output.HasNarrationSink) {
                var components = ((drive.Source.RecordedComponentHashes.Count == drive.Source.TickCount)
                    ? $"; differing components: {string.Join(separator: ", ", values: WorldStateHashComposition.DifferingComponents(left: drive.Source.RecordedComponentHashes[tick], right: liveComponents))}"
                    : string.Empty);

                m_liveServer.Output.Narrate(
                    channel: "replay.drive",
                    text: $"[replay.drive: divergence at tick {tick} of {drive.Target} — live authoritative hash 0x{liveAuthoritativeHash:X16}, recorded 0x{recordedHash:X16}{components}; the drive continues]"
                );
            }
        }

        drive.Cursor = (tick + 1);

        if (drive.Cursor >= drive.Target) {
            EndDrive(completed: true);
        }
    }
    // Live drives and probes share the replay-start checkpoint restore, including staged guest state and any
    // geometry or machine reconfiguration. A boot-image tape first captures a complete shadow with its seats joined.
    private string? ResetLiveWorldToBootImage(WorldReplaySnapshot source, WorldDefinition definition, string? documentPath) {
        // A tape that starts from a checkpoint carries its whole starting authority state; one that starts from the
        // boot image has it rebuilt here, on a shadow with the recorded seats joined.
        var checkpoint = source.StartCheckpoint;

        if (checkpoint is null) {
            var population = new WorldPopulation(definition: definition);
            using var machines = m_machineHostFactory(
                definition.Screens,
                m_engines,
                null
            );
            var shadow = new WorldServer(
                definition: definition,
                drawKeys: WorldPrivateDrawKeys.Recorded,
                population: population,
                profiles: m_profiles,
                envelope: new WorldRenderEnvelope(),
                machines: machines
            );

            source.SeatRecordedSeats(
                definition: definition,
                population: population,
                profiles: m_profiles,
                server: shadow
            );
            using var addons = m_addonHostFactory(definition, shadow);

            shadow.AttachAddons(runtime: addons);
            // A population-only reset leaves the old clock, latches, decisions, and held input alive.
            // Reuse the complete authority checkpoint so a live drive starts from the same state as offline replay.
            if (!shadow.TryCaptureCheckpoint(
                WorldAuthorityHostRowCheckpoint.Empty,
                out checkpoint,
                out var reason
            )) {
                return $"the replay boot image could not be captured: {reason}";
            }
        }
        return m_liveServer.ExecuteAuthorityOperation<string?>(operation: () => {
            if (m_liveServer.Persistence.ReplayTimelineResetRefusal() is { } refusal) { return refusal; }
            m_liveServer.Extensions.EnterReplay();
            try {
                m_liveServer.Persistence.RestoreReplayStart(checkpoint!, bindHomeSeats: false,
                    documentDirectory: (definition.DocumentDirectory ?? ((documentPath is null) ? null : Path.GetDirectoryName(path: documentPath))));
            } catch {
                m_liveServer.Extensions.CompleteReplay();
                throw;
            }
            return null;
        });
    }

    /// <summary>Ends the live drive where it stands: the recorded ticks already stepped stay applied, the local
    /// seats return to live input, and a pending fork is abandoned rather than handed over.</summary>
    /// <returns>The name of the tape that was being driven.</returns>
    /// <exception cref="InvalidOperationException">No drive is in progress.</exception>
    public string CancelDrive() {
        if (
            (m_mode != WorldReplayMode.Replaying) ||
            (m_drive is not { } drive)
        ) {
            throw new InvalidOperationException(message: "No replay drive is in progress.");
        }

        var name = drive.SourceName;

        EndDrive(completed: false);

        return name;
    }
    /// <summary>Runs a step with exactly its recorded private inputs, including when the step throws.</summary>
    public void DriveStep(Action step) {
        using var inputs = InjectDriveTick();
        step();
    }
    /// <summary>Feeds the recorded tick at the drive cursor into the live server ahead of the step that consumes it
    /// — the same doors and order the offline drive uses — while <see cref="Mode"/> is
    /// <see cref="WorldReplayMode.Replaying"/>. Called by <see cref="WorldServerStepShell"/> immediately before
    /// <see cref="WorldServer.Advance"/>; a no-op otherwise, or when the cursor's tick is already in the doors.</summary>
    internal IDisposable? InjectDriveTick() {
        // Every step taken while a drive holds the session replays: its seats' own input is masked at the loopback.
        m_liveServer.ReplaysInput = (m_mode == WorldReplayMode.Replaying);

        if (
            (m_mode != WorldReplayMode.Replaying) ||
            (m_drive is not { } drive) ||
            drive.Injected ||
            (drive.Cursor >= drive.Target)
        ) {
            return null;
        }

        drive.ExpectedMutationOutcomes.Clear();
        drive.Injected = true;
        return WorldReplaySnapshot.ApplyRecordedTick(
            expectedMutationOutcomes: drive.ExpectedMutationOutcomes,
            input: drive.Source.Ticks[drive.Cursor],
            population: m_liveServer.Population,
            rebuildSource: rebuild => (null, NarrateRebuildContentPin(rebuild: rebuild)),
            replayedMutationOutcomes: drive.ReplayedMutationOutcomes,
            server: m_liveServer
        );
    }
    /// <summary>Starts driving a saved tape into the live session: resets the running server to the tape's boot
    /// image (see <see cref="WorldReplayMode.Replaying"/>), masks the local seats' driving input at the loopback,
    /// and arms the per-step injection that feeds one recorded tick ahead of each live step (or a burst per step
    /// when fast-forwarding). Refuses, leaving the session untouched, when the tape is busy, recorded nothing, its
    /// active seat set differs from the live one (join or leave to match — a seat cannot be respawned through the
    /// session door), the tape pins addons and a guest already holds state the rebuild door cannot reset, an
    /// engagement is in flight, a remote connection or transfer obligation depends on the current timeline, the tape
    /// lands travelers from or sends travelers to another authority, or the boot-image rebuild is rejected. A crossing
    /// through a portal pair standing in this world re-applies from the tape, and the host's portal scan mints none
    /// for the replaying row. A stepped machine and a moved screen selector are no obstacle: the start
    /// checkpoint the reset installs restores the machine cores, the screen slots and the sessions over the running
    /// host. The host tick thread owns this operation.</summary>
    /// <param name="name">The saved tape's name.</param>
    /// <param name="toTick">How many recorded ticks to drive (<c>1..TickCount</c>), or <see langword="null"/> for
    /// the whole tape.</param>
    /// <param name="forkName">The recording to hand over to at <paramref name="toTick"/>, or <see langword="null"/>
    /// for a plain drive. A fork fast-forwards.</param>
    /// <param name="documentPath">The live world document's path — the rebuild's path hint, so relative machine
    /// content keeps resolving and the base origin reads honestly — or <see langword="null"/> when there is none.</param>
    /// <param name="refusal">Why the drive did not start; empty on success.</param>
    /// <returns><see langword="true"/> when the drive armed.</returns>
    /// <exception cref="FileNotFoundException">No tape of that name exists.</exception>
    /// <exception cref="InvalidDataException">The tape is unreadable, pins a rate its own definition disagrees with,
    /// or pins an addon set the live world does not mount.</exception>
    /// <exception cref="System.Text.Json.JsonException">The embedded definition cannot be re-read by this build.</exception>
    public bool TryBeginDrive(string name, int? toTick, string? forkName, string? documentPath, out string refusal) {
        if (m_mode != WorldReplayMode.Idle) {
            refusal = ((m_mode == WorldReplayMode.Replaying)
                ? $"a replay drive of '{m_drive?.SourceName}' is already in progress — replay.cancel ends it"
                : $"recording '{m_recordName}' — replay.stop persists it or replay.cancel drops it first"
            );
            return false;
        }

        var source = Read(name: name);

        var definition = WorldDefinitionSerialization.Deserialize(documentDirectory: source.DocumentDirectory, utf8Json: source.DefinitionJson);

        if (source.SimulationRate != ((uint)definition.SimulationRateHz)) {
            throw ReplayRefusal.RateMismatch.Raise(message: $"This .puckreplay recording's header pins {source.SimulationRate} Hz, but its own embedded world definition authors {definition.SimulationRateHz} Hz — this tape is internally inconsistent; re-record it.");
        }

        if (source.TickCount == 0) {
            refusal = $"'{name}' recorded zero ticks — there is nothing to drive";
            return false;
        }

        var target = (toTick ?? source.TickCount);

        if (
            (target < 1) ||
            (target > source.TickCount)
        ) {
            refusal = $"tick {target} is outside '{name}' — it carries {source.TickCount} tick(s), so the target must be 1..{source.TickCount}";
            return false;
        }

        var liveSeats = new List<int>();

        for (var slot = 0; (slot < m_liveServer.Population.LocalSeatCount); slot++) {
            if (m_liveServer.Population.IsActive(index: slot)) {
                liveSeats.Add(item: slot);
            }
        }

        var tapeSeats = new List<int>();

        foreach (var seat in source.Seats) {
            tapeSeats.Add(item: seat.Slot);
        }

        tapeSeats.Sort();

        if (!liveSeats.SequenceEqual(second: tapeSeats)) {
            refusal = $"'{name}' pins seats [{string.Join(
                separator: ", ",
                values: tapeSeats.Select(selector: static slot => (slot + 1))
            )}] but the live session has players [{string.Join(
                separator: ", ",
                values: liveSeats.Select(selector: static slot => (slot + 1))
            )}] joined — player.join/player.leave to match first";
            return false;
        }

        if (source.Ticks.Any(predicate: static tick => tick.Authority.Any(predicate: static entry => (entry is WorldReplayEntry.Arrival)))) {
            refusal = $"'{name}' lands travelers another authority handed over — driving it here would embody them with no source releasing them; replay.verify lands them again offline";
            return false;
        }

        if (source.Ticks.Any(predicate: static tick => tick.Authority.Any(predicate: static entry => (entry is WorldReplayEntry.Departure)))) {
            refusal = $"'{name}' sends travelers to another authority — driving it here would release them with no destination landing them; replay.verify re-drives the crossing set offline";
            return false;
        }

        try {
            m_liveServer.Engagement.AssertCheckpointQuiescent();
        } catch (InvalidOperationException exception) {
            refusal = $"an engagement is in flight ({exception.Message}) — body.disengage first";
            return false;
        }

        if (ResetLiveWorldToBootImage(
            definition: definition,
            documentPath: documentPath,
            source: source
        ) is { } resetRefusal) {
            refusal = resetRefusal;
            return false;
        }

        WorldReplaySnapshot.VerifyMountedAddons(
            fresh: m_liveServer.AddonReceipts,
            recorded: source.MountedAddons
        );

        m_drive = new DriveState {
            FastForward = (forkName is not null),
            ForkName = forkName,
            Source = source,
            SourceName = name,
            Target = target,
        };
        m_transport.InputMasked = true;
        SetMode(mode: WorldReplayMode.Replaying);
        RefreshCapture();
        TimelineRestored?.Invoke();
        refusal = "";

        return true;
    }
}
