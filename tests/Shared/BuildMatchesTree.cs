using System.Runtime.CompilerServices;

namespace Puck.Testing;

/// <summary>
/// Refuses a suite whose binaries were built from other sources than its checkout holds, before any law runs. A direct
/// <c>dotnet test --no-build</c> runs whatever the last build left, and a suite built at an older commit fails in ways that
/// look like real defects (a <c>MissingMethodException</c> from an assembly another build replaced). The build stamps every
/// test host with the tree it was built from (<c>Puck.SourceRevision</c> and <c>Puck.SourceTree</c>, build/SourceTreeStamp.cs);
/// this check reads the checkout holding the suite's own binaries and exits with <see cref="RefusedExitCode"/> on a
/// mismatch, naming both trees. A suite outside a checkout (a copied artifact, a <c>git archive</c> tree), one whose build
/// recorded no commit, or one where git cannot answer runs unchecked.
/// </summary>
internal static class BuildMatchesTree {
    /// <summary>The exit code of a refused run, distinct from every Microsoft.Testing.Platform exit code and from
    /// <see cref="SharedTestHost.RefusedExitCode"/>.</summary>
    public const int RefusedExitCode = 86;

    [ModuleInitializer]
    internal static void RefuseStaleBinaries() {
        if (AppContext.GetData(name: SourceTreeStamp.RevisionKey) is not string { Length: > 0 } revision) { return; }
        if (SourceTreeStamp.CheckoutAbove(start: AppContext.BaseDirectory) is not { } checkout) { return; }
        if (!SourceTreeStamp.TryRead(checkout: checkout, head: out var head, reason: out _, tree: out var tree)) { return; }

        var built = (AppContext.GetData(name: SourceTreeStamp.TreeKey) as string);

        if (SourceTreeStamp.Mismatch(builtRevision: revision, builtTree: built, head: head, tree: tree) is { } refusal) {
            Console.Error.WriteLine(value: $"Refused: {typeof(BuildMatchesTree).Assembly.GetName().Name}: {refusal}");
            Environment.Exit(exitCode: RefusedExitCode);
        }
    }
}
