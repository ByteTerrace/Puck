using System.Globalization;
using System.Text;
using Puck.Testing;

namespace Puck.Shaders.Tests;

// Resolved ports: what a package pass's recording binds at each port is a cache of the port's storage. A node keeps one
// set of resolved ports a turn of its rings (the frame slots against a history's two instances), judges each port against
// its storage on every frame, and resolves again only the ports whose storage moved.
public sealed partial class RenderGraphRuntimeLawTests {
    // The fake device runs the default three frames in flight, and a history the fragment neither draws nor publishes
    // keeps two instances, so every storage a port names returns every six frames.
    private const int PortTurns = 6;

    [Fact]
    public void APackagePassesPortsStandFromTurnToTurnAndAreResolvedAgainWhenTheirGraphIsReplaced() {
        var gpu = new FakePipelineGpu();
        var recorders = new Recorders();
        var view = new ViewPackage { PortLog = [] };

        recorders.Registry.Register(factory: view, package: RenderGraphPackageCatalog.SdfWorld);
        using var runtime = Runtime(gpu, recorders, Set(PackageInstance()), PackageView, new RenderGraphRuntimeGraph[1]);
        var node = runtime.Node(instance: 0);
        var passes = SdfWorldPackage.NativeFragment.Passes.Count;
        var index = 0L;

        // Every turn records once, resolving its ports, before any of them can stand.
        TestLiveness.Until(step: () => {
            ProducePackageFrame(frameIndex: index++, runtime: runtime);
            return (node.FrameCounter >= (2UL * PortTurns));
        });

        var settled = PortCounts(node: node);
        var logged = view.PortLog.Count;
        var rendered = node.FrameCounter;

        for (var frame = 0; (frame < (2 * PortTurns)); frame++) {
            ProducePackageFrame(frameIndex: index++, runtime: runtime);
        }

        var standing = PortCounts(node: node);

        // Every frame recorded every pass, and none of them resolved a port: each stood on its turn's resolution.
        Assert.Equal(expected: (rendered + (2UL * PortTurns)), actual: node.FrameCounter);
        Assert.Equal(expected: (logged + (2 * PortTurns * passes)), actual: view.PortLog.Count);
        Assert.Equal(expected: settled.Resolved, actual: standing.Resolved);
        Assert.True(condition: (standing.Stood > settled.Stood));
        // A standing port names the storage its turn's recording named, and the frames between named other storage: the
        // ports follow the rings rather than holding one resolution.
        for (var at = logged; (at < view.PortLog.Count); at++) {
            Assert.Equal(expected: view.PortLog[(at - (PortTurns * passes))], actual: view.PortLog[at]);
        }
        Assert.Contains(collection: Enumerable.Range(start: (view.PortLog.Count - passes), count: passes), filter: at => (view.PortLog[at] != view.PortLog[(at - passes)]));

        // A replaced graph brings new port arrays, and with them a resolution of every port.
        var revision = node.WorkRevision;

        view.Revision++;
        TestLiveness.Until(step: () => {
            ProducePackageFrame(frameIndex: index++, runtime: runtime);
            return (node.WorkRevision > revision);
        });
        rendered = node.FrameCounter;
        TestLiveness.Until(step: () => {
            ProducePackageFrame(frameIndex: index++, runtime: runtime);
            return (node.FrameCounter > rendered);
        });
        Assert.True(condition: (PortCounts(node: node).Resolved > standing.Resolved));
    }

    // The ports a node's recordings resolved and left standing, from the line its record times are read by.
    private static (long Resolved, long Stood) PortCounts(ShaderPipelineRenderNode node) {
        var line = new StringBuilder();

        node.AppendRecordTimes(into: line);

        var text = line.ToString();

        return (ValueOf(key: " ports-resolved=", text: text), ValueOf(key: " ports-stood=", text: text));
    }
    private static long ValueOf(string text, string key) {
        var start = (text.IndexOf(value: key, comparisonType: StringComparison.Ordinal) + key.Length);
        var end = text.IndexOf(value: ' ', startIndex: start);

        return long.Parse(s: ((end < 0) ? text[start..] : text[start..end]), provider: CultureInfo.InvariantCulture);
    }
}
