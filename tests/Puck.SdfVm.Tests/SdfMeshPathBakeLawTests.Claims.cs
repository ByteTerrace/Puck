using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Puck.Abstractions.Memory;
using Puck.Testing;
using Xunit;
using static Puck.SdfVm.Tests.SdfWorldTablesUploadLawTests;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfMeshPathBakeLawTests {
    // A rung the host refused its workspace is resumed once the room holds that peak (ResumeRoomWaits), and its next
    // attempt reserves the peak from its first admission on, before it samples anything, rather than its lattice alone:
    // an attempt holding only its lattice spent its sampling and planning with the room open to other work, and was
    // refused again at the same stage (55 refusals over 19 rungs in ten minutes of the Gallery).
    [Fact]
    public void ARungRefusedItsWorkspaceHoldsThatPeakFromItsNextAttemptsFirstAdmission() {
        var clock = VirtualClock.ForDevice();
        var account = ShortfallAccount();
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device, time: clock);
        using var rig = new Rig(slots: 1, selector: selector, clock: clock);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            HostAccount = account,
            Identity = new(value: 7),
            Residency = "claim",
            PlannedTier = static group => group.CoarsestTier,
        });
        var bake = run.Bake;

        LandAhead(bake: bake, value: true);
        Shape[] shapes = [Shapes[2] with { Half = new Vector3(value: 0.125f) }];

        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(x: 8f, y: 0.5f, z: 2f))]) { FarDistance = 100f };

        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Engine.UploadProgram(program);
        rig.Engine.MeshDemand = bake.Demand;

        // The rung's lattice is admitted; then the room is gone, so its next stage that grows is refused.
        TestLiveness.Until(reason: Describe, step: () => {
            Step();
            return (GroupReserved() > 0L);
        });
        var lattice = GroupReserved();

        account.SetHostBar(1, includeAuthoring: true);
        TestLiveness.Until(reason: Describe, step: () => {
            Step();
            return bake.DescribeResidency(radius: 100f).Contains(comparisonType: StringComparison.Ordinal, value: "room-refusals=1 ");
        });
        var refused = Regex.Match(input: bake.DescribeResidency(radius: 100f), pattern: @"request=Workspace allowance=\w+ need=(\d+)B");

        Assert.True(condition: refused.Success, userMessage: Describe());
        // The refused stage ran beside its slabs' readback, whose window the need counts and the readback's own owner
        // holds; the group's claim is the rest.
        var peak = (long.Parse(s: refused.Groups[1].Value, provider: CultureInfo.InvariantCulture) - SdfMeshPathBake.ReadbackBytes);

        Assert.True(condition: (peak > lattice), userMessage: $"The refused peak {peak}B is no more than the lattice's {lattice}B: {Describe()}");

        // The room returns. The rung resumes, and its next attempt's first admission holds the peak it was refused.
        account.SetHostBar(null);
        var first = 0L;

        TestLiveness.Until(reason: Describe, step: () => {
            Step();
            if (!bake.DescribeResidency(radius: 100f).Contains(comparisonType: StringComparison.Ordinal, value: "room-resumed=1 ")) { return false; }
            first = GroupReserved();
            return (first > 0L);
        });
        Assert.True(condition: (first >= peak), userMessage: $"The attempt after a refusal of {peak}B first reserved {first}B: {Describe()}");

        var frames = 0;

        TestLiveness.Until(reason: Describe, step: () => {
            var seen = SdfMeshPathBake.Progress;

            Step();
            if (bake.DrawsOwn && !bake.Pending) { return true; }
            Assert.True(condition: (++frames < (8 * MostAhead)), userMessage: $"No mesh within {frames} frames of the room's return: {Describe()}");
            if (bake.WorkingGroups > 0) { _ = SdfMeshPathBake.WaitForProgress(since: seen, timeout: TimeSpan.FromMilliseconds(milliseconds: 250)); }
            return false;
        });
        Assert.Contains(expectedSubstring: "room-refusals=1 ", actualString: bake.DescribeResidency(radius: 100f));

        string Describe() => $"group-reserved={GroupReserved()} {bake.DescribeUnsettled()} {bake.DescribeResidency(radius: 100f)}";
        long GroupReserved() => account.ReadOwners().Owners
            .Where(predicate: static owner => (!owner.Disposed && (owner.Name == "mesh-bake-group")))
            .Sum(selector: static owner => owner.ReservationPeak);
        void Step() {
            var dressed = run.Dresser.Dress(frame);

            if (bake.TryTake(bake.Program, out var batch)) { bake.Complete(batch: batch, samples: Answer(batch: batch, materials: materials, shapes: shapes)); }
            RenderRootCut(frame: dressed, rig: rig);
            bake.ObserveResidency(tables: rig.Engine);
        }
    }
}
