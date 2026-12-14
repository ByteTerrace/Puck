using System.Numerics;
using System.Reflection;
using Puck.Abstractions.Jobs;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// Laws over the trace judge's check (<c>SdfMeshTraceJudge</c>) as the bake's floor judgement runs it on a pool worker:
/// as resumable work cut at every resume point, it gives the one-shot check's verdict, so a floor judged across many
/// units is admitted or declined as one judged at once.
/// </summary>
public sealed class SdfMeshTraceJudgeLawTests {
    private static readonly Type Judge = typeof(SdfMesh).Assembly.GetType(name: "Puck.SdfVm.SdfMeshTraceJudge", throwOnError: true)!;
    private static readonly Type Judging = Judge.GetNestedType(name: "Judging", bindingAttr: BindingFlags.NonPublic)!;

    [Fact]
    public void AThinPartCanPassAtProbeSpacingButRequirePromotionForDisplay() {
        var floor = Plane(1);
        var finer = Plane(4, lifted: true, lift: 0.09f);
        try {
            Assert.True(OneShot(floor, finer));
            var check = (IResumableWork)Activator.CreateInstance(Judging, [floor, finer])!;
            using var held = (IDisposable)check;
            Judging.GetProperty("Reach")!.SetValue(check, 0.025f);
            Assert.True(check.Advance(WorkBudget.Unbounded));
            Assert.False((bool)Judging.GetProperty("Admitted")!.GetValue(check)!);
        } finally {
            finer.Release();
            floor.Release();
        }
    }

    [Fact]
    public void ADenseFaceAndItsTwoTriangleFloorCoverEachOther() {
        var floor = Plane(1);
        var finer = Plane(640);
        var tiled = Plane(96);
        try {
            Assert.True(OneShot(floor, finer));
            Assert.True(OneShot(tiled, finer));
        } finally {
            tiled.Release();
            floor.Release();
            finer.Release();
        }
    }

    [Fact]
    public void AJudgementCutAtEveryResumePointGivesTheOneShotVerdict() {
        // A floor of two triangles over a square, and a finer mesh tiling the same square: the floor stands for it. The
        // same finer mesh with a part a metre above the square: the floor lost it.
        var floor = Plane(divisions: 1);
        var finer = Plane(divisions: 40);
        var lost = Plane(divisions: 40, lifted: true);

        foreach (var (pair, admitted) in new[] { ((floor, finer), true), ((floor, lost), false) }) {
            var (stepped, steps) = Stepped(finer: pair.Item2, floor: pair.Item1);

            Assert.Equal(expected: admitted, actual: OneShot(finer: pair.Item2, floor: pair.Item1));
            Assert.Equal(expected: admitted, actual: stepped);
            // A budget spent from the start stops the check at its first resume point past a step's first items, so the
            // pair's witnesses and grids took many steps.
            Assert.True(condition: (steps > 4), userMessage: $"the check took {steps} steps");
        }
    }

    // A square of side four metres in the XZ plane, cut into `divisions` squares a side of two triangles each; lifted adds
    // one triangle a metre above it.
    private static SdfMesh Plane(int divisions, bool lifted = false, float lift = 1f) {
        var positions = new List<Vector3>();
        var indices = new List<uint>();
        var side = (4f / divisions);

        for (var z = 0; (z <= divisions); z++) {
            for (var x = 0; (x <= divisions); x++) { positions.Add(item: new Vector3(x: (x * side), y: 0f, z: (z * side))); }
        }
        for (var z = 0; (z < divisions); z++) {
            for (var x = 0; (x < divisions); x++) {
                var corner = (uint)((z * (divisions + 1)) + x);

                indices.AddRange(collection: [corner, (corner + (uint)(divisions + 1)), (corner + 1), (corner + 1), (corner + (uint)(divisions + 1)), (corner + (uint)(divisions + 2))]);
            }
        }
        if (lifted) {
            var first = (uint)positions.Count;

            positions.AddRange(collection: [new Vector3(x: 1f, y: lift, z: 1f), new Vector3(x: 1.1f, y: lift, z: 1f), new Vector3(x: 1f, y: lift, z: 1.1f)]);
            indices.AddRange(collection: [first, (first + 2), (first + 1)]);
        }
        return new SdfMesh(positions: positions.ToArray(), indices: indices.ToArray());
    }
    private static bool OneShot(SdfMesh floor, SdfMesh finer) =>
        (bool)Judge.GetMethod(name: "Admits", bindingAttr: (BindingFlags.Public | BindingFlags.Static))!.Invoke(obj: null, parameters: [floor, finer])!;
    // The check run under a budget spent before each step, counting its steps.
    private static (bool Admitted, int Steps) Stepped(SdfMesh floor, SdfMesh finer) {
        var judging = (IResumableWork)Activator.CreateInstance(type: Judging, args: [floor, finer])!;
        var steps = 1;

        try {
            while (!judging.Advance(budget: WorkBudget.Until(deadline: 1L))) { steps++; }
            return ((bool)Judging.GetProperty(name: "Admitted")!.GetValue(obj: judging)!, steps);
        } finally {
            ((IDisposable)judging).Dispose();
        }
    }
}
