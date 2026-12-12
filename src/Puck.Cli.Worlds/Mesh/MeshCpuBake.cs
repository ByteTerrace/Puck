using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

using Puck.Abstractions.Counting;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.SignedDistance.Baking;
using Puck.SignedDistance.Queries;

namespace Puck.Cli.Mesh;

/// <summary>How a CPU bake answered one group's gradient samples: by the exact walk, or by taps where the walk met what
/// it has no dual of (<see cref="SdfMeshCpuField"/>).</summary>
/// <param name="Samples">The gradient samples the group's lattices asked.</param>
/// <param name="Tapped">The samples whose gradient took the four taps.</param>
/// <param name="Widened">The tapped samples answered at <see cref="SdfMeshCpuField.ResolutionSpacing"/> because their
/// lattice's taps lie closer (<see cref="SdfMeshCpuField.TapSpacing"/>).</param>
/// <param name="Narrowest">The narrowest tap spacing any lattice of the group's tapped samples asked, in metres; infinity
/// for none.</param>
public readonly record struct MeshCpuTaps(long Samples, long Tapped, long Widened, float Narrowest) {
    /// <summary>Gets the tally of no samples.</summary>
    public static MeshCpuTaps None => new(Samples: 0L, Tapped: 0L, Widened: 0L, Narrowest: float.PositiveInfinity);
}

/// <summary>
/// Bakes a world's groups offline, with no device: the baked-mesh path's own bake (<see cref="SdfMeshPathBake"/>) takes
/// its lattices as a World's background GPU work would, and each is answered on the CPU through the group's field
/// (<see cref="SdfMeshAudit.Field"/>, read by <see cref="SdfFieldEvaluator"/>) as the bake kernels
/// (<c>sdf-mesh-bake.comp.hlsl</c>, <c>sdf-mesh-bake-gradient.comp.hlsl</c>, <c>sdf-mesh-bake-surface.comp.hlsl</c>) answer
/// it on the GPU: a value, a material and
/// a gradient a sample, the gradient exact from one forward-mode walk wherever that walk covers the sample and from
/// tetrahedral taps elsewhere (<see cref="SdfMeshCpuField"/>). A group not selected is outside the bake's selection
/// (<see cref="SdfMeshPathBake.Selection"/>) and bakes nothing, so a selected group sharing its geometry bakes it itself.
/// The planning, refinement and contouring are the bake's own, so a mesh baked here differs from a World's only where the
/// fixed-point evaluator's field differs from the kernel's and where a sample took taps the kernel did not, which
/// <see cref="MeshCpuTaps"/> counts.
/// </summary>
public static class MeshCpuBake {
    // The value a group not selected answers at every sample: far outside any surface.
    private const float Empty = 1_000f;

    /// <summary>Gets the process-wide work counters a CPU bake and an audit of its meshes count into: the lattices the
    /// bake answered (<see cref="SdfMeshCpuField.Work"/>), the field evaluator's point, gradient, region and box walks, and
    /// the collapse's levels. A reader opens a <see cref="WorkCounterWindow"/> over them before the work and reads it after
    /// (<see cref="AppendWork"/>).</summary>
    public static IReadOnlyList<IWorkCounterSource> WorkSources { get; } = [
        SdfMeshCpuField.Work,
        SdfFieldEvaluator.PointWork,
        SdfQueryWork.ProcessWork,
        SdfFieldEvaluator.RegionWork,
        SdfFieldEvaluator.WideWork,
        SdfBoundsCache.ProcessWork,
        SdfMeshCollapse.ProcessWork,
    ];

