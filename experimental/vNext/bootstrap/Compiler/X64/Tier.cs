using System.Runtime.Intrinsics.X86;
using Puck.Formats;

namespace Puck.Compiler.X64;

/// <summary>A target processor: what code may use there beyond ISA 1, and what pays there (<c>spec/abi.md</c> §1).</summary>
/// <param name="Isa">The instruction set of images made for this target (<see cref="Formats.Isa"/>).</param>
/// <param name="Scatters">
/// Whether <c>pdep</c> and <c>pext</c> are used. ISA 1 has them, but the processors it is made for (Zen 1 and Zen 2) run them in microcode, so
/// there a deposit or an extract becomes plain operations (<see cref="Rows.Deposited"/>). Every processor of the upper target runs them in one µop.
/// </param>
/// <param name="Tables">Whether any bitwise function of three vectors is one instruction (<c>vpternlog</c>, <see cref="Rows.Finished"/>).</param>
/// <param name="Width">The most bytes that one vector operation takes: 32, or 64 where the emitter has the forms for it.</param>
public sealed record Tier(uint Isa, bool Scatters, bool Tables, int Width) {
    /// <summary>The baseline target: every processor that Puck runs on, tuned for Zen 2.</summary>
    public static readonly Tier Low = new(Formats.Isa.Low, Scatters: false, Tables: false, Width: 32);
    /// <summary>The upper target: processors with AVX-512 and the instructions beside it, tuned for Zen 4.</summary>
    /// <remarks>Its registers hold 64 bytes. The emitter has few forms with an EVEX prefix, so vectors stay at 32 here too.</remarks>
    public static readonly Tier Upper = new(Formats.Isa.Upper, Scatters: true, Tables: true, Width: 32);

    /// <summary>Whether this process can run code for <see cref="Upper"/>. The launcher asks the same (<c>src/std/cpu.puck</c>), and the law stub/ends compares the two.</summary>
    /// <remarks>.NET says that it supports VBMI only where F, BW, CD, DQ and VL are there and the system saves the registers. The rest are IFMA, VBMI2, GFNI and VPCLMULQDQ.</remarks>
    public static bool UpperRuns { get; } = Avx512Vbmi.VL.IsSupported && X86Base.CpuId(7, 0) is var (_, ebx, ecx, _) && (ebx >> 21 & 1) == 1 && (ecx >> 6 & ecx >> 8 & ecx >> 10 & 1) == 1;
}

/// <summary>
/// A target as the passes ask for it. A function for which nothing was asked has the same code at both targets, so it is made once.
/// </summary>
public sealed class Asking(Tier tier) {
    /// <summary>Whether a pass asked something that the targets answer differently.</summary>
    public bool Asked { get; private set; }

    /// <summary>Whether that was more than <see cref="Tables"/>, which only the last pass asks for: then the two targets part before it.</summary>
    public bool Early { get; private set; }

    /// <summary><see cref="Tier.Scatters"/>. Ask only where the function deposits or extracts.</summary>
    public bool Scatters => Answer(t => t.Scatters, true);

    /// <summary><see cref="Tier.Tables"/>. Ask only where a function would be other code with them.</summary>
    public bool Tables => Answer(t => t.Tables, false);

    /// <summary><see cref="Tier.Width"/>. Ask only where a loop is to run in lanes. A vector of <c>Width</c> bytes holds <c>Width / size</c> elements.</summary>
    public int Width => Answer(t => t.Width, true);

    T Answer<T>(Func<Tier, T> of, bool early) where T : IEquatable<T> {
        var apart = !of(Tier.Low).Equals(of(Tier.Upper));
        Asked |= apart;
        Early |= apart && early;
        return of(tier);
    }
}

/// <summary>One thing for each target. The two are the same object where nothing depended on the target.</summary>
public sealed record Tiered<T>(T Low, T Upper) where T : class {
    public Tiered(T both) : this(both, both) { }

    /// <summary>Whether both targets share one object.</summary>
    public bool Alike => ReferenceEquals(Low, Upper);
}
