// The mesh pass's occlusion: a two-phase test of each draw's world box against a conservative depth pyramid of the
// view's own first phase, so a draw hidden behind what the view drew is skipped and nothing that shows is (SdfMeshOcclusion
// records it). The pushed index names the step from bit SDF_MESH_LEVEL_SHIFT up and, for the pyramid, the level below it:
//
// - early: one invocation a candidate. A candidate the visible set holds, or one with no host box, is drawn by the first
//   phase's counted indirect draw.
// - depth: one 8x8 group reduces a 16x16 block to four levels in its own lanes. A block's farthest is infinity
//   where any pixel is uncovered. A pass testing portal sight also builds the nearest chain. On a marked frame,
//   level zero surveys the final target after both raster phases.
// - late: one invocation a candidate. Its box is projected as the mesh vertex stage projects a vertex, and the smallest
//   2x2 texels of a level that cover every pixel center the box can reach, a pixel past it each way, are read: the box is
//   hidden when its nearest corner lies beyond the farthest of them. For a view, refine an open cell against the
//   box's footprint and the faces that point toward the eye. A box reaching the near plane is never hidden. The
//   visible set takes the verdict, and a visible candidate the first phase did not draw is drawn by the second phase.
// - count, then compact: one invocation a candidate, after the early step (its phases) or the late step (the second
//   phase), flag one below the shift naming the late one. Each group counts the commands a phase emitted in its slots;
//   then each group copies those commands, in slot order, to the phase's compact list after the commands of the groups
//   before it, and the last group writes the phase's draw count. The counted indirect draw executes the compact list,
//   so a phase costs the commands it draws, not one for each candidate (a counted draw that pushes each command's
//   identity, as Direct3D 12's does, pays for every command it reads, empty or not).
//
// Draws are counted on the GPU, into the pass's drawn counts past the work counter rows (GpuKernelCounters.DrawnWords).
// On a marked frame (header bit 8) each row carries its record and entry generations and the phases that actually
// placed commands for it. A cascade also marks its level. A view asked for a diagnostic survey adds its submitted
// triangles and the opaque target's winning pixels (SdfMeshOcclusion, SdfWorldTables.ObserveSelectionMarks).
// The controls' header holds the draw count and pyramid levels, and the compaction row the slots a phase holds and where
// the compact lists and group counts start. Each candidate stages its identity, index count (zero if absent)
// and first index. Only the compact lists carry complete GpuDrawIndirectCommands.
// KEEP IN SYNC with SdfMeshOcclusion. Bounds, levels and mesh identity come from the retained mesh region.
#include "../isa/sdf-mesh.interface.hlsli"
#include "../frame/sdf-viewport.hlsli"
#include "../frame/sdf-mesh.hlsli"
#include "../frame/sdf-mesh-selection.hlsli"
#include "../frame/sdf-stamp-fade.hlsli"
#include "../frame/sdf-shadow-optical.hlsli"

static const uint SdfOcclusionUncovered = 0x7F800000u;
// GpuDrawIndirectCommand.Words: the identity, then the indexed draw's five arguments.
static const uint SdfOcclusionCommandWords = 6u;
static const uint SdfOcclusionSlotWords = 3u; // SdfMeshOcclusion.SlotWords
static const uint SdfOcclusionDrawnWords = 4u;
static const uint SdfOcclusionUnboxed = 1u;

uint2 sdfOcclusionExtent(uint2 dims, uint level) {
    return max(((dims + ((1u << level) - 1u)) >> level), uint2(1u, 1u));
}
// The first word of a level's texel: the levels from one up, each row-major.
uint sdfOcclusionWord(uint2 dims, uint level, uint2 texel) {
    uint base = 0u;

    [loop]
    for (uint below = 1u; (below < level); below++) {
        uint2 extent = sdfOcclusionExtent(dims, below);

        base += (extent.x * extent.y);
    }

    return (base + ((texel.y * sdfOcclusionExtent(dims, level).x) + texel.x));
}
// A pixel's forward depth as the pyramid orders it: positive floats' bits order as the floats do.
uint sdfOcclusionPixel(uint2 pixel) {
    float4 texel = meshVisibility.Load(int3(int2(pixel), 0));
    if ((sdfMeshOcclusionCandidates[0].z & 2u) != 0u) {
        // Orthographic reversed depth: zero is uncovered, otherwise 1-z orders near to far.
        return texel.x > 0.0 ? asuint(1.0 - texel.x) : SdfOcclusionUncovered;
    }
    return ((texel.y >= 1.0) ? asuint(max(texel.w, 0.0)) : SdfOcclusionUncovered);
}
// The near chain follows the far one, sized once by SdfMeshOcclusion.Stage.
bool sdfOcclusionNearChain() { return (sdfMeshOcclusionCandidates[0].w & 128u) != 0u; }
uint sdfOcclusionNearBase() { return sdfMeshOcclusionCandidates[SDF_COMMAND_ROW].y; }

#if SDF_MESH_SELECTION_GROUP_SIZE != 64
#error Each depth group reduces an 8 by 8 tile.
#endif
groupshared uint2 sdfOcclusionRange[SDF_MESH_SELECTION_GROUP_SIZE];

uint2 sdfOcclusionJoin(uint2 a, uint2 b) {
    return uint2(max(a.x, b.x), min(a.y, b.y));
}

// A group's 64 lanes start with one 2x2 reduction each. At each larger scale only a block's top left lane writes
// its own address, and only it reads the other three lanes of that block. Missing children beyond a partial edge
// contribute the identity, while an uncovered pixel inside the image vetoes occlusion all the way up.
void sdfOcclusionDepth(uint2 dims, uint level, uint2 group, uint lane) {
    uint4 header = sdfMeshOcclusionCandidates[0];
    bool nearChain = sdfOcclusionNearChain();
    uint2 local = uint2(lane & 7u, lane >> 3u);
    uint2 texel = (group << 3u) + local;
    uint2 extent = sdfOcclusionExtent(dims, level);
    uint2 range = uint2(0u, SdfOcclusionUncovered);
    uint base = sdfOcclusionWord(dims, level, 0u);
    uint2 below = sdfOcclusionExtent(dims, level - 1u);
    uint childBase = level == 1u ? 0u : (base - below.x * below.y);

    if (all(texel < extent)) {
        [unroll] for (uint child = 0u; child < 4u; child++) {
            uint2 at = min((texel << 1u) + uint2(child & 1u, child >> 1u), below - 1u);
            uint2 depths;
            if (level == 1u) {
                depths = sdfOcclusionPixel(at).xx;
            } else {
                uint read = childBase + at.y * below.x + at.x;
                depths.x = sdfMeshOcclusionDepthRW[read];
                depths.y = SdfOcclusionUncovered;
                if (nearChain) { depths.y = sdfMeshOcclusionDepthRW[sdfOcclusionNearBase() + read]; }
            }
            range = sdfOcclusionJoin(range, depths);
        }
    }
    [unroll] for (uint step = 0u; step < 4u; step++) {
        if (step != 0u) {
            GroupMemoryBarrierWithGroupSync();
        }
        if (all((local & ((1u << step) - 1u)) == 0u)) {
            if (step != 0u) {
                uint span = (1u << (step - 1u));
                range = sdfOcclusionJoin(range, sdfOcclusionRange[lane + span]);
                range = sdfOcclusionJoin(range, sdfOcclusionRange[lane + 8u * span]);
                range = sdfOcclusionJoin(range, sdfOcclusionRange[lane + 9u * span]);
            }
            sdfOcclusionRange[lane] = range;
            if ((level + step <= header.y) && all(texel < extent)) {
                uint word = base + texel.y * extent.x + texel.x;
                sdfMeshOcclusionDepthRW[word] = range.x;
                if (nearChain) { sdfMeshOcclusionDepthRW[sdfOcclusionNearBase() + word] = range.y; }
            }
        }
        base += extent.x * extent.y;
        extent = (extent + 1u) >> 1u;
        texel >>= 1u;
    }
}

