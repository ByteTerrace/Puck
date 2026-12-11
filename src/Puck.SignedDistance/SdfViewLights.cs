using Puck.Maths;

namespace Puck.SignedDistance;

/// <summary>
/// What one view shades of the lights and analytic occluders tables, as the masks its pass block carries
/// (<c>directionalLightMask</c>, <c>rangedLightMask</c> and <c>occluderMask</c>), chosen once a frame for the view by
/// <see cref="SdfLightSelection.SelectView"/>. Bit <c>i</c> of a light mask is light <c>i</c> of the table, and the two light
/// masks split the view's selected lights by the side of the shading walk that visits them (<c>sdfLightNext</c>): the
/// directional lights, and every other kind (rim, point, spot, line and face lights). A pixel that walks its view's
/// selection visits each side's set bits and no other light. The masks hold the table's first
/// <see cref="BitWords.MaskBits"/> lights; a light past them is a bit of neither, and the walk visits every light past
/// them, testing its kind, so a table of any length shades every light it selects.
/// </summary>
/// <param name="Directional">The selected directional lights among the table's first <see cref="BitWords.MaskBits"/>.</param>
/// <param name="Ranged">The selected lights of every other kind among the table's first <see cref="BitWords.MaskBits"/>.</param>
/// <param name="Occluders">The analytic occluders the view shades (<see cref="SdfLightSelection.SelectOccluders"/>).</param>
public readonly record struct SdfViewLights(UInt128 Directional, UInt128 Ranged, UInt128 Occluders) {
    /// <summary>Returns the masks of a set of selected lights, split by the walk's side.</summary>
    /// <param name="lights">The lights table the indices address.</param>
    /// <param name="selected">The indices of the lights the view shades.</param>
    /// <param name="occluders">The occluders the view shades.</param>
    /// <returns>The view's masks.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="lights"/> is <see langword="null"/>.</exception>
    public static SdfViewLights Of(SdfLights lights, ReadOnlySpan<int> selected, UInt128 occluders) {
        ArgumentNullException.ThrowIfNull(argument: lights);

        var directional = UInt128.Zero;
        var ranged = UInt128.Zero;

        foreach (var index in selected) {
            if ((((uint)index) >= ((uint)BitWords.MaskBits)) || (((uint)index) >= ((uint)lights.Count))) {
                continue;
            }
            if (lights[index].Kind == SdfLightKind.Directional) {
                directional |= (UInt128.One << index);
            } else {
                ranged |= (UInt128.One << index);
            }
        }

        return new(Directional: directional, Ranged: ranged, Occluders: occluders);
    }
    /// <summary>Returns the masks that hold every light and occluder of the tables, which a frame with no view
    /// shades.</summary>
    /// <param name="lights">The lights table.</param>
    /// <param name="occluderCount">The occluders the occluders table holds.</param>
    /// <returns>The masks of every record.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="lights"/> is <see langword="null"/>.</exception>
    public static SdfViewLights Every(SdfLights lights, int occluderCount) {
        ArgumentNullException.ThrowIfNull(argument: lights);

        var directional = UInt128.Zero;
        var ranged = UInt128.Zero;
        var masked = Math.Min(val1: lights.Count, val2: BitWords.MaskBits);

        for (var index = 0; (index < masked); index++) {
            if (lights[index].Kind == SdfLightKind.Directional) {
                directional |= (UInt128.One << index);
            } else {
                ranged |= (UInt128.One << index);
            }
        }

        return new(Directional: directional, Ranged: ranged, Occluders: Prefix(count: occluderCount));
    }

    // The mask of the first `count` members.
    private static UInt128 Prefix(int count) => ((count <= 0) ? UInt128.Zero : ((count >= BitWords.MaskBits) ? ~UInt128.Zero : ((UInt128.One << count) - UInt128.One)));
}
