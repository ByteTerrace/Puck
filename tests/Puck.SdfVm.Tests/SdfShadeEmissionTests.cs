using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfShadeEmissionTests {
    [Fact]
    public void ScalarAndVectorComponentsUseTheSharedHelperWithoutSubscripting() {
        var scalar = SdfShadeProgram.Compile(new("scalar", [], [new(SdfShadePhase.Surface, "roughness",
            new("component", [new("input", Name: "clock")], Name: "0"))]));
        var scalarHlsl = SdfShadeHlsl.Emit(scalar, SdfShadePhase.Surface);
        Assert.DoesNotContain("[0u]", scalarHlsl);
        Assert.Contains("sdfShadeComponent(", scalarHlsl);
        var integer = new SdfShadeExpression("component", [new("input", Name: "light.kind")], Name: "0");
        var selected = SdfShadeProgram.Compile(new("integer", [], [new(SdfShadePhase.Light, "attenuation",
            new("==", [integer, new("constant", Type: SdfShadeType.UInt, Bits: [0])]))]));
        var selectedHlsl = SdfShadeHlsl.Emit(selected, SdfShadePhase.Light);
        Assert.DoesNotContain("[0u]", selectedHlsl);
        // A specialized arm writes the constant as the literal of its bits, never a read of the program's slice.
        Assert.DoesNotContain("sdfShadeRead(slice,", selectedHlsl);
        Assert.Contains("uint4(0x00000000u, 0x00000000u, 0x00000000u, 0x00000000u).x", selectedHlsl);
        var vector = SdfShadeProgram.Compile(new("vector", [], [new(SdfShadePhase.Surface, "roughness",
            new("component", [new("input", Name: "surface.position")], Name: "1"))]));
        Assert.Contains("sdfShadeComponent(uint4(asuint(v0), 0u), 1u)", SdfShadeHlsl.Emit(vector, SdfShadePhase.Surface));
    }
}
