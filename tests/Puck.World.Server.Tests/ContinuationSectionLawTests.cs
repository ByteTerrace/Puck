using System.Reflection;
using Puck.Commands;
using Puck.Maths;
using Puck.Networking;
using Puck.Physics.Motion;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>
/// A slot's continuation is its sections, each encoded by a static function of the section alone
/// (<see cref="IContinuationSection{TSelf}"/>). These laws hold the two halves a section's encoder owes: every field
/// of every section reaches its bytes, so a field added to a section cannot be left out of its digest, and what a
/// section writes it reads back. The sections are found by walking the entry's own visit order, so a section added
/// there is covered here with no list to update.
/// </summary>
public sealed class ContinuationSectionLawTests {
    // Two valid values of a leaf type whose wire form refuses arbitrary field values: the unset value a fresh section
    // holds and one that differs from it. A reference type or a constrained leaf a section gains needs a row here;
    // the law fails by name until it has one, and never skips a field.
    private static readonly Dictionary<Type, (object? Baseline, object Mutated)> Samples = new() {
        [typeof(PlayerIntent)] = (default(PlayerIntent), default(PlayerIntent).WithChannel(ordinal: 0, value: FixedQ4816.One)),
        [typeof(Principal)] = (default(Principal), Principal.Seat(slot: 1)),
        [typeof(IntentSource)] = (IntentSource.Live, IntentSource.Idle),
        [typeof(GrantSubject)] = (GrantSubject.All, GrantSubject.Body(index: 3)),
        [typeof(WorldMobilityIdentity)] = (
            new WorldMobilityIdentity(Incarnation: new WorldEntityAddress(Authority: "a", Index: 1, Generation: 1), Epoch: 1UL, DepartedFrom: new WorldEntityAddress(Authority: "a", Index: 1, Generation: 1)),
            new WorldMobilityIdentity(Incarnation: new WorldEntityAddress(Authority: "a", Index: 1, Generation: 1), Epoch: 2UL, DepartedFrom: new WorldEntityAddress(Authority: "b", Index: 2, Generation: 3))
        ),
        [typeof(WorldAdmissionTrustIdentity)] = (null, new WorldAdmissionTrustIdentity(Mode: WorldAdmissionTrustMode.SignsDirectly, Domain: "domain", Subject: "subject", Algorithm: null, KeyHash: null)),
        [typeof(WorldContinuumTrajectory)] = (
            new WorldContinuumTrajectory(PreviousPosition: FixedVector3.Zero, SourceTick: 1UL, ContinuumStartEngineTick: 0UL, ContinuumEndEngineTick: 1UL, ConsumedThroughEngineTick: 1UL, BoundaryEvents: 1),
            new WorldContinuumTrajectory(PreviousPosition: FixedVector3.UnitY, SourceTick: 2UL, ContinuumStartEngineTick: 1UL, ContinuumEndEngineTick: 3UL, ConsumedThroughEngineTick: 4UL, BoundaryEvents: 2)
        ),
        [typeof(string)] = (null, "x"),
    };

    private static object? DefaultOf(Type type) => ((type.IsValueType && (Nullable.GetUnderlyingType(nullableType: type) is null))
        ? Activator.CreateInstance(type: type)
        : null
    );
    private static object ArrayOf(Type element, object? value) {
        var array = Array.CreateInstance(elementType: element, length: 1);

        array.SetValue(index: 0, value: (value ?? DefaultOf(type: element)));
        return array;
    }
    private static string FieldName(FieldInfo field) => (field.Name.StartsWith(value: '<')
        ? field.Name[1..field.Name.IndexOf(value: '>')]
        : field.Name
    );

