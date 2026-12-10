using System.Globalization;
using Puck.Maths;
using Puck.Physics.Motion;

namespace Puck.World;

/// <summary>The counter registers one document's kit and look selectors, its looks' attachment choices and its
/// <c>bodies.scale</c> name, each resolved once to its slot in the register file, or -1 when nothing names one or it is
/// not a declared counter (the only kind any of them admits).</summary>
/// <param name="KitSelect">The kit assignment's selectors' registers, one a selector in its assignment's order.</param>
/// <param name="LookSelect">The look assignment's selectors' registers, one a selector in its assignment's order.</param>
/// <param name="Scale">The register <c>bodies.scale</c> names.</param>
/// <param name="LocalTimeRate">The counter supplying local engine ticks per authority tick.</param>
/// <param name="Wear">Every register a look's attachment choice reads (<see cref="WorldLookAttachmentPlan.RegisterSlots"/>),
/// each once.</param>
public sealed record BodyRegisterPlan(int[] KitSelect, int[] LookSelect, int Scale, int LocalTimeRate = -1, int[]? Wear = null) {
    /// <summary>Gets every register the plan watches: the scale, each selector's and each attachment choice's, -1
    /// entries included.</summary>
    public int[] Watched { get; } = [Scale, .. KitSelect, .. LookSelect, .. (Wear ?? [])];
    /// <summary>Gets whether either assignment carries a selector or a look carries an attachment choice: whether a
    /// register can move what a body wears.</summary>
    public bool Selecting => ((KitSelect.Length > 0) || (LookSelect.Length > 0) || (Wear is { Length: > 0 }));
}
/// <summary>The one definition of what reading a body's named action-state slot answers, shared by a world rule's
/// <see cref="WorldRuleFacts.BodyStatePrefix"/> read and a look's render lane: which slot a name resolves to, and the
/// number a stored slot presents.</summary>
/// <remarks>A slot is declared in <c>state.body</c> or <c>state.identity</c>; both lists form one register file, body
/// slots first, every name unique across the two. Every read answers a <see cref="CellKind.Fixed"/> number: a counter
/// its value, a timer its remaining time in seconds (whole engine ticks divided by
/// <see cref="FixedTickConversion.TicksPerSecond"/>, rounded down), so a rule or a lane compares a timer against the
/// seconds it was authored in.</remarks>
public static class WorldBodyStateReads {
    /// <summary>The reserved channel's name, without the prefix: <c>bodyState(each, fuel)</c> in <c>.puck</c>.</summary>
    public const string ChannelName = "bodyState";
    /// <summary>The prefix of the row name a presentation binding reads a body-state slot through:
    /// <c>$bodyState:&lt;slot&gt;</c>, keyed by the body's decimal index or <see cref="StateBinding.BodyKey"/>. A
    /// reserved prefix, so no authored row shares it.</summary>
    public const string RowPrefix = "$bodyState:";

    /// <summary>Returns the presentation row a body-state slot is read through.</summary>
    /// <param name="slot">The slot's name.</param>
    /// <returns>The row <see cref="RowPrefix"/> and the name spell, which a binding keys by the body.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="slot"/> is <see langword="null"/>.</exception>
    public static string BindingRow(string slot) {
        ArgumentNullException.ThrowIfNull(argument: slot);

        return string.Concat(
            str0: RowPrefix,
            str1: slot
        );
    }
    private static readonly WorldDocumentDerivedTable<BodyRegisterPlan> Plans = new();

