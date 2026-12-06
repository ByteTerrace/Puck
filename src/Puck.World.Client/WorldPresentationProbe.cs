using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Puck.Maths;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.World.Protocol;

namespace Puck.World.Client;

/// <summary>A finite observation of public presentation inputs, independent of authority replay and renderer caches.
/// Its nullable observer is absent outside an armed window; ordinary play performs no hashing or sample allocation.
/// Each observed tick also keeps the composed camera of the recorded seat (<see cref="WorldPresentationCamera"/>), read
/// from the published view <c>world.view.camera</c> reads (<see cref="WorldSeatViewports"/>), so a flown path, a framing
/// or a cinematic is a camera track the document carries beside the signatures.</summary>
public sealed class WorldPresentationProbe(TimeProvider? time = null) {
    /// <summary>The largest finite tick window this diagnostic retains.</summary>
    public const int MaximumSamples = 65536;
    /// <summary>The document schema tag every <see cref="WorldPresentationTrace"/> carries.</summary>
    public const string SchemaVersion = "puck.presentation.trace.v1";

    private readonly TimeProvider m_time = (time ?? TimeProvider.System);
    private readonly Lock m_gate = new();

    private Recording? m_recording;
    private Recording? m_last;
    private string? m_pendingMark;

    /// <summary>Gets the armed observer, or null when presentation should record nothing.</summary>
    public WorldPresentationProbe? Observer => ((Volatile.Read(location: ref m_recording) is null) ? null : this);
    /// <summary>Gets what armed the observation standing, or null when a person's command armed it or none stands: a
    /// holder (a recording that writes the track beside its video) is not replaced or ended by another arm.</summary>
    public string? Holder {
        get {
            lock (m_gate) { return m_recording?.Holder; }
        }
    }