    // A timed move writes its fields only while it is active (it has a duration), so its leaves are varied against an
    // active move; being active at all is its own leaf.
    private static List<(string Path, object? Baseline, object? Mutated)> TimedMoveVariants() {
        var active = new WorldTimedBodyMove(
            Motion: new FixedTimedMove(Displacement: FixedVector3.UnitX, Yaw: FixedQ4816.One, DurationTicks: 10UL, Curve: BodyMotionCurve.Linear),
            StartYaw: FixedQ4816.One,
            ElapsedTicks: 1UL
        );

        return [
            (".active", default(WorldTimedBodyMove), active),
            (".Motion.Displacement", active, active with { Motion = active.Motion with { Displacement = FixedVector3.UnitY } }),
            (".Motion.Yaw", active, active with { Motion = active.Motion with { Yaw = FixedQ4816.Zero } }),
            (".Motion.DurationTicks", active, active with { Motion = active.Motion with { DurationTicks = 11UL } }),
            (".Motion.Curve", active, active with { Motion = active.Motion with { Curve = BodyMotionCurve.Smoothstep } }),
            (".StartYaw", active, active with { StartYaw = FixedQ4816.Zero }),
            (".ElapsedTicks", active, active with { ElapsedTicks = 2UL }),
        ];
    }

    // A strike writes its serial always and its lanes, clocks and met set only while it holds a strike, so those leaves
    // are varied against an active strike, as a timed move's are; holding one at all is its own leaf.
    private static List<(string Path, object? Baseline, object? Mutated)> StrikeVariants() {
        var strike = new FixedStrike(
            Name: "jab",
            Radius: FixedQ4816.One,
            From: FixedVector3.UnitX,
            To: FixedVector3.UnitY,
            Arc: FixedVector3.UnitZ,
            Yaw: FixedQ4816.One,
            Curve: BodyMotionCurve.Linear,
            StartupTicks: 2UL,
            ActiveTicks: 3UL
        );

        WorldBodyStrike Active(FixedStrike? held = null, long previous = 1L, long elapsed = 2L, ulong[]? met = null, ulong serial = 1UL, WorldStrikeOwner owner = default) =>
            new(elapsedTicks: elapsed, met: [.. (met ?? [1UL])], owner: owner, previousTicks: previous, serial: serial, strike: (held ?? strike));
        var owned = Active(owner: new WorldStrikeOwner(generation: 1, index: 2));

        var active = Active();

        return [
            (".Serial", default(WorldBodyStrike), new WorldBodyStrike(elapsedTicks: 0L, met: default, previousTicks: 0L, serial: 1UL, strike: null)),
            (".active", default(WorldBodyStrike), active),
            (".Serial.active", active, Active(serial: 2UL)),
            (".Strike.Name", active, Active(held: strike with { Name = "hook" })),
            (".Strike.Radius", active, Active(held: strike with { Radius = (FixedQ4816.One + FixedQ4816.One) })),
            (".Strike.From", active, Active(held: strike with { From = FixedVector3.UnitY })),
            (".Strike.To", active, Active(held: strike with { To = FixedVector3.UnitZ })),
            (".Strike.Arc", active, Active(held: strike with { Arc = FixedVector3.UnitX })),
            (".Strike.Yaw", active, Active(held: strike with { Yaw = FixedQ4816.Zero })),
            (".Strike.Curve", active, Active(held: strike with { Curve = BodyMotionCurve.Smoothstep })),
            (".Strike.StartupTicks", active, Active(held: strike with { StartupTicks = 4UL })),
            (".Strike.ActiveTicks", active, Active(held: strike with { ActiveTicks = 5UL })),
            (".PreviousTicks", active, Active(previous: 0L)),
            (".ElapsedTicks", active, Active(elapsed: 3L)),
            (".m_owner.m_indexPlusOne", active, owned),
            (".m_owner.Generation", owned, Active(owner: new WorldStrikeOwner(generation: 2, index: 2))),
            (".m_met[0]", active, Active(met: [3UL])),
            (".m_met.Length", active, Active(met: [1UL, 1UL])),
        ];
    }

