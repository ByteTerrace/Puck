using System.Runtime.CompilerServices;
using Puck.Testing;
using Puck.World.Transpiler;
using Xunit;

namespace Puck.Cli.Gate.Tests;

[CollectionDefinition(DisableParallelization = true)]
public sealed class GateMemoryCollection;

[Collection(typeof(GateMemoryCollection))]
public sealed class GateMemoryLawTests : GateRunLaws {
    [Fact]
    public void TheFirstChildStartsWithoutThePlanningCompiles() {
        using var branches = new Branches();
        using var directory = new TemporaryDirectory(prefix: "puck-gate-memory-");
        var product = Compile(directory.PathOf("root.puck"));
        bool? alive = null;
        long? bytes = null;
        var runner = new FakeRunner(new GateStepResult(1, "stop after planning")) {
            Executing = step => {
                alive ??= product.TryGetTarget(out _);
                bytes ??= WorldCompileSession.Shared.HeldDocumentBytes;
            },
        };

        _ = Gate(branches, runner, directory);
        Assert.False(alive, $"first child still sees the planning product, {bytes} document bytes");
        Assert.Equal(0L, bytes);
    }

    // No collection in the observer. A process waiting on its children may never cause one.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<object> Compile(string path) {
        File.WriteAllText(path, "schema: \"puck.world.definition.v1\"\nhost { width: 1 }\n");
        var session = WorldCompileSession.Shared;
        Assert.True(session.TryCompile(path, out var product, out _));
        Assert.True(session.ScopeProductsToPass || session.HeldDocumentBytes > 0);
        return new(product!);
    }
}
