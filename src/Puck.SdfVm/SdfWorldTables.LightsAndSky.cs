using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.SignedDistance;

namespace Puck.SdfVm;

// The lights and sky's record tables (the lights, the spatial light grid, the analytic occluders, the sky block and its
// layer table) owe only changed words. Active handoff controls reserve their own staged
// region and upload whole records. The World set binds each generated record table, and a kernel references only
// the tables its pass reads.
public sealed partial class SdfWorldTables {
    private const int LightRegionIndex = 7;
    private const int SkyRegionIndex = 8;
    private const int SkyLayerRegionIndex = 9;
    private const int ShadowHandoffRegionIndex = 10;
    private const int OccluderRegionIndex = 13;
    private const int LightGridRegionIndex = 14;
    private const int InitialLightCapacity = 16;

    private SdfLight[] m_lightRecords = new SdfLight[InitialLightCapacity];
    private readonly SdfLightGrid m_lightGrid = new();
    private readonly SdfOccluder[] m_occluderRecords = new SdfOccluder[SdfOccluders.MaxOccluders];
    private readonly GpuRegion m_occluderRegion;
    private readonly SdfSkyBlock[] m_skyRecord = new SdfSkyBlock[1];
    private readonly SdfSkyLayer[] m_skyLayerRecords = new SdfSkyLayer[SdfSky.MaxLayers];
    private readonly int[] m_skyAuthoredIndices = new int[SdfSky.MaxLayers];

    private readonly GpuRegion m_lightRegion;
    private readonly GpuRegion m_lightGridRegion;
    private readonly GpuRegion m_skyRegion;
    private readonly GpuRegion m_skyLayerRegion;
    // The detail rows the sky's layers count in, shared across the composition's residencies.
    private readonly SdfSkyDetails m_skyDetails;

    private readonly SdfShadowHandoff[] m_shadowHandoffs = new SdfShadowHandoff[SdfShadowSlots.MaxFadeSlots];

    private readonly IGpuBuffer m_shadowHandoffBuffer;
    private readonly GpuRegion m_shadowHandoffRegion;

    private int m_shadowHandoffCount;

    /// <summary>Gets the detail rows the sky, composite and environment passes count the sky's runs and layers in, in row
    /// order.</summary>
    public SdfSkyDetails SkyDetails => m_skyDetails;
    /// <summary>Gets each packed sky layer's authored index, followed by −1 for unused rows. Muted and
    /// tier-excluded layers consume no packed row; counter detail identities are composition-wide, not packed ordinals.</summary>
    public ReadOnlySpan<int> SkyAuthoredIndices => m_skyAuthoredIndices;

    // Packs the lights the residency shades (Lights: the frame's and its screens' faces, PackFaceLights), their spatial
    // light grid and the frame's sky, and retains its active controls until the counted upload.
    private void PackLightsAndSky(SdfFrame frame) {
        m_shadowHandoffCount = frame.Lights.ShadowSlots.FadeCount;
        frame.Lights.ShadowSlots.Handoffs.CopyTo(destination: m_shadowHandoffs);

        var lightSlots = Math.Max(val1: 1, val2: m_shadedLights.Count);

        _ = ArrayCapacity.EnsureScratch(array: ref m_lightRecords, required: lightSlots);
        if (m_shadedLights.Count == 0) {
            m_lightRecords[0] = default;
        } else {
            m_shadedLights.Pack(records: m_lightRecords.AsSpan(start: 0, length: m_shadedLights.Count));
        }

        var lightSpan = m_lightRecords.AsSpan(start: 0, length: lightSlots);
        var lightBytes = MemoryMarshal.AsBytes(span: lightSpan);

        if (lightBytes.Length > m_lightRegion.ShadowBytes) {
            var grownBytes = checked((long)Marshal.SizeOf<SdfLight>() * GpuCapacity.Grown(
                current: (m_lightRegion.ShadowBytes / Marshal.SizeOf<SdfLight>()),
                required: lightSlots,
                ceiling: (int.MaxValue / Marshal.SizeOf<SdfLight>()),
                divisor: 1
            ));

            Retire(replaced: m_lightRegion.Grow(byteCount: grownBytes), carryingRegion: m_lightRegion);
            m_bindingRevision++;
        }
        _ = m_lightRegion.Write(bytes: lightBytes, offset: 0);

        var gridWords = m_lightGrid.Build(lights: m_shadedLights);
        var gridBytes = MemoryMarshal.AsBytes(span: gridWords);

        if (gridBytes.Length > m_lightGridRegion.ShadowBytes) {
            var grownGridBytes = checked((long)sizeof(uint) * GpuCapacity.Grown(
                current: (m_lightGridRegion.ShadowBytes / sizeof(uint)),
                required: gridWords.Length,
                ceiling: (int.MaxValue / sizeof(uint)),
                divisor: 1
            ));

            Retire(replaced: m_lightGridRegion.Grow(byteCount: grownGridBytes), carryingRegion: m_lightGridRegion);
            m_bindingRevision++;
        }
        _ = m_lightGridRegion.Write(bytes: gridBytes, offset: 0);

        frame.Sky.Pack(
            authoredIndices: m_skyAuthoredIndices,
            block: out m_skyRecord[0],
            details: m_skyDetails,
            farDistance: frame.FarDistance,
            layers: m_skyLayerRecords,
            lights: frame.Lights
        );
        NoteSkyMoves();
        frame.Occluders.Pack(records: m_occluderRecords);
        _ = m_occluderRegion.Write(bytes: MemoryMarshal.AsBytes(span: m_occluderRecords.AsSpan()), offset: 0);
        _ = m_skyRegion.Write(bytes: MemoryMarshal.AsBytes(span: m_skyRecord.AsSpan()), offset: 0);
        _ = m_skyLayerRegion.Write(bytes: MemoryMarshal.AsBytes(span: m_skyLayerRecords.AsSpan()), offset: 0);
        // The irradiance volume lights by the physical environment when its sky source is on.
        PrepareSkyEnvironment(physical: ((frame.IndirectSources & SdfIndirectSources.Sky) != 0));
    }
    // The sky's block and layers as the frame before packed them, which name what moved in them (SdfCadenceMoves).
    private SdfSkyBlock m_ledgerSkyBlock;
    private readonly SdfSkyLayer[] m_ledgerSkyLayers = new SdfSkyLayer[SdfSky.MaxLayers];
    private bool m_ledgerSky;