// Each selection mark is a generation pair and a phase mask with the cascade level above its low byte.
// Only a view asked for diagnostics sets the survey base. Three more words per draw then follow the marks.
uint sdfOcclusionMarkWord(uint draw) { return SDF_MESH_MARK_BASE + 3u * draw; }
uint sdfOcclusionSurveyWord(uint draw) { return sdfMeshOcclusionCandidates[SDF_COMMAND_ROW].z + 3u * draw; }

// The area of the unclipped triangle in grid pixels, by the homogeneous determinant. A vertex at or behind
// the near plane leaves the subpixel count conservative. The projection's lens translation cancels.
bool sdfOcclusionSubpixel(SdfMeshHit hit, ViewportData view, uint2 dims) {
    uint first = 3u * hit.triangleIndex;
    float3 a = sdfMeshWorldPosition(hit.record, first) - view.position.xyz;
    float3 b = sdfMeshWorldPosition(hit.record, first + 1u) - view.position.xyz;
    float3 c = sdfMeshWorldPosition(hit.record, first + 2u) - view.position.xyz;
    float3 z = float3(dot(a, view.forward.xyz), dot(b, view.forward.xyz), dot(c, view.forward.xyz));
    if (any(z <= worldSurfaceNearDistance(view))) { return false; }
    float area = abs(dot(a, cross(b - a, c - a))) * float(dims.x) * float(dims.y);
    return area < (8.0 * view.up.w * view.right.w * view.right.w * z.x * z.y * z.z);
}

void sdfOcclusionCoverage(uint id, uint2 dims) {
    if (id >= dims.x * dims.y) { return; }
    float4 texel = meshVisibility.Load(int3(id % dims.x, id / dims.x, 0));
    ViewportData view = worldView();
    if (texel.y < 1.0 || texel.x >= worldFarDistance(view)) { return; }
    uint draw = uint(texel.y) - 1u;
    SdfMeshHit hit;
    if (draw < sdfMeshOcclusionCandidates[0].x && sdfMeshResolveHit(draw, uint(texel.z), hit)) {
        uint word = sdfOcclusionSurveyWord(draw);
        InterlockedAdd(sdfMeshOcclusionCountsRW[word + 1u], 1u);
        if (sdfOcclusionSubpixel(hit, view, dims)) { InterlockedAdd(sdfMeshOcclusionCountsRW[word + 2u], 1u); }
    }
}

// Adds a phase's commands, and their vertices, to the pass's drawn counts: skips uniformly when counting is disabled,
// otherwise reduces across the compute thread group in groupshared memory and adds once per group.
void sdfOcclusionCount(uint draws, uint vertices) {
    if (passGroup.workCounterRow == PuckWorkDisabledRow) {
        return;
    }

    uint words;
    uint stride;

    workCounters.GetDimensions(words, stride);

    uint rows = (words / (PuckWorkRowWords + SdfOcclusionDrawnWords));
    uint word = ((rows * PuckWorkRowWords) + (passGroup.workCounterRow * SdfOcclusionDrawnWords));

    puckAddGroupWork(word, draws, (word + 2u), vertices);
}
// Writes a candidate's command into a phase's list at the candidate's own record, so each phase draws in the order the
// host staged its draws. Coplanar ties across phases can depend on the prior visible set. A candidate the phase does not draw gets
// an empty command. The identity is the draw with the level the selection kernel chose for it from bit SDF_MESH_LEVEL_SHIFT up, which
// the fragment stages read its level's first triangle by. The draw is indexed: its first index is where the mesh region holds the
// level's indices (the draw's index word, then the level's first triangle's three), with no vertex offset, so a vertex stage reads
// each index the mesh holds as its vertex id (sdfMeshWorldVertexOf).
void sdfOcclusionEmit(uint phase, uint candidate, uint identity, uint vertices, bool emit) {
    uint capacity = sdfMeshOcclusionCandidates[SDF_COMPACT_ROW].x;

    if (candidate < capacity) {
        uint word = (((phase * capacity) + candidate) * SdfOcclusionSlotWords);

        sdfMeshOcclusionDrawsRW[word + 1u] = (emit ? vertices : 0u);
        if (emit) {
            uint record = sdfMeshRecord(identity & SdfMeshDrawMask);

            sdfMeshOcclusionDrawsRW[word] = identity;
            sdfMeshOcclusionDrawsRW[word + 2u] = sdfMeshLookWord(record, SDF_MESH_ENTRY_INDEX_WORD) +
                sdfMeshLevelIndex(record, (identity >> SDF_MESH_LEVEL_SHIFT));
        }
    }
}

groupshared uint sdfCompactFlags[SDF_MESH_SELECTION_GROUP_SIZE];
groupshared uint sdfCompactBase;
// A lane's emits before its draw joins a run (sdfOcclusionCompactPhase), its run key (the vertices it draws, zero for a
// draw no run takes, and its first index), and for a run's first lane the run's instances and the word its identities
// stand from.
groupshared uint sdfCompactRaw[SDF_MESH_SELECTION_GROUP_SIZE];
groupshared uint sdfCompactKeyVertices[SDF_MESH_SELECTION_GROUP_SIZE];
groupshared uint sdfCompactKeyFirst[SDF_MESH_SELECTION_GROUP_SIZE];
groupshared uint sdfCompactRunCount[SDF_MESH_SELECTION_GROUP_SIZE];
groupshared uint sdfCompactRunBase[SDF_MESH_SELECTION_GROUP_SIZE];

// A draw's retained selection state (its first row) and its clusters' (its second): SdfKernelInterfaces'
// MeshOcclusionVisibleWritten. The clusters' row holds their visible mask in the low 16 bits of x and their kept mask in the
// high 16, two bits of each cluster's level in y, the clusters the latest step emitted in z, and in w whether this frame's
// selection draws the draw in clusters.
uint sdfOcclusionStateIndex(uint draw) { return (2u * draw); }
uint sdfOcclusionClusterIndex(uint draw) { return ((2u * draw) + 1u); }
uint sdfOcclusionClusterLevel(uint4 clusterState, uint cluster) { return ((clusterState.y >> (2u * cluster)) & 3u); }

// The same placed commands feed the benchmark details and a marked frame's selection readback.
void sdfOcclusionCountLevel(uint level, uint triangles, bool marking) {
    level = min(level, SDF_MESH_LEVEL_TRIANGLE_WORDS - 1u);
    if (marking) { InterlockedAdd(sdfMeshOcclusionCountsRW[SDF_MESH_LEVEL_TRIANGLE_BASE + level], triangles); }
    if ((sdfMeshOcclusionCandidates[0].w & 1u) == 0u) {
        puckCountDetail(level, 1u, triangles, 0u, 0u, 0u);
    }
}

