using Puck.Commands;
using Puck.Maths;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>
/// THE LAW: a remote press lands on its body at the time the authority's door admitted it, never at the time its batch
/// claims, and a client predicting its own body lands it at the same time. A batch from another process claims a
/// capture ten ticks before the tick that admits it. With no lateness allowance the door moves the claim to the
/// admitting tick's start, so the body's input fold carries the press there (a strike it starts begins at the tick's
/// start with its whole startup ahead of it, where the claim would have started it ten ticks into its clock); with an
/// allowance that covers the claim, the door honours it and the fold carries the press at its claim. In both cases the
/// prediction's judgement of the door (<see cref="WorldInputOwner.PredictRemote"/>) folds to the same press.
/// </summary>
public sealed class RemotePressTimeLawTests {
    private const ulong EngineTicksPerTick = 1680UL;
    private const ulong ClaimTick = 1UL;
    private const ulong AdmittingTick = 11UL;

    [Theory]
    [InlineData(0, AdmittingTick, 0L, 1L)]
    [InlineData(1, ClaimTick, 1024L, 0L)]
    public void ARemotePressFiresAtTheTimeTheDoorAdmittedIt(int latenessSeconds, ulong firedTick, long firedOffset, long retimed) {
        var basis = Fixtures.BuildDocument();
        var definition = basis with {
            ChannelsRaw = [.. basis.Channels, new("strike", ChannelShape.Binary, Composition: true)],
            InputHistory = new(MaximumLatenessSeconds: latenessSeconds, RetentionSeconds: 2),
        };
        var catalog = WorldInputCatalog.For(definition: definition);

        Assert.True(condition: catalog.TryGetLogicalId(id: out var strike, name: "strike"));
        var owner = new WorldInputOwner(catalog, catalog.DefaultMapping, definition.InputHistory!, [new(0, strike, WorldInputContributionKind.Level, "test:strike")]);
        var address = owner.Mapping.Address(logicalId: strike);
        // A sixty-fourth of a second into its tick, inside the 1680 engine ticks of a 30 Hz tick.
        var claimOffset = FixedQ4816.FromRawBits(value: 1024L);
        var batch = new WorldInputBatch(owner.Revision, owner.Epoch, owner.Mapping.Id, AdmittingTick,
            default(PlayerIntent).WithChannel(ordinal: address, value: FixedQ4816.One),
            new WorldInputContribution[] { new(0, strike, WorldInputContributionKind.Level, FixedQ4816.One.Value, 1) },
            new WorldInputEvent[] { new(strike, WorldInputEventKind.Press, FixedQ4816.One.Value, ClaimTick, claimOffset, 1, 1) },
            owner.Mapping.NumericCount);
        var earlier = Enumerable.Range(start: 1, count: (int)(AdmittingTick - 1UL))
            .Select(selector: tick => Interval(tick: (ulong)tick)).ToArray();
        var admission = Interval(tick: AdmittingTick);

        Assert.True(condition: owner.TryAdmit(admission: admission, batch: in batch, captureIntervals: earlier, presses: out var admitted, reason: out var reason, retime: true), userMessage: reason);
        Assert.Equal(retimed, owner.RetimedEvents);

        var submission = new IntentSubmission(AdmittingTick, 0, batch.Image, Principal.Seat(slot: 0), batch);
        var applied = WorldAcceptedInput.Fold(mapping: owner.Mapping, presses: in admitted, submission: in submission, target: owner.Mapping.Channels);

        Assert.True(condition: applied.Presses.TryGet(offset: out var offset, ordinal: address, tick: out var tick));
        Assert.Equal(firedTick, tick);
        Assert.Equal(firedOffset, offset.Value);

        var predicted = WorldInputOwner.PredictRemote(admission: admission, batch: in batch, catalog: catalog);
        var predictedApplied = WorldAcceptedInput.Fold(mapping: owner.Mapping, presses: in predicted, submission: in submission, target: owner.Mapping.Channels);

        Assert.Equal(applied.Presses, predictedApplied.Presses);
    }

    private static WorldInputInterval Interval(ulong tick) => new(tick, ((tick - 1UL) * EngineTicksPerTick), EngineTicksPerTick);
}
