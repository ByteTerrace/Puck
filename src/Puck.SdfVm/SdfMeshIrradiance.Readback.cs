using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Maths;

namespace Puck.SdfVm;

public sealed partial class SdfMeshIrradiance {
    // One receiver's three cages, replaced as a unit. A read never grows with the volume or with the camera's route.
    private readonly Dictionary<(int Level, (int X, int Y, int Z) Cell), ProbeData> m_queryProbes = [];
    private Task? m_queryTask;
    // The key a reading is asked under, and the installed reading's: its point and normal, the geometry and windows it
    // was located under, and a generation of the publication (m_generation): the one the volume had accepted as the
    // reading was asked, and for the installed reading the one the device showed as it read. A generation never repeats
    // within a publication, so a reading is current exactly while its generation is the volume's.
    private (Vector3 Point, Vector3 Normal, int Geometry, int Window, long Generation) m_queryKey;
    private (Vector3 Point, Vector3 Normal, int Geometry, int Window, long Generation) m_queryReadingKey;
    // The publication the installed reading was read from (m_publication): a reading of another is never ready.
    private int m_queryReadingPublication;
    private (Vector3 Point, Vector3 Normal) m_queryWanted;
    private bool m_queryReady;
    private SdfMeshProbeGpuWork? m_queryReadingClient;
    private ProbeBlock? m_queryHits;
    private LightBlock? m_queryLights;
    private bool m_queryReferencesReady;
    private readonly Dictionary<(int Level, (int X, int Y, int Z) Cell), string> m_queryReferences = [];

    // Call outside the gate. A missing reading schedules bounded copies and the caller reports pending, without ever
    // waiting on a GPU job from the frame thread. Only this door starts a reading; at most one is in flight. The reading
    // answers the probe verbs' receiver queries, and is a device readback once its cages are located.
    [OffPool(reason: OffPoolReason.Tool)]
    private bool CpuQueryReady(Vector3 point, Vector3 normal, bool references = false) {
        lock (m_gate) {
            if (GpuTrace is not { } gpu) { return true; }
            m_queryWanted = (point, normal);
            if (references && GeometrySettling) { return true; }
            references &= !m_owed && !Dirty;
            var key = (point, normal, m_geometry, m_windowVersion, m_generation);
            // An incomplete reading (generation -1, ReadCpuQuery) answers nothing: a cell it lost would select a coarser
            // level than the volume shows.
            var ready = m_queryReady && ReferenceEquals(m_queryReadingClient, gpu) && (m_queryReadingPublication == m_publication) && m_queryReadingKey.Point == point && m_queryReadingKey.Normal == normal &&
                m_queryReadingKey.Geometry == m_geometry && m_queryReadingKey.Window == m_windowVersion && (m_queryReadingKey.Generation >= 0L);
            if (ready && m_queryReadingKey.Generation == m_generation && (!references || m_queryReferencesReady)) { return true; }
            if (m_disposed || !WindowsStand || m_scene is null || m_lighting is null || !DeviceShows || m_queryTask is { IsCompleted: false }) { return ready; }
            var layout = m_layout;
            var lows = Lows();
            var scene = m_scene.Acquire();
            var lighting = m_lighting;
            m_queryKey = key;
            var publication = m_publication;
            m_queryTask = Task.Run(() => ReadCpuQuery(gpu, scene, layout, lows, lighting, point, normal, key, publication, references));
            return ready;
        }
    }

