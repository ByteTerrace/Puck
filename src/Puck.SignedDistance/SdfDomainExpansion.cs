using Puck.Maths;

namespace Puck.SignedDistance;

/// <summary>
/// Answers an ordered <see cref="SdfDomainOp"/> chain as the finite set of rigid copies it generates, for the consumers
/// that need a fold's result as placed geometry rather than as a point transform — analytic contact compilation, bound
/// enumeration, anything that places a copy instead of evaluating a field.
/// </summary>
/// <remarks>
/// <para>A fold maps many points onto one fundamental domain, so the solid it produces is the preimage of the authored
/// shape: for an isometric fold, the union of that shape under each branch isometry. Ops compose in the order the point
/// visits them, so op 1's branches sit outermost — for the chain <c>f1, f2</c> the copies are <c>g1 ∘ g2</c> over both
/// branch sets.</para>
/// <para>Exact only when the authored shape lies inside the fold's fundamental domain: wholly on a symmetry plane's
/// positive side, inside a repeat's centre cell, between a polar sector's walls. The fold clips a shape that straddles
/// a wall; the expansion keeps it whole, so the expansion over-reports. A caller that must not over-report checks
/// containment itself.</para>
/// <para><see cref="SdfDomainOp.Wallpaper"/> has no expansion: its groups fold by a parity-keyed point group with no
/// rigid-copy spelling here. It refuses by name.</para>
/// </remarks>
public static class SdfDomainExpansion {
    /// <summary>The default ceiling on the copies one chain may generate.</summary>
    /// <remarks>Sized for the analytic contact compiler, which has no broadphase: every copy becomes a collider tested
    /// against every body, every tick.</remarks>
    public const int DefaultCopyBudget = 64;

    private static readonly FixedQ4816 Two = FixedQ4816.FromInteger(value: 2L);

    // Conjugates a branch by a translation to origin — Translate(origin) ∘ branch ∘ Translate(-origin) — the
    // rigid-copy mirror of SdfDomainOps.ApplyOne's Translate(origin)/op/Translate(-origin) point-fold sandwich, so a
    // solid placement's colliders land at the physical positions the render's fold produces. Zero origin returns the
    // branch unchanged (and, for a pure-translation Repeat branch, any origin does: conjugating a translation by a
    // translation leaves it unchanged — only a rotating/mirroring branch's pivot actually moves).
    private static SdfRigidFrame ConjugateByOrigin(SdfRigidFrame branch, FixedVector3 origin) {
        if (origin == FixedVector3.Zero) {
            return branch;
        }

        var toOrigin = new SdfRigidFrame(
            Mirrored: false,
            Position: origin,
            Rotation: FixedQuaternion.Identity
        );
        var fromOrigin = new SdfRigidFrame(
            Mirrored: false,
            Position: -origin,
            Rotation: FixedQuaternion.Identity
        );

        return toOrigin.Compose(inner: branch.Compose(inner: fromOrigin));
    }
    private static FixedQuaternion MirrorRemainder(FixedVector3 unitNormal) =>
        MirrorRemainder(
            axis: FixedVector3.UnitX,
            unitNormal: unitNormal
        );

    /// <summary>Returns the product of the two reflections <c>H(n)·H(a)</c>, across the planes with unit normals
    /// <paramref name="unitNormal"/> and <paramref name="axis"/>, as a unit quaternion: the proper rotation left once
    /// one mirror is factored out of another, built as <c>(a × n, a · n)</c> normalized, with no matrix-to-quaternion
    /// reconstruction and so no platform square root.</summary>
    /// <param name="axis">The unit normal of the reflection applied first.</param>
    /// <param name="unitNormal">The unit normal of the reflection applied second.</param>
    /// <returns>The unit rotation <c>H(n)·H(a)</c>; the identity when the normals coincide.</returns>
    public static FixedQuaternion MirrorRemainder(FixedVector3 axis, FixedVector3 unitNormal) {
        var vector = FixedVector3.Cross(
            left: axis,
            right: unitNormal
        );

        return new FixedQuaternion(
            W: FixedVector3.Dot(
                left: axis,
                right: unitNormal
            ),
            X: vector.X,
            Y: vector.Y,
            Z: vector.Z
        ).Normalize();
    }

