using System.Globalization;
using Puck.Maths;
using Puck.Physics.Motion;
using CompiledCellRef = Puck.State.Rules.CompiledCellRef;
using CompiledProgram = Puck.State.Rules.CompiledProgram;
using CompiledRule = Puck.State.Rules.CompiledRule;
using CompiledRuleGroup = Puck.State.Rules.CompiledRuleGroup;
using CompiledValueSource = Puck.State.Rules.CompiledValueSource;
using IRuleEffect = Puck.State.Rules.IRuleEffect;
using OperandSite = Puck.State.Rules.OperandSite;
using RuleCompileContext = Puck.State.Rules.RuleCompileContext;
using RuleCompiler = Puck.State.Rules.RuleCompiler;
using RuleDataflow = Puck.State.Rules.RuleDataflow;
using RuleExtension = Puck.State.Rules.RuleExtension;
using RuleExtensionNeeds = Puck.State.Rules.RuleExtensionNeeds;

namespace Puck.World;

/// <summary>Compiles the world's rules against the arena-addressed rule compiler: the library's compile pieces
/// composed with the world's registered vocabulary (<see cref="WorldFactsVocabulary"/>).</summary>
public static partial class WorldFactsCompiler {
    /// <summary>Compiles every rule the document declares, in document order.</summary>
    /// <param name="definition">The world.</param>
    /// <returns>The compiled rules.</returns>
    public static CompiledRule[] CompileAll(WorldDefinition definition) => CompileAll(
        context: null,
        definition: definition
    );
    /// <summary>Compiles every rule the document declares, then every rule group over them.</summary>
    /// <param name="definition">The world.</param>
    /// <param name="context">A context already built for <paramref name="definition"/>, or <see langword="null"/>
    /// to build one.</param>
    /// <returns>The compiled rules in document order, and the compiled groups in document order.</returns>
    /// <exception cref="RuleException">A rule or a group is malformed.</exception>
    public static (CompiledRule[] Rules, CompiledRuleGroup[] Groups) CompileDocument(WorldDefinition definition, WorldFactsCompileContext? context = null) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        context ??= Context(definition: definition);

        var rules = CompileAll(
            context: context,
            definition: definition
        );

