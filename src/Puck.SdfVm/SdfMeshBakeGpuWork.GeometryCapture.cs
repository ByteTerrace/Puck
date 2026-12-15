using Puck.Hosting.Jobs;
using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

internal sealed partial class SdfMeshBakeGpuWork {
    // The packet already owns both host buffers. Hand it off before resuming the lattice so no copies,
    // oracle work or file writes run on the GPU service thread. The readback slot is free immediately.
    private bool CaptureGeometry(SdfMeshPathBake.GeometryWork work) {
        if (m_captureArm?.Pending is not { Geometry: { } kind } pending || kind != work.Packet.Kind
            || (pending.Selector is { } selector && selector != work.Selector)
            || m_captureArm.Take(pending) is not { } request) { return false; }
        m_bake.SubmitJob(new GeometryCaptureJob(m_captureArm, request, work));
        return true;
    }

    private sealed class GeometryCaptureJob(SdfMeshBakeCaptureArm arm, SdfMeshBakeCaptureArm.Request request,
        SdfMeshPathBake.GeometryWork work) : SdfMeshPathBake.BakeJob(SdfMeshPathBake.BakeJob.Kind.Answer) {
        private int m_row;

        protected override JobStep Run(JobUnit unit) {
            var packet = work.Packet;
            try {
                if (request.UntilMiss) {
                    var input = packet.Input.Span;
                    var output = packet.Output.Span;
                    var end = Math.Min(packet.Rows, m_row + (packet.Kind == SdfGeometryKind.Crossings ? 4096 : 256));
                    for (; m_row < end; m_row++) {
                        var error = SdfMeshBakeReplay.GeometryError(packet.Kind, input, output, m_row);
                        if (!(error <= SdfMeshBakeReplay.ContourTolerance)) { break; }
                    }
                    if (m_row == end && end < packet.Rows) { return JobStep.Continue; }
                }
                if (m_row == packet.Rows) {
                    arm.Rearm(request);
                    arm.Finish($"passed over a matching {packet.Kind} packet ({packet.Rows} rows)");
                } else {
                    var file = SdfMeshBakeCapture.FromGeometry(packet, work.Selector, request.Note);
                    file.Write(request.Path);
                    arm.Finish($"captured '{request.Path}' kernel={packet.Kind} selector={work.Selector} rows={packet.Rows}");
                }
            } catch (Exception exception) {
                // Diagnostics must never discard or modify the lattice's answer.
                arm.Finish($"capture to '{request.Path}' failed with {exception.GetType().Name} ({exception.Message})");
            }
            packet.Answer();
            work.Resume();
            return JobStep.Done;
        }

        protected override void Drop() {
            arm.Finish($"capture to '{request.Path}' abandoned with its packet");
            work.Drop();
        }
    }
}
