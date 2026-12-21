using Puck.Formats;

namespace Puck.Compiler.X64;

/// <summary>A target processor: what code may use there beyond ISA 1, and what pays there (<c>spec/abi.md</c> §1).</summary>
/// <param name="Isa">The instruction set of images made for this target (<see cref="Formats.Isa"/>).</param>
/// <param name="Scatters">
/// Whether <c>pdep</c> and <c>pext</c> are used. ISA 1 has them, but the processors it is made for (Zen 1 and Zen 2) run them in microcode, so
/// there a deposit or an extract becomes plain operations (<see cref="Deposits"/>). Every processor of the upper target runs them in one µop.
/// </param>
public sealed record Tier(uint Isa, bool Scatters) {
    /// <summary>The baseline target: every processor that Puck runs on, tuned for Zen 2.</summary>
    public static readonly Tier Low = new(Formats.Isa.Low, Scatters: false);
    /// <summary>The upper target: processors with AVX-512 and the instructions beside it, tuned for Zen 4.</summary>
    public static readonly Tier Upper = new(Formats.Isa.Upper, Scatters: true);
}

/// <summary>
/// A target as the passes ask for it. A function for which nothing was asked has the same code at both targets, so it is made once.
/// </summary>
public sealed class Asking(Tier tier) {
    /// <summary>Whether a pass asked something that the targets answer differently.</summary>
    public bool Asked { get; private set; }

    /// <summary><see cref="Tier.Scatters"/>. Ask only where the function deposits or extracts.</summary>
    public bool Scatters {
        get {
            Asked = true;
            return tier.Scatters;
        }
    }
}

/// <summary>One thing for each target. The two are the same object where nothing depended on the target.</summary>
public sealed record Tiered<T>(T Low, T Upper) where T : class {
    public Tiered(T both) : this(both, both) { }

    /// <summary>Whether both targets share one object.</summary>
    public bool Alike => ReferenceEquals(Low, Upper);
}
