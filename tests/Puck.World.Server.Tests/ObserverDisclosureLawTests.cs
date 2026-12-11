using System.Numerics;

using Xunit;

using Puck.World.Protocol;

namespace Puck.World.Server.Tests;

/// <summary>
/// Proves per-observer snapshot redaction at the output hub's sink boundary: a redacted sink is delivered only what
/// its policy discloses, while a sink attached with <see cref="WorldSinkDisclosure.Full"/> in the same fan-out sees
/// every body — the control that makes the negative mean something. Also pins the default: a world authoring no
/// policy is disclose-all, so nothing already checked in changes behavior.
/// </summary>
public sealed class ObserverDisclosureLawTests {
    // One field's cell writes as lattice runs, and the cells a snapshot's runs carry, in order.
    private static WorldFieldChanges Heat(bool full, params (int Cell, long Raw)[] writes) => WorldFieldChanges.Of(full: full,
        writes: writes.Select(selector: static write => (new WorldFieldAddress(Region: "world", Field: "heat"), write.Cell, write.Raw)).ToArray());
    private static (int Cell, long Raw)[] CellsOf(in WorldFieldChanges fields) {
        var cells = new List<(int, long)>();
        var indices = fields.Cells.Span;
        var values = fields.Values.Span;

        foreach (var run in fields.Runs.Span) {
            for (var index = 0; (index < run.Count); index++) { cells.Add(item: ((run.Dense ? index : indices[(run.CellStart + index)]), values[(run.ValueStart + index)])); }
        }
        return [.. cells];
    }
    private static EntitySnapshot Entity(int index, float x) =>
        new(
            Index: index,
            Position: new Vector3(
                x: x,
                y: 0f,
                z: 0f
            ),
            Orientation: Quaternion.Identity,
            BodyColor: Vector3.One,
            Active: true,
            Kit: 0,
            Look: 0,
            Continuity: EntityContinuity.Continuous
        );

