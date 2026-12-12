// The mesh pass's and the surface and views passes' reads of a residency's draw records, the look entries they name and
// the presentation's mesh region, SdfMeshRegion's raw word layouts: one record a draw (SdfMeshRecord) in the draw
// records, one entry a look's piece slot in the entries, and in the region each mesh's vertices, then its triangle
// materials, then its indices, then its members. Every offset and flag is SdfMeshRecord's (Puck.SdfVm.Model), generated
// into sdf-render.hlsli (SDF_MESH_*). The includer's interface declares the draw records, sdfMeshDraws, the entries,
// sdfMeshEntries, the region, sdfMeshRegion, the frame's dynamic transforms, sdfDynamicTransforms, and the frame's sampled
// table, sdfFrameSampled: sdf-world and sdf-mesh all do. A record's words are read through sdfMeshRecordWord, its look's
// through sdfMeshLookWord (sdf-mesh-records.hlsli), and a mesh's own words through sdfMeshWord (sdf-mesh-words.hlsli). A draw's placement passes through sdfMeshPoseOf, which poses a draw riding its frame
// slot from the slot's row and any other from the matrix its record holds. Every read of a vertex's position or normal
// passes through sdfMeshWorldPosition, sdfMeshWorldNormal or, for the previous frame, sdfMeshPreviousPosition, so every
// pass sees one surface: a skinned or displaced draw's current vertices (sdfMeshDisplaced: a height field's heights, a
// sheet's node offsets) are posed once an upload into the posed vertices (sdfMeshDeformedVertexOf, which the pose
// kernel runs), and every reader fetches them there. The includer's interface declares the pose table and the posed
// vertices, sdfMeshPoseTable and sdfMeshPosed, beside the tables above.
#ifndef SDF_MESH_HLSLI
#define SDF_MESH_HLSLI
#include "../field/sdf-quaternion.hlsli"
#include "../field/sdf-flow.hlsli"
#include "../isa/sdf-render.hlsli"
#include "sdf-mesh-records.hlsli"

// The bits below the level of detail (SDF_MESH_LEVEL_SHIFT) in the index a mesh draw call pushes: the draw.
static const uint SdfMeshDrawMask = ((1u << SDF_MESH_LEVEL_SHIFT) - 1u);
// The top bit of an indirect command's identity word marks an instanced command (sdfOcclusionCompactPhase): its low bits
// are then the word in the draws buffer where its instances' own identities stand, one a word in instance order
// (sdfMeshRasterIdentity). A draw's identity leaves the bit clear, its level segment standing well below it.
static const uint SdfMeshInstancedFlag = 0x80000000u;
// A view draws glass only at level zero. The last segment below the instancing bit denotes level zero
// accumulating from the opaque hit. Each instance keeps its own choice through compaction.
static const uint SdfMeshRelativeGlass = (SdfMeshInstancedFlag >> SDF_MESH_LEVEL_SHIFT) - 1u;
#if (SDF_MESH_LEVEL_TRIANGLE_WORDS + SDF_MESH_MOST_CLUSTERS * SDF_MESH_MOST_CLUSTER_LEVELS) >= (1u << (31u - SDF_MESH_LEVEL_SHIFT))
#error The level and cluster segments must leave one segment for glass.
#endif

// The first word of a draw's record.
uint sdfMeshRecord(uint draw) {
    return (draw * SDF_MESH_DRAW_WORDS);
}
// The first word of a draw's mesh's cluster table, after its level table (SdfMeshRecord.ClusterHeaderWords): the cluster
// count, zero for a mesh drawn whole, then the clustered level count, each cluster's box and each clustered level's runs.
uint sdfMeshClusterTable(uint record) {
    uint table = sdfMeshLookWord(record, SDF_MESH_ENTRY_LEVEL_TABLE_WORD);
    uint count = sdfMeshLookWord(record, SDF_MESH_ENTRY_LEVEL_TABLE_WORD + 1u);
    return table + 3u * (count + 1u);
}
// The word of a cluster's run (first triangle, triangle count) at a clustered level, in a cluster table of `clusters`.
uint sdfMeshClusterRun(uint clusterTable, uint clusters, uint level, uint cluster) {
    return clusterTable + SDF_MESH_CLUSTER_HEADER_WORDS + SDF_MESH_CLUSTER_BOX_WORDS * clusters + SDF_MESH_CLUSTER_RUN_WORDS * (level * clusters + cluster);
}
// The segment a counted draw's identity names from bit SDF_MESH_LEVEL_SHIFT up for a cluster at a clustered level: past
// the mesh's levels, level by level, cluster by cluster.
uint sdfMeshClusterSegment(uint levels, uint clusters, uint level, uint cluster) {
    return levels + 1u + level * clusters + cluster;
}
// The first index of the segment a draw draws: zero for its mesh's own triangles, three times a level's first triangle
// among the mesh's levelled triangles (SDF_MESH_ENTRY_LEVEL_TABLE_WORD) for a level, or a cluster's at a clustered level for a
// segment past the levels (sdfMeshClusterSegment). A draw of the segment adds it to its vertex id, which counts from zero
// on every backend, so the triangle a vertex names is the segment's.
uint sdfMeshLevelIndex(uint record, uint level) {
    if (level == 0u || level == SdfMeshRelativeGlass) { return 0u; }
    uint table = sdfMeshLookWord(record, SDF_MESH_ENTRY_LEVEL_TABLE_WORD);
    uint count = sdfMeshLookWord(record, SDF_MESH_ENTRY_LEVEL_TABLE_WORD + 1u);
    uint clusterTable = table + 3u * (count + 1u);
    uint clusters = (level > count) ? sdfMeshWord(clusterTable) : 0u;
    if (clusters == 0u) { return 3u * sdfMeshWord(table + 3u * min(level, count)); }
    uint entry = min(level - count - 1u, clusters * sdfMeshWord(clusterTable + 1u) - 1u);
    return 3u * sdfMeshWord(sdfMeshClusterRun(clusterTable, clusters, entry / clusters, entry % clusters));
}

// A hit a pass read from GPU data (a mesh or glass target's texel, a visibility record, the glass sums' front records),
// resolved through the mesh hit door (sdfMeshResolveHit): the first word of its draw's record and its triangle among the
// mesh's levelled triangles, so its indices begin at three times it. Every reader of a hit's record, indices or triangle
// material takes one, so a read that skipped the door does not compile; HLSL has no private constructor, so a kernel
// filling one by hand is review's to catch. The raster stages index the draw the selection kernel emitted and a
// triangle its own vertex ids name, and read through sdfMeshRecord and sdfMeshRasterMaterial instead.
struct SdfMeshHit {
    uint record;
    uint triangleIndex;
};

