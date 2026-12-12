// A visible point's position in the preceding rendered view, reconstructed from the visibility record: a mesh record
// names its draw and triangle. The previous mesh draw records belong to the residency's last consumed frame, copied by
// SdfWorldTables.Motion.cs.
#ifndef SDF_REPROJECTION_HLSLI
#define SDF_REPROJECTION_HLSLI
#include "sdf-mesh-previous-pose.hlsli"
#include "sdf-visibility.hlsli"
#include "sdf-history-surface.hlsli"
#include "../field/sdf-quaternion.hlsli"

static const float SdfHistoryDepthTolerance = 0.05;
// Receiver validation compares depths along the output pixel's unjittered ray. Different jittered taps on one plane
// can have very different ray distances at grazing incidence; comparing those distances rejects an unchanged plane.
// Carry the tap's tangent plane to the receiver ray, retaining the sample's distance when that ray has no finite,
// forward intersection within the view's reach.
float sdfHistoryReceiverDistance(float sampleT, float3 sampleDirection, float3 normal, float3 receiverDirection, float farDistance) {
    float facing = dot(normal, receiverDirection);
    if (abs(facing) <= 1.0e-6) {
        return sampleT;
    }
    float t = ((sampleT * dot(normal, sampleDirection)) / facing);

    return ((isfinite(t) && (t > 0.0) && (t <= farDistance)) ? t : sampleT);
}
// Temporal color validates its receiver by identity and a relative depth tolerance.
bool sdfHistoryReceiverMatches(uint identity, uint previousIdentity, float previousT, float historyT) {
    return ((identity == previousIdentity) &&
        (abs(historyT - previousT) <= (SdfHistoryDepthTolerance * previousT)));
}

// A view can reuse the preceding lean only when the posed buffer it bound carries the same flow inputs. A skipped
// view can carry an older flow. Its fallback samples the caller's preceding pose, or a pose already proved equal
// by sdfMeshDrawPlacedStill.
SdfMeshBendPose sdfMeshPreviousBendOf(uint record, SdfMeshPose pose, uint word) {
    if (and((passGroup.previousView[0].w > 0.0), sdfMeshPosedBends(word))) {
        uint2 clockX = sdfMeshPosed[0u];
        uint2 yz = sdfMeshPosed[1u];
        uint4 lanes = uint4(clockX.y, yz, sdfMeshPosed[2u].x);

        if (and((clockX.x == asuint(passGroup.previousView[3].w)), all(lanes == asuint(passGroup.previousFlowLanes)))) {
            SdfMeshBendPose bend;

            bend.reach = asfloat(sdfMeshPosed[sdfMeshPosedBendElement(word) + 1u]);
            bend.height = asfloat(sdfMeshRecordWord(record + SDF_MESH_BEND_WORD + 1u));
            return bend;
        }
    }
    return sdfMeshBendOf(record, pose, passGroup.previousView[3].w, passGroup.previousFlowLanes);
}
// Whether a bent draw (SDF_MESH_BEND_FLAG) holds the bend the preceding frame drew: the same flow clock and world lanes,
// which give the same reach bit for bit, or a flow calm in both frames (sdfMeshBendStrength), which leaves it at rest.
bool sdfMeshBendStill(uint record) {
    float4 previousLanes = passGroup.previousFlowLanes;
    if ((asuint(passGroup.previousView[3].w) == asuint(passGroup.flowClock)) && all(asuint(previousLanes) == asuint(passGroup.worldLanes))) {
        return true;
    }
    SdfMaterialFlow flow = sdfMeshBendFlow(record);
    return (sdfMeshBendStrength(record, flow, passGroup.worldLanes) <= 0.0) && (sdfMeshBendStrength(record, flow, previousLanes) <= 0.0);
}
// The position the preceding frame's view thinned thinned draws from (sdfMeshThinScale): its camera, the first of its
// rows, in a pass that thins as SDF_THIN_VIEWER says.
float4 sdfPreviousThinViewer() {
    return float4(passGroup.previousView[0].xyz, SDF_THIN_VIEWER.w);
}
#ifndef SDF_DRAW_THINNING_BUFFER
#define SDF_DRAW_THINNING_BUFFER sdfDrawThinning
#endif

