using Puck.Abstractions.Memory;
using Puck.Commands;
using Puck.Maths;
using Puck.Physics;
using Puck.Physics.Navigation;
using Puck.World.Protocol;
using Puck.World.Server;
using Puck.World.Transpiler;
using Xunit;

namespace Puck.World.Games.Tests;

[Collection(name: DocumentCompositionCollection.Name)]
public sealed class ConstructionInstallLawTests {
    private static WorldDefinition Lab() {
        var path = RepositoryPaths.Resolve(relativePath: "worlds/debug/labs/construction.puck");
        var cache = WorldCompileSession.Shared;
        var catalog = TestMachines.Catalog();
        Assert.True(cache.TryCompile(compiled: out var compiled, failure: out var failure, path: path),
            failure?.Diagnostics.FormatReport(filePath: path));
        Assert.True(cache.TryLoadForAdmission(admission: out var admission, catalog: catalog,
            catalogFingerprint: catalog.CompositionFingerprint, document: compiled!.Document!, path: path,
            reason: out var reason, sourceCompilation: compiled), reason);
        var source = admission!.Definition;
        return source with {
            CollisionRaw = source.Collision with {
                Requirements = [WorldContactRequirement.SmoothUnionContact], GridCellSize = 0.25f,
            },
        };
    }

    private static FixedQ4816 Q(double value) => FixedQ4816.FromDouble(value);
    private static FixedVector3 V(double x, double y, double z) => new(Q(x), Q(y), Q(z));

    private static NavigationRuntime Bake(WorldSolidField field, NavigationRuntime? previous) {
        var row = new NavigationDomainInput(
            Name: "construction", Kind: NavigationKind.Volume, Origin: V(-11, 0.35, -2.5),
            CellSize: Q(0.5), Width: 44, Depth: 6, Layers: 1, Connectivity: NavigationConnectivity.Full,
            ProbeUp: default, ProbeDown: default, AgentRadius: Q(0.15), AgentHeight: default,
            MaxStepHeight: default, MaximumSlopeRise: default, ArrivalDistance: Q(0.5),
            MaxExpandedNodes: 264, MaxPathNodes: 264, Medium: null, Shared: false);
        var result = new NavigationRuntime([row], field.StaticField, null, new NavigationCapacity(
            MaxMediumSegmentSubdivisions: 32, GoalFieldBytes: 1L << 20), previous);
        result.BeginBakes();
        Assert.True(result.IsBaked);
        return result;
    }

    [Theory]
    [InlineData("dig-front")]
    [InlineData("dig-back")]
    [InlineData("build-plate")]
    public void RouteEditsKeepTheirOwnersAndMatchColdContactAndEveryNavigationEdge(string route) {
        using var fixture = Fixtures.FreshServer(definition: Lab());
        var server = fixture.Server;
        var owner = fixture.JoinSeat();
        fixture.Step();
        var population = server.Population.Revision;
        var input = server.Input.ConfigurationRevision;
        var field = Assert.IsType<WorldSolidField>(server.SolidField);
        var baked = Bake(field, null);
        if (route == "build-plate") {
            Place("tile", "build-plate", "deck", [4, 0, 1]);
            Place("post", "law-tile", "top", null);
            Place("panel", "build-plate", "deck", [5, 0, 1], 1);
            Undo();
            Undo(true);
            Undo();
            Undo();
            Undo();
        } else {
            // Both faces place the centre of the passage brush one depth
            // beyond the wall face, at the same quarter-metre lattice cell.
            var side = route == "dig-front" ? 1 : -1;
            Stroke(side, false);
            Stroke(-side, true);
            Undo();
            Undo();
        }

        void Stroke(int side, bool fill) {
            var dig = WorldDefinitionRows.FindCreation(server.Definition.Creations, "dig-wall")!.Dig!;
            var brush = dig.Brushes.Single(row => row.Name == "passage");
            var cell = new int[] { 0, (int)Math.Round(1 / dig.Quantum),
                (int)Math.Round(side * (0.25 - brush.Depth) / dig.Quantum) };
            server.EnqueueMutation(new WorldMutation.Stroke(Principal.Console, "dig-wall",
                new WorldStroke(fill, cell, dig.Brushes.ToList().IndexOf(brush))));
            Compare();
        }

        void Place(string module, string parent, string socket, int[]? cell, int turn = 0) {
            var row = WorldDefinitionRows.FindPlacement(server.Definition.Placements, "block-" + module)!;
            server.EnqueueMutation(new WorldMutation.Attach(Principal.Console, row with {
                Id = "law-" + module, Parent = parent, Mount = new WorldPlacementMount(socket, "base", cell, turn),
            }));
            Compare();
        }

        void Undo(bool redo = false) {
            server.EnqueueUndo(count: 1, principal: Principal.Console, redo: redo);
            Compare();
        }

        void Compare() {
            fixture.Step();
            Assert.Equal(population, server.Population.Revision);
            Assert.Same(owner, server.Population.EntryBody(0));
            Assert.Equal(input, server.Input.ConfigurationRevision);
            var next = Assert.IsType<WorldSolidField>(server.SolidField);
            Assert.NotSame(field, next);
            Assert.True(next.ReusedEmissions > 0, $"held={field.EmissionCount}, current={next.EmissionCount}, linked instructions={next.ReusedInstructions}");
            Assert.True(((IRegionalContactField)next.StaticField).TryDifference(field.StaticField, out var change));
            Assert.False(change.IsEmpty || change.IsEverywhere);
            Assert.True(WorldSolidField.TryBuild(server.Definition, out var fresh, out var reason), reason);
            Assert.Equal(fresh!.Census, next.Census);
            var cold = Bake(fresh, null);
            var partial = Bake(next, baked);
            Assert.Equal(1, partial.RebakedDomainCount);
            Assert.Equal(partial.BakeWork.Occupancies, partial.BakeWork.Cells);
            Assert.InRange(partial.BakeWork.Cells, 1, cold.BakeWork.Cells - 1);
            Assert.True(next.ReusedInstructions > 0);
            ReadOnlySpan<int> offsets = [1, 43, 44, 45];
            for (var cell = 0; cell < cold.CellCount; cell++) {
                Assert.Equal(cold[0].Position(cell), partial[0].Position(cell));
                Assert.Equal(cold[0].IsWalkable(cell), partial[0].IsWalkable(cell));
                foreach (var offset in offsets) {
                    if (cell + offset >= cold.CellCount) { continue; }
                    Assert.Equal(cold[0].IsTraversableEdge(cell, cell + offset), partial[0].IsTraversableEdge(cell, cell + offset));
                }
                var start = cold[0].Position(cell) + V(0, 3, 0);
                Assert.Equal(fresh.TryNearestSurfaceAlongDirection(start, -FixedVector3.UnitY, Q(6), default, out var a, ScratchContext.OfThread),
                    next.TryNearestSurfaceAlongDirection(start, -FixedVector3.UnitY, Q(6), default, out var b, ScratchContext.OfThread));
                Assert.Equal(a, b);
            }
            field = next;
            baked = partial;
        }
    }
}
