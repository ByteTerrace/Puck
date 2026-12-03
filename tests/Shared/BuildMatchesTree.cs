namespace Puck.Testing;

/// <summary>
/// Refuses a suite whose binaries were built from other sources than its checkout holds, before any law runs. A direct
/// <c>dotnet test --no-build</c> runs whatever the last build left, and a suite built at an older commit fails in ways that
/// look like real defects (a <c>MissingMethodException</c> from an assembly another build replaced). The build stamps every
/// test host with the tree it was built from (<c>Puck.SourceRevision</c> and <c>Puck.SourceTree</c>, build/SourceTreeStamp.cs);
/// this check reads the checkout holding the suite's own binaries, and <see cref="TestHostAdmission"/> exits with
/// <see cref="RefusedExitCode"/> on a mismatch, naming both trees. A suite outside a checkout (a copied artifact, a
/// <c>git archive</c> tree), one whose build recorded no commit, or one where git cannot answer runs unchecked.
/// </summary>
internal static class BuildMatchesTree {
    /// <summary>The exit code of a refused run, distinct from every Microsoft.Testing.Platform exit code and from
    /// <see cref="SharedTestHost.RefusedExitCode"/>.</summary>
    public const int RefusedExitCode = 86;

    /// <summary>Returns why this suite's binaries are not its checkout's code, or <see langword="null"/> when they are or
    /// the check cannot answer.</summary>
    /// <returns>The refusal, naming the built tree and the checkout's, or <see langword="null"/>.</returns>
    public static string? Refusal() {
        if (AppContext.GetData(name: SourceTreeStamp.RevisionKey) is not string { Length: > 0 } revision) { return null; }
        if (SourceTreeStamp.CheckoutAbove(start: AppContext.BaseDirectory) is not { } checkout) { return null; }
        if (!SourceTreeStamp.TryRead(checkout: checkout, head: out var head, reason: out _, tree: out var tree)) { return null; }

        return SourceTreeStamp.Mismatch(builtRevision: revision, builtTree: (AppContext.GetData(name: SourceTreeStamp.TreeKey) as string), head: head, tree: tree);
    }
}
