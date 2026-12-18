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
        var product = Compile(path: directory.PathOf(name: "root.puck"));
        bool? alive = null;
        long? bytes = null;
        var runner = new FakeRunner(build: new GateStepResult(ExitCode: 1, Output: "stop after planning")) {
            Executing = step => {
                alive ??= product.TryGetTarget(target: out _);
                bytes ??= WorldCompileSession.Shared.HeldDocumentBytes;
            },
        };

        _ = Gate(branches, runner, directory);
        Assert.False(condition: alive, userMessage: $"first child still sees the planning product, {bytes} document bytes");
        Assert.Equal(actual: bytes, expected: 0L);
    }

    // No collection in the observer. A process waiting on its children may never cause one.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<object> Compile(string path) {
        File.WriteAllText(contents: "schema: \"puck.world.definition.v1\"\nhost { width: 1 }\n", path: path);
        var session = WorldCompileSession.Shared;

        Assert.True(condition: session.TryCompile(path, out var product, out _));
        Assert.True(condition: (session.ScopeProductsToPass || (session.HeldDocumentBytes > 0)));
        return new(target: product!);
    }
}