// The mesh hit door. A hit is accepted when its draw is below the frame's staged draws (passGroup.meshDraws), its look
// entry shows its mesh (sdfMeshShows: an absent or empty entry, or a record naming none, is rejected before any address
// is read), and its triangle lies among its mesh's levelled triangles: three times their count is the entry's level table
// word less its index word (SdfMeshRegion.WriteEntry), which also bounds its triangle materials. Anything else (a target
// written under other records or entries, a record past the staged extent) is a miss, never a triangle that is in bounds
// and wrong, and is counted (gpu.mesh-hits.rejected, puckCountRejectedHit).
bool sdfMeshResolveHit(uint draw, uint triangleIndex, out SdfMeshHit hit) {
    hit.record = 0u;
    hit.triangleIndex = 0u;
    if (draw < passGroup.meshDraws) {
        uint record = sdfMeshRecord(draw);
        bool shows = sdfMeshShows(record);
        uint indexWord = sdfMeshLookWord(record, SDF_MESH_ENTRY_INDEX_WORD);
        uint levelTable = sdfMeshLookWord(record, SDF_MESH_ENTRY_LEVEL_TABLE_WORD);

        if (shows && (levelTable >= indexWord) && (triangleIndex < ((levelTable - indexWord) / 3u))) {
            hit.record = record;
            hit.triangleIndex = triangleIndex;
            return true;
        }
    }
    puckCountRejectedHit();
    return false;
}