    // The fold plane's (u, v) world-axis indices, the untouched axial index, and the sign carrying a +angle rotation
    // from u toward v into a right-handed rotation about the axis: (x, z) is left-handed about +Y, the other two pairs
    // right-handed. KEEP IN SYNC with SDF_OP_REPEAT_POLAR's plane selection in Assets/Shaders/Sdf/field/sdf-map.hlsli.
    private static (int U, int V, int W, double Sign) PlaneAxes(SdfAxis axis) {
        return axis switch {
            SdfAxis.X => (U: 1, V: 2, W: 0, Sign: 1d),
            SdfAxis.Z => (U: 0, V: 1, W: 2, Sign: 1d),
            _ => (U: 0, V: 2, W: 1, Sign: -1d),
        };
    }
    private static bool TryBranches(SdfDomainOp op, long accumulated, int copyBudget, List<SdfRigidFrame> branches, out string refusal) {
        refusal = string.Empty;

        branches.Clear();

        switch (op) {
            case SdfDomainOp.Symmetry symmetry: {
                    var normal = FixedVector3.FromVector3(value: symmetry.Normal).Normalize();

                    if (normal == FixedVector3.Zero) {
                        refusal = "a symmetry domain op whose plane normal is zero";

                        return false;
                    }

                    if (!WithinBudget(
                        accumulated: accumulated,
                        branchCount: 2L,
                        copyBudget: copyBudget,
                        opName: "symmetry",
                        refusal: out refusal
                    )) {
                        return false;
                    }

                    branches.Add(item: SdfRigidFrame.Identity);
                    branches.Add(item: new SdfRigidFrame(
                        Mirrored: true,
                        Position: ((normal * FixedQ4816.FromDouble(value: symmetry.Offset)) * -Two),
                        Rotation: MirrorRemainder(unitNormal: normal)
                    ));

                    return true;
                }
            case SdfDomainOp.Repeat repeat: {
                    var (start, stop) = (repeat.Start, repeat.Stop);
                    if (!SdfRepeatRange.IsValid(start, stop) || SdfRepeatRange.IsOpen(start, stop)) {
                        refusal = "a repeat domain op requires finite, ordered whole cell indices for contact";
                        return false;
                    }

                    var spacing = FixedVector3.FromVector3(SdfDerivedLanes.RepeatSpacing(repeat.Spacing));
                    var countX = (int)(stop.X - start.X) + 1;
                    var countY = (int)(stop.Y - start.Y) + 1;
                    var countZ = (int)(stop.Z - start.Z) + 1;

                    if (!WithinBudget(
                        accumulated: accumulated,
                        branchCount: ((long)countX * countY) * countZ,
                        copyBudget: copyBudget,
                        opName: "repeat",
                        refusal: out refusal
                    )) {
                        return false;
                    }

                    for (var cellX = (int)start.X; cellX <= (int)stop.X; cellX++) {
                        for (var cellY = (int)start.Y; cellY <= (int)stop.Y; cellY++) {
                            for (var cellZ = (int)start.Z; cellZ <= (int)stop.Z; cellZ++) {
                                branches.Add(item: SdfRigidFrame.Identity with {
                                        Position = new FixedVector3(
                                        X: (spacing.X * FixedQ4816.FromInteger(value: cellX)),
                                        Y: (spacing.Y * FixedQ4816.FromInteger(value: cellY)),
                                        Z: (spacing.Z * FixedQ4816.FromInteger(value: cellZ))
                                    )
                                });
                            }
                        }
                    }

                    return true;
                }
            case SdfDomainOp.Polar polar: {
                    var (_, v, w, sign) = PlaneAxes(axis: polar.Axis);
                    var axis = UnitAxis(index: w);
                    var count = Math.Max(
                        val1: polar.Count,
                        val2: 1
                    );
                    // The sector fold rotates a point by -angle·sector, so its branches are the +angle·sector rotations.
                    var polarOrigin = FixedVector3.FromVector3(value: polar.Origin);
                    // A mirrored fold reflects across the plane through the axis and its subject (SdfDomainOp.Polar),
                    // whose normal is the subject's in-plane direction turned a quarter from the plane's first axis
                    // toward its second; a subject on the axis leaves the first axis as the bisector.
                    var (planeU, _) = SdfDomainOp.Polar.PlaneOf(axis: polar.Axis);
                    var relative = (FixedVector3.FromVector3(value: polar.Subject) - polarOrigin);
                    var alongU = relative[planeU];
                    var alongV = relative[v];
                    var mirrorNormal = (((alongU == FixedQ4816.Zero) && (alongV == FixedQ4816.Zero))
                        ? UnitAxis(index: v)
                        : ((UnitAxis(index: planeU) * (-alongV)) + (UnitAxis(index: v) * alongU)).Normalize());
                    var mirrorRemainder = MirrorRemainder(unitNormal: mirrorNormal);

                    if (!WithinBudget(
                        accumulated: accumulated,
                        branchCount: (((long)count) * (polar.Mirror
                        ? 2L
                        : 1L)),
                        copyBudget: copyBudget,
                        opName: "polar",
                        refusal: out refusal
                    )) {
                        return false;
                    }

                    for (var sector = 0; (sector < count); sector++) {
                        var rotation = FixedQuaternion.FromAxisAngle(
                            angle: FixedQ4816.FromDouble(value: ((sign * ((2d * Math.PI) * sector)) / count)),
                            axis: axis
                        ).Normalize();

                        branches.Add(item: ConjugateByOrigin(
                            branch: new SdfRigidFrame(
                                Mirrored: false,
                                Position: FixedVector3.Zero,
                                Rotation: rotation
                            ),
                            origin: polarOrigin
                        ));

                        if (polar.Mirror) {
                            branches.Add(item: ConjugateByOrigin(
                                branch: new SdfRigidFrame(
                                    Mirrored: true,
                                    Position: FixedVector3.Zero,
                                    Rotation: (rotation * mirrorRemainder).Normalize()
                                ),
                                origin: polarOrigin
                            ));
                        }
                    }

                    return true;
                }
            case SdfDomainOp.Wallpaper: {
                    refusal = "a wallpaper domain op, which has no rigid-copy expansion";

                    return false;
                }
            case SdfDomainOp.Jitter jitter: {
                    if (jitter.Limit is not { } limit) {
                        refusal = "an unbounded jitter domain op, which requires field-backed contact instead of rigid-copy expansion";

                        return false;
                    }

                    if (
                        !TryCellLimit(cells: out var limitX, limit: limit.X) ||
                        !TryCellLimit(cells: out var limitY, limit: limit.Y) ||
                        !TryCellLimit(cells: out var limitZ, limit: limit.Z)
                    ) {
                        refusal = "a jitter domain op whose cell limit is not a whole number in [0, 1024]";

                        return false;
                    }

                    if (!WithinBudget(
                        accumulated: accumulated,
                        branchCount: ((((2L * limitX) + 1L) * ((2L * limitY) + 1L)) * ((2L * limitZ) + 1L)),
                        copyBudget: copyBudget,
                        opName: "jitter",
                        refusal: out refusal
                    )) {
                        return false;
                    }

                    var clampedSpacing = SdfDerivedLanes.RepeatSpacing(spacing: jitter.Spacing);
                    var spacing = FixedVector3.FromVector3(value: clampedSpacing);
                    var amount = FixedQ4816.FromDouble(value: jitter.Amount);
                    var tumble = FixedQ4816.FromDouble(value: Math.Clamp(value: jitter.Tumble, min: 0f, max: 1f));
                    var jitterOrigin = FixedVector3.FromVector3(value: jitter.Origin);

                    for (var cellX = -limitX; (cellX <= limitX); cellX++) {
                        for (var cellY = -limitY; (cellY <= limitY); cellY++) {
                            for (var cellZ = -limitZ; (cellZ <= limitZ); cellZ++) {
                                SdfCellJitterMath.CellTransform(
                                    cellX: cellX,
                                    cellY: cellY,
                                    cellZ: cellZ,
                                    amount: amount,
                                    seed: jitter.Seed,
                                    tumble: tumble,
                                    flavor: jitter.Flavor,
                                    centerOffset: out var centerOffset,
                                    rotation: out var rotation,
                                    materialHash: out _
                                );

                                var cellOrigin = new FixedVector3(
                                    X: (spacing.X * FixedQ4816.FromInteger(value: cellX)),
                                    Y: (spacing.Y * FixedQ4816.FromInteger(value: cellY)),
                                    Z: (spacing.Z * FixedQ4816.FromInteger(value: cellZ))
                                );

                                branches.Add(item: ConjugateByOrigin(
                                    branch: new SdfRigidFrame(
                                        Mirrored: false,
                                        Position: (cellOrigin + centerOffset),
                                        Rotation: rotation
                                    ),
                                    origin: jitterOrigin
                                ));
                            }
                        }
                    }

                    return true;
                }
            case SdfDomainOp.LogSphere: {
                    refusal = "a log-sphere domain op, whose scaled shells have no rigid-copy expansion";

                    return false;
                }
            default:
                throw new ArgumentOutOfRangeException(
                    paramName: nameof(op),
                    actualValue: op,
                    message: "The domain op kind is not defined."
                );
        }
    }
    // A repeat limit reaches a copy set as a cell COUNT, so it must be whole: the shader's
    // clamp(round(p / spacing), -limit, limit) parks everything past a fractional limit at that fractional offset,
    // which is a copy off the lattice rather than one more lattice cell.
    private static bool TryCellLimit(float limit, out int cells) {
        cells = 0;

        if (
            !float.IsFinite(f: limit) ||
            (limit < 0f) ||
            (limit != MathF.Truncate(x: limit)) ||
            (limit > 1024f)
        ) {
            return false;
        }

        cells = ((int)limit);

        return true;
    }
    private static FixedVector3 UnitAxis(int index) {
        return index switch {
            0 => new FixedVector3(
            X: FixedQ4816.One,
            Y: FixedQ4816.Zero,
            Z: FixedQ4816.Zero
        ),
            1 => new FixedVector3(
            X: FixedQ4816.Zero,
            Y: FixedQ4816.One,
            Z: FixedQ4816.Zero
        ),
            _ => new FixedVector3(
            X: FixedQ4816.Zero,
            Y: FixedQ4816.Zero,
            Z: FixedQ4816.One
        ),
        };
    }
    // The budget is judged against the count a branch set would have, in closed form, before one frame exists: the
    // authored values reaching here are hostile-document scale — a repeat limit of 120 is 14 million frames and any
    // limit at or past 645 exceeds Array.MaxLength — so a refusal that costs what it refuses is not a refusal.
    // Repeat computes the product of inclusive axis counts. An authored chain can exceed long when a valid
    // per-op count is multiplied by the copies already admitted, so widen before checking the budget.
    private static bool WithinBudget(long accumulated, long branchCount, int copyBudget, string opName, out string refusal) {
        var copies = (Int128)accumulated * branchCount;
        if (copies > copyBudget) {
            refusal = $"a domain chain whose {opName} op expands it to {copies} copies, past the {copyBudget}-copy budget";

            return false;
        }

        refusal = string.Empty;

        return true;
    }