// Counts (scatter false) or compacts (scatter true) one phase's commands for the group holding a candidate; every thread
// of the group calls it, since it synchronizes the group. A candidate holds its slot's command, or for a draw a view draws
// in clusters, one command for each cluster the step emitted (its state's z), in cluster order at the cluster's level; so
// a phase's list holds its commands in staged draw order, each draw's clusters in theirs.
//
// A run of plain draws of one mesh level, adjacent in staged order once draws emitting nothing are passed over, draws as
// one instanced command at its first draw's place (SdfMeshInstancedFlag), and an instanced command rasterizes its
// instances in order, so the phase still draws in staged order. The run's identities stand in the group's own staging
// words, a word an instance: every lane read its slot before the group's first barrier and they are written after its
// commands are, nothing but the phase's draws reads them, and every step emits each draw's slot again before its
// compaction reads it (sdfOcclusionEmit), so no reader meets a staging word an identity replaced.
void sdfOcclusionCompactPhase(uint candidate, uint local, uint phase, bool scatter) {
    uint4 row = sdfMeshOcclusionCandidates[SDF_COMPACT_ROW];
    uint commands = sdfMeshOcclusionCandidates[SDF_COMMAND_ROW].x;
    uint count = sdfMeshOcclusionCandidates[0].x;
    bool views = (sdfMeshOcclusionCandidates[0].z & 2u) == 0u;
    bool marking = (sdfMeshOcclusionCandidates[0].w & 8u) != 0u;
    bool survey = sdfMeshOcclusionCandidates[SDF_COMMAND_ROW].z != 0u;
    uint group = (candidate / SDF_MESH_SELECTION_GROUP_SIZE);
    uint groupCountWord = (row.z + (phase * row.w) + group);
    // The count dispatch has already proved whether this group places any command. An empty
    // final group still has to publish the phase's total. Every lane makes the same decision.
    if (scatter) {
        if (and((group != ((count - 1u) / SDF_MESH_SELECTION_GROUP_SIZE)), (sdfMeshOcclusionDrawsRW[groupCountWord] == 0u))) {
            return;
        }
    }
    uint slot = (((phase * row.x) + candidate) * SdfOcclusionSlotWords);
    uint groupSlots = (((phase * row.x) + (group * SDF_MESH_SELECTION_GROUP_SIZE)) * SdfOcclusionSlotWords);
    uint4 clusterState = (views && (candidate < count)) ? sdfMeshOcclusionVisibleRW[sdfOcclusionClusterIndex(candidate)] : uint4(0u, 0u, 0u, 0u);
    bool clustered = clusterState.w != 0u;
    uint slotIdentity = 0u;
    uint slotVertices = 0u;
    uint slotFirst = 0u;

    if (!clustered && (candidate < count)) {
        slotVertices = sdfMeshOcclusionDrawsRW[slot + 1u];
        if (slotVertices != 0u) {
            slotIdentity = sdfMeshOcclusionDrawsRW[slot];
            slotFirst = sdfMeshOcclusionDrawsRW[slot + 2u];
        }
    }

    bool emitted = (slotVertices != 0u);
    bool runs = (emitted && ((slotIdentity & SdfMeshInstancedFlag) == 0u) &&
        ((groupSlots + SDF_MESH_SELECTION_GROUP_SIZE) < SdfMeshInstancedFlag));
    uint raw = (clustered ? countbits(clusterState.z & 0xFFFFu) : (emitted ? 1u : 0u));

    sdfCompactRaw[local] = raw;
    sdfCompactKeyVertices[local] = (runs ? slotVertices : 0u);
    sdfCompactKeyFirst[local] = slotFirst;
    sdfCompactRunCount[local] = 0u;
    sdfCompactRunBase[local] = 0xFFFFFFFFu;
    if (local == 0u) { sdfCompactBase = 0u; }
    GroupMemoryBarrierWithGroupSync();

    // The lane's run starts at the earliest lane back from it whose draws all share its key, a lane emitting nothing
    // between them breaking nothing; the lane is that run's `runIndex`th instance.
    uint runFirst = local;
    uint runIndex = 0u;

    if (runs) {
        [loop]
        for (uint back = local; (back > 0u); back--) {
            uint earlier = (back - 1u);

            if (sdfCompactRaw[earlier] == 0u) { continue; }
            if ((sdfCompactKeyVertices[earlier] != slotVertices) || (sdfCompactKeyFirst[earlier] != slotFirst)) { break; }
            runFirst = earlier;
            // Counting needs only to distinguish a leader from a follower.
            if (!scatter) { break; }
            runIndex++;
        }
        if (scatter) { InterlockedAdd(sdfCompactRunCount[runFirst], 1u); }
    }

    bool leads = (emitted && (!runs || (runFirst == local)));
    uint emits = (clustered ? raw : (leads ? 1u : 0u));

    if (!scatter) {
        uint subtotal = WaveActiveSum(emits);

        if (WaveIsFirstLane()) { InterlockedAdd(sdfCompactBase, subtotal); }
        GroupMemoryBarrierWithGroupSync();
        if (local == 0u) { sdfMeshOcclusionDrawsRW[groupCountWord] = sdfCompactBase; }
        GroupMemoryBarrierWithGroupSync();
        return;
    }

    sdfCompactFlags[local] = emits;
    GroupMemoryBarrierWithGroupSync();

    uint rank = 0u;

    [loop]
    for (uint lane = 0u; (lane < local); lane++) {
        rank += sdfCompactFlags[lane];
    }

    uint before = 0u;

    [loop]
    for (uint earlier = local; (earlier < group); earlier += SDF_MESH_SELECTION_GROUP_SIZE) {
        before += sdfMeshOcclusionDrawsRW[((row.z + (phase * row.w)) + earlier)];
    }
    before = WaveActiveSum(before);
    if (WaveIsFirstLane()) { InterlockedAdd(sdfCompactBase, before); }
    GroupMemoryBarrierWithGroupSync();

    uint place = (sdfCompactBase + rank);
    uint vertices = 0u;

    if (leads && (place < commands)) {
        uint word = (row.y + (((phase * commands) + place) * SdfOcclusionCommandWords));
        uint instances = (runs ? sdfCompactRunCount[local] : 1u);

        if (instances > 1u) {
            // A run has at most one instance per lane from its leader up to the next leader.
            // Its identities therefore fit at the leader's lane without another prefix scan.
            sdfCompactRunBase[local] = (groupSlots + local);
        }
        sdfMeshOcclusionDrawsRW[word] = ((instances > 1u) ? (SdfMeshInstancedFlag | sdfCompactRunBase[local]) : slotIdentity);
        sdfMeshOcclusionDrawsRW[(word + 1u)] = slotVertices;
        sdfMeshOcclusionDrawsRW[(word + 2u)] = instances;
        sdfMeshOcclusionDrawsRW[(word + 3u)] = slotFirst;
        sdfMeshOcclusionDrawsRW[(word + 4u)] = 0u;
        sdfMeshOcclusionDrawsRW[(word + 5u)] = 0u;
    }

    // The commands the phase's instanced commands folded, summed a wave at a time into its folded word
    // (SdfKernelInterfaces.MeshFoldedCountBase).
    uint folded = WaveActiveSum((leads && runs && (place < commands)) ? (sdfCompactRunCount[local] - 1u) : 0u);

    if (WaveIsFirstLane() && (folded != 0u)) {
        InterlockedAdd(sdfMeshOcclusionCountsRW[(SDF_MESH_FOLDED_COUNT_BASE + phase)], folded);
    }
    GroupMemoryBarrierWithGroupSync();
    // Each draw of a run that took a command writes its identity at its instance; every emitted draw whose command was
    // placed counts what it draws.
    bool placed = (leads ? (place < commands) : (runs && (sdfCompactRunBase[runFirst] != 0xFFFFFFFFu)));

    if (runs && (sdfCompactRunBase[runFirst] != 0xFFFFFFFFu)) {
        sdfMeshOcclusionDrawsRW[(sdfCompactRunBase[runFirst] + runIndex)] = slotIdentity;
    }
    if (emitted && placed) {
        vertices = slotVertices;
        if (views) {
            uint segment = slotIdentity >> SDF_MESH_LEVEL_SHIFT;
            sdfOcclusionCountLevel(segment == SdfMeshRelativeGlass ? 0u : segment, vertices / 3u, survey);
        }
    }
    if (clustered) {
        uint record = sdfMeshRecord(candidate);
        uint levels = sdfMeshLookWord(record, SDF_MESH_ENTRY_LEVEL_TABLE_WORD + 1u);
        uint clusterTable = sdfMeshClusterTable(record);
        uint clusters = sdfMeshWord(clusterTable);
        uint index = sdfMeshLookWord(record, SDF_MESH_ENTRY_INDEX_WORD);
        uint mask = clusterState.z & 0xFFFFu;
        uint at = place;

        [loop]
        while ((mask != 0u) && (at < commands)) {
            uint cluster = firstbitlow(mask);
            uint level = sdfOcclusionClusterLevel(clusterState, cluster);
            uint run = sdfMeshClusterRun(clusterTable, clusters, level, cluster);
            uint triangles = sdfMeshWord(run + 1u);
            uint word = (row.y + (((phase * commands) + at) * SdfOcclusionCommandWords));

            mask &= (mask - 1u);
            sdfMeshOcclusionDrawsRW[word] = candidate | (sdfMeshClusterSegment(levels, clusters, level, cluster) << SDF_MESH_LEVEL_SHIFT);
            sdfMeshOcclusionDrawsRW[(word + 1u)] = 3u * triangles;
            sdfMeshOcclusionDrawsRW[(word + 2u)] = 1u;
            sdfMeshOcclusionDrawsRW[(word + 3u)] = index + 3u * sdfMeshWord(run);
            sdfMeshOcclusionDrawsRW[(word + 4u)] = 0u;
            sdfMeshOcclusionDrawsRW[(word + 5u)] = 0u;
            vertices += 3u * triangles;
            sdfOcclusionCountLevel(level, triangles, survey);
            at++;
        }
    }
    if (marking && vertices != 0u) {
        // Each member of an instanced run, and each phase of a clustered draw, reaches this point independently.
        uint level = views ? 0u : min((slotIdentity >> SDF_MESH_LEVEL_SHIFT), ((1u << SDF_MESH_MARK_BITS) - 1u));
        InterlockedOr(sdfMeshOcclusionCountsRW[sdfOcclusionMarkWord(candidate) + 2u], (1u << phase) | (level << 8u));
        if (survey) { InterlockedAdd(sdfMeshOcclusionCountsRW[sdfOcclusionSurveyWord(candidate)], vertices / 3u); }
    }
    // The vertices the phase's kept commands rasterize, summed a wave at a time into its vertex word, which a pass reads
    // back as the work it drew (SdfKernelInterfaces.MeshVertexCountBase).
    vertices = WaveActiveSum(vertices);

    if (WaveIsFirstLane() && (vertices != 0u)) {
        InterlockedAdd(sdfMeshOcclusionCountsRW[(SDF_MESH_VERTEX_COUNT_BASE + phase)], vertices);
    }
    if ((local == (SDF_MESH_SELECTION_GROUP_SIZE - 1u)) && (group == ((count - 1u) / SDF_MESH_SELECTION_GROUP_SIZE))) {
        sdfMeshOcclusionCountsRW[phase] = min((place + sdfCompactFlags[local]), commands);
    }
    GroupMemoryBarrierWithGroupSync();
}
// Counts or compacts every phase the step before it emitted: the second entry phase after the late step, with a
// cascade's late back-face-culled entry; the first after the early step, with a cascade's solid exit, thin exit, optical
// (with glass extinction) and early back-face-culled entry phases.
void sdfOcclusionCompact(uint candidate, uint local, bool scatter, bool late) {
    uint4 header = sdfMeshOcclusionCandidates[0];
    // The final row of a two-dimensional dispatch may end in whole groups beyond the count table.
    if ((candidate - local) >= header.x) { return; }
    bool cascade = ((header.z & 2u) != 0u);
    uint entry = (late ? 1u : 0u);

    sdfOcclusionCompactPhase(candidate, local, entry, scatter);
    if (cascade) {
        sdfOcclusionCompactPhase(candidate, local, (SDF_SHADOW_CULLED_ENTRY_PHASE + entry), scatter);
        if (!late) {
            sdfOcclusionCompactPhase(candidate, local, 2u, scatter);
            sdfOcclusionCompactPhase(candidate, local, 3u, scatter);
            if ((header.w & 64u) != 0u) { sdfOcclusionCompactPhase(candidate, local, 4u, scatter); }
        }
    }
}


