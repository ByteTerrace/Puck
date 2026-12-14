using System.Numerics;
using System.Text.Json.Serialization;
using Puck.Assets.Documents;
using Puck.SignedDistance;

namespace Puck.World.Authoring;

/// <summary>
/// One domain operator authored on a <see cref="ShapeDocument"/>, applied in creation space — after the
/// creation/placement frame chain (origin/rotation/scale) and before the shape's own translate/rotate/scale, so every
/// entry in <see cref="ShapeDocument.Domain"/> shares one space regardless of kind. The wire form of
/// <see cref="SdfDomainOp"/>: a <c>$type</c>-discriminated ordered list whose optional members
/// <see cref="ShapeDomainOps.ToDomainOps"/> resolves.
/// </summary>
/// <remarks>The render path takes these as point folds; the contact paths take them as the rigid copies
/// <see cref="SdfDomainExpansion"/> derives, so collision matches render for every op that expands. An op that does
/// not expand is refused on a solid placement by the world validator, naming it.</remarks>
[JsonDerivedType(typeof(Symmetry), typeDiscriminator: "symmetry")]
[JsonDerivedType(typeof(Repeat), typeDiscriminator: "repeat")]
[JsonDerivedType(typeof(Polar), typeDiscriminator: "polar")]
[JsonDerivedType(typeof(Wallpaper), typeDiscriminator: "wallpaper")]
[JsonDerivedType(typeof(Jitter), typeDiscriminator: "jitter")]
[JsonDerivedType(typeof(LogSphere), typeDiscriminator: "logSphere")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
public abstract record ShapeDomainOp {
    private ShapeDomainOp() {
    }

    /// <summary>Reflection fold across a plane — <see cref="SdfDomainOp.Symmetry"/>. One authored half repeats
    /// mirror-imaged across the plane.</summary>
    /// <param name="Normal">The plane normal, in the shape's creation-space frame (normalized at canonicalization;
    /// a zero/non-finite normal falls back to <see cref="Vector3.UnitX"/> — the retired <c>Mirror: true</c>
    /// flag's exact fold).</param>
    /// <param name="Offset">The plane's signed offset along <paramref name="Normal"/> (null = 0, through the
    /// creation origin).</param>
    public sealed record Symmetry(DocumentVector3 Normal, float? Offset = null) : ShapeDomainOp;
    /// <summary>Linear domain repeat with inclusive cell indices. Finite ranges expand to rigid contact copies
    /// within the copy budget.</summary>
    /// <param name="Spacing">The per-axis cell spacing, creation units (clamped to >= 0.001 per axis, matching the
    /// builder's own floor).</param>
    /// <param name="Start">The first cell index per axis. If omitted, the lattice is open on the lower side.</param>
    /// <param name="Stop">The last cell index per axis. If omitted, the lattice is open on the upper side.</param>
    /// <param name="Origin">The point the lattice's cell walls are laid about, creation units (null = the creation
    /// origin): a wall at half a spacing either side of it and every spacing on. The fold centres on the cell of that
    /// lattice the shape's own position lies in (<see cref="SdfDomainOps.CentreOf"/>), so the copies sit at whole
    /// spacings from the shape wherever the origin lies, in render as in contact.</param>
    public sealed record Repeat(DocumentVector3 Spacing, DocumentVector3? Start = null, DocumentVector3? Stop = null, DocumentVector3? Origin = null) : ShapeDomainOp {
        /// <summary>Whether the lattice is open on any side.</summary>
        public bool IsUnbounded => SdfRepeatRange.IsOpen(start: (Start?.Value ?? SdfRepeatRange.OpenStart), stop: (Stop?.Value ?? SdfRepeatRange.OpenStop));
    }
    /// <summary>Angular domain repeat — <see cref="SdfDomainOp.Polar"/>. Its sectors expand to one rigid copy each,
    /// so contact carries the full ring.</summary>
    /// <param name="Count">The sector count around the axis (clamped >= 1).</param>
    /// <param name="Axis">The rotation axis (null = Y, the XZ ground plane).</param>
    /// <param name="Mirror">Whether adjacent sectors mirror across their shared bisector (null = false).</param>
    /// <param name="MaterialStride">The per-sector palette stride (null = 0, geometric only).</param>
    /// <param name="Origin">The point the sector fold pivots around, creation units (null = the creation origin,
    /// the pivot this op has always used). A null origin is byte-identical to today's fold.</param>
    public sealed record Polar(int Count, SdfAxis? Axis = null, bool? Mirror = null, int? MaterialStride = null, DocumentVector3? Origin = null) : ShapeDomainOp;
    /// <summary>Wallpaper-group lattice fold — <see cref="SdfDomainOp.Wallpaper"/>. Render only: it has no rigid-copy
    /// expansion, so a solid placement carrying one is refused by name at validation.</summary>
    /// <param name="Group">The wallpaper group: one whose fold is continuous (PMM, P4M, P3M1, P6M; see
    /// <see cref="SdfWallpaperFold.IsContinuous"/>). A program refuses any other group by name when it builds.</param>
    /// <param name="Cell">The lattice cell extents in the fold plane, creation units.</param>
    /// <param name="Limit">The repeat-cell limit per plane axis (null = <see cref="SdfWallpaperFold.UnboundedLimit"/> per
    /// axis): a non-negative whole number of cells for a square group, and unbounded for a hex group, which is bounded by
    /// intersecting it with a bounding shape instead (<see cref="SdfWallpaperFold.LimitRefusal"/>).</param>
    /// <param name="Plane">The fold plane (null = XZ).</param>
    /// <param name="MaterialStride">The parity-material stride (null = 0, geometric only).</param>
    public sealed record Wallpaper(
        SdfWallpaperGroup Group,
        DocumentVector2 Cell,
        DocumentVector2? Limit = null,
        SdfPlane? Plane = null,
        int? MaterialStride = null
    ) : ShapeDomainOp {
        /// <summary>Returns each member of this op that no program could fold through: an unrecognized or discontinuous
        /// group, an unrecognized plane, a non-finite cell, and a cell or limit the group's lattice cannot take
        /// (<see cref="SdfWallpaperFold.CellRefusal"/>, <see cref="SdfWallpaperFold.LimitRefusal"/>). Range clamps are the
        /// canonicalizer's Normalize; only what it cannot repair is refused here.</summary>
        /// <returns>The refused member's document name and why.</returns>
        public IEnumerable<(string Member, string Message)> Refusals() {
            var defined = Enum.IsDefined(value: Group);

            if (!defined) {
                yield return ("group", $"group '{Group}' is not recognized.");
            } else if (!SdfWallpaperFold.IsContinuous(group: Group)) {
                yield return ("group", $"group '{Group}' folds discontinuously, so its field could read past a neighbouring copy; fold through a mirror group ({string.Join(separator: ", ", values: Enum.GetValues<SdfWallpaperGroup>().Where(predicate: SdfWallpaperFold.IsContinuous))}).");
            }
            if ((Plane is { } plane) && !Enum.IsDefined(value: plane)) {
                yield return ("plane", $"plane '{plane}' is not recognized.");
            }
            if (!float.IsFinite(f: Cell.X) || !float.IsFinite(f: Cell.Y)) {
                yield return ("cell", "cell is non-finite.");
            } else if (defined && (SdfWallpaperFold.CellRefusal(group: Group, cell: Cell) is { } cellRefusal)) {
                yield return ("cell", $"cell is refused: {cellRefusal}.");
            }
            if (defined && (SdfWallpaperFold.LimitRefusal(group: Group, limit: (Limit ?? new Vector2(value: SdfWallpaperFold.UnboundedLimit))) is { } limitRefusal)) {
                yield return ("limit", $"limit is refused: {limitRefusal}.");
            }
        }
    }
    /// <summary>Stochastic lattice fold — <see cref="SdfDomainOp.Jitter"/>: a repeat whose every cell displaces,
    /// tumbles and recolours its copy by a hash of the cell. When <paramref name="Limit"/> is bounded within the
    /// expansion copy budget it expands to exact rigid copies; larger limits and unbounded lattices collide through
    /// field-backed <c>SdfJitterContactField</c>.</summary>
    /// <param name="Spacing">The per-axis cell spacing, creation units (clamped to at least 0.001 per axis).</param>
    /// <param name="Amount">The peak-to-peak hashed displacement per axis, creation units; it must stay under the
    /// least spacing, and the shape's reach plus half of it under half the least spacing, or the copies cross their
    /// cell walls and the program refuses them.</param>
    /// <param name="Seed">The hash seed (null = 0).</param>
    /// <param name="Tumble">The hashed rotation's share of a half turn, in [0, 1] (null = 0, every copy upright).</param>
    /// <param name="MaterialVariants">The hashed palette rows a copy's material strides over (null = 0, geometric
    /// only); the palette must hold the rows the stride reaches.</param>
    /// <param name="Flavor">How the displacement is distributed over the cell (null = White).</param>
    /// <param name="Origin">The point the lattice folds around, creation units (null = the creation origin).</param>
    /// <param name="Limit">Optional per-axis repeat-cell limit in whole numbers <c>[0, 1024]</c>; absent leaves the
    /// lattice unbounded.</param>
    public sealed record Jitter(DocumentVector3 Spacing, float Amount, uint? Seed = null, float? Tumble = null, int? MaterialVariants = null, SdfNoiseFlavor? Flavor = null, DocumentVector3? Origin = null, DocumentVector3? Limit = null) : ShapeDomainOp {
        /// <summary>Whether the jitter lattice has no finite cell limit.</summary>
        public bool IsUnbounded => (Limit is null);
    }
    /// <summary>Log-spherical shell fold — <see cref="SdfDomainOp.LogSphere"/>: space tiled into self-similar shells
    /// about the origin, each a scaled copy of the prototype shell, so one shape repeats outward and inward at every
    /// scale. Render only: a scaled copy per shell has no rigid-copy expansion, so a solid placement carrying one is
    /// refused by name at validation.</summary>
    /// <param name="ShellRatio">The ratio between neighbouring shells' radii, above 1 (clamped to at least
    /// <see cref="MinShellRatio"/>).</param>
    /// <param name="Twist">The spin each shell turns about the fold's Z axis, in radians per shell (null = 0,
    /// concentric shells).</param>
    /// <param name="Origin">The point the shells centre on, creation units (null = the creation origin).</param>
    public sealed record LogSphere(float ShellRatio, float? Twist = null, DocumentVector3? Origin = null) : ShapeDomainOp {
        /// <summary>The least shell ratio a fold admits: shells any closer repeat at every scale a float resolves.</summary>
        public const float MinShellRatio = 1.05f;
    }
}
/// <summary>
/// Maps a shape's authored <see cref="ShapeDomainOp"/> list onto the SDF VM's own <see cref="SdfDomainOp"/> vocabulary
/// — the one place the document family's optional-member defaults are resolved, so no emission path decides them
/// twice.
/// </summary>
/// <remarks>Every meaning past this boundary belongs to <see cref="SdfDomainOps"/> (the fold) and
/// <see cref="SdfDomainExpansion"/> (the copies); this type only reads the document.</remarks>
public static class ShapeDomainOps {
    private static SdfDomainOp Map(ShapeDomainOp op, Vector3 subject) {
        return op switch {
            ShapeDomainOp.Symmetry symmetry => new SdfDomainOp.Symmetry(
            Normal: symmetry.Normal,
            Offset: (symmetry.Offset ?? 0f)
        ),
            ShapeDomainOp.Repeat repeat => new SdfDomainOp.Repeat(
            Origin: (repeat.Origin?.Value ?? Vector3.Zero),
            Spacing: repeat.Spacing,
            Start: (repeat.Start?.Value ?? SdfRepeatRange.OpenStart),
            Stop: (repeat.Stop?.Value ?? SdfRepeatRange.OpenStop),
            Subject: subject
        ),
            ShapeDomainOp.Polar polar => new SdfDomainOp.Polar(
            Axis: (polar.Axis ?? SdfAxis.Y),
            Count: polar.Count,
            MaterialStride: (polar.MaterialStride ?? 0),
            Mirror: (polar.Mirror ?? false),
            Origin: (polar.Origin?.Value ?? Vector3.Zero),
            Subject: subject
        ),
            ShapeDomainOp.Wallpaper wallpaper => new SdfDomainOp.Wallpaper(
            Cell: wallpaper.Cell,
            Group: wallpaper.Group,
            Limit: (wallpaper.Limit ?? new Vector2(value: SdfWallpaperFold.UnboundedLimit)),
            MaterialStride: (wallpaper.MaterialStride ?? 0),
            Plane: (wallpaper.Plane ?? SdfPlane.XZ)
        ),
            ShapeDomainOp.Jitter jitter => new SdfDomainOp.Jitter(
            Amount: jitter.Amount,
            Flavor: (jitter.Flavor ?? SdfNoiseFlavor.White),
            Limit: jitter.Limit?.Value,
            MaterialVariants: (jitter.MaterialVariants ?? 0),
            Origin: (jitter.Origin?.Value ?? Vector3.Zero),
            Seed: (jitter.Seed ?? 0u),
            Spacing: jitter.Spacing,
            Tumble: (jitter.Tumble ?? 0f)
        ),
            ShapeDomainOp.LogSphere logSphere => new SdfDomainOp.LogSphere(
            Origin: (logSphere.Origin?.Value ?? Vector3.Zero),
            ShellRatio: logSphere.ShellRatio,
            Twist: (logSphere.Twist ?? 0f)
        ),
            _ => throw new ArgumentOutOfRangeException(
            paramName: nameof(op),
            actualValue: op,
            message: "The shape domain op kind is not defined."
        ),
        };
    }

    /// <summary>Applies every op in <paramref name="domain"/>, in authored order, as point folds.</summary>
    /// <param name="chain">The builder chain, already advanced past the creation/placement frame prefix.</param>
    /// <param name="domain">The shape's domain ops, or null/empty for no-op.</param>
    /// <param name="subject">The shape's own position, in the frame the folds act in: the point a polar fold centres
    /// its first sector on (<see cref="SdfDomainOp.Polar.Subject"/>) and a repeat its middle cell on
    /// (<see cref="SdfDomainOp.Repeat.Subject"/>).</param>
    /// <returns><paramref name="chain"/>, for further chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="chain"/> is <see langword="null"/>.</exception>
    public static SdfProgramBuilder Apply(SdfProgramBuilder chain, IReadOnlyList<ShapeDomainOp>? domain, Vector3 subject) {
        ArgumentNullException.ThrowIfNull(chain);

        if (domain is not { Count: > 0 }) {
            return chain;
        }

        return SdfDomainOps.Apply(
            chain: chain,
            domain: ToDomainOps(domain: domain, subject: subject)
        );
    }
    /// <summary>Returns a conservative bound on how far a shape's domain ops can carry its geometry from the
    /// creation origin, in creation units — the term a render bound adds so a folded lattice is not culled down to
    /// the un-folded shape's own sphere. Ops compose, so each op's displacement bound is summed: a symmetry plane
    /// through the origin is an origin-preserving isometry (0); an offset plane displaces by twice its offset; a
    /// repeat lattice reaches its per-axis limit times its spacing (an unbounded one, <see cref="ShapeDomainOp.Repeat.IsUnbounded"/>,
    /// has no bound at all and answers <see cref="SdfBoundAlgebra.Unbounded"/> like an unbounded wallpaper below),
    /// unaffected by its own origin (a repeat's fold is
    /// a pure translation, so its physical copies sit at the same offsets from the shape's own position regardless
    /// of where cell selection centres — only a polar fold's rotation pivot moves the copies, by twice the pivot's
    /// distance from the creation origin); a wallpaper lattice reaches its per-axis limit times its spacing, and one with
    /// an unbounded limit (<see cref="SdfWallpaperFold.IsUnbounded"/>) has no bound at all: it answers
    /// <see cref="SdfBoundAlgebra.Unbounded"/>, the bound algebra's state for an influence nothing contains (positive
    /// infinity, which a margin, a composition and a positive scale all keep).</summary>
    /// <param name="domain">The shape's domain ops, or null/empty for 0.</param>
    /// <returns>The displacement bound, creation units.</returns>
    public static float Reach(IReadOnlyList<ShapeDomainOp>? domain) {
        if (domain is not { Count: > 0 } ops) {
            return 0f;
        }

        // 2/√3: the axial-diagonal stretch of the hex lattice's cell centers relative to its pitch.
        const float HexDiagonal = 1.1547005f;

        var reach = 0f;

        foreach (var op in ops) {
            reach += op switch {
                ShapeDomainOp.Symmetry symmetry => (2f * MathF.Abs(x: (symmetry.Offset ?? 0f))),
                ShapeDomainOp.Repeat repeat => (repeat.IsUnbounded
                    ? SdfBoundAlgebra.Unbounded
                    : (SdfDerivedLanes.RepeatSpacing(spacing: repeat.Spacing.Value) * Vector3.Max(value1: Vector3.Abs(value: repeat.Start!.Value), value2: Vector3.Abs(value: repeat.Stop!.Value))).Length()),
                ShapeDomainOp.Polar polar => (2f * (polar.Origin?.Length() ?? 0f)),
                ShapeDomainOp.Wallpaper wallpaper => WallpaperReach(wallpaper: wallpaper),
                ShapeDomainOp.Jitter jitter => (jitter.IsUnbounded
                    ? SdfBoundAlgebra.Unbounded
                    : (((SdfDerivedLanes.RepeatSpacing(spacing: jitter.Spacing.Value) * jitter.Limit!.Value).Length() +
                        (0.8660254f * MathF.Abs(x: jitter.Amount))) +
                        (jitter.Origin?.Length() ?? 0f))),
                ShapeDomainOp.LogSphere => SdfBoundAlgebra.Unbounded,
                _ => 0f,
            };
        }

        return reach;

        static float WallpaperReach(ShapeDomainOp.Wallpaper wallpaper) {
            var cell = wallpaper.Cell.Value;
            var limit = (wallpaper.Limit?.Value ?? new Vector2(value: SdfWallpaperFold.UnboundedLimit));

            // A lattice with no edge has copies at every distance: no bound, the program's own sentinel for one.
            if (SdfWallpaperFold.IsUnbounded(limit: limit)) {
                return SdfBoundAlgebra.Unbounded;
            }

            return ((wallpaper.Group >= SdfWallpaperGroup.P3)
                ? ((cell.X * (limit.X + limit.Y)) * HexDiagonal)
                : new Vector2(
                    x: (cell.X * limit.X),
                    y: (cell.Y * limit.Y)
                ).Length()
            );
        }
    }
    /// <summary>Converts a shape's authored ops into the SDF VM vocabulary, resolving every absent optional to its
    /// documented default.</summary>
    /// <param name="domain">The shape's domain ops, or null/empty.</param>
    /// <param name="subject">The shape's own position, in the frame the folds act in (see
    /// <see cref="Apply"/>).</param>
    /// <returns>The converted ops, in authored order; empty when there are none.</returns>
    public static IReadOnlyList<SdfDomainOp> ToDomainOps(IReadOnlyList<ShapeDomainOp>? domain, Vector3 subject) {
        if (domain is not { Count: > 0 } ops) {
            return [];
        }

        var mapped = new SdfDomainOp[ops.Count];

        for (var index = 0; (index < ops.Count); index++) {
            mapped[index] = Map(op: ops[index], subject: subject);
        }

        return mapped;
    }
    /// <summary>Returns whether a shape's authored ops expand to a finite copy set, and that set.</summary>
    /// <param name="domain">The shape's domain ops, or null/empty for the identity copy.</param>
    /// <param name="subject">The shape's own position, in the frame the folds act in (see <see cref="Apply"/>); it
    /// places a mirrored polar fold's reflection plane, and a count of copies does not depend on it.</param>
    /// <param name="frames">The copies; a single identity frame when there are no ops, and empty on refusal.</param>
    /// <param name="refusal">Empty on success; otherwise a noun phrase naming what could not expand.</param>
    /// <returns><see langword="true"/> when the chain expanded.</returns>
    public static bool TryExpand(IReadOnlyList<ShapeDomainOp>? domain, Vector3 subject, out SdfRigidFrame[] frames, out string refusal) =>
        TryExpand(
            copyBudget: SdfDomainExpansion.DefaultCopyBudget,
            domain: domain,
            frames: out frames,
            refusal: out refusal,
            subject: subject
        );
    /// <summary>Returns whether a shape's authored ops expand to at most <paramref name="copyBudget"/> copies, and that
    /// set.</summary>
    /// <param name="domain">The shape's domain ops, or null/empty for the identity copy.</param>
    /// <param name="subject">The shape's own position, as <see cref="TryExpand(IReadOnlyList{ShapeDomainOp}, Vector3, out SdfRigidFrame[], out string)"/> takes it.</param>
    /// <param name="copyBudget">The largest copy count to produce.</param>
    /// <param name="frames">The copies; a single identity frame when there are no ops, and empty on refusal.</param>
    /// <param name="refusal">Empty on success; otherwise a noun phrase naming what could not expand.</param>
    /// <returns><see langword="true"/> when the chain expanded.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="copyBudget"/> is not positive.</exception>
    public static bool TryExpand(IReadOnlyList<ShapeDomainOp>? domain, Vector3 subject, int copyBudget, out SdfRigidFrame[] frames, out string refusal) =>
        ((domain is not { Count: > 0 })
            ? SdfDomainExpansion.TryExpand(
                copyBudget: copyBudget,
                domain: null,
                frames: out frames,
                refusal: out refusal
            )
            : SdfDomainExpansion.TryExpand(
                copyBudget: copyBudget,
                domain: ToDomainOps(domain: domain, subject: subject),
                frames: out frames,
                refusal: out refusal
            ));
    /// <summary>Returns whether <paramref name="domain"/> includes at least one <see cref="ShapeDomainOp.Jitter"/> with
    /// a finite cell limit.</summary>
    public static bool HasBoundedJitter(IReadOnlyList<ShapeDomainOp>? domain) {
        if (domain is not { Count: > 0 } ops) {
            return false;
        }

        foreach (var op in ops) {
            if (op is ShapeDomainOp.Jitter { IsUnbounded: false }) {
                return true;
            }
        }

        return false;
    }
    /// <summary>Returns whether <paramref name="domain"/> requires field-backed <c>SdfJitterContactField</c> collision
    /// (fails rigid-copy expansion only because of a single <see cref="ShapeDomainOp.Jitter"/> whose outer and inner
    /// sibling ops both expand within budget).</summary>
    public static bool HasFieldBackedJitter(IReadOnlyList<ShapeDomainOp>? domain, Vector3 subject) =>
        TrySplitFieldBackedJitter(domain: domain, innerDomain: out _, jitterOp: out _, outerDomain: out _, subject: subject);
    /// <summary>Splits a field-backed jitter domain into the expandable ops before the jitter, the jitter op itself, and
    /// the expandable ops after it.</summary>
    public static bool TrySplitFieldBackedJitter(
        IReadOnlyList<ShapeDomainOp>? domain,
        Vector3 subject,
        out IReadOnlyList<ShapeDomainOp> outerDomain,
        out ShapeDomainOp.Jitter? jitterOp,
        out IReadOnlyList<ShapeDomainOp> innerDomain
    ) {
        outerDomain = [];
        jitterOp = null;
        innerDomain = [];

        if ((domain is not { Count: > 0 } ops) || TryExpand(domain: ops, frames: out _, refusal: out _, subject: subject)) {
            return false;
        }

        var jitterIndex = -1;

        for (var i = 0; (i < ops.Count); i++) {
            if (ops[i] is ShapeDomainOp.Jitter) {
                if (jitterIndex >= 0) {
                    return false;
                }

                jitterIndex = i;
            }
        }

        if (jitterIndex < 0) {
            return false;
        }

        var outer = ((jitterIndex > 0) ? ops.Take(count: jitterIndex).ToArray() : []);
        var inner = (((jitterIndex + 1) < ops.Count) ? ops.Skip(count: (jitterIndex + 1)).ToArray() : []);

        if (
            !TryExpand(domain: outer, frames: out _, refusal: out _, subject: subject) ||
            !TryExpand(domain: inner, frames: out _, refusal: out _, subject: subject)
        ) {
            return false;
        }

        outerDomain = outer;
        jitterOp = ((ShapeDomainOp.Jitter)ops[jitterIndex]);
        innerDomain = inner;

        return true;
    }
}
