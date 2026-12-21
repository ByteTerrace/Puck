namespace Puck.Compiler.X64;

/// <summary>
/// Processor tiers beyond ISA 1 (<c>spec/abi.md</c> §1). The baseline target (Zen 1 and Zen 2) runs <c>pdep</c> and <c>pext</c>
/// in microcode, so constant-mask deposits and extracts lower to plain operations (<see cref="Deposits"/>). The upper target (Zen 4) executes them in one cycle.
/// </summary>
public enum Tier { Low, Upper }
