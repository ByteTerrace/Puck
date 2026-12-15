using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.SdfVm;

// Table overlays share measured light, never an authority or its draw table. The static
// digest is the caster journal's key. The labels and the readers' current latch are both
// required because identical samples can have different disclosure histories.
internal readonly record struct SdfLightingKey(MultisetDigest Scene, ulong Inputs, DeliveryLabel Sky, DeliveryLabel Openings,
    SdfIndirectTier Tier, SdfIndirectWindow Window, SdfIndirectGains Gains, SdfIndirectLightingGrid Grid);

internal readonly record struct SdfLightingPublication(SdfMeshIrradianceParameters Parameters, DeliveryLabel Label,
    IGpuBuffer? Feedback, IGpuBuffer? Lights, long Revision);

public sealed partial class SdfResidencyGrant {
    internal SdfLightingKey? LightKey;
    internal SdfResidencyGrant? Producer;
    internal SdfMeshIrradiance? Volume;
    internal SdfLightingPublication Publication;
    internal SdfLightingPublication Reading;
    internal bool WaitingForLight;
    internal string? LightingName;
    internal long LightFrame;
    internal SdfDisplayDemand? LightDemand;
    internal readonly List<(ulong Id, SdfDisplayDemand Demand)> Readers = [];
}

public sealed partial class SdfResidencySelector {
    internal bool FollowLighting(SdfResidencyGrant grant, SdfLightingKey key, SdfMeshIrradiance volume, long frame,
        DeliveryLatch latch, out SdfLightingPublication publication) {
        lock (m_gate) {
            grant.LightFrame = frame;
            grant.Volume = volume;
            if (grant.LightKey != key) {
                if (grant.Producer == grant) { DisconnectReaders(grant); }
                grant.LightKey = key;
                grant.Publication = default;
                grant.Producer = null;
            }
            foreach (var other in m_grants) {
                if (other == grant || other.Producer != other || other.LightKey != key || other.LightFrame + 1 < frame ||
                    other.Demand.Observers.IsEmpty || other.Volume is null) { continue; }
                publication = other.Publication;
                if (latch.IsLatched && publication.Feedback is not null && !publication.Label.Allows(in latch)) { continue; }
                grant.Producer = other;
                grant.Reading = publication;
                grant.WaitingForLight = false;
                return true;
            }
            grant.Producer = grant;
            grant.WaitingForLight = false;
            grant.Reading = default;
            publication = default;
            return false;
        }
    }

    // The selector requests a rung. Its geometry and bake
    // identity are independent of the lighting code that chose it.
    internal static int TraceTier(SdfResidencyGrant? grant, SdfFrame frame, Vector3 center, Vector3 half, int finest, int floor) {
        var windows = grant?.Selector.TraceWindows(grant) ?? default;
        var level = SdfMeshIrradiance.FinestOf(frame.IndirectLevels);
        var initial = level == 1 ? frame.IndirectWindow.Middle : SdfMeshIrradiance.LevelsOf(frame.IndirectTier)[level].Spacing;
        return ProbeTier(windows, center, half, frame.FarDistance, initial, finest, floor);
    }

    // The installed window includes its actual look-ahead and the spacing of a smaller or shared volume. Before
    // publication, budget for the finest configured level. Neither display pixels nor detail bias select this rung.
    private static int ProbeTier(SdfMeshIrradianceParameters windows, Vector3 center, Vector3 half, float reach,
        Vector3 initialSpacing, int finest, int floor) {
        var spacing = initialSpacing;
        for (var level = 0; level < SdfMeshIrradianceProbe.Levels; level++) {
            var window = windows.Window(level);
            if (!window.Present) { continue; }
            spacing = window.Spacing;
            var low = new Vector3(window.Low.X, window.Low.Y, window.Low.Z) * spacing;
            var high = low + new Vector3(window.Dims.X, window.Dims.Y, window.Dims.Z) * spacing;
            var gap = Vector3.Max(Vector3.Max(low - center, center - high) - half, Vector3.Zero);
            if (gap.LengthSquared() <= reach * reach) { break; }
        }
        var cell = MathF.Min(spacing.X, MathF.Min(spacing.Y, spacing.Z)) * 0.25f;
        // A declined floor itself can never be its own alternative. A large floor may skip several rungs.
        return Math.Max(finest, Math.Min(floor - 1, SdfMeshTier.Finest(cell)));
    }