// The texel span a draw's box test starts at (two by two), and the span a portal slab's reads, finer since a
// portal's view costs a whole chain of passes and the sight step runs one thread a screen.
static const uint SdfOcclusionDrawSpan = 1u;
static const uint SdfOcclusionSightSpan = 16u;

// The same biased comparison at every scale. Uncovered is positive infinity.
bool sdfOcclusionOpen(uint depth, float nearest) {
    return depth == SdfOcclusionUncovered || asfloat(depth) * 1.0001 + 1.0e-3 >= nearest;
}

// In camera coordinates a ray at forward depth d is d * (u, v, 1). For each pair of box axes the cross
// product gives a face normal, also for a sheared box. Orient the normal toward the box and bound the box
// by dot(n, point) >= distance. A zero normal (a flat box) gives no restriction. Use the full support radius
// even on the axes that the cross product should annihilate.
float4 sdfOcclusionFace(float3 n, float3 c, float3 x, float3 y, float3 z, float margin) {
    float middle = dot(n, c);
    float distance = abs(middle) - sdfSelectionRadius(n, x, y, z) - dot(abs(n), margin.xxx);
    return float4(middle < 0.0 ? -n : n, distance);
}

// The largest dot product on the cell is at one of its corners. Even there a ray stopped at the
// cell's farthest depth must reach every supporting plane between the eye and the box. An uncovered
// cell still rules out rays pointing away from the box. Use the same depth bias as the corner test.
bool sdfOcclusionReaches(float4 face, float2 uv, float2 radius, float depth) {
    float reach = dot(face.xyz, float3(uv, 1.0)) + dot(abs(face.xy), radius);
    return !(face.w > 0.0 && max(reach, 0.0) * depth < face.w);
}

// A gap outside the box can admit a whole mesh. Cover the intersection by at most 4x4 children.
// For larger cells also exclude the empty wedges between a sloping box and its nearest corner.
bool sdfOcclusionCellOpen(uint2 dims, uint level, uint2 cell, uint2 first, uint2 last, float nearest,
                          float3 center, float3 halfX, float3 halfY, float3 halfZ, ViewportData view) {
    uint shift = min(level, 2u);
    uint2 low = max(first >> (level - shift), cell << shift);
    uint2 high = min(last >> (level - shift), ((cell + 1u) << shift) - 1u);
    bool faces = level >= 4u;
    if (!faces && all(high - low == (1u << shift) - 1u)) { return true; }
    uint child = level - shift;
    uint pitch = sdfOcclusionExtent(dims, child).x;
    uint base = sdfOcclusionWord(dims, child, 0u);
    float3x3 camera = float3x3(view.right.xyz, view.up.xyz, view.forward.xyz);
    float3 c = mul(camera, center - view.position.xyz);
    float3 a = mul(camera, halfX);
    float3 b = mul(camera, halfY);
    float3 h = mul(camera, halfZ);
    // Allow for rounding at world scale in both the vertex stage and the box transform.
    float margin = 1.0e-5 * (length(center) + length(view.position.xyz) + length(a) + length(b) + length(h) + 1.0);
    float4 fa = sdfOcclusionFace(cross(b, h), c, a, b, h, margin);
    float4 fb = sdfOcclusionFace(cross(h, a), c, a, b, h, margin);
    float4 fh = sdfOcclusionFace(cross(a, b), c, a, b, h, margin);
    float2 lens = float2(view.up.w, -1.0) * view.right.w;
    float2 step = 2.0 * lens / float2(dims);
    float side = float(1u << child);
    float2 radius = abs(step) * (0.5 * side + 1.0);
    [loop] for (uint y = low.y; y <= high.y; y++) {
        [loop] for (uint x = low.x; x <= high.x; x++) {
            uint depth;
            if (child == 0u) { depth = sdfOcclusionPixel(uint2(x, y)); }
            else { depth = sdfMeshOcclusionDepthRW[base + y * pitch + x]; }
            if (!sdfOcclusionOpen(depth, nearest)) { continue; }
            if (!faces) { return true; }
            float2 uv = (float2(x, y) + 0.5) * side * step - lens + view.lens.yz;
            float farthest = min(asfloat(depth) * 1.0001 + 1.0e-3, asfloat(0x7F7FFFFFu));
            if (sdfOcclusionReaches(fa, uv, radius, farthest) && sdfOcclusionReaches(fb, uv, radius, farthest) &&
                sdfOcclusionReaches(fh, uv, radius, farthest)) { return true; }
        }
    }
    return false;
}