    [Fact]
    public void LiveProjectionCadenceChangePreservesSkippedFullFieldImage() {
        var sampler = new WorldProjectionSampler(updateSeconds: 1f);
        var primer = new WorldSnapshot(
            1UL,
            0,
            Fixtures.StepTicksAt(rateHz: Fixtures.RecordedTraceRateHz),
            new[] { Entity(
                index: 0,
                x: 0f
            ) },
            "boot"
        );

        Assert.True(condition: sampler.TryProject(
            projected: out _,
            snapshot: in primer
        ));

        var full = primer with {
            Tick = 2UL,
            Fields = Heat(true, (3, 30L), (4, 40L)),
        };

        Assert.False(condition: sampler.TryProject(
            projected: out _,
            snapshot: in full
        ));

        sampler.SetUpdateSeconds(updateSeconds: 0f);
        var latest = primer with {
            Tick = 3UL,
            Fields = Heat(false, (3, 31L)),
        };

        Assert.True(condition: sampler.TryProject(
            projected: out var projected,
            snapshot: in latest
        ));
        Assert.True(condition: projected.Fields.Full);
        Assert.Equal(
            (2UL * Fixtures.StepTicksAt(rateHz: Fixtures.RecordedTraceRateHz)),
            projected.StepTicks
        );
        Assert.Equal(
            new[] { (3, 31L), (4, 40L) },
            CellsOf(fields: projected.Fields)
        );
    }
    [Fact]
    public void ProjectionSamplerRefusesInvalidCadenceAndEarlierTicks() {
        Assert.Throws<ArgumentOutOfRangeException>(testCode: () => new WorldProjectionSampler(updateSeconds: -0.01f));
        Assert.Throws<ArgumentOutOfRangeException>(testCode: () => new WorldProjectionSampler(updateSeconds: float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(testCode: () => new WorldProjectionSampler(updateSeconds: (WorldObserverDisclosure.MaximumUpdateSeconds + 0.01f)));

        var sampler = new WorldProjectionSampler(updateSeconds: 0f);
        var snapshot = new WorldSnapshot(
            7UL,
            0,
            Fixtures.StepTicksAt(rateHz: Fixtures.RecordedTraceRateHz),
            Array.Empty<EntitySnapshot>(),
            "boot"
        );

        Assert.True(condition: sampler.TryProject(
            projected: out _,
            snapshot: in snapshot
        ));
        var earlier = snapshot with { Tick = 6UL };
        Assert.Throws<ArgumentException>(testCode: () => sampler.TryProject(
            projected: out _,
            snapshot: in earlier
        ));
    }
    // A paused world's administrative edit is emitted at the tick the world stands at, carrying the last step's width.
    // The sampler takes it in record order and delivers it at once, charging the cadence nothing for it, so the images
    // after it are paced by the ticks that actually elapse.
    [Fact]
    public void AnEditAtTheObservedTickIsDueAndChargesTheCadenceNothing() {
        var width = Fixtures.StepTicksAt(rateHz: Fixtures.RecordedTraceRateHz);
        var sampler = new WorldProjectionSampler(updateSeconds: 0.03f);
        WorldSnapshot At(ulong tick, long raw = 0L) => new(
            Tick: tick, Revision: 0, StepTicks: width, Entries: Array.Empty<EntitySnapshot>(), Authority: "boot",
            Fields: ((raw == 0L) ? default : Heat(false, (2, raw))));

        var first = At(tick: 1UL);
        Assert.True(condition: sampler.TryProject(projected: out _, snapshot: in first));
        var stepped = At(tick: 2UL);
        Assert.False(condition: sampler.TryProject(projected: out _, snapshot: in stepped));

        var edit = At(tick: 2UL, raw: 5L);
        Assert.True(condition: sampler.TryProject(projected: out var administrative, snapshot: in edit));
        Assert.Equal(expected: 2UL, actual: administrative.Tick);
        Assert.Equal(expected: width, actual: administrative.StepTicks);
        Assert.Equal(expected: [5L], actual: CellsOf(fields: administrative.Fields).Select(selector: static cell => cell.Raw));

        var again = At(tick: 2UL, raw: 6L);
        Assert.True(condition: sampler.TryProject(projected: out var repeated, snapshot: in again));
        Assert.Equal(expected: 0UL, actual: repeated.StepTicks);

        var steps = (Puck.Maths.FixedTickConversion.DurationEngineTicks(seconds: 0.03m) + width - 1UL) / width;
        for (var tick = 3UL; tick < (2UL + steps); tick++) {
            var skipped = At(tick: tick);
            Assert.False(condition: sampler.TryProject(projected: out _, snapshot: in skipped), userMessage: $"tick {tick}");
        }
        var due = At(tick: (2UL + steps));
        Assert.True(condition: sampler.TryProject(projected: out var resumed, snapshot: in due));
        Assert.Equal(expected: (steps * width), actual: resumed.StepTicks);
    }
    [Fact]
    public void RadiusPolicy_FiltersOneSink_WhileTheControlSinkSeesAll() {
        var hub = new WorldOutputHub();
        var redacted = new RecordingSink();
        var control = new RecordingSink();

        using var redactedLease = hub.Subscribe(
            sink: redacted,
            disclosure: new WorldSinkDisclosure(
                Policy: new WorldObserverDisclosure(
                    Mode: WorldObserverDisclosureMode.Radius,
                    Radius: 5f
                ),
                ObserverBodyIndex: 0
            )
        );
        using var controlLease = hub.Subscribe(sink: control);

        var snapshot = new WorldSnapshot(
            Tick: 12UL,
            Revision: 1,
            StepTicks: 1UL,
            Entries: new EntitySnapshot[] {
                Entity(
                index: 0,
                x: 0f
            ),
                Entity(
                index: 1,
                x: 3f
            ),
                Entity(
                index: 2,
                x: 40f
            ),
            },
            Authority: "boot"
        );

        hub.DeliverSnapshot(snapshot: in snapshot);

        Assert.Equal(
            expected: [0, 1],
            actual: redacted.LastIndices
        );
        Assert.Equal(
            expected: [0, 1, 2],
            actual: control.LastIndices
        );
        // The tick's own facts are untouched — redaction removes rows, it never rewrites the frame.
        Assert.Equal(
            expected: 12UL,
            actual: redacted.LastTick
        );
        Assert.Equal(
            expected: "boot",
            actual: redacted.LastAuthority
        );
    }
    [Fact]
    public void RemoteProjectionCadenceCoalescesFieldsAndRetainsDiscontinuities() {
        var sampler = new WorldProjectionSampler(updateSeconds: 0.03f);

        WorldSnapshot Snapshot(ulong tick, EntityContinuity continuity = default, long fieldRaw = 0L) => new(
            Authority: "boot",
            Entries: new[] { Entity(
                index: 7,
                x: tick
            ) with { Continuity = continuity, Generation = 3 } },
            Fields: ((fieldRaw == 0L) ? default : Heat(false, (11, fieldRaw))),
            Revision: 0,
            StepTicks: Fixtures.StepTicksAt(rateHz: Fixtures.RecordedTraceRateHz),
            Tick: tick
        );

        var first = Snapshot(tick: 1UL);

        Assert.True(condition: sampler.TryProject(
            projected: out var primer,
            snapshot: in first
        ));
        Assert.Equal(
            Fixtures.StepTicksAt(rateHz: Fixtures.RecordedTraceRateHz),
            primer.StepTicks
        );

        for (var tick = 2UL; (tick <= 8UL); tick++) {
            var continuity = ((tick == 3UL)
                ? EntityContinuity.Teleport
                : EntityContinuity.Continuous
            );
            var raw = ((tick == 4UL)
                ? 40L
                : ((tick == 6UL)
                    ? 60L
                    : 0L
            ));
            var skipped = Snapshot(
                continuity: continuity,
                fieldRaw: raw,
                tick: tick
            );

            Assert.False(condition: sampler.TryProject(
                projected: out _,
                snapshot: in skipped
            ));
        }

        var due = Snapshot(
            tick: 9UL,
            fieldRaw: 90L
        );

        Assert.True(condition: sampler.TryProject(
            projected: out var projected,
            snapshot: in due
        ));
        Assert.Equal(
            expected: (8UL * Fixtures.StepTicksAt(rateHz: Fixtures.RecordedTraceRateHz)),
            actual: projected.StepTicks
        );
        Assert.Equal(
            expected: 9UL,
            actual: projected.Tick
        );
        Assert.Equal(
            expected: EntityContinuity.Teleport,
            actual: Assert.Single(collection: projected.Entries.ToArray()).Continuity
        );
        Assert.Equal(
            expected: 90L,
            actual: Assert.Single(collection: CellsOf(fields: projected.Fields)).Raw
        );
    }
    [Fact]
    public void SelfOnlyPolicy_DisclosesNothingToAnUnembodiedObserver() {
        var hub = new WorldOutputHub();
        var unembodied = new RecordingSink();
        var embodied = new RecordingSink();
        var policy = new WorldObserverDisclosure(Mode: WorldObserverDisclosureMode.SelfOnly);

        using var unembodiedLease = hub.Subscribe(
            sink: unembodied,
            disclosure: new WorldSinkDisclosure(
                ObserverBodyIndex: -1,
                Policy: policy
            )
        );
        using var embodiedLease = hub.Subscribe(
            sink: embodied,
            disclosure: new WorldSinkDisclosure(
                ObserverBodyIndex: 1,
                Policy: policy
            )
        );

        var snapshot = new WorldSnapshot(
            Tick: 1UL,
            Revision: 0,
            StepTicks: 1UL,
            Entries: new EntitySnapshot[] { Entity(
                index: 0,
                x: 0f
            ), Entity(
                index: 1,
                x: 1f
            ) },
            Authority: "boot"
        );

        hub.DeliverSnapshot(snapshot: in snapshot);

        Assert.Empty(collection: unembodied.LastIndices);
        Assert.Equal(
            expected: [1],
            actual: embodied.LastIndices
        );
    }
    [Fact]
    public void UnauthoredWorld_IsDiscloseAll() {
        var population = Fixtures.BuildDocumentAtRate(rateHz: Fixtures.RecordedTraceRateHz).Population;

        Assert.Null(@object: population.Disclosure);
        Assert.Equal(
            expected: WorldObserverDisclosureMode.All,
            actual: population.ObserverDisclosure.Mode
        );
        Assert.Equal(
            expected: 0.03f,
            actual: population.ObserverDisclosure.UpdateSeconds
        );
        Assert.True(condition: new WorldSinkDisclosure(
            Policy: population.ObserverDisclosure,
            ObserverBodyIndex: -1
        ).IsFull);
    }
    [Fact]
    public void ValidatorRefusesAMisauthoredPolicyByName() {
        var document = Fixtures.BuildDocumentAtRate(rateHz: Fixtures.RecordedTraceRateHz);

        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(
            definition: (document with { PopulationRaw = (document.Population with { Disclosure = new WorldObserverDisclosure(Mode: WorldObserverDisclosureMode.Radius) }) }),
            reason: out var missingRadius
        ));
        Assert.Contains(
            actualString: missingRadius,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "bodies.disclosure.radius is required"
        );

        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(
            definition: (document with {
                PopulationRaw = (document.Population with {
                    Disclosure = new WorldObserverDisclosure(
                Mode: WorldObserverDisclosureMode.All,
                Radius: 4f
            ),
                }),
            }),
            reason: out var strayRadius
        ));
        Assert.Contains(
            actualString: strayRadius,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "bodies.disclosure.radius must be absent"
        );

        // The control: a well-formed policy validates, so the refusals above are about the shape, not the member.
        Assert.True(
            condition: WorldDefinitionValidator.TryValidateLocally(
                definition: (document with {
                    PopulationRaw = (document.Population with {
                        Disclosure = new WorldObserverDisclosure(
                    Mode: WorldObserverDisclosureMode.Radius,
                    Radius: 12f
                ),
                    }),
                }),
                reason: out var wellFormed
            ),
            userMessage: wellFormed
        );

        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(
            definition: (document with {
                PopulationRaw = (document.Population with {
                    Disclosure = new WorldObserverDisclosure(UpdateSeconds: 1.01f),
                }),
            }),
            reason: out var badCadence
        ));
        Assert.Contains(
            actualString: badCadence,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "bodies.disclosure.updateSeconds"
        );
    }

    private sealed class RecordingSink : IClientSink {
        public int[] LastIndices { get; private set; } = [];
        public string LastAuthority { get; private set; } = string.Empty;

        public ulong LastTick { get; private set; }

        public void DeliverAnswer(in QueryAnswer answer) { }
        public void DeliverComposition(WorldComposition composition) { }
        public void DeliverPresentation(WorldPresentationRows rows, WorldDocumentVersion version, in WorldStreamStamp stream) { }
        public void DeliverDefinition(WorldDefinition definition, WorldDocumentVersion version, in WorldStreamStamp stream) { }
        public void DeliverSessionLever(WorldSessionLever lever) { }
        public void DeliverCut(in WorldStreamStamp stream, bool terminal) { }
        public void CloseSpan(ulong stream) { }
        public void DeliverSnapshot(in WorldSnapshot snapshot, in WorldStreamStamp stream) {
            var entries = snapshot.Entries.Span;
            var indices = new int[entries.Length];

            for (var index = 0; (index < entries.Length); index++) {
                indices[index] = entries[index].Index;
            }

            LastIndices = indices;
            LastTick = snapshot.Tick;
            LastAuthority = snapshot.Authority;
        }
        public void DeliverState(WorldDefinition definition, WorldDocumentVersion version, in WorldStateStamp stamp, in WorldStreamStamp stream) { }
    }
}
