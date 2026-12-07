using Puck.Maths;
using Puck.SignedDistance;
using Puck.World.Authoring;

namespace Puck.World;

/// <summary>The contact lowering of a placement's stamped copies as one field stream: each copy of the creation as
/// <see cref="CreationStampEmitter.EmitContact"/> lowers it, the field the authority's colliders are compiled from. Every
/// CPU reader of the static solid (a camera's clearance, a limb probe, the ground a row's copies land on) reads this
/// stream, so it meets the surface a body stands on, and a regional evaluator over it walks only the chains near each
/// query.</summary>
public static class WorldSolidContact {
    // The bound's slack past a copy's contact reach: rounding of the reach and the stamp's fixed-point frame.
    private const float BoundSlack = 0.5f;

    /// <summary>Emits each copy of a stamp as its own instance holding the creation's contact lowering, bounded by the
    /// creation's contact reach, so an evaluator culls a copy far from a query whole. A creation without a finite reach (a
    /// plane among its contact shapes) emits its copies unbounded, outside any instance.</summary>
    /// <param name="builder">The target field stream.</param>
    /// <param name="document">The creation the stamp shows.</param>
    /// <param name="stamp">The placement's compiled stamp.</param>
    /// <param name="margin">The placement's contact dilation, in metres.</param>
    /// <param name="material">The material every copy reads as.</param>
    /// <param name="objectOf">The key each bounded copy's instance is named by across programs
    /// (<see cref="SdfProgramBuilder.BeginObject(ulong)"/>), by the copy's index in the stamp, so a reader of the built
    /// field can tell whose copy an instance is (<see cref="SdfProgramBuilder.PartKey"/> of the key at place zero);
    /// <see langword="null"/> keys none. It shapes no field.</param>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/>, <paramref name="document"/> or
    /// <paramref name="stamp"/> is <see langword="null"/>.</exception>
    public static void Emit(SdfProgramBuilder builder, CreationDocument document, CompiledPlacementStamp stamp, float margin, int material, Func<int, ulong>? objectOf = null) {
        ArgumentNullException.ThrowIfNull(argument: builder);
        ArgumentNullException.ThrowIfNull(argument: document);
        ArgumentNullException.ThrowIfNull(argument: stamp);

        var scale = stamp.Frame.FixedScale;
        var reach = CreationStampEmitter.ContactReach(document: document, margin: margin);
        var bounded = (reach != FixedQ4816.MaxValue);
        var radius = (bounded ? ((float)((double)reach * Math.Abs(value: (double)scale)) + Math.Max(val1: margin, val2: 0f) + BoundSlack) : 0f);

        var keyed = (bounded && (objectOf is not null));
        var copy = 0;

        foreach (var instance in stamp.Instances) {
            var transform = new FixedCreationStampTransform(Origin: instance.Origin, ReflectionNormal: instance.ReflectionNormal, Rotation: stamp.FixedRotation, Scale: scale);

            if (keyed) {
                _ = builder.BeginObject(key: objectOf!(arg: copy));
            }
            if (bounded) {
                _ = builder.BeginInstance(boundCenter: instance.Origin.ToVector3(), boundRadius: radius);
            }
            CreationStampEmitter.EmitContact(builder: builder, document: document, transform: transform, material: material, margin: margin);
            if (bounded) {
                _ = builder.EndInstance();
            }
            if (keyed) {
                _ = builder.EndObject();
            }
            copy++;
        }
    }
}