    private async Task ReadCpuQuery(SdfMeshProbeGpuWork gpu, SdfMeshIrradianceScene scene, Layout layout,
        (int X, int Y, int Z)[] lows, Lighting lighting, Vector3 point, Vector3 normal,
        (Vector3 Point, Vector3 Normal, int Geometry, int Window, long Generation) key, int publication, bool references) {
        ProbeBlock? hits = null;
        LightBlock? lights = null;
        try {
            var count = SdfMeshProbeGpuWork.ReadRecordLimit;
            var slots = new int[count];
            var cacheSlots = new uint[count];
            var cells = new (int Level, (int X, int Y, int Z) Cell)[count];
            var metadata = new ProbeData[count];
            Array.Fill(slots, -1);
            Array.Fill(cacheSlots, uint.MaxValue);
            LocateCages(layout, lows, point, normal, cells, slots);
            using (var hold = m_blocks.Enter()) {
                lock (m_gate) {
                    if (m_disposed || m_queryKey != key) { return; }
                    for (var i = 0; i < count; i++) {
                        var (level, cell) = cells[i];
                        if (slots[i] < 0 || !m_levels[level].Cache.TryGetValue(cell, out metadata[i], in hold)) { continue; }
                        cacheSlots[i] = metadata[i].GpuSlot;
                    }
                }
            }
            var (result, generation) = await gpu.ReadRecords(scene, slots, cacheSlots, layout.TotalCount * SdfMeshIrradianceProbe.ProbeWords, publication).ConfigureAwait(false);
            var reading = (key with { Generation = generation });
            hits = new ProbeBlock(count, m_allocator, payloadHits: false);
            lights = new LightBlock(count, lighting.Inputs, m_allocator);
            hits.Charge(this);
            lights.Charge(this);
            var probes = new Dictionary<(int Level, (int X, int Y, int Z) Cell), ProbeData>(count);
            // One hold of the gate judges every cell and installs the reading, so nothing accepted between the two can make a
            // judged cell stale; and a reading of a publication since forgotten or replaced lands nothing. A cell whose words
            // lost a race to a later acceptance (a retrace published between the hit slots' capture and the copy) leaves the
            // reading incomplete: it lands under no generation (-1), which answers no query (CpuQueryReady) and asks for a
            // fresh read, so it never stands as current once the volume rests.
            var incomplete = false;

            using (var hold = m_blocks.Enter()) {
                lock (m_gate) {
                    if (m_disposed || !ReferenceEquals(GpuTrace, gpu) || (m_publication != publication) || m_geometry != key.Geometry || m_windowVersion != key.Window) { return; }
                    for (var i = 0; i < count; i++) {
                        if (slots[i] < 0) { continue; }
                        var output = result.Span.Slice(i * SdfMeshProbeGpuWork.ReadRecordWords, SdfMeshProbeRelight.OutputWords);
                        var record = result.Span.Slice(i * SdfMeshProbeGpuWork.ReadRecordWords + SdfMeshProbeRelight.OutputWords, SdfMeshIrradianceProbe.ProbeWords);
                        if (!Holds(record, cells[i].Cell)) { continue; }
                        var xy = VectorFunctions.UnpackHalf2x16(record[SdfMeshIrradianceProbe.OffsetWord]);
                        var zi = VectorFunctions.UnpackHalf2x16(record[SdfMeshIrradianceProbe.OffsetWord + 1]);
                        var epoch = (int)(record[0] & SdfMeshIrradianceProbe.EpochMask);
                        // The copy read one generation of the device (`generation`): both the slot's record and the hit
                        // slot's output are as its publish steps left them, and a step writes a row's record and output
                        // together. A cell is described only when the entry the volume holds for it now is the one those
                        // words belong to: accepted at or before the generation read (a later acceptance of the cell is
                        // not in them), and relit by the batch whose revision the output carries, into the hit slot it
                        // was read from (the slot may since have passed to another cell). A cell with no hit slot has no
                        // output to pair, and is left out.
                        if (!m_levels[cells[i].Level].Cache.TryGetValue(cells[i].Cell, out var current, in hold)) { continue; }
                        // A cell the cache held no entry for as the read was asked has none of its output in the copy; one it
                        // holds now was accepted since, so the copy lacks it.
                        if (cacheSlots[i] == uint.MaxValue) {
                            incomplete = true;
                            continue;
                        }
                        // An invalid probe takes no relight (sdf-probe-combine leaves its output unstamped), so its record
                        // alone describes it.
                        if ((current.Generation > generation) || (current.GpuSlot != cacheSlots[i]) || (!current.Invalid && (current.RelightRevision != output[SdfMeshProbeRelight.KeptRevisionWord]))) {
                            incomplete = true;
                            continue;
                        }
                        DecodeRecord(result.Span.Slice(i * SdfMeshProbeGpuWork.ReadRecordWords, SdfMeshProbeGpuWork.ReadRecordWords), hits, lights, i);
                        MemoryMarshal.Cast<uint, Vector3>(output.Slice(18, 18)).CopyTo(lights.Local(i));
                        probes.Add(cells[i], current with { HitsBlock = hits.Index, HitIndex = i, ShadingBlock = lights.Index, LightIndex = i,
                            Offset = new Vector3(xy, zi.X), Inside = zi.Y, Epoch = epoch, Invalid = (record[0] & SdfMeshIrradianceProbe.InvalidFlag) != 0 });
                    }
                    if (incomplete) { reading = (reading with { Generation = -1L }); }
                    ReleaseCpuQuery();
                    foreach (var (cell, probe) in probes) { m_queryProbes.Add(cell, probe); }
                    m_queryHits = hits; hits = null;
                    m_queryLights = lights; lights = null;
                    m_queryReadingKey = reading;
                    m_queryReadingPublication = publication;
                    m_queryReadingClient = gpu;
                    m_queryReady = true;
                }
            }
            if (references) {
                var descriptions = await ReadReferences(gpu, scene, layout, lows, lighting, probes, reading, publication).ConfigureAwait(false);
                lock (m_gate) {
                    if (m_disposed || m_queryReadingKey != reading || (m_queryReadingPublication != m_publication) || m_generation != reading.Generation) { return; }
                    foreach (var (cell, description) in descriptions) { m_queryReferences.Add(cell, description); }
                    m_queryReferencesReady = true;
                }
            }
        } catch (OperationCanceledException) {
            // The window or device moved before admission. The next read asks again.
        } catch (Exception exception) {
            lock (m_gate) { ContainFault("query-readback", exception); }
        } finally {
            lock (m_gate) { hits?.Release(m_blocks); lights?.Release(m_blocks); }
            scene.Dispose();
        }
    }

