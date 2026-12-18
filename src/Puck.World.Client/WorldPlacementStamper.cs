using System.Numerics;
using Puck.World.Authoring;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;
using Puck.Text;

namespace Puck.World.Client;

/// <summary>
/// Emits the world's STATIC placements into the program under construction — each materialized pattern or reflected
/// copy is a static <see cref="SdfProgramBuilder.BeginInstance"/> whose shapes replay the referenced creation's shape
/// list with the full placement transform baked into every shape's own segment. Animated placements (framed creations)
/// are NOT emitted here — they ride <see cref="WorldCreationInstances"/>'s reserved dynamic pool. A prototype's inline mesh
/// (<see cref="WorldPrototype.Mesh"/>) becomes one <see cref="SdfMeshDraw"/> per static placement instance.
/// </summary>
/// <remarks>Text runs share the same instance and transform as their creation and resolve through the world's packed
/// font catalog. They count in <see cref="CreationDocument.StampShapeCount"/> like every other emitted shape.</remarks>
public static partial class WorldPlacementStamper {
    /// <summary>Returns the key a scene names one emitted object by across the programs it emits
    /// (<see cref="SdfProgramBuilder.BeginObject(ulong)"/>): what the object is (its kind, the row or body it stands for, the
    /// creation it wears) and its ordinal among that row's objects, never where it falls in the program, so the same object
    /// keeps its key whatever comes or goes before it.</summary>
    /// <param name="kind">The kind of object, which keeps a row's objects apart from a body's.</param>
    /// <param name="id">The row, placement or creation id it stands for.</param>
    /// <param name="ordinal">The object's ordinal among that id's objects: a static placement's copy, a body's index.</param>
    /// <returns>The key, never zero.</returns>
    public static ulong ObjectKey(string kind, string? id, long ordinal) {
        var hash = Puck.Maths.ProbeHash.Create();

        hash.Add(value: kind);
        hash.Add(value: id);
        hash.Add(value: ordinal);
        return ((hash.Value == 0UL) ? 1UL : hash.Value);
    }
    /// <summary>Emits every static copy of the placements as its contact lowering (<see cref="WorldSolidContact"/>): the
    /// static solid a CPU query reads, the field the authority's colliders are compiled from rather than the drawn
    /// program, whose source tiles and render-only parts no query should walk.</summary>
    /// <param name="builder">The target field stream.</param>
    /// <param name="definition">The world supplying creations and placement frames.</param>
    /// <param name="placements">The placements; a row that is no static stamp (<see cref="IsStaticStamp"/>) emits
    /// nothing.</param>
    /// <param name="owners">Receives, for every bounded copy emitted, the id of the placement the copy is of by the part
    /// key of the copy's instance (<see cref="SdfInstanceRange.Part"/>), so a reader of the built field names the
    /// placement an instance stands for; <see langword="null"/> keys no instance.</param>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/>, <paramref name="definition"/> or
    /// <paramref name="placements"/> is <see langword="null"/>.</exception>
    public static void EmitContact(SdfProgramBuilder builder, WorldDefinition definition, IReadOnlyList<WorldPlacement> placements, Dictionary<ulong, string>? owners = null) {
        ArgumentNullException.ThrowIfNull(argument: builder);
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: placements);

