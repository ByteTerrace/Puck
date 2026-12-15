using Puck.Abstractions.Collections;
using Puck.Abstractions.Memory;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Puck.SdfVm;

public sealed partial class SdfMeshIrradiance {
    // A slot may return to the same source and cut while an older readback is in flight.
    // Generation distinguishes those bindings even if the two cameras coincide.
    private readonly record struct CameraBinding(ulong Reader, int View, ReferenceRevision Cut, byte Audience, long Generation);
    private long m_cameraBinding;
    private Task? m_gpuCameraSampleTask;
    // The device's side of the camera sample in flight, whose Answered tells host work (HostWorking) from device work.
    private SdfMeshProbeGpuWork.CameraSampleAnswer? m_gpuCameraSampleAnswer;
    // The camera sample's lighting rows, which the next sample rewrites once this one's job has answered.
    private Vector4[]? m_gpuCameraSampleLightingRows;
    // The latest completed GPU reading. Exposure adapts over seconds, so a view reads its own latest row at whatever
    // position its camera now stands; only a cut (fresh) asks for a row scheduled after the view's cut.
    private GpuCameraSampleReading? m_gpuCameraSample;
    private uint[] m_gpuCameraSampleWritable = [];
    // What the last scheduled camera sample asked: its distinct positions, the volume key and scene, and each view's cut.
    // The key names the light the sample reads, which is what the device shows: the publication and its shown generation
    // (m_shown), never what the host has accepted and not yet published, so a sample begun before a publish step runs is
    // asked again once it has.
    private Vector3[] m_gpuCameraSampleAsked = [];
    private int[] m_gpuCameraSampleAskedRows = [];
    private CameraBinding[] m_gpuCameraSampleAskedViews = [];
    private (int Geometry, int Window, int Lighting, int Publication, long Shown) m_gpuCameraSampleKey;
    private SdfMeshIrradianceScene? m_gpuCameraSampleScene;
    private SdfMeshProbeGpuWork? m_gpuCameraSampleAskedOf;
    private long m_gpuCameraSampleAt;
    // Whether the sample in flight was asked only because what it samples moved (a camera, or a medium riding a moving
    // shape): the same key, scene, client and views as the sample before it, with an answer standing.
    private bool m_gpuCameraSampleSteady;
    // The rendered demand as the latest Stage saw it. A row keeps its original view index across sparse captures.
    private Vector3[] m_gpuCameraSampleViewPositions = [];
    private CameraBinding[] m_gpuCameraSampleViews = [];
    // The frame thread's scratch for a schedule's distinct positions and each view's row among them.
    private Vector3[] m_gpuCameraSamplePositions = [];
    private int[] m_gpuCameraSampleRows = [];

    // One completed reading: SdfMeshProbeRelight.CameraSampleOutputWords words a distinct position, and for each view its row
    // and its identity at the current cut.
    // A camera sample the device answered, with the publication whose records it read: it answers only while that
    // publication stands (TryGpuCameraSample), since nothing accepted under an ended one may reach a reader.
    // AskedAt is the Time timestamp it was asked at.
    private sealed record GpuCameraSampleReading(SdfMeshProbeGpuWork Client, uint[] Words, Vector3[] Positions, int[] Rows,
        CameraBinding[] Views, int Publication, long AskedAt);

