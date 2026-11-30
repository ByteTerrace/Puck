using System.Globalization;
using System.Numerics;
using System.Text;
using Puck.SdfVm;
using Puck.SignedDistance;

namespace Puck.World;

public sealed partial class WorldRenderLeverCommandModule {
    // The world.occluders read-back: the count, then one line an occluder of the frame's table, as the kernels read it.
    // view0 is the first view's selection with no exposure cutoff on its lights (an exposure of zero cuts nothing), so it
    // holds the view's own mask at any exposure.
    private static string DescribeOccluders(SdfFrame frame) {
        var occluders = frame.Occluders;
        var kept = UInt128.Zero;

        if ((frame.Views.Count > 0) && (occluders.Count > 0)) {
            var selected = new int[frame.Lights.Count];
            var selectedCount = SdfLightSelection.Select(
                camera: frame.Views[0].Camera,
                destination: selected,
                exposure: 0f,
                far: frame.FarDistance,
                lights: frame.Lights
            );

            kept = SdfLightSelection.SelectOccluders(
                camera: frame.Views[0].Camera,
                exposure: 0f,
                far: frame.FarDistance,
                selectedLights: selected.AsSpan(start: 0, length: selectedCount),
                lights: frame.Lights,
                occluders: occluders
            );
        }
        var text = new StringBuilder();

        _ = text.Append(provider: CultureInfo.InvariantCulture, handler: $"count={occluders.Count}/{SdfOccluders.MaxOccluders} view0-keeps={UInt128.PopCount(value: kept)}");
        for (var index = 0; (index < occluders.Count); index++) {
            var occluder = occluders[index];

            _ = text.Append(value: Environment.NewLine);
            _ = text.Append(provider: CultureInfo.InvariantCulture,
                handler: $"#{index} source={(occluders.SourceOf(index: index) ?? "unnamed")} {occluder.Shape.ToString().ToLowerInvariant()} center={Format(value: occluder.Center)}");
            _ = occluder.Shape switch {
                SdfOccluderShape.Capsule => text.Append(provider: CultureInfo.InvariantCulture, handler: $" radius={occluder.Radius:0.###} half-segment={Format(value: occluder.AxisX)}"),
                SdfOccluderShape.Box => text.Append(provider: CultureInfo.InvariantCulture, handler: $" half-axes={Format(value: occluder.AxisX)},{Format(value: occluder.AxisY)},{Format(value: occluder.AxisZ)}"),
                _ => text.Append(provider: CultureInfo.InvariantCulture, handler: $" radius={occluder.Radius:0.###}"),
            };
            _ = text.Append(provider: CultureInfo.InvariantCulture,
                handler: $" bound={occluder.BoundingRadius:0.###} reach={occluder.Reach:0.###} strength={occluder.Strength:0.###} shadow={occluder.Shadow:0.###} softness={occluder.Softness:0.###} own-slots={((occluder.OwnSlots == 0u) ? "none" : string.Create(provider: CultureInfo.InvariantCulture, handler: $"{occluder.OwnSlot}+{occluder.OwnSlots}"))} view0={((((kept >> index) & UInt128.One) != UInt128.Zero) ? "kept" : "culled")}");
        }

        return text.ToString();

        static string Format(Vector3 value) => string.Create(provider: CultureInfo.InvariantCulture, handler: $"({value.X:0.###},{value.Y:0.###},{value.Z:0.###})");
    }
}
