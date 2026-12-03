using Puck.Physics.Motion;
using Puck.State.Rules;

namespace Puck.World;

public static partial class BodyActionSpecFactory {
    private static readonly StateCatalog GateCatalog = StateCatalog.Compile(section: null);
    private static readonly RuleVocabulary GateVocabulary = new(operands: [], effects: [], keys: [], predicates: [
        new BodyPredicateFamily(type: typeof(WorldPredicate.Now)),
        new BodyPredicateFamily(type: typeof(WorldPredicate.Recently)),
        new BodyPredicateFamily(type: typeof(WorldPredicate.Held)),
        new BodyPredicateFamily(type: typeof(WorldPredicate.TimerElapsed)),
        new BodyPredicateFamily(type: typeof(ActionPredicate.CompareState)),
    ], corePredicates: false);

    /// <summary>The most recency tests one lane's triggers, or one motion tuning's shaping and hold gates, allocate: a
    /// resource backstop, not an authoring limit. Each test is an eight-byte clock a body carries per lane and a
    /// transfer or checkpoint writes; one gate holds at most <see cref="Puck.State.RuleCapacity.MaxPredicateTokens"/>
    /// tokens, so this admits a lane whose recency tests fill one whole gate. A gate that would allocate past it is
    /// refused at compile, naming the lane or row and the limit.</summary>
    public const int MaxRecencySlots = Puck.State.RuleCapacity.MaxPredicateTokens;

    /// <summary>Compiles an action or shaping gate through the rule compiler, allocating one shared recency slot
    /// per authored recency test. The body's vocabulary resolves leaves; the rule compiler owns Boolean structure.</summary>
    /// <param name="owner">The lane or row the gate belongs to, as a refusal names it.</param>
    /// <param name="predicate">The authored gate, or null for always.</param>
    /// <param name="recencyFacts">The lane's recency facts.</param>
    /// <param name="recencyWindows">The lane's recency windows.</param>
    /// <param name="stateSlots">The action-state slots, absent for a shaping gate.</param>
    /// <param name="channels">The shaping gate's channel table, absent for an action trigger.</param>
    /// <returns>The compiled rule gate.</returns>
    /// <exception cref="InvalidOperationException">The gate would allocate more than <see cref="MaxRecencySlots"/>
    /// recency tests for its lane or table.</exception>
    public static CompiledGate CompileGate(string owner, ActionPredicate? predicate, List<ActionFact> recencyFacts,
        List<ulong> recencyWindows, IReadOnlyDictionary<string, int>? stateSlots = null, WorldChannelTable? channels = null) {
        return RuleCompiler.CompileGate(predicate, owner,
            new BodyGateContext(channels: channels, facts: recencyFacts, slots: stateSlots, windows: recencyWindows));
    }

    private sealed class BodyGateContext(List<ActionFact> facts, List<ulong> windows,
        IReadOnlyDictionary<string, int>? slots, WorldChannelTable? channels)
        : RuleCompileContext(null, GateCatalog, null, null, null, 0, GateVocabulary) {
        public List<ActionFact> Facts { get; } = facts;
        public List<ulong> Windows { get; } = windows;
        public IReadOnlyDictionary<string, int>? Slots { get; } = slots;
        public WorldChannelTable? Channels { get; } = channels;
    }
    private sealed class BodyPredicateFamily(Type type) : PredicateFamily {
        public override string Discriminator => type.Name;
        public override Type PredicateType => type;

        public override GateToken Compile(ActionPredicate predicate, string ruleName, RuleCompileContext context) {
            var body = ((BodyGateContext)context);
            ActionGateOperand operand;
            var comparison = ExpressionOp.NotEqual;
            var value = 0L;

            switch (predicate) {
                case WorldPredicate.Now now:
                    operand = new ActionGateOperand.Current(fact: ((int)now.Fact));
                    break;
                case WorldPredicate.Recently recently:
                    if (body.Facts.Count >= MaxRecencySlots) {
                        throw new InvalidOperationException(message: $"{ruleName} would allocate more than {MaxRecencySlots} recency tests, the limit for one lane or shaping table.");
                    }
                    operand = new ActionGateOperand.Recent(slot: body.Facts.Count);
                    body.Facts.Add(item: recently.Fact);
                    body.Windows.Add(item: DurationTicks(seconds: recently.WindowSeconds));
                    break;
                case WorldPredicate.Held held:
                    if (body.Channels is not { } channels) {
                        throw new InvalidOperationException(message: $"Predicate 'held' names channel '{held.Channel}', and this gate has no channel table to resolve it against.");
                    }
                    // A kit compiles once per input mapping, and a mapping carries only the channels its mode tuple
                    // offers: a declared channel it leaves out has no ordinal, and is never held under it.
                    operand = new ActionGateOperand.Held(channel: (channels.TryGetOrdinal(name: held.Channel, ordinal: out var channel)
                        ? channel
                        : -1));
                    break;
                case WorldPredicate.TimerElapsed elapsed:
                    operand = new ActionGateOperand.Elapsed(slot: ResolveState(name: elapsed.State, stateSlots: body.Slots));
                    break;
                case ActionPredicate.CompareState compare:
                    if (compare.Key is not null) {
                        throw new InvalidOperationException(message: $"Predicate 'compareState' on action state '{compare.State}' carries a 'key' — a per-body action-state slot is not keyed; 'key' addresses a world state row's cell and is legitimate only in a world rule.");
                    }
                    if ((compare.ComparandState is not null) || (compare.ComparandKey is not null)) {
                        throw new InvalidOperationException(message: $"Predicate 'compareState' on action state '{compare.State}' carries a 'comparandState'/'comparandKey' — a per-body action-state slot has no world state row to reference; a comparand row is legitimate only in a world rule.");
                    }
                    if ((compare.Text is not null) || (compare.Value is not { } constant) || !compare.Comparison.IsComparison()) {
                        throw new InvalidOperationException(message: $"Predicate 'compareState' on action state '{compare.State}' requires a numeric 'value' and a comparison.");
                    }
                    operand = new ActionGateOperand.Counter(slot: ResolveState(name: compare.State.Spelling, stateSlots: body.Slots));
                    comparison = compare.Comparison;
                    value = NumericLiteral.ToFixed(value: constant).Value;
                    break;
                default:
                    throw new InvalidOperationException(message: $"'{predicate.GetType().Name}' has no body-gate meaning.");
            }
            context.Needs.AddFact(fact: operand);
            return new GateToken(CompiledValueSource.FromOperand(operand: operand), comparison,
                CompiledValueSource.Constant(rawValue: value), operand.ValueKind, predicate.GetType().Name);
        }
    }
}