        var seed = (definition.Generation?.WorldSeed ?? 0UL);
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        for (var index = 0; (index < placements.Count); index++) {
            var placement = placements[index];

            if ((WorldDefinitionRows.FindCreation(creations: definition.Creations, id: placement.ShownPrototypeId) is not { } creation) || !IsStaticStamp(creation: creation, placement: placement)) {
                continue;
            }

            var stamp = WorldPlacementStamp.Resolve(definition, placement, worldSeed: seed);
            var id = placement.Id;

            WorldSolidContact.Emit(builder: builder, document: creation.EngineDocument, stamp: stamp, margin: (placement.Solid?.Margin ?? 0f), material: material,
                objectOf: ((owners is null) ? null : copy => ObjectKey(id: id, kind: "contact", ordinal: copy)));
            if (owners is not null) {
                for (var copy = 0; (copy < stamp.Instances.Length); copy++) {
                    owners[SdfProgramBuilder.PartKey(objectKey: ObjectKey(id: id, kind: "contact", ordinal: copy), ordinal: 0)] = id;
                }
            }
        }
    }
    /// <summary>Retains the static placements the contact evaluator can read. An unsupported placement excludes only
    /// itself, so a render-only fold cannot disable surface probes throughout the world.</summary>
    /// <param name="definition">The world supplying prototypes and placement frames.</param>
    /// <param name="placements">The candidate placements.</param>
    /// <param name="excluded">Receives each excluded placement and its evaluator refusal, when supplied.</param>
    /// <returns>The placements admitted by the same emission and evaluator used by the composed query field.</returns>
    public static IReadOnlyList<WorldPlacement> Queryable(WorldDefinition definition, IReadOnlyList<WorldPlacement> placements, Action<WorldPlacement, string>? excluded = null) {
        var usable = new List<WorldPlacement>();
        var seed = (definition.Generation?.WorldSeed ?? 0UL);

        foreach (var placement in placements) {
            var creation = WorldDefinitionRows.FindCreation(creations: definition.Creations, id: placement.ShownPrototypeId);
            var stamp = WorldPlacementStamp.Resolve(definition, placement, worldSeed: seed);
            var frame = stamp.Frame;

            // Emission also reads the composed parent frame and seeded pattern. The child row can stay identical
            // while either changes, including moving a previously admitted instance outside the evaluator's frame.
            if (!QueryVerdicts.TryGetValue(key: placement, value: out var verdict) || !ReferenceEquals(objA: verdict.Creation, objB: creation) ||
                (verdict.Frame != frame) || (verdict.Seed != seed) || !ReferenceEquals(objA: verdict.Stamp, objB: stamp)) {
                string? refusal = null;

                try {
                    var builder = new SdfProgramBuilder();

                    EmitContact(builder: builder, definition: definition, placements: [placement]);

                    var program = builder.Build();
                    var queryFrame = ((double)new SdfFieldEvaluator(program: program).Frame);

                    // The composed field answers only inside the least of its parts' frames, so a placement its own
                    // field cannot answer at would refuse every query in the world.
                    foreach (var instance in program.Instances) {
                        if ((Math.Abs(value: instance.Center.X) > queryFrame) || (Math.Abs(value: instance.Center.Y) > queryFrame) || (Math.Abs(value: instance.Center.Z) > queryFrame)) {
                            refusal = $"its field answers only within {queryFrame.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)} of the origin, short of the copy at {instance.Center.ToString(format: null, formatProvider: System.Globalization.CultureInfo.InvariantCulture)}";
                            break;
                        }
                    }
                } catch (ArgumentException exception) {
                    refusal = exception.Message.ReplaceLineEndings(replacementText: " ");
                }

                verdict = new QueryVerdict(
                    Creation: creation,
                    Frame: frame,
                    Refusal: refusal,
                    Seed: seed,
                    Stamp: stamp
                );
                QueryVerdicts.AddOrUpdate(key: placement, value: verdict);
            }

            if (verdict.Refusal is { } reason) {
                excluded?.Invoke(placement, reason);
            } else {
                usable.Add(item: placement);
            }
        }

        return usable;
    }

    // Each placement row's evaluator verdict and the external inputs its emission read.
    private static readonly Puck.Abstractions.CodeDerivedTable<WorldPlacement, QueryVerdict> QueryVerdicts = new();

    private sealed record QueryVerdict(WorldPrototype? Creation, CompiledPlacementFrame Frame, CompiledPlacementStamp Stamp, ulong Seed, string? Refusal);

    // The instance-bound slack past a creation's own reach (a contract of the tile cull, not a policy: a too-tight
    // bound CLIPS real geometry at masked tile edges; a fat one only costs a rare extra evaluation).
    private const float PlacementBoundMargin = 0.4f;

    // Probe instances are spaced far apart so the program's segment-merge pass can never collapse consecutive probe
    // segments — a merged probe would under-reserve the segment directory a real scattered world needs (contract).

    // Each inline prototype mesh's engine-frame SdfMesh, keyed by the immutable mesh record (MeshOf).
    private static readonly Puck.Abstractions.CodeDerivedTable<WorldPrototypeMesh, SdfMesh> Meshes = new();

    /// <summary>Registers a creation's palette (16-slot clamp) with an optional tint lerp, returning program-relative
    /// material ids indexed like the creation's own palette slots.</summary>
    /// <param name="builder">The program builder.</param>
    /// <param name="colors">The colors the build bakes, which a state-bound palette color resolves through.</param>
    /// <param name="document">The creation document.</param>
    /// <param name="tint">The albedo tint (color + blend), or <see langword="null"/>.</param>
    /// <param name="pool">A pooled placement's root dynamic slot and placement scale, which parented paints ride; <see langword="null"/> for a
    /// static placement.</param>
    /// <param name="hidden">The shapes the isolation hides, whose parented paints are dropped, or <see langword="null"/>.</param>
    /// <param name="motion">The actual shape-to-motion-owner slot mapping.</param>
    /// <param name="instance">The instance the placement stands for, whose state a paint spelling the instance token
    /// reads (<see cref="WorldPlacementInstances"/>), or -1 for none.</param>
    internal static int[] RegisterPalette(SdfProgramBuilder builder, WorldBakedColors colors, CreationDocument document, (Vector3 Color, float Blend)? tint, (int RootSlot, float Scale)? pool = null, bool[]? hidden = null, CreationMotionPlan? motion = null, int instance = -1) {
        var ids = new int[PaletteLength(document: document)];

        FillPalette(
            builder: builder,
            colors: colors,
            document: document,
            hidden: hidden,
            ids: ids,
            instance: instance,
            motion: motion,
            pool: pool,
            tint: tint
        );

        return ids;
    }
    // The material ids a creation's palette registers: its slots up to the 16-slot clamp, and one when it has none.
    internal static int PaletteLength(CreationDocument document) =>
        Math.Max(
            val1: Math.Min(
                val1: (document.Palette?.Count ?? 0),
                val2: CreationDocument.PaletteSize
            ),
            val2: 1
        );
    // Registers a creation's palette into ids, which holds PaletteLength(document) entries.
    // A paint spelling the instance token reads instance `instance`'s state (WorldPlacementInstances), -1 for none.
    internal static void FillPalette(SdfProgramBuilder builder, WorldBakedColors colors, CreationDocument document, (Vector3 Color, float Blend)? tint, Span<int> ids, (int RootSlot, float Scale)? pool = null, bool[]? hidden = null, CreationMotionPlan? motion = null, int instance = -1) {
        var palette = (document.Palette ?? []);
        var count = Math.Min(
            val1: palette.Count,
            val2: CreationDocument.PaletteSize
        );

        for (var index = 0; (index < ids.Length); index++) {
            var entry = ((index < count)
                ? palette[index]
                : null
            );
            var albedo = colors.Resolve(
                fallback: new Vector3(value: 0.7f),
                value: entry?.Color
            );

            if (tint is { } applied) {
                albedo = Vector3.Lerp(
                    amount: applied.Blend,
                    value1: albedo,
                    value2: applied.Color
                );
            }

            ids[index] = builder.AddMaterial(material: WorldSurfaceMaterials.Resolve(
                entry: entry,
                albedo: albedo,
                colors: colors,
                scale: (pool?.Scale ?? 1f),
                paints: Paints(colors: colors, document: document, entry: entry, hidden: hidden, instance: instance, motion: motion, pool: pool)
            ));
        }
    }

    // A palette slot's paints. A creation resolves a parented paint into its parent's motion-owner frame and
    // scales it by the placement; a static placement shares one palette across its placements and has no slot, so it
    // draws only the paints that ride the winning frame, as authored. A paint parented to a shape the isolation hides
    // goes with it.
    private static SdfPaint[]? Paints(WorldBakedColors colors, CreationDocument document, PaletteEntryDocument? entry, (int RootSlot, float Scale)? pool, bool[]? hidden, CreationMotionPlan? motion, int instance) {
        if (entry?.Paints is not { Count: > 0 } paints) {
            return null;
        }

        var shapes = (document.Shapes ?? []);
        var resolved = new List<SdfPaint>(capacity: paints.Count);

        foreach (var paint in paints) {
            var text = colors.SurfaceTextSlot(instance: instance, paint: paint);
            var color = colors.AtInstance(instance: instance, token: paint.Color);

            if (paint.Parent is not { } parent) {
                resolved.Add(item: paint.ToPaint(color: color, resolve: colors.LayerColor, scale: (pool?.Scale ?? 1f), text: text, whole: colors.Whole));

                continue;
            }
            if (pool is not { } frames) {
                continue;
            }

            // The canonicalizer refuses a parent that names no shape, so the parent is found.
            var shapeIndex = 0;

            while (!string.Equals(a: shapes[shapeIndex].Name?.Value, b: parent, comparisonType: StringComparison.Ordinal)) {
                shapeIndex++;
            }
            if ((hidden is not null) && hidden[shapeIndex]) {
                continue;
            }
            var authored = paint.ToPaint(color: color, resolve: colors.LayerColor, scale: frames.Scale, slot: (frames.RootSlot + (motion?.ShapeSlots[shapeIndex] ?? 0)), text: text, whole: colors.Whole);
            var shape = shapes[shapeIndex];

            resolved.Add(item: authored with {
                Origin = ((shape.Position.Value * frames.Scale) + Vector3.Transform(authored.Origin, shape.Rotation.Value)),
                Rotation = Quaternion.Normalize(value: (shape.Rotation.Value * authored.Rotation)),
            });
        }

        return [.. resolved];
    }

    // Material layers authored in the old winning shape frame are composed into its motion owner's frame.
    internal static int MaterialForShape(SdfProgramBuilder builder, int material, ShapeDocument shape, float scale, bool rigid = false) {
        if (material >= SdfProgramBuilder.ScreenMaterialId) { return material; }
        var source = builder.MaterialAt(index: material);

        if ((source.Inset is null) && (source.Paints is not { Count: > 0 })) { return material; }
        var rotation = shape.Rotation.Value;
        var origin = (shape.Position.Value * scale);
        var inset = ((source.Inset is { } layer) ? layer with {
            Origin = (origin + Vector3.Transform(layer.Origin, rotation)),
            Rotation = Quaternion.Normalize(value: (rotation * layer.Rotation)),
        } : null);
        var paints = source.Paints?.Select(selector: paint => ((paint.Slot == SdfPaint.WinningFrame) ? paint with {
            Origin = (origin + Vector3.Transform(paint.Origin, rotation)),
            Rotation = Quaternion.Normalize(value: (rotation * paint.Rotation)),
        } : (rigid ? paint with { Slot = SdfPaint.WinningFrame } : paint))).ToArray();

        return builder.AddMaterial(material: source with { Inset = inset, Paints = paints });
    }
    // A static instance bakes the placement frame (and, for a parented volume, the parent shape's rest pose) into
    // the volume itself: no slot moves it. A mirrored copy keeps the unmirrored frame — a flow column is
    // symmetric about its own axis, so only its offset would differ, and the mirror plane is not applied here.
    internal static void AppendStaticVolumes(CreationDocument creation, Vector3 origin, Quaternion rotation, float scale, ICollection<SdfVolume>? volumes, bool[]? hidden) {
        if (
            (volumes is null) ||
            (creation.Volumes is not { Count: > 0 } authored)
        ) {
            return;
        }

        for (var position = 0; (position < authored.Count); position++) {
            if (!WorldShapeIsolation.TryAdmitVolume(
                creation: creation,
                hidden: hidden,
                parentIndex: out var parentIndex,
                position: position,
                volume: out var volume
            )) {
                continue;
            }

            var frameOrigin = origin;
            var frameRotation = rotation;

            if (parentIndex >= 0) {
                var shape = creation.Shapes![parentIndex];

                frameOrigin = (origin + Vector3.Transform(
                    rotation: rotation,
                    value: (shape.Position.Value * scale)
                ));
                frameRotation = Quaternion.Normalize(value: (rotation * shape.Rotation.Value));
            }

            volumes.Add(item: volume.ToVolume(
                dynamicSlot: SdfProgram.NoDynamicTransformSlot,
                origin: frameOrigin,
                rotation: frameRotation,
                scale: scale
            ));
        }
    }

    // A static instance's mesh draw, appended when the placement carries a mesh and the caller collects draws. Its
    // identity is its scope, its placement and its order among the placement's draws, which a rebuild that keeps the
    // placement keeps, so an edited placement's draw reads its edit as motion.
    private static void AppendMeshDraw(SdfMesh? mesh, int material, Vector3 origin, Quaternion rotation, float scale, Vector3? reflectionNormal, ICollection<SdfMeshDraw>? meshDraws, string? scope, string placement, int firstMesh) {
        if ((mesh is null) || (meshDraws is null)) {
            return;
        }

        meshDraws.Add(item: MeshDrawOf(
            identity: new StaticMeshIdentity(
                Ordinal: (meshDraws.Count - firstMesh),
                Placement: placement,
                Scope: scope
            ),
            material: material,
            mesh: mesh,
            origin: origin,
            reflectionNormal: reflectionNormal,
            rotation: rotation,
            scale: scale
        ));
    }

    internal readonly record struct StaticMeshIdentity(string? Scope, string Placement, int Ordinal);

    /// <summary>Poses a prototype's mesh as a draw: its engine-frame triangles under a uniform scale, an optional mirror (a
    /// plane through the origin in the local frame, as the shapes reflect), then the rotation and the origin, composed in
    /// the row-vector convention <see cref="SdfMeshDraw"/> carries. A static placement and a stamp-pool root pose it
    /// alike. Under a mirror a closed mesh draws with its windings reversed, so its faces stay outward for the opaque
    /// pass; the mirrored matrix then makes it a thin caster in a cascade's exit layer
    /// (<see cref="SdfMeshDraw.EnclosesSolid"/>).</summary>
    /// <param name="mesh">The prototype's mesh (<see cref="MeshOf"/>).</param>
    /// <param name="material">The engine material the mesh's palette entry registered as.</param>
    /// <param name="origin">The world-space origin.</param>
    /// <param name="rotation">The orientation.</param>
    /// <param name="scale">The uniform scale.</param>
    /// <param name="identity">The draw's identity across frames (<see cref="SdfMeshDraw.Identity"/>).</param>
    /// <param name="reflectionNormal">The mirror plane's normal, or <see langword="null"/> for none.</param>
    /// <returns>The draw.</returns>
    internal static SdfMeshDraw MeshDrawOf(SdfMesh mesh, int material, Vector3 origin, Quaternion rotation, float scale, object identity, Vector3? reflectionNormal = null) {
        var local = Matrix4x4.CreateScale(scale: scale);

        if (reflectionNormal is { } normal) {
            local *= Matrix4x4.CreateReflection(value: new Plane(
                d: 0f,
                normal: Vector3.Normalize(value: normal)
            ));
        }

        return new SdfMeshDraw(
            identity: identity,
            material: material,
            mesh: (((reflectionNormal is not null) && mesh.Encloses) ? Mirrored(mesh: mesh) : mesh),
            objectToWorld: ((local * Matrix4x4.CreateFromQuaternion(quaternion: rotation)) * Matrix4x4.CreateTranslation(position: origin))
        );
    }
    /// <summary>The engine-frame <see cref="SdfMesh"/> of an inline prototype mesh, converted once: prototype rows are
    /// replaced, never mutated, so every placement, stamp and rebuild of one row shares one mesh. An authored mesh has no
    /// winding contract, and the opaque mesh pass culls back faces (<c>GpuCullMode.Back</c>), as the bake's meshes,
    /// wound outward, need. Triangles that close a volume, each edge between exactly two of them wound opposite ways
    /// (<see cref="ClosedOutward"/>), are wound outward as the bake's are and enclose a solid
    /// (<see cref="SdfMesh.Encloses"/>); any other mesh carries each triangle in both windings, so whichever side faces
    /// the camera draws, and bounds no solid.</summary>
    /// <param name="mesh">The prototype's inline mesh.</param>
    /// <returns>The shared mesh.</returns>
    internal static SdfMesh MeshOf(WorldPrototypeMesh mesh) => Meshes.GetValue(
        derive: static authored => {
            var positions = authored.Vertices.ToArray();

            return ((ClosedOutward(indices: authored.Indices, positions: positions) is { } outward)
                ? new SdfMesh(indices: outward, positions: positions)
                : new SdfMesh(indices: TwoSided(indices: authored.Indices), positions: positions) { Encloses = false });
        },
        key: mesh
    );

    // A closed mesh drawn under a mirror: the same triangles with each one's winding reversed, which the mirror reverses
    // back, so its faces stay outward where it is drawn.
    private static SdfMesh Mirrored(SdfMesh mesh) => MirroredMeshes.GetValue(key: mesh, derive: static closed => {
        // An authored mesh is managed: its planes are arrays the mirrored mesh shares.
        using var held = closed.Hold();
        var indices = held.Indices.ToArray();

        for (var index = 0; (index < indices.Length); index += 3) {
            (indices[(index + 1)], indices[(index + 2)]) = (indices[(index + 2)], indices[(index + 1)]);
        }

        return new SdfMesh(indices: indices, positions: held.Positions);
    });

    private static readonly Puck.Abstractions.CodeDerivedTable<SdfMesh, SdfMesh> MirroredMeshes = new();

    // The triangles wound outward when they close a volume: every edge, its vertices matched by position, is shared by
    // exactly two triangles that run it in opposite directions, and the volume they enclose is not zero. Triangles
    // reversed as a whole (a negative volume) are flipped. Null for an open, nonmanifold or inconsistently wound mesh.
    private static uint[]? ClosedOutward(IReadOnlyList<uint> indices, Vector3[] positions) {
        var canonical = SdfMesh.WeldSites(positions: positions);

        var edges = new Dictionary<(int From, int To), int>();
        var volume = 0.0;

        for (var index = 0; (index < indices.Count); index += 3) {
            var a = canonical[indices[index]];
            var b = canonical[indices[(index + 1)]];
            var c = canonical[indices[(index + 2)]];

            if ((a == b) || (b == c) || (c == a)) {
                continue;
            }
            foreach (var edge in new[] { (a, b), (b, c), (c, a) }) {
                edges[edge] = (edges.GetValueOrDefault(key: edge) + 1);
            }
            volume += Vector3.Dot(vector1: positions[a], vector2: Vector3.Cross(vector1: positions[b], vector2: positions[c]));
        }
        if ((edges.Count == 0) || (volume == 0.0)) {
            return null;
        }
        foreach (var ((from, to), runs) in edges) {
            if ((runs != 1) || (edges.GetValueOrDefault(key: (to, from)) != 1)) {
                return null;
            }
        }

        var outward = indices.ToArray();

        if (volume < 0.0) {
            for (var index = 0; (index < outward.Length); index += 3) {
                (outward[(index + 1)], outward[(index + 2)]) = (outward[(index + 2)], outward[(index + 1)]);
            }
        }

        return outward;
    }
    // The triangles in their authored winding, then each again with its last two vertices swapped.
    private static uint[] TwoSided(IReadOnlyList<uint> indices) {
        var doubled = new uint[(indices.Count * 2)];

        for (var index = 0; (index < indices.Count); index += 3) {
            doubled[index] = indices[index];
            doubled[(index + 1)] = indices[(index + 1)];
            doubled[(index + 2)] = indices[(index + 2)];
            doubled[(indices.Count + index)] = indices[index];
            doubled[((indices.Count + index) + 1)] = indices[(index + 2)];
            doubled[((indices.Count + index) + 2)] = indices[(index + 1)];
        }

        return doubled;
    }
    // Emits the creation's shapes, EACH its own segment carrying the FULL placement prefix — the shader splits the
    // stream at each ResetPoint and a segment's transforms are local to it, so a shared prefix segment would be dead.
    // Uniform placement scale commutes with the per-shape rotations (shear-free). The scale is the row's composed one
    // (its stamp's frame), never its own local Scale, so a row under a scaled parent draws at the group's scale.
    private static void EmitPlacedShapes(SdfProgramBuilder builder, CreationDocument creation, int[] paletteIds, float scale, Vector3 placementOrigin, Quaternion placementRotation, Vector3? reflectionNormal, bool inScope, bool[]? hidden) {
        CreationStampEmitter.Emit(
            builder: builder,
            document: creation,
            hidden: hidden,
            inScope: inScope,
            transform: new CreationStampTransform(
                Origin: placementOrigin,
                Rotation: placementRotation,
                Scale: scale,
                ReflectionNormal: reflectionNormal
            ),
            materialFor: shape => paletteIds[Math.Clamp(
                value: (shape.Material ?? 0),
                max: (paletteIds.Length - 1),
                min: 0
            )]
        );
    }

    internal static void EmitPlacement(SdfProgramBuilder builder, CreationDocument creation, WorldDefinition definition, int[] paletteIds, WorldPlacement placement, PackedFontAtlasCatalog? textCatalog, ulong worldSeed, ICollection<SdfVolume>? volumes, SdfMesh? mesh, int meshMaterial, ICollection<SdfMeshDraw>? meshDraws, string? meshScope, int firstMesh, bool[]? hidden, CompiledPlacementFrame? frameOverride = null, Puck.Hosting.Jobs.JobPool? jobs = null, CancellationToken cancellation = default) {
        // An isolation that hides every shape leaves the placement nothing to draw.
        if ((hidden is not null) && (Array.IndexOf(array: hidden, value: false) < 0)) {
            return;
        }
        // Nor does a creation with no shapes, text, mesh or volume (a response's "nothing shown" entry).
        if ((creation.Shapes is not { Count: > 0 }) && (creation.TextRuns is not { Count: > 0 }) && (mesh is null) && (creation.Volumes is not { Count: > 0 })) {
            return;
        }

        var stamp = WorldPlacementStamp.Resolve(definition: definition, frameOverride: frameOverride, placement: placement, worldSeed: worldSeed);
        // The row's composed scale: its own times its parents', as its stamp's frame resolves it.
        var scale = stamp.Frame.Scale;
        // A glass shape emits apart from the opaque shapes, in the glass instance after them: `hiddenOpaque` hides it
        // from the opaque emission, and `glassHidden` hides everything but the glass shapes from the glass one.
        var (hiddenOpaque, glassHidden) = GlassMasks(creation: creation, hidden: hidden);
        // Laid out ONCE here (rather than once for the reach measure below plus once per pattern/scatter instance
        // inside the visitor's EmitText call) — TextLayout.Layout is a pure function of (atlas, text, scale,
        // options), all fixed for this whole EmitPlacement call, so every reader below shares this one result.
        var hasText = (
            (hidden is null) &&
            (textCatalog is not null) &&
            (creation.TextRuns is { Count: > 0 })
        );
        var textLayouts = (hasText
            ? CreationStampEmitter.LayoutTextRuns(
                document: creation,
                fontFor: textCatalog!.Resolve,
                scale: scale
            )
            : null
        );
        // A creation whose parts carve each other (or that carries noise relief) is one SCOPED candidate against the
        // world field. A scope-free creation instead emits one TIGHT instance per shape, and its embossed text one more — union-family
        // members mask bit-identically, and per-shape bounds keep a big creation (a tree's whole-canopy reach) from
        // masking every tile it merely overlaps.
        var scoped = (
            (creation.Shapes is { Count: > 0 }) &&
            CreationStampEmitter.RequiresScope(document: creation)
        );
        var reach = CreationStampEmitter.RenderReach(
            document: creation,
            scale: scale,
            // A method group, never a lambda over the catalog, which would allocate a closure on every placement.
            fontFor: (hasText
                ? textCatalog!.Resolve
                : null),
            textLayouts: textLayouts,
            // One scoped instance holds the whole creation, so its bound is the blends' composition: an unbounded
            // lattice a finite shape clips is as finite as that shape.
            composeBlends: scoped
        );
        var rotation = stamp.Rotation;
        var perShape = (
            !scoped &&
            (creation.Shapes is { Count: > 0 })
        );

        var visitor = new StaticInstanceVisitor(
            builder: builder,
            cancellation: cancellation,
            creation: creation,
            firstMesh: firstMesh,
            glassHidden: glassHidden,
            hasText: hasText,
            hidden: hidden,
            hiddenOpaque: hiddenOpaque,
            jobs: jobs,
            mesh: ((hidden is null) ? mesh : null),
            meshDraws: meshDraws,
            meshMaterial: meshMaterial,
            meshScope: meshScope,
            paletteIds: paletteIds,
            perShape: perShape,
            placement: placement,
            reach: reach,
            rotation: rotation,
            scale: scale,
            scoped: scoped,
            textCatalog: textCatalog,
            textLayouts: textLayouts,
            volumes: volumes
        );

        stamp.ForEach(visitor: ref visitor);
    }

    // The masks a creation with glass shapes emits through: the opaque emission's hidden shapes (the isolation's and
    // every glass shape) and the glass emission's (everything but the isolation's visible glass shapes). Both null for a
    // creation with no visible glass shape, which emits as it stands.
    private static (bool[]? HiddenOpaque, bool[]? GlassHidden) GlassMasks(CreationDocument creation, bool[]? hidden) {
        if (!creation.HasGlass) {
            return (hidden, null);
        }

        var shapes = creation.Shapes!;
        var hiddenOpaque = new bool[shapes.Count];
        var glassHidden = new bool[shapes.Count];
        var any = false;

        for (var index = 0; (index < shapes.Count); index++) {
            var shown = ((hidden is null) || !hidden[index]);
            var glass = (shown && creation.IsGlassShape(shape: shapes[index]));

            hiddenOpaque[index] = (!shown || glass);
            glassHidden[index] = !glass;
            any |= glass;
        }

        return (hiddenOpaque, (any ? glassHidden : null));
    }

    // The spacing a creation's text runs ask their bake for, in world units: the finest of their runs'
    // (SdfProgramBuilder.GlyphDetail). A text instance declares it (SdfInstanceRange.Detail), static here or pooled
    // (WorldCreationInstances).
    internal static float TextDetail(CreationDocument creation, float scale) {
        var detail = float.PositiveInfinity;

        foreach (var run in (creation.TextRuns ?? [])) {
            detail = MathF.Min(x: detail, y: SdfProgramBuilder.GlyphDetail(extrudeHalfDepth: (run.Relief * scale), worldEmHeight: (run.EmHeight * scale)));
        }

        return (float.IsFinite(f: detail) ? detail : 0f);
    }
    // A warped field stays separate from its neighbours under the existing static bake partition.
    internal static bool BakesAlone(ShapeDocument shape) => ShapePointOps.NeedsScope(shape: shape);
    // The finest authored shape detail shared by static and root-bound instances.
    internal static float CreationDetail(CreationDocument document, float scale, bool[]? hidden = null) {
        var detail = float.PositiveInfinity;
        var shapes = (document.Shapes ?? []);

        for (var index = 0; (index < shapes.Count); index++) {
            if ((hidden is not null) && hidden[index]) { continue; }

            var own = WorldShapeDetail.Of(finest: document.FinestSpacing(), scale: scale, shape: shapes[index]);

            if (own > 0f) { detail = MathF.Min(x: detail, y: own); }
        }

        return (float.IsFinite(f: detail) ? detail : 0f);
    }
    // A scoped creation's noise relief declares its own spacing (CreationNoiseDocument.DetailSpacing): the shapes'
    // bounds size its lattice by the creation's extent, which steps over relief a few cells long.
    internal static float ReliefDetail(float detail, CreationNoiseDocument? noise, float scale) {
        var relief = ((noise is null) ? 0f : (noise.DetailSpacing() * scale));

        return ((relief <= 0f) ? detail : ((detail <= 0f) ? relief : MathF.Min(x: detail, y: relief)));
    }

    // One static placement's instances: its volumes and mesh draws, then either one tight instance per shape or one
    // instance holding the whole creation. A struct the lattice walk calls by reference, so a placement allocates no
    // closure and the walk advances its copy count.
    private struct StaticInstanceVisitor(SdfProgramBuilder builder, CreationDocument creation, bool hasText, bool[]? hidden, bool[]? hiddenOpaque, bool[]? glassHidden, SdfMesh? mesh, ICollection<SdfMeshDraw>? meshDraws, string? meshScope, int firstMesh, int meshMaterial, int[] paletteIds, bool perShape, WorldPlacement placement, float reach, Quaternion rotation, float scale, bool scoped, PackedFontAtlasCatalog? textCatalog, TextLayoutResult[]? textLayouts, ICollection<SdfVolume>? volumes, Puck.Hosting.Jobs.JobPool? jobs, CancellationToken cancellation) : ICreationStampVisitor {
        // The copies of the placement visited so far, which names each copy's object (ObjectKey) by its place in the
        // placement's lattice rather than by where it stands, so a moved placement keeps its objects.
        private int m_copies;

        // The creation's glass shapes, one static instance of their own after the opaque shapes and text: their own
        // group, so they never bake with an opaque shape, carve or are carved by one, and draw in the glass pass. They
        // take a field scope of their own only when one of them composes by something other than a union, so a hollow
        // shell cut from a glass box stays glass.
        private void EmitGlassShapes(CreationStampInstance instance) {
            if (glassHidden is null) {
                return;
            }

            var glassScoped = creation.GlassNeedsScope();

            _ = builder.BeginInstance(
                boundCenter: instance.Origin,
                boundRadius: (reach + PlacementBoundMargin),
                detail: CreationDetail(document: creation, hidden: glassHidden, scale: scale)
            );
            if (glassScoped) {
                _ = builder.PushField(compose: SdfBlendOp.Union);
            }
            EmitPlacedShapes(
                builder: builder,
                creation: creation,
                hidden: glassHidden,
                inScope: glassScoped,
                paletteIds: paletteIds,
                scale: scale,
                placementOrigin: instance.Origin,
                placementRotation: rotation,
                reflectionNormal: instance.ReflectionNormal
            );
            if (glassScoped) {
                _ = builder.PopField();
            }
            _ = builder.EndInstance();
        }
        private void EmitTextRuns(CreationStampInstance instance) {
            // A lambda cannot read a struct's fields, so a run's material reads the palette through a local.
            var ids = paletteIds;

            CreationStampEmitter.EmitText(
                builder: builder,
                document: creation,
                transform: new CreationStampTransform(
                    Origin: instance.Origin,
                    Rotation: rotation,
                    Scale: scale,
                    ReflectionNormal: instance.ReflectionNormal
                ),
                fontFor: textCatalog!.Resolve,
                materialFor: run => ids[Math.Clamp(
                    value: (run.Material ?? 0),
                    max: (ids.Length - 1),
                    min: 0
                )],
                textLayouts: textLayouts
            );
        }
        // One source tile: an instance bounded by the tile's box whose scope holds the shapes reaching it and any relief,
        // cut by the box (an intersection inside the scope, so it cuts nothing outside it). The closing face lies inside
        // the neighbour's solid, so it takes the material of the tile's first solid shape and is never seen.
        private void EmitSourceTile(CreationNoiseDocument? relief, CreationStampTransform stampTransform, SourceTile tile, SdfSolidCore? core) {
            var center = ((tile.Low + tile.High) * 0.5f);
            var half = ((tile.High - tile.Low) * 0.5f);

            _ = builder.BeginInstance(
                boundCenter: center,
                boundRadius: (half.Length() + PlacementBoundMargin),
                box: (tile.Low, tile.High),
                core: core,
                detail: ReliefDetail(detail: CreationDetail(document: creation, hidden: tile.Hidden, scale: scale), noise: relief, scale: scale),
                parts: tile.Parts
            );
            _ = builder.PushField(compose: SdfBlendOp.Union);
            EmitPlacedShapes(
                builder: builder,
                creation: creation,
                hidden: tile.Hidden,
                inScope: true,
                paletteIds: paletteIds,
                scale: scale,
                placementOrigin: stampTransform.Origin,
                placementRotation: rotation,
                reflectionNormal: stampTransform.ReflectionNormal
            );
            if (relief is not null) { CreationStampEmitter.EmitNoise(builder: builder, noise: relief, transform: stampTransform); }
            _ = builder.EndBoxedInstance(material: paletteIds[Math.Clamp(value: tile.Material, max: (paletteIds.Length - 1), min: 0)],
                siblingFaces: tile.SiblingFaces.Span);
        }

        // Every instance of one stamped copy is one object (SdfInstanceRange.JoinsPreviousObject), however its shapes, tiles,
        // text and glass bake.
        public void Visit(CreationStampInstance instance) {
            _ = builder.BeginObject(key: ObjectKey(id: placement.Id, kind: "placement", ordinal: m_copies++));
            Emit(instance: instance);
            _ = builder.EndObject();
        }

        private void Emit(CreationStampInstance instance) {
            AppendStaticVolumes(
                creation: creation,
                hidden: hidden,
                origin: instance.Origin,
                rotation: rotation,
                scale: scale,
                volumes: volumes
            );
            AppendMeshDraw(
                firstMesh: firstMesh,
                material: meshMaterial,
                mesh: mesh,
                meshDraws: meshDraws,
                origin: instance.Origin,
                placement: placement.Id,
                reflectionNormal: instance.ReflectionNormal,
                rotation: rotation,
                scale: scale,
                scope: meshScope
            );
            if (perShape) {
                var stampTransform = new CreationStampTransform(
                    Origin: instance.Origin,
                    Rotation: rotation,
                    Scale: scale,
                    ReflectionNormal: instance.ReflectionNormal
                );

                // The copy's shapes keep their tight instances but bake as one mesh, their union, so two plates that share
                // a face draw it once rather than fighting over it. A warped shape bakes alone: its scope divides its field
                // by its warp's bound, so beside an exact neighbour the union's field sags below a distance, and the bake
                // reads the sag as a sheet it closes into slabs across the neighbour. The shapes are emitted in their
                // authored order, which decides which material wins where two surfaces tie, each warped shape standing
                // apart from the union; the field graph moves a warped shape past the later members it commutes with, so
                // where it stands splits the union only where its order can be seen (SdfFieldGraph).
                var shapeCount = creation.Shapes!.Count;
                var union = false;

                for (var shapeIndex = 0; (shapeIndex < shapeCount); shapeIndex++) {
                    var shape = creation.Shapes[shapeIndex];
                    var alone = BakesAlone(shape: shape);

                    if ((hiddenOpaque is not null) && hiddenOpaque[shapeIndex]) {
                        continue;
                    }
                    // A fold's copies leave any shape-local sphere, so a domain-bearing shape keeps the
                    // whole-creation bound.
                    var (boundCenter, boundRadius) = ((shape.Domain is { Count: > 0 })
                        ? (instance.Origin, reach)
                        : CreationStampEmitter.ShapeStampBound(
                            document: creation,
                            shapeIndex: shapeIndex,
                            transform: stampTransform
                        )
                    );

                    var box = CreationStampEmitter.ShapeStampBox(document: creation, shapeIndex: shapeIndex, transform: stampTransform);
                    var margin = new Vector3(value: PlacementBoundMargin);
                    var detail = WorldShapeDetail.Of(finest: creation.FinestSpacing(), scale: scale, shape: shape);

                    if (!alone && !union) {
                        _ = builder.BeginBakeUnion();
                        union = true;
                    }
                    _ = builder.BeginInstance(
                        boundCenter: boundCenter,
                        boundRadius: (boundRadius + PlacementBoundMargin),
                        detail: detail,
                        box: ((box is { } tight) ? ((tight.Low - margin), (tight.High + margin)) : null),
                        // A folded shape's copies are the union's members, each at its own size (StaticFoldParts).
                        parts: (alone ? null : WorldShapeDetail.StaticFoldParts(detail: detail, shape: shape, transform: stampTransform)),
                        apart: alone
                    );
                    CreationStampEmitter.EmitShapeStamp(
                        builder: builder,
                        document: creation,
                        shapeIndex: shapeIndex,
                        transform: stampTransform,
                        material: paletteIds[Math.Clamp(
                            value: (shape.Material ?? 0),
                            max: (paletteIds.Length - 1),
                            min: 0
                        )],
                        paletteIds: paletteIds
                    );
                    _ = builder.EndInstance();
                }
                if (union) { _ = builder.EndBakeUnion(); }

                // Embossed text bakes as a group of its own, refined to its glyphs' detail: inside the shapes' union its
                // relief falls below the union's lattice and perturbs the contour of every shape it bakes with.
                if (hasText) {
                    _ = builder.BeginInstance(
                        boundCenter: instance.Origin,
                        boundRadius: (reach + PlacementBoundMargin),
                        detail: TextDetail(creation: creation, scale: scale)
                    );
                    EmitTextRuns(instance: instance);
                    _ = builder.EndInstance();
                }
                EmitGlassShapes(instance: instance);

                return;
            }

            // Text that carves the shapes (engraved) or takes their noise stays inside their scope; embossed text on a
            // noiseless creation bakes as its own detailed group after it, as in the per-shape branch above. A creation
            // whose every shown shape is glass has no opaque instance for the text to stay in, so it goes apart too.
            var anyOpaque = ((hiddenOpaque is null) || (Array.IndexOf(array: hiddenOpaque, value: false) >= 0));
            var textApart = (hasText && (!anyOpaque || ((creation.Noise is null) && !(creation.TextRuns ?? []).Any(predicate: static run => run.Engraves))));

            if (anyOpaque) {
                var stampTransform = new CreationStampTransform(
                    Origin: instance.Origin,
                    Rotation: rotation,
                    Scale: scale,
                    ReflectionNormal: instance.ReflectionNormal
                );
                var bound = ((instance.Origin - new Vector3(value: reach)), (instance.Origin + new Vector3(value: reach)));

                // A scoped creation whose one bake would pass one job's workspace, with no text among its shapes, bakes as
                // source tiles (SourceTilesOf), each its own group with its own tiers.
                if (scoped && !(hasText && !textApart) &&
                    (SourceTilesOf(cancellation: cancellation, document: creation, hidden: hiddenOpaque, jobs: jobs, transform: stampTransform) is { } tiling)) {
                    for (var index = 0; (index < tiling.Tiles.Count); index++) {
                        EmitSourceTile(core: ((index == 0) ? tiling.Core : null), relief: creation.Noise, stampTransform: stampTransform, tile: tiling.Tiles[index]);
                    }
                } else {
                    // Text that stays among the shapes declares its detail through its glyphs (SdfInstanceRange.Glyphs), so it
                    // refines its own box and not the whole creation. A scoped creation's shapes and relief each declare a part
                    // (WorldShapeDetail.PartsOf), so each refines its own box at its own detail rather than the finest of them
                    // spreading over the creation's whole bound.
                    _ = builder.BeginInstance(
                        boundCenter: instance.Origin,
                        boundRadius: (reach + PlacementBoundMargin),
                        detail: ReliefDetail(detail: CreationDetail(document: creation, hidden: hiddenOpaque, scale: scale), noise: (scoped ? creation.Noise : null), scale: scale),
                        parts: (scoped
                            ? WorldShapeDetail.PartsOf(document: creation, hidden: hiddenOpaque, relief: creation.Noise, reliefBounds: ((hasText && !textApart) ? bound : null), slot: SdfInstancePart.StaticSlot, transform: stampTransform)
                            : null)
                    );
                    if (scoped) {
                        _ = builder.PushField(compose: SdfBlendOp.Union);
                    }
                    EmitPlacedShapes(
                        builder: builder,
                        creation: creation,
                        hidden: hiddenOpaque,
                        inScope: scoped,
                        paletteIds: paletteIds,
                        scale: scale,
                        placementOrigin: instance.Origin,
                        placementRotation: rotation,
                        reflectionNormal: instance.ReflectionNormal
                    );
                    if (hasText && !textApart) {
                        EmitTextRuns(instance: instance);
                    }
                    if (
                        scoped &&
                        (creation.Noise is { } noise)
                    ) {
                        CreationStampEmitter.EmitNoise(
                            builder: builder,
                            noise: noise,
                            transform: stampTransform
                        );
                    }
                    if (scoped) {
                        _ = builder.PopField();
                    }
                    _ = builder.EndInstance();
                }
            }

            if (textApart) {
                _ = builder.BeginInstance(
                    boundCenter: instance.Origin,
                    boundRadius: (reach + PlacementBoundMargin),
                    detail: TextDetail(creation: creation, scale: scale)
                );
                EmitTextRuns(instance: instance);
                _ = builder.EndInstance();
            }
            EmitGlassShapes(instance: instance);
        }
    }

    // Registers the palette of a responding row's authored creation and of each response entry's, in that order.
    private static void RegisterAlternatives(SdfProgramBuilder builder, WorldBakedColors colors, IReadOnlyList<WorldPrototype> creations, WorldPlacement placement, WorldStaticPalettes registered, IReadOnlyList<WorldPlacementResponse> responses) {
        for (var index = -1; (index < responses.Count); index++) {
            var id = ((index < 0) ? placement.PrototypeId : responses[index].PrototypeId);

            if (WorldDefinitionRows.FindCreation(creations: creations, id: id) is { } creation) {
                _ = registered.Resolve(builder: builder, colors: colors, creation: creation, instance: InstanceOf(creation: creation, placement: placement));
            }
        }
    }

    /// <summary>Emits every STATIC placement (animated rows skip — the animator owns them). Palettes register once per
    /// distinct untinted creation; a tinted stamp (selection amber / change shimmer) registers its own lerped palette
    /// (act-scale rare, never steady-state).</summary>
    /// <param name="builder">The program builder.</param>
    /// <param name="definition">The definition the rows belong to.</param>
    /// <param name="creations">The world's creation rows.</param>
    /// <param name="placements">The (possibly drag-composed) placement rows.</param>
    /// <param name="textCatalog">The packed world font catalog. Null omits creation text; local-world callers use
    /// null only when no catalog is declared, while remote projection callers currently have no transported font
    /// assets to resolve.</param>
    /// <param name="tintFor">Resolves a placement id's albedo tint (color + blend), or <see langword="null"/> untinted.</param>
    /// <param name="volumes">Receives each static placement instance's bounded volumes (<see cref="CreationDocument.Volumes"/>)
    /// baked into world space with no dynamic slot, or <see langword="null"/> when the caller renders none.</param>
    /// <param name="meshDraws">Receives one draw per static placement instance of a prototype that carries a mesh
    /// (<see cref="WorldPrototype.Mesh"/>), or <see langword="null"/> when the caller draws none.</param>
    /// <param name="volumeOwners">Receives, index for index with <paramref name="volumes"/>, the placement each volume
    /// stands for (a <see cref="WorldPickTarget"/>), or <see langword="null"/> when the caller names none.</param>
    /// <param name="colors">The colors the build bakes, which a state-bound palette color resolves through, or
    /// <see langword="null"/> to read them through a mirror of <paramref name="definition"/> built only when a bound
    /// palette color is emitted (<see cref="WorldBakedColors.Of"/>).</param>
    /// <param name="palettes">The owner's palettes, reused across its rebuilds so a warm emission allocates none, or
    /// <see langword="null"/> for palettes this emission keeps alone.</param>
    /// <param name="picks">The presentation identity table populated alongside emission, or null.</param>
    /// <param name="meshScope">What distinguishes these placements' mesh draws from another emission's placements of the
    /// same ids (an adjacent world's projection), or <see langword="null"/> for the world's own; part of each draw's
    /// <see cref="SdfMeshDraw.Identity"/>.</param>
    /// <param name="isolation">The operator's shape isolation, whose hidden shapes, with the volumes parented to them,
    /// the prototype's mesh and its text, emit nothing; <see langword="null"/> emits every shape.</param>
    /// <param name="sharedAssets">The visual scene's admitted local copies; null keeps ordinary world-space field
    /// emission, including query fields.</param>
    /// <param name="displacementFor">Resolves the displacement a placement's world-space instances are drawn through (a
    /// net's node sheet, <see cref="WorldNetPresentation"/>), or <see langword="null"/> when no placement is displaced; a
    /// displaced placement's emission is never retained, since it names its displacement.</param>
    /// <param name="jobs">The pool the emitting frame forks its derivations across (a relieved creation's source tiles,
    /// <see cref="SourceTilesOf"/>) at the frame's class, or <see langword="null"/> for none: an emission on a pool's
    /// worker forks on that pool at its work's class, and one on a thread no pool runs across the runtime's pool.</param>
    public static void EmitStatic(SdfProgramBuilder builder, WorldDefinition definition, IReadOnlyList<WorldPrototype> creations, IReadOnlyList<WorldPlacement> placements, PackedFontAtlasCatalog? textCatalog = null, Func<string, (Vector3 Color, float Blend)?>? tintFor = null, ICollection<SdfVolume>? volumes = null, ICollection<SdfMeshDraw>? meshDraws = null, WorldBakedColors? colors = null, WorldStaticPalettes? palettes = null, WorldPickMapBuilder? picks = null, string? meshScope = null, WorldShapeIsolation? isolation = null, WorldRigidAssets? sharedAssets = null, Func<WorldPlacement, SdfDisplacement?>? displacementFor = null, List<object?>? volumeOwners = null, Puck.Hosting.Jobs.JobPool? jobs = null) {
        var worldSeed = (definition.Generation?.WorldSeed ?? 0UL);
        var baked = (colors ?? WorldBakedColors.Of(definition: definition));
        var registered = (palettes ?? new WorldStaticPalettes());

        registered.Begin();

        WorldBootWork.Count(kind: WorldBootWork.ShapeBuilds);

        // Indexed rather than foreach over the list's interface, which would box an enumerator on every emission.
        for (var placementIndex = 0; (placementIndex < placements.Count); placementIndex++) {
            var placement = placements[placementIndex];

            if (
                (WorldDefinitionRows.FindCreation(
                creations: creations,
                id: placement.ShownPrototypeId
            ) is not { } creation) ||
                !IsStaticStamp(
                creation: creation,
                placement: placement
            )
            ) {
                continue;
            }

            if (sharedAssets?.ContainsPlacement(placement: placement) ?? false) { continue; }

            var tint = tintFor?.Invoke(arg: placement.Id);

            // A responding row registers every creation it can show, in its authored order, before the one it shows: the
            // program's material ids then stand whichever entry holds, so a response swaps one row's materials and moves no
            // other group's, and the mesh library hands every other group its mesh as it was.
            if ((tint is null) && (placement.Respond is { Count: > 0 } responses)) {
                RegisterAlternatives(builder: builder, colors: baked, creations: creations, placement: placement, registered: registered, responses: responses);
            }

            var instance = InstanceOf(creation: creation, placement: placement);
            var paletteIds = ((tint is null)
                ? registered.Resolve(
                    builder: builder,
                    colors: baked,
                    creation: creation,
                    instance: instance
                )
                : RegisterPalette(
                    builder: builder,
                    colors: baked,
                    document: creation.Document,
                    instance: instance,
                    tint: tint
                )
            );

            var firstInstance = builder.InstanceCount;
            var firstMesh = (meshDraws?.Count ?? 0);
            var hidden = isolation?.HiddenFor(document: creation.EngineDocument, prototype: creation.Id.Value);
            var stamp = WorldPlacementStamp.Resolve(definition, placement, worldSeed: worldSeed);
            var frame = stamp.Frame;
            var key = new WorldStaticPalettes.EmissionKey(creation, textCatalog, hidden, paletteIds[0], frame.Position, stamp.Rotation, worldSeed, meshScope, (meshDraws is not null), stamp);
            var displacement = displacementFor?.Invoke(arg: placement);
            var retain = ((palettes is not null) && (tint is null) && (displacement is null));

            if (displacement is not null) { _ = builder.BeginDisplaced(displacement: displacement); }

            // A row's palette may be one an earlier row registered, so its emission replays only at the ids it was emitted
            // at (paletteBase -1); its key holds the palette's first id.
            if (retain && registered.TryReplay(builder: builder, held: out var held, key: key, owner: placement, paletteBase: -1)) {
                if (volumes is not null) {
                    foreach (var volume in held.Volumes) { volumes.Add(item: volume); }
                }
                foreach (var draw in held.Draws) { meshDraws?.Add(item: draw); }
            } else {
                var mark = (retain ? builder.MarkEmission() : default);
                var emittedVolumes = (retain ? new List<SdfVolume>() : null);
                var emittedDraws = ((retain && (meshDraws is not null)) ? new List<SdfMeshDraw>() : null);

                EmitPlacement(
                    builder: builder,
                    creation: creation.EngineDocument,
                    definition: definition,
                    paletteIds: paletteIds,
                    placement: placement,
                    textCatalog: textCatalog,
                    worldSeed: worldSeed,
                    volumes: (retain ? emittedVolumes : volumes),
                    mesh: (((meshDraws is not null) && (creation.Mesh is { } mesh))
                        ? MeshOf(mesh: mesh)
                        : null),
                    meshMaterial: paletteIds[Math.Clamp(
                        value: (creation.Mesh?.Material ?? 0),
                        max: (paletteIds.Length - 1),
                        min: 0
                    )],
                    meshDraws: (retain ? emittedDraws : meshDraws),
                    meshScope: meshScope,
                    firstMesh: (retain ? 0 : firstMesh),
                    hidden: hidden,
                    jobs: jobs
                );
                if ((volumes is not null) && (emittedVolumes is not null)) {
                    foreach (var volume in emittedVolumes) { volumes.Add(item: volume); }
                }
                if (emittedDraws is not null) {
                    foreach (var draw in emittedDraws) { meshDraws!.Add(item: draw); }
                }
                if (retain) {
                    registered.Retain(owner: placement, emission: new(key, builder.RetainEmission(mark: mark), [.. emittedVolumes!], ((emittedDraws is null) ? [] : [.. emittedDraws])));
                }
            }
            if (displacement is not null) { _ = builder.EndDisplaced(); }
            if ((volumeOwners is not null) && (volumes is not null) && (volumeOwners.Count < volumes.Count)) {
                WorldVolumeOwners.Fill(count: volumes.Count, owner: new WorldPickTarget(Placement: placement.Id, BodyIndex: null) { Prototype = creation.Id }, owners: volumeOwners);
            }
            if (picks is not null) {
                var target = new WorldPickTarget(Placement: placement.Id, BodyIndex: null) { Prototype = creation.Id };

                picks.Materials(prototype: creation.Id, ids: paletteIds);

                picks.Instances(first: firstInstance, end: builder.InstanceCount, target: target);
                picks.Meshes(first: firstMesh, end: (meshDraws?.Count ?? 0), target: target);
            }
        }
    }
    /// <summary>Emits, into a builder of its own that nothing renders, each static responding row as every creation it
    /// can show, so the documents those creations compile to, their compiled profiles and meshes, and the code that
    /// emits them are ready before a response first shows one. Text is left to its first emission. Safe on any thread:
    /// it reads <paramref name="definition"/> and writes only its own builder and the shared compiled-product caches.</summary>
    /// <param name="definition">The definition whose responding rows are emitted.</param>
    /// <returns>How many row-and-creation pairs were emitted.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static int PrepareResponses(WorldDefinition definition) {
        var preparation = new ResponsePreparation(definition: definition);

        while (preparation.EmitNext()) { }
        return preparation.Count;
    }
    /// <summary>One preparation of a definition's static responding rows (<see cref="PrepareResponses"/>), emitted one
    /// row-and-creation pair at a time into the preparation's own builder, so a background job emits a few a unit and
    /// returns to its pool between them. Every pair reads its bound colors through the preparation's one set of colors,
    /// so the mirror over the document they read (<see cref="WorldBakedColors.Of"/>), a whole arena of its state, is
    /// built once a preparation rather than once a pair.</summary>
    public sealed class ResponsePreparation {
        private readonly WorldDefinition m_definition;
        private readonly WorldBakedColors m_colors;
        private readonly List<WorldPlacement> m_shows = [];
        private readonly WorldPlacement[] m_show = new WorldPlacement[1];
        private readonly SdfProgramBuilder m_builder = new();
        private readonly List<SdfMeshDraw> m_meshDraws = [];
        private readonly List<SdfVolume> m_volumes = [];
        private int m_next;

        /// <summary>Initializes a new instance of the <see cref="ResponsePreparation"/> class: each static responding row
        /// of <paramref name="definition"/> as its unheld creation and as each entry it can hold.</summary>
        /// <param name="definition">The definition whose responding rows are emitted.</param>
        /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
        public ResponsePreparation(WorldDefinition definition) {
            ArgumentNullException.ThrowIfNull(argument: definition);

            m_definition = definition;
            m_colors = WorldBakedColors.Of(definition: definition);
            foreach (var placement in definition.Placements) {
                if (placement.Respond is not { Count: > 0 } responses) {
                    continue;
                }

                m_shows.Add(item: (placement with { Holding = WorldResponseHolding.None }));

                for (var index = 0; (index < Math.Min(val1: responses.Count, val2: WorldResponseCapacity.MaxEntries)); index++) {
                    m_shows.Add(item: (placement with { Holding = WorldResponseHolding.Single(entry: index) }));
                }
            }
        }

        /// <summary>Gets how many row-and-creation pairs the preparation emits.</summary>
        public int Count => m_shows.Count;

        /// <summary>Emits the next row-and-creation pair, if any.</summary>
        /// <returns>Whether a pair is left to emit.</returns>
        /// <exception cref="ArgumentException">The emission refused the pair's document.</exception>
        /// <exception cref="InvalidOperationException">The emission met a state it cannot emit.</exception>
        public bool EmitNext() {
            if (m_next >= m_shows.Count) { return false; }
            m_show[0] = m_shows[m_next++];
            EmitStatic(
                builder: m_builder,
                colors: m_colors,
                creations: m_definition.Creations,
                definition: m_definition,
                meshDraws: m_meshDraws,
                placements: m_show,
                volumes: m_volumes
            );
            return (m_next < m_shows.Count);
        }
    }
    /// <summary>Whether a creation row animates — the static/animated fork every consumer shares. A driver or an
    /// inverse-kinematics effector animates; a timeline frame animates only where one of its transforms differs from its
    /// shape's authored position or rotation (a state-bound value always differs from a literal). A creation whose frames
    /// carry no transforms, or only its shapes' authored poses, moves nothing, so it stamps statically.</summary>
    /// <param name="creation">The creation row.</param>
    /// <returns><see langword="true"/> when the creation's drivers, effectors or frames move a shape.</returns>
    public static bool IsAnimated(WorldPrototype creation) => creation.Rig.Animates;
    /// <summary>Returns the instance a still placement reads a prototype at: the row's
    /// <see cref="WorldPlacement.Instance"/> when the prototype's paints read an instance's state
    /// (<see cref="WorldPlacementInstances.ReadsInstance(WorldPrototype)"/>), else -1, so the placements of a prototype
    /// that reads none share one palette whatever instances they stand for.</summary>
    /// <param name="creation">The prototype.</param>
    /// <param name="placement">The placement showing it.</param>
    /// <returns>The instance, or -1.</returns>
    public static int InstanceOf(WorldPrototype creation, WorldPlacement placement) =>
        (((placement.Instance is { } instance) && WorldPlacementInstances.ReadsInstance(creation: creation)) ? instance : -1);
    /// <summary>Whether a placement renders as a STATIC furniture stamp — not when it is animated (the stamp pool replays
    /// it), not when it INHABITS (a live body renders its creation through a body-rooted stamp instead), and not when it
    /// ATTACHES (the stamp pool roots it on a live body's pose plus the facet's local offset, so its authored transform
    /// is inert). This ONE fork is what keeps an attached row from drawing twice — the static pass skips it here and its
    /// instances stop charging <see cref="StaticStampInstances"/>, because the constant-size pool already reserves
    /// them. A dealt template (<see cref="WorldPlacement.Deal"/>) renders nothing itself: its dealt children are the
    /// static stamps.</summary>
    /// <param name="placement">The placement row.</param>
    /// <param name="creation">The placement's resolved creation.</param>
    public static bool IsStaticStamp(WorldPlacement placement, WorldPrototype creation) => WorldPlacementStamp.IsStatic(creation: creation, placement: placement);
    /// <summary>The total static stamp instances of a placement set (animated rows ride the constant replay pool and
    /// charge nothing here) — the apply-time measure's placement charge unit.</summary>
    /// <param name="definition">The world supplying canonical placement and surface dependencies.</param>
    /// <param name="placements">The placement rows.</param>
    public static int StaticStampInstances(WorldDefinition definition, IReadOnlyList<WorldPlacement> placements) {
        var (scopedStamps, shapeInstances) = StaticStampReservation(
            definition: definition,
            placements: placements
        );

        return checked((scopedStamps + shapeInstances));
    }
    /// <summary>The static stamp reservation split by emission class: SCOPED stamps (one whole-creation instance per
    /// copy — a scoped or text-carrying creation) and per-SHAPE instances (every other copy materializes one instance
    /// per shape). KEEP IN SYNC with <c>EmitPlacement</c>'s split and <c>EmitProbe</c>'s two reservation forms.</summary>
    /// <param name="definition">The world supplying canonical placement and surface dependencies.</param>
    /// <param name="placements">The placement rows.</param>
    /// <returns>The scoped-stamp count and the per-shape instance count.</returns>
    public static (int ScopedStamps, int ShapeInstances) StaticStampReservation(WorldDefinition definition, IReadOnlyList<WorldPlacement> placements) {
        var scopedStamps = 0;
        var shapeInstances = 0;

        foreach (var placement in placements) {
            if (
                (WorldDefinitionRows.FindCreation(
                creations: definition.Creations,
                id: placement.ShownPrototypeId
            ) is not { } creation) ||
                !IsStaticStamp(
                creation: creation,
                placement: placement
            )
            ) {
                continue;
            }

            var copies = WorldPlacementStamp.Resolve(definition, placement).Count;
            // The document the stamp emits (EmitPlacement reads EngineDocument): its canonical form, whose evenly spaced
            // copies have folded into one shape, so the reservation counts what is drawn.
            var perCopy = CreationStampEmitter.PerCopyInstanceCount(document: creation.EngineDocument);

            if (perCopy == 1) {
                scopedStamps = checked((scopedStamps + copies));
            } else {
                shapeInstances = checked((shapeInstances + checked((copies * perCopy))));
            }
        }

        return (scopedStamps, shapeInstances);
    }

}
