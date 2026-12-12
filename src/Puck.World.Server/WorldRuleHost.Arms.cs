using Puck.Commands;
using Puck.Maths;
using Puck.Physics.Motion;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>The effect arms only the world can fire.</summary>
/// <remarks>
/// <para>The body-state and identity-fact writes join the arena scope. Every other world arm leaves the arena,
/// so it is queued and called with
/// <see cref="EffectFiring.Preflight"/> set before the firing's scope commits, where it validates and does nothing
/// outward. The arms of one firing are preflighted as a sequence: what one would do is what the next is judged
/// against.</para>
/// <para>A document-row arm is <see cref="EffectNeeds.Transactional"/>. The firing's rows compose, in order, into one
/// <see cref="WorldMutation.Batch"/> stamped <see cref="Principal.World"/>. Each preflight composes the batch
/// so far against the document the firing proposes, so a row is judged against what the rows before it leave. Once
/// every arm has passed, the whole batch is prepared through the ordinary mutation door: every gate that can refuse
/// it runs while the firing can still rewind. The commit adopts the proposed document and installs the prepared
/// batch, and neither can refuse, so a firing's rows land with its arena writes or not at all.</para>
/// <para>A cue, a body motion, an impulse, a field paint, a pose and a save are delivered after the commit. A
/// delivery that refuses is counted and undoes nothing.</para>
/// </remarks>
public sealed partial class WorldRuleHost {
    /// <inheritdoc/>
    public void BeginRuleEvaluation() => Host.Input.BeginActivationScope();
    /// <inheritdoc/>
    public void EndRuleEvaluation() => Host.Input.EndActivationScope();
    /// <inheritdoc/>
    public int BeginStateTransaction() => Host.BeginStateTransaction();
    /// <inheritdoc/>
    public bool PrepareStateCommit(out EffectRefusal refusal) {
        if (Host.ValidateStateTransaction(principal: Principal.World, reason: out var reason)) { refusal = EffectRefusal.None; return true; }
        refusal = EffectRefusal.Of(code: RuleEffectRefusal.MutationRejected, reason: reason); return false;
    }
    /// <inheritdoc/>
    /// <remarks>A commit may switch input owners (the selection a written register drives), so the input versions are
    /// derived again before the next read of one.</remarks>
    public bool CommitStateTransaction(int mark) {
        var arenaOnly = Host.CommitStateTransaction(mark: mark);

        m_inputsStale = true;
        // A commit that resynchronised gates, input owners or body cells moved host state a fact may answer from.
        m_factsStale |= !arenaOnly;

        return arenaOnly;
    }
    /// <inheritdoc/>
    public void RewindStateTransaction(int mark) => Host.RewindStateTransaction(mark: mark);

    // What one firing's preflights carry from each arm to the next: the document rows it has queued so far, which
    // are the unit its commit installs, and the velocity its impulses would leave each rigid body at. Preflighting
    // clears both.
    private readonly List<WorldMutation> m_documentArms = [];
    private readonly Dictionary<int, FixedVector3> m_preflightRigidVelocity = [];
    private readonly HashSet<int> m_preflightCarryParties = [];
    private readonly Dictionary<WorldInputConsumeEffect, (Puck.Commands.Principal Owner, WorldInputMatch Match)> m_preflightInput = [];

    // The firing's document rows, past every gate and waiting on the commit.
    private WorldDocument.WorldPreparedMutation? m_preparedDocument;

    /// <inheritdoc/>
    public bool Apply(in Mutation mutation, out EffectRefusal refusal) => Host.ArenaHost.Apply(
        mutation: in mutation,
        refusal: out refusal
    );
    /// <inheritdoc/>
    public bool TryTransform(ArenaTransform transform, in ArenaTransformBinding binding, out bool moved, out EffectRefusal refusal) => Host.ArenaHost.TryTransform(
        binding: in binding,
        moved: out moved,
        refusal: out refusal,
        transform: transform
    );
    // Committed, Preflighting and Fire implement IEffectHost members that carry default bodies. Narrowing one compiles
    // clean and rebinds to the interface's own implementation, which flushes no identity fact and refuses every
    // world arm as unbound, so their accessibility is load-bearing.
    /// <inheritdoc/>
    public void Committed(int scope) {
        FlushIdentityFacts();
        FlushIdentityStages();
    }
    /// <inheritdoc/>
    public void Preflighting() {
        // A unit prepared for a firing that then did not commit is released here.
        m_preparedDocument?.Dispose();
        m_preparedDocument = null;
        m_documentArms.Clear();
        m_preflightRigidVelocity.Clear();
        m_preflightCarryParties.Clear();
        m_preflightInput.Clear();
    }
    /// <inheritdoc/>
    public bool PrepareTransactional(in EffectFiring firing, out EffectRefusal refusal) {
        refusal = EffectRefusal.None;

        if (m_documentArms.Count == 0) {
            return true;
        }
        if (!Host.Document.TryPrepareMutation(
            preMetered: false,
            denied: out _,
            engineTick: firing.EngineTick,
            mutation: DocumentUnit(rows: m_documentArms),
            prepared: out var prepared,
            reason: out var reason,
            tick: firing.Tick
        )) {
            return Refuse(
                code: RuleEffectRefusal.MutationRejected,
                reason: reason,
                refusal: out refusal
            );
        }

        m_preparedDocument = prepared;

        return true;
    }
    /// <inheritdoc/>
    public void CommitTransactional(in EffectFiring firing) {
        if (m_preparedDocument is not { } prepared) {
            return;
        }

        m_preparedDocument = null;
        m_documentArms.Clear();

        // Publish the committed state writes before the staged document reconciles their consumers.
        _ = Host.PublishArena(reconcile: false);
        prepared.Install(
            connectionId: SubmissionEnvelope.LocalConnectionId,
            correlationId: 0
        );
        m_factsStale = true;
        m_inputsStale = true;
    }

