using System.Globalization;
using System.Numerics;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

// The pose audit (world.mesh.posed) compares, once each published upload's fence has been waited, the pose table its
// slot's views read with the words the frame thread laid, and each posed place's stamp with the row that owns it. On a
// healthy table it compares every published upload and finds every word laid. The model device runs no pose kernel, so
// a skinned row's places are never stamped: the audit must say so, which is how it names a place its row did not pose.
public sealed class SdfMeshPoseAuditLawTests : SdfWorldPassesTestBase {
    private const int Frames = 12;

    [Fact]
    public void TheAuditComparesEveryPublishedUploadAndFindsTheTableLaid() {
        using var rig = new TemporalRig(views: 1);
        var tables = rig.Selected.Tables!;

        rig.SourceFrame = rig.SourceFrame with { MeshDraws = DrawnFrame().MeshDraws };
        rig.Produce();
        tables.ArmPoseAudit(armed: true);
        for (var frame = 0; (frame < Frames); frame++) { rig.Produce(); }

        var report = Report(tables: tables);

        Assert.True(condition: (report["uploads"] > 0L), userMessage: tables.DescribePoseAudit());
        Assert.True(condition: (report["table-words-not-laid"] == 0L), userMessage: tables.DescribePoseAudit());
        Assert.Equal(expected: 0L, actual: report["check-jobs"]);
        // Disarmed, the copies recorded while armed complete (one a ring slot at most) and no upload is compared after.
        tables.ArmPoseAudit(armed: false);
        for (var frame = 0; (frame < 4); frame++) { rig.Produce(); }

        var compared = Report(tables: tables)["uploads"];

        Assert.True(condition: (compared >= report["uploads"]), userMessage: tables.DescribePoseAudit());
        rig.Produce();
        rig.Produce();
        Assert.Equal(expected: compared, actual: Report(tables: tables)["uploads"]);
    }
    [Fact]
    public void APlaceItsRowNeverPosedIsReportedUnwritten() {
        using var rig = new TemporalRig(views: 1);
        var tables = rig.Selected.Tables!;

        var skinned = Enumerable.Range(count: 4, start: 0).Select(selector: Skinned).ToArray();

        rig.SourceFrame = rig.SourceFrame with { MeshDraws = [.. DrawnFrame().MeshDraws, .. skinned] };
        tables.ArmPoseAudit(armed: true);
        // The skinned meshes land over the frames the rig produces, at the pace of its bake under load; the audit reads
        // their rows once they are posed.
        rig.Selected.Until(step: () => {
            rig.Produce();
            return (skinned.All(predicate: draw => tables.MeshStands(mesh: draw.Mesh)) && (Report(tables: tables)["rows-audited"] > 0L));
        }, reason: () => tables.DescribePoseAudit());
        for (var frame = 0; (frame < Frames); frame++) { rig.Produce(); }

        var report = Report(tables: tables);

        Assert.True(condition: (report["places-checked"] > 0L), userMessage: tables.DescribePoseAudit());
        Assert.Equal(expected: report["places-checked"], actual: report["places-unwritten"]);
        // The check of every audited place is planned each upload; the model runs no kernel, so none is compared.
        Assert.True(condition: (report["check-jobs"] > 0L), userMessage: tables.DescribePoseAudit());
        Assert.Equal(expected: 0L, actual: report["checked-after-posing"]);
        Assert.Equal(expected: 0L, actual: report["places-foreign"]);
        Assert.Equal(expected: 0L, actual: report["table-words-not-laid"]);
    }

    // The report's numeric key=value pairs.
    private static Dictionary<string, long> Report(SdfWorldTables tables) =>
        tables.DescribePoseAudit().Split(separator: " sample=", count: 2)[0].Split(options: StringSplitOptions.RemoveEmptyEntries, separator: ' ')
            .Select(selector: static pair => pair.Split(separator: '=', count: 2))
            .Where(predicate: static pair => ((pair.Length == 2) && long.TryParse(s: pair[1], style: NumberStyles.Integer, provider: CultureInfo.InvariantCulture, result: out _)))
            .ToDictionary(keySelector: static pair => pair[0], elementSelector: static pair => long.Parse(s: pair[1], provider: CultureInfo.InvariantCulture));
    // A small skinned quad, its one member riding the draw's root slot, so its row is posed.
    private static SdfMeshDraw Skinned(int index) {
        var positions = new Vector3[] { Vector3.Zero, Vector3.UnitX, (Vector3.UnitX + Vector3.UnitY), Vector3.UnitY };
        var mesh = new SdfMesh(positions: positions, indices: new uint[] { 0, 1, 2, 0, 2, 3 },
            members: new SdfMeshMember[] { new(0, Vector3.Zero, Quaternion.Identity) }, vertexMembers: new byte[] { 0, 0, 0, 0 });

        return new SdfMeshDraw(identity: $"skinned-{index}", material: 0, mesh: mesh,
            objectToWorld: Matrix4x4.CreateTranslation(xPosition: (0.1f * index), yPosition: 0f, zPosition: 2f));
    }
}
