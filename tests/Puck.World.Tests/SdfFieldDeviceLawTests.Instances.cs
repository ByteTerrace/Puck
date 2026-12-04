using System.Numerics;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;
using Puck.Testing;
using Xunit;

namespace Puck.World.Tests;

/// <summary>
/// The walk the mesh bake samples a group through answers that group alone. The per-instance probe
/// (<c>Assets/Shaders/sdf-instance-field.comp.hlsl</c>) runs <c>mapCore</c> with one instance in its mask and no world
/// segment, as <c>sdf-mesh-bake.comp.hlsl</c> does, over programs of several instances: static instances the rigid plans
/// carry, static parts two of which share an asset, dynamic parts posed through the dynamic transforms, and beside them an
/// instance whose unscoped warp lowers the program's step scale. At every point of the lattice the answer, with the step
/// scale divided out, is the evaluator's over a program holding the selected instance alone, posed by translation and
/// rotation where the device poses it by its slot: its distance within <see cref="Tolerance"/>, its material, and the
/// selected instance as the answering one. The red leg selects every instance, and must miss the selected one's reference
/// somewhere, so the law sees another instance's answer.
/// </summary>
public sealed partial class SdfFieldDeviceLawTests {
    private const string InstanceKernelName = "sdf-instance-field.comp";
    // The words one leg's mask entry takes, the probe's FieldMaskEntryWords: one primary word, then its summary word.
    private const int MaskEntryWords = 2;

    // The dynamic parts' slots: each a position and an orientation, the rows TransformDynamic reads, and a lanes row.
    private static readonly (Vector3 Position, Quaternion Orientation)[] Slots = [
        (new Vector3(x: -0.45f, y: 0.2f, z: 0.1f), Quaternion.CreateFromYawPitchRoll(yaw: 0.6f, pitch: 0.2f, roll: -0.3f)),
        (new Vector3(x: 0.5f, y: -0.15f, z: -0.2f), Quaternion.CreateFromYawPitchRoll(yaw: -0.4f, pitch: 0.5f, roll: 0.1f)),
        (new Vector3(x: 0.05f, y: 0.45f, z: 0.55f), Quaternion.CreateFromYawPitchRoll(yaw: 1.1f, pitch: -0.2f, roll: 0.4f)),
    ];

    [Fact]
    public void AVulkanDeviceAnswersAMaskedGroupAsItsInstancesAloneDo() {
        using var device = HeadlessVulkanDevice.Create(applicationName: nameof(SdfFieldDeviceLawTests));

        VerifyInstances(
            backend: $"vulkan ({device.Name})",
            kernel: Kernel(extension: ".spv", name: InstanceKernelName),
            services: device.Services
        );
    }
    [Fact]
    public void ADirect3D12DeviceAnswersAMaskedGroupAsItsInstancesAloneDo() {
        using (var context = DirectXTestDevices.Hardware()) {
            VerifyInstances(
                backend: "directx",
                kernel: Kernel(extension: ".dxil", name: InstanceKernelName),
                services: context.Services
            );
        }
    }