        return (rules, RuleCompiler.CompileGroups(
            context: context,
            groups: definition.RuleGroups,
            rules: rules
        ));
    }

    internal static CompiledRule[] CompileAll(WorldDefinition definition, WorldFactsCompileContext? context) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        var rules = (definition.Rules ?? []);

        if (rules.Count == 0) {
            return [];
        }

        var compiled = new CompiledRule[rules.Count];

        context ??= Context(definition: definition);

        var seen = new HashSet<string>(
            capacity: rules.Count,
            comparer: StringComparer.Ordinal
        );

        for (var index = 0; (index < rules.Count); index++) {
            var rule = rules[index];

            RuleCompiler.RequireName(
                name: (rule?.Name.Value ?? string.Empty),
                seen: seen,
                subject: "rule"
            );
            compiled[index] = Compile(
                context: context,
                rule: rule!
            );
        }

        return compiled;
    }

    /// <summary>Compiles one world rule: the library's rule, plus the choice policy only a world evaluates. A rule
    /// carrying a decision holds its effects in the decision's options, so its own effect list may be empty.</summary>
    /// <param name="rule">The authored rule.</param>
    /// <param name="context">The compile context.</param>
    /// <returns>The compiled rule.</returns>
    /// <exception cref="RuleException">The rule or its policy is malformed.</exception>
    public static CompiledRule Compile(WorldRule rule, WorldFactsCompileContext context) {
        ArgumentNullException.ThrowIfNull(argument: context);
        ArgumentNullException.ThrowIfNull(argument: rule);

        var compiled = RuleCompiler.Compile(
            context: context,
            extension: rule.Decision is null ? null : new DecisionExtension(world: context, rule: rule),
            requireEffects: (rule.Decision is null),
            rule: rule
        );
        return rule.Decision is null ? new CompiledWorldFactsRule(compiled, decision: null) : compiled;
    }
    // The choice policy only a world evaluates, compiled beside the library's rule: a decision's options and onNoChoice
    // fire effects of their own and read the rule's locals on the decision's schedule, so they are declared before the
    // rule's bound reads are placed.
    private sealed class DecisionExtension(WorldRule rule, WorldFactsCompileContext world) : RuleExtension {
        private string? m_policyIdentity;

        public override CompiledRule Extend(CompiledRule placed, RuleCompileContext context, RuleExtensionNeeds needs) {
            ArgumentNullException.ThrowIfNull(argument: placed);

            var compiled = placed;
            var decision = CompileDecision(
                checkReads: needs.CheckReads,
                context: world,
                policyIdentity: ref m_policyIdentity,
                rule: rule
            );

            if (decision is not null) {
                needs.CheckAuthoredLocals = true;
                needs.AddEffects(decision.OnNoChoice);
                foreach (var option in decision.Options) { needs.AddEffects(option.Effects); }
                if (compiled.MaxFirings > 0) {
                    throw new RuleException(detail: "'maxFirings' bounds a rule's sweep, and a decision chooses per binding on its own period", refusal: RuleRefusal.EffectKindInadmissible, ruleName: rule.Name);
                }
                if (compiled.ForEachFamily is not null) {
                    throw new RuleException(detail: "a decision binds one key a choice, and a sweep over a row family binds a member and a key; sweep a keyed row instead", refusal: RuleRefusal.EffectKindInadmissible, ruleName: rule.Name);
                }

                var controls = new List<CellAccess>();

                RuleDataflow.CollectGate(gate: compiled.Gate, into: controls);
                foreach (var local in (compiled.Locals ?? [])) {
                    RuleDataflow.CollectExpression(
                        into: controls,
                        tokens: local.Expression
                    );
                }
                RuleDataflow.CollectGate(gate: (decision.Interrupt ?? []), into: controls);
                if (compiled.ForEachOrdinal >= 0) { controls.Add(item: new CellAccess(RowOrdinal: compiled.ForEachOrdinal, Key: default)); }
                if (compiled.PoolForEach is { } pool) { controls.Add(item: new CellAccess(RowOrdinal: pool.DomainRowOrdinal, Key: default)); }
                foreach (var option in decision.Options) {
                    RuleDataflow.CollectGate(gate: option.Gate, into: controls);
                    RuleDataflow.CollectExpression(tokens: option.Score, into: controls);
                }
                RuleCompiler.RequireTransformControlAudience(effects: compiled.Effects, controls: controls, context: context, ruleName: rule.Name);
                RuleCompiler.RequireTransformControlAudience(effects: decision.OnNoChoice, controls: controls, context: context, ruleName: rule.Name);
                foreach (var option in decision.Options) {
                    RuleCompiler.RequireTransformControlAudience(effects: option.Effects, controls: controls, context: context, ruleName: rule.Name);
                }
            }

            return new CompiledWorldFactsRule(
                decision: decision,
                original: (compiled with {
                    Needs = context.Needs.Build(),
                })
            );
        }
    }
    /// <summary>Creates the compile context for a document.</summary>
    /// <param name="definition">The world.</param>
    /// <returns>The context.</returns>
    public static WorldFactsCompileContext Context(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return new WorldFactsCompileContext(definition: definition);
    }
    /// <summary>Resolves the catalog ordinal of the document's <see cref="WorldIdentityFactLane"/> row, refusing by
    /// name when the document declares none or declares one carrying a value-over-time trait.</summary>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <param name="context">The compile context.</param>
    /// <param name="where">The site spelled in the refusal.</param>
    /// <returns>The lane row's catalog ordinal.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="RuleException">The document declares no keyed int lane row
    /// (<see cref="WorldRuleRefusal.IdentityLaneUndeclared"/>), or its lane row declares a trait
    /// (<see cref="WorldRuleRefusal.IdentityLaneTraited"/>).</exception>
    public static int ResolveIdentityLane(string ruleName, WorldFactsCompileContext context, string where) {
        ArgumentNullException.ThrowIfNull(argument: context);

        if (context.FindRow(name: WorldIdentityFactLane.RowName) is not { Kind: CellKind.Int, IsKeyed: true }) {
            throw new RuleException(
                detail: $"{where} reads or writes an identity fact, but the document declares no keyed int row named '{WorldIdentityFactLane.RowName}' in state.world — a world carries facts only when it declares that lane",
                refusal: WorldRuleRefusal.IdentityLaneUndeclared,
                ruleName: ruleName
            );
        }
        if (!context.AdmitIdentityTraits(out var reason)) {
            throw new RuleException(
                detail: $"{where} reads or writes an identity fact, but {reason}",
                refusal: WorldRuleRefusal.IdentityLaneTraited,
                ruleName: ruleName
            );
        }

        return RuleCompiler.ResolveRowOrdinal(
            context: context,
            name: WorldIdentityFactLane.RowName
        );
    }

    /// <summary>Checks and lowers one body-motion effect in a world rule through <see cref="WorldBodyEffects"/>, the
    /// check a kit's action lowers through, then resolves the body it names and, for a designation, the body it
    /// designates.</summary>
    /// <param name="effect">The authored effect, as admitted by <see cref="WorldBodyEffects.IsBodyMotion"/>.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <param name="context">The compile context.</param>
    /// <returns>The compiled effect.</returns>
    /// <exception cref="RuleException">The effect names no body, addresses a target, or carries a value, duration,
    /// direction, register or designation the effect refuses.</exception>
    internal static IRuleEffect ResolveBodyMotion(ActionEffect effect, string ruleName, WorldFactsCompileContext context) {
        if (!WorldBodyEffects.TryLower(
            effect: effect,
            form: out var form,
            reason: out var reason,
            refusal: out var refusal,
            registerDeclared: register => context.Definition.TargetRegisters.Any(predicate: row => string.Equals(
                a: row.Name,
                b: register,
                comparisonType: StringComparison.Ordinal
            )),
            scope: WorldBodyEffectScope.Rule
        )) {
            throw new RuleException(
                detail: reason,
                refusal: refusal,
                ruleName: ruleName
            );
        }

        var address = context.ResolveBodyAddress(
            reference: form.Key!,
            ruleName: ruleName,
            verb: form.Verb
        );
        var targetKey = default(CellKey);
        CompiledCellRef? targetKeyFrom = null;

        if (form.TargetKey is { } designated) {
            var target = context.ResolveBodyAddress(
                reference: designated,
                ruleName: ruleName,
                verb: $"{form.Verb}.targetKey"
            );

            targetKey = target.Key;
            targetKeyFrom = target.KeyFrom;
        }

        WorldPointTarget? point = null;

        if (form.Designation == WorldBodyDesignationKind.Point) {
            var designate = ((WorldEffect.Designate)effect);

            point = new WorldPointTarget(
                Offset: form.Offset,
                Placement: form.Placement,
                X: CompilePointAxis(axis: designate.PointX, context: context, ruleName: ruleName, verb: form.Verb),
                Y: CompilePointAxis(axis: designate.PointY, context: context, ruleName: ruleName, verb: form.Verb),
                Z: CompilePointAxis(axis: designate.PointZ, context: context, ruleName: ruleName, verb: form.Verb)
            );
        } else if ((form.Operation == BodyMotionOp.TimedMove) && (form.Placement is not null)) {
            // A move toward a placement ends at a literal point of the world: the placement's position at firing
            // plus the authored offset.
            point = new WorldPointTarget(Offset: form.Offset, Placement: form.Placement);
        }

        return new WorldBodyMotionEffect(
            action: new WorldBodyAction(
                Arc: form.Arc,
                Exclusive: form.Exclusive,
                Curve: form.Curve,
                Designation: form.Designation,
                Direction: form.Direction,
                Headed: ((form.Operation == BodyMotionOp.PlanarImpulse) && (form.TargetKey is not null)),
                UseMoveDirection: form.UseMoveDirection,
                DurationTicks: form.DurationTicks,
                Operation: form.Operation,
                Point: point,
                Register: form.Register,
                TargetKey: targetKey,
                TargetKeyFrom: targetKeyFrom,
                Value: form.Value
            ),
            describe: effect switch {
                WorldEffect.SetVerticalVelocity set => $"{form.Verb} body:{form.Key} {set.Velocity.ToString(provider: CultureInfo.InvariantCulture)}",
                WorldEffect.ScaleVerticalVelocity scale => $"{form.Verb} body:{form.Key} {scale.Factor.ToString(provider: CultureInfo.InvariantCulture)}",
                WorldEffect.Designate => $"{form.Verb} body:{form.Key} {form.Register} {form.Designation}",
                _ => $"{form.Verb} body:{form.Key}",
            },
            key: address.Key,
            keyFrom: address.KeyFrom
        );
    }
    // One axis of a computed point; a literal point carries no programs.
    private static CompiledProgram? CompilePointAxis(ExpressionProgram? axis, WorldFactsCompileContext context, string ruleName, string verb) => ((axis is null)
        ? null
        : (CompiledProgram)RuleCompiler.CompileExpression(
            context: context,
            expression: axis,
            kind: CellKind.Fixed,
            ruleName: ruleName,
            verb: verb
        )
    );
    internal static IRuleEffect ResolveCue(WorldEffect.EmitCue effect, string ruleName, WorldFactsCompileContext context) {
        if (!WorldGameplayCue.IsValidName(candidate: effect.Name)) {
            throw new RuleException(
                detail: $"'emitCue' name must contain 1..{WorldRuleCapacity.MaxCueNameLength} ASCII letters, digits, dots, hyphens, or underscores, and begin and end with a letter or digit",
                refusal: RuleRefusal.EffectKindInadmissible,
                ruleName: ruleName
            );
        }
        if ((effect.Payload?.Length ?? 0) > WorldRuleCapacity.MaxCuePayloadLength) {
            throw new RuleException(
                detail: $"'emitCue' payload exceeds {WorldRuleCapacity.MaxCuePayloadLength} UTF-16 code units",
                refusal: RuleRefusal.EffectKindInadmissible,
                ruleName: ruleName
            );
        }

        (CellKey Key, CompiledCellRef? KeyFrom)? body = null;

        if (effect.Key is { } bodyKey) {
            var address = context.ResolveBodyAddress(
                reference: bodyKey,
                ruleName: ruleName,
                verb: "emitCue"
            );

            body = (address.Key, address.KeyFrom);
        }

        return new WorldCueEffect(
            argument: effect.Argument is { } argument ? (CompiledProgram)RuleCompiler.CompileExpression(context: context,
                expression: argument, kind: CellKind.Int, ruleName: ruleName, verb: "emitCue") : null,
            body: body,
            cue: effect.Name,
            describe: $"emitCue {effect.Name}",
            payload: effect.Payload
        );
    }
    internal static IRuleEffect ResolveFieldPaint(WorldEffect.PaintField effect, string ruleName, WorldFactsCompileContext context) {
        if (!Enum.IsDefined(value: effect.Operation)) {
            throw new RuleException(
                detail: $"'paintField' operation '{effect.Operation}' is not defined",
                refusal: RuleRefusal.EffectKindInadmissible,
                ruleName: ruleName
            );
        }

        var fields = (context.Definition.FieldRegions.FirstOrDefault(predicate: region => region.Fields.Any(predicate: field => (field.Name == effect.Field)))
            ?? throw new RuleException(
            detail: "'paintField' requires a declared lattice",
            refusal: RuleRefusal.EffectKindInadmissible,
            ruleName: ruleName
        ));

        if (!fields.Fields.Any(predicate: field => string.Equals(
            a: field.Name,
            b: effect.Field,
            comparisonType: StringComparison.Ordinal
        ))) {
            throw new RuleException(
                detail: $"'paintField' names no lattice row '{effect.Field}'",
                refusal: RuleRefusal.StateRowUnknown,
                ruleName: ruleName
            );
        }
        if (
            (effect.X < 0) ||
            (effect.X >= fields.Lattice.Width) ||
            (effect.Y < 0) ||
            (effect.Y >= fields.Lattice.Layers) ||
            (effect.Z < 0) ||
            (effect.Z >= fields.Lattice.Depth)
        ) {
            throw new RuleException(
                detail: $"'paintField' cell ({effect.X},{effect.Y},{effect.Z}) is outside the lattice",
                refusal: RuleRefusal.EffectKindInadmissible,
                ruleName: ruleName
            );
        }
        if (
            (effect.Radius < 0) ||
            (effect.Radius > WorldRuleCapacity.MaxFieldPaintRadius)
        ) {
            throw new RuleException(
                detail: $"'paintField' radius must be in 0..{WorldRuleCapacity.MaxFieldPaintRadius}",
                refusal: RuleRefusal.EffectKindInadmissible,
                ruleName: ruleName
            );
        }

        return new WorldPaintFieldEffect(
            describe: $"paintField {effect.Field} ({effect.X},{effect.Y},{effect.Z}) radius={effect.Radius}",
            paint: new CompiledWorldFieldPaint(
                Field: effect.Field,
                Operation: effect.Operation,
                Radius: effect.Radius,
                Value: RuleCompiler.ResolveFixedLiteral(
                    field: "value",
                    ruleName: ruleName,
                    value: effect.Value,
                    verb: "paintField"
                ),
                X: effect.X,
                Y: effect.Y,
                Z: effect.Z
            )
        );
    }
    /// <summary>Returns the full key an identity fact a world's rule names is stored under: a bare name qualified by the
    /// world's package namespace (<see cref="WorldFactsCompileContext.IdentityNamespace"/>), so a rule never chooses the
    /// namespace it writes. A name an author already qualified (<c>&lt;package&gt;$&lt;fact&gt;</c>) is read as written,
    /// which is how one package reads another's facts; a write so qualified must name the world's own package.</summary>
    /// <param name="context">The compile context.</param>
    /// <param name="fact">The fact as the rule spells it.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <param name="where">The site spelled in a refusal.</param>
    /// <param name="write"><see langword="true"/> for a write, which only the world's own namespace admits.</param>
    /// <returns>The stored key.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="RuleException">The fact is not a cell name (<see cref="WorldRuleRefusal.IdentityFactMalformed"/>),
    /// or the world has no namespace or a write names another package's
    /// (<see cref="WorldRuleRefusal.IdentityFactForeign"/>).</exception>
    public static CellName QualifyIdentityFact(WorldFactsCompileContext context, string fact, string ruleName, string where, bool write) {
        ArgumentNullException.ThrowIfNull(argument: context);

        if (!CellName.TryParse(candidate: fact, name: out var name, reason: out var factReason)) {
            throw new RuleException(
                detail: $"{where} fact '{fact}' {factReason}",
                refusal: WorldRuleRefusal.IdentityFactMalformed,
                ruleName: ruleName
            );
        }
        if (context.IdentityNamespace is not { } head) {
            throw new RuleException(
                detail: $"{where} names fact '{fact}', but this document lies in no package and names no document id, so its rules have no namespace to write or read an identity's facts under",
                refusal: WorldRuleRefusal.IdentityFactForeign,
                ruleName: ruleName
            );
        }
        if (name.Value.Contains(value: GeneratedName.Joiner)) {
            if (write && !GeneratedName.TryStripHead(head: head, name: name.Value, rest: out _)) {
                throw new RuleException(
                    detail: $"{where} writes fact '{fact}', which another package's namespace qualifies: a world of package '{head}' writes only its own facts, so spell the fact bare",
                    refusal: WorldRuleRefusal.IdentityFactForeign,
                    ruleName: ruleName
                );
            }
            return name;
        }

        return CellName.Parse(candidate: GeneratedName.Qualify(head: head, name: name.Value));
    }
    /// <summary>Compiles one identity record effect: the body it addresses, the pool, the slot and second operand a
    /// write, release or pair names, and each field's literal or integer expression. The pool and its fields live on the
    /// identity's own document, which a world's compile cannot read, so they are checked as names here and against the
    /// identity's store when the effect fires.</summary>
    /// <param name="effect">The authored effect.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <param name="context">The compile context.</param>
    /// <returns>The compiled effect.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="effect"/> or <paramref name="context"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="RuleException">A name is not a cell name, a field authors other than exactly one value, or the
    /// world has no namespace to write under (<see cref="WorldRuleRefusal.IdentityRecordMalformed"/>,
    /// <see cref="WorldRuleRefusal.IdentityFactForeign"/>).</exception>
    public static IRuleEffect ResolveIdentityRecord(ActionEffect effect, string ruleName, WorldFactsCompileContext context) {
        ArgumentNullException.ThrowIfNull(argument: effect);
        ArgumentNullException.ThrowIfNull(argument: context);

        var (verb, op, key, pool, slot, second, fields) = effect switch {
            WorldEffect.ClaimIdentityRecord claim => ("claimIdentityRecord", WorldIdentityRecordOp.Claim, claim.Key, claim.Pool, (ExpressionProgram?)null, (ExpressionProgram?)null, claim.Fields),
            WorldEffect.ClaimIdentityPair pair => ("claimIdentityPair", WorldIdentityRecordOp.ClaimPair, pair.Key, pair.Pool, pair.Left, pair.Right, pair.Fields),
            WorldEffect.SetIdentityRecord write => ("setIdentityRecord", WorldIdentityRecordOp.Write, write.Key, write.Pool, write.Slot, write.Generation, (IReadOnlyList<WorldIdentityRecordValue>?)write.Fields),
            WorldEffect.ReleaseIdentityRecord release => ("releaseIdentityRecord", WorldIdentityRecordOp.Release, release.Key, release.Pool, release.Slot, release.Generation, null),
            _ => throw new ArgumentException(message: $"'{effect.GetType().Name}' is not an identity record effect", paramName: nameof(effect)),
        };
        var address = context.ResolveBodyAddress(reference: key, ruleName: ruleName, verb: verb);

        if (!CellName.TryParse(candidate: pool, name: out var poolName, reason: out var poolReason)) {
            throw new RuleException(detail: $"'{verb}' pool '{pool}' {poolReason}", refusal: WorldRuleRefusal.IdentityRecordMalformed, ruleName: ruleName);
        }
        if (context.IdentityNamespace is null) {
            throw new RuleException(detail: $"'{verb}' writes identity pool '{pool}', but this document lies in no package and names no document id, so its rules have no namespace to write an identity under", refusal: WorldRuleRefusal.IdentityFactForeign, ruleName: ruleName);
        }
        if ((op is WorldIdentityRecordOp.Write) && (fields is not { Count: > 0 })) {
            throw new RuleException(detail: $"'{verb}' writes no field", refusal: WorldRuleRefusal.IdentityRecordMalformed, ruleName: ruleName);
        }

        var compiled = new List<WorldIdentityRecordField>(capacity: (fields?.Count ?? 0));

        foreach (var field in (fields ?? [])) {
            if ((field is null) || !CellName.TryParse(candidate: field.Field, name: out var fieldName, reason: out var fieldReason)) {
                throw new RuleException(detail: $"'{verb}' field '{field?.Field}' is not a cell name", refusal: WorldRuleRefusal.IdentityRecordMalformed, ruleName: ruleName);
            }
            if ((((field.Value is not null) ? 1 : 0) + ((field.Expression is not null) ? 1 : 0) + ((field.Text is not null) ? 1 : 0) + ((field.IdentityOf is not null) ? 1 : 0)) != 1) {
                throw new RuleException(detail: $"'{verb}' field '{fieldName}' must author exactly one of 'value', 'expression', 'text' or 'identityOf'", refusal: RuleRefusal.EffectSourceAmbiguous, ruleName: ruleName);
            }

            WorldIdentityRecordBody? identityOf = null;

            if (field.IdentityOf is { } other) {
                var otherAddress = context.ResolveBodyAddress(reference: other, ruleName: ruleName, verb: verb);

                identityOf = new WorldIdentityRecordBody(Key: otherAddress.Key, KeyFrom: otherAddress.KeyFrom);
            }
            compiled.Add(item: new WorldIdentityRecordField(
                Field: fieldName,
                IdentityOf: identityOf,
                Literal: field.Value,
                Source: ((field.Expression is { } expression) ? Number(context: context, expression: expression, ruleName: ruleName, verb: verb) : CompiledValueSource.Constant(rawValue: 0L)),
                Text: field.Text
            ));
        }

        return new WorldIdentityRecordEffect(
            describe: $"{verb} body:{key}.{poolName}{((slot is null) ? string.Empty : "[…]")}",
            fields: compiled,
            hasSecond: (second is not null),
            key: address.Key,
            keyFrom: address.KeyFrom,
            op: op,
            pool: poolName,
            second: ((second is { } secondProgram) ? Integer(context: context, expression: secondProgram, ruleName: ruleName, verb: verb) : CompiledValueSource.Constant(rawValue: 0L)),
            slot: ((slot is { } slotProgram) ? Integer(context: context, expression: slotProgram, ruleName: ruleName, verb: verb) : CompiledValueSource.Constant(rawValue: 0L))
        );

        static CompiledValueSource Integer(WorldFactsCompileContext context, ExpressionProgram expression, string ruleName, string verb) => CompiledValueSource.FromExpression(
            expression: RuleCompiler.CompileExpression(context: context, expression: expression, kind: CellKind.Int, ruleName: ruleName, verb: verb),
            kind: CellKind.Int
        );
        // A field's expression is read in fixed point, which holds every integer a record field bounds exactly, so a
        // Fixed field keeps its fraction and an Int field takes the whole value (WorldIdentityRecordInput.TryValue).
        static CompiledValueSource Number(WorldFactsCompileContext context, ExpressionProgram expression, string ruleName, string verb) => CompiledValueSource.FromExpression(
            expression: RuleCompiler.CompileExpression(context: context, expression: expression, kind: CellKind.Fixed, ruleName: ruleName, verb: verb),
            kind: CellKind.Fixed
        );
    }
    internal static IRuleEffect ResolveIdentityFact(WorldEffect.SetIdentityFact effect, string ruleName, WorldFactsCompileContext context) {
        const string Verb = "setIdentityFact";

        var address = context.ResolveBodyAddress(
            reference: effect.Key,
            ruleName: ruleName,
            verb: Verb
        );

        var fact = QualifyIdentityFact(
            context: context,
            fact: effect.Fact,
            ruleName: ruleName,
            where: $"'{Verb}'",
            write: true
        );

        var laneOrdinal = ResolveIdentityLane(
            context: context,
            ruleName: ruleName,
            where: $"'{Verb}'"
        );

        if ((effect.Value is not null) == (effect.Expression is not null)) {
            throw new RuleException(
                detail: $"'{Verb}' must name exactly one of 'value' or 'expression'",
                refusal: RuleRefusal.EffectSourceAmbiguous,
                ruleName: ruleName
            );
        }
        if (effect.Value is { } literal) {
            return new WorldIdentityFactEffect(
                describe: $"{Verb} body:{effect.Key}.{fact} = {literal.ToString(provider: CultureInfo.InvariantCulture)}",
                fact: fact,
                key: address.Key,
                keyFrom: address.KeyFrom,
                laneOrdinal: laneOrdinal,
                source: CompiledValueSource.Constant(rawValue: RuleCompiler.LiteralToRaw(
                    kind: CellKind.Int,
                    literal: literal,
                    ruleName: ruleName,
                    verb: Verb
                ))
            );
        }

        var program = RuleCompiler.CompileExpression(
            context: context,
            expression: effect.Expression,
            kind: CellKind.Int,
            ruleName: ruleName,
            verb: Verb
        );

        return new WorldIdentityFactEffect(
            describe: $"{Verb} body:{effect.Key}.{fact} := expression[{program.Length}]",
            fact: fact,
            key: address.Key,
            keyFrom: address.KeyFrom,
            laneOrdinal: laneOrdinal,
            source: CompiledValueSource.FromExpression(expression: program, kind: CellKind.Int)
        );
    }
    internal static IRuleEffect ResolveProducerHold(StateChannelRef key, bool hold, string ruleName, WorldFactsCompileContext context) {
        var verb = (hold ? "holdProducer" : "releaseProducer");
        var address = context.ResolveBodyAddress(
            reference: key,
            ruleName: ruleName,
            verb: verb
        );

        return new WorldProducerHoldEffect(
            describe: $"{verb} body:{key}",
            hold: hold,
            key: address.Key,
            keyFrom: address.KeyFrom
        );
    }
    internal static IRuleEffect ResolveCarry(WorldEffect.CarryBody effect, string ruleName, WorldFactsCompileContext context) {
        var carrier = context.ResolveBodyAddress(reference: effect.Key, ruleName: ruleName, verb: "carryBody");
        var target = context.ResolveBodyAddress(reference: effect.TargetKey, ruleName: ruleName, verb: "carryBody");

        return new WorldCarryEffect(
            carrier: carrier.Key,
            carrierFrom: carrier.KeyFrom,
            describe: $"carryBody body:{effect.Key} <- body:{effect.TargetKey}",
            target: target.Key,
            targetFrom: target.KeyFrom
        );
    }
    internal static IRuleEffect ResolveRelease(WorldEffect.ReleaseCarried effect, string ruleName, WorldFactsCompileContext context) {
        const string Verb = "releaseCarried";

        var carrier = context.ResolveBodyAddress(reference: effect.Key, ruleName: ruleName, verb: Verb);

        if ((effect.LaunchSeconds < 0) || ((effect.Launch is { } authored) && !float.IsFinite(f: authored.LengthSquared()))) {
            throw new RuleException(detail: $"'{Verb}' takes a finite launch and a launchSeconds of at least zero", refusal: WorldRuleRefusal.CarryMalformed, ruleName: ruleName);
        }

        var launch = ((effect.Launch is { } vector) ? FixedVector3.FromVector3(value: vector) : FixedVector3.Zero);

        return new WorldReleaseEffect(
            describe: $"{Verb} body:{effect.Key} launch:{effect.Launch}",
            key: carrier.Key,
            keyFrom: carrier.KeyFrom,
            launch: launch,
            launchTicks: FixedTickConversion.DurationEngineTicks(seconds: effect.LaunchSeconds)
        );
    }
    internal static IRuleEffect ResolveBodyState(WorldEffect.SetBodyState effect, string ruleName, WorldFactsCompileContext context) {
        const string Verb = "setBodyState";

        var address = context.ResolveBodyAddress(
            reference: effect.Key,
            ruleName: ruleName,
            verb: Verb
        );
        var bodyState = context.Definition.BodyState;
        var slot = -1;

        for (var index = 0; (index < bodyState.Count); index++) {
            if (string.Equals(
                a: bodyState[index].Name,
                b: effect.State,
                comparisonType: StringComparison.Ordinal
            )) {
                slot = index;

                break;
            }
        }

        // A counter takes the value as it is; a timer takes it as seconds and starts counting down from them
        // (WorldBody.ApplyRuleState).
        if (slot < 0) {
            throw new RuleException(
                detail: $"'{Verb}' state '{effect.State}' names no register state.body declares",
                refusal: WorldRuleRefusal.BodyStateUnwritable,
                ruleName: ruleName
            );
        }
        if ((effect.Value is not null) == (effect.Expression is not null)) {
            throw new RuleException(
                detail: $"'{Verb}' must name exactly one of 'value' or 'expression'",
                refusal: RuleRefusal.EffectSourceAmbiguous,
                ruleName: ruleName
            );
        }
        if (effect.Value is { } literal) {
            return new WorldBodyStateEffect(
                describe: $"{Verb} body:{effect.Key}.{effect.State} = {literal.ToString(provider: CultureInfo.InvariantCulture)}",
                key: address.Key,
                keyFrom: address.KeyFrom,
                slot: slot,
                source: CompiledValueSource.Constant(rawValue: RuleCompiler.LiteralToRaw(
                    kind: CellKind.Fixed,
                    literal: literal,
                    ruleName: ruleName,
                    verb: Verb
                ))
            );
        }

        var program = RuleCompiler.CompileExpression(
            context: context,
            expression: effect.Expression,
            kind: CellKind.Fixed,
            ruleName: ruleName,
            verb: Verb
        );

        return new WorldBodyStateEffect(
            describe: $"{Verb} body:{effect.Key}.{effect.State} := expression[{program.Length}]",
            key: address.Key,
            keyFrom: address.KeyFrom,
            slot: slot,
            source: CompiledValueSource.FromExpression(expression: program, kind: CellKind.Fixed)
        );
    }
    internal static IRuleEffect ResolvePoseCell(WorldEffect.PoseCell effect, string ruleName, WorldFactsCompileContext context) {
        var body = context.ResolveBodyRef(channel: "poseCell.key", ruleName: ruleName, start: 0, tokens: effect.Key.Split(':'));
        var members = MemberTopologies(context: context, ruleName: ruleName, spelling: effect.Topology);
        var topology = ((members is null) ? effect.Topology : Array.Find(array: members, match: static name => (name is not null)));

        if ((topology is null) || (WorldTopologyCompilation.Find(definition: context.Definition, name: topology) is null) ||
            !VectorFunctions.IsFinite(vector: effect.Offset) || !float.IsFinite(f: effect.RollDegrees) || !float.IsFinite(f: effect.PitchDegrees) ||
            ((effect.YawDegrees is { } yawDegrees) && !float.IsFinite(f: yawDegrees))) {
            throw new RuleException(detail: "poseCell requires a declared topology, a finite offset, a finite roll, a finite pitch and a finite yaw", refusal: WorldRuleRefusal.PoseAmbiguous, ruleName: ruleName);
        }
        var frameEach = string.Equals(a: effect.Frame, b: WorldPoseCellEffect.FrameEachSpelling, comparisonType: StringComparison.Ordinal);

        if (frameEach && (context.ForEachRow is null)) {
            throw new RuleException(detail: $"poseCell frame '{WorldPoseCellEffect.FrameEachSpelling}' names the placement the swept key spells, which requires the rule to declare 'forEach'", refusal: WorldRuleRefusal.PoseAmbiguous, ruleName: ruleName);
        }
        if (!frameEach && (effect.Frame is { } frame) && (WorldDefinitionRows.FindPlacement(placements: context.Definition.Placements, id: frame) is not { Attach: null, Inhabit: null })) {
            throw new RuleException(detail: $"poseCell frame '{frame}' must name a declared placement that neither attaches nor inhabits", refusal: WorldRuleRefusal.PoseAmbiguous, ruleName: ruleName);
        }
        var expression = RuleCompiler.CompileExpression(context: context, expression: effect.Expression, kind: CellKind.Int, ruleName: ruleName, verb: "poseCell");

        return new WorldPoseCellEffect(context.Ordinals(body: in body), topology, expression,
            FixedVector3.FromVector3(value: effect.Offset), effect.Glide, FixedQ4816.FromDegrees(degrees: effect.RollDegrees), FixedQ4816.FromDegrees(degrees: effect.PitchDegrees), effect.Frame, members,
            effect.YawDegrees is { } posedYaw ? FixedQ4816.FromDegrees(degrees: posedYaw) : null);
    }
    // A pose's topology spelled `<family>[$member]` inside a sweep over a row family names the topology of the
    // binding's own member of that family of board rows: each family index's member row's topology, null at a gap. Any
    // other spelling names one topology.
    private static string?[]? MemberTopologies(WorldFactsCompileContext context, string ruleName, string spelling) {
        if (!RuleCompiler.TryMemberSelection(context: context, family: out var family, text: spelling)) {
            return null;
        }

        var members = new string?[(RuleCompiler.FamilySpan(family: family) + 1)];

        for (var index = 0; (index < members.Length); index++) {
            if (!family.TryGetOrdinal(index: index, ordinal: out var ordinal)) {
                continue;
            }
            if (context.FindRowAt(rowOrdinal: ordinal)?.EffectiveDomain is not StateDomain.CellsOf board) {
                throw new RuleException(detail: $"poseCell topology '{spelling}' names a family whose member '{context.Catalog.Descriptors[ordinal].Name}' is no board row", refusal: WorldRuleRefusal.PoseAmbiguous, ruleName: ruleName);
            }
            members[index] = board.Topology;
        }

        return members;
    }
    internal static IRuleEffect ResolvePose(WorldEffect.Pose effect, string ruleName, WorldFactsCompileContext context) {
        // The one body address every keyed world effect resolves: a literal index inside capacity, a dynamic key, or a
        // body reference read through bodyIndex (a placement's inhabitant).
        var (index, _, keyFrom) = context.ResolveBodyAddress(
            reference: effect.Key,
            ruleName: ruleName,
            verb: "pose"
        );
        var bodyText = ((keyFrom is null)
            ? index.ToString(provider: CultureInfo.InvariantCulture)
            : effect.Key.Spelling
        );
        var spawnPoint = (effect.SpawnPoint ?? string.Empty);

        if ((spawnPoint.Length > 0) == (effect.Position is not null)) {
            throw new RuleException(
                detail: "'pose' authors exactly one of 'spawnPoint' and 'position'",
                refusal: WorldRuleRefusal.PoseAmbiguous,
                ruleName: ruleName
            );
        }
        if (
            (effect.Position is null) &&
            ((effect.YawDegrees != 0f) || (effect.PitchDegrees != 0f) || (effect.RollDegrees != 0f))
        ) {
            throw new RuleException(
                detail: "'pose' angles are only legal with a literal 'position'; a spawnPoint supplies its own yaw and zero pitch/roll",
                refusal: WorldRuleRefusal.PoseAmbiguous,
                ruleName: ruleName
            );
        }
        if (effect.Position is { } position) {
            if (
                !VectorFunctions.IsFinite(vector: position) ||
                !float.IsFinite(f: effect.YawDegrees) ||
                !float.IsFinite(f: effect.PitchDegrees) ||
                !float.IsFinite(f: effect.RollDegrees)
            ) {
                throw new RuleException(
                    detail: "'pose' position and angles must be finite",
                    refusal: WorldRuleRefusal.PoseAmbiguous,
                    ruleName: ruleName
                );
            }

            return new WorldPoseEffect(
                describe: string.Create(
                    provider: CultureInfo.InvariantCulture,
                    handler: $"pose body:{bodyText} at ({position.X}, {position.Y}, {position.Z}) yaw={effect.YawDegrees} pitch={effect.PitchDegrees} roll={effect.RollDegrees}"
                ),
                index: index,
                keyFrom: keyFrom,
                pose: new CompiledWorldPose(
                    PitchRadians: FixedQ4816.FromDegrees(degrees: effect.PitchDegrees),
                    Position: FixedVector3.FromVector3(value: position),
                    RollRadians: FixedQ4816.FromDegrees(degrees: effect.RollDegrees),
                    YawRadians: FixedQ4816.FromDegrees(degrees: effect.YawDegrees)
                ),
                spawnPoint: string.Empty
            );
        }
        if (WorldDefinitionRows.FindSpawnPoint(
            id: spawnPoint,
            spawnPoints: context.Definition.SpawnPoints
        ) is null) {
            throw new RuleException(
                detail: $"'pose' names spawnPoint '{spawnPoint}', which the 'spawnPoints' section does not declare",
                refusal: WorldRuleRefusal.SpawnPointUnknown,
                ruleName: ruleName
            );
        }

        return new WorldPoseEffect(
            describe: $"pose body:{bodyText} at {spawnPoint}",
            index: index,
            keyFrom: keyFrom,
            pose: null,
            spawnPoint: spawnPoint
        );
    }
    internal static IRuleEffect ResolveRemoveHudPanel(WorldEffect.RemoveHudPanel effect, string ruleName) {
        if (string.IsNullOrWhiteSpace(value: effect.Id)) {
            throw new RuleException(
                detail: "'removeHudPanel' requires a non-empty id",
                refusal: WorldRuleRefusal.HudPanelInvalid,
                ruleName: ruleName
            );
        }

        return new WorldDocumentEffect(
            cost: 4_096L,
            describe: $"removeHudPanel {effect.Id}",
            id: effect.Id,
            panel: null,
            placement: null,
            write: WorldDocumentWrite.RemoveHudPanel
        );
    }
    internal static IRuleEffect ResolveRemovePlacement(WorldEffect.RemovePlacement effect, string ruleName, WorldFactsCompileContext context) {
        if (string.IsNullOrWhiteSpace(value: effect.Id)) {
            throw new RuleException(
                detail: "'removePlacement' requires a non-empty id",
                refusal: WorldRuleRefusal.PlacementInvalid,
                ruleName: ruleName
            );
        }

        var definition = context.Definition;

        return new WorldDocumentEffect(
            cost: ((WorldDefinitionRows.FindPlacement(
                id: effect.Id,
                placements: definition.Placements
            ) is { } placement)
                ? WorldPlacementEffectCost.Of(
                    definition: definition,
                    placement: placement
                )
                : WorldPlacementEffectCost.DocumentCost),
            describe: $"removePlacement {effect.Id}",
            id: effect.Id,
            panel: null,
            placement: null,
            write: WorldDocumentWrite.RemovePlacement
        );
    }
    internal static IRuleEffect ResolveRigidImpulse(WorldEffect.ApplyRigidImpulse effect, string ruleName, WorldFactsCompileContext context) {
        var target = context.ResolveBodyRef(
            channel: "applyRigidImpulse.key",
            ruleName: ruleName,
            start: 0,
            tokens: effect.Key.Split(separator: ':')
        );
        var heading = context.ResolveBodyRef(
            channel: "applyRigidImpulse.headingKey",
            ruleName: ruleName,
            start: 0,
            tokens: effect.HeadingKey.Split(separator: ':')
        );
        var magnitude = RuleCompiler.ResolveOperand(
            context: context,
            cell: effect.MagnitudeKey,
            operand: effect.MagnitudeState,
            site: new OperandSite(
                FieldLabel: "magnitudeState",
                KeyFieldLabel: "magnitudeKey",
                RuleName: ruleName,
                Verb: "applyRigidImpulse"
            )
        );

        return new WorldRigidImpulseEffect(
            describe: $"applyRigidImpulse {effect.Key} <- heading:{effect.HeadingKey} magnitude:{effect.MagnitudeState}",
            heading: context.Ordinals(body: in heading),
            magnitude: RuleCompiler.ConvertOperand(magnitude.Operand, CellKind.Fixed, ruleName, "applyRigidImpulse", context),
            target: context.Ordinals(body: in target)
        );
    }
    internal static IRuleEffect ResolveUpsertHudPanel(WorldEffect.UpsertHudPanel effect, string ruleName) {
        if (
            (effect.Panel is null) ||
            string.IsNullOrWhiteSpace(value: effect.Panel.Id)
        ) {
            throw new RuleException(
                detail: "'upsertHudPanel' requires a panel with a non-empty id",
                refusal: WorldRuleRefusal.HudPanelInvalid,
                ruleName: ruleName
            );
        }

        return new WorldDocumentEffect(
            cost: 4_096L,
            describe: $"upsertHudPanel {effect.Panel.Id}",
            id: effect.Panel.Id,
            panel: effect.Panel,
            placement: null,
            write: WorldDocumentWrite.UpsertHudPanel
        );
    }
    // An aim's edit: the aim it names, the body it acts for, and a move's members, each compiled.
    internal static IRuleEffect ResolveAimEdit(WorldAimEdit edit, string aim, StateChannelRef key, WorldAimTarget target, IReadOnlyList<ExpressionProgram?> members, string verb, string ruleName, WorldFactsCompileContext context) {
        var index = -1;

        for (var at = 0; (at < context.Definition.Aims.Count); at++) {
            if (string.Equals(a: context.Definition.Aims[at]?.Id, b: aim, comparisonType: StringComparison.Ordinal)) { index = at; break; }
        }
        if (index < 0) {
            throw new RuleException(detail: $"'{verb}' names aim '{aim}', which no aims row declares", refusal: WorldRuleRefusal.PlacementInvalid, ruleName: ruleName);
        }
        if ((edit == WorldAimEdit.Place) && (context.Definition.Aims[index]?.Rest is null)) {
            throw new RuleException(detail: $"'{verb}' names aim '{aim}', which rests no creation", refusal: WorldRuleRefusal.PlacementInvalid, ruleName: ruleName);
        }
        if ((edit == WorldAimEdit.Move) && members.All(predicate: static member => (member is null))) {
            throw new RuleException(detail: $"'{verb}' moves nothing: name at least one of x, y, z, yawDegrees and scale", refusal: RuleRefusal.EffectSourceAmbiguous, ruleName: ruleName);
        }

        var address = context.ResolveBodyAddress(reference: key, ruleName: ruleName, verb: verb);
        var compiled = new CompiledProgram?[members.Count];

        for (var at = 0; (at < members.Count); at++) {
            compiled[at] = CompilePointAxis(axis: members[at], context: context, ruleName: ruleName, verb: verb);
        }

        return new WorldAimEditEffect(aim: index, body: (address.Key, address.KeyFrom), describe: $"{verb} {aim} body:{key}", edit: edit, members: compiled, target: target);
    }
    // A state cell written as a body's own edit: a declared numeric cell the document carries, never one a host facet
    // serves, its value compiled in the row's kind.
    internal static IRuleEffect ResolveEditState(WorldEffect.EditState effect, string ruleName, WorldFactsCompileContext context) {
        const string Verb = "editState";

        if (context.FindRow(name: effect.State) is not { } row) {
            throw new RuleException(detail: $"'{Verb}' names '{effect.State}', which no state row declares", refusal: RuleRefusal.StateRowUnknown, ruleName: ruleName);
        }
        if (row.HostOwned || (row.Kind is not (CellKind.Int or CellKind.Fixed or CellKind.Bool))) {
            throw new RuleException(detail: $"'{Verb}' writes '{effect.State}', which is {(row.HostOwned ? "served by a host facet" : StateSpelling.Kind(kind: row.Kind))}; it writes a numeric row the document carries", refusal: RuleRefusal.StateCellUnaddressable, ruleName: ruleName);
        }

        var cell = (effect.Cell ?? StateRow.SlotKey.Value);

        if (!RuleCompiler.DeclaresCell(context: context, key: cell, row: row)) {
            throw new RuleException(detail: $"'{Verb}' writes cell '{cell}' of '{effect.State}', which the row does not declare", refusal: RuleRefusal.StateCellUndeclared, ruleName: ruleName);
        }

        var address = context.ResolveBodyAddress(reference: effect.Key, ruleName: ruleName, verb: Verb);
        var value = RuleCompiler.CompileExpression(context: context, expression: effect.Value, kind: ((row.Kind == CellKind.Bool) ? CellKind.Int : row.Kind), ruleName: ruleName, verb: Verb);

        return new WorldStateEditEffect(body: (address.Key, address.KeyFrom), cell: cell, describe: $"{Verb} {effect.State}.{cell} body:{effect.Key}", kind: row.Kind, row: effect.State, value: value);
    }
    internal static IRuleEffect ResolveUpsertPlacement(WorldEffect.UpsertPlacement effect, string ruleName, WorldFactsCompileContext context) {
        if (
            (effect.Placement is null) ||
            string.IsNullOrWhiteSpace(value: effect.Placement.Id)
        ) {
            throw new RuleException(
                detail: "'upsertPlacement' requires a placement with a non-empty id",
                refusal: WorldRuleRefusal.PlacementInvalid,
                ruleName: ruleName
            );
        }

        return new WorldDocumentEffect(
            cost: WorldPlacementEffectCost.Of(
                definition: context.Definition,
                placement: effect.Placement
            ),
            describe: $"upsertPlacement {effect.Placement.Id}",
            id: effect.Placement.Id,
            panel: null,
            placement: effect.Placement,
            write: WorldDocumentWrite.UpsertPlacement
        );
    }
}