    // One row travels as itself, so its journal entry is the mutation it always was; several travel as one batch, under
    // the principal every row shares (a body's own edits are its driver's), else the world's.
    private static WorldMutation DocumentUnit(List<WorldMutation> rows) => ((rows.Count == 1)
        ? rows[0]
        : new WorldMutation.Batch(
            Mutations: [.. rows],
            Principal: (rows.TrueForAll(match: row => (row.Principal == rows[0].Principal)) ? rows[0].Principal : Principal.World)
        )
    );
    // The document row a row effect installs.
    private static WorldMutation DocumentRow(WorldDocumentEffect effect) => (effect.Write switch {
        WorldDocumentWrite.UpsertHudPanel => new WorldMutation.UpsertHudPanel(
            Panel: effect.HudPanel!,
            Principal: Principal.World
        ),
        WorldDocumentWrite.RemoveHudPanel => new WorldMutation.RemoveHudPanel(
            Id: effect.Id,
            Principal: Principal.World
        ),
        WorldDocumentWrite.UpsertPlacement => new WorldMutation.UpsertPlacement(
            Placement: effect.Placement!,
            Principal: Principal.World
        ),
        _ => new WorldMutation.RemovePlacement(
            Id: effect.Id,
            Principal: Principal.World
        ),
    });

    /// <inheritdoc/>
    public bool Fire(ICompiledFact effect, in EffectFiring firing, out EffectRefusal refusal) {
        switch (effect) {
            case WorldInputConsumeEffect consume:
                if (!TryInputOwner(consume.Owner, out var inputPrincipal, out var input)) { return Refuse(code: RuleEffectRefusal.MutationRejected, reason: "input owner is not admitted", refusal: out refusal); }
                if (firing.Preflight) {
                    if (!input!.TryMatch(consume.Pattern, Host.Input.Interval, out var match)) { return Refuse(code: RuleEffectRefusal.MutationRejected, reason: "input pattern has no unconsumed match", refusal: out refusal); }
                    foreach (var (preparedEffect, preparedMatch) in m_preflightInput) {
                        if ((preparedMatch.Owner == inputPrincipal) && input.SharesConsumption(first: preparedEffect.Pattern, second: consume.Pattern) &&
                            (match.First <= preparedMatch.Match.Last) && (preparedMatch.Match.First <= match.Last)) {
                            return Refuse(code: RuleEffectRefusal.MutationRejected, reason: "input range is already claimed by this firing", refusal: out refusal);
                        }
                    }
                    m_preflightInput[consume] = (inputPrincipal, match);
                } else if (m_preflightInput.TryGetValue(key: consume, value: out var prepared)) {
                    if (inputPrincipal != prepared.Owner) { return Refuse(code: RuleEffectRefusal.MutationRejected, reason: "input owner changed during the firing", refusal: out refusal); }
                    _ = input!.Consume(consume.Pattern, prepared.Match);
                    m_inputsStale = true;
                }
                refusal = EffectRefusal.None;
                return true;
            case WorldCueEffect cue:
                return FireGameplayCue(
                    effect: cue,
                    firing: in firing,
                    refusal: out refusal
                );
            case WorldBodyMotionEffect body: {
                var ok = FireBodyMotion(
                    effect: body,
                    preflight: firing.Preflight,
                    refusal: out refusal,
                    values: firing.Values
                );
                if (ok && !firing.Preflight) { m_factsStale = true; m_inputsStale = true; }
                return ok;
            }
            case WorldRigidImpulseEffect impulse: {
                var ok = FireRigidImpulse(
                    effect: impulse,
                    preflight: firing.Preflight,
                    refusal: out refusal,
                    values: firing.Values
                );
                if (ok && !firing.Preflight) { m_factsStale = true; m_inputsStale = true; }
                return ok;
            }
            case WorldCarryEffect carry: {
                var ok = FireCarry(effect: carry, firing: in firing, refusal: out refusal);
                if (ok && !firing.Preflight) { m_factsStale = true; m_inputsStale = true; }
                return ok;
            }
            case WorldReleaseEffect release: {
                var ok = FireRelease(effect: release, firing: in firing, refusal: out refusal);
                if (ok && !firing.Preflight) { m_factsStale = true; m_inputsStale = true; }
                return ok;
            }
            case WorldPaintFieldEffect paint: {
                var ok = FireFieldPaint(
                    effect: paint,
                    preflight: firing.Preflight,
                    refusal: out refusal
                );
                if (ok && !firing.Preflight) { m_factsStale = true; }
                return ok;
            }
            case WorldPoseCellEffect cellPose: {
                var ok = FirePoseCell(effect: cellPose, preflight: firing.Preflight, refusal: out refusal, values: firing.Values);
                if (ok && !firing.Preflight) { m_factsStale = true; m_inputsStale = true; }
                return ok;
            }
            case WorldPoseEffect pose: {
                var ok = FirePose(
                    effect: pose,
                    preflight: firing.Preflight,
                    refusal: out refusal,
                    values: firing.Values
                );
                if (ok && !firing.Preflight) { m_factsStale = true; m_inputsStale = true; }
                return ok;
            }
            case WorldProducerHoldEffect hold: {
                var bodyIndex = BodyIndexOf(source: firing.Values[WorldProducerHoldEffect.BodySource]);

                if (Host.Body(index: bodyIndex) is null) {
                    return Refuse(code: WorldRuleEffectRefusal.BodyInactive, reason: $"body:{bodyIndex} is inactive", refusal: out refusal);
                }
                refusal = EffectRefusal.None;
                if (!firing.Preflight) {
                    _ = Host.Population.SetProducerStandDown(index: bodyIndex, reason: BodyProducerStandDown.Held, standDown: hold.Hold);
                    m_factsStale = true;
                }
                return true;
            }
            case WorldIdentityFactEffect fact:
                return FireIdentityFact(
                    effect: fact,
                    refusal: out refusal,
                    values: firing.Values
                );
            case WorldIdentityRecordEffect record:
                return FireIdentityRecord(
                    effect: record,
                    firing: in firing,
                    refusal: out refusal
                );
            case WorldBodyStateEffect bodyState:
                return FireBodyState(
                    effect: bodyState,
                    refusal: out refusal,
                    values: firing.Values
                );
            case WorldAimEditEffect aimEdit:
                return FireAimEdit(effect: aimEdit, firing: in firing, refusal: out refusal);
            case WorldStateEditEffect stateEdit:
                return FireStateEdit(effect: stateEdit, firing: in firing, refusal: out refusal);
            case WorldDocumentEffect document:
                return FireDocument(
                    effect: document,
                    firing: in firing,
                    refusal: out refusal
                );
            default:
                refusal = IEffectHost.Unbound(effect: effect);

                return false;
        }
    }

