using Xunit;

namespace Puck.World.Server.Tests;

// The authority's machine digest is captured off its tick (WorldMachineTape.Seal asks for it and goes on; a pool thread
// waits for the runtimes' captures) and arrives on a later record naming the tick it describes, which the replica
// compares with its own digest of that tick: equal machines count no difference, and a diverged machine still counts.
public sealed class MachineRelayDigestLawTests {
    [Fact]
    public void ADigestArrivesOnALaterRecordAndAgreesWithAReplicaAtTheSameState() {
        var (differences, digestTicks, fault) = Relay(authorityDigest: 7UL, replicaDigest: 7UL);

        Assert.Equal(expected: 0L, actual: differences);
        Assert.Null(@object: fault);
        Assert.NotEmpty(collection: digestTicks);
        Assert.All(collection: digestTicks, action: pair => {
            Assert.Equal(expected: 0UL, actual: (pair.Described % WorldMachineRelay.DigestInterval));
            Assert.True(condition: (pair.Described < pair.Carried), userMessage: $"the digest of tick {pair.Described} rode the record of tick {pair.Carried}");
        });
        // Digests keep coming for as long as the stream relays, past the ticks a held image is shared for.
        Assert.Contains(collection: digestTicks, filter: pair => (pair.Described >= (4UL * WorldMachineRelay.DigestInterval)));
    }

    [Fact]
    public void ADivergedReplicaIsCountedAndWaitsForANewImage() {
        var (differences, _, fault) = Relay(authorityDigest: 7UL, replicaDigest: 8UL);

        Assert.True(condition: (differences >= 1L), userMessage: "a diverged replica's digest was never counted");
        Assert.Equal(expected: "its state differs from the authority's", actual: fault);
    }

    private static (long Differences, List<(ulong Described, ulong Carried)> DigestTicks, string? Fault) Relay(ulong authorityDigest, ulong replicaDigest) {
        var work = new WorldProjectionWork();
        using var attributed = WorldProjectionWork.Attribute(work: work);
        var definition = Fixtures.BuildDocument();
        var tape = new WorldMachineTape();
        using var hold = tape.Watch();
        var authority = Machines(digest: authorityDigest, gate: new ManualResetEventSlim(initialState: false));
        var gate = ((FakeMachines)(object)authority).Gate!;
        var replicaHost = Machines(digest: replicaDigest, gate: null);
        using var replica = new WorldMachineReplica(create: _ => replicaHost, screens: static () => []);
        var digestTicks = new List<(ulong, ulong)>();
        var epoch = 0UL;
        var records = new List<byte[]>();

        for (var tick = 1UL; (tick <= (5UL * WorldMachineRelay.DigestInterval)); tick++) {
            var due = ((tick % WorldMachineRelay.DigestInterval) == 0UL);

            if (due) { gate.Reset(); }
            var step = tape.Seal(definition: definition, machines: authority, tick: tick);

            // The tick that asked for a digest has returned while the authority's capture still waits: the tick never
            // waits for it.
            if (due) { gate.Set(); }
            records.Clear();
            if (epoch != tape.Epoch) {
                if (tape.Start(machines: authority, records: records, tick: tick)) { epoch = tape.Epoch; }
            } else {
                records.Add(item: step);
            }
            foreach (var record in records) {
                Assert.True(condition: WorldMachineRelay.TryDecode(body: record, failure: out var failure, record: out var decoded), userMessage: failure);
                if (decoded!.Digests.Count > 0) { digestTicks.Add(item: (decoded.DigestTick, decoded.Tick)); }
                replica.Deliver(record: decoded);
            }
            // Let the pool threads finish this tick's image or digest before the next record is sealed, so the run
            // does not depend on their timing; the replica replays everything delivered.
            Assert.True(condition: SpinWait.SpinUntil(condition: () => (replica.Behind == 0), timeout: TimeSpan.FromSeconds(10)));
            if (due || (epoch != tape.Epoch)) { Thread.Sleep(millisecondsTimeout: 20); }
        }
        Assert.True(condition: work.TryRead(kind: WorldProjectionWork.MachineDigestDifferences, value: out var differences));
        return (differences, digestTicks, replica.Fault);
    }

    private static IWorldMachineHost Machines(ulong digest, ManualResetEventSlim? gate) {
        var host = System.Reflection.DispatchProxy.Create<IWorldMachineHost, FakeMachines>();
        var fake = (FakeMachines)(object)host;

        fake.Digest = digest;
        fake.Gate = gate;
        return host;
    }

    // A machine host of one machine whose runtime image digests to Digest. Its digest capture waits for Gate, when one is
    // given, as a runtime's capture waits for the work it is ordered behind.
    public class FakeMachines : System.Reflection.DispatchProxy {
        public ulong Digest { get; set; }
        public ManualResetEventSlim? Gate { get; set; }
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? arguments) {
            switch (method!.Name) {
                case nameof(IWorldMachineHost.BeginCaptureDigests): {
                        var digest = Digest;
                        var gate = Gate;
                        return (Func<IReadOnlyList<KeyValuePair<string, ulong>>>)(() => {
                            if ((gate is not null) && !gate.Wait(timeout: TimeSpan.FromSeconds(10))) {
                                throw new InvalidOperationException(message: "the capture was never released: the tick that asked for it waited for it");
                            }
                            return [new(key: "machine", value: digest)];
                        });
                    }
                case nameof(IWorldMachineHost.BeginCaptureReplica):
                    return (Func<WorldMachineReplicaImage>)(static () => new WorldMachineReplicaImage(Host: WorldMachineHostCheckpoint.Empty, Instances: []));
                case "get_InstanceRevision":
                    return 0UL;
                default:
                    return (method.ReturnType.IsValueType && (method.ReturnType != typeof(void))) ? Activator.CreateInstance(type: method.ReturnType) : null;
            }
        }
    }
}