    /// <summary>Returns whether <paramref name="domain"/> expands to a finite copy set within
    /// <see cref="DefaultCopyBudget"/>, and that set.</summary>
    /// <param name="domain">The ordered ops, or null/empty for the identity copy.</param>
    /// <param name="frames">The copies; a single identity frame when there are no ops, and empty on refusal.</param>
    /// <param name="refusal">Empty on success; otherwise a noun phrase naming what could not expand.</param>
    /// <returns><see langword="true"/> when the chain expanded.</returns>
    public static bool TryExpand(IReadOnlyList<SdfDomainOp>? domain, out SdfRigidFrame[] frames, out string refusal) =>
        TryExpand(
            copyBudget: DefaultCopyBudget,
            domain: domain,
            frames: out frames,
            refusal: out refusal
        );
    private static readonly SdfRigidFrame[] IdentityFrames = [SdfRigidFrame.Identity];
    [ThreadStatic] private static ExpandScratch? ThreadExpandScratch;

    private sealed class ExpandScratch {
        public readonly List<SdfRigidFrame> Accumulated = [];
        public readonly List<SdfRigidFrame> Branches = [];
        public readonly List<SdfRigidFrame> Composed = [];

        public void Clear() {
            Accumulated.Clear();
            Branches.Clear();
            Composed.Clear();
        }
    }

