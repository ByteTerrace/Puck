namespace Puck.Abstractions;

/// <summary>
/// Marks infrastructure that carries, schedules, counts or caches a derivation without deciding its result.
/// A code identity walk keeps references to this type but does not follow its implementation or nested types.
/// Pass any result-producing callbacks from the caller so the walk can see them.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class CodeIdentityBoundaryAttribute : Attribute;
