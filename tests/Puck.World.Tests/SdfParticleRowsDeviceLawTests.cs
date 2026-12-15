using System.Numerics;
using System.Runtime.Versioning;
using Puck.Abstractions.Gpu;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.World.Tests;

[SupportedOSPlatform("windows10.0.15063")]
[Trait("Category", "Gpu")]
public sealed class SdfParticleRowsDeviceLawTests {
    [Fact]
    public void VulkanParticlesReadOnlyTheirOwnInputs() {
        using var device = HeadlessVulkanDevice.Create(applicationName: nameof(SdfParticleRowsDeviceLawTests));

        Verify(services: device.Services, extension: ".spv");
    }

    [Fact]
    public void DirectXParticlesReadOnlyTheirOwnInputs() {
        using var device = DirectXTestDevices.Hardware();

        Verify(services: device.Services, extension: ".dxil");
    }

    private static void Verify(GpuDeviceServices services, string extension) {
        static bool Reads(SdfShadeInput input) => input.Phase == SdfShadePhase.Particle || SdfShadeOps.ReadsAnywhere(input.Name);

        const uint Lanes = SdfShadeHlsl.ParticleInterpreterLanes;
        var inputs = SdfShadeOps.Inputs;
        var rows = inputs.Count(Reads);
        var values = SdfDeviceLawDispatch.Dispatch(services: services, kernel: "sdf-particle-rows.comp", extension: extension,
            groups: (uint)inputs.Count, buffers: [], image: (0, Lanes));

        Assert.True((Lanes * (rows + SdfShadeProgram.MaxRegisters) * 16) <= (16 * 1024));
        Assert.Equal((int)Lanes * inputs.Count, values.Length);
        for (var lane = 0; lane < Lanes; lane++) {
            for (var index = 0; index < inputs.Count; index++) {
                var expected = Reads(inputs[index]) ? new Vector4(index + 1, lane + 1, rows, SdfShadeProgram.MaxRegisters) : Vector4.Zero;

                Assert.Equal(expected, values[(lane * inputs.Count) + index]);
            }
        }
    }
}
