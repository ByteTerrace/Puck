using System.Numerics;
using System.Text;
using Puck.SignedDistance;
using Puck.World.Authoring;
using Xunit;

namespace Puck.World.Games.Tests;

/// <summary>CONTRACT UNDER TEST: a creation's canonical form is a fixed point: canonicalizing the canonical document
/// again yields the same bytes, byte for byte.</summary>
public sealed class CreationCanonicalFormLawTests {
    // Float normalization is not idempotent: renormalizing a unit quaternion or direction moves its last bits. Every
    // magnitude class a document can author — far from unit, normalized once in float, and exactly unit — must
    // canonicalize to a fixed point.
    [Fact]
    public void RotationsAndDirectionsCanonicalizeToAFixedPoint() {
        var random = new Random(Seed: 20260924);
        var shapes = new ShapeDocument[256];

        for (var i = 0; (i < shapes.Length); i++) {
            var rotation = new Quaternion(
                w: ((random.NextSingle() * 2f) - 1f),
                x: ((random.NextSingle() * 2f) - 1f),
                y: ((random.NextSingle() * 2f) - 1f),
                z: ((random.NextSingle() * 2f) - 1f)
            );
            var normal = new Vector3(
                x: ((random.NextSingle() * 2f) - 1f),
                y: ((random.NextSingle() * 2f) - 1f),
                z: ((random.NextSingle() * 2f) - 1f)
            );

            (rotation, normal) = ((i % 3) switch {
                0 => ((rotation * (0.25f + (random.NextSingle() * 4f))), (normal * (0.25f + (random.NextSingle() * 4f)))),
                1 => (Quaternion.Normalize(value: rotation), Vector3.Normalize(value: normal)),
                _ => (Quaternion.Identity, Vector3.UnitY),
            });
            shapes[i] = (CreationFixtures.Shape(type: SdfSolidPrimitive.Box) with {
                Domain = [new ShapeDomainOp.Symmetry(Normal: normal)],
                Id = i,
                Rotation = rotation,
            });
        }

        var canonical = CreationCanonicalizer.Canonicalize(document: CreationFixtures.Document(
            name: "spread",
            shapes: shapes
        ));
        var again = CreationCanonicalizer.Canonicalize(document: canonical.Document).Bytes;

        Assert.True(
            condition: canonical.Bytes.AsSpan().SequenceEqual(other: again),
            userMessage: Parting(
                again: again,
                first: canonical.Bytes
            )
        );
    }

    private static string Parting(byte[] first, byte[] again) {
        var at = first.AsSpan().CommonPrefixLength(other: again);
        var start = Math.Max(
            val1: 0,
            val2: (at - 48)
        );

        string Window(byte[] bytes) => Encoding.UTF8.GetString(bytes: bytes.AsSpan(start: start, length: Math.Min(
            val1: 96,
            val2: (bytes.Length - start)
        )));

        return $"'{Window(bytes: first)}' became '{Window(bytes: again)}'";
    }
}