    // Pack uses -1 when a formerly occupied row becomes empty.
    private static readonly string[] SkyLayerInputs = Enumerable.Range(-1, SdfSky.MaxLayers + 1)
        .Select(static index => $"sky.layer[{index}]").ToArray();

    // Names the sky's block, and each authored layer whose packed record, differs from the frame before's.
    private void NoteSkyMoves() {
        if (m_ledgerSky) {
            if (!MemoryMarshal.AsBytes(span: new ReadOnlySpan<SdfSkyBlock>(in m_skyRecord[0])).SequenceEqual(other: MemoryMarshal.AsBytes(span: new ReadOnlySpan<SdfSkyBlock>(in m_ledgerSkyBlock)))) {
                m_cadenceMoves.Note(input: "sky.block");
            }
            for (var layer = 0; (layer < SdfSky.MaxLayers); layer++) {
                if (!MemoryMarshal.AsBytes(span: new ReadOnlySpan<SdfSkyLayer>(in m_skyLayerRecords[layer])).SequenceEqual(other: MemoryMarshal.AsBytes(span: new ReadOnlySpan<SdfSkyLayer>(in m_ledgerSkyLayers[layer])))) {
                    m_cadenceMoves.Note(input: SkyLayerInputs[m_skyAuthoredIndices[layer] + 1]);
                }
            }
        }
        m_ledgerSkyBlock = m_skyRecord[0];
        m_skyLayerRecords.CopyTo(array: m_ledgerSkyLayers, index: 0);
        m_ledgerSky = true;
    }
    // Writes the generated record buffers and the shared sky environment map into a ring slot's World set.
    private void WriteLightAndSkySet(nint set, int slot) {
        WriteWorldBuffer(buffer: m_lightRegion.Buffer(slot: slot), member: SdfKernelInterfaces.Lights, set: set);
        WriteWorldBuffer(buffer: m_lightGridRegion.Buffer(slot: slot), member: SdfKernelInterfaces.LightGrid, set: set);
        WriteWorldBuffer(buffer: m_occluderRegion.Buffer(slot: slot), member: SdfKernelInterfaces.Occluders, set: set);
        WriteWorldBuffer(buffer: m_skyRegion.Buffer(slot: slot), member: SdfKernelInterfaces.Sky, set: set);
        WriteWorldBuffer(buffer: m_skyLayerRegion.Buffer(slot: slot), member: SdfKernelInterfaces.SkyLayers, set: set);
        WriteWorldBuffer(buffer: LightingBuffer(bound: m_skyEnvironmentBound, published: m_skyEnvironment.Coefficients), member: SdfKernelInterfaces.SkyCoefficients, set: set);
        WriteWorldBuffer(buffer: LightingBuffer(bound: m_skyEnvironmentBound, published: m_skyEnvironment.Map), member: SdfKernelInterfaces.SkyEnvironment, set: set);
        WriteWorldBuffer(buffer: m_shadowHandoffBuffer, member: SdfKernelInterfaces.ShadowHandoffs, set: set);
    }
    // An external destination starts owing nothing. Retargeting before each active upload makes every live record's
    // four words owed, including unchanged indices, without copying inactive records or allocating at a crossing.
    private void StageShadowHandoffs() {
        if (m_shadowHandoffCount == 0) {
            return;
        }
        m_shadowHandoffRegion.Target(destinationWord: 0);
        _ = m_shadowHandoffRegion.Write(offset: 0, bytes: MemoryMarshal.AsBytes(span: m_shadowHandoffs.AsSpan(length: m_shadowHandoffCount, start: 0)));
    }
    // The bytes of a whole table of records.
    private static int RecordBytes<T>(T[] records) where T : unmanaged =>
        MemoryMarshal.AsBytes(span: records.AsSpan()).Length;
}