    // Enqueue after dropping the volume gate: service admission takes its own gate before reading this volume.
    // A converged frame also awaits its final camera sample, so its lighting never depends on asynchronous progress.
    // The media are the indices of the frame's bounded media whose centres are sampled beside the cameras.
    private void ScheduleGpuCameraSamples(SdfFrame frame, SdfDisplayDemand demand, ReadOnlySpan<int> media) {
        SdfMeshProbeGpuWork gpu;
        Snapshot snapshot;
        Vector3[] positions;
        int[] rows;
        CameraBinding[] views;
        Vector4[] origins;
        long[] rays;
        ReadOnlyMemory<Vector4> lighting;
        int words;
        uint[] result;
        long askedAt;
        using (EnterStaging()) {
            var count = demand.RenderedCount;
            if (m_gpuCameraSampleViewPositions.Length != count) {
                m_gpuCameraSampleViewPositions = new Vector3[count];
                m_gpuCameraSampleViews = new CameraBinding[count];
            }
            for (var view = 0; view < count; view++) {
                var reader = demand.Observers[view];
                m_gpuCameraSampleViewPositions[view] = reader.Camera.Position;
                ref var binding = ref m_gpuCameraSampleViews[view];
                var current = new CameraBinding(reader.LightingReader, reader.View, new(reader.Source, reader.CutRevision),
                    reader.Audience, binding.Generation);
                if (binding.Generation == 0 || current != binding) {
                    binding = current with { Generation = ++m_cameraBinding };
                }
            }
            if (count == 0) { return; }
            // A scene the probe service could not bind binds no camera sample either: the sample waits for the rebuild that
            // replaces it (m_sceneUnplaced) rather than queueing behind the cancelled head.
            // Nor does a capture a withdrawal refused: the sample waits for the withdrawal's own capture.
            if (GpuTrace is not { } client || m_disposed || !WindowsStand || !DeviceShows || m_sceneUnplaced || m_withdrawOwed) { return; }
            // A fault is Stage's to report, once, as the worker's is.
            if (m_gpuCameraSampleTask is { IsCompleted: false } or { IsFaulted: true }) { return; }
            if (frame.ConvergesLighting && (m_owed || TraceActive)) { return; }
            // The distinct positions and each view's row are composed in scratch, and copied out only for a sample that is
            // scheduled: a frame that asks nothing new allocates nothing.
            var scratchRows = ArrayCapacity.EnsureScratch(ref m_gpuCameraSampleRows, count);
            var scratchPositions = ArrayCapacity.EnsureScratch(ref m_gpuCameraSamplePositions, (count + media.Length));
            var distinct = 0;
            for (var view = 0; view < count; view++) {
                var position = m_gpuCameraSampleViewPositions[view];
                var row = Array.IndexOf(array: scratchPositions, value: position, startIndex: 0, count: distinct);
                if (row < 0) { row = distinct++; scratchPositions[row] = position; }
                scratchRows[view] = row;
            }
            // Each held medium's centre is sampled beside the cameras: the light it scatters is the light measured there
            // (SdfVolumeLight), read through TrySampleCamera by its position.
            foreach (var volume in media) {
                if (frame.Volumes[volume].PosedBy(transforms: frame.DynamicTransforms) is not { } posed) { continue; }
                if (Array.IndexOf(array: scratchPositions, value: posed.Center, startIndex: 0, count: distinct) < 0) { scratchPositions[distinct++] = posed.Center; }
            }
            var key = (m_geometry, m_windowVersion, m_lightingVersion, m_publication, m_shown);
            var sameClient = ReferenceEquals(m_gpuCameraSampleAskedOf, client);
            var sameScene = SdfMeshIrradianceScene.SameGpuContent(m_gpuCameraSampleScene, m_scene);
            var cut = !m_gpuCameraSampleViews.AsSpan().SequenceEqual(m_gpuCameraSampleAskedViews) ||
                !scratchRows.AsSpan(0, count).SequenceEqual(m_gpuCameraSampleAskedRows);
            var moved = !scratchPositions.AsSpan(start: 0, length: distinct).SequenceEqual(m_gpuCameraSampleAsked);
            if (sameClient && sameScene && m_gpuCameraSampleKey == key && !moved && !cut) { return; }
            // A camera sample shares the service's one admitted job with the relight, so movement and lighting are read at
            // most every LightingInterval; a cut is read at once, since its view's exposure waits for it.
            if (!frame.ConvergesLighting && !cut && Time.GetElapsedTime(m_gpuCameraSampleAt) < LightingInterval) { return; }
            if (TakeSnapshot() is not { } captured) { return; }
            snapshot = captured;
            result = ArrayCapacity.EnsureScratch(ref m_gpuCameraSampleWritable, (distinct * SdfMeshProbeRelight.CameraSampleOutputWords) + 1);
            positions = scratchPositions.AsSpan(start: 0, length: distinct).ToArray();
            rows = scratchRows.AsSpan(start: 0, length: count).ToArray();
            views = [.. m_gpuCameraSampleViews];
            // Rewritten in place only here, with the one camera sample a volume runs at a time completed (above), so no job in
            // flight still reads the rows a new camera sample rewrites.
            lighting = LightingRows(snapshot.Lighting, in snapshot, snapshot.Lighting.Feedback && snapshot.Layout.Bounce, rows: ref m_gpuCameraSampleLightingRows);
            gpu = client;
            words = m_volume.Length;
            origins = new Vector4[positions.Length];
            rays = new long[positions.Length];
            for (var i = 0; i < origins.Length; i++) {
                var reuse = sameClient && sameScene && key.Item1 == m_gpuCameraSampleKey.Geometry && i < m_gpuCameraSampleAsked.Length && positions[i] == m_gpuCameraSampleAsked[i];
                origins[i] = new(positions[i], reuse ? 0 : 1);
                rays[i] = SdfMeshProbeGpuWork.CameraSampleRays(probes: AnsweredByProbes(position: positions[i], row: i, viewRows: rows), fresh: !reuse);
            }
            m_gpuCameraSampleSteady = (sameClient && sameScene && (m_gpuCameraSampleKey == key) && !cut && (m_gpuCameraSample is not null));
            m_gpuCameraSampleAsked = positions;
            m_gpuCameraSampleAskedRows = rows;
            m_gpuCameraSampleAskedViews = views;
            m_gpuCameraSampleKey = key;
            m_gpuCameraSampleScene = m_scene;
            m_gpuCameraSampleAskedOf = client;
            m_gpuCameraSampleAt = Time.GetTimestamp();
            askedAt = m_gpuCameraSampleAt;
        }
        var answer = gpu.CameraSample(snapshot.Scene, origins, rays, lighting, words, snapshot.Publication, result);
        lock (m_gate) {
            m_gpuCameraSampleAnswer = answer;
            m_gpuCameraSampleTask = ReadCameraSample(gpu, snapshot, answer, positions, rows, views, result, askedAt);
        }
    }
    // Whether the probes about a sampled position answered it the last time it was read, which prices its next sample
    // (CameraSampleRays): the latest reading's row at the same position, or else the row of the view now asking for `row`.
    // Under the gate.
    private bool AnsweredByProbes(Vector3 position, int row, int[] viewRows) {
        if (m_gpuCameraSample is not { } reading) { return false; }
        var previous = Array.IndexOf(array: reading.Positions, value: position);
        if (previous < 0) {
            var view = Array.IndexOf(array: viewRows, value: row);
            if ((view >= 0) && (view < reading.Rows.Length)) { previous = reading.Rows[view]; }
        }
        return ((previous >= 0) && ((reading.Words[((previous + 1) * SdfMeshProbeRelight.CameraSampleOutputWords) - 1] & 3) == 1));
    }
    // A method of its own rather than a local function of ScheduleGpuCameraSamples: a local function that captures the schedule's
    // locals makes the compiler allocate their closure on entry, on every frame, though most frames return before they
    // are set.
    private async Task ReadCameraSample(SdfMeshProbeGpuWork gpu, Snapshot snapshot, SdfMeshProbeGpuWork.CameraSampleAnswer answer, Vector3[] positions, int[] rows,
        CameraBinding[] views, uint[] result, long askedAt) {
        try {
            await answer.Completion.ConfigureAwait(false);
            // Admission checked the scene and the publication (KeepsGpuCommit), and the device read the volume they stood
            // for, so the reading stands for its positions even when the window or the geometry has moved on since.
            lock (m_gate) {
                if (m_disposed || !ReferenceEquals(GpuTrace, gpu)) { return; }
                // A sample lit under a capture a withdrawal has since refused, or read from a publication since ended
                // (EndPublication), is discarded, and asked again.
                if ((snapshot.Withdrawals != m_withdrawals) || !PublicationStands(publication: snapshot.Publication, era: snapshot.Era)
                    || !views.AsSpan().SequenceEqual(m_gpuCameraSampleViews)) {
                    m_gpuCameraSampleAskedOf = null;
                    return;
                }
                // Every camera reader holds this gate. After the exchange, no reader can reach the former answer.
                m_gpuCameraSampleWritable = m_gpuCameraSample?.Words ?? [];
                m_gpuCameraSample = new GpuCameraSampleReading(gpu, result, positions, rows, views, snapshot.Publication, askedAt);
            }
        } catch (OperationCanceledException) {
            // Admission saw an obsolete window or a stopping device; the next Stage asks again.
            lock (m_gate) { m_gpuCameraSampleAskedOf = null; }
        } finally { snapshot.Scene.Dispose(); }
    }