// A surface recording publishes comparisons for its frame, two camera positions and pose overlay. Reuse requires the
// header's exact inputs and a covered draw. Otherwise evaluate from this recording's inputs.
bool sdfMeshDrawThinned(uint record) {
    uint draw = (record / SDF_MESH_DRAW_WORDS);
    uint word = (SDF_DRAW_THINNING_HEADER_WORDS + (draw >> 5u));
    uint words, stride;

    SDF_DRAW_THINNING_BUFFER.GetDimensions(words, stride);
    if (word < words) {
        uint2 frame = uint2(SDF_DRAW_THINNING_BUFFER[0u], SDF_DRAW_THINNING_BUFFER[1u]);

        if (and(all(frame == passGroup.drawThinningFrame), (draw < SDF_DRAW_THINNING_BUFFER[2u]))) {
            uint4 viewer = uint4(SDF_DRAW_THINNING_BUFFER[3u], SDF_DRAW_THINNING_BUFFER[4u], SDF_DRAW_THINNING_BUFFER[5u], SDF_DRAW_THINNING_BUFFER[6u]);
            uint3 previous = uint3(SDF_DRAW_THINNING_BUFFER[7u], SDF_DRAW_THINNING_BUFFER[8u], SDF_DRAW_THINNING_BUFFER[9u]);
            uint3 overlay = uint3(SDF_DRAW_THINNING_BUFFER[10u], SDF_DRAW_THINNING_BUFFER[11u], SDF_DRAW_THINNING_BUFFER[12u]);

            if (and(and(all(viewer == asuint(SDF_THIN_VIEWER)), all(previous == asuint(passGroup.previousView[0].xyz))), all(overlay == SDF_POSE_OVERLAY.xyz))) {
                return ((SDF_DRAW_THINNING_BUFFER[word] & (1u << (draw & 31u))) != 0u);
            }
        }
    }
    return sdfMeshThinSizeChanged(record, SDF_THIN_VIEWER, passGroup.previousView[0].xyz);
}
// A staged draw record's still bits (SdfMeshStill), which the residency's upload wrote from the records and the previous
// tables every pass of the frame reads (passes/sdf-mesh-still.comp.hlsl).
uint sdfMeshStillOf(uint record) {
    uint draw = (record / SDF_MESH_DRAW_WORDS);

    return ((sdfMeshDrawStill[draw / SDF_MESH_STILL_DRAWS] >> ((draw % SDF_MESH_STILL_DRAWS) * SDF_MESH_STILL_BITS)) & ((1u << SDF_MESH_STILL_BITS) - 1u));
}
// Whether a draw stands where the preceding frame placed it, but for a bent draw's lean: a rigid draw uses the same
// geometry and carry in both reconstructions, its pose words and, for a draw riding its slot, the slot's row standing
// (SDF_MESH_STILL_PLACED, which skin and displacement clear). What depends on the view is tested here: a thinning the
// view's move resized, and a pose overlay that moves its slot apart from the slot's row. Both thinnings measure from the
// draw's root as it stands now, so a viewer that has not moved leaves the size as it was without measuring it.
bool sdfMeshDrawPlacedStill(uint record) {
    uint still = sdfMeshStillOf(record);
    if ((still & SDF_MESH_STILL_PLACED) == 0u) return false;
    if (and(((still & SDF_MESH_STILL_THINNED) != 0u), any(SDF_THIN_VIEWER.xyz != passGroup.previousView[0].xyz))) {
        if (sdfMeshDrawThinned(record)) return false;
    }
    if (SDF_POSE_OVERLAY.y != 0u) {
        uint slot = sdfMeshRecordWord(record + SDF_MESH_FRAME_SLOT_WORD);
        if (sdfViewPoseSlot(slot) != slot) return false;
    }
    return true;
}
// Whether a draw stands where the preceding frame drew it: placed where it stood (sdfMeshDrawPlacedStill), and a bent
// draw at the lean it held.
bool sdfMeshDrawUnmoved(uint record) {
    if (((sdfMeshStillOf(record) & SDF_MESH_STILL_BENDS) != 0u) && !sdfMeshBendStill(record)) return false;
    return sdfMeshDrawPlacedStill(record);
}
// Whether the receiver a history surface names at a pixel (its stored identity) stands where the preceding frame saw it:
// no surface, or a live mesh draw that has not moved since (sdfMeshDrawUnmoved). A still footprint whose receiver changed
// keeps its stationary window only while this holds: a receiver that moved away (a body that stood over the pixel long
// enough to fill its window, then left) uncovers what the window never sampled, and the window would go on showing the
// body there as a fading copy. A draw past the staged count or absent this frame answers moved.
bool sdfHistoryReceiverStill(uint identity) {
    if (identity == 0u) return true;
    if (sdfVisibilityKind(identity) != SDF_VISIBILITY_KIND_MESH) return false;
    uint draw = sdfVisibilitySource(identity);
    if (draw >= passGroup.meshDraws) return false;
    uint record = sdfMeshRecord(draw);
    if (!sdfMeshShows(record)) return false;
    return sdfMeshDrawUnmoved(record);
}
// The generation tag (1..SdfHistoryGenMask) of the draw a visibility identity names this frame, 1 for a surface that is
// not a mesh draw, and 0 for none or a draw that is absent or past the staged count. History stores the tag beside the
// identity it was written for, so a draw that vanished, or a slot a new draw took over in one frame (a suit swapped for
// another, or an entry its look switched to another tier), no longer matches and its samples are dropped instead of
// lingering as a ghost. The tag is the draw's surface generation (sdfMeshSurfaceGeneration): its record's and its look
// entry's together.
uint sdfHistoryIdentityGeneration(uint identity) {
    if (identity == 0u) return 0u;
    if (sdfVisibilityKind(identity) != SDF_VISIBILITY_KIND_MESH) return 1u;
    uint draw = sdfVisibilitySource(identity);
    if (draw >= passGroup.meshDraws) return 0u;
    uint record = sdfMeshRecord(draw);
    if (!sdfMeshShows(record)) return 0u;
    return ((sdfMeshSurfaceGeneration(record) % SDF_MESH_SURFACE_TAG_PERIOD) + 1u);
}
// Where a draw's index `k` stood in the preceding consumed frame: displaced by a height field's previous heights, skinned
// under its members' previous transforms (sdfMeshSkinPose), then under the draw's previous pose and its carry, as its
// current position is (sdfMeshWorldVertex), at the size the preceding view thinned it to.
float3 sdfMeshPreviousPosition(uint record, uint k) {
    SdfMeshPose pose = sdfMeshPreviousPoseOf(record);
    float3 unused = float3(0.0, 1.0, 0.0);
    float3 object = sdfMeshDisplaced(record, (sdfMeshObjectPosition(record, k) * sdfMeshThinScale(record, sdfPreviousThinViewer())), true, unused);
    if (sdfMeshSkinned(record)) {
        SdfMeshSkinSlots slots = sdfMeshSkinSlotsOf(record, sdfMeshIndexAt(record, k));
        object = sdfMeshSkinPose(slots, object, unused, sdfMeshPoseScale(pose),
            sdfPreviousDynamicTransforms[3u * slots.root].xyz, sdfPreviousDynamicTransforms[3u * slots.root + 1u],
            sdfPreviousDynamicTransforms[3u * slots.s0].xyz, sdfPreviousDynamicTransforms[3u * slots.s0 + 1u],
            sdfPreviousDynamicTransforms[3u * slots.s1].xyz, sdfPreviousDynamicTransforms[3u * slots.s1 + 1u]);
    }

    return sdfMeshCarryPoint(record, mul(object, pose.basis) + pose.origin);
}
// The displacement since the preceding consumed frame of the point at barycentric weights `barycentric` (sdfMeshSurfaceNormal's;
// w zero for a triangle with no area) on triangle `first` of draw record `mesh`, whose corners this frame sdfMeshWorldTriangle
// placed at `a`, `b` and `c`, and whether the point has a previous one: zero for an unmoved draw, the corners' own
// displacements interpolated otherwise. The surface pass writes it into the motion plane (sdfVisibilityPackMotion).
bool sdfMeshTriangleMotion(uint mesh, uint first, float3 a, float3 b, float3 c, float4 barycentric, out float3 motion) {
    motion = float3(0.0, 0.0, 0.0);
    bool leans = (sdfMeshBends(mesh) && !sdfMeshBendStill(mesh));
    bool placed = sdfMeshDrawPlacedStill(mesh);

    if (placed && !leans) {
        return true;
    }
    [branch]
    if (placed) {
        // A draw placed where it stood moves by its lean alone, its pose, carry and thinning those of the preceding frame.
        // The lean shears a corner's object xz by the reach times the bend's weight at the corner's height
        // (sdfMeshBendVertex) and placement is affine (sdfMeshPlaced), so every corner moves along one placed direction,
        // the change of reach under the pose and carry, by its own weight, and the point by its corners' weights
        // interpolated. The lean this frame is the one the corners were placed with (sdfMeshWorldTriangle's posed lean).
        uint word = sdfMeshPosedFirst(mesh);
        float height = asfloat(sdfMeshRecordWord(mesh + SDF_MESH_BEND_WORD + 1u));
        SdfMeshPose pose = sdfMeshPoseOf(mesh);
        float2 reach = (sdfMeshPosedBends(word) ? sdfMeshPosedBend(mesh, word).reach : float2(0.0, 0.0));
        float2 change = (sdfMeshPreviousBendOf(mesh, pose, word).reach - reach);

        if (!(height > 0.0) || all(change == 0.0)) {
            return true;
        }
        uint section = sdfMeshVertexSection(mesh);
        float3 heights = (float3(
            sdfMeshVertexPosition(section, sdfMeshIndexAt(mesh, first)).y,
            sdfMeshVertexPosition(section, sdfMeshIndexAt(mesh, (first + 1u))).y,
            sdfMeshVertexPosition(section, sdfMeshIndexAt(mesh, (first + 2u))).y) * sdfMeshThinScale(mesh, SDF_THIN_VIEWER));
        float3 weights = saturate(heights / height);
        float3 shares = ((weights * weights) * (3.0 - (2.0 * weights)));

        if (all(shares == 0.0)) {
            return true;
        }
        if (barycentric.w <= 0.0) {
            return false;
        }
        motion = ((sdfMeshCarryDirection(mesh, mul(float3(change.x, 0.0, change.y), pose.basis)) * asfloat(sdfMeshRecordWord(mesh + SDF_MESH_CARRY_SCALE_WORD)))
            * dot(barycentric.xyz, shares));
        return true;
    }
    float3 pa, pb, pc, na, nb, nc;
    [branch]
    if (sdfMeshBends(mesh)) {
        SdfMeshPose pose = sdfMeshPreviousPoseOf(mesh);

        sdfMeshBentTriangleBy(mesh, first, pose, sdfMeshPreviousBendOf(mesh, pose, sdfMeshPosedFirst(mesh)),
            sdfMeshThinScale(mesh, sdfPreviousThinViewer()), pa, pb, pc, na, nb, nc);
    } else {
        pa = sdfMeshPreviousPosition(mesh, first);
        pb = sdfMeshPreviousPosition(mesh, first + 1u);
        pc = sdfMeshPreviousPosition(mesh, first + 2u);
    }
    float3 da = pa - a;
    float3 db = pb - b;
    float3 dc = pc - c;

    // Interpolate displacement, not a second world position. In particular, an unchanged triangle has exactly zero
    // motion even when its long, thin outline makes barycentric reconstruction poorly conditioned.
    if (all(da == 0.0) && all(db == 0.0) && all(dc == 0.0)) {
        return true;
    }
    if (barycentric.w <= 0.0) {
        return false;
    }
    motion = (((barycentric.x * da) + (barycentric.y * db)) + (barycentric.z * dc));
    return true;
}
// Returns the point carried by the same mesh triangle in the preceding consumed frame, for a visibility record's hit
// (every hit the surface pass writes is a mesh's): the point itself where the hit's draw has not moved since, which the
// tables say now; otherwise the point displaced by the motion plane's words (sdfLoadVisibilityMotion), which answer no
// previous point where the surface pass found none. A surface pass that stood since its render left words of an earlier
// frame, but it stands only while no draw it shows has moved, so every hit it wrote is answered unmoved here.
bool sdfPreviousPoint(uint record, SdfVisibility visibility, float3 currentPoint, out float3 previousPoint) {
    previousPoint = currentPoint;
    if (!sdfVisibilityHit(visibility)) {
        return false;
    }
    uint draw = sdfVisibilitySource(visibility.identity);
    if (draw >= passGroup.meshDraws) {
        return false;
    }
    if (sdfMeshDrawUnmoved(sdfMeshRecord(draw))) {
        return true;
    }
    float3 motion;
    if (!sdfLoadVisibilityMotion(record, motion)) {
        return false;
    }
    previousPoint = (currentPoint + motion);
    return true;
}
// sdfPreviousPoint for a point of a record's hit other than its raster sample, such as a mirror ray's crossing of the
// hit's tangent plane (sdf-reflection-march.hlsli). The plane holds the sample's displacement, which a rotating, skinned
// or bent triangle does not share across its pixel, so a moved draw's displacement is found at the crossing itself from
// its triangle (sdfMeshTriangleMotion), as the surface pass finds the sample's.
bool sdfPreviousPointAt(uint record, SdfVisibility visibility, float3 crossing, out float3 previousPoint) {
    previousPoint = crossing;
    if (!sdfVisibilityHit(visibility)) {
        return false;
    }
    uint draw = sdfVisibilitySource(visibility.identity);
    SdfMeshHit hit;
    if (draw >= passGroup.meshDraws) {
        return false;
    }
    if (sdfMeshDrawUnmoved(sdfMeshRecord(draw))) {
        return true;
    }
    if (!sdfMeshResolveHit(draw, sdfVisibilityRecordBuffer[record + SdfVisibilityTriangleWord], hit)) {
        return false;
    }
    uint first = (3u * hit.triangleIndex);
    float3 a, b, c, na, nb, nc;
    float3 weights;
    float3 motion;
    sdfMeshWorldTriangle(hit.record, first, a, b, c, na, nb, nc);
    bool weighted = sdfMeshBarycentric(a, b, c, crossing, weights);
    if (!sdfMeshTriangleMotion(hit.record, first, a, b, c, float4(weights, (weighted ? 1.0 : 0.0)), motion)) {
        return false;
    }
    previousPoint = (crossing + motion);
    return true;
}
// A view's camera rows, as SdfFrameBlock.WritePreviousView lays them: position and validity, right and tan(fov / 2),
// up and aspect, forward, render extent and jitter in render pixels, then the near distance and the unjittered frustum
// offset. Projects a point, given relative to the view's eye, into the view's unjittered render pixels: continuous
// coordinates with the first pixel center at (0.5, 0.5) and positive Y down. A point not beyond the near plane has none.
bool sdfProjectView(float4 rows[6], float3 relative, out float2 pixel) {
    pixel = float2(0.0, 0.0);
    float forward = dot(relative, rows[3].xyz);
    if (forward <= max(rows[5].x, 0.0)) {
        return false;
    }
    float2 tangent = (float2(dot(relative, rows[1].xyz), dot(relative, rows[2].xyz)) / forward);
    float2 ndc = ((tangent - rows[5].yz) / (float2(rows[2].w, 1.0) * rows[1].w));
    pixel = ((ndc * float2(0.5, -0.5) + 0.5) * rows[4].xy);
    return true;
}
// The view's own camera rows, unjittered, as sdfProjectView reads a view. A macro, not a function, because it reads
// the including kernel's `passGroup`, whose members only the views-shaped passes carry; a function would fail to
// compile in every other kernel that includes this file.
#define sdfCurrentViewRows(rows) \
    rows[0] = float4(passGroup.viewPosition, 1.0); \
    rows[1] = float4(passGroup.viewRight, passGroup.tanHalfFieldOfView); \
    rows[2] = float4(passGroup.viewUp, passGroup.aspectRatio); \
    rows[3] = float4(passGroup.viewForward, 0.0); \
    rows[4] = float4((float2)passGroup.imageExtent, 0.0, 0.0); \
    rows[5] = float4(passGroup.nearDistance, passGroup.frustumOffset, 0.0)