    /// <summary>Returns whether <paramref name="domain"/> expands to a finite copy set within
    /// <paramref name="copyBudget"/>, and that set.</summary>
    /// <param name="domain">The ordered ops, or null/empty for the identity copy.</param>
    /// <param name="copyBudget">The largest copy count to produce.</param>
    /// <param name="frames">The copies; a single identity frame when there are no ops, and empty on refusal.</param>
    /// <param name="refusal">Empty on success; otherwise a noun phrase naming what could not expand.</param>
    /// <returns><see langword="true"/> when the chain expanded.</returns>
    /// <remarks>A chain past <paramref name="copyBudget"/> is refused from its branch counts alone, so refusing costs
    /// O(1) time and memory however many copies the authored values name — the contract an authored, and so possibly
    /// hostile, domain list is read under.</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="copyBudget"/> is not positive.</exception>
    public static bool TryExpand(IReadOnlyList<SdfDomainOp>? domain, int copyBudget, out SdfRigidFrame[] frames, out string refusal) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: copyBudget);

        frames = [];
        refusal = string.Empty;

        if (domain is not { Count: > 0 } ops) {
            frames = IdentityFrames;

            return true;
        }

        var scratch = ThreadExpandScratch ??= new ExpandScratch();
        var accumulated = scratch.Accumulated;
        var branches = scratch.Branches;
        var composed = scratch.Composed;

        try {
            accumulated.Add(item: SdfRigidFrame.Identity);
            foreach (var op in ops) {
                if (!TryBranches(
                    accumulated: accumulated.Count,
                    branches: branches,
                    copyBudget: copyBudget,
                    op: op,
                    refusal: out refusal
                )) {
                    frames = [];

                    return false;
                }

                composed.Clear();

                foreach (var outer in accumulated) {
                    foreach (var inner in branches) {
                        composed.Add(item: outer.Compose(inner: inner));
                    }
                }

                accumulated.Clear();
                accumulated.AddRange(collection: composed);
            }

            frames = [.. accumulated];

            return true;
        } finally {
            scratch.Clear();
        }
    }
}