// Whether a box may show past the first phase's depth. Start at the finest level whose texel indices
// differ by at most span on both axes.
bool sdfOcclusionMaySee(float3 center, float3 halfX, float3 halfY, float3 halfZ, uint levels, uint span) {
    ViewportData view = worldView();
    uint2 dims = worldViewDims(view);
    float near = worldSurfaceNearDistance(view);
    float scaleX = (1.0 / (view.up.w * view.right.w));
    float scaleY = (1.0 / view.right.w);
    float2 low = float2(1.0e30, 1.0e30);
    float2 high = float2(-1.0e30, -1.0e30);
    float nearest = 1.0e30;
    bool crossesNear = false;
    bool cascade = (sdfMeshOcclusionCandidates[0].z & 2u) != 0u;

    [unroll]
    for (uint corner = 0u; (corner < 8u); corner++) {
        float3 p = (((center + (((corner & 1u) != 0u) ? halfX : -halfX)) + (((corner & 2u) != 0u) ? halfY : -halfY)) + (((corner & 4u) != 0u) ? halfZ : -halfZ));
        float3 relative = (p - view.position.xyz);
        float w = dot(relative, view.forward.xyz);
        float2 ndc = (float2((scaleX * (dot(relative, view.right.xyz) - (view.lens.y * w))), (scaleY * (dot(relative, view.up.xyz) - (view.lens.z * w)))) / (cascade ? 1.0 : max(w, 1.0e-6)));
        float2 at = float2((((ndc.x * 0.5) + 0.5) * (float)dims.x), ((0.5 - (ndc.y * 0.5)) * (float)dims.y));

        crossesNear = (crossesNear || (w <= (cascade ? worldNearDistance(view) : near)));
        nearest = min(nearest, cascade ? (w - worldNearDistance(view)) / (worldFarDistance(view) - worldNearDistance(view)) : w);
        low = min(low, at);
        high = max(high, at);
    }
    if (crossesNear) {
        return true;
    }

    // The pixels whose centers the box can cover, one more each way.
    float2 limit = (float2(dims) + 2.0);
    int2 first = (int2(ceil(clamp((low - 0.5), -2.0, limit))) - 1);
    int2 last = (int2(floor(clamp((high - 0.5), -2.0, limit))) + 1);

    if (any(last < 0) || any(first >= int2(dims))) {
        return false;
    }

    uint2 x0y0 = uint2(max(first, int2(0, 0)));
    uint2 x1y1 = uint2(min(last, (int2(dims) - 1)));
    uint level = 1u;

    [loop]
    while ((level < levels) && ((((x1y1.x >> level) - (x0y0.x >> level)) > span) || (((x1y1.y >> level) - (x0y0.y >> level)) > span))) {
        level++;
    }

    uint2 a = (x0y0 >> level);
    uint2 b = (x1y1 >> level);
    uint base = sdfOcclusionWord(dims, level, 0u);
    uint pitch = sdfOcclusionExtent(dims, level).x;

    [loop]
    for (uint y = a.y; (y <= b.y); y++) {
        [loop]
        for (uint x = a.x; (x <= b.x); x++) {
            if (sdfOcclusionOpen(sdfMeshOcclusionDepthRW[base + y * pitch + x], nearest)) {
                if (cascade || span != SdfOcclusionDrawSpan ||
                    sdfOcclusionCellOpen(dims, level, uint2(x, y), x0y0, x1y1, nearest, center, halfX, halfY, halfZ, view)) { return true; }
            }
        }
    }

    return false;
}

// The pyramid's farthest and nearest depths over every pixel a perspective view's box, grown by a cube of half side `grow`
// along the view's axes, can reach, a pixel past it each way; false where that reaches the near plane or past the image,
// whose depths the pyramid does not hold.
bool sdfOcclusionRegion(float3 center, float3 halfX, float3 halfY, float3 halfZ, float grow, uint levels, out uint farthest, out uint nearest) {
    ViewportData view = worldView();
    uint2 dims = worldViewDims(view);
    float near = worldSurfaceNearDistance(view);
    float scaleX = (1.0 / (view.up.w * view.right.w));
    float scaleY = (1.0 / view.right.w);
    float2 low = float2(1.0e30, 1.0e30);
    float2 high = float2(-1.0e30, -1.0e30);

    farthest = SdfOcclusionUncovered;
    nearest = 0u;
    [loop]
    for (uint corner = 0u; (corner < 64u); corner++) {
        float3 p = (((center + (((corner & 1u) != 0u) ? halfX : -halfX)) + (((corner & 2u) != 0u) ? halfY : -halfY)) + (((corner & 4u) != 0u) ? halfZ : -halfZ));
        p += (grow * (((((corner & 8u) != 0u) ? view.right.xyz : -view.right.xyz) + (((corner & 16u) != 0u) ? view.up.xyz : -view.up.xyz)) + (((corner & 32u) != 0u) ? view.forward.xyz : -view.forward.xyz)));
        float3 relative = (p - view.position.xyz);
        float w = dot(relative, view.forward.xyz);

        if (w <= near) {
            return false;
        }
        float2 ndc = (float2((scaleX * (dot(relative, view.right.xyz) - (view.lens.y * w))), (scaleY * (dot(relative, view.up.xyz) - (view.lens.z * w)))) / w);
        float2 at = float2((((ndc.x * 0.5) + 0.5) * (float)dims.x), ((0.5 - (ndc.y * 0.5)) * (float)dims.y));

        low = min(low, at);
        high = max(high, at);
    }

    float2 limit = (float2(dims) + 2.0);
    int2 first = (int2(ceil(clamp((low - 0.5), -2.0, limit))) - 1);
    int2 last = (int2(floor(clamp((high - 0.5), -2.0, limit))) + 1);

    if (any(first < 0) || any(last >= int2(dims))) {
        return false;
    }

    uint2 x0y0 = uint2(first);
    uint2 x1y1 = uint2(last);
    uint level = 1u;

    [loop]
    while ((level < levels) && ((((x1y1.x >> level) - (x0y0.x >> level)) > SdfOcclusionSightSpan) || (((x1y1.y >> level) - (x0y0.y >> level)) > SdfOcclusionSightSpan))) {
        level++;
    }

    uint2 a = (x0y0 >> level);
    uint2 b = (x1y1 >> level);

    farthest = 0u;
    nearest = SdfOcclusionUncovered;
    uint base = sdfOcclusionWord(dims, level, 0u);
    uint pitch = sdfOcclusionExtent(dims, level).x;
    [loop]
    for (uint y = a.y; (y <= b.y); y++) {
        [loop]
        for (uint x = a.x; (x <= b.x); x++) {
            uint word = base + y * pitch + x;
            farthest = max(farthest, sdfMeshOcclusionDepthRW[word]);
            nearest = min(nearest, sdfMeshOcclusionDepthRW[sdfOcclusionNearBase() + word]);
        }
    }
    return true;
}

// Whether a box stays hidden from every eye within `reach` of this view's, whatever way it faces (a turn alone hides
// nothing new). The pyramid holds the occluders this eye saw; an eye moved by at most the reach sees the box's points
// along rays that, at distance r from this eye, lie within asin(reach / r) of this eye's ray to the same point. So where
// every pixel of the box's directions, widened by that angle at the nearest occluder depth d, holds an occluder nearer
// than the box (farthest below the box's nearest depth), and d exceeds the reach, every such ray crosses the occluders'
// depth surface before the box. The widening is taken as a cube of half side reach x (the box's farthest distance) / d
// about each point, and repeated until the region's nearest depth holds the d it was widened by. The surface is taken as
// closed across its depth steps: a hole in a far occluder that a nearer one hides from this eye is assumed absent, which
// is where the guarantee stops.
bool sdfOcclusionHiddenWithin(float3 center, float3 halfX, float3 halfY, float3 halfZ, float reach, uint levels) {
    ViewportData view = worldView();
    float nearest = 1.0e30;
    float distance = 0.0;

    [unroll]
    for (uint corner = 0u; (corner < 8u); corner++) {
        float3 p = (((center + (((corner & 1u) != 0u) ? halfX : -halfX)) + (((corner & 2u) != 0u) ? halfY : -halfY)) + (((corner & 4u) != 0u) ? halfZ : -halfZ));
        float3 relative = (p - view.position.xyz);

        nearest = min(nearest, dot(relative, view.forward.xyz));
        distance = max(distance, length(relative));
    }

    float covered = 0.0;
    float grow = 0.0;

    [loop]
    for (uint attempt = 0u; (attempt < 3u); attempt++) {
        uint farthest;
        uint closest;

        if (!sdfOcclusionRegion(center, halfX, halfY, halfZ, grow, levels, farthest, closest) || (farthest == SdfOcclusionUncovered) ||
            (((asfloat(farthest) * 1.0001) + 1.0e-3) >= nearest)) {
            return false;
        }

        float least = asfloat(closest);

        if (least <= reach) {
            return false;
        }
        if ((attempt > 0u) && (least >= covered)) {
            return true;
        }
        covered = least;
        grow = ((distance * reach) / least);
    }
    return false;
}

