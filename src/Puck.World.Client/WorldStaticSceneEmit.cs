using System.Numerics;
using Puck.SignedDistance;

namespace Puck.World.Client;

/// <summary>Emits the two screen sources every static-scene build composes, in the SAME order: the document's
/// declared <c>screens</c> rows, then the reserved-band <c>derivedFaces</c> rows a creation's own faces resolve
/// to.</summary>
internal static class WorldStaticSceneEmit {
    /// <summary>Emits every screen in <paramref name="screens"/>, then every screen in
    /// <paramref name="derivedFaces"/>.</summary>
    /// <param name="builder">The program builder.</param>
    /// <param name="screens">The document's declared screen rows.</param>
    /// <param name="derivedFaces">The already-resolved derived-face rows (see <see cref="WorldPrototypeFacets"/>) —
    /// a caller with a long-lived derivation must thread its OWN resolved set here rather than re-deriving one, so
    /// the geometry this call emits and whatever else reads the same derivation can never disagree about which
    /// placement a face belongs to.</param>
    /// <param name="carried">Where a body carries a screen this build (<see cref="WorldCreationInstances.TryCarriedScreen"/>),
    /// or <see langword="null"/> for a build in which every screen stays where it is authored. A carried screen draws no
    /// slab: its surface is declared at the carried frame, and the carrying box shows it. A placement-carried screen
    /// nobody carries draws no slab either, its surface declared at its authored frame: its device is the placement's
    /// creation, which shows no picture then.</param>
    /// <param name="slots">The placement frames carrying local slabs in a drawn scene.</param>
    /// <param name="slotBase">First screen pose in the composition.</param>
    public static void Emit(SdfProgramBuilder builder, IReadOnlyList<WorldScreen> screens, IReadOnlyList<WorldScreen> derivedFaces, Func<WorldScreen, WorldScreen?>? carried = null, WorldScreenSlots? slots = null, int slotBase = 0) {
        void EmitSlab(WorldScreen screen) {
            if (screen.Local is { Parent: { } parent } local && slots is not null) {
                WorldScreenStamper.Emit(builder, local, slotBase + slots.Index(parent));
            } else { WorldScreenStamper.Emit(builder, screen); }
        }
        foreach (var screen in screens) {
            if ((carried?.Invoke(arg: screen) ?? ((screen.Carry?.RidesPlacement ?? false) ? screen : null)) is { } held) {
                _ = builder.ScreenSurface(
                    halfHeight: held.HalfHeight,
                    halfWidth: held.HalfWidth,
                    screenIndex: held.Index,
                    worldOrigin: held.Origin,
                    worldRight: Vector3.Normalize(value: held.Right),
                    worldUp: Vector3.Normalize(value: held.Up)
                );

                continue;
            }

            EmitSlab(screen);
        }

        foreach (var screen in derivedFaces) {
            EmitSlab(screen);
        }
    }
}
