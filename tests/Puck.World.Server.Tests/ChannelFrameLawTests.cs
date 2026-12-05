using Puck.World.Protocol;
using Xunit;
using Puck.Physics.Motion;

namespace Puck.World.Server.Tests;

/// <summary>The MoveAdvance/MoveStrafe pair's authored frame (<see cref="ChannelFrame"/>): meaningful only on those
/// two roles, declared identically by both (the pair rotates together), and refused beside a kit on the sim's own
/// Heading arm (which would rotate an already-composed pair a second time); the table exposes it as one value.</summary>
public sealed class ChannelFrameLawTests {
    private static readonly WorldChannel Turn = new(
        Name: "turn",
        Shape: ChannelShape.Bipolar,
        Role: ChannelRole.Turn
    );

    private static WorldChannel Forward(ChannelFrame frame) => new(
        Name: "forward",
        Shape: ChannelShape.Bipolar,
        Role: ChannelRole.MoveAdvance,
        Frame: frame
    );
    private static WorldChannel Strafe(ChannelFrame frame) => new(
        Name: "strafe",
        Shape: ChannelShape.Bipolar,
        Role: ChannelRole.MoveStrafe,
        Frame: frame
    );
    private static bool TryValidate(WorldDefinition definition) => WorldDefinitionValidator.TryValidate(
        definition: definition,
        neighbours: null,
        reason: out _
    );

    [Fact]
    public void FrameOnANonMoveRole_Refuses_ControlOnThePairClean() {
        Laws.RefusalWithControl(
            lawId: "channels.frame-move-roles-only",
            deniedOutcome: static () => TryValidate(definition: (Fixtures.BuildDocument() with {
                ChannelsRaw = [Forward(frame: ChannelFrame.World), Strafe(frame: ChannelFrame.World), Turn with { Frame = ChannelFrame.Heading }],
            })),
            controlOutcome: static () => TryValidate(definition: (Fixtures.BuildDocument() with {
                ChannelsRaw = [Forward(frame: ChannelFrame.Heading), Strafe(frame: ChannelFrame.Heading), Turn],
            }))
        );
    }
    [Fact]
    public void FramedPairUnderAHeadingKit_Refuses_ControlWorldKitClean() {
        static WorldDefinition WithKitFrame(MotionMoveFrame kitFrame) {
            var document = Fixtures.BuildDocument();
            var kit = document.Kits[0];

            return (document with {
                ChannelsRaw = [Forward(frame: ChannelFrame.Heading), Strafe(frame: ChannelFrame.Heading), Turn],
                KitRowsRaw = [kit with { Motion = kit.Motion with { MoveFrame = kitFrame } }],
            });
        }

        Laws.RefusalWithControl(
            lawId: "channels.frame-needs-world-kit",
            deniedOutcome: static () => TryValidate(definition: WithKitFrame(kitFrame: MotionMoveFrame.Heading)),
            controlOutcome: static () => TryValidate(definition: WithKitFrame(kitFrame: MotionMoveFrame.World))
        );
    }
    [Fact]
    public void PairDeclaringDifferentFrames_Refuses_ControlSameFrameClean() {
        Laws.RefusalWithControl(
            lawId: "channels.frame-pair-agrees",
            deniedOutcome: static () => TryValidate(definition: (Fixtures.BuildDocument() with {
                ChannelsRaw = [Forward(frame: ChannelFrame.Camera), Strafe(frame: ChannelFrame.Heading), Turn],
            })),
            controlOutcome: static () => TryValidate(definition: (Fixtures.BuildDocument() with {
                ChannelsRaw = [Forward(frame: ChannelFrame.Camera), Strafe(frame: ChannelFrame.Camera), Turn],
            }))
        );
    }
    [Fact]
    public void TableReadsThePairsFrame_WorldWhenUndeclared() {
        var framed = WorldChannelTable.Compile(channels: [Forward(frame: ChannelFrame.Heading), Strafe(frame: ChannelFrame.Heading), Turn]);
        var bare = WorldChannelTable.Compile(channels: [Forward(frame: ChannelFrame.World), Strafe(frame: ChannelFrame.World), Turn]);

        Assert.Equal(
            expected: ChannelFrame.Heading,
            actual: framed.MoveFrame
        );
        Assert.Equal(
            expected: ChannelFrame.Heading,
            actual: framed.Frame(ordinal: framed.RoleOrdinals.MoveStrafe)
        );
        Assert.Equal(
            expected: ChannelFrame.World,
            actual: framed.Frame(ordinal: framed.RoleOrdinals.Turn)
        );
        Assert.Equal(
            expected: ChannelFrame.World,
            actual: bare.MoveFrame
        );
        Assert.Equal(
            expected: ChannelFrame.World,
            actual: WorldChannelTable.Empty.MoveFrame
        );
    }
}
