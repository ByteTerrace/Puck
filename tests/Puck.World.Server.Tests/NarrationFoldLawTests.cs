using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>Laws for <see cref="WorldOutputHub.NarrateFolded"/>: a line every instance of a world says alike prints once in
/// full, the rest are counted, and the count prints once the kind has gone quiet for <see cref="WorldOutputHub.FoldQuietTicks"/>
/// delivered ticks. The Deck's first run printed the gallery's card room disclosure twelve times and its televisions'
/// missing title twelve times.</summary>
public sealed class NarrationFoldLawTests {
    private sealed class Lines : IWorldNarrationSink {
        public List<string> Texts { get; } = [];

        public void Narrate(in WorldNarration narration) => Texts.Add(item: narration.Text);
    }

    private static void Deliver(WorldOutputHub hub, ulong tick) {
        var snapshot = new WorldSnapshot(Entries: ReadOnlyMemory<EntitySnapshot>.Empty, Revision: 0, StepTicks: 1UL, Tick: tick);

        hub.DeliverSnapshot(snapshot: in snapshot);
    }

    [Fact]
    public void TwelveAlikePrintOnceAndThenTheirCount() {
        var hub = new WorldOutputHub();
        var lines = new Lines();

        using var lease = hub.AttachNarrationSink(sink: lines);

        Deliver(hub: hub, tick: 1UL);
        for (var station = 1; (station <= 12); station++) {
            hub.NarrateFolded(alike: "machines whose library holds no title 3 run their own content", channel: "machine", kind: "machine:no-title:3", subject: $"'tv-{station}'", text: $"[machine: 'tv-{station}' library holds no title 3; it runs its own content]");
        }
        hub.NarrateFolded(alike: "sessions alike", channel: "world.session", kind: "world.session:placements", subject: "session:1:2", text: "[world.session: session:1:2 ...]");

        Assert.Equal(expected: ["[machine: 'tv-1' library holds no title 3; it runs its own content]", "[world.session: session:1:2 ...]"], actual: lines.Texts);
        Deliver(hub: hub, tick: WorldOutputHub.FoldQuietTicks);
        Assert.Equal(expected: 2, actual: lines.Texts.Count);
        Deliver(hub: hub, tick: (WorldOutputHub.FoldQuietTicks + 1UL));
        Assert.Equal(expected: "[machine: 11 more machines whose library holds no title 3 run their own content, the last 'tv-12']", actual: lines.Texts[2]);
        // A kind said once has nothing to count; one that speaks again after its count prints in full again.
        Assert.Equal(expected: 3, actual: lines.Texts.Count);
        hub.NarrateFolded(alike: "machines whose library holds no title 3 run their own content", channel: "machine", kind: "machine:no-title:3", subject: "'tv-13'", text: "[machine: 'tv-13' library holds no title 3; it runs its own content]");
        Assert.Equal(expected: "[machine: 'tv-13' library holds no title 3; it runs its own content]", actual: lines.Texts[3]);
    }
    // A peer's hub that delivers no snapshots (the machine host's) is settled by its owner's steps.
    [Fact]
    public void AHubThatDeliversNoSnapshotsIsSettledByItsOwnersSteps() {
        var hub = new WorldOutputHub();
        var lines = new Lines();

        using var lease = hub.AttachNarrationSink(sink: lines);

        for (var machine = 1; (machine <= 3); machine++) {
            hub.NarrateFolded(alike: "machines alike", channel: "machine", kind: "machine:no-title", subject: $"'m-{machine}'", text: $"[machine: 'm-{machine}']");
        }
        hub.SettleFolds(tick: (WorldOutputHub.FoldQuietTicks - 1UL));
        Assert.Single(collection: lines.Texts);
        hub.SettleFolds(tick: WorldOutputHub.FoldQuietTicks);
        Assert.Equal(expected: ["[machine: 'm-1']", "[machine: 2 more machines alike, the last 'm-3']"], actual: lines.Texts);
    }
}
