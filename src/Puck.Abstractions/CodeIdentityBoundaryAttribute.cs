namespace Puck.Abstractions;

/// <summary>
/// Marks infrastructure that carries, schedules, counts or caches a derivation without deciding its result.
/// A scheduler boundary decides when work runs. The caller supplies result-producing callbacks and checks whether
/// their work is still current. The code identity shadow walk checks the dependencies excluded by this mark.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class CodeIdentityBoundaryAttribute : Attribute;
