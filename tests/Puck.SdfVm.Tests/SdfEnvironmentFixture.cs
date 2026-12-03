using System.Numerics;
using Puck.SignedDistance;

namespace Puck.SdfVm.Tests;

internal static class SdfEnvironmentFixture {
    internal const float FogDensity = 0.015f;
    internal const float GradientScale = 10000f;
    internal const string GradientLabel = "gradient";

    internal static SdfLights ShadowedDirectional() {
        var lights = new SdfLights { Count = 1 };

        lights.Set(index: 0, light: new SdfLight(Kind: SdfLightKind.Directional,
            Direction: new Vector3(x: 0.51343602f, y: 0.79349202f, z: 0.32673201f),
            Color: Vector3.One, Weight: SdfPhotometry.DirectionalWeight(lux: 100000f), Param: 0f, Shadows: true));
        lights.ShadowSlots.Configure(fadeCapacity: 0, slots: 1);
        lights.ShadowSlots.SetSlot(light: 0, slot: 0);
        return lights;
    }

    internal static SdfSkyGradient Gradient(float scale) {
        var gradient = new SdfSkyGradient { Count = 2u };

        gradient.SetStop(color: (new Vector3(x: 0.04f, y: 0.05f, z: 0.07f) * scale), elevation: -1f, index: 0);
        gradient.SetStop(color: (new Vector3(x: 0.10f, y: 0.13f, z: 0.20f) * scale), elevation: 1f, index: 1);
        return gradient;
    }

    internal static SdfSky GradientSky() {
        var sky = new SdfSky();

        sky.Add(label: GradientLabel, parameters: Gradient(scale: 10000f), visibility: SdfSkyVisibility.Both);
        return sky;
    }
}