    /// <summary>Names what a view's camera sample waits for while it has none, for <c>world.exposure</c>: <c>window</c>
    /// before the volume has a window, <c>scene-build</c> before the volume's scene is built (which the CPU trace answers
    /// from), <c>cpu</c> when the volume samples on the CPU alone; and for the device's camera sample, <c>scene</c> or
    /// <c>scene-upload</c> before the device holds the volume's scene, <c>scene-rebuild</c> while the probe service could not
    /// bind the volume's scene and its replacement is being built, <c>unpublished</c> before it holds a publication of
    /// the volume, <c>camera-sample</c> while a camera sample is in flight, <c>unasked</c> before any answered, and <c>cut</c> while
    /// the answered camera sample was asked before the view's latest cut.</summary>
    /// <returns>The wait's name.</returns>
    internal string CameraSampleWait() {
        // The client's gate is never taken under this one: its admission takes this gate under its own.
        var client = GpuTrace;
        var scene = client?.SceneWait;
        lock (m_gate) {
            if (!WindowsStand) { return "window"; }
            if (m_scene is null) { return "scene-build"; }
            if (client is null) { return "cpu"; }
            if (scene is not null) { return scene; }
            if (m_sceneUnplaced) { return "scene-rebuild"; }
            if (!DeviceShows) { return "unpublished"; }
            if (m_gpuCameraSampleTask is { IsCompleted: false }) { return "camera-sample"; }
            return ((m_gpuCameraSample is null) ? "unasked" : "cut");
        }
    }
    /// <summary>Reads the device's latest camera sample at a position it sampled (a view's camera or a bounded medium's
    /// centre), never tracing in its place.</summary>
    /// <param name="position">The sampled position, in world units, exactly as it was scheduled.</param>
    /// <param name="light">The six rows to fill with the light received along +X, -X, +Y, -Y, +Z and -Z, RGB in nits.</param>
    /// <param name="skyVisibility">The share of the sky the position sees open, or zero when nothing answers.</param>
    /// <param name="reach">The camera samples' reach the reading was read under (<see cref="CameraSampleReach"/>), which a
    /// reader that keeps what it derives from it stamps it with (<see cref="SdfCameraSampleHold{T}"/>).</param>
    /// <returns>Whether the latest reading answers for the position.</returns>
    public bool TryReadSample(Vector3 position, Span<Vector3> light, out float skyVisibility, out long reach) {
        lock (m_gate) {
            reach = m_cameraSampleReach;
            if (TryGpuCameraSample(light: light, position: position, skyVisibility: out skyVisibility, source: out _)) { return true; }
        }
        skyVisibility = 0f;
        return false;
    }
    // Called under the volume gate. No hierarchy traversal, ray shading or waiting occurs on the frame thread once the
    // device has answered for this shot. TrySampleCamera can seed the camera on the CPU until then. Even after that
    // seed, only a row scheduled under the view's current cut may replace it.
    private bool TryGpuCameraSample(Vector3 position, Span<Vector3> light, out float skyVisibility, out SdfCameraSampleSource source) {
        skyVisibility = 1;
        source = SdfCameraSampleSource.None;
        if (m_gpuCameraSample is not { } reading || !ReferenceEquals(reading.Client, GpuTrace) || (reading.Publication != m_publication)) { return false; }
        var row = -1;
        var viewed = false;
        // The read names a position, not a view, so where several views share an eye each must have its own cut answered:
        // a row asked before any one's latest cut answers none of them, and they hold what they showed until it does.
        for (var view = 0; (view < m_gpuCameraSampleViewPositions.Length); view++) {
            if (m_gpuCameraSampleViewPositions[view] != position) { continue; }
            viewed = true;
            if ((view >= reading.Rows.Length) || (reading.Views[view] != m_gpuCameraSampleViews[view])) { return false; }
            row = reading.Rows[view];
        }
        // A position read by no view of this frame answers only from its own row.
        if (!viewed) { row = Array.IndexOf(reading.Positions, position); }
        if (row < 0) { return false; }
        var words = reading.Words.AsSpan(row * SdfMeshProbeRelight.CameraSampleOutputWords, SdfMeshProbeRelight.CameraSampleOutputWords);
        source = (words[^1] & 3) switch { 1 => SdfCameraSampleSource.Probes, 2 => SdfCameraSampleSource.CameraTrace, _ => SdfCameraSampleSource.None };
        if (source == SdfCameraSampleSource.None) { return false; }
        skyVisibility = BitConverter.UInt32BitsToSingle(words[^2]);
        if (!light.IsEmpty) { MemoryMarshal.Cast<uint, Vector3>(words[..18]).CopyTo(light); }
        return true;
    }
}
