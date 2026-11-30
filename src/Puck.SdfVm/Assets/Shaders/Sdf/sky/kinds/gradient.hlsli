// The gradient kind: the stops, piecewise-linear in the layer-frame direction's height and clamped to the end stops beyond
// the first and last (the validator orders them and requires two). Opaque. One evaluation a sample. CPU reference:
// SdfSkyEnvironment.Gradient.
#ifndef SKY_KINDS_GRADIENT_HLSLI
#define SKY_KINDS_GRADIENT_HLSLI

float4 sdfSkyGradientLayer(SdfSkyGradient gradient, SdfSkyLayer layer, SdfSkySample sample) {
    sdfCountSky(layer.Detail, 0u, 0u, 1u, 0u, 0u);

    float3 colors[SDF_SKY_MAX_STOPS] = { gradient.Color0, gradient.Color1, gradient.Color2, gradient.Color3 };
    float elevations[SDF_SKY_MAX_STOPS] = { gradient.Elevation0, gradient.Elevation1, gradient.Elevation2, gradient.Elevation3 };
    uint stops = min(gradient.Count, SDF_SKY_MAX_STOPS);
    float elevation = sample.local.y;
    // The previous stop's colour until the stop above the elevation is found, then the colour there.
    float3 color = colors[0];
    float previousElevation = elevations[0];
    bool found = (elevation <= previousElevation);

    // Unrolled to the stops' capacity and guarded, with no early return, so every index is a constant: a rolled loop
    // would put the stops in function memory on the SPIR-V path (Shared/component.hlsli).
    [unroll]
    for (uint index = 1u; (index < SDF_SKY_MAX_STOPS); index++) {
        if (!found && (index < stops)) {
            float3 nextColor = colors[index];
            float nextElevation = elevations[index];

            if (elevation <= nextElevation) {
                float t = saturate((elevation - previousElevation) / max((nextElevation - previousElevation), 1.0e-5));

                color = lerp(color, nextColor, t);
                found = true;
            } else {
                color = nextColor;
                previousElevation = nextElevation;
            }
        }
    }

    return float4(color, 1.0);
}
#endif