    /// <summary>Arms an inclusive tick window, replacing the previous observation.</summary>
    /// <param name="firstTick">The first tick to observe.</param>
    /// <param name="lastTick">The last tick to observe.</param>
    /// <param name="measureFirstTick">The first measured tick after any warmup; absent means the first tick.</param>
    /// <param name="seat">The zero-based seat whose composed camera each sample keeps.</param>
    /// <param name="openEnded">Whether the window is a ceiling: the read-back then ends at the last tick observed, so a
    /// recording stopped early lists no ticks it never reached as missing.</param>
    /// <param name="holder">What arms it, when not a person's command; see <see cref="Holder"/>.</param>
    public void Begin(ulong firstTick, ulong lastTick, ulong? measureFirstTick = null, int seat = 0, bool openEnded = false, string? holder = null) {
        if ((lastTick < firstTick) || ((lastTick - firstTick) >= MaximumSamples)) { throw new ArgumentOutOfRangeException(nameof(lastTick), $"An observation needs 1..{MaximumSamples} ticks in order."); }
        var measured = (measureFirstTick ?? firstTick);

        if ((measured < firstTick) || (measured > lastTick)) { throw new ArgumentOutOfRangeException(nameof(measureFirstTick), "The measured interval must lie inside the observed window."); }
        ArgumentOutOfRangeException.ThrowIfNegative(value: seat);

        var recording = new Recording(first: firstTick, last: lastTick, measureFirst: measured, seat: seat, armed: m_time.GetTimestamp(), openEnded: openEnded, holder: holder);

        lock (m_gate) { m_last = recording; m_pendingMark = null; Volatile.Write(location: ref m_recording, value: recording); }
    }
    /// <summary>Arms the window that starts at the tick the client has now delivered and runs for a duration: the form
    /// that needs no tick arithmetic from the caller and cannot miss the presented ticks, since they are counted on the
    /// same client the frames present.</summary>
    /// <param name="client">The client whose delivered tick and step the window is counted from.</param>
    /// <param name="seconds">The duration, in seconds of simulation time, or null for the longest window
    /// (<see cref="MaximumSamples"/> ticks, ended by <see cref="End"/>).</param>
    /// <param name="seat">The zero-based seat whose composed camera each sample keeps.</param>
    /// <param name="holder">What arms it, when not a person's command; see <see cref="Holder"/>.</param>
    /// <returns>The last tick of the window.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The duration needs no tick or more than
    /// <see cref="MaximumSamples"/>, or the world has not stepped yet.</exception>
    public ulong BeginNow(WorldClient client, double? seconds, int seat = 0, string? holder = null) {
        ArgumentNullException.ThrowIfNull(argument: client);

        var first = client.Tick;
        var ticks = ((ulong)MaximumSamples);

        if (seconds is { } duration) {
            if (client.StepTicks == 0UL) { throw new ArgumentOutOfRangeException(nameof(seconds), "The world has not stepped yet, so a duration has no tick length."); }

            var count = Math.Ceiling(a: ((duration * FixedTickConversion.TicksPerSecond) / client.StepTicks));

            if (!(count >= 1d) || (count > MaximumSamples)) { throw new ArgumentOutOfRangeException(nameof(seconds), $"A recording needs 1..{MaximumSamples} ticks of this world."); }
            ticks = ((ulong)count);
        }

        var last = (first + (ticks - 1UL));

        Begin(firstTick: first, lastTick: last, seat: seat, openEnded: (seconds is null), holder: holder);

        return last;
    }
    /// <summary>Stops observation while retaining its snapshot for read-back.</summary>
    public void End() { lock (m_gate) { Volatile.Write(location: ref m_recording, value: null); m_pendingMark = null; } }
    /// <summary>Marks the next observed tick, a moment the author calls a key.</summary>
    /// <param name="label">The mark's label, or null for an unnamed one.</param>
    /// <returns>Whether an observation stands to take it.</returns>
    public bool Mark(string? label) {
        lock (m_gate) {
            if (m_recording is null) { return false; }
            m_pendingMark = (label ?? string.Empty);
            return true;
        }
    }
    /// <summary>Observes the final composed frame. Signatures fold public program, camera/framing and transform inputs,
    /// including rigid-copy roots; they are diagnostics, never simulation state or an image-equivalence proof.</summary>
    /// <param name="tick">The authority tick whose delivered state this frame presents.</param>
    /// <param name="frame">The actual composed frame.</param>
    /// <param name="deltaSeconds">The effective presentation advancement after clock policy.</param>
    /// <param name="interpolationAlpha">The effective interpolation fraction after clock policy.</param>
    /// <param name="scope">The logical authority presenting the frame.</param>
    /// <param name="documentId">The authored document identity, not its process activation token.</param>
    /// <param name="width">The actual composed render width.</param>
    /// <param name="height">The actual composed render height.</param>
    /// <param name="viewports">The seats' published views this frame, whose recorded seat gives the sample its camera;
    /// null keeps no camera.</param>
    /// <param name="roster">The seat table, whose recorded seat gives the camera its view mode and framing.</param>
    public void Record(ulong tick, SdfFrame frame, float deltaSeconds, float interpolationAlpha, string scope, string? documentId, uint width, uint height, WorldSeatViewports? viewports = null, PlayerRoster? roster = null) {
        if (Volatile.Read(location: ref m_recording) is null) { return; }
        lock (m_gate) {
            if (m_recording is not { } recording) { return; }
            recording.Offered++;
            recording.LastOfferedTick = tick;
            if ((tick < recording.First) || (tick > recording.Last)) { return; }
            var timestamp = m_time.GetTimestamp();
            ref var entry = ref recording.Entries[checked((int)(tick - recording.First))];

            entry.OutOfOrder |= (recording.HasTick && (tick < recording.HighestTick));
            recording.HighestTick = Math.Max(val1: recording.HighestTick, val2: tick);
            recording.HasTick = true;
            if (entry.Count < 2) { entry.Count++; }
            if (entry.Count != 1) { return; }
            recording.Count++;
            if (!ReferenceEquals(objA: recording.Program, objB: frame.Program)) {
                recording.ProgramHash = ProgramHash(program: frame.Program);
                recording.Program = frame.Program;
            }
            entry.Timestamp = timestamp;
            entry.ClockWhole = frame.Clock.Whole;
            entry.ClockFraction = unchecked((ulong)BitConverter.DoubleToInt64Bits(value: frame.Clock.Fraction));
            entry.Time = BitConverter.SingleToUInt32Bits(value: frame.Time);
            entry.Delta = BitConverter.SingleToUInt32Bits(value: deltaSeconds);
            entry.Alpha = BitConverter.SingleToUInt32Bits(value: interpolationAlpha);
            entry.Scope = scope;
            entry.DocumentId = documentId;
            entry.Program = recording.ProgramHash;
            entry.Views = ViewsHash(frame: frame);
            entry.Transforms = TransformsHash(frame: frame, unsupportedCount: out entry.UnsupportedIdentityCount, unsupportedTypes: recording.UnsupportedIdentityTypes);
            entry.ViewCount = frame.Views.Count;
            entry.TransformCount = frame.DynamicTransforms.Count;
            entry.Width = width;
            entry.Height = height;
            entry.MeshInstanceCount = frame.MeshInstances.Count;
            entry.MeshAssetSlotCount = frame.MeshAssetSlots.Count;
            entry.HostDrawCount = frame.MeshDraws.Count;
            entry.TickLocked = frame.TickLocked;
            entry.ConvergesLighting = frame.ConvergesLighting;
            entry.Mark = m_pendingMark;
            m_pendingMark = null;

            var view = (viewports?.Seat(slot: recording.Seat) ?? default);

            entry.HasCamera = view.Present;
            if (view.Present) {
                var state = roster?.Seat(slot: recording.Seat)?.View;

                entry.Eye = view.Camera.Position;
                entry.Forward = view.Camera.Forward;
                entry.Up = view.Camera.Up;
                entry.Target = view.Target;
                entry.FieldOfView = view.VerticalFieldOfView;
                entry.FirstPerson = (state?.FirstPerson ?? false);
                entry.CameraSource = view.Source;
                entry.CameraName = view.CameraName;
                entry.Framing = state?.Framings.Active;
            }
        }
    }
    /// <summary>Copies a coherent snapshot, or returns null before any observation began. Coverage is complete only
    /// when every requested tick appeared once and in order; duplicate samples never overwrite the first sample.</summary>
    /// <returns>The immutable read-back of the latest observation.</returns>
    public WorldPresentationTrace? Read() {
        lock (m_gate) {
            if (m_last is not { } recording) { return null; }
            var samples = new List<WorldPresentationSample>(capacity: recording.Count);
            var missing = new List<ulong>();
            var duplicates = new List<ulong>();
            var outOfOrder = new List<ulong>();
            // An open-ended window is a ceiling: it reads as far as the last tick observed.
            var span = (recording.OpenEnded ? (recording.HasTick ? checked((int)(recording.HighestTick - recording.First) + 1) : 1) : recording.Entries.Length);
            var last = (recording.First + ((ulong)(span - 1)));

            for (var index = 0; (index < span); index++) {
                var tick = (recording.First + ((ulong)index));
                var entry = recording.Entries[index];

                if (entry.Count == 0) { missing.Add(item: tick); continue; }
                if (entry.Count > 1) { duplicates.Add(item: tick); }
                if (entry.OutOfOrder) { outOfOrder.Add(item: tick); }
                samples.Add(item: new WorldPresentationSample(tick, entry.ClockWhole, entry.ClockFraction.ToString(format: "x16", provider: CultureInfo.InvariantCulture), entry.Time, entry.Delta, entry.Alpha,
                    entry.Scope!, entry.DocumentId, entry.Program.ToString(format: "x16", provider: CultureInfo.InvariantCulture), entry.Views.ToString(format: "x16", provider: CultureInfo.InvariantCulture), entry.Transforms.ToString(format: "x16", provider: CultureInfo.InvariantCulture), entry.ViewCount, entry.TransformCount,
                    entry.TickLocked, entry.ConvergesLighting, entry.Width, entry.Height, entry.MeshInstanceCount, entry.MeshAssetSlotCount, entry.HostDrawCount, entry.UnsupportedIdentityCount) {
                    Seconds = m_time.GetElapsedTime(endingTimestamp: entry.Timestamp, startingTimestamp: recording.Armed).TotalSeconds,
                    Mark = entry.Mark,
                    Camera = (entry.HasCamera ? CameraOf(entry: in entry) : null),
                });
            }
            var start = recording.Entries[checked((int)(recording.MeasureFirst - recording.First))];
            var end = recording.Entries[(span - 1)];
            double? elapsed = (((start.Count > 0) && (end.Count > 0) && (end.Timestamp >= start.Timestamp))
                ? m_time.GetElapsedTime(endingTimestamp: end.Timestamp, startingTimestamp: start.Timestamp).TotalMilliseconds : null);

            return new WorldPresentationTrace(recording.First, last, recording.MeasureFirst, recording.Count,
                ((missing.Count == 0) && (duplicates.Count == 0) && (outOfOrder.Count == 0)), missing.ToArray(), duplicates.ToArray(), outOfOrder.ToArray(), elapsed, samples.ToArray(), recording.UnsupportedIdentityTypes.Order(comparer: StringComparer.Ordinal).ToArray()) {
                Seat = (recording.Seat + 1),
                FramesOffered = recording.Offered,
                LastOfferedTick = (recording.Offered == 0L) ? null : recording.LastOfferedTick,
            };
        }
    }
    private static WorldPresentationCamera CameraOf(in Entry entry) => new(
        Eye: [entry.Eye.X, entry.Eye.Y, entry.Eye.Z],
        Forward: [entry.Forward.X, entry.Forward.Y, entry.Forward.Z],
        Up: [entry.Up.X, entry.Up.Y, entry.Up.Z],
        Target: [entry.Target.X, entry.Target.Y, entry.Target.Z],
        FieldOfView: entry.FieldOfView,
        View: (entry.FirstPerson ? "first" : "third"),
        Source: entry.CameraSource!
    ) { Camera = entry.CameraName, Framing = entry.Framing };
    /// <summary>Serializes the current snapshot through the generated diagnostic contract.</summary>
    /// <returns>The structured read-back, or JSON null before any observation began.</returns>
    public string ReadJson() => JsonSerializer.Serialize(Read(), WorldPresentationTraceJsonContext.Default.WorldPresentationTrace);