    /// <summary>Appends the work a window over <see cref="WorkSources"/> recorded since it opened: one line a source
    /// that moved, each moved kind with its change, under a heading.</summary>
    /// <param name="output">The text to append to.</param>
    /// <param name="window">The window, opened over <see cref="WorkSources"/>.</param>
    /// <param name="heading">What the work was, the lines' heading.</param>
    /// <exception cref="ArgumentNullException"><paramref name="output"/> or <paramref name="window"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="window"/> was never opened.</exception>
    public static void AppendWork(StringBuilder output, WorkCounterWindow window, string heading) {
        ArgumentNullException.ThrowIfNull(argument: output);
        ArgumentNullException.ThrowIfNull(argument: window);

        var moves = new List<WorkCounterMove>();

        window.Moved(moves: moves, sources: WorkSources);
        output.Append(provider: CultureInfo.InvariantCulture, handler: $"  {heading} work:{((moves.Count == 0) ? " none counted" : string.Empty)}\n");
        foreach (var source in moves.GroupBy(keySelector: static move => move.Source.Name, elementSelector: static move => move)) {
            output.Append(provider: CultureInfo.InvariantCulture, handler: $"    {source.Key}: {string.Join(separator: ", ", values: source.Select(selector: static move => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{move.Kind.Name} {move.Change}")))}\n");
        }
    }

    /// <summary>Bakes the groups of a rest scene whose field the evaluator reads; a group it refuses is left out.</summary>
    /// <param name="scene">The rest scene the groups were planned from.</param>
    /// <param name="farDistance">The far distance the world renders to.</param>
    /// <param name="groups">The groups to bake.</param>
    /// <param name="evaluations">Receives the field evaluations each group's lattices took by its selector (a gradient
    /// sample counting <see cref="SdfMeshBakeRequest.GradientCost"/>, as the bake's batches do), or <see langword="null"/> to count none.</param>
    /// <param name="taps">Receives how each group's gradient taps were answered by its selector, or
    /// <see langword="null"/> to count none.</param>
    /// <param name="tier">The tier each group bakes at (<see cref="SdfMeshPathBake.PlannedTier"/>); <see langword="null"/>
    /// bakes each at its finest, the geometry's own detail.</param>
    /// <param name="refinements">Receives each group's refinement map by its selector, or <see langword="null"/> to keep
    /// none.</param>
    /// <param name="surfaceOnly">Whether the caller needs the merged surface without coarser levels.</param>
    /// <param name="landed">Receives each group's selector and mesh as it lands, on the thread running the bake, which
    /// then holds no claim of its own on that mesh; <see langword="null"/> returns every mesh once the bake ends.</param>
    /// <returns>Each baked group's mesh by its selector that <paramref name="landed"/> was not handed; a group with no
    /// surface is absent.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="scene"/> or <paramref name="groups"/> is
    /// <see langword="null"/>.</exception>
    public static Dictionary<int, SdfMesh> Bake(RestScene scene, float farDistance, IEnumerable<SdfMeshBakeGroup> groups, Dictionary<int, long>? evaluations = null, Dictionary<int, MeshCpuTaps>? taps = null, Func<SdfMeshBakeGroup, int>? tier = null, ConcurrentDictionary<int, SdfRefinementMap>? refinements = null, bool surfaceOnly = false, Action<int, SdfMesh>? landed = null) {
        ArgumentNullException.ThrowIfNull(argument: scene);
        ArgumentNullException.ThrowIfNull(argument: groups);

        return Bake(
            evaluations: evaluations,
            fields: groups
                .Select(selector: group => (Group: group, Field: SdfMeshAudit.Field(group: group, program: scene.Program)))
                .Where(predicate: entry => SdfMeshAudit.TryEvaluator(field: out _, projection: entry.Field, refusal: out _, glyphAtlas: scene.GlyphAtlas, glyphCell: entry.Group.GlyphCell))
                .ToDictionary(keySelector: static entry => entry.Group.Selector, elementSelector: static entry => entry.Field),
            frame: new SdfFrame(Program: scene.Program, ProgramChanged: true, Time: 0f, Views: []) { DynamicTransforms = scene.Transforms, FarDistance = farDistance },
            glyphAtlas: scene.GlyphAtlas,
            landed: landed,
            refinements: refinements,
            surfaceOnly: surfaceOnly,
            taps: taps,
            tier: tier
        );
    }
    /// <summary>Bakes the selected groups of a program.</summary>
    /// <param name="frame">The frame the bake takes its program, transforms and far distance from.</param>
    /// <param name="fields">Each selected group's selector and its field (<see cref="SdfMeshAudit.Field"/>).</param>
    /// <param name="evaluations">Receives the field evaluations each group's lattices took by its selector, or
    /// <see langword="null"/> to count none.</param>
    /// <param name="taps">Receives how each group's gradient taps were answered by its selector, or
    /// <see langword="null"/> to count none.</param>
    /// <param name="tier">The tier each group bakes at; <see langword="null"/> bakes each at its finest.</param>
    /// <param name="refinements">Receives the map of which cells each group's final lattice flagged for finer sampling
    /// (<see cref="SdfRefinementMap"/>) by its selector, or <see langword="null"/> to keep none. A group taking another
    /// selected group's mesh (shared geometry) has none.</param>
    /// <param name="surfaceOnly">Whether the caller needs the merged surface without coarser levels.</param>
    /// <param name="glyphAtlas">The atlas bound for glyphs in the selected fields.</param>
    /// <param name="landed">Receives each group's selector and mesh as it lands, on the thread running the bake, which
    /// then holds no claim of its own on that mesh (<see cref="SdfMeshPathBake.HandOverLanded"/>), so the bake's memory
    /// follows the meshes still landing; <see langword="null"/> returns every mesh once the bake ends.</param>
    /// <returns>Each selected group's mesh by its selector that <paramref name="landed"/> was not handed; a group whose
    /// bake found no surface is absent.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> or <paramref name="fields"/> is
    /// <see langword="null"/>.</exception>
    public static Dictionary<int, SdfMesh> Bake(SdfFrame frame, IReadOnlyDictionary<int, SdfFieldProjection> fields, Dictionary<int, long>? evaluations = null, Dictionary<int, MeshCpuTaps>? taps = null, Func<SdfMeshBakeGroup, int>? tier = null, ConcurrentDictionary<int, SdfRefinementMap>? refinements = null, bool surfaceOnly = false, Puck.Text.FontAtlasImageData? glyphAtlas = null, Action<int, SdfMesh>? landed = null) {
        ArgumentNullException.ThrowIfNull(argument: frame);
        ArgumentNullException.ThrowIfNull(argument: fields);

        using var library = new SdfMeshLibrary(surfaceOnly: surfaceOnly);
        // With no view the bake would plan every group at its coarsest tier; offline it bakes the tier asked, else the finest.
        var bake = new SdfMeshPathBake {
            Library = library,
            PlannedTier = (tier ?? (static _ => 0)),
            RefinementObserver = ((refinements is null) ? null : ((selector, map) => refinements[selector] = map)),
            Residency = "cpu",
            Selection = fields.Keys.ToHashSet(),
        };
        using var dresser = new SdfMeshDresser(bake: bake);
        var readers = new Dictionary<int, SdfMeshCpuField>();
        var handed = new List<(int Selector, SdfMesh Mesh)>();

        try {
            while (true) {
                if (landed is not null) { HandOver(bake: bake, handed: handed, landed: landed, readers: readers); }
                // Read before the bake is asked what it owes, so a pool completion after this read ends the wait below.
                var seen = SdfMeshPathBake.Progress;

                _ = dresser.Dress(frame: frame);
                if (bake.TryTake(batch: out var batch, field: bake.Program)) {
                    // A batch no answer completed gives back what its take granted, whatever threw.
                    try {
                        bake.Complete(batch: batch, samples: Answer(batch: batch, evaluations: evaluations, fields: fields, readers: readers, taps: taps, glyphAtlas: glyphAtlas));
                    } catch {
                        bake.Abandon(batch: batch);
                        throw;
                    }
                    ReleaseLanded(bake: bake, readers: readers);
                    continue;
                }
                if (!bake.Pending) {
                    if (landed is not null) { HandOver(bake: bake, handed: handed, landed: landed, readers: readers); }
                    break;
                }
                // The contour runs on the pool; its completion is what changes what the next take asks for. The timeout
                // only bounds a state no completion explains.
                _ = SdfMeshPathBake.WaitForProgress(since: seen, timeout: TimeSpan.FromMilliseconds(milliseconds: 250));
            }

            var meshes = new Dictionary<int, SdfMesh>();

            // The landed mesh, not the frame's draws: a chunked group draws each chunk under the chunk's own identity, and
            // its parent holds the whole surface the audit measures.
            foreach (var selector in fields.Keys) {
                if (bake.TryLandedMesh(mesh: out var mesh, selector: selector)) {
                    meshes[selector] = mesh;
                }
            }

            return meshes;
        } finally {
            dresser.Dispose();
            bake.Retire();
            SdfMeshPathBake.FlushReports();
        }
    }

    // Hands each group landed since the last call to the caller, and the field it was read through goes with it.
    private static void HandOver(SdfMeshPathBake bake, List<(int Selector, SdfMesh Mesh)> handed, Action<int, SdfMesh> landed, Dictionary<int, SdfMeshCpuField> readers) {
        if (bake.HandOverLanded(landed: handed) == 0) { return; }
        foreach (var (selector, mesh) in handed) {
            _ = readers.Remove(key: selector);
            landed(arg1: selector, arg2: mesh);
        }
        handed.Clear();
    }
    // Gives up the field a group's lattices were read through once the group has landed its mesh: nothing more is asked of
    // it, and a lattice asked later builds the reader again, so only the groups still baking hold one.
    private static void ReleaseLanded(SdfMeshPathBake bake, Dictionary<int, SdfMeshCpuField> readers) {
        if (readers.Count == 0) { return; }

        foreach (var selector in readers.Keys.ToArray()) {
            if (bake.TryLandedMesh(mesh: out _, selector: selector)) { _ = readers.Remove(key: selector); }
        }
    }
    // The bake kernel's answer to a batch: each lattice's samples, x fastest, grid or points.
    private static byte[] Answer(SdfMeshBakeBatch batch, IReadOnlyDictionary<int, SdfFieldProjection> fields, Dictionary<int, SdfMeshCpuField> readers, Dictionary<int, long>? evaluations, Dictionary<int, MeshCpuTaps>? taps, Puck.Text.FontAtlasImageData? glyphAtlas) {
        var bytes = new byte[batch.OutputBytes];
        var first = 0;

        foreach (var lattice in batch.Lattices) {
            var start = first;

            first += lattice.OutputBytes;
            if (!fields.TryGetValue(key: lattice.Selector, value: out var projection)) {
                if (lattice.Searches) {
                    _ = lattice.Search(output: bytes.AsSpan(start, lattice.OutputBytes), probe: static (points, values, gradients, tapped) => {
                        values.Fill(value: Empty);
                        gradients.Clear();
                    });
                    continue;
                }
                for (var local = 0; local < lattice.Samples; local++) {
                    lattice.WriteSample(bytes.AsSpan(start, lattice.OutputBytes), local, Empty, 0, default);
                }
                continue;
            }
            if (evaluations is not null) { evaluations[lattice.Selector] = (evaluations.GetValueOrDefault(key: lattice.Selector) + lattice.Taps); }

            if (!readers.TryGetValue(key: lattice.Selector, value: out var reader)) {
                reader = new SdfMeshCpuField(projection: projection, glyphAtlas: glyphAtlas, glyphCell: lattice.Glyphs.Cell);
                readers.Add(key: lattice.Selector, value: reader);
            }
            var tapped = reader.Answer(lattice: lattice, output: bytes, offset: start);

            if ((taps is not null) && lattice.Gradients) {
                var tally = taps.GetValueOrDefault(key: lattice.Selector, defaultValue: MeshCpuTaps.None);

                taps[lattice.Selector] = new MeshCpuTaps(
                    Narrowest: ((tapped > 0) ? MathF.Min(x: tally.Narrowest, y: lattice.TapSpacing) : tally.Narrowest),
                    Samples: (tally.Samples + lattice.Samples),
                    Tapped: (tally.Tapped + tapped),
                    Widened: (tally.Widened + ((SdfMeshCpuField.TapSpacing(requested: lattice.TapSpacing) > lattice.TapSpacing) ? tapped : 0))
                );
            }
        }

        return bytes;
    }
}