// The material a record's triangle shades with: its look's material offset by the draw's own (a copy's palette offset),
// plus the triangle's palette entry when its mesh carries one. Read only through sdfMeshMaterial (a resolved hit) and
// sdfMeshRasterMaterial (a raster stage's own draw).
int sdfMeshMaterialOf(uint record, uint triangleIndex) {
    int material = asint(sdfMeshRecordWord(record + SDF_MESH_MATERIAL_WORD)) + asint(sdfMeshLookWord(record, SDF_MESH_ENTRY_MATERIAL_WORD));

    if ((sdfMeshLookFlags(record) & SDF_MESH_MATERIALS_FLAG) != 0u) {
        material += asint(sdfMeshWord(sdfMeshLookWord(record, SDF_MESH_ENTRY_TRIANGLE_MATERIAL_WORD) + triangleIndex));
    }

    return material;
}
// The material a resolved hit shades with.
int sdfMeshMaterial(SdfMeshHit hit) {
    return sdfMeshMaterialOf(hit.record, hit.triangleIndex);
}
// The material a raster stage's triangle shades with: the draw the selection kernel emitted, and the triangle the draw's
// own vertex ids name. No other stage calls it.
int sdfMeshRasterMaterial(uint draw, uint triangleIndex) {
    return sdfMeshMaterialOf(sdfMeshRecord(draw), triangleIndex);
}
// The row this view reads a dynamic-transform slot from. A view's pose overlay (passGroup.poseOverlay: first slot, slot
// count, first overlay row; SdfPoseOverlay) reads one stamp's slots from the overlay's rows, which hold that stamp posed
// for this view alone; every other slot, and every slot of a view with no overlay (a zero count), reads its own row. A
// negative slot (SDF_TRANSFORM_SLOT_NONE) wraps far past any range and reads as itself. Every reader of a mesh vertex's
// slots (sdfMeshSkinSlotsOf, sdfMeshPoseOf, sdfMeshPreviousPoseOf) and of a hit's shading frame (sdfMeshHitFrameSlot,
// sdfMeshSurfaceNormal) goes through it. The overlay is SDF_POSE_OVERLAY: the pass block's, or the pose set's in the pose
// kernel (sdf-mesh-pose.comp.hlsl), whose fourth word is the first vertex of the set posed through it.
#ifndef SDF_POSE_OVERLAY
#define SDF_POSE_OVERLAY passGroup.poseOverlay
#endif
uint sdfViewPoseSlot(uint slot) {
    uint offset = (slot - SDF_POSE_OVERLAY.x);
    return ((offset < SDF_POSE_OVERLAY.y) ? (SDF_POSE_OVERLAY.z + offset) : slot);
}
// A draw's placement before its carry: the rows an object-space point goes through (x * basis + origin, the row-vector
// convention), and the rows an object-space normal goes through (the inverse transpose of the basis, up to a positive
// factor for a draw riding its slot, whose normals every reader normalizes).
struct SdfMeshPose {
    float3x3 basis;
    float3 origin;
    float3x3 normals;
};
// The pose a slot's row places a draw riding it in, at the draw's scale: the scale first, then the row's orientation
// and position, as SdfMeshBox.Ridden places its box on the host. The orientation is read as the row holds it, so an
// unset one is the identity.
SdfMeshPose sdfMeshPoseOfRow(float4 position, float4 orientation, float scale) {
    float3 x = rotatePointByQuaternion(float3(1.0, 0.0, 0.0), orientation);
    float3 y = rotatePointByQuaternion(float3(0.0, 1.0, 0.0), orientation);
    float3 z = rotatePointByQuaternion(float3(0.0, 0.0, 1.0), orientation);
    SdfMeshPose pose;
    pose.basis = float3x3(x * scale, y * scale, z * scale);
    pose.origin = position.xyz;
    pose.normals = float3x3(x, y, z);
    return pose;
}
// The pose an affine matrix's rows place a draw in, normals going through the inverse transpose of its basis, the
// cofactor rows over the determinant; a singular basis, which draws no area, carries normals by itself.
SdfMeshPose sdfMeshPoseOfRows(float3 r0, float3 r1, float3 r2, float3 origin) {
    SdfMeshPose pose;
    pose.basis = float3x3(r0, r1, r2);
    pose.origin = origin;
    float3 c0 = cross(r1, r2);
    float3 c1 = cross(r2, r0);
    float3 c2 = cross(r0, r1);
    float determinant = dot(r0, c0);
    if (determinant != 0.0) {
        pose.normals = float3x3(c0, c1, c2) * (1.0 / determinant);
    } else {
        pose.normals = pose.basis;
    }
    return pose;
}
// Three of a pose word table's words as a float3, from `word`.
float3 sdfMeshPoseRow(uint word) {
    return asfloat(uint3(sdfMeshRecordWord(word), sdfMeshRecordWord(word + 1u), sdfMeshRecordWord(word + 2u)));
}
// A draw's pose in this view. A draw riding its frame slot (SDF_MESH_FRAME_SLOT_WORD at or above zero) is posed by the
// row the view reads the slot from (sdfViewPoseSlot) at the scale its record holds (SDF_MESH_SCALE_WORD), so it moves
// as its slot's row moves and its record never does; any other by the affine matrix its pose words hold, read from the
// record alone.
SdfMeshPose sdfMeshPoseOf(uint record) {
    int slot = asint(sdfMeshRecordWord(record + SDF_MESH_FRAME_SLOT_WORD));
    if (slot != SDF_TRANSFORM_SLOT_NONE) {
        uint shown = sdfViewPoseSlot((uint)slot);
        return sdfMeshPoseOfRow(SDF_CHECKED(sdfDynamicTransforms, (3u * shown), SdfGlassSiteTransforms), SDF_CHECKED(sdfDynamicTransforms, ((3u * shown) + 1u), SdfGlassSiteTransforms),
            asfloat(sdfMeshRecordWord(record + SDF_MESH_SCALE_WORD)));
    }
    return sdfMeshPoseOfRows(sdfMeshPoseRow(record), sdfMeshPoseRow(record + 3u), sdfMeshPoseRow(record + 6u), sdfMeshPoseRow(record + 9u));
}
// The uniform scale a pose takes an object-space length by: its basis's first row's length.
float sdfMeshPoseScale(SdfMeshPose pose) {
    return length(pose.basis[0]);
}
// The dynamic-transform slot whose row a resolved hit's draw shades in this view (sdfViewPoseSlot), or
// SDF_TRANSFORM_SLOT_NONE.
int sdfMeshHitFrameSlot(SdfMeshHit hit) {
    return asint(sdfViewPoseSlot(sdfMeshRecordWord(hit.record + SDF_MESH_FRAME_SLOT_WORD)));
}
// The vertex a draw's index `k` names.
uint sdfMeshIndexAt(uint record, uint k) {
    return sdfMeshWord(sdfMeshLookWord(record, SDF_MESH_ENTRY_INDEX_WORD) + k);
}
// The word a draw's mesh's vertex section starts at (sdfMeshVertexPosition, sdfMeshVertexNormal).
uint sdfMeshVertexSection(uint record) {
    return sdfMeshLookWord(record, SDF_MESH_ENTRY_VERTEX_WORD);
}
// Whether a draw's look's mesh has members (SDF_MESH_SKIN_FLAG): its vertices ride slots of their own.
bool sdfMeshSkinned(uint record) {
    return ((sdfMeshLookFlags(record) & SDF_MESH_SKIN_FLAG) != 0u);
}
// The first of a skinned vertex's SDF_MESH_SKIN_VERTEX_WORDS words (SdfMeshRecord.SkinVertexWords): its first member,
// then its second member and share, its gradient's X and Y, and its gradient's Z (SdfMeshInfluence).
uint sdfMeshInfluenceWord(uint record, uint vertex) {
    uint skin = sdfMeshLookWord(record, SDF_MESH_ENTRY_SKIN_WORD);
    return skin + 1u + SDF_MESH_MEMBER_WORDS * sdfMeshWord(skin) + SDF_MESH_SKIN_VERTEX_WORDS * vertex;
}
// The first word of the member at `index` of a skinned draw (its slot offset, then its baked position and orientation),
// or zero for the root sentinel, which rides the draw's matrix.
uint sdfMeshMemberEntryOf(uint record, uint index) {
    uint skin = sdfMeshLookWord(record, SDF_MESH_ENTRY_SKIN_WORD);
    return index == 255u ? 0u : skin + 1u + SDF_MESH_MEMBER_WORDS * index;
}
// The member a draw's vertex rides first, or zero for a vertex that rides the draw's matrix: a baked group's shape on a
// slot of its own moves its vertices as that slot moves, from where it stood when the mesh was baked (SdfMesh.Members).
// A vertex wholly one owner's rides that owner first with no share (SdfMeshSkinTuple.Of).
uint sdfMeshMemberEntry(uint record, uint vertex) {
    if (!sdfMeshSkinned(record)) {
        return 0u;
    }
    return sdfMeshMemberEntryOf(record, sdfMeshWord(sdfMeshInfluenceWord(record, vertex)));
}
// The slot a member rides: the draw's frame slot plus the member's offset.
uint sdfMeshMemberSlot(uint record, uint entry) {
    return (uint)(asint(sdfMeshRecordWord(record + SDF_MESH_FRAME_SLOT_WORD)) + asint(sdfMeshWord(entry)));
}
// A direction in a draw's object space, under its pose's basis without the translation (v * M, the row-vector
// convention).
float3 sdfMeshWorldDirection(uint record, float3 v) {
    return mul(v, sdfMeshPoseOf(record).basis);
}
// The object position of the vertex a draw's index `k` names.
float3 sdfMeshObjectPosition(uint record, uint k) {
    return sdfMeshVertexPosition(sdfMeshVertexSection(record), sdfMeshIndexAt(record, k));
}
bool sdfMeshBends(uint record) {
    return (sdfMeshRecordWord(record + SDF_MESH_FLAGS_WORD) & SDF_MESH_BEND_FLAG) != 0u;
}
SdfMaterialFlow sdfMeshBendFlow(uint record) {
    return sdfMaterialFlowLoad(asint(sdfMeshRecordWord(record + SDF_MESH_BEND_WORD)));
}
// A smooth lateral shear about the copy's root. Its only nonidentity Jacobian column is the local Y column.
// The two normalized basis projections, and a weight bounded by one, keep the shift within the authored distance
// on each local horizontal axis (SdfMeshBox.TryOfObject). Sample before the carry so the image of a copy bends with it.
struct SdfMeshBendPose {
    precise float2 reach;
    float height;
};
// The share of its authored distance a bent draw's flow can reach under `worldLanes`: the flow's lane times its strength
// (coverage) lane, zero for a calm flow, a flow of no scale or a bend of no height, all of which leave the draw at rest.
float sdfMeshBendStrength(uint record, SdfMaterialFlow flow, float4 worldLanes) {
    uint lane = flow.control & SDF_FLOW_LANE_MASK;
    uint strengthLane = (flow.control >> SDF_FLOW_COVERAGE_LANE_SHIFT) & SDF_FLOW_LANE_MASK;
    float strength = saturate(abs(sdfFlowWorldLane(worldLanes, lane))) * saturate(sdfFlowWorldLane(worldLanes, strengthLane));
    bool shaped = (asfloat(sdfMeshRecordWord(record + SDF_MESH_BEND_WORD + 1u)) > 0.0) && (sdfFlowScale(flow, worldLanes) > 0.0);
    return shaped ? strength : 0.0;
}
SdfMeshBendPose sdfMeshBendOf(uint record, SdfMeshPose pose, float clock, float4 worldLanes) {
    SdfMeshBendPose bend;
    bend.reach = 0.0;
    bend.height = asfloat(sdfMeshRecordWord(record + SDF_MESH_BEND_WORD + 1u));
    SdfMaterialFlow flow = sdfMeshBendFlow(record);
    float strength = sdfMeshBendStrength(record, flow, worldLanes);
    if (strength <= 0.0) return bend;
    float scale = sdfFlowScale(flow, worldLanes);
    float3 velocity;
    float gust = saturate(0.5 + 0.5 * sdfRootFlowPattern(flow, pose.origin, scale, clock, worldLanes, velocity).x);
    float3 direction = velocity * rsqrt(max(dot(velocity, velocity), 1.0e-12));
    float2 projected = clamp(float2(dot(direction, normalize(pose.basis[0])), dot(direction, normalize(pose.basis[2]))), -1.0, 1.0);
    float distance = asfloat(sdfMeshRecordWord(record + SDF_MESH_BEND_WORD + 2u));
    bend.reach = projected * (distance * (gust * strength));
    return bend;
}
// A bend at rest (no reach) leaves the vertex as it is, which also keeps a bend of no height from dividing by it. The
// sheared normal is the shear's inverse transpose of the rest normal, made unit again so corners interpolate evenly; at
// and below the root and at full height the shear has no slope, so the normal stays bit for bit the rest normal there.
void sdfMeshBendVertex(SdfMeshBendPose bend, inout float3 local, inout float3 normal) {
    if (all(bend.reach == 0.0)) return;
    float weight = saturate(local.y / bend.height);
    local.xz += bend.reach * (weight * weight * (3.0 - 2.0 * weight));
    if ((weight > 0.0) && (weight < 1.0)) {
        normal.y -= dot(normal.xz, bend.reach) * (6.0 * weight * (1.0 - weight) / bend.height);
        normal *= rsqrt(max(dot(normal, normal), 1.0e-20));
    }
}
float3 sdfMeshTriangleRestPoint(SdfMeshHit hit, float3 weights) {
    uint first = 3u * hit.triangleIndex;
    return weights.x * sdfMeshObjectPosition(hit.record, first)
        + weights.y * sdfMeshObjectPosition(hit.record, first + 1u)
        + weights.z * sdfMeshObjectPosition(hit.record, first + 2u);
}
// A world direction under the draw's carry rotation (SDF_MESH_CARRY_ROTATION_WORD).
float3 sdfMeshCarryDirection(uint record, float3 v) {
    uint word = (record + SDF_MESH_CARRY_ROTATION_WORD);

    return rotatePointByQuaternion(v, asfloat(uint4(sdfMeshRecordWord(word), sdfMeshRecordWord(word + 1u), sdfMeshRecordWord(word + 2u), sdfMeshRecordWord(word + 3u))));
}
// A world point under the draw's carry: its rotation, its scale (SDF_MESH_CARRY_SCALE_WORD), then its translation
// (SDF_MESH_CARRY_TRANSLATION_WORD). The carry is the last step of every world position the draw resolves, so a copy of a
// body drawn through a portal pair is the body, moved and scaled through the pair.
float3 sdfMeshCarryPoint(uint record, float3 p) {
    uint word = (record + SDF_MESH_CARRY_TRANSLATION_WORD);

    return ((sdfMeshCarryDirection(record, p) * asfloat(sdfMeshRecordWord(record + SDF_MESH_CARRY_SCALE_WORD))) + asfloat(uint3(sdfMeshRecordWord(word), sdfMeshRecordWord(word + 1u), sdfMeshRecordWord(word + 2u))));
}
// A world point in a draw's object space, the frame its mesh's vertices lie in: the carry undone, then the pose
// (sdfMeshCarryPoint over sdfMeshPoseOf, inverted). A pose's normal rows are its basis's inverse transpose up to one
// factor, their first row's dot with the basis's first (one for a matrix's rows, the scale for a slot row's), so the
// rows over that factor invert the basis.
float3 sdfMeshObjectPoint(uint record, float3 p) {
    SdfMeshPose pose = sdfMeshPoseOf(record);
    uint translation = (record + SDF_MESH_CARRY_TRANSLATION_WORD);
    uint rotation = (record + SDF_MESH_CARRY_ROTATION_WORD);
    float carryScale = asfloat(sdfMeshRecordWord(record + SDF_MESH_CARRY_SCALE_WORD));
    float3 carried = (p - asfloat(uint3(sdfMeshRecordWord(translation), sdfMeshRecordWord(translation + 1u), sdfMeshRecordWord(translation + 2u))));
    float3 posed = (rotatePointByInverseQuaternion((carried / ((carryScale != 0.0) ? carryScale : 1.0)),
        asfloat(uint4(sdfMeshRecordWord(rotation), sdfMeshRecordWord(rotation + 1u), sdfMeshRecordWord(rotation + 2u), sdfMeshRecordWord(rotation + 3u)))) - pose.origin);
    float unit = dot(pose.normals[0], pose.basis[0]);

    return (mul(pose.normals, posed) / ((unit != 0.0) ? unit : 1.0));
}
// A world point's signed distance from the draw's clip plane (SDF_MESH_CLIP_PLANE_WORD): negative where the draw is not
// drawn, zero everywhere for a draw that clips nothing. The mesh and shadow vertex stages hand it on as SV_ClipDistance0.
float4 sdfMeshClipPlane(uint record) {
    uint word = (record + SDF_MESH_CLIP_PLANE_WORD);
    return asfloat(uint4(sdfMeshRecordWord(word), sdfMeshRecordWord(word + 1u), sdfMeshRecordWord(word + 2u), sdfMeshRecordWord(word + 3u)));
}
float sdfMeshClipDistance(uint record, float3 world) {
    float4 plane = sdfMeshClipPlane(record);

    return (dot(plane.xyz, world) + plane.w);
}
// The frame's sampled-table entry of the heights a draw is displaced by (SdfFrameSampled), or SDF_FRAME_SAMPLED_NONE
// for a draw drawn as it was baked.
uint sdfMeshDisplacementEntry(uint record) {
    uint handle = sdfMeshRecordWord(record + SDF_MESH_DISPLACEMENT_WORD);

    return ((handle == SDF_FRAME_SAMPLED_NONE) ? SDF_FRAME_SAMPLED_NONE : SDF_CHECKED(sdfFrameSampled, (SDF_FRAME_SAMPLED_TABLE_HEADER_WORDS + handle), SdfGlassSiteFrameSampled));
}
// A height field's height above its origin at a point's x and z, and its gradient along x and z, in world units: the
// bilinear height over the four nearest column centres, the frame's heights or the previous frame's, weighed over the
// raised columns alone (height above zero) so a level holds to the edge of the raised columns; the point's own column's
// height, with no slope, where none of the four is raised. Columns past the lattice's edge read its edge's.
float sdfMeshHeightAt(uint entry, bool previous, float2 point2, out float2 gradient) {
    uint width = sdfFrameSampled[(entry + 1u)];
    uint depth = sdfFrameSampled[(entry + 2u)];
    float2 origin = asfloat(uint2(sdfFrameSampled[(entry + 3u)], sdfFrameSampled[(entry + 5u)]));
    float cell = asfloat(sdfFrameSampled[(entry + 6u)]);
    uint values = ((entry + SDF_FRAME_SAMPLED_HEADER_WORDS) + (previous ? (width * depth) : 0u));
    float2 grid = (((point2 - origin) / cell) - 0.5);
    float2 corner = floor(grid);
    float2 f = (grid - corner);
    int2 low = int2(corner);
    uint2 last = uint2((width - 1u), (depth - 1u));
    uint2 c0 = uint2(clamp(low, int2(0, 0), int2(last)));
    uint2 c1 = uint2(clamp((low + int2(1, 1)), int2(0, 0), int2(last)));
    float h00 = asfloat(sdfFrameSampled[((values + (c0.y * width)) + c0.x)]);
    float h10 = asfloat(sdfFrameSampled[((values + (c0.y * width)) + c1.x)]);
    float h01 = asfloat(sdfFrameSampled[((values + (c1.y * width)) + c0.x)]);
    float h11 = asfloat(sdfFrameSampled[((values + (c1.y * width)) + c1.x)]);
    float4 raised = float4((h00 > 0.0), (h10 > 0.0), (h01 > 0.0), (h11 > 0.0));
    float4 weights = (float4(((1.0 - f.x) * (1.0 - f.y)), (f.x * (1.0 - f.y)), ((1.0 - f.x) * f.y), (f.x * f.y)) * raised);
    float4 weightsX = (float4(-(1.0 - f.y), (1.0 - f.y), -f.y, f.y) * raised);
    float4 weightsZ = (float4(-(1.0 - f.x), -f.x, (1.0 - f.x), f.x) * raised);
    float4 heights = float4(h00, h10, h01, h11);
    float total = dot(weights, float4(1.0, 1.0, 1.0, 1.0));

    gradient = float2(0.0, 0.0);
    if (total <= 0.0) {
        uint2 own = uint2(clamp(int2(round(grid)), int2(0, 0), int2(last)));

        return max(asfloat(sdfFrameSampled[((values + (own.y * width)) + own.x)]), 0.0);
    }

    float sum = dot(weights, heights);
    float height = (sum / total);

    gradient = float2(
        ((dot(weightsX, heights) - (height * dot(weightsX, float4(1.0, 1.0, 1.0, 1.0)))) / total),
        ((dot(weightsZ, heights) - (height * dot(weightsZ, float4(1.0, 1.0, 1.0, 1.0)))) / total)
    ) / cell;

    return height;
}
// A height field's draw's object-space point displaced by its heights (SdfHeightField), and the normal there carried
// through the displacement: the reference was baked with every raised column's top SDF_HEIGHT_FIELD_REFERENCE_CELLS
// cells above the origin and its base a cell below it. The top band, from a cell under the reference top up, which holds
// the top face and its edge rounding, rises by the height less the reference; the band below scales from the base, so
// walls stay vertical. A normal goes through the map's inverse transpose (its parts along x and z tilted by the map's
// slope), which on the top face is the height's gradient.
float3 sdfMeshHeightDisplaced(uint entry, float3 p, bool previous, inout float3 normal) {
    float originY = asfloat(sdfFrameSampled[(entry + 4u)]);
    float cell = asfloat(sdfFrameSampled[(entry + 6u)]);
    float reference = (SDF_HEIGHT_FIELD_REFERENCE_CELLS * cell);
    float base = (originY - cell);
    float split = ((originY + reference) - cell);
    float2 gradient;
    float height = sdfMeshHeightAt(entry, previous, p.xz, gradient);
    float slopeY = 1.0;
    float2 slopeXZ = gradient;

    if (p.y >= split) {
        p.y += (height - reference);
    } else {
        float along = ((p.y - base) / reference);

        slopeY = (height / reference);
        slopeXZ = (gradient * along);
        p.y = (base + (along * height));
    }
    normal = float3(((normal.x * slopeY) - (normal.y * slopeXZ.x)), normal.y, ((normal.z * slopeY) - (normal.y * slopeXZ.y)));

    return p;
}
// A sheet's draw's object-space point moved by its nodes' offsets (SdfSheetDisplacement): the point's grid place, in node
// units, is its offset from the origin dotted with the two gradients the header carries, clamped onto the grid; it moves
// by the bilinear blend of its cell's four node offsets (three floats a node, row by row, this frame's or the previous
// frame's). The normal goes through the map's first-order inverse transpose, n - gradS (dO/ds . n) - gradT (dO/dt . n),
// with no slope along an axis the point was clamped on.
float3 sdfMeshSheetDisplaced(uint entry, float3 p, bool previous, inout float3 normal) {
    uint columns = sdfFrameSampled[(entry + 1u)];
    uint rows = sdfFrameSampled[(entry + 2u)];
    float3 origin = asfloat(uint3(sdfFrameSampled[(entry + 3u)], sdfFrameSampled[(entry + 4u)], sdfFrameSampled[(entry + 5u)]));
    float3 gradS = asfloat(uint3(sdfFrameSampled[(entry + 7u)], sdfFrameSampled[(entry + 8u)], sdfFrameSampled[(entry + 9u)]));
    float3 gradT = asfloat(uint3(sdfFrameSampled[(entry + 10u)], sdfFrameSampled[(entry + 11u)], sdfFrameSampled[(entry + 12u)]));
    uint values = ((entry + SDF_FRAME_SAMPLED_HEADER_WORDS) + (previous ? (3u * columns * rows) : 0u));
    float2 last = float2(float(columns - 1u), float(rows - 1u));
    float2 raw = float2(dot((p - origin), gradS), dot((p - origin), gradT));
    float2 grid = clamp(raw, float2(0.0, 0.0), last);
    float2 inside = float2(((raw.x == grid.x) ? 1.0 : 0.0), ((raw.y == grid.y) ? 1.0 : 0.0));
    uint2 corner = uint2(min(floor(grid), (last - float2(1.0, 1.0))));
    float2 f = (grid - float2(corner));
    uint n00 = (values + (3u * ((corner.y * columns) + corner.x)));
    uint n10 = (n00 + 3u);
    uint n01 = (n00 + (3u * columns));
    uint n11 = (n01 + 3u);
    float3 o00 = asfloat(uint3(sdfFrameSampled[n00], sdfFrameSampled[(n00 + 1u)], sdfFrameSampled[(n00 + 2u)]));
    float3 o10 = asfloat(uint3(sdfFrameSampled[n10], sdfFrameSampled[(n10 + 1u)], sdfFrameSampled[(n10 + 2u)]));
    float3 o01 = asfloat(uint3(sdfFrameSampled[n01], sdfFrameSampled[(n01 + 1u)], sdfFrameSampled[(n01 + 2u)]));
    float3 o11 = asfloat(uint3(sdfFrameSampled[n11], sdfFrameSampled[(n11 + 1u)], sdfFrameSampled[(n11 + 2u)]));
    float3 bottom = lerp(o00, o10, f.x);
    float3 top = lerp(o01, o11, f.x);
    float3 alongS = (lerp((o10 - o00), (o11 - o01), f.y) * inside.x);
    float3 alongT = ((top - bottom) * inside.y);

    normal = ((normal - (gradS * dot(alongS, normal))) - (gradT * dot(alongT, normal)));

    return (p + lerp(bottom, top, f.y));
}
// A displaced draw's object-space point and normal, through whichever kind of displacement its entry names; a draw that
// is not displaced returns the point and normal as they are.
float3 sdfMeshDisplaced(uint record, float3 p, bool previous, inout float3 normal) {
    uint entry = sdfMeshDisplacementEntry(record);

    if (entry == SDF_FRAME_SAMPLED_NONE) { return p; }
    if (sdfFrameSampled[entry] == SDF_DISPLACEMENT_SHEET) { return sdfMeshSheetDisplaced(entry, p, previous, normal); }

    return sdfMeshHeightDisplaced(entry, p, previous, normal);
}
#include "sdf-mesh-skin.hlsli"
// A draw's object-space point and normal under its pose in this view (sdfMeshPoseOf: its basis and origin, the normal
// through its normal rows), then its portal carry.
void sdfMeshPlaced(uint record, SdfMeshPose pose, float3 object, float3 objectNormal, out float3 position, out float3 normal) {
    position = sdfMeshCarryPoint(record, mul(object, pose.basis) + pose.origin);
    normal = sdfMeshCarryDirection(record, mul(objectNormal, pose.normals));
}
// The position a pass thins thinned draws from (SdfWorldPackage's thinViewer): the view's own position with w one in a
// pass that draws or reconstructs what a camera view shows, so the raster stage, the surface it reconstructs, its
// reprojection and its occlusion thin alike; w zero in a pass that reads the world whole (a shadow cascade).
#ifndef SDF_THIN_VIEWER
#define SDF_THIN_VIEWER passGroup.thinViewer
#endif
// The share of its own size a thinned draw (SDF_MESH_THIN_FLAG; SdfMeshThin) stands at seen from `viewer` (w one; a w of
// zero, or a draw that is not thinned, stands whole), measured at its root, the origin its pose places. Its life in the
// band is the stretch where its rank lies below the share of the band still ahead of it, from the near edge (whole)
// to the distance where the two meet (gone), so a lower rank stands farther out; over the last `shrink` of that life it
// shrinks smoothly to nothing, so no copy appears or vanishes at more than nothing. Zero past the far edge.
struct SdfMeshThinning {
    precise float3 root;
    float rank;
    float shrink;
    float nearEdge;
    float farEdge;
};
SdfMeshThinning sdfMeshThinningOf(uint record) {
    uint shares = sdfMeshRecordWord(record + SDF_MESH_THIN_WORD);
    uint band = sdfMeshRecordWord(record + SDF_MESH_THIN_WORD + 1u);
    SdfMeshThinning thinning;

    thinning.rank = (float(shares & 0xFFFFu) / 65535.0);
    thinning.shrink = (float(shares >> 16u) / 65535.0);
    thinning.nearEdge = f16tof32(band & 0xFFFFu);
    thinning.farEdge = f16tof32(band >> 16u);
    thinning.root = sdfMeshCarryPoint(record, sdfMeshPoseOf(record).origin);
    return thinning;
}
precise float sdfMeshThinScaleAt(SdfMeshThinning thinning, float3 viewer) {
    float along = saturate((distance(viewer, thinning.root) - thinning.nearEdge) / max((thinning.farEdge - thinning.nearEdge), 1.0e-6));
    float life = (((1.0 - along) - thinning.rank) / max((1.0 - thinning.rank), 1.0e-6));

    if (life <= 0.0) {
        return 0.0;
    }
    return ((thinning.shrink > 0.0) ? smoothstep(0.0, thinning.shrink, life) : 1.0);
}
float sdfMeshThinScale(uint record, float4 viewer) {
    if (or((viewer.w == 0.0), ((sdfMeshRecordWord(record + SDF_MESH_FLAGS_WORD) & SDF_MESH_THIN_FLAG) == 0u))) {
        return 1.0;
    }
    return sdfMeshThinScaleAt(sdfMeshThinningOf(record), viewer.xyz);
}
// Both camera distances are from the current root, even when the draw's pose changed.
bool sdfMeshThinSizeChanged(uint record, float4 viewer, float3 previousViewer) {
    if (or((viewer.w == 0.0), ((sdfMeshRecordWord(record + SDF_MESH_FLAGS_WORD) & SDF_MESH_THIN_FLAG) == 0u))) {
        return false;
    }
    SdfMeshThinning thinning = sdfMeshThinningOf(record);

    return (sdfMeshThinScaleAt(thinning, viewer.xyz) != sdfMeshThinScaleAt(thinning, previousViewer));
}
// The world position and normal of a draw's vertex `vertex` as the pose kernel poses it (sdf-mesh-pose.comp.hlsl):
// displaced by a height field's heights (sdfMeshDisplaced), skinned under its members' slots in this frame
// (sdfMeshSkinCurrent), then placed (sdfMeshPlaced). The normal is meaningful only for a mesh that carries normals.
void sdfMeshDeformedVertexOf(uint record, uint vertex, out float3 position, out float3 normal) {
    SdfMeshPose pose = sdfMeshPoseOf(record);
    uint section = sdfMeshVertexSection(record);
    normal = sdfMeshVertexNormal(section, vertex);
    float3 object = sdfMeshDisplaced(record, sdfMeshVertexPosition(section, vertex), false, normal);
    object = sdfMeshSkinCurrent(record, vertex, object, normal, sdfMeshPoseScale(pose));
    sdfMeshPlaced(record, pose, object, normal, position, normal);
}
// The first of a draw's vertices in a pose set of the posed vertices, a bent draw's lean's place with
// SDF_MESH_POSED_BEND set, or SDF_MESH_UNPOSED for a rigid draw (SdfMeshPosed's pose table, one word a staged draw).
uint sdfMeshPosedFirst(uint record) {
    return sdfMeshPoseTable[record / SDF_MESH_DRAW_WORDS];
}
// Whether a pose table word names a bent draw's lean. A bent draw whose lean is not posed (its mesh not yet landed, so it
// draws nothing) reads SDF_MESH_UNPOSED and stands rigid.
bool sdfMeshPosedBends(uint word) {
    return ((word & SDF_MESH_POSED_BEND) != 0u) && (word != SDF_MESH_UNPOSED);
}
uint sdfMeshPosedElement(uint place) {
    return (SDF_MESH_POSED_HEADER_PAIRS + (2u * place));
}
uint sdfMeshPosedBendElement(uint word) {
    return sdfMeshPosedElement(SDF_POSE_OVERLAY.w + (word & ~SDF_MESH_POSED_BEND));
}
// A bent draw's lean this frame, which the pose kernel sampled once at its root into this view's pose set, and the
// height its bend reaches full weight at.
SdfMeshBendPose sdfMeshPosedBend(uint record, uint word) {
    SdfMeshBendPose bend;
    bend.reach = asfloat(sdfMeshPosed[sdfMeshPosedBendElement(word)]);
    bend.height = asfloat(sdfMeshRecordWord(record + SDF_MESH_BEND_WORD + 1u));
    return bend;
}
// The world position and normal of a draw's vertex `vertex` (sdfMeshWorldVertex takes an index `k` and reads the vertex
// it names), as sdfMeshDeformedVertexOf answers: a posed draw's (a skin or a displacement) is fetched from the posed
// vertices this view's pose set holds (SDF_POSE_OVERLAY.w), which the frame's upload posed through this view's overlay;
// a rigid draw's is placed here.
void sdfMeshWorldVertexOf(uint record, uint vertex, out float3 position, out float3 normal) {
    uint first = sdfMeshPosedFirst(record);

    if ((first & SDF_MESH_POSED_BEND) == 0u) {
        uint element = sdfMeshPosedElement((SDF_POSE_OVERLAY.w + first) + vertex);
        uint2 low = sdfMeshPosed[element];
        uint2 high = sdfMeshPosed[element + 1u];

        position = asfloat(uint3(low, high.x));
        normal = sdfOctUnpackSigned16(high.y, SDF_MESH_VERTEX_NORMAL_SCALE);
        return;
    }

    uint section = sdfMeshVertexSection(record);
    SdfMeshPose pose = sdfMeshPoseOf(record);
    float3 local = (sdfMeshVertexPosition(section, vertex) * sdfMeshThinScale(record, SDF_THIN_VIEWER));
    float3 restNormal = sdfMeshVertexNormal(section, vertex);
    [branch]
    if (sdfMeshPosedBends(first) && (local.y > 0.0)) {
        sdfMeshBendVertex(sdfMeshPosedBend(record, first), local, restNormal);
    }
    sdfMeshPlaced(record, pose, local, restNormal, position, normal);
}
void sdfMeshWorldVertex(uint record, uint k, out float3 position, out float3 normal) {
    sdfMeshWorldVertexOf(record, sdfMeshIndexAt(record, k), position, normal);
}
// The world position of a draw's vertex `vertex`, as an indexed raster draw's vertex stage reads it by its vertex id.
float3 sdfMeshWorldPositionOf(uint record, uint vertex) {
    float3 position, normal;
    sdfMeshWorldVertexOf(record, vertex, position, normal);
    return position;
}
float3 sdfMeshWorldPosition(uint record, uint k) {
    return sdfMeshWorldPositionOf(record, sdfMeshIndexAt(record, k));
}
float3 sdfMeshWorldNormal(uint record, uint k) {
    float3 position, normal;
    sdfMeshWorldVertex(record, k, position, normal);
    return normal;
}
// A bent draw's corner at its thinned size `thin` (sdfMeshThinScale), then leaning by `bend`, as sdfMeshWorldVertexOf
// places a vertex.
void sdfMeshBentCorner(uint record, uint index, SdfMeshPose pose, SdfMeshBendPose bend, float thin, out float3 position, out float3 normal) {
    uint section = sdfMeshVertexSection(record);
    uint vertex = sdfMeshIndexAt(record, index);
    float3 local = (sdfMeshVertexPosition(section, vertex) * thin);
    float3 restNormal = sdfMeshVertexNormal(section, vertex);
    sdfMeshBendVertex(bend, local, restNormal);
    sdfMeshPlaced(record, pose, local, restNormal, position, normal);
}
void sdfMeshBentTriangleBy(uint record, uint first, SdfMeshPose pose, SdfMeshBendPose bend, float thin,
    out float3 a, out float3 b, out float3 c, out float3 na, out float3 nb, out float3 nc) {
    sdfMeshBentCorner(record, first, pose, bend, thin, a, na);
    sdfMeshBentCorner(record, first + 1u, pose, bend, thin, b, nb);
    sdfMeshBentCorner(record, first + 2u, pose, bend, thin, c, nc);
}
// A placed draw's corner at its thinned size `thin`, as sdfMeshWorldVertexOf places a vertex that does not bend.
void sdfMeshPlacedCorner(uint record, uint section, uint index, SdfMeshPose pose, float thin, out float3 position, out float3 normal) {
    uint vertex = sdfMeshIndexAt(record, index);

    sdfMeshPlaced(record, pose, (sdfMeshVertexPosition(section, vertex) * thin), sdfMeshVertexNormal(section, vertex), position, normal);
}
// Surface reconstruction and reprojection read a draw's pose, thinning and posed lean once for the whole triangle, rather
// than once a corner as sdfMeshWorldVertex does.
void sdfMeshWorldTriangle(uint record, uint first, out float3 a, out float3 b, out float3 c,
    out float3 na, out float3 nb, out float3 nc) {
    uint word = sdfMeshPosedFirst(record);
    [branch]
    if (sdfMeshPosedBends(word)) {
        sdfMeshBentTriangleBy(record, first, sdfMeshPoseOf(record), sdfMeshPosedBend(record, word), sdfMeshThinScale(record, SDF_THIN_VIEWER),
            a, b, c, na, nb, nc);
    } else if ((word & SDF_MESH_POSED_BEND) != 0u) {
        SdfMeshPose pose = sdfMeshPoseOf(record);
        float thin = sdfMeshThinScale(record, SDF_THIN_VIEWER);
        uint section = sdfMeshVertexSection(record);

        sdfMeshPlacedCorner(record, section, first, pose, thin, a, na);
        sdfMeshPlacedCorner(record, section, (first + 1u), pose, thin, b, nb);
        sdfMeshPlacedCorner(record, section, (first + 2u), pose, thin, c, nc);
    } else {
        sdfMeshWorldVertex(record, first, a, na);
        sdfMeshWorldVertex(record, first + 1u, b, nb);
        sdfMeshWorldVertex(record, first + 2u, c, nc);
    }
}
// The barycentric weights of a point on the triangle (a, b, c), in that order, or false for a triangle with no area.
bool sdfMeshBarycentric(float3 a, float3 b, float3 c, float3 p, out float3 weights) {
    float3 ab = (b - a);
    float3 ac = (c - a);
    float3 ap = (p - a);
    float d00 = dot(ab, ab);
    float d01 = dot(ab, ac);
    float d11 = dot(ac, ac);
    float d20 = dot(ap, ab);
    float d21 = dot(ap, ac);
    float denominator = ((d00 * d11) - (d01 * d01));

    weights = float3((1.0 / 3.0), (1.0 / 3.0), (1.0 / 3.0));

    if (abs(denominator) <= 1.0e-20) {
        return false;
    }

    float v = (((d11 * d20) - (d01 * d21)) / denominator);
    float w = (((d00 * d21) - (d01 * d20)) / denominator);

    weights = float3(((1.0 - v) - w), v, w);

    return true;
}
// A surface normal of a triangle whose face is `face`, turned to face a camera looking along `rayDirection`. The opaque
// pass culls back faces (an authored mesh carries both windings), so the triangle it draws looks at the camera; when a
// ray meets the triangle's back all the same (the glass and shadow passes cull nothing) the normal is turned toward the
// camera. A normal that still leans away from the ray (an
// interpolated or sampled normal tilted past a grazing ray) is clamped to face the camera, by removing the part of it
// along the ray and a sliver more.
float3 sdfMeshFaceCamera(float3 normal, float3 face, float3 rayDirection) {
    normal = normalize(normal);
    normal = ((dot(normal, face) < 0.0) ? -normal : normal);
    normal = ((dot(face, rayDirection) > 0.0) ? -normal : normal);

    float along = dot(normal, rayDirection);

    return ((along > 0.0) ? normalize(normal - (rayDirection * (along + 1.0e-3))) : normal);
}
// Half the surface divergence of the interpolated unit normal. The barycentric gradients are in world units, so
// a sphere of radius r reports 1/r, a flat plate zero, and a cavity negative curvature. Derive this from the baked
// triangle's normals, before facing them toward the camera: no field query or neighbouring screen pixel is needed.
float sdfMeshMeanCurvature(float3 a, float3 b, float3 c, float3 na, float3 nb, float3 nc, float3 weights) {
    float3 ab = b - a;
    float3 ac = c - a;
    float d00 = dot(ab, ab);
    float d01 = dot(ab, ac);
    float d11 = dot(ac, ac);
    float determinant = d00 * d11 - d01 * d01;
    if (determinant <= max(1.0e-20, d00 * d11 * 1.0e-6)) return 0.0;

    na *= rsqrt(max(dot(na, na), 1.0e-20));
    nb *= rsqrt(max(dot(nb, nb), 1.0e-20));
    nc *= rsqrt(max(dot(nc, nc), 1.0e-20));
    float3 n = weights.x * na + weights.y * nb + weights.z * nc;
    float lengthSquared = dot(n, n);
    if (lengthSquared <= 1.0e-12) return 0.0;

    float inverseLength = rsqrt(lengthSquared);
    n *= inverseLength;
    float3 gradientB = (d11 * ab - d01 * ac) / determinant;
    float3 gradientC = (d00 * ac - d01 * ab) / determinant;
    float3 deltaB = nb - na;
    float3 deltaC = nc - na;
    // Differentiating normalize(n) removes the derivative along n and divides by its original length.
    return 0.5 * inverseLength * (dot(deltaB, gradientB) - dot(n, deltaB) * dot(n, gradientB)
        + dot(deltaC, gradientC) - dot(n, deltaC) * dot(n, gradientC));
}

