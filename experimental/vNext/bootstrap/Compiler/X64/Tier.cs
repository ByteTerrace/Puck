namespace Puck.Compiler.X64;

/// <summary>
/// The processors code is made for, beyond what ISA 1 requires (<c>spec/abi.md</c> §1). The low end (Zen 1 and 2) runs <c>pdep</c> and <c>pext</c>
/// in microcode, so a deposit or extract under a constant mask becomes plain operations (<see cref="Deposits"/>). The upper end runs them in a cycle.
/// </summary>
public enum Tier { Low, Upper }