groupshared uint sdfOpticalDirtyTiles;

// The raster marks the bitmap before touching any sums. Between rasterizations each bitmap word has one
// workgroup owner, which consumes its bits and clears every texel covered by those bits, its colour words included where
// the buffer holds the colour plane.
void sdfClearOpticalTiles(uint side, uint across, uint group, uint lane) {
    uint bitmap = sdfShadowOpticalBitmap(side) + group;
    uint words;
    uint stride;
    sdfGlassSumsRW.GetDimensions(words, stride);
    bool color = sdfShadowOpticalHoldsColor(words, side);
    if (lane == 0u) {
        sdfOpticalDirtyTiles = sdfGlassSumsRW[bitmap];
        if (sdfOpticalDirtyTiles != 0u) {
            sdfGlassSumsRW[bitmap] = 0u;
            puckCountDetail(2u, countbits(sdfOpticalDirtyTiles), 0u, 0u, 0u, 0u);
        }
    }
    GroupMemoryBarrierWithGroupSync();
    uint dirty = sdfOpticalDirtyTiles;
    while (dirty != 0u) {
        uint tile = group * 32u + firstbitlow(dirty);
        dirty &= dirty - 1u;
        uint2 origin = uint2(tile % across, tile / across) * SDF_SHADOW_OPTICAL_TILE_EDGE;
        for (uint local = lane; local < SDF_SHADOW_OPTICAL_TILE_EDGE * SDF_SHADOW_OPTICAL_TILE_EDGE;
            local += SDF_MESH_SELECTION_GROUP_SIZE) {
            uint2 pixel = origin + uint2(local % SDF_SHADOW_OPTICAL_TILE_EDGE, local / SDF_SHADOW_OPTICAL_TILE_EDGE);
            if (all(pixel < side)) {
                uint word = sdfShadowOpticalWord(side, pixel);
                [unroll] for (uint part = 0u; part < SDF_SHADOW_OPTICAL_TEXEL_WORDS; part++) {
                    sdfGlassSumsRW[word + part] = 0u;
                }
                if (color) {
                    uint colorWord = sdfShadowOpticalColorWord(side, pixel);
                    [unroll] for (uint part = 0u; part < SDF_SHADOW_OPTICAL_COLOR_WORDS; part++) {
                        sdfGlassSumsRW[colorWord + part] = 0u;
                    }
                }
            }
        }
    }
}