    private static bool Refuse<TRefusal>(TRefusal code, string reason, out EffectRefusal refusal) where TRefusal : unmanaged, Enum {
        refusal = EffectRefusal.Of(
            code: code,
            reason: reason
        );

        return false;
    }
    // A body key is a declared source the evaluator read: its index, or -1 for a key that names no body. A key whose
    // computation faulted refused the firing before the arm ran.
    private static int BodyIndexOf(Outcome source) => ((source.TryFinite(raw: out var index) && (index >= 0L) && (index <= int.MaxValue))
        ? ((int)index)
        : -1);
    // A cue names a body only when its key resolves to a live one.
    private bool FireGameplayCue(WorldCueEffect effect, in EffectFiring firing, out EffectRefusal refusal) {
        int? body = null;

        refusal = EffectRefusal.None;
        if (effect.Body is not null) {
            var index = BodyIndexOf(source: firing.Values[WorldCueEffect.BodySource]);

            if (Host.Body(index: index) is not null) {
                body = index;
            }
        }
        if (firing.Preflight) {
            return true;
        }

        var tick = firing.Tick;

        long? argument = null;
        if (effect.Argument is not null && firing.Values[effect.Body is null ? 0 : 1].TryFinite(out var value)) {
            argument = value;
        }
        if (effect.Body is not null && body is null) { return true; }

        var cue = new WorldGameplayCue(
            Argument: argument,
            Body: body,
            Generation: body is { } target ? Host.Population.Generation(index: target) : 0,
            Name: effect.Cue,
            Payload: effect.Payload,
            Tick: tick
        );

        if (ReferenceEquals(Arena, m_cueArena) && ReferenceEquals(m_tickCueReads, m_cueReads) &&
            m_tickCueReads.TryGetValue(firing.RuleName, out var reads)) {
            Host.Tick.RecordCue(cue, reads, Arena);
        }
        if (Host.Output.HasNarrationSink) {
            Host.Output.Narrate(
                channel: "world.cue",
                text: $"[world.cue: {cue.Name} tick={tick}{((body is { } index)
                ? $" body:{index}"
                : string.Empty)}]"
            );
        }

        return true;
    }
    private bool FireBodyMotion(WorldBodyMotionEffect effect, bool preflight, in EffectValues values, out EffectRefusal refusal) {
        var bodyIndex = BodyIndexOf(source: values[WorldBodyMotionEffect.BodySource]);

        if (Host.Body(index: bodyIndex) is not { } body) {
            return Refuse(
                code: WorldRuleEffectRefusal.BodyInactive,
                reason: $"body '{bodyIndex}' is inactive",
                refusal: out refusal
            );
        }

        refusal = EffectRefusal.None;

        var operation = effect.Action;

        if (operation.Operation == BodyMotionOp.Designate) {
            if (!Host.Population.TryResolveTargetRegister(
                index: out var registerIndex,
                name: operation.Register!
            )) {
                return Refuse(
                    code: WorldRuleEffectRefusal.BodyTargetInvalid,
                    reason: $"target register '{operation.Register}' is unavailable",
                    refusal: out refusal
                );
            }
            if (operation.Designation == WorldBodyDesignationKind.Clear) {
                if (!preflight) {
                    Host.Population.SetDesignation(
                        bodyIndex: bodyIndex,
                        registerIndex: registerIndex,
                        target: WorldTargetDesignation.None
                    );
                }

                return true;
            }

            WorldDesignation designation;

            if (operation.Designation == WorldBodyDesignationKind.Point) {
                if (!TryDesignatedPoint(
                    point: out var point,
                    reason: out var pointReason,
                    target: operation.Point!,
                    values: in values
                )) {
                    return Refuse(
                        code: WorldRuleEffectRefusal.BodyTargetInvalid,
                        reason: pointReason,
                        refusal: out refusal
                    );
                }

                designation = new WorldDesignation(
                    EntityIndex: bodyIndex,
                    Point: point,
                    Register: operation.Register!,
                    Subject: default
                );
            } else {
                var targetIndex = BodyIndexOf(source: values[WorldBodyMotionEffect.TargetSource]);

                if (
                    (targetIndex == bodyIndex) ||
                    (Host.Body(index: targetIndex) is null)
                ) {
                    return Refuse(
                        code: WorldRuleEffectRefusal.BodyTargetInvalid,
                        reason: ((targetIndex == bodyIndex)
                            ? $"body:{bodyIndex} cannot designate itself"
                            : $"target body:{targetIndex} is inactive"),
                        refusal: out refusal
                    );
                }

                designation = new WorldDesignation(
                    EntityIndex: bodyIndex,
                    Register: operation.Register!,
                    Subject: GrantSubject.Body(index: targetIndex)
                );
            }
            if (preflight) {
                return true;
            }

            _ = Host.Document.ApplyDesignationCore(
                connectionId: SubmissionEnvelope.LocalConnectionId,
                correlationId: 0,
                designation: designation,
                knownSubject: true,
                principal: Principal.World
            );

            return true;
        }
        var instruction = new CompiledBodyInstruction(
            Arc: operation.Arc,
            Curve: operation.Curve,
            Direction: operation.Direction,
            Exclusive: operation.Exclusive,
            UseMoveDirection: operation.UseMoveDirection,
            DurationTicks: operation.DurationTicks,
            Operation: operation.Operation,
            StateSlot: -1,
            Value: operation.Value
        );
        if (operation.Headed) {
            // A headed push is turned by the heading body's attitude as it fires, and rides in world axes.
            var headingIndex = BodyIndexOf(source: values[WorldBodyMotionEffect.TargetSource]);

            if (Host.Body(index: headingIndex) is not { } heading) {
                return Refuse(
                    code: WorldRuleEffectRefusal.BodyTargetInvalid,
                    reason: $"planarImpulse headingKey body:{headingIndex} is inactive",
                    refusal: out refusal
                );
            }

            instruction = instruction with { Direction = heading.FixedOrientation.Rotate(vector: operation.Direction), WorldFrame = true };
        }
        if ((operation.Operation == BodyMotionOp.TimedMove) && (operation.Point is { } destination)) {
            // A move toward a placement travels from where the body stands now to the point the placement stands at
            // now, in world axes.
            if (!TryDesignatedPoint(point: out var end, reason: out var endReason, target: destination, values: in values)) {
                return Refuse(
                    code: WorldRuleEffectRefusal.BodyTargetInvalid,
                    reason: endReason,
                    refusal: out refusal
                );
            }
            if (!FixedVector3.TrySubtract(end, body.FixedPosition, out var travel)) {
                return Refuse(
                    code: RuleEffectRefusal.Arithmetic,
                    reason: $"timedMove displacement is unrepresentable for body:{bodyIndex}",
                    refusal: out refusal
                );
            }

            instruction = instruction with { Direction = travel, WorldFrame = true };
        }
        if (operation.Operation == BodyMotionOp.TimedMove) {
            if (!body.CanStartTimedMove) {
                return Refuse(
                    code: WorldRuleEffectRefusal.BodyTargetInvalid,
                    reason: $"timedMove requires body:{bodyIndex} to use a yaw-frame program with CommitPose",
                    refusal: out refusal
                );
            }
            if (!(preflight
                ? body.CanPrepareTimedMove(in instruction)
                : body.ApplyTargetedEffect(sourceIndex: -1, instruction: instruction))) {
                return Refuse(
                    code: RuleEffectRefusal.Arithmetic,
                    reason: $"timedMove displacement is unrepresentable for body:{bodyIndex}",
                    refusal: out refusal
                );
            }
            return true;
        }
        if (preflight) { return true; }

        // A world-authored kinematic effect has no affecting body: passing the recipient would mint a false
        // Affected fact on its next action pass.
        _ = body.ApplyTargetedEffect(
            instruction: instruction,
            sourceIndex: -1
        );

        return true;
    }
    // The point a rule designates: the named placement's document position as it stands now (the origin when none is
    // named) plus the literal offset or the three axes the evaluator read, all in Q48.16 so the register holds exactly what
    // body.designate's at:x,y,z would.
    private bool TryDesignatedPoint(WorldPointTarget target, in EffectValues values, out FixedVector3 point, out string reason) {
        var origin = default(FixedVector3);

        point = default;
        reason = string.Empty;
        if (target.Placement is { } placementId) {
            if (WorldDefinitionRows.FindPlacement(
                id: placementId,
                placements: Host.Definition.Placements
            ) is not { } placement) {
                reason = $"placement '{placementId}' is not declared";

                return false;
            }

            origin = WorldDefinitionRows.ResolvedFrame(
                definition: Host.Definition,
                placement: placement
            ).FixedPosition;
        }

        var offset = target.Offset;

        if (target.IsComputed) {
            if (
                !values[WorldBodyMotionEffect.PointSource].TryFinite(raw: out var x) ||
                !values[(WorldBodyMotionEffect.PointSource + 1)].TryFinite(raw: out var y) ||
                !values[(WorldBodyMotionEffect.PointSource + 2)].TryFinite(raw: out var z)
            ) {
                reason = "a point axis names no number";

                return false;
            }

            offset = new FixedVector3(
                X: FixedQ4816.FromRawBits(value: x),
                Y: FixedQ4816.FromRawBits(value: y),
                Z: FixedQ4816.FromRawBits(value: z)
            );
        }

        try {
            point = new FixedVector3(
                X: checked((origin.X + offset.X)),
                Y: checked((origin.Y + offset.Y)),
                Z: checked((origin.Z + offset.Z))
            );
        } catch (OverflowException) {
            reason = "the point is outside the Q48.16 range";

            return false;
        }

        return true;
    }
    private bool FireRigidImpulse(WorldRigidImpulseEffect effect, bool preflight, in EffectValues values, out EffectRefusal refusal) {
        var targetIndex = ResolveWorldBodyRef(bodyRef: effect.Target);

        if (Host.Body(index: targetIndex) is not { } target) {
            return Refuse(
                code: WorldRuleEffectRefusal.BodyInactive,
                reason: $"applyRigidImpulse key resolves to no active body (index {targetIndex})",
                refusal: out refusal
            );
        }
        if (!target.IsRigid) {
            return Refuse(
                code: WorldRuleEffectRefusal.RigidBodyRequired,
                reason: $"body:{targetIndex} carries no rigid kit facet — see world.rigid",
                refusal: out refusal
            );
        }

        var headingIndex = ResolveWorldBodyRef(bodyRef: effect.Heading);

        if (Host.Body(index: headingIndex) is not { } heading) {
            return Refuse(
                code: WorldRuleEffectRefusal.BodyInactive,
                reason: $"applyRigidImpulse headingKey resolves to no active body (index {headingIndex})",
                refusal: out refusal
            );
        }

        if (!values[WorldRigidImpulseEffect.MagnitudeSource].TryFinite(raw: out var magnitudeRaw)) {
            return Refuse(
                code: WorldRuleEffectRefusal.RigidImpulseOutOfRange,
                reason: "applyRigidImpulse magnitude cell is absent",
                refusal: out refusal
            );
        }

        refusal = EffectRefusal.None;

        var magnitude = FixedQ4816.FromRawBits(value: magnitudeRaw);
        var impulse = (heading.FixedOrientation.Rotate(vector: RigidImpulseLocalForward) * magnitude);
        var accepted = true;

        // A preflighted impulse lands on the velocity the firing's earlier impulses would leave the body at, so two
        // that each fit and together pass the ceiling are refused before the commit, where the firing still rewinds.
        if (preflight) {
            accepted = target.TryProjectRigidImpulse(
                impulse: impulse,
                projected: out var projected,
                velocity: (m_preflightRigidVelocity.TryGetValue(
                    key: targetIndex,
                    value: out var pending
                )
                    ? pending
                    : target.RigidVelocity),
                velocityCeiling: Host.Population.RigidVelocityCeiling
            );

            if (accepted) {
                m_preflightRigidVelocity[targetIndex] = projected;

                return true;
            }
        } else {
            // A rigid body sent past its flight speed flies with the body whose facing sent it as its thrower.
            accepted = target.TryApplyRigidImpulse(
                impulse: impulse,
                thrower: Host.Population.StrikeOwnerOf(index: headingIndex),
                velocityCeiling: Host.Population.RigidVelocityCeiling
            );
        }
        if (!accepted) {
            return Refuse(
                code: WorldRuleEffectRefusal.RigidImpulseOutOfRange,
                reason: $"body:{targetIndex} impulse is not representable or would exceed the world's declared speed ceiling ({((double)Host.Population.RigidVelocityCeiling):0.###})",
                refusal: out refusal
            );
        }

        return true;
    }
    // A carry begins only past its preflight: both bodies are judged by the population's own check, and a body a
    // carry or release earlier in the firing already names is refused, so the commit, which re-runs the check on the
    // state the preflights judged, lands every one of them.
    private bool FireCarry(WorldCarryEffect effect, in EffectFiring firing, out EffectRefusal refusal) {
        var carrier = BodyIndexOf(source: firing.Values[WorldCarryEffect.CarrierSource]);
        var target = BodyIndexOf(source: firing.Values[WorldCarryEffect.TargetSource]);

        if (firing.Preflight) {
            if (m_preflightCarryParties.Contains(item: carrier) || m_preflightCarryParties.Contains(item: target)) {
                return Refuse(code: WorldRuleEffectRefusal.CarryRefused, reason: $"body:{carrier} or body:{target} is already a party to a carry this firing", refusal: out refusal);
            }
            if (!Host.Population.CanBeginCarry(carrierIndex: carrier, reason: out var denial, targetIndex: target)) {
                return Refuse(code: WorldRuleEffectRefusal.CarryRefused, reason: denial, refusal: out refusal);
            }
            m_preflightCarryParties.Add(item: carrier);
            m_preflightCarryParties.Add(item: target);
            refusal = EffectRefusal.None;
            return true;
        }
        if (!Host.Population.TryBeginCarry(carrierIndex: carrier, reason: out var refused, targetIndex: target)) {
            return Refuse(code: WorldRuleEffectRefusal.CarryRefused, reason: refused, refusal: out refusal);
        }
        refusal = EffectRefusal.None;
        return true;
    }
    // A release and its launch are one operation: preflighted whole by the population's own check, then committed.
    private bool FireRelease(WorldReleaseEffect effect, in EffectFiring firing, out EffectRefusal refusal) {
        var carrier = BodyIndexOf(source: firing.Values[WorldReleaseEffect.BodySource]);

        if (firing.Preflight) {
            if (m_preflightCarryParties.Contains(item: carrier)) {
                return Refuse(code: WorldRuleEffectRefusal.CarryRefused, reason: $"body:{carrier} is already a party to a carry this firing", refusal: out refusal);
            }
            if (!Host.Population.CanEndCarry(carrierIndex: carrier, launch: effect.Launch, reason: out var denial)) {
                return Refuse(code: WorldRuleEffectRefusal.CarryRefused, reason: denial, refusal: out refusal);
            }
            m_preflightCarryParties.Add(item: carrier);
            refusal = EffectRefusal.None;
            return true;
        }
        if (!Host.Population.TryEndCarry(carrierIndex: carrier, launch: effect.Launch, launchTicks: effect.LaunchTicks, reason: out var refused)) {
            return Refuse(code: WorldRuleEffectRefusal.CarryRefused, reason: refused, refusal: out refusal);
        }
        refusal = EffectRefusal.None;
        return true;
    }
    private bool FireFieldPaint(WorldPaintFieldEffect effect, bool preflight, out EffectRefusal refusal) {
        var paint = effect.Paint;

        if (!Host.Population.TryFieldForRow(paint.Field, out var region, out _)) {
            return Refuse(
                code: WorldRuleEffectRefusal.FieldUnavailable,
                reason: "no live field lattice is installed",
                refusal: out refusal
            );
        }
        var lattice = region!.Lattice;

        if (!lattice.TryFieldIndex(
            field: out _,
            name: paint.Field
        )) {
            return Refuse(
                code: WorldRuleEffectRefusal.FieldUnavailable,
                reason: $"live field '{paint.Field}' is unavailable",
                refusal: out refusal
            );
        }

        refusal = EffectRefusal.None;

        if (preflight) {
            return true;
        }

        _ = lattice.PaintSphere(
            centerX: paint.X,
            centerY: paint.Y,
            centerZ: paint.Z,
            fieldName: paint.Field,
            operation: (paint.Operation switch {
                WorldFieldWriteOp.Set => Puck.Physics.Fields.FieldWriteOp.Set,
                WorldFieldWriteOp.Add => Puck.Physics.Fields.FieldWriteOp.Add,
                _ => throw new ArgumentOutOfRangeException(
                actualValue: paint.Operation,
                message: null,
                paramName: nameof(effect)
            ),
            }),
            radius: paint.Radius,
            value: paint.Value
        );

        return true;
    }
    // Body state, not document state: the same WorldBody.Pose door body.pose uses, as the world's own act — no
    // drive-gate or grant check, since a gated body is one a rule still needs to move.
    private bool FirePoseCell(WorldPoseCellEffect effect, bool preflight, in EffectValues values, out EffectRefusal refusal) {
        var index = ResolveWorldBodyRef(bodyRef: effect.Body);
        var name = effect.TopologyFor(member: RuleReads.BoundOwnIndex(reader: this));
        var topology = name is null ? null : WorldTopologyCompilation.Find(Host.Definition, name);

        if (Host.Body(index: index) is not { } body) {
            return Refuse(code: WorldRuleEffectRefusal.BodyInactive, reason: $"body:{index} is inactive", refusal: out refusal);
        }
        if (topology is null) {
            return Refuse(code: WorldRuleEffectRefusal.BodyTargetInvalid, reason: "poseCell target is outside its topology", refusal: out refusal);
        }
        var evaluatedCell = values[WorldPoseCellEffect.CellSource];

        if (!evaluatedCell.TryFinite(raw: out var cell)) {
            return Refuse(code: RuleEffectRefusal.Arithmetic, reason: $"the poseCell cell did not evaluate: {RuleEvaluation.DescribeOutcome(outcome: evaluatedCell)}", refusal: out refusal);
        }
        if ((cell < 0) || (cell >= topology.CellCount)) {
            return Refuse(code: WorldRuleEffectRefusal.BodyTargetInvalid, reason: "poseCell target is outside its topology", refusal: out refusal);
        }
        refusal = EffectRefusal.None;
        if (!preflight) {
            var centre = topology.CellCentre(cell: ((int)cell));
            var offset = effect.Offset;
            var frameYaw = FixedQ4816.Zero;
            if (effect.Frame is null && WorldTopologyCompilation.FindAnchor(Host.Definition, name!) is { } anchor) {
                var board = WorldDefinitionRows.ResolvedFrame(Host.Definition, anchor);
                frameYaw = board.FixedYawRadians;
                if (offset != FixedVector3.Zero) {
                    offset = board.FixedRotation.Rotate(offset * board.FixedScale);
                }
            }
            var position = centre + offset;

            var frameId = (effect.FrameEach
                ? (Host.Arena.Keys.TryGetName(key: BoundEachKey, name: out var eachName) ? eachName.Value : null)
                : effect.Frame);

            if ((frameId is not null) && (WorldDefinitionRows.FindPlacement(placements: Host.Definition.Placements, id: frameId) is { } framePlacement)) {
                var frame = WorldDefinitionRows.ResolvedFrame(definition: Host.Definition, placement: framePlacement);

                position = (frame.FixedPosition + frame.FixedRotation.Rotate(vector: (position * frame.FixedScale)));
                frameYaw = frame.FixedYawRadians;
            }

            if (effect.Glide) {
                body.Glide(position: position);
            } else {
                var yaw = ((effect.Yaw is { } posedYaw) ? (frameYaw + posedYaw) : body.FixedYaw);

                _ = Host.Population.PoseArrival(index: index, keepVelocity: effect.KeepVelocity, pitchRadians: effect.Pitch, position: position, rollRadians: effect.Roll, yawRadians: yaw);
            }
        }
        return true;
    }
    private bool FirePose(WorldPoseEffect effect, bool preflight, in EffectValues values, out EffectRefusal refusal) {
        var bodyIndex = ((effect.KeyFrom is null)
            ? effect.Index
            : BodyIndexOf(source: values[WorldPoseEffect.BodySource]));

        if (Host.Body(index: bodyIndex) is not { } body) {
            return Refuse(
                code: WorldRuleEffectRefusal.BodyInactive,
                reason: $"body:{bodyIndex} is inactive",
                refusal: out refusal
            );
        }

        refusal = EffectRefusal.None;

        CompiledWorldPose pose;

        if (effect.Pose is { } literal) {
            pose = literal;
        } else if (WorldDefinitionRows.FindSpawnPoint(
            id: effect.SpawnPoint,
            spawnPoints: Host.Definition.SpawnPoints
        ) is { } point) {
            var spawn = FixedSpawnPoint.Compile(point: in point);

            pose = new CompiledWorldPose(
                PitchRadians: FixedQ4816.Zero,
                Position: spawn.Position,
                RollRadians: FixedQ4816.Zero,
                YawRadians: spawn.YawRadians
            );
        } else {
            if (Host.Output.HasNarrationSink) {
                Host.Output.Narrate(
                    channel: "world.rule",
                    text: $"[world.rule: pose skipped — spawnPoint '{effect.SpawnPoint}' is no longer declared]"
                );
            }

            return true;
        }
        if (preflight) {
            return true;
        }

        _ = Host.Population.PoseArrival(index: bodyIndex, keepVelocity: effect.KeepVelocity, pitchRadians: pose.PitchRadians, position: pose.Position,
            rollRadians: pose.RollRadians, yawRadians: pose.YawRadians);
        if (Host.Output.HasNarrationSink) {
            Host.Output.Narrate(
                channel: "world.rule",
                text: $"[world.rule: pose body:{bodyIndex} -> ({pose.Position.X}, {pose.Position.Y}, {pose.Position.Z})]"
            );
        }

        return true;
    }
    // The register lives in the arena's participant lane, so the write is rewound by the firing's own scope like any
    // arena write; the body settles it through the register's envelope exactly as a kit action's setState.
    private bool FireBodyState(WorldBodyStateEffect effect, in EffectValues values, out EffectRefusal refusal) {
        var bodyIndex = BodyIndexOf(source: values[WorldBodyStateEffect.BodySource]);

        if (Host.Body(index: bodyIndex) is not { } body) {
            return Refuse(
                code: WorldRuleEffectRefusal.BodyInactive,
                reason: $"body:{bodyIndex} is inactive",
                refusal: out refusal
            );
        }

        if (!TryArmValue(position: WorldBodyStateEffect.ValueSource, source: effect.Source, value: out var value, values: in values)) {
            return Refuse(
                code: WorldRuleEffectRefusal.BodyStateFaulted,
                reason: "the value names no number",
                refusal: out refusal
            );
        }

        body.ApplyRuleState(
            requested: value,
            rule: effect.Describe,
            slot: effect.Slot
        );
        refusal = EffectRefusal.None;

        return true;
    }
    // The value an arm writes to an addressed body: a literal's raw value, or what its declared value source read at
    // `position` (WorldFactEffect.BodyValueSources), false when that read left no number.
    private static bool TryArmValue(in CompiledValueSource source, in EffectValues values, int position, out long value) {
        if (source.IsLiteral) {
            value = source.RawValue;

            return true;
        }

        return values[position].TryFinite(raw: out value);
    }
    // The lane cell is an arena row, so this arm is rewound by the firing's own scope; only the persisted identity
    // document write waits for the commit.
    private bool FireIdentityFact(WorldIdentityFactEffect effect, in EffectValues values, out EffectRefusal refusal) {
        var bodyIndex = BodyIndexOf(source: values[WorldIdentityFactEffect.BodySource]);

        if (Host.Body(index: bodyIndex) is not { } body) {
            return Refuse(
                code: WorldRuleEffectRefusal.BodyInactive,
                reason: $"body:{bodyIndex} is inactive",
                refusal: out refusal
            );
        }
        // An owned identity persists the fact through its catalog; a visitor keeps it on the travelling row its next
        // crossing carries on.
        if (body.Profile is not { } identity) {
            return Refuse(
                code: WorldRuleEffectRefusal.IdentityUnbound,
                reason: $"body:{bodyIndex} drives under no identity — a fact is refused, never minted for an anonymous seat",
                refusal: out refusal
            );
        }

        var laneOrdinal = effect.LaneOrdinal;

        if (((uint)laneOrdinal) >= ((uint)Host.Arena.Layout.RowCount)) {
            return Refuse(
                code: WorldRuleEffectRefusal.IdentityFactUnwritable,
                reason: $"the installed document declares no '{WorldIdentityFactLane.RowName}' lane row",
                refusal: out refusal
            );
        }

        if (!TryArmValue(position: WorldIdentityFactEffect.ValueSource, source: effect.Source, value: out var value, values: in values)) {
            return Refuse(
                code: WorldRuleEffectRefusal.IdentityFactUnwritable,
                reason: "the value names no number",
                refusal: out refusal
            );
        }

        var key = IdentityLaneKey(
            bodyIndex: bodyIndex,
            fact: effect.Fact.Value
        );

        if (!TryWriteIdentityLane(
            key: key,
            reason: out var reason,
            rowOrdinal: laneOrdinal,
            value: value
        )) {
            return Refuse(
                code: WorldRuleEffectRefusal.IdentityFactUnwritable,
                reason: reason,
                refusal: out refusal
            );
        }

        m_pendingIdentityFacts.Add(item: new PendingIdentityFact(
            Identity: identity,
            Key: effect.Fact,
            LaneKey: key,
            LaneOrdinal: laneOrdinal,
            Value: value
        ));
        refusal = EffectRefusal.None;

        return true;
    }
    // A pending fact is persisted only while the arena still holds the value the firing wrote: a firing the
    // evaluator rewound restored the lane cell, so its entry is dropped rather than written outward.
    private void FlushIdentityFacts() {
        if (m_pendingIdentityFacts.Count == 0) {
            return;
        }

        foreach (var pending in m_pendingIdentityFacts) {
            if (LaneHolds(
                key: pending.LaneKey,
                rowOrdinal: pending.LaneOrdinal,
                value: pending.Value
            )) {
                PersistIdentityFact(
                    identity: pending.Identity,
                    key: pending.Key,
                    value: pending.Value
                );
            }
        }

        m_pendingIdentityFacts.Clear();
        m_identityCommits++;
    }
    private bool FireDocument(WorldDocumentEffect effect, in EffectFiring firing, out EffectRefusal refusal) {
        refusal = EffectRefusal.None;

        if (effect.Write == WorldDocumentWrite.Save) {
            if (firing.Preflight) {
                return true;
            }
            if (Host.SaveEffectTap is { } save) {
                save(Host.CaptureSave(tick: firing.Tick));

                return true;
            }

            return Refuse(
                code: WorldRuleEffectRefusal.SaveUnavailable,
                reason: "no save-effect host is attached",
                refusal: out refusal
            );
        }

        // A removePlacement targeting a placement whose inhabit facet is bound to a POSSESSED body would destroy an
        // explicit possession grant's binding out from under it: refused, never orphaned to escrow.
        if (
            (effect.Write == WorldDocumentWrite.RemovePlacement) &&
            Host.TryFindPossessedInhabitant(
            bodyIndex: out var possessedBody,
            holder: out var possessor,
            placementId: effect.Id
        )
        ) {
            return Refuse(
                code: WorldRuleEffectRefusal.CarrierPossessed,
                reason: $"placement '{effect.Id}' carries inhabitant body:{possessedBody}, possessed by {possessor.Describe()}",
                refusal: out refusal
            );
        }

        var mutation = DocumentRow(effect: effect);

        // A document row is never fired on its own: the evaluator preflights it, the firing's rows are prepared as one
        // unit (PrepareTransactional), and the commit installs that unit (CommitTransactional).
        if (!firing.Preflight) {
            return Refuse(
                code: RuleEffectRefusal.MutationRejected,
                reason: "a document row is installed with its firing's commit, never delivered after it",
                refusal: out refusal
            );
        }

        // The transaction composes the complete sequence once while the firing can still rewind.
        m_documentArms.Add(item: mutation);
        return true;
    }
}