    // Size a trace product from the windows this residency can actually read, including an overlay.
    private SdfMeshIrradianceParameters TraceWindows(SdfResidencyGrant grant) {
        lock (m_gate) {
            return grant.Producer is null ? default :
                (grant.Producer == grant ? grant.Publication.Parameters : grant.Reading.Parameters);
        }
    }

    internal SdfDisplayDemand LightingDemand(SdfResidencyGrant grant) {
        lock (m_gate) {
            var readers = grant.Readers;
            readers.Clear();
            foreach (var other in m_grants) {
                if (other == grant || other.Producer != grant || other.LightKey != grant.LightKey ||
                    other.LightFrame + 1 < grant.LightFrame || other.Demand.Observers.IsEmpty) { continue; }
                readers.Add((ReferenceSerial.Of(other), other.Demand));
            }
            return grant.LightDemand = SdfDisplayDemand.WithReaders(grant.Demand, readers, grant.LightDemand);
        }
    }

    internal void PublishLighting(SdfResidencyGrant grant, SdfLightingPublication publication) {
        lock (m_gate) {
            if (grant.Producer != grant) { return; }
            if (grant.Publication == publication) { return; }
            grant.Publication = publication;
            foreach (var reader in m_grants) {
                if (reader != grant && reader.Producer == grant) { reader.WaitingForLight = true; }
            }
        }
    }

    // Parallel packs can finish in either order. Read the producer again after the join,
    // using the follower's own delivery latch. A former producer cannot supply a new key.
    internal SdfLightingPublication RefreshLighting(SdfResidencyGrant grant, DeliveryLatch latch) {
        lock (m_gate) {
            if (grant.Producer is { } source && source.Producer == source && source.LightKey == grant.LightKey &&
                (source.Publication.Feedback is null || !latch.IsLatched || source.Publication.Label.Allows(in latch))) {
                grant.WaitingForLight = false;
                return grant.Reading = source.Publication;
            }
            grant.WaitingForLight = true;
            return grant.Reading = default;
        }
    }

    private void DisconnectReaders(SdfResidencyGrant producer) {
        foreach (var peer in m_grants) {
            if (peer == producer || peer.Producer != producer) { continue; }
            peer.Producer = null;
            peer.WaitingForLight = true;
        }
    }

    internal bool KeepsLight(IGpuBuffer buffer) {
        lock (m_gate) {
            foreach (var grant in m_grants) {
                if (ReferenceEquals(buffer, grant.Reading.Feedback) || ReferenceEquals(buffer, grant.Reading.Lights)) { return true; }
            }
            return false;
        }
    }

    internal void ForgetLighting(SdfResidencyGrant grant) {
        lock (m_gate) {
            grant.LightKey = null;
            DisconnectReaders(grant);
            grant.Producer = null;
            grant.Volume = null;
            grant.Publication = default;
            grant.LightDemand = null;
            grant.WaitingForLight = false;
            grant.Reading = default;
            grant.Readers.Clear();
        }
    }
}

public sealed partial class SdfMeshIrradiance {
    internal DeliveryLabel PublishedLabel { get { lock (m_gate) { return m_lightLabel.Build(); } } }

    internal MultisetDigest CasterKey(SdfFrame frame, SdfWorldTables tables, out ulong materials) {
        var scene = m_casters.Read(frame, tables).Key;
        materials = m_casters.Palette(scene, frame, tables.MeshStore);
        return scene;
    }
}