// The surface normal of a resolved hit's triangle at a world point on it, seen along `rayDirection`: the vertex normals
// interpolated at the point's barycentric coordinates when the mesh carries them, the face normal otherwise, facing the
// camera (sdfMeshFaceCamera). `faceNormal` is the triangle's own unit normal on the camera's side, the plane the
// rasterized surface lies in. Curvature retains the authored outward orientation, independent of the viewing side.
// `frameSlot` is the dynamic-transform slot whose frame the point's material layers shade in (an inset, weathering, a
// paint riding the winning frame) and whose lanes they read: the slot of the shape that won there, as the field's
// winning frame is. A vertex riding a member rides its own shape's slot (SdfMesh.Members), so the point takes the slot
// of the triangle's nearest vertex; any other point takes the draw's frame slot, or -1. `barycentric` holds the point's
// weights of the triangle's corners in xyz (sdfMeshBarycentric), with w one, or w zero for a triangle with no area: the
// weights a skin's layer frame interpolates its corners' frames by (sdfLayerFrame).
// sdfMeshSurfaceNormal given the hit's triangle as sdfMeshWorldTriangle places it: its corners `a`, `b` and `c` and their
// normals, which a caller that also needs the corners (the surface pass's motion, sdfMeshTriangleMotion) places once.
float3 sdfMeshSurfaceNormalOf(SdfMeshHit hit, float3 a, float3 b, float3 c, float3 na, float3 nb, float3 nc, float3 surfacePoint,
    float3 rayDirection, out float3 faceNormal, out float curvature, out int frameSlot, out float4 barycentric) {
    uint record = hit.record;
    uint first = (3u * hit.triangleIndex);
    float3 face = cross((b - a), (c - a));
    float3 normal = face;
    float3 weights;
    bool weighted = sdfMeshBarycentric(a, b, c, surfacePoint, weights);

    barycentric = float4(weights, (weighted ? 1.0 : 0.0));
    curvature = 0.0;
    frameSlot = asint(sdfMeshRecordWord(record + SDF_MESH_FRAME_SLOT_WORD));

    if (sdfMeshSkinned(record)) {
        float3 toA = (surfacePoint - a);
        float3 toB = (surfacePoint - b);
        float3 toC = (surfacePoint - c);
        float nearA = dot(toA, toA);
        float nearB = dot(toB, toB);
        float nearC = dot(toC, toC);
        uint nearest = (((nearA <= nearB) && (nearA <= nearC)) ? first : ((nearB <= nearC) ? (first + 1u) : (first + 2u)));
        uint entry = sdfMeshMemberEntry(record, sdfMeshIndexAt(record, nearest));

        frameSlot = ((entry != 0u) ? (int)sdfMeshMemberSlot(record, entry) : frameSlot);
    }

    if ((sdfMeshRecordWord(record + SDF_MESH_FLAGS_WORD) & SDF_MESH_WORLD_MATERIAL_FLAG) != 0u) {
        frameSlot = SDF_TRANSFORM_SLOT_NONE;
    }
    frameSlot = asint(sdfViewPoseSlot(asuint(frameSlot)));

    faceNormal = (face * rsqrt(max(dot(face, face), 1.0e-30)));
    faceNormal = ((dot(faceNormal, rayDirection) > 0.0) ? -faceNormal : faceNormal);

    if (((sdfMeshLookFlags(record) & SDF_MESH_NORMALS_FLAG) != 0u) && weighted) {
        float3 interpolated = weights.x * na + weights.y * nb + weights.z * nc;

        if (dot(interpolated, interpolated) > 1.0e-20) {
            normal = interpolated;
            curvature = sdfMeshMeanCurvature(a, b, c, na, nb, nc, weights);
        }
    }

    return sdfMeshFaceCamera(normal, face, rayDirection);
}
float3 sdfMeshSurfaceNormal(SdfMeshHit hit, float3 surfacePoint, float3 rayDirection, out float3 faceNormal, out float curvature, out int frameSlot,
    out float4 barycentric) {
    float3 a, b, c, na, nb, nc;
    sdfMeshWorldTriangle(hit.record, (3u * hit.triangleIndex), a, b, c, na, nb, nc);

    return sdfMeshSurfaceNormalOf(hit, a, b, c, na, nb, nc, surfacePoint, rayDirection, faceNormal, curvature, frameSlot, barycentric);
}
float3 sdfMeshSurfaceNormal(SdfMeshHit hit, float3 surfacePoint, float3 rayDirection, out float3 faceNormal, out float curvature, out int frameSlot) {
    float4 barycentric;

    return sdfMeshSurfaceNormal(hit, surfacePoint, rayDirection, faceNormal, curvature, frameSlot, barycentric);
}

#endif
