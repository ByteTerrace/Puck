using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfWorldTablesWorkLawTests {
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "HostGlassRevision")]
    private static extern long GlassRevision(SdfWorldTables tables, SdfFrame frame);

    [Fact]
    public void MovingGlassReusesTheMaterialSetButRemappingAndRemovalInvalidateIt() {
        using var rig = new Rig();
        var pane = new SdfMeshDraw(ResidencyTriangle(), Matrix4x4.Identity, 2, "pane") { Glass = true };
        var moved = pane.PlacedAt(Matrix4x4.CreateTranslation(Vector3.UnitX));
        var first = rig.Frame with { MeshDraws = [pane], MeshDrawsRevision = 1 };
        var next = rig.Frame with { MeshDraws = [moved], MeshDrawsRevision = 2 };
        var revision = GlassRevision(rig.Engine, first);
        Assert.Equal(revision, GlassRevision(rig.Engine, next));

        var before = GC.GetAllocatedBytesForCurrentThread();
        var last = 0L;
        for (var i = 0; i < 64; i++) {
            last = GlassRevision(rig.Engine, (i & 1) == 0 ? first : next);
        }
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(revision, last);
        Assert.Equal(0L, bytes);
        var remapped = first with { MeshDraws = [pane with { Material = 3 }] };
        Assert.Equal(revision + 1, GlassRevision(rig.Engine, remapped));
        Assert.Equal(revision + 2, GlassRevision(rig.Engine, rig.Frame));
    }

    [Fact]
    public void TheFirstFramePacksItsDefaultShadeProgramIntoTheRegionItWasBuiltWith() {
        var gpu = new FakeGpuDevice(countCalls: true);
        var shade = SdfShadeProgram.Compile(new("clock", [], [new(SdfShadePhase.Surface, "roughness", new("input", Name: "clock"))]));
        using var rig = new Rig(device: gpu, shadeDefault: shade);
        var capacity = rig.Engine.ProgramWordCapacity;
        var waits = gpu.Count(key: "IGpuDeviceContext.WaitIdle");

        // The region holds the program, the default's code and parameters, and the gloss table, a vector a material, the
        // default needs where it shades a material whose own row cannot carry its envelope.
        var appearance = rig.Frame.Program.Appearance;
        var gloss = appearance.GlossUnder(fallback: shade);
        var glossWords = (ReferenceEquals(objA: gloss, objB: appearance.Gloss) ? 0 : (4 * gloss.Materials.Count));

        Assert.Equal(rig.Frame.Program.WordCount + shade.Words.Length + shade.ParameterWords.Length + glossWords, capacity);
        rig.Render();
        Assert.Equal(waits, gpu.Count(key: "IGpuDeviceContext.WaitIdle"));
        Assert.Equal(capacity, rig.Engine.ProgramWordCapacity);

        // A larger program grows the region once, keeping room for the default, and nothing waits for the device.
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: System.Numerics.Vector3.One));

        for (var index = 0; (index < 64); index++) { builder.Sphere(material: material, radius: (1f + index)); }
        var larger = builder.Build();

        rig.Engine.UploadProgram(program: larger);
        var grown = rig.Engine.ProgramWordCapacity;

        Assert.True(grown >= (larger.WordCount + shade.Words.Length + shade.ParameterWords.Length));
        rig.Engine.Pack(frame: rig.Frame with { Program = larger });
        rig.Engine.SubmitUpload();
        Assert.Equal(grown, rig.Engine.ProgramWordCapacity);
        Assert.Equal(waits, gpu.Count(key: "IGpuDeviceContext.WaitIdle"));
    }
}
