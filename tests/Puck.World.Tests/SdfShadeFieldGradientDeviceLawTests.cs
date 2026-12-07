using System.Numerics;
using System.Runtime.Versioning;
using Puck.Abstractions.Gpu;
using Puck.SdfVm;
using Puck.Testing;
using Xunit;
using static Puck.World.Tests.SdfDeviceLawDispatch;

namespace Puck.World.Tests;

[SupportedOSPlatform("windows10.0.15063")]
[Trait("Category", "Gpu")]
public sealed class SdfShadeFieldGradientDeviceLawTests {
    [Fact]
    public void VulkanFieldSlopeMatchesTheValueDifference() {
        using var device = HeadlessVulkanDevice.Create(applicationName: nameof(SdfShadeFieldGradientDeviceLawTests));

        Verify(services: device.Services, extension: ".spv");
    }

    [Fact]
    public void DirectXFieldSlopeMatchesTheValueDifference() {
        using var device = DirectXTestDevices.Hardware();

        Verify(services: device.Services, extension: ".dxil");
    }

    private static void Verify(GpuDeviceServices services, string extension) {
        const uint Key = 0x3F800000;
        const int Start = SdfFrameSampled.TableHeaderWords;
        const int Header = Start + 1;
        const int Values = Header + SdfFrameSampled.FieldHeaderWords;
        var table = new uint[Values + 8];

        table[SdfFrameSampled.TableFieldBaseWord] = Start;
        table[Start] = 1;
        table[Header + SdfFrameSampled.FieldKeyWord] = Key;
        table[Header + SdfFrameSampled.FieldValuesWord] = Values;
        table[Header + SdfFrameSampled.FieldColumnsWord] = 2;
        table[Header + SdfFrameSampled.FieldRowsWord] = 2;
        table[Header + SdfFrameSampled.FieldLayersWord] = 2;
        table[Header + SdfFrameSampled.FieldCellWord] = BitConverter.SingleToUInt32Bits(value: 2);

        float[] values = [1, 4, 16, 13, 3, 11, 10, 2];
        for (var cell = 0; cell < values.Length; cell++) {
            table[Values + cell] = BitConverter.SingleToUInt32Bits(value: values[cell]);
        }

        // The interior of both layers, the held X and Z bands, outside the lattice, and a missing row.
        var key = BitConverter.UInt32BitsToSingle(value: Key);
        Vector4[] points = [
            new(1.25f, 0.5f, 2.5f, key), new(1.25f, 2.5f, 2.5f, key),
            new(0.5f, 0.5f, 1.5f, key), new(1.5f, 0.5f, 3.5f, key),
            new(-0.5f, 0.5f, 1.5f, key), new(1.25f, 0.5f, 2.5f, 0),
        ];
        using var fields = Upload<uint>(services: services, data: table);
        using var probes = Upload<Vector4>(services: services, data: points);
        var differences = Dispatch(services: services, kernel: "sdf-shade-field-gradient.comp", extension: extension,
            groups: (uint)points.Length, buffers: [(fields, 4, false), (probes, 16, false)], image: (2, 1));

        Assert.Equal(expected: points.Length, actual: differences.Length);
        Assert.All(collection: differences, action: difference => Assert.InRange(actual: difference.Length(), low: 0f, high: 0.001f));
    }
}