    private static ulong ProgramHash(SdfProgram program) {
        var hash = ProbeHash.Create();

        hash.Add(value: ((uint)program.WordCount));
        foreach (var word in program.FieldWords) { hash.Add(value: word); }
        foreach (var word in program.ShadingWords) { hash.Add(value: word); }
        hash.Add(value: ((uint)program.Appearance.ScreenSurfaces.Count));
        foreach (var surface in program.Appearance.ScreenSurfaces) {
            hash.Add(value: (uint)surface.ScreenIndex);
            hash.AddBits(value: surface.Origin.X); hash.AddBits(value: surface.Origin.Y); hash.AddBits(value: surface.Origin.Z);
            hash.AddBits(value: surface.Right.X); hash.AddBits(value: surface.Right.Y); hash.AddBits(value: surface.Right.Z);
            hash.AddBits(value: surface.Up.X); hash.AddBits(value: surface.Up.Y); hash.AddBits(value: surface.Up.Z);
            hash.AddBits(value: surface.HalfWidth); hash.AddBits(value: surface.HalfHeight);
        }
        return hash.Value;
    }
    private static ulong ViewsHash(SdfFrame frame) {
        var hash = ProbeHash.Create();

        hash.Add(value: ((uint)frame.Views.Count));
        foreach (var view in frame.Views) {
            var camera = view.Camera;

            hash.AddBits(value: camera.Position); hash.AddBits(value: camera.Right); hash.AddBits(value: camera.Up); hash.AddBits(value: camera.Forward);
            hash.AddBits(value: camera.TanHalfFieldOfView); hash.AddBits(value: camera.AspectRatio); hash.AddBits(value: camera.Near); hash.AddBits(value: camera.FrustumOffset.X); hash.AddBits(value: camera.FrustumOffset.Y);
            hash.AddBits(value: view.Region.X); hash.AddBits(value: view.Region.Y); hash.AddBits(value: view.Region.Width); hash.AddBits(value: view.Region.Height);
            hash.AddBits(value: view.RenderScale); hash.AddBits(value: view.ResolvedRenderScale); hash.AddBits(value: view.UpscaleSharpness); hash.AddBits(value: view.ScreenFidelity);
            hash.AddBits(value: view.DemandHeight); hash.AddBits(value: view.DisplayHeight ?? -1f); hash.Add(value: view.CutRevision); hash.Add(value: ((byte)(view.Elsewhere ? 1 : 0))); hash.Add(value: ((byte)(view.Unexposed ? 1 : 0))); hash.AddBits(value: view.WindowAdaptation);
            hash.AddBits(value: view.Quality.SkyFieldScale); hash.Add(value: ((uint)view.Quality.ShadowResolution));
            hash.Add(value: ((byte)(view.Quality.GeometryOnly ? 1 : 0))); hash.Add(value: ((byte)(view.Quality.DisableAmbientOcclusion ? 1 : 0))); hash.Add(value: ((byte)(view.Quality.DisableSoftShadows ? 1 : 0))); hash.Add(value: ((byte)(view.Quality.Temporal ? 1 : 0)));
            hash.Add(value: ((uint)view.StampFade.FirstSlot)); hash.Add(value: ((uint)view.StampFade.SlotCount)); hash.AddBits(value: view.StampFade.Opacity);
            hash.Add(value: ((uint)view.PoseOverlay.FirstSlot)); hash.Add(value: ((uint)view.PoseOverlay.SlotCount)); hash.Add(value: ((uint)view.PoseOverlay.OverlaySlot));
        }
        return hash.Value;
    }
    private static ulong TransformsHash(SdfFrame frame, HashSet<string> unsupportedTypes, out int unsupportedCount) {
        var hash = ProbeHash.Create();

        unsupportedCount = 0;
        hash.Add(value: ((uint)frame.DynamicTransforms.Count));
        foreach (var transform in frame.DynamicTransforms) { AddTransform(hash: ref hash, value: transform); }
        hash.Add(value: ((uint)frame.MeshInstances.Count));
        foreach (var copy in frame.MeshInstances) {
            AddIdentity(ref hash, copy.Identity, unsupportedTypes, ref unsupportedCount);
            AddIdentity(ref hash, (copy.MotionIdentity ?? copy.Identity), unsupportedTypes, ref unsupportedCount);
            hash.Add(value: unchecked((uint)copy.AssetSlot)); hash.Add(value: unchecked((uint)copy.FrameSlot)); AddTransform(hash: ref hash, value: copy.Transform); hash.AddBits(value: copy.Scale);
            hash.Add(value: ((byte)(copy.IsDynamic ? 1 : 0))); hash.Add(value: ((byte)(copy.UsesRootMaterialFrame ? 1 : 0))); hash.Add(value: ((uint)copy.Material));
            hash.Add(value: ((byte)(copy.TemplateRange.HasValue ? 1 : 0)));
            if (copy.TemplateRange is { } range) { hash.Add(value: ((uint)range.FirstInstance)); hash.Add(value: ((uint)range.InstanceCount)); }
            hash.Add(value: ((uint)copy.OtherAssetSlots.Count)); foreach (var slot in copy.OtherAssetSlots) { hash.Add(value: unchecked((uint)slot)); }
            AddMesh(hash: ref hash, mesh: copy.Mesh);
            hash.Add(value: ((byte)(copy.Clip.HasValue ? 1 : 0)));
            if (copy.Clip is { } clip) { hash.AddBits(value: clip.Plane); hash.AddBits(value: clip.CopyRotation); hash.AddBits(value: clip.CopyTranslation); hash.AddBits(value: clip.CopyPlane); hash.AddBits(value: clip.CopyScale); }
        }
        hash.Add(value: ((uint)frame.MeshAssetSlots.Count));
        foreach (var slot in frame.MeshAssetSlots) { hash.Add(value: unchecked((uint)slot)); }
        hash.Add(value: ((uint)frame.MeshDraws.Count));
        foreach (var draw in frame.MeshDraws) {
            AddIdentity(ref hash, draw.Identity, unsupportedTypes, ref unsupportedCount);
            AddIdentity(ref hash, (draw.MotionIdentity ?? draw.Identity), unsupportedTypes, ref unsupportedCount);
            AddMesh(hash: ref hash, mesh: draw.Mesh);
            hash.AddBits(value: draw.PlacementIn(transforms: frame.DynamicTransforms)); hash.Add(value: unchecked((uint)(draw.FrameSlot ?? -1))); hash.Add(value: ((uint)draw.Material));
            hash.AddBits(value: draw.CarryRotation); hash.AddBits(value: draw.CarryTranslation); hash.AddBits(value: draw.CarryScale); hash.AddBits(value: draw.ClipPlane);
            hash.Add(value: ((byte)(draw.IsDynamic ? 1 : 0))); hash.Add(value: ((byte)(draw.Glass ? 1 : 0))); hash.Add(value: ((byte)(draw.UsesRootMaterialFrame ? 1 : 0)));
        }
        hash.Add(value: ((uint)frame.SlotClips.Count));
        foreach (var clip in frame.SlotClips) {
            hash.Add(value: ((uint)clip.FirstSlot)); hash.Add(value: ((uint)clip.SlotCount)); hash.AddBits(value: clip.Plane); hash.AddBits(value: clip.CopyRotation);
            hash.AddBits(value: clip.CopyTranslation); hash.AddBits(value: clip.CopyPlane); hash.AddBits(value: clip.CopyScale);
        }
        return hash.Value;
    }
    private static void AddMesh(ref ProbeHash hash, SdfMesh? mesh) {
        hash.Add(value: ((byte)((mesh is null) ? 0 : 1)));
        if (mesh is null) { return; }
        // Mesh memories are borrowed, unlike SdfProgram's private immutable words. Read live contents rather than
        // caching a signature by object reference and missing an in-place authoring change.
        using var held = mesh.Hold();
        // A chunked mesh's triangles are its chunks', which the walk below hashes.
        var indices = ((mesh.Chunks.Count == 0) ? held.Indices.Span : default);

        hash.Add(value: ((uint)held.Positions.Length)); foreach (var value in held.Positions.Span) { hash.AddBits(value: value); }
        hash.Add(value: ((uint)indices.Length)); foreach (var value in indices) { hash.Add(value: value); }
        hash.Add(value: ((uint)held.Normals.Length)); foreach (var value in held.Normals.Span) { hash.AddBits(value: value); }
        hash.Add(value: ((uint)held.TriangleMaterials.Length)); foreach (var value in held.TriangleMaterials.Span) { hash.Add(value: value); }
        hash.Add(value: ((uint)mesh.Members.Length)); foreach (var member in mesh.Members.Span) { hash.Add(value: ((long)member.SlotOffset)); hash.AddBits(value: member.Position); hash.AddBits(value: member.Orientation); }
        hash.Add(value: ((uint)mesh.VertexMembers.Length)); hash.Add(values: mesh.VertexMembers.Span);
        hash.Add(value: ((uint)mesh.Influences.Length));
        foreach (var influence in mesh.Influences.Span) { hash.Add(value: influence.Blend); hash.Add(value: influence.GradientXY); hash.Add(value: influence.GradientZ); }
        hash.AddBits(value: mesh.BakeCell); hash.Add(value: ((byte)(mesh.Encloses ? 1 : 0)));
        hash.Add(value: ((uint)mesh.Levels.Count));
        for (var level = 1; (level <= mesh.Levels.Count); level++) {
            var levelIndices = held.LevelIndices(level: level).Span;
            var levelMaterials = held.LevelMaterials(level: level).Span;

            hash.AddBits(value: mesh.Levels[(level - 1)].Error); hash.Add(value: ((uint)levelIndices.Length)); foreach (var value in levelIndices) { hash.Add(value: value); }
            hash.Add(value: ((uint)levelMaterials.Length)); foreach (var value in levelMaterials) { hash.Add(value: value); }
        }
        hash.Add(value: ((uint)mesh.Chunks.Count)); foreach (var chunk in mesh.Chunks) { AddMesh(hash: ref hash, mesh: chunk); }
    }
    private static void AddIdentity(ref ProbeHash hash, object identity, HashSet<string> unsupportedTypes, ref int unsupportedCount) {
        // Logical authored names are comparable across fresh processes; opaque host identities are not.
        if (identity is WorldPickTarget target) { hash.Add(value: "world"); hash.Add(value: target.Placement); hash.Add(value: ((long)(target.BodyIndex ?? -1))); hash.Add(value: target.Prototype); hash.Add(value: ((long)(target.Occurrence ?? -1))); hash.Add(value: ((long)target.CreationSlots)); if (target.Scatter is { } scatter) { hash.Add(value: scatter); } } else if (identity is ValueTuple<WorldPickTarget, WorldEntityAddress, int> motion) {
            hash.Add(value: "body-motion"); AddIdentity(hash: ref hash, identity: motion.Item1, unsupportedCount: ref unsupportedCount, unsupportedTypes: unsupportedTypes);
            hash.Add(value: motion.Item2.Authority); hash.Add(value: ((long)motion.Item2.Index)); hash.Add(value: ((long)motion.Item2.Generation)); hash.Add(value: ((byte)(motion.Item2.Titled ? 1 : 0))); hash.Add(value: ((long)motion.Item3));
        } else if (identity is ValueTuple<string, string, int> occurrence) { hash.Add(value: "placement-motion"); hash.Add(value: occurrence.Item1); hash.Add(value: occurrence.Item2); hash.Add(value: ((long)occurrence.Item3)); } else if (identity is WorldPlacementStamper.StaticMeshIdentity mesh) { hash.Add(value: "placement-mesh"); hash.Add(value: mesh.Scope); hash.Add(value: mesh.Placement); hash.Add(value: ((long)mesh.Ordinal)); } else if (identity is string name) { hash.Add(value: "name"); hash.Add(value: name); } else if (identity is int ordinal) { hash.Add(value: "ordinal"); hash.Add(value: ((long)ordinal)); } else { hash.Add(value: "unsupported"); var typeName = (identity.GetType().FullName ?? identity.GetType().Name); hash.Add(value: typeName); unsupportedTypes.Add(item: typeName); unsupportedCount++; }
    }
    private static void AddTransform(ref ProbeHash hash, DynamicTransform value) { hash.AddBits(value: value.Position); hash.AddBits(value: value.Orientation); hash.AddBits(value: value.Lanes); hash.AddBits(value: value.Scale); hash.AddBits(value: value.MaterialScale); }

