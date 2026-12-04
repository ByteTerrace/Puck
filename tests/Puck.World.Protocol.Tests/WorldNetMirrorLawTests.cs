using System.Numerics;
using Puck.Maths;
using Puck.World.Client;
using Xunit;

namespace Puck.World.Protocol.Tests;

/// <summary>Laws for <see cref="WorldNetMirror"/>: a net at rest reads the same node offsets at every interpolation
/// fraction, so a still frame publishes no new offsets to the renderer, and a node that moved between ticks is read
/// between its two offsets.</summary>
public sealed class WorldNetMirrorLawTests {
    private static WorldNetNode Node(int node, Vector3 offset) => new(Node: node, Offset: FixedVector3.FromVector3(value: offset), Placement: "net");

    [Fact]
    public void ANetAtRestReadsTheSameOffsetsAtEveryFraction() {
        var mirror = new WorldNetMirror();
        // Offsets a sagging net holds: weighted sums of such a value with itself move it by an ulp at some fractions.
        var offsets = new[] { new Vector3(x: 0.0123457f, y: -0.0345679f, z: 0.0071234f), new Vector3(x: -0.0267891f, y: 0.0489123f, z: 0.0156789f) };

        for (var tick = 0; (tick < 2); tick++) {
            mirror.Deliver(nodes: [Node(node: 0, offset: offsets[0]), Node(node: 1, offset: offsets[1])], startsInterval: true);
        }

        var first = new Vector3[2];
        var again = new Vector3[2];

        mirror.Read(placementId: "net", alpha: 0f, destination: first);
        for (var step = 1; (step <= 100); step++) {
            mirror.Read(placementId: "net", alpha: (step / 100f), destination: again);
            Assert.Equal(expected: first, actual: again);
        }
    }
    [Fact]
    public void ANodeThatMovedBetweenTicksIsReadBetweenItsOffsets() {
        var mirror = new WorldNetMirror();

        mirror.Deliver(nodes: [Node(node: 0, offset: Vector3.Zero)], startsInterval: true);
        mirror.Deliver(nodes: [Node(node: 0, offset: new Vector3(x: 0.5f, y: 0f, z: 0f))], startsInterval: true);

        var read = new Vector3[1];

        mirror.Read(placementId: "net", alpha: 0.5f, destination: read);
        Assert.InRange(actual: read[0].X, low: 0.2f, high: 0.3f);
    }
}