    // Decodes a read record (SdfMeshProbeGpuWork.ReadRecordWords): its published record after the cached output, and the
    // slot's published traced-light list after that.
    private static void DecodeRecord(ReadOnlySpan<uint> read, ProbeBlock hits, LightBlock lights, int index) {
        var record = read.Slice(start: SdfMeshProbeRelight.OutputWords, length: SdfMeshIrradianceProbe.ProbeWords);

        for (var pair = 0; pair < 3; pair++) {
            var sky = VectorFunctions.UnpackHalf2x16(record[SdfMeshIrradianceProbe.SkyWord + pair]);
            hits.Sky(index)[pair * 2] = sky.X;
            hits.Sky(index)[pair * 2 + 1] = sky.Y;
        }
        var radiance = MemoryMarshal.Cast<Vector3, float>(lights.Radiance(index));
        var skyLight = MemoryMarshal.Cast<Vector3, float>(lights.SkyLight(index));
        for (var pair = 0; pair < 9; pair++) {
            var light = VectorFunctions.UnpackHalf2x16(record[SdfMeshIrradianceProbe.RadianceWord + pair]);
            var sky = VectorFunctions.UnpackHalf2x16(record[SdfMeshIrradianceProbe.SkyLightWord + pair]);
            radiance[pair * 2] = light.X; radiance[pair * 2 + 1] = light.Y;
            skyLight[pair * 2] = sky.X; skyLight[pair * 2 + 1] = sky.Y;
        }
        read.Slice(SdfMeshProbeGpuWork.ReadListWord, SdfMeshIrradianceProbe.LightWords).CopyTo(lights.Lights(index));
        record.Slice(SdfMeshIrradianceProbe.DepthWord, SdfMeshIrradianceProbe.DepthWords).CopyTo(hits.Depth(index));
    }

    private static void LocateCages(Layout layout, (int X, int Y, int Z)[] lows, Vector3 point, Vector3 normal,
        Span<(int Level, (int X, int Y, int Z) Cell)> cells, Span<int> slots) {
        slots.Fill(-1);
        for (var level = layout.Finest; level < SdfMeshIrradianceProbe.Levels; level++) {
            var (_, sample) = Lattice(layout, level, lows[level], normal, point);
            var floor = new Vector3(MathF.Floor(sample.X), MathF.Floor(sample.Y), MathF.Floor(sample.Z));
            var dims = layout.DimsOf(level);
            var low = lows[level];
            for (var corner = 0; corner < 8; corner++) {
                var i = level * 8 + corner;
                var cell = ((int)floor.X + (corner & 1), (int)floor.Y + ((corner >> 1) & 1), (int)floor.Z + ((corner >> 2) & 1));
                cells[i] = (level, cell);
                if (cell.Item1 >= low.X + dims.X || cell.Item2 >= low.Y + dims.Y || cell.Item3 >= low.Z + dims.Z) { continue; }
                slots[i] = layout.OffsetOf(level) + SlotOf(cell.Item1, cell.Item2, cell.Item3, dims);
            }
        }
    }

    // Under the volume gate. Readers outside it retain the blocks through the existing reader epochs.
    private void ReleaseCpuQuery() {
        m_queryProbes.Clear();
        m_queryReferences.Clear();
        m_queryReferencesReady = false;
        m_queryHits?.Release(m_blocks); m_queryHits = null;
        m_queryLights?.Release(m_blocks); m_queryLights = null;
        m_queryReady = false;
        m_queryReadingClient = null;
    }
}
