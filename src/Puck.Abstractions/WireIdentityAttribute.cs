namespace Puck;

/// <summary>
/// Marks a <c>static partial</c> class whose wire identity is derived from source. The build
/// (<c>WireIdentityGenerator</c>) writes <c>public const ulong</c> <see cref="Member"/> on the class: a hash of the token
/// text of every source file of the declaring assembly and of the recorded identity of every wire source it references (a
/// project that sets <c>PuckWireSource</c>), mixed with <see cref="Domain"/>. Comments, whitespace, line endings and paths
/// are never read, so builds of one commit agree on every platform, and a change to anything the wire carries changes the
/// identity.
/// </summary>
/// <param name="member">The name of the constant to write.</param>
/// <param name="domain">The contract's name, which keeps two contracts' identities apart.</param>
[AttributeUsage(validOn: AttributeTargets.Class, AllowMultiple = false)]
public sealed class WireIdentityAttribute(string member, string domain) : Attribute {
    /// <summary>Gets the name of the constant to write.</summary>
    public string Member { get; } = member;
    /// <summary>Gets the contract's name.</summary>
    public string Domain { get; } = domain;
}