// The preceding view's pixel positions are its jittered render coordinates: where its own sample grid sampled the
// point. The returned ray parameter is Euclidean distance along the preceding camera's normalized ray. A cut or a
// point behind that camera has no correspondence. The caller decides whether the position lies inside its history image.
// A point where the preceding view saw it, in that view's jittered render pixels, and its ray distance there; false
// while the view holds no preceding view, or for a point not past that view's near plane.
bool sdfReprojectPoint(float3 previousPoint, out float2 previousPixel, out float previousT) {
    previousPixel = float2(0.0, 0.0);
    previousT = 0.0;
    if (passGroup.previousView[0].w == 0.0) {
        return false;
    }
    float3 relative = (previousPoint - passGroup.previousView[0].xyz);
    if (!sdfProjectView(passGroup.previousView, relative, previousPixel)) {
        return false;
    }
    previousPixel -= passGroup.previousView[4].zw;
    previousT = length(relative);
    return true;
}
// A visibility record's point where the preceding view saw it (sdfPreviousPoint, sdfReprojectPoint).
bool sdfReprojection(uint record, float3 currentPoint, out float2 previousPixel, out float previousT) {
    previousPixel = float2(0.0, 0.0);
    previousT = 0.0;
    float3 previousPoint;
    if ((passGroup.previousView[0].w == 0.0) || !sdfPreviousPoint(record, sdfLoadVisibility(record), currentPoint, previousPoint)) {
        return false;
    }
    return sdfReprojectPoint(previousPoint, previousPixel, previousT);
}
#endif