    // A body's integrators run on the engine tick: their rate is bound, not written, so each remainder is varied on an
    // integrator of that rate, and the rate itself is no leaf.
    private static readonly long EngineTicksPerSecond = (long)FixedTickConversion.TicksPerSecond;

    private static List<(string Path, object? Baseline, object? Mutated)> RateVariants() => [
        (".Remainder", FixedRateAccumulator.FromRemainder(remainder: 0L, ticksPerSecond: EngineTicksPerSecond), FixedRateAccumulator.FromRemainder(remainder: 1L, ticksPerSecond: EngineTicksPerSecond)),
    ];
    private static List<(string Path, object? Baseline, object? Mutated)> VectorRateVariants() {
        static FixedVector3RateAccumulator Of(long x, long y, long z) => FixedVector3RateAccumulator.FromRemainders(ticksPerSecond: EngineTicksPerSecond, xRemainder: x, yRemainder: y, zRemainder: z);
        var unset = Of(x: 0L, y: 0L, z: 0L);

        return [
            (".XRemainder", unset, Of(x: 1L, y: 0L, z: 0L)),
            (".YRemainder", unset, Of(x: 0L, y: 1L, z: 0L)),
            (".ZRemainder", unset, Of(x: 0L, y: 0L, z: 1L)),
        ];
    }
    private static List<(string Path, object? Baseline, object? Mutated)> TetherVariants() {
        static Puck.Physics.FixedTetherConstraint Of(FixedQ4816 length, FixedQ4816 minLength, long remainder) =>
            Puck.Physics.FixedTetherConstraint.FromState(state: new(Length: length, MinLength: minLength, Remainder: remainder));
        var unset = Of(length: FixedQ4816.One, minLength: FixedQ4816.Zero, remainder: 0L);

        return [
            (".Length", unset, Of(length: (FixedQ4816.One + FixedQ4816.One), minLength: FixedQ4816.Zero, remainder: 0L)),
            (".MinLength", unset, Of(length: FixedQ4816.One, minLength: FixedQ4816.One, remainder: 0L)),
            (".Remainder", unset, Of(length: FixedQ4816.One, minLength: FixedQ4816.Zero, remainder: 1L)),
        ];
    }