[numthreads(SDF_MESH_SELECTION_GROUP_SIZE, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint lane : SV_GroupIndex, uint3 group : SV_GroupID) {
    id.x += id.y * (SDF_MESH_SELECTION_GROUP_SIZE * SDF_MESH_SELECTION_GROUPS_PER_ROW);
    uint step = (pushedIndex.index >> SDF_MESH_LEVEL_SHIFT);

    if (step == SDF_SHADOW_OPTICAL_CLEAR_STEP) {
        uint side = pushedIndex.index & SdfMeshDrawMask;
        uint across = sdfShadowOpticalTilesAcross(side);
        uint groupIndex = group.x + SDF_MESH_SELECTION_GROUPS_PER_ROW * group.y;
        if (groupIndex >= (across * across + 31u) / 32u) { return; }
        sdfClearOpticalTiles(side, across, groupIndex, lane);
        return;
    }
    if ((step == SDF_OCCLUSION_COUNT_STEP) || (step == SDF_OCCLUSION_COMPACT_STEP)) {
        sdfOcclusionCompact(id.x, lane, (step == SDF_OCCLUSION_COMPACT_STEP), ((pushedIndex.index & SdfMeshDrawMask) != 0u));
        return;
    }

    // Portal slabs use the same pyramid with a wider span and keep their own sight test.
    // Four rows per screen follow the selection controls. Sight counts follow the draw phase counts.
    if (step == SDF_OCCLUSION_SIGHT_STEP) {
        uint rows;
        uint stride;
        sdfMeshOcclusionCandidates.GetDimensions(rows, stride);
        uint screens = (rows - SDF_SIGHT_ROW) / 4u;
        if (id.x < screens) {
            uint row = SDF_SIGHT_ROW + id.x * 4u;
            float4 center = asfloat(sdfMeshOcclusionCandidates[row]);
            float4 halfX = asfloat(sdfMeshOcclusionCandidates[row + 1u]);
            float3 halfY = asfloat(sdfMeshOcclusionCandidates[row + 2u].xyz);
            float3 halfZ = asfloat(sdfMeshOcclusionCandidates[row + 3u].xyz);
            uint levels = sdfMeshOcclusionCandidates[0].y;
            // Bit one: a slab this eye may see. Bit two: a slab hidden from every eye within the reach the host asked for
            // in the half axis's fourth lane (SdfPortalSight).
            bool visible = center.w == 0.0 || sdfOcclusionMaySee(center.xyz, halfX.xyz, halfY, halfZ, levels, SdfOcclusionSightSpan);
            bool within = !visible && (halfX.w > 0.0) && sdfOcclusionNearChain() && sdfOcclusionHiddenWithin(center.xyz, halfX.xyz, halfY, halfZ, halfX.w, levels);
            sdfMeshOcclusionCountsRW[SDF_SIGHT_COUNT_BASE + id.x] = (visible ? 1u : 0u) | (within ? 2u : 0u);
        }
        return;
    }


    if (step == SDF_OCCLUSION_DEPTH_STEP) {
        uint level = (pushedIndex.index & SdfMeshDrawMask);
        uint2 dims = worldViewDims(worldView());
        if (level == 0u) { sdfOcclusionCoverage(id.x, dims); }
        else { sdfOcclusionDepth(dims, level, group.xy, lane); }
        return;
    }

    uint4 header = sdfMeshOcclusionCandidates[0];
    bool splitExit = (header.z & 2u) != 0u;
    bool optical = (header.w & 64u) != 0u;
    // A cascade of what stops falling things (the cover entry) draws glass into its depth as any caster.
    bool glassCasts = (header.z & SDF_SELECTION_GLASS_CASTS_FLAG) != 0u;
    uint draws = 0u;
    uint vertices = 0u;
    uint exitDraws = 0u;
    uint exitVertices = 0u;
    uint entryRejected = 0u;
    bool culledEntry = false;
    uint entryIdentity = 0u;
    uint entryPhase = (step == SDF_OCCLUSION_LATE_STEP) ? 1u : 0u;
    bool marking = (header.w & 8u) != 0u;
    // A pass that draws static casters alone (the distant shadow map, a far cascade's static layer, SdfMeshOcclusion.Stage)
    // keeps no dynamic draw, boxed or not: what it holds stands until a static draw changes. One that draws dynamic casters
    // alone (the far cascade over a copy of its static layer) keeps no static opaque draw, but keeps every glass draw,
    // whose extinction it draws whole. A draw a filter leaves out keeps the visibility history it had: it writes no state
    // and emits only empty commands, so the other filter's staging of the same draws keeps its two-phase history.
    bool staticOnly = (header.w & 16u) != 0u;
    bool dynamicOnly = (header.w & 32u) != 0u;
    // A redraw split over several frames assigns static geometry by draw index modulo the share count.
    // Draw all moving casters in the last share, from the pose the completed layer will show.
    // Otherwise an actor moving across a multi-frame redraw leaves each limb at another time.
    uint slices = ((header.w >> 8u) & 0xFFu) + 1u;
    uint slice = ((header.w >> 16u) & 0xFFu);
    // The draw tag this pass's view draws besides the neutral one (SdfMeshAudience.DrawTagOf of its audience): a draw
    // disclosed to another audience is filtered as a motion filter's draw is, so no view selects what its viewer is
    // withheld.
    uint audience = ((header.w >> SDF_MESH_AUDIENCE_CONTROL_SHIFT) & 0xFFu) + 1u;

    if (id.x < header.x) {
        uint draw = id.x;
        uint record = sdfMeshRecord(draw);
        // Even a zero phase mask must identify the surface the GPU considered. Keep both halves of its generation.
        if (marking && step == SDF_OCCLUSION_EARLY_STEP) {
            uint word = sdfOcclusionMarkWord(draw);
            sdfMeshOcclusionCountsRW[word] = sdfMeshRecordWord(record + SDF_MESH_GENERATION_WORD);
            sdfMeshOcclusionCountsRW[word + 1u] = sdfMeshLookWord(record, SDF_MESH_ENTRY_GENERATION_WORD);
        }
        uint flags = sdfSelectionFlags(record);
        // A draw whose entry shows no mesh (absent, empty or past the table) draws nothing and keeps no history.
        bool absent = !sdfMeshShows(record);
        bool dynamicDraw = (flags & SDF_MESH_DYNAMIC_FLAG) != 0u;
        uint drawAudience = ((flags >> SDF_MESH_AUDIENCE_SHIFT) & 0xFFu);
        // Every shadow drawing is a split-exit staging (SdfWorldShadows.Stage), and none of them selects a draw that casts
        // no shadow (SdfMeshRecord.NoShadowFlag); it keeps its history as a filtered draw does. A view leaves out a draw
        // its thinning stands at nothing (sdfMeshThinScale; a shadow drawing thins nothing) the same way.
        // A settled product and the live world are mutually exclusive, even for neutral rows.
        bool filtered = (flags & SDF_MESH_FAR_OVERLAY_FLAG) != sdfMeshOcclusionCandidates[SDF_COMMAND_ROW].w ||
            (staticOnly && dynamicDraw) || (dynamicOnly && !dynamicDraw && ((flags & SDF_MESH_GLASS_FLAG) == 0u)) ||
            ((drawAudience != 0u) && (drawAudience != audience)) || (splitExit && ((flags & SDF_MESH_NO_SHADOW_FLAG) != 0u)) ||
            (!splitExit && (sdfStampOpacity(record, flags) <= 0.0)) || (sdfMeshThinScale(record, SDF_THIN_VIEWER) == 0.0);
        if (absent || filtered) {
            if (absent) { sdfMeshOcclusionVisibleRW[sdfOcclusionStateIndex(draw)] = uint4(0u, 0u, 0u, 0u); }
            // A draw a step leaves out emits no cluster; an absent one keeps no cluster history.
            if (!splitExit) {
                uint4 clusterState = absent ? uint4(0u, 0u, 0u, 0u) : sdfMeshOcclusionVisibleRW[sdfOcclusionClusterIndex(draw)];

                clusterState.z = 0u;
                clusterState.w = 0u;
                sdfMeshOcclusionVisibleRW[sdfOcclusionClusterIndex(draw)] = clusterState;
            }
            sdfOcclusionEmit(entryPhase, draw, draw, 0u, false);
            if (splitExit) { sdfOcclusionEmit((SDF_SHADOW_CULLED_ENTRY_PHASE + entryPhase), draw, draw, 0u, false); }
            if (splitExit && step == SDF_OCCLUSION_EARLY_STEP) {
                sdfOcclusionEmit(2u, draw, draw, 0u, false);
                sdfOcclusionEmit(3u, draw, draw, 0u, false);
                if (optical) { sdfOcclusionEmit(4u, draw, draw, 0u, false); }
            }
        } else {
        bool unboxed = (flags & SDF_MESH_UNBOXED_FLAG) != 0u;
        float3 boxCenter, boxX, boxY, boxZ;
        float stretch;
        sdfSelectionBox(record, flags, boxCenter, boxX, boxY, boxZ, stretch);
        // Visibility, detail and cluster history belong to this surface incarnation: its record's and its entry's
        // generations together (sdfMeshSurfaceGeneration), so a change of look starts them anew though no record moved.
        uint generation = sdfMeshSurfaceGeneration(record);
        uint levelCount = sdfMeshLookWord(record, SDF_MESH_ENTRY_LEVEL_TABLE_WORD + 1u);
        uint4 state = sdfMeshOcclusionVisibleRW[sdfOcclusionStateIndex(draw)];
        uint4 clusterState = splitExit ? uint4(0u, 0u, 0u, 0u) : sdfMeshOcclusionVisibleRW[sdfOcclusionClusterIndex(draw)];
        // Visibility and detail belong to this observed surface incarnation, including a rejected occupant.
        if (state.z != generation) {
            state = uint4(0u, 0u, generation, 0u);
            clusterState = uint4(0u, 0u, 0u, 0u);
        }
        bool occlude = (header.z & 1u) != 0u;
        bool kept = state.w != 0u;
        bool glass = ((flags & SDF_MESH_GLASS_FLAG) != 0u) && !(splitExit && glassCasts);
        // A culled draw can retain another mesh's level in history; its current table may have fewer levels.
        uint level = min(state.y, levelCount);
        if (step == SDF_OCCLUSION_EARLY_STEP) {
            bool thisShare = (splitExit && dynamicDraw) ? ((slice + 1u) == slices) : ((draw % slices) == slice);
            kept = thisShare &&
                (splitExit || (((flags >> 1u) & 1u) == (header.w & 1u))) && (unboxed || sdfSelectionKeeps(boxCenter, boxX, boxY, boxZ)) &&
                sdfSelectionBandKeeps(record, unboxed);
            if (kept) {
                level = sdfSelectionLevel(record, state, unboxed, boxCenter, boxX, boxY, boxZ, stretch, generation, levelCount);
                state.y = level;
            }
            state.w = kept ? 1u : 0u;
        }
        bool was = unboxed || state.x != 0u;
        bool emit = kept && (!occlude || was);
        // A view whose own box asks a level its mesh draws in clusters (SdfMeshClusters) draws the draw cluster by
        // cluster: each kept by the view, given the level its own box asks (no coarser than the clusters draw apart),
        // and, in an occluding view, drawn in the first phase where it was visible and tested against the pyramid in the
        // second; the draw's own slot stays empty. Every cluster draws one level of the chain whose seams it shares
        // with its neighbours, so any mix of levels meets edge for edge.
        bool clustered = false;
        uint clusterTable = 0u;
        uint clusters = 0u;
        uint clusterVertices = 0u;
        if (!splitExit) {
            bool wasClustered = clusterState.w != 0u;
            if (kept && !unboxed && !glass && (asfloat(sdfMeshOcclusionCandidates[1]).x == 1.0) &&
                !sdfMeshBends(record) && (sdfMeshDisplacementEntry(record) == SDF_FRAME_SAMPLED_NONE)) {
                clusterTable = sdfMeshClusterTable(record);
                clusters = min(sdfMeshWord(clusterTable), (uint)SDF_MESH_MOST_CLUSTERS);
            }
            uint clusterLevels = (clusters != 0u) ? min(sdfMeshWord(clusterTable + 1u), (uint)SDF_MESH_MOST_CLUSTER_LEVELS) : 0u;
            if (step == SDF_OCCLUSION_EARLY_STEP) {
                clustered = (clusterLevels != 0u) && (level < clusterLevels);
                if (clustered) {
                    uint visibleMask = wasClustered ? (clusterState.x & 0xFFFFu) : ((state.x != 0u) ? 0xFFFFu : 0u);
                    uint keptMask = 0u;
                    uint levels = 0u;
                    [loop]
                    for (uint cluster = 0u; (cluster < clusters); cluster++) {
                        float3 clusterCenter, clusterX, clusterY, clusterZ;
                        sdfSelectionClusterBox(record, clusterTable, cluster, clusterCenter, clusterX, clusterY, clusterZ);
                        if (!sdfSelectionKeeps(clusterCenter, clusterX, clusterY, clusterZ)) { continue; }
                        uint previous = wasClustered ? sdfOcclusionClusterLevel(clusterState, cluster) : level;
                        uint own = sdfSelectionLevel(record, uint4(0u, previous, generation, 0u), false, clusterCenter, clusterX, clusterY, clusterZ, stretch, generation, (clusterLevels - 1u));
                        keptMask |= (1u << cluster);
                        levels |= (own << (2u * cluster));
                    }
                    clusterState = uint4((visibleMask | (keptMask << 16u)), levels, (keptMask & (occlude ? visibleMask : 0xFFFFu)), 1u);
                } else {
                    clusterState = uint4(0u, 0u, 0u, 0u);
                }
            } else if (step == SDF_OCCLUSION_LATE_STEP) {
                clustered = wasClustered && kept && (clusters != 0u);
                if (clustered) {
                    uint keptMask = (clusterState.x >> 16u);
                    uint drawnEarly = (keptMask & clusterState.x & 0xFFFFu);
                    uint seen = 0u;
                    // A hidden draw box hides every cluster in it.
                    if (sdfOcclusionMaySee(boxCenter, boxX, boxY, boxZ, header.y, SdfOcclusionDrawSpan)) {
                        uint testing = keptMask;
                        [loop]
                        while (testing != 0u) {
                            uint cluster = firstbitlow(testing);
                            float3 clusterCenter, clusterX, clusterY, clusterZ;
                            testing &= (testing - 1u);
                            sdfSelectionClusterBox(record, clusterTable, cluster, clusterCenter, clusterX, clusterY, clusterZ);
                            if (sdfOcclusionMaySee(clusterCenter, clusterX, clusterY, clusterZ, header.y, SdfOcclusionDrawSpan)) { seen |= (1u << cluster); }
                        }
                    }
                    clusterState.x = (seen | (keptMask << 16u));
                    clusterState.z = (seen & ~drawnEarly);
                    state.x = (seen != 0u) ? 1u : 0u;
                } else {
                    clusterState.z = 0u;
                    clusterState.w = 0u;
                }
            }
            if (clustered) {
                uint emitting = (clusterState.z & 0xFFFFu);
                [loop]
                while (emitting != 0u) {
                    uint cluster = firstbitlow(emitting);
                    uint own = sdfOcclusionClusterLevel(clusterState, cluster);
                    emitting &= (emitting - 1u);
                    clusterVertices += 3u * sdfMeshWord(sdfMeshClusterRun(clusterTable, clusters, own, cluster) + 1u);
                    draws++;
                }
                vertices += clusterVertices;
            }
            sdfMeshOcclusionVisibleRW[sdfOcclusionClusterIndex(draw)] = clusterState;
        }
        if (step == SDF_OCCLUSION_LATE_STEP && !clustered) {
            bool visible = kept && (unboxed || sdfOcclusionMaySee(boxCenter, boxX, boxY, boxZ, header.y, SdfOcclusionDrawSpan));
            entryRejected = splitExit && kept && !was && !visible && (flags & SDF_MESH_GLASS_FLAG) == 0u ? 1u : 0u;
            emit = visible && !was;
            state.x = visible ? 1u : 0u;
        }
        emit = emit && !clustered;
        sdfMeshOcclusionVisibleRW[sdfOcclusionStateIndex(draw)] = state;
        uint count = sdfSelectionVertices(record, level);
        emit = emit && !(splitExit && glass && !optical);
        bool opaqueEmit = emit && !(splitExit && glass);
        // A cascade drawing one layer of a split refresh (SdfMeshOcclusion.Stage) emits and counts that layer's commands
        // alone: the depth's entry and glass phases, or the exit phases.
        bool depthLayer = (header.w & 2u) == 0u;
        bool exitLayer = (header.w & 4u) == 0u;
        // A draw encloses a solid where its look's mesh encloses one and its record keeps the mesh's winding unclipped
        // (SdfMeshDraw.EnclosesSolid).
        uint lookFlags = sdfMeshLookFlags(record);
        bool encloses = ((flags & SDF_MESH_WINDING_FLAG) != 0u) && ((lookFlags & SDF_MESH_ENTRY_ENCLOSES_FLAG) != 0u);
        entryIdentity = draw | (level << SDF_MESH_LEVEL_SHIFT);
        // A portal cut or a box wholly beyond the near plane makes hidden glass crossings inert. Selection has
        // already placed the box, so no fragment has to reconstruct it or test the plane again.
        if (!splitExit && glass && emit) {
            ViewportData view = worldView();
            float3 forward = view.forward.xyz;
            float nearest = dot(boxCenter - view.position.xyz, forward) - sdfSelectionRadius(forward, boxX, boxY, boxZ);
            if (any(sdfMeshClipPlane(record) != 0.0) || (!unboxed && nearest > worldSurfaceNearDistance(view) * 1.01 + 1.0e-3)) {
                entryIdentity = draw | (SdfMeshRelativeGlass << SDF_MESH_LEVEL_SHIFT);
            }
        }
        if (splitExit && opaqueEmit && depthLayer && encloses && !unboxed &&
            (lookFlags & SDF_MESH_SKIN_FLAG) == 0u &&
            sdfMeshDisplacementEntry(record) == SDF_FRAME_SAMPLED_NONE &&
            asfloat(sdfMeshRecordWord(record + SDF_MESH_CARRY_SCALE_WORD)) > 0.0) {
            uint pose = sdfMeshRecordWord(record + SDF_MESH_FRAME_SLOT_WORD);
            if (sdfViewPoseSlot(pose) == pose) {
                ViewportData light = worldView();
                float3 forward = light.forward.xyz;
                float3 relative = boxCenter - light.position.xyz;
                float radius = sdfSelectionRadius(forward, boxX, boxY, boxZ);
                float depth = dot(relative, forward);
                // A near-plane cut can expose a solid's back faces. Leave those draws in the two-sided list.
                float margin = 1.0e-5 * (length(relative) + radius + abs(worldNearDistance(light)) + 1.0);
                culledEntry = (depth - radius > worldNearDistance(light) + margin);
            }
        }
        sdfOcclusionEmit(entryPhase, id.x, entryIdentity, count, opaqueEmit && depthLayer && !culledEntry);
        // A closed solid wholly past the light's near plane draws in the back-face-culled entry list instead, at the same
        // slot, so its phase compacts in the same staged order.
        if (splitExit) { sdfOcclusionEmit((SDF_SHADOW_CULLED_ENTRY_PHASE + entryPhase), id.x, entryIdentity, count, culledEntry); }
        if (splitExit && step == SDF_OCCLUSION_EARLY_STEP) {
            // The final exit/peel and glass lists depend only on box selection.
            // Entry visibility (was/visible) must never remove a potential second surface.
            bool exitEmit = kept && !glass && exitLayer;
            bool glassEmit = optical && kept && glass && depthLayer;
            sdfOcclusionEmit(2u, id.x, entryIdentity, count, exitEmit && encloses);
            sdfOcclusionEmit(3u, id.x, entryIdentity, count, exitEmit && !encloses);
            if (optical) { sdfOcclusionEmit(4u, id.x, entryIdentity, count, glassEmit); }
            exitDraws = exitEmit ? 1u : 0u;
            exitVertices = exitEmit ? count : 0u;
            // Optical draws execute once, independently of the two entry phases.
            draws += glassEmit ? 1u : 0u;
            vertices += glassEmit ? count : 0u;
        }
        emit = opaqueEmit && depthLayer;
        draws += emit ? 1u : 0u;
        vertices += emit ? count : 0u;
        }
    }

    if (splitExit) {
        uint selected = WaveActiveCountBits(culledEntry);

        if (WaveIsFirstLane() && (selected != 0u)) { puckCountDetail(3u, selected, 0u, 0u, 0u, 0u); }
    }
    sdfOcclusionCount(draws, vertices);
    uint entrySum = WaveActiveSum(entryRejected);
    if (splitExit && WaveIsFirstLane()) {
        puckCountDetail(1u, entrySum, 0u, 0u, 0u, 0u);
    }
    if (splitExit && step == SDF_OCCLUSION_EARLY_STEP) {
        // Count entry and exit separately: 64 * (3 * MaxTriangles) fits a uint wave sum, twice that does not.
        // Each kept opaque draw emits exactly one exit command; glass emits once. puckAddWork carries into 64 bits.
        sdfOcclusionCount(exitDraws, exitVertices);
    }
}