public sealed partial class SdfWorldTables {
    internal sealed partial class TraceCasters {
        private SdfAppearance? m_appearance;
        private MultisetDigest? m_paletteScene;
        private readonly HashSet<int> m_used = [];
        private readonly List<int> m_palette = [];
        private ulong m_paletteKey;

        // A newly arrived follower may never build a trace scene. Inspect the palettes of
        // the same pieces a build would trace, before choosing its producer.
        internal ulong Palette(MultisetDigest scene, SdfFrame frame, SdfMeshRegionStore? region) {
            var appearance = frame.Program.Appearance;
            if (scene != m_paletteScene) {
                m_used.Clear();
                m_palette.Clear();
                foreach (var row in m_staticRows) {
                    var draw = frame.DrawRows[row];
                    if (draw.Trace is { } floor && (region is null || FloorStands(floor, region, null))) {
                        if (draw.Piece != 0) { continue; }
                        for (var i = 0; i < floor.PieceCount; i++) { Add(floor.Piece(i), draw.Material); }
                    } else { Add(draw.Mesh, draw.Material); }
                }
                m_palette.Sort();
                m_paletteScene = scene;
            } else if (ReferenceEquals(appearance, m_appearance)) { return m_paletteKey; }
            m_paletteKey = SdfMeshIrradiance.HashMaterials(appearance, CollectionsMarshal.AsSpan(m_palette));
            m_appearance = appearance;
            return m_paletteKey;

            void Add(SdfMesh mesh, int first) {
                var level = SdfMeshIrradianceScene.GeometryKey.Of(mesh, SdfMeshIrradiance.TraceError).Level;
                foreach (var offset in mesh.MaterialOffsets(level)) {
                    var id = unchecked(first + (int)offset);
                    if (m_used.Add(id)) { m_palette.Add(id); }
                }
            }
        }
    }

    private SdfLightingPublication m_lightOverlay;
    private bool m_followsLighting;
    internal bool FollowsLighting => m_followsLighting;

    internal SdfLightingKey LightingKey(SdfFrame frame, SdfMeshIrradiance volume) {
        var scene = volume.CasterKey(frame, this, out var materials);
        var inputs = ProbeHash.Create();
        inputs.Add(materials);
        inputs.AddBits(frame.Exposure.BrightestGain);
        inputs.AddBits(frame.FarDistance);
        inputs.Add((uint)frame.IndirectSources);
        inputs.Add(unchecked((uint)(frame.IndirectBounces ?? -1)));
        inputs.Add((uint)frame.IndirectLevels);
        inputs.Add(frame.ConvergesLighting ? 1u : 0u);
        Span<ulong> audiences = stackalloc ulong[4];
        audiences.Clear();
        foreach (var observer in Grant.Demand.Observers) {
            audiences[observer.Audience >> 6] |= 1UL << (observer.Audience & 63);
        }
        inputs.Add(MemoryMarshal.AsBytes(audiences));
        // Held media consume the same device camera samples as the eyes. Only
        // share a producer whose sample dispatch covers the same centres.
        var media = HeldVolumesOf(frame);
        inputs.Add((uint)media.Length);
        foreach (var index in media) {
            var medium = frame.Volumes[index].PosedBy(frame.DynamicTransforms);
            inputs.Add(medium.HasValue ? 1u : 0u);
            if (medium is { } posed) { inputs.AddBits(posed.Center); }
        }
        inputs.Add(MemoryMarshal.AsBytes(m_lightRecords.AsSpan(0, m_shadedLights.Count)));
        inputs.Add(MemoryMarshal.AsBytes(m_skyRecord.AsSpan()));
        inputs.Add(MemoryMarshal.AsBytes(m_skyLayerRecords.AsSpan(0, (int)m_skyRecord[0].LayerCount)));
        inputs.Add(MemoryMarshal.AsBytes(OpeningLights));
        var sky = SkyReading(out var waiting);
        if (sky is not null) { inputs.Add(MemoryMarshal.AsBytes(sky.Radiance)); }
        inputs.Add(waiting ? 1u : 0u);
        return new(scene, inputs.Value, sky?.Label ?? SkyEnvironmentLabel, OpeningLightsLabel,
            frame.IndirectTier, frame.IndirectWindow, frame.IndirectGains, frame.IndirectLightingGrid);
    }