    // Every way a value of the type can differ from its unset value in one leaf: the path to the leaf, the value
    // without the difference and the value with it.
    private static List<(string Path, object? Baseline, object? Mutated)> Variants(Type type) {
        if (type == typeof(WorldTimedBodyMove)) {
            return TimedMoveVariants();
        }
        if (type == typeof(FixedRateAccumulator)) {
            return RateVariants();
        }
        if (type == typeof(FixedVector3RateAccumulator)) {
            return VectorRateVariants();
        }
        if (type == typeof(Puck.Physics.FixedTetherConstraint)) {
            return TetherVariants();
        }
        if (type == typeof(WorldBodyStrike)) {
            return StrikeVariants();
        }
        if (Samples.TryGetValue(key: type, value: out var sample)) {
            return [(string.Empty, sample.Baseline, sample.Mutated)];
        }
        if (type == typeof(bool)) {
            return [(string.Empty, false, true)];
        }
        if (type == typeof(UInt128)) {
            return [(string.Empty, UInt128.Zero, UInt128.One)];
        }
        if (type.IsPrimitive) {
            return [(string.Empty, Activator.CreateInstance(type: type), Convert.ChangeType(conversionType: type, provider: System.Globalization.CultureInfo.InvariantCulture, value: 1))];
        }
        if (type.IsEnum) {
            var unset = Activator.CreateInstance(type: type)!;

            return [(string.Empty, unset, Enum.GetValues(enumType: type).Cast<object>().First(predicate: value => !value.Equals(obj: unset)))];
        }
        if (Nullable.GetUnderlyingType(nullableType: type) is { } underlying) {
            // Present and unset is the leaf type's own unset value, which for a constrained leaf is its sample's.
            var unset = (Samples.TryGetValue(key: underlying, value: out var leaf) ? leaf.Baseline : DefaultOf(type: underlying));
            var variants = new List<(string, object?, object?)> { ("?", null, unset) };

            foreach (var (path, baseline, mutated) in Variants(type: underlying)) {
                variants.Add(item: (path, (baseline ?? unset), mutated));
            }
            return variants;
        }
        if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(System.Collections.Immutable.ImmutableArray<>))) {
            var element = type.GetGenericArguments()[0];
            var create = typeof(System.Collections.Immutable.ImmutableArray).GetMethods()
                .Single(predicate: static method => ((method.Name == nameof(System.Collections.Immutable.ImmutableArray.Create)) && (method.GetParameters() is [{ ParameterType.IsArray: true }])))
                .MakeGenericMethod(typeArguments: element);
            var variants = new List<(string, object?, object?)>();

            foreach (var (path, baseline, mutated) in Variants(type: element)) {
                variants.Add(item: (
                    $"[0]{path}",
                    create.Invoke(obj: null, parameters: [ArrayOf(element: element, value: baseline)]),
                    create.Invoke(obj: null, parameters: [ArrayOf(element: element, value: mutated)])
                ));
            }
            return variants;
        }
        if (type.IsGenericType && ((type.GetGenericTypeDefinition() == typeof(ReadOnlyMemory<>)) || (type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)))) {
            var element = type.GetGenericArguments()[0];
            var memory = (type.GetGenericTypeDefinition() == typeof(ReadOnlyMemory<>));
            var variants = new List<(string, object?, object?)>();

            foreach (var (path, baseline, mutated) in Variants(type: element)) {
                var before = ArrayOf(element: element, value: baseline);
                var after = ArrayOf(element: element, value: mutated);

                variants.Add(item: ($"[0]{path}", (memory ? Activator.CreateInstance(type, before) : before), (memory ? Activator.CreateInstance(type, after) : after)));
            }
            return variants;
        }
        if (type.IsValueType) {
            var variants = new List<(string, object?, object?)>();

            foreach (var field in type.GetFields(bindingAttr: (BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))) {
                foreach (var (path, baseline, mutated) in Variants(type: field.FieldType)) {
                    var before = Activator.CreateInstance(type: type)!;
                    var after = Activator.CreateInstance(type: type)!;

                    field.SetValue(obj: before, value: (baseline ?? DefaultOf(type: field.FieldType)));
                    field.SetValue(obj: after, value: mutated);
                    variants.Add(item: ($".{FieldName(field: field)}{path}", before, after));
                }
            }
            return variants;
        }

        throw new InvalidOperationException(message: $"no sample values for {type}: add a row to {nameof(Samples)}.");
    }

    private sealed class SectionLaw : IContinuationSectionVisitor {
        private readonly WireWriter m_writer = new();

        public List<WorldContinuationSectionKind> Order { get; } = [];
        public int Fields { get; private set; }

        private byte[] Encode<TSection>(in TSection section) where TSection : struct, IContinuationSection<TSection> {
            m_writer.Reset();
            TSection.Write(value: in section, writer: m_writer);
            return m_writer.WrittenSpan.ToArray();
        }

        public void Visit<TSection>(ref TSection section) where TSection : struct, IContinuationSection<TSection> {
            Order.Add(item: TSection.Section);
            foreach (var (path, baseline, mutated) in Variants(type: typeof(TSection))) {
                var name = $"{typeof(TSection).Name}{path}";
                var before = ((TSection)baseline!);
                var after = ((TSection)mutated!);
                var bytes = Encode(section: in after);

                Assert.True(
                    condition: (TSection.Digest(scratch: m_writer, value: in before) != TSection.Digest(scratch: m_writer, value: in after)),
                    userMessage: $"{name} does not reach the section's digest"
                );

                Assert.True(condition: WireRecordSupport.TryDecode(bytes: bytes, value: out TSection read, failure: out var failure), userMessage: $"{name} does not read back: {failure}");
                Assert.True(condition: bytes.AsSpan().SequenceEqual(other: Encode(section: in read)), userMessage: $"{name} reads back as another value");
                Fields++;
            }
        }
    }

    // THE LAW: every field of every section reaches the section's digest, and a section reads back what it wrote. Each
    // leaf of each section is set alone to a value that differs from its unset one; the digest must move, the bytes
    // must decode to the end, and the decoded section must encode to the same bytes. The red leg is an encoder that
    // skips a field, or a reader that reads two fields in the other order.
    [Fact]
    public void EveryFieldOfEverySectionReachesItsDigestAndReadsBack() {
        var entry = default(WorldPopulationEntryCheckpoint);
        var law = new SectionLaw();

        WorldPopulationEntryCheckpoint.Walk(value: ref entry, visitor: ref law);

        Assert.Equal(expected: Enum.GetValues<WorldContinuationSectionKind>(), actual: law.Order);
        Assert.True(condition: (law.Fields > 200), userMessage: $"the law reached {law.Fields} fields");
    }
    // THE LAW: a population's continuation fold reads a slot's folded sections and, beside the slots, the parts of
    // its tail the fold names; it reads nothing else. The rendered look and the register values move no fold (the
    // arena folds the registers itself); a section field, a resting body's contact-field observation and a profile
    // each do; an awake body's observation is current by construction and is not read.
    [Fact]
    public void TheFoldReadsTheFoldedSectionsAndTheTailPartsItNames() {
        using var fixture = Fixtures.FreshServer();

        _ = fixture.JoinSeat();
        fixture.Step();

        var population = fixture.Server.Population;
        var entry = population.Capture().Entries.Single(predicate: static row => (row.Index == 0));

        ulong Fold(WorldPopulationEntryCheckpoint image) {
            var hash = ProbeHash.Create();

            WorldAuthorityCheckpointCodec.AppendPopulationEntries(capacity: population.Capacity, entries: [image], hash: ref hash);
            return hash.Value;
        }

        var steady = Fold(image: entry);
        var live = ProbeHash.Create();

        population.AppendContinuationHash(hash: ref live);
        Assert.Equal(expected: live.Value, actual: steady);
        Assert.Equal(expected: steady, actual: Fold(image: entry with { Look = entry.Look with { SelectedLook = entry.Look.SelectedLook + 1 } }));
        Assert.Equal(expected: steady, actual: Fold(image: entry with { Tail = entry.Tail with { Registers = new long[] { 7L, 9L } } }));
        Assert.Equal(expected: steady, actual: Fold(image: entry with { Tail = entry.Tail with { ContactFieldObservationCurrent = false } }));
        Assert.NotEqual(expected: steady, actual: Fold(image: entry with { Body = entry.Body with { Motion = entry.Body.Motion with { InMedium = !entry.Body.Motion.InMedium } } }));
        Assert.NotEqual(expected: steady, actual: Fold(image: entry with { Body = entry.Body with { Pose = entry.Body.Pose with { Yaw = (entry.Body.Pose.Yaw + FixedQ4816.One) } } }));
        Assert.NotEqual(expected: steady, actual: Fold(image: entry with { Admission = entry.Admission with { Facts = entry.Admission.Facts with { TravelTurn = FixedQ4816.FromRawBits(value: 1L) } } }));

        var asleep = entry with { Body = entry.Body with { Clocks = entry.Body.Clocks with { AsleepSinceTick = 5UL } } };

        Assert.NotEqual(expected: Fold(image: asleep), actual: Fold(image: asleep with { Tail = asleep.Tail with { ContactFieldObservationCurrent = false } }));
        Assert.NotEqual(
            expected: steady,
            actual: Fold(image: entry with { Tail = entry.Tail with { Profile = new WorldIdentityProjection(ColorHex: "#102030", Id: "visitor", MoveSpeed: null, Name: "Visitor", TurnSpeed: null) } })
        );
    }
}