    /// <summary>Gets the registers a document's body population, kit assignment and look assignment name, resolved once
    /// per document: the one resolution every per-tick consumer reads instead of scanning the register file by name.</summary>
    /// <param name="definition">The world.</param>
    /// <returns>The document's plan.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static BodyRegisterPlan PlanFor(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return Plans.GetValue(
            derive: static document => new BodyRegisterPlan(
                KitSelect: SelectorSlots(definition: document, selectors: document.Assignment.Selectors),
                LookSelect: SelectorSlots(definition: document, selectors: document.LookAssignment.Selectors),
                LocalTimeRate: CounterSlot(definition: document, name: document.Population.LocalTimeRate),
                Scale: CounterSlot(definition: document, name: document.Population.Scale),
                Wear: WearSlots(definition: document)
            ),
            definition: definition
        );
    }
    // Every register a look's attachment choice reads, each once, in look and choice order.
    private static int[] WearSlots(WorldDefinition definition) {
        var slots = new List<int>();

        for (var look = 0; (look < definition.Looks.Count); look++) {
            if (WorldLookAttachments.PlanAt(definition: definition, lookIndex: look) is not { } plan) { continue; }
            foreach (var slot in plan.RegisterSlots) {
                if ((slot >= 0) && !slots.Contains(item: slot)) { slots.Add(item: slot); }
            }
        }

        return [.. slots];
    }
    private static int[] SelectorSlots(WorldDefinition definition, IReadOnlyList<WorldRowSelector> selectors) {
        var slots = new int[selectors.Count];

        for (var index = 0; (index < slots.Length); index++) {
            slots[index] = CounterSlot(definition: definition, name: selectors[index].BodyState);
        }

        return slots;
    }
    private static int CounterSlot(WorldDefinition definition, string? name) => (((name is not null) &&
        TryResolveSlot(definition: definition, kind: out var kind, name: name, slot: out var slot) &&
        (kind == ActionStateKind.Counter)) ? slot : -1);
    /// <summary>Resolves a declared slot by name.</summary>
    /// <param name="definition">The world.</param>
    /// <param name="name">The slot's name.</param>
    /// <param name="slot">The slot's index in the register file (body slots, then identity slots).</param>
    /// <param name="kind">Whether the slot is a counter or a timer.</param>
    /// <returns><see langword="true"/> when the definition declares the slot.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> or <paramref name="name"/> is
    /// <see langword="null"/>.</exception>
    public static bool TryResolveSlot(WorldDefinition definition, string name, out int slot, out ActionStateKind kind) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: name);

        var bodyState = definition.BodyState;
        var identityState = definition.IdentityState;

        for (var index = 0; (index < (bodyState.Count + identityState.Count)); index++) {
            var declared = ((index < bodyState.Count)
                ? bodyState[index]
                : identityState[(index - bodyState.Count)]
            );

            if (string.Equals(
                a: declared.Name,
                b: name,
                comparisonType: StringComparison.Ordinal
            )) {
                slot = index;
                kind = declared.Kind;

                return true;
            }
        }

        slot = -1;
        kind = default;

        return false;
    }
    /// <summary>Returns what a declared counter register's values are bounded by, in raw <see cref="FixedQ4816"/>
    /// bits.</summary>
    /// <param name="definition">The world.</param>
    /// <param name="slot">The slot's index in the register file (body slots, then identity slots).</param>
    /// <param name="keeps">The values a write keeps exactly as written: the declared envelope's set or range, or
    /// unbounded for a register declaring none. A value outside it is clamped to the range, or replaced by the
    /// initial value for a set.</param>
    /// <param name="reads">The values a read can answer: <paramref name="keeps"/>, the initial value a body is born
    /// with, and the zero a reference resolving to no live body reads. It holds for values written through the
    /// envelope, which every body, rule and crossing write is; an operator's raw write of the lane row is not.</param>
    /// <returns><see langword="true"/> when <paramref name="slot"/> is a declared counter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static bool TryCounterBounds(WorldDefinition definition, int slot, out Puck.State.Rules.ValueBounds keeps, out Puck.State.Rules.ValueBounds reads) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        var bodyState = definition.BodyState;
        var identityState = definition.IdentityState;

        keeps = default;
        reads = default;
        if ((slot < 0) || (slot >= (bodyState.Count + identityState.Count))) {
            return false;
        }

        var declared = ((slot < bodyState.Count) ? bodyState[slot] : identityState[(slot - bodyState.Count)]);

        if (declared.Kind != ActionStateKind.Counter) {
            return false;
        }

        keeps = (FixedWorldKit.CompileEnvelope(state: declared) switch {
            null => Puck.State.Rules.ValueBounds.Unbounded,
            { Values: { } values } => Puck.State.Rules.ValueBounds.Exactly(values: values),
            var range => Puck.State.Rules.ValueBounds.Between(lower: range.Minimum, upper: range.Maximum),
        });
        reads = keeps.With(raw: FixedQ4816.FromDouble(value: declared.Initial).Value).With(raw: 0L);

        return true;
    }
    /// <summary>Returns the number a stored slot presents, as raw <see cref="FixedQ4816"/> bits.</summary>
    /// <param name="kind">The slot's kind.</param>
    /// <param name="raw">The stored value: a counter's raw bits, or a timer's remaining engine ticks.</param>
    /// <returns>A counter's raw bits unchanged, or a timer's remaining seconds rounded to nearest with ties to even
    /// (<see cref="FixedTickConversion.SecondsOf"/>); a negative tick count presents as zero.</returns>
    public static long Presented(ActionStateKind kind, long raw) => ((kind == ActionStateKind.Counter)
        ? raw
        : FixedTickConversion.SecondsOf(
            ratePerSecond: FixedTickConversion.TicksPerSecond,
            ticks: ((ulong)Math.Max(
                val1: 0L,
                val2: raw
            ))
        ).Value
    );
    /// <summary>Reads a render lane's state operand as a body-state binding: <c>bodyState($body, slot)</c> reads the
    /// wearing body's slot, <c>bodyState(body, n, slot)</c> body <c>n</c>'s.</summary>
    /// <param name="name">The operand's name.</param>
    /// <param name="key">The operand's key, which a body-state read never carries.</param>
    /// <param name="binding">The presentation binding: the row <see cref="RowPrefix"/> and the slot name, keyed by the
    /// body.</param>
    /// <returns><see langword="true"/> when the operand is a well-formed body-state read.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public static bool TryBinding(StateChannelRef name, StateChannelRef? key, out StateBinding binding) {
        ArgumentNullException.ThrowIfNull(argument: name);

        binding = default;

        if (
            (key is not null) ||
            (name.Call is not { Channel: ChannelName } call)
        ) {
            return false;
        }

        var texts = call.Texts();
        string body;

        if (
            (texts.Length == 2) &&
            string.Equals(
                a: texts[0],
                b: StateBinding.BodyKey,
                comparisonType: StringComparison.Ordinal
            )
        ) {
            body = StateBinding.BodyKey;
        } else if (
            (texts.Length == 3) &&
            string.Equals(
                a: texts[0],
                b: "body",
                comparisonType: StringComparison.Ordinal
            ) &&
            int.TryParse(
                provider: CultureInfo.InvariantCulture,
                result: out var index,
                s: texts[1],
                style: NumberStyles.None
            )
        ) {
            body = index.ToString(provider: CultureInfo.InvariantCulture);
        } else {
            return false;
        }

        binding = new StateBinding(
            Key: body,
            Row: $"{RowPrefix}{texts[^1]}",
            Target: false
        );

        return true;
    }
}