    internal void SetLightOverlay(bool following, in SdfLightingPublication overlay) {
        if (following != m_followsLighting || overlay.Feedback != m_lightOverlay.Feedback || overlay.Lights != m_lightOverlay.Lights) {
            m_bindingRevision++;
        }
        if (following != m_followsLighting || overlay.Revision != m_lightOverlay.Revision) { m_meshIrradianceRevision++; }
        m_lightOverlay = overlay;
        m_followsLighting = following;
    }

    internal SdfLightingPublication ReadLighting(SdfMeshIrradianceParameters parameters, SdfMeshIrradiance volume) =>
        new(parameters, volume.PublishedLabel, m_meshIrradiance, m_keyedLights ?? m_meshIrradianceLights, m_meshIrradianceRevision);

    internal bool RetireLighting(SdfMeshProbeGpuWork client) {
        if (!GpuWork.Detach(client)) { return false; }
        SettleMeshIrradiance();
        var trailing = client.DetachLights();
        var feedback = m_meshIrradiance;
        var masks = m_meshIrradianceLights;
        m_meshIrradiance = m_meshIrradianceLights = m_keyedLights = null;
        var revision = ++m_bindingRevision;
        OweUploadThrough(revision);
        if (trailing is not null) { RetireBoundLights(trailing, revision); }
        m_retired.Hold(item: client, pendingUse: () => m_uploadedBindingRevision < revision ||
            feedback is not null && Grant.Selector.KeepsLight(feedback) ||
            masks is not null && Grant.Selector.KeepsLight(masks));
        m_lighting.StandDown();
        return true;
    }
}

public sealed partial class SdfWorldResidency {
    private bool m_drainingLight;
    private SdfResidencyGrant? LightingSource => m_tables?.Grant is { Producer: { } producer } grant && producer != grant ? producer : null;
    private SdfMeshIrradiance MeasuredLighting => LightingSource?.Volume ?? MeshIrradiance;

    private void StageLighting(SdfWorldTables tables, SdfFrame frame, bool bakePending) {
        var grant = tables.Grant;
        var selector = grant.Selector;
        var demand = !grant.Demand.Observers.IsEmpty;
        grant.LightingName = Name;
        var overlay = default(SdfLightingPublication);
        var follows = demand && selector.FollowLighting(grant, tables.LightingKey(frame, MeshIrradiance), MeshIrradiance,
            PackageFrame, tables.SettledLatch, out overlay);
        if ((follows || m_drainingLight) && m_probeWork is { } client) {
            m_drainingLight = !tables.RetireLighting(client);
            if (!m_drainingLight) {
                MeshIrradiance.GpuTrace = null;
                m_probeTables = null;
                m_probeWork = null;
            }
        }
        if (follows) {
            tables.SetLightOverlay(true, overlay);
            MeshIrradianceParameters = overlay.Feedback is null ? default : overlay.Parameters;
            return;
        }
        if (!demand) { selector.ForgetLighting(grant); }
        tables.SetLightOverlay(false, default);
        if (m_drainingLight) { return; }
        if (demand) { EnsureProbeWork(tables); }
        MeshIrradianceParameters = MeshIrradiance.Stage(frame, tables, IndirectTier, bakePending);
        if (demand) { selector.PublishLighting(grant, tables.ReadLighting(MeshIrradianceParameters, MeshIrradiance)); }
    }

    private void RefreshLightOverlay() {
        if (m_tables is not { FollowsLighting: true } tables) { return; }
        var overlay = tables.Grant.Selector.RefreshLighting(tables.Grant, tables.SettledLatch);
        tables.SetLightOverlay(true, overlay);
        MeshIrradianceParameters = overlay.Feedback is null ? default : overlay.Parameters;
    }
}
