using System.Numerics;
using Puck.Maths;
using Xunit;

namespace Puck.World.Schema.Tests;

public sealed class WorldPlacementTiltLawTests {
    private static WorldPlacement Rack(float pitch) => new("rack", "card", new Vector3(x: 1, y: 2, z: 3), 180, 1,
        Distribution: new WorldDistribution(new WorldDistributionRegion.Lattice(new Vector3(x: 0.5f, y: 0, z: 0), 4, new Vector3(x: 0, y: 0, z: 0.25f), 2),
            new WorldSequence(Name: WorldSequence.None, Offset: 0, Step: 0)), Deal: new WorldPlacementDeal("cards"), PitchDegrees: pitch);

    // A level row's frame is its heading alone, so every level document composes exactly as it did before tilts.
    [Fact]
    public void ALevelRowComposesAHeadingAndNoTilt() {
        var frame = WorldPlacementFrameCompilation.LocalFrame(parent: null, row: Rack(pitch: 0), worldSeed: 0, inheritScale: out _);

        Assert.True(frame.IsLevel);
        Assert.Equal(FixedQuaternion.FromAxisAngle(FixedVector3.UnitY, frame.FixedYawRadians), frame.FixedRotation);
    }

    // A dealt child of a rack pitched -90 takes the rack's whole rotation, and its slot offset turns with it: slot 1, one
    // step along the lattice's second axis (the rack's own +Z), rises off the glass.
    [Fact]
    public void ADealtChildOfATiltedTemplateTakesItsRotationAndItsSlotsTurnWithIt() {
        var rack = Rack(pitch: -90);
        var rackFrame = WorldPlacementFrameCompilation.LocalFrame(parent: null, row: rack, worldSeed: 0, inheritScale: out _);
        var child = WorldPlacementDeal.Child(id: "rack/a", prototype: "card", slot: 1, template: rack);
        var childFrame = WorldPlacementFrameCompilation.Compose(parentFrame: rackFrame, parent: rack, child: child, worldSeed: 0);
        var rise = (childFrame.FixedPosition - rackFrame.FixedPosition);

        Assert.False(childFrame.IsLevel);
        Assert.Equal(rackFrame.FixedYawRadians, childFrame.FixedYawRadians);
        Assert.True(FixedQ4816.Abs(rise.Y - FixedQ4816.FromDouble(value: 0.25)) < FixedQ4816.FromDouble(value: 0.0001));
        Assert.True(FixedQ4816.Abs(rise.Z) < FixedQ4816.FromDouble(value: 0.0001));
        var up = childFrame.FixedRotation.Rotate(FixedVector3.UnitZ);

        Assert.True(FixedQ4816.Abs(up.Y - FixedQ4816.One) < FixedQ4816.FromDouble(value: 0.0001));
    }

    // A frame read relative to its parent and composed back over it stands where it stood.
    [Fact]
    public void ARelativeFrameComposesBackOverItsParent() {
        var parent = new CompiledPlacementFrame(new FixedVector3(FixedQ4816.One, FixedQ4816.Zero, FixedQ4816.One), FixedQ4816.FromDegrees(degrees: 30f), FixedQ4816.One,
            CompiledPlacementFrame.TiltOf(pitchDegrees: -90, rollDegrees: 0));
        var child = CompiledPlacementFrame.Turned(position: new FixedVector3(FixedQ4816.Zero, FixedQ4816.One, FixedQ4816.Zero), heading: FixedQ4816.FromDegrees(degrees: 75f),
            scale: FixedQ4816.One, rotation: (parent.FixedRotation * FixedQuaternion.FromAxisAngle(FixedVector3.UnitY, FixedQ4816.FromDegrees(degrees: 45f))).Normalize());
        var relative = child.RelativeTo(parent: parent);
        var back = parent.ToWorld(relative.FixedPosition);
        var rotation = (parent.FixedRotation * relative.FixedRotation).Normalize();

        Assert.True(FixedQ4816.Abs(back.Y - child.FixedPosition.Y) < FixedQ4816.FromDouble(value: 0.0001));
        Assert.True(FixedQ4816.Abs(FixedQuaternion.Dot(rotation, child.FixedRotation)) > FixedQ4816.FromDouble(value: 0.9999));
    }
}
