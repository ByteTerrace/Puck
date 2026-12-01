namespace Puck;

/// <summary>
/// Marks a <c>static partial</c> class whose wire contract identity is derived from its source. The build
/// (<c>WireIdentityGenerator</c>) writes <c>public const ulong</c> <see cref="Member"/> on the class: a hash of the token
/// text of the source files that define the contract, mixed with <see cref="Domain"/>. Comments, whitespace, line endings and
/// paths are never read, so builds of one commit agree on every platform, and a change to the contract's code changes the
/// identity. Only the declaring assembly's own source is read; a contract that depends on another's folds that key in
/// with <see cref="Also"/>.
/// </summary>
/// <param name="member">The name of the constant to write.</param>
/// <param name="domain">The contract's name, which keeps two contracts' identities apart.</param>
[AttributeUsage(validOn: AttributeTargets.Class, AllowMultiple = false)]
public sealed class WireIdentityAttribute(string member, string domain) : Attribute {
    /// <summary>Gets the name of the constant to write.</summary>
    public string Member { get; } = member;
    /// <summary>Gets the contract's name.</summary>
    public string Domain { get; } = domain;
    /// <summary>Gets or sets whether every source file of the assembly defines the contract, instead of only the files
    /// that declare the class.</summary>
    public bool WholeAssembly { get; set; }
    /// <summary>Gets or sets a constant expression of another contract's key to fold into this one.</summary>
    public string? Also { get; set; }
}
