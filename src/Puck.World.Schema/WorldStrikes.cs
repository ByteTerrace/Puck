using Puck.State.Rules;

namespace Puck.World;

/// <summary>The spellings and bounds of strikes: the kit effect that starts one (<see cref="WorldEffect.Strike"/>), the
/// rule sweep over the tick's meetings (<c>forEach: strikes()</c>), its read (<c>strike(each, …)</c>) and its body
/// reference (<c>strike:striker</c>, <c>strike:struck</c>).</summary>
public static class WorldStrikes {
    /// <summary>The kit effect's <c>$type</c> discriminator.</summary>
    public const string EffectDiscriminator = "strike";
    /// <summary>The reserved channel a meeting's read is spelled with.</summary>
    public const string ReadChannel = "strike";
    /// <summary>The body-reference kind naming a party to the bound meeting.</summary>
    public const string BodyReference = "strike";

    /// <summary>Returns the most meetings one tick of a population reports: every striker meeting every other body,
    /// saturating at the largest count a sweep binds.</summary>
    /// <param name="bodies">The population's capacity.</param>
    /// <returns>The count, at least zero.</returns>
    public static int MaximumPerTick(int bodies) => ((bodies <= 1) ? 0 : (int)Math.Min(val1: (((long)bodies) * (bodies - 1)), val2: int.MaxValue));

    /// <summary>Returns whether some kit in a document strikes with a name: a kit's action starts a strike of it, or a
    /// rigid kit flies with it (<see cref="WorldRigid.Strike"/>).</summary>
    /// <param name="definition">The document.</param>
    /// <param name="name">The strike's name.</param>
    /// <returns><see langword="true"/> when a <see cref="WorldEffect.Strike"/> of that name appears in a kit's action or
    /// a rigid kit's strike carries it.</returns>
    public static bool Declares(WorldDefinition definition, string name) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        foreach (var kit in definition.Kits) {
            if (string.Equals(a: kit.Rigid?.Strike?.Name, b: name, comparisonType: StringComparison.Ordinal)) { return true; }
            foreach (var spec in kit.Actions.Values) {
                if (Starts(effects: spec.OnRelease?.Effects, name: name)) { return true; }
                foreach (var press in (spec.OnPress ?? [])) {
                    if (Starts(effects: press.Effects, name: name)) { return true; }
                }
                foreach (var fact in (spec.OnFact ?? [])) {
                    if (Starts(effects: fact.Effects, name: name)) { return true; }
                }
            }
        }
        return false;

        static bool Starts(IReadOnlyList<ActionEffect>? effects, string name) {
            if (effects is null) { return false; }
            foreach (var effect in effects) {
                if ((effect is WorldEffect.Strike strike) && string.Equals(a: strike.Name, b: name, comparisonType: StringComparison.Ordinal)) { return true; }
            }
            return false;
        }
    }
}
/// <summary>Which party to a strike meeting a <c>strike:</c> body reference names.</summary>
public enum StrikeParty : byte {
    /// <summary>The body whose strike met, or the body that threw a flying one.</summary>
    Striker,
    /// <summary>The body the strike met.</summary>
    Struck,
    /// <summary>The body that met: the striker for a kit's strike, the flying body for a thrown one.</summary>
    Body,
}
/// <summary>The authority's view of the tick's strike meetings: what a rule sweeping <c>forEach: strikes()</c> binds and
/// what <c>strike(each, …)</c> reads.</summary>
public interface IWorldStrikes : IFacet {
    /// <summary>Appends one key per meeting the tick's strike stage took, in their total order: by striker's body index,
    /// then strike name, then struck body's index.</summary>
    /// <param name="into">The list the keys are appended to.</param>
    void CollectStrikes(List<CellKey> into);
    /// <summary>Returns the identity of the meeting a key names this tick: a fresh value every tick, since a meeting
    /// lives for the one tick that took it.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The generation.</returns>
    long StrikeGeneration(CellKey key);
}
/// <summary>A compiled <c>forEach: strikes()</c> sweep: one binding of <c>$each</c> per strike meeting the tick's strike
/// stage took, before any rule wrote, keyed by the meeting's place in the tick's total order.</summary>
/// <param name="Bodies">The population's capacity, whose strikers times other bodies bound the meetings.</param>
public sealed record WorldStrikeIteration(int Bodies) : RuleIteration(WorldStrikes.MaximumPerTick(bodies: Bodies)) {
    /// <summary>The reserved channel the sweep's spelling <c>strikes()</c> parses to.</summary>
    public const string Channel = "strikes";

    /// <inheritdoc/>
    public override void Collect(IEffectHost host, List<CellKey> into) => ((IWorldStrikes)host).CollectStrikes(into: into);
    /// <inheritdoc/>
    public override long Generation(IEffectHost host, CellKey key) => ((IWorldStrikes)host).StrikeGeneration(key: key);
    /// <inheritdoc/>
    public override bool BindsEvents => true;
}
/// <summary>What <c>strike(each, …)</c> reads of the meeting a <see cref="WorldStrikeIteration"/> bound.</summary>
public enum StrikeFacet : byte {
    /// <summary>The striker's body index: the body whose strike met, or the body that threw a flying one.</summary>
    Striker,
    /// <summary>The struck body's index.</summary>
    Struck,
    /// <summary>The index of the body that met: the striker for a kit's strike, the flying body for a thrown one.</summary>
    Body,
    /// <summary><c>1</c> when the meeting's strike carries the read's name, <c>0</c> otherwise.</summary>
    Name,
    /// <summary>The authority tick the meeting happened in.</summary>
    Tick,
    /// <summary>The fraction of that tick at the first touch, in <c>[0, 1]</c>.</summary>
    Time,
    /// <summary>The signed angle, in degrees, from the struck body's facing to where it was met, about its up: zero from
    /// the front, positive from its left, 180 from behind.</summary>
    Angle,
    /// <summary>The strike's speed relative to the struck body at the touch, in metres a second.</summary>
    Speed,
}
/// <summary>One facet of the strike meeting a <c>forEach: strikes()</c> sweep bound to <c>$each</c>.</summary>
public sealed class StrikeOperand : WorldOperandFact {
    /// <summary>Initializes a new instance of the <see cref="StrikeOperand"/> class.</summary>
    /// <param name="facet">The facet read.</param>
    /// <param name="name">The strike name a <see cref="StrikeFacet.Name"/> read tests, or <see langword="null"/> for any
    /// other facet.</param>
    /// <exception cref="ArgumentException"><paramref name="facet"/> is <see cref="StrikeFacet.Name"/> and
    /// <paramref name="name"/> is <see langword="null"/>.</exception>
    public StrikeOperand(StrikeFacet facet, string? name = null) : base((facet is StrikeFacet.Time or StrikeFacet.Angle or StrikeFacet.Speed) ? CellKind.Fixed : CellKind.Int) {
        if ((facet == StrikeFacet.Name) && (name is null)) {
            throw new ArgumentException(message: "A name read names the strike it tests.", paramName: nameof(name));
        }

        Facet = facet;
        Name = name;
    }

    /// <summary>Gets the facet read.</summary>
    public StrikeFacet Facet { get; }
    /// <summary>Gets the strike name a <see cref="StrikeFacet.Name"/> read tests, or <see langword="null"/>.</summary>
    public string? Name { get; }
}