    private static void VerifyInstances(string backend, byte[] kernel, Puck.Abstractions.Gpu.GpuDeviceServices services) {
        var legs = InstanceLegs();
        var masks = new uint[(legs.Count * MaskEntryWords)];

        for (var index = 0; (index < legs.Count); index++) {
            masks[(index * MaskEntryWords)] = legs[index].Mask;
            masks[((index * MaskEntryWords) + 1)] = ((legs[index].Mask != 0U) ? 1U : 0U);
        }

        var results = Run(
            kernel: kernel,
            legs: [.. legs.Select(selector: static leg => leg.Field)],
            masks: masks,
            name: InstanceKernelName,
            services: services,
            transforms: Transforms()
        );
        var failures = new List<string>();

        for (var index = 0; (index < legs.Count); index++) {
            var leg = legs[index];
            var worst = 0f;
            var worstPoint = 0;
            var materialMisses = 0;
            var instanceMisses = 0;

            for (var point = 0; (point < Points.Length); point++) {
                var result = results[((index * Points.Length) + point)];
                var miss = MathF.Abs(x: (result.X - leg.Field.Distances[point]));
                if (!(miss <= worst)) {
                    worst = miss;
                    worstPoint = point;
                }
                if (BitConverter.SingleToInt32Bits(value: result.Y) != leg.Field.Materials[point]) {
                    materialMisses++;
                }
                if (BitConverter.SingleToInt32Bits(value: result.Z) != leg.Selected) {
                    instanceMisses++;
                }
            }

            if (leg.Field.Swapped) {
                if (worst <= Tolerance) {
                    failures.Add(item: $"{leg.Field.Name}: every instance in the mask stayed within {Tolerance} of instance {leg.Selected} alone everywhere (worst {worst})");
                }
            } else if (!(worst <= Tolerance) || (materialMisses != 0) || (instanceMisses != 0)) {
                failures.Add(item: $"{leg.Field.Name}: worst distance miss {worst} at {Points[worstPoint]} (reference {leg.Field.Distances[worstPoint]}), {materialMisses} material miss(es), {instanceMisses} answer(s) from another instance");
            }
        }

        Assert.True(
            condition: (failures.Count == 0),
            userMessage: $"{backend}: {failures.Count} of {legs.Count} masked walk(s) disagree with their instance alone:{Environment.NewLine}{string.Join(separator: Environment.NewLine, values: failures)}"
        );
    }
    // The lane a morph pop reads, and each slot's value in it: distinct per slot, so a pop that reads another slot's lane
    // composes with another weight.
    private const int MorphLane = 1;
    private static readonly float[] MorphLanes = [0.25f, 0.5f, 0.75f];