    private sealed class Recording(ulong first, ulong last, ulong measureFirst, int seat, long armed, bool openEnded, string? holder) {
        public readonly ulong First = first, Last = last, MeasureFirst = measureFirst;
        public readonly Entry[] Entries = new Entry[checked((int)((last - first) + 1))];
        public readonly int Seat = seat;
        public readonly long Armed = armed;
        public readonly bool OpenEnded = openEnded;
        public readonly string? Holder = holder;

        public int Count;
        public bool HasTick;
        public long Offered;
        public ulong HighestTick, LastOfferedTick, ProgramHash;
        public SdfProgram? Program;

        public readonly HashSet<string> UnsupportedIdentityTypes = new(comparer: StringComparer.Ordinal);
    }
    private struct Entry {
        public int Count, ViewCount, TransformCount, MeshInstanceCount, MeshAssetSlotCount, HostDrawCount, UnsupportedIdentityCount;
        public bool OutOfOrder, TickLocked, ConvergesLighting;
        public long Timestamp;
        public ulong ClockWhole, ClockFraction, Program, Views, Transforms;
        public uint Time, Delta, Alpha, Width, Height;
        public string? Scope, DocumentId;
        public bool HasCamera, FirstPerson;
        public float FieldOfView;
        public Vector3 Eye, Forward, Up, Target;
        public string? CameraSource, CameraName, Framing, Mark;
    }
}
/// <summary>An immutable finite presentation observation, with timing separate from compared semantic samples.</summary>
/// <param name="FirstTick">The first requested tick.</param>
/// <param name="LastTick">The last requested tick.</param>
/// <param name="MeasureFirstTick">The first measured tick after warmup.</param>
/// <param name="SampleCount">The number of distinct ticks observed.</param>
/// <param name="Complete">Whether coverage is exact, unique and ordered.</param>
/// <param name="Missing">Requested ticks never observed.</param>
/// <param name="DuplicateTicks">Ticks observed more than once.</param>
/// <param name="OutOfOrderTicks">Ticks observed after a higher tick.</param>
/// <param name="ElapsedMilliseconds">Monotonic interval from the first measured sample to the last requested sample.</param>
/// <param name="Samples">The first semantic sample of each observed tick, in tick order.</param>
/// <param name="UnsupportedIdentityTypes">Host identity types with no public semantic encoding; such samples cannot qualify equivalence.</param>
public sealed record WorldPresentationTrace(ulong FirstTick, ulong LastTick, ulong MeasureFirstTick, int SampleCount, bool Complete,
    ulong[] Missing, ulong[] DuplicateTicks, ulong[] OutOfOrderTicks, double? ElapsedMilliseconds, WorldPresentationSample[] Samples, string[] UnsupportedIdentityTypes) {
    /// <summary>Gets the document schema tag, <see cref="WorldPresentationProbe.SchemaVersion"/>.</summary>
    public string Schema { get; init; } = WorldPresentationProbe.SchemaVersion;
    /// <summary>Gets the one-based seat whose composed camera each sample keeps.</summary>
    public int Seat { get; init; } = 1;
    /// <summary>Gets how many frames the presentation offered while the observation was armed, whichever tick they
    /// presented: zero means no frame composed at all, while a count with no samples means every frame presented a tick
    /// outside the window (see <see cref="LastOfferedTick"/>).</summary>
    public long FramesOffered { get; init; }
    /// <summary>Gets the tick the latest offered frame presented, or null when none was offered.</summary>
    public ulong? LastOfferedTick { get; init; }
}
/// <summary>Public derived inputs of one actually composed frame; bit patterns preserve exact floating-point values.</summary>
/// <param name="Tick">The delivered authority tick.</param>
/// <param name="ClockWhole">The actual presentation clock's whole engine tick.</param>
/// <param name="ClockFractionBits">The clock fraction's double bit pattern as hexadecimal.</param>
/// <param name="TimeBits">The presentation seconds' float bits.</param>
/// <param name="DeltaBits">The effective presentation interval's float bits.</param>
/// <param name="AlphaBits">The effective interpolation fraction's float bits.</param>
/// <param name="Scope">The presenting logical authority.</param>
/// <param name="DocumentId">The authored document identity.</param>
/// <param name="Program">The current immutable program's content signature.</param>
/// <param name="Views">The actual camera/framing inputs' signature.</param>
/// <param name="Transforms">The actual public pose/copy/clip inputs' signature.</param>
/// <param name="ViewCount">The actual number of views.</param>
/// <param name="TransformCount">The actual number of dynamic-transform rows.</param>
/// <param name="TickLocked">Whether the frame pins presentation to completed ticks.</param>
/// <param name="ConvergesLighting">Whether the frame requires synchronous lighting convergence.</param>
/// <param name="Width">The actual render width.</param>
/// <param name="Height">The actual render height.</param>
/// <param name="MeshInstanceCount">The actual rigid-copy roster size.</param>
/// <param name="MeshAssetSlotCount">The actual shared asset slot count.</param>
/// <param name="HostDrawCount">The actual host-supplied mesh draw count before bake dressing.</param>
/// <param name="UnsupportedIdentityCount">Identity values without a semantic encoding; nonzero prevents equivalence qualification.</param>
public sealed record WorldPresentationSample(ulong Tick, ulong ClockWhole, string ClockFractionBits, uint TimeBits, uint DeltaBits, uint AlphaBits,
    string Scope, string? DocumentId, string Program, string Views, string Transforms, int ViewCount, int TransformCount, bool TickLocked, bool ConvergesLighting,
    uint Width, uint Height, int MeshInstanceCount, int MeshAssetSlotCount, int HostDrawCount, int UnsupportedIdentityCount) {
    /// <summary>Gets the seconds from arming to this frame on the presentation's monotonic clock, the one a recording's
    /// video frames are stamped on.</summary>
    public double Seconds { get; init; }
    /// <summary>Gets the label of the mark this tick carries (<see cref="WorldPresentationProbe.Mark"/>), empty for an
    /// unnamed one, or null when none.</summary>
    public string? Mark { get; init; }
    /// <summary>Gets the recorded seat's composed camera, or null when the seat resolved no view this frame.</summary>
    public WorldPresentationCamera? Camera { get; init; }
}
/// <summary>The composed camera of the recorded seat for one frame: the view <c>world.view.camera</c> reads, in world
/// metres.</summary>
/// <param name="Eye">The eye as x, y, z.</param>
/// <param name="Forward">The unit direction the camera renders along as x, y, z.</param>
/// <param name="Up">The unit up of the camera basis as x, y, z.</param>
/// <param name="Target">The point the camera was aimed at as x, y, z.</param>
/// <param name="FieldOfView">The vertical field of view, in radians.</param>
/// <param name="View">The seat's mode, <c>first</c> or <c>third</c>.</param>
/// <param name="Source">What supplied the camera: <c>seat</c>, <c>framing</c> or <c>override</c>.</param>
public sealed record WorldPresentationCamera(float[] Eye, float[] Forward, float[] Up, float[] Target, float FieldOfView, string View, string Source) {
    /// <summary>Gets the named camera supplying the view, or null.</summary>
    public string? Camera { get; init; }
    /// <summary>Gets the framing row the seat holds, or null.</summary>
    public string? Framing { get; init; }
}

/// <summary>The generated JSON contract of <see cref="WorldPresentationTrace"/>, the document <c>world.view.trace</c>
/// writes.</summary>
[JsonSerializable(typeof(WorldPresentationTrace))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
public partial class WorldPresentationTraceJsonContext : JsonSerializerContext { }