    // The dynamic transforms: three rows a slot, its position, its orientation and its lanes.
    private static Vector4[] Transforms() => [.. Slots.Select(selector: static (slot, index) => (slot, index)).SelectMany(selector: static pair => new[] {
        new Vector4(value: pair.slot.Position, w: 0f),
        new Vector4(x: pair.slot.Orientation.X, y: pair.slot.Orientation.Y, z: pair.slot.Orientation.Z, w: pair.slot.Orientation.W),
        new Vector4(x: 0f, y: MorphLanes[pair.index], z: 0f, w: 0f),
    })];
    // Every leg: each instance of each program selected alone, then each program with every instance selected as its
    // red leg against its first instance.
    private static List<SdfInstanceLeg> InstanceLegs() {
        var legs = new List<SdfInstanceLeg>();

        foreach (var (name, instances) in InstancePrograms()) {
            var device = BuildInstances(instances: instances, posed: false, selected: null);

            for (var selected = 0; (selected < instances.Length); selected++) {
                var reference = new SdfFieldEvaluator(program: BuildInstances(instances: instances, posed: true, selected: selected), reading: SdfFieldReading.Render);
                var (distances, materials) = Reference(evaluator: reference);

                legs.Add(item: new SdfInstanceLeg(
                    Field: new SdfFieldLeg(Distances: distances, Materials: materials, Name: $"{name} instance {selected}", Words: device.CopyWords()),
                    Mask: (1U << selected),
                    Selected: selected
                ));
            }

            var first = legs[^instances.Length];

            legs.Add(item: first with {
                Field = first.Field with { Name = $"{name} every instance", Swapped = true },
                Mask = ((1U << instances.Length) - 1U),
            });
        }

        return legs;
    }
    // The programs: each instance emits itself into a builder with a material, posed either by its dynamic slot (the
    // device's program) or by the translation and rotation that slot holds (the reference's).
    private static IEnumerable<(string Name, SdfInstanceSpec[] Instances)> InstancePrograms() {
        var plate = new Vector3(x: 0.35f, y: 0.3f, z: 0.25f);

        yield return ("rigid", [
            Static(center: new Vector3(x: -0.45f, y: 0f, z: 0f), radius: 0.6f, emit: (b, m) => b.Translate(offset: new Vector3(x: -0.45f, y: 0f, z: 0f)).Rotate(rotation: Slots[0].Orientation).Box(halfExtents: plate, material: m, round: 0.05f)),
            Static(center: new Vector3(x: 0.45f, y: 0.1f, z: 0f), radius: 0.45f, emit: (b, m) => b.Translate(offset: new Vector3(x: 0.45f, y: 0.1f, z: 0f)).Sphere(material: m, radius: 0.4f)),
            Static(center: new Vector3(x: 0f, y: 0.55f, z: 0.3f), radius: 0.6f, emit: (b, m) => b.Translate(offset: new Vector3(x: 0f, y: 0.55f, z: 0.3f)).Rotate(rotation: Slots[1].Orientation).Box(halfExtents: new Vector3(x: 0.5f, y: 0.1f, z: 0.2f), material: m, round: 0.02f)),
        ]);
        // Poses the rigid plan carries beyond a similarity: a rotation after a mirror (composed as its conjugate), a
        // stretch after a rotation (the leaf's per-axis scale, with no sphere), and an elongation in a fold run.
        yield return ("rigid-mirrors-and-stretches", [
            Static(center: new Vector3(x: -0.45f, y: 0f, z: 0f), radius: 0.8f, emit: (b, m) => b.Translate(offset: new Vector3(x: -0.45f, y: 0f, z: 0f)).Rotate(rotation: Slots[0].Orientation)
                .MirrorX().Rotate(rotation: Slots[1].Orientation).Translate(offset: new Vector3(x: 0.1f, y: 0.05f, z: 0f)).Box(halfExtents: plate, material: m, round: 0.05f)),
            Static(center: new Vector3(x: 0.45f, y: 0f, z: 0f), radius: 1f, emit: (b, m) => b.Translate(offset: new Vector3(x: 0.45f, y: 0f, z: 0f)).Rotate(rotation: Slots[2].Orientation)
                .Scale(scale: new Vector3(x: 1f, y: 1.6f, z: 0.7f)).Translate(offset: new Vector3(x: 0f, y: 0.05f, z: 0f)).Box(halfExtents: plate, material: m, round: 0.05f)),
            Static(center: new Vector3(x: 0f, y: 0.5f, z: 0.2f), radius: 0.6f, emit: (b, m) => b.Translate(offset: new Vector3(x: 0f, y: 0.5f, z: 0.2f))
                .Elongate(extents: new Vector3(x: 0.2f, y: 0f, z: 0.1f)).Rotate(rotation: Slots[0].Orientation).Sphere(material: m, radius: 0.25f)),
        ]);
        yield return ("static-parts", [
            Part(center: Vector3.Zero, radius: 0.6f, emit: (b, m) => b.Box(halfExtents: plate, material: m, round: 0.05f)),
            Part(center: Vector3.Zero, radius: 0.65f, emit: (b, m) => b.Sphere(material: m, radius: 0.6f)),
            Part(center: Vector3.Zero, radius: 0.6f, emit: (b, m) => b.Box(halfExtents: plate, material: m, round: 0.05f)),
        ]);
        yield return ("dynamic-parts", [
            Dynamic(slot: 0, radius: 0.6f, emit: (b, m) => b.Box(halfExtents: plate, material: m, round: 0.05f)),
            Dynamic(slot: 1, radius: 0.6f, emit: (b, m) => b.Box(halfExtents: plate, material: m, round: 0.05f)),
            Dynamic(slot: 2, radius: 0.5f, emit: (b, m) => b.Sphere(material: m, radius: 0.45f)),
        ]);
        // Dynamic chains the rigid plan carries. A pose after the slot keeps a scoped instance from compiling to a part:
        // its segment ends with the scope's pop, the plan's tail, and is followed by the next instance's push.
        yield return ("dynamic-posed-scopes", [
            Dynamic(slot: 0, radius: 0.8f, emit: (b, m) => b.Translate(offset: new Vector3(x: 0.1f, y: -0.05f, z: 0f)).Rotate(rotation: Slots[1].Orientation).Box(halfExtents: plate, material: m, round: 0.05f)),
            Dynamic(slot: 1, radius: 0.8f, emit: (b, m) => b.Translate(offset: new Vector3(x: -0.1f, y: 0.05f, z: 0.1f)).Scale(scale: new Vector3(value: 1.25f)).Sphere(material: m, radius: 0.35f)),
            Dynamic(slot: 2, radius: 0.8f, emit: (b, m) => b.Translate(offset: new Vector3(x: 0f, y: 0.1f, z: -0.1f)).Rotate(rotation: Slots[0].Orientation).Rotate(rotation: Slots[2].Orientation).Box(halfExtents: new Vector3(x: 0.4f, y: 0.12f, z: 0.2f), material: m, round: 0.02f)),
        ]);
        // An unscoped posed chain followed by a scoped instance's push, then a fold run after the slot.
        yield return ("dynamic-chains", [
            Dynamic(slot: 0, radius: 0.8f, scoped: false, emit: (b, m) => b.Translate(offset: new Vector3(x: 0.1f, y: -0.05f, z: 0f)).Rotate(rotation: Slots[2].Orientation).Box(halfExtents: plate, material: m, round: 0.05f)),
            Dynamic(slot: 1, radius: 0.8f, emit: (b, m) => b.Translate(offset: new Vector3(x: -0.1f, y: 0.05f, z: 0.1f)).Scale(scale: new Vector3(value: 0.8f)).Box(halfExtents: plate, material: m, round: 0.05f)),
            Dynamic(slot: 2, radius: 1.5f, scoped: false, emit: (b, m) => b.SymmetryPlane(normal: Vector3.UnitX, offset: 0.1f).Translate(offset: new Vector3(x: 0.15f, y: 0f, z: 0f))
                .RepeatLimited(start: -new Vector3(x: 1f, y: 0f, z: 0f), stop: new Vector3(x: 1f, y: 0f, z: 0f), spacing: new Vector3(x: 0.3f, y: 1f, z: 1f)).Translate(offset: new Vector3(x: 0f, y: 0.05f, z: 0f))
                .Rotate(rotation: Slots[0].Orientation).Box(halfExtents: new Vector3(x: 0.1f, y: 0.15f, z: 0.12f), material: m, round: 0.02f)),
        ]);
        // Morph pops whose weight is the lane of the scope's last chain's slot, as the chains around the pop move between
        // the rigid walk and the generic loop: a rigid chain hands its slot to its tail's pop, a generic chain carries its
        // own, and a static rigid chain after a generic one hands no slot, so its pop reads no lane. Each morph instance
        // opens with its outer scope's lone push, which joins the entry after it as that rigid plan's head; the first
        // instance's push joins a chain that would otherwise be bounded, and the joined entry evaluates always.
        // A rotation after a stretch is what keeps a chain on the generic loop: the plan's pose cannot carry it.
        var stretch = new Vector3(x: 1f, y: 1.4f, z: 1f);
        var turn = Slots[2].Orientation;

        yield return ("morph-pops", [
            new SdfInstanceSpec(Emit: (b, m, _) => b.BeginInstance(boundCenter: Vector3.Zero, boundRadius: 1.5f).PushField()
                .ResetPoint().Translate(offset: new Vector3(x: 0.4f, y: 0.4f, z: 0f)).Sphere(material: m, radius: 0.3f)
                .ResetPoint().Translate(offset: new Vector3(x: -0.4f, y: -0.3f, z: 0.1f)).Rotate(rotation: Slots[0].Orientation).Box(halfExtents: plate, material: m, round: 0.05f)
                .PopField().EndInstance()),
            MorphPop(baseOffset: new Vector3(x: -0.5f, y: 0f, z: 0f), readSlot: 0, chains: [
                (b, m, posed) => Ride(b: b, posed: posed, slot: 0).Translate(offset: new Vector3(x: 0.05f, y: 0f, z: 0f)).Rotate(rotation: Slots[1].Orientation).Box(halfExtents: plate, material: m, round: 0.05f),
            ]),
            MorphPop(baseOffset: new Vector3(x: 0.5f, y: 0f, z: 0f), readSlot: 1, chains: [
                (b, m, posed) => Ride(b: b, posed: posed, slot: 1).Scale(scale: stretch).Rotate(rotation: turn).Box(halfExtents: plate, material: m, round: 0.05f),
            ]),
            MorphPop(baseOffset: new Vector3(x: 0f, y: -0.5f, z: 0f), readSlot: 2, chains: [
                (b, m, posed) => Ride(b: b, posed: posed, slot: 0).Translate(offset: new Vector3(x: 0f, y: 0.05f, z: 0f)).Sphere(material: m, radius: 0.3f),
                (b, m, posed) => Ride(b: b, posed: posed, slot: 2).Scale(scale: stretch).Rotate(rotation: turn).Box(halfExtents: plate, material: m, round: 0.05f),
            ]),
            MorphPop(baseOffset: new Vector3(x: 0f, y: 0.5f, z: 0f), readSlot: 0, chains: [
                (b, m, posed) => Ride(b: b, posed: posed, slot: 2).Scale(scale: stretch).Rotate(rotation: turn).Sphere(material: m, radius: 0.3f),
                (b, m, posed) => Ride(b: b, posed: posed, slot: 0).Translate(offset: new Vector3(x: -0.05f, y: 0f, z: 0f)).Rotate(rotation: Slots[2].Orientation).Box(halfExtents: plate, material: m, round: 0.05f),
            ]),
            MorphPop(baseOffset: new Vector3(x: 0f, y: 0f, z: 0.5f), readSlot: null, chains: [
                (b, m, posed) => Ride(b: b, posed: posed, slot: 1).Scale(scale: stretch).Rotate(rotation: turn).Sphere(material: m, radius: 0.35f),
                (b, m, _) => b.Translate(offset: new Vector3(x: 0.1f, y: 0f, z: 0.2f)).Box(halfExtents: plate, material: m, round: 0.05f),
            ]),
        ]);
        yield return ("beside-a-warp", [
            Static(center: new Vector3(x: -0.45f, y: 0f, z: 0f), radius: 0.6f, emit: (b, m) => b.Translate(offset: new Vector3(x: -0.45f, y: 0f, z: 0f)).Box(halfExtents: plate, material: m, round: 0.05f)),
            Dynamic(slot: 1, radius: 0.6f, emit: (b, m) => b.Box(halfExtents: plate, material: m, round: 0.05f)),
            new SdfInstanceSpec(
                Emit: (b, m, _) => b.BeginInstance(boundCenter: new Vector3(x: 0.3f, y: -0.6f, z: 0f), boundRadius: 0.7f).ResetPoint()
                    .Translate(offset: new Vector3(x: 0.3f, y: -0.6f, z: 0f)).DomainWarp(amplitude: 0.12f, frequency: new Vector3(value: 2.5f))
                    .Box(halfExtents: plate, material: m, round: 0.05f).EndInstance()
            ),
        ]);
        yield return ("shared-mirrored-root", [
            new SdfInstanceSpec(Emit: (b, m, posed) => {
                var pose = Slots[0];
                _ = b.BeginInstance(boundCenter: pose.Position, boundRadius: 1.5f).PushField();
                _ = MirrorRoot().Translate(offset: new Vector3(x: -0.5f, y: 0f, z: 0f)).Box(halfExtents: plate, material: m, round: 0f);
                _ = MirrorRoot().Translate(offset: new Vector3(x: 0.5f, y: 0f, z: 0f)).Sphere(radius: 0.3f, material: m);
                return b.PopField().EndInstance();

                SdfProgramBuilder MirrorRoot() {
                    _ = b.ResetPoint();
                    _ = posed ? b.Translate(offset: pose.Position).Rotate(rotation: pose.Orientation) : b.TransformDynamic(slot: 0);
                    return b.Scale(scale: new Vector3(value: 1.2f)).MirrorX();
                }
            }),
            Static(center: Vector3.Zero, radius: 0.65f, emit: (b, m) => b.Sphere(material: m, radius: 0.6f)),
        ]);
    }
    private static SdfInstanceSpec Static(Vector3 center, float radius, Func<SdfProgramBuilder, int, SdfProgramBuilder> emit) => new(
        Emit: (b, m, _) => emit(arg1: b.BeginInstance(boundCenter: center, boundRadius: radius).ResetPoint(), arg2: m).EndInstance()
    );
    // A part: a whole instance that is one field scope of reset chains, which the program compiles to a part program.
    private static SdfInstanceSpec Part(Vector3 center, float radius, Func<SdfProgramBuilder, int, SdfProgramBuilder> emit) => new(
        Emit: (b, m, _) => emit(arg1: b.BeginInstance(boundCenter: center, boundRadius: radius).PushField().ResetPoint(), arg2: m).PopField().EndInstance()
    );
    // A dynamic instance riding a slot, one field scope unless unscoped: on the device the slot's transform poses it; in
    // the reference, the translation and rotation the slot holds, applied as TransformDynamic applies them.
    private static SdfInstanceSpec Dynamic(int slot, float radius, Func<SdfProgramBuilder, int, SdfProgramBuilder> emit, bool scoped = true) => new(
        Emit: (b, m, posed) => {
            SdfProgramBuilder Open(SdfProgramBuilder instance) => (scoped ? instance.PushField() : instance).ResetPoint();
            SdfProgramBuilder Close(SdfProgramBuilder instance) => (scoped ? instance.PopField() : instance);

            return (posed
                ? Close(instance: emit(arg1: Open(instance: b.BeginInstance(boundCenter: Slots[slot].Position, boundRadius: radius))
                    .Translate(offset: Slots[slot].Position).Rotate(rotation: Slots[slot].Orientation), arg2: m)).EndInstance()
                : b.DynamicInstance(boundOffset: Vector3.Zero, boundRadius: radius, slot: slot,
                    emit: instance => Close(instance: emit(arg1: Open(instance: instance).TransformDynamic(slot: slot), arg2: m))));
        }
    );
    // A chain riding a slot: on the device the slot's transform; in the reference, the translation and rotation it holds.
    private static SdfProgramBuilder Ride(SdfProgramBuilder b, bool posed, int slot) => (posed
        ? b.Translate(offset: Slots[slot].Position).Rotate(rotation: Slots[slot].Orientation)
        : b.TransformDynamic(slot: slot));
    // A static instance of two scopes: an outer union scope (its lone leading push), a base sphere, then a morph scope of
    // the chains, each from its own reset, whose pop weighs the lane of readSlot, the slot the generic walk's chain holds
    // at the pop (none for a static last chain). The reference reads every lane as zero, so it carries that weight in the
    // morph's thresholds instead: from -w to 1 - w answers w at a zero lane, where the device's 0 to 1 answers the lane.
    private static SdfInstanceSpec MorphPop(Vector3 baseOffset, int? readSlot, Func<SdfProgramBuilder, int, bool, SdfProgramBuilder>[] chains) => new(
        Emit: (b, m, posed) => {
            var weight = ((readSlot is { } slot) ? MorphLanes[slot] : 0f);

            _ = b.BeginInstance(boundCenter: Vector3.Zero, boundRadius: 2.5f).PushField().ResetPoint().Translate(offset: baseOffset).Sphere(material: m, radius: 0.3f)
                .PushFieldMorph(from: (posed ? -weight : 0f), laneIndex: MorphLane, to: (posed ? (1f - weight) : 1f));
            foreach (var chain in chains) {
                _ = chain(arg1: b.ResetPoint(), arg2: m, arg3: posed);
            }

            return b.PopField().PopField().EndInstance();
        }
    );
    // A program of the instances, each with a material of its own, or of the selected one alone with the material it has
    // in the whole program.
    private static SdfProgram BuildInstances(SdfInstanceSpec[] instances, bool posed, int? selected) {
        var builder = new SdfProgramBuilder();
        var materials = instances.Select(selector: (_, index) => builder.AddMaterial(material: new SdfMaterial(Albedo: new Vector3(x: (index + 1) * 0.25f, y: 0.5f, z: 0.5f)))).ToArray();

        for (var index = 0; (index < instances.Length); index++) {
            if ((selected is null) || (selected == index)) {
                _ = instances[index].Emit(arg1: builder, arg2: materials[index], arg3: posed);
            }
        }

        return builder.Build();
    }

    // One instance of a program and how it emits itself.
    private sealed record SdfInstanceSpec(Func<SdfProgramBuilder, int, bool, SdfProgramBuilder> Emit);
    // One masked walk: the program, its selected instance alone, and the mask.
    private sealed record SdfInstanceLeg(SdfFieldLeg Field, uint Mask, int Selected);
}
