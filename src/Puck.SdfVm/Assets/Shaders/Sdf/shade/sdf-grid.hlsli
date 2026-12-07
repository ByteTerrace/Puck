// The editor grid a view draws (GridOverlayState, carried in the pass block's grid values), drawn by the composite over
// the finished, display-referred pixel: the world lattice on its working plane or on every surface, and a captured
// reference's own lattice around it. It is drawn once an output pixel, after the temporal resolve and the image meter, so
// a line is as sharp as the output whatever the view renders at, and the grid moves neither the view's exposure nor its
// shading rate. The flags are GridOverlayFlags, generated as SDF_GRID_*.
//
// A pixel's lattice position comes from a plane, never from a stored position: the working plane itself, or the plane
// through the surface sample nearest the pixel (its visibility record's point and geometric normal). The pixel's own
// unjittered ray and its two neighbours' meet that plane, which gives the position and its change across one pixel on
// each screen axis, so a line's width is measured in output pixels along its own normal at any distance and any angle,
// and does not move with the view's sample jitter.
//
// The includer is the composite (passes/sdf-sky-pass.hlsli): the sky interface, the visibility records and the views.
#ifndef SHADE_SDF_GRID_HLSLI
#define SHADE_SDF_GRID_HLSLI
#include "../field/sdf-quaternion.hlsli"
#include "../frame/sdf-mesh-records.hlsli"

// A lattice's lines fade out as they crowd: gone where they stand closer than the first distance, whole from the
// second, in output pixels.
static const float2 GridCrowding = float2(4.0, 12.0);
// A minor line's share of a major line's strength.
static const float GridMinorStrength = 0.5;
// A major line's width, in minor line widths.
static const float GridMajorWidth = 1.5;

// The coverage of one lattice axis's lines over a pixel: `coordinate` is the pixel's position on the axis and `step` its
// change across one pixel, both in world units; `width` is the line's width in pixels. A line narrower than a pixel
// covers its width of one.
float sdfGridLines(float coordinate, float step, float pitch, float width) {
    float pixel = max(step, 1.0e-12);
    float shown = saturate((((pitch / pixel) - GridCrowding.x) / (GridCrowding.y - GridCrowding.x)));
    float away = (abs(coordinate - (round(coordinate / pitch) * pitch)) / pixel);

    return (min(saturate((((0.5 * width) + 0.5) - away)), width) * shown);
}
// The minor and major lines across one axis; a pitch at or below zero draws none.
float sdfGridAxis(float coordinate, float step, float pitch, float width, float majorEvery) {
    if (pitch <= 0.0) {
        return 0.0;
    }

    float minor = (GridMinorStrength * sdfGridLines(coordinate, step, pitch, width));
    float major = ((majorEvery > 1.0) ? sdfGridLines(coordinate, step, (pitch * majorEvery), (GridMajorWidth * width)) : (2.0 * minor));

    return max(minor, major);
}
// The lattice projected along `normal`: the X and Z lines on a surface facing up or down, the Z and Y lines on one
// facing X, the X and Y lines on one facing Z, and a blend weighted by the normal between them, so a line on a ramp
// meets the same line on the floor at its foot.
float sdfGridProjected(float3 position, float3 steps, float3 normal, float3 pitch, float width, float majorEvery) {
    float3 weights = pow(abs(normal), 4.0);

    weights /= max(((weights.x + weights.y) + weights.z), 1.0e-6);

    float3 lines = float3(
        sdfGridAxis(position.x, steps.x, pitch.x, width, majorEvery),
        sdfGridAxis(position.y, steps.y, pitch.y, width, majorEvery),
        sdfGridAxis(position.z, steps.z, pitch.z, width, majorEvery));

    return (((weights.y * max(lines.x, lines.z)) + (weights.x * max(lines.z, lines.y))) + (weights.z * max(lines.x, lines.y)));
}

// A pixel's patch of a plane: where its ray meets the plane, and how far that point moves across one pixel on each
// screen axis.
struct SdfGridPatch {
    float3 position;
    float3 acrossX;
    float3 acrossY;
    // The ray distance of the point, or zero where the ray meets no point of the plane in front of the view.
    float distance;
};
// The patch of the plane through `anchor` with unit `normal` under the rays `ray`, `rayX` and `rayY` from `origin`,
// which need not be unit. A ray that grazes the plane, or meets it behind the view, has none.
SdfGridPatch sdfGridPatchOf(float3 origin, float3 ray, float3 rayX, float3 rayY, float3 normal, float3 anchor) {
    SdfGridPatch patch;
    float height = dot(normal, (anchor - origin));
    float3 facing = float3(dot(normal, ray), dot(normal, rayX), dot(normal, rayY));
    float3 scale = (height / facing);

    patch.position = (origin + (ray * scale.x));
    patch.acrossX = ((origin + (rayX * scale.y)) - patch.position);
    patch.acrossY = ((origin + (rayY * scale.z)) - patch.position);
    patch.distance = ((all(scale > 0.0) && (abs(facing.x) > (0.02 * length(ray)))) ? (scale.x * length(ray)) : 0.0);
    return patch;
}
// The patch in a lattice's frame: its position, and the length of each coordinate's change across a pixel.
void sdfGridLattice(SdfGridPatch patch, float3 latticeOrigin, float4 latticeFrame, out float3 position, out float3 steps) {
    float3 acrossX = rotatePointByInverseQuaternion(patch.acrossX, latticeFrame);
    float3 acrossY = rotatePointByInverseQuaternion(patch.acrossY, latticeFrame);

    position = rotatePointByInverseQuaternion((patch.position - latticeOrigin), latticeFrame);
    steps = sqrt(((acrossX * acrossX) + (acrossY * acrossY)));
}
// A lattice's fade toward its reach from the view: whole within three quarters of it, gone at it; no reach never fades.
float sdfGridWithin(float distance, float reach) {
    return ((reach > 0.0) ? saturate(((reach - distance) / (0.25 * reach))) : 1.0);
}
// Whether the surface a record shows moves: a mesh draw that is not static (SDF_MESH_DYNAMIC_FLAG), a body or anything
// that rides one, which carries no lattice.
bool sdfGridMoves(SdfVisibility visibility) {
    if (sdfVisibilityKind(visibility.identity) != SDF_VISIBILITY_KIND_MESH) {
        return false;
    }

    return ((sdfMeshRecordWord((((sdfVisibilitySource(visibility.identity) * SDF_MESH_DRAW_WORDS) + SDF_MESH_SELECTION_WORD) + 3u)) & SDF_MESH_DYNAMIC_FLAG) != 0u);
}

// Whether the view draws a grid, a cursor or a mark: uniform across a dispatch.
bool sdfGridShown() {
    return or(or((passGroup.gridFlags != 0u), (passGroup.gridCursor.w > 0.0)), (passGroup.gridMark.w > 0.0));
}
// The coverage of a ring over a pixel's patch of a surface: `ring` is its centre and, in w, its radius, in world units;
// `inner` is the radius of the dot at its centre, in line widths, zero for none. The distance from the centre changes
// across a pixel by `step`, which measures the ring's line in pixels.
float sdfGridRing(SdfGridPatch surface, float4 ring, float width, float inner) {
    float3 offset = (surface.position - ring.xyz);
    float away = length(offset);
    float step = max(length(float2((length(offset + surface.acrossX) - away), (length(offset + surface.acrossY) - away))), 1.0e-12);
    float stroke = saturate((((0.5 * GridMajorWidth) * width) + 0.5) - (abs(away - ring.w) / step));
    float centre = ((inner > 0.0) ? saturate((((inner * width) + 0.5) - (away / step))) : 0.0);

    return max(stroke, centre);
}
// The view's grids and cursor over a display-referred pixel. `render` is the render pixel under the output pixel.
float3 sdfGridOver(float3 color, uint2 pixel, uint2 render) {
    uint flags = passGroup.gridFlags;
    ViewportData view = sdfSkyPassView();
    float3 origin = view.position.xyz;
    // The pixel's ray and its neighbours', unnormalized: a plane's patch needs only their directions.
    float2 across = (2.0 / float2(passGroup.extent));
    float2 ndc = (((float2(pixel) + 0.5) * across) - 1.0);
    float3 rightward = ((view.up.w * view.right.w) * view.right.xyz);
    float3 upward = (view.right.w * view.up.xyz);
    float3 ray = (((view.forward.xyz + (ndc.x * rightward)) - (ndc.y * upward)) + ((view.lens.y * view.right.xyz) + (view.lens.z * view.up.xyz)));
    float3 rayX = (ray + (across.x * rightward));
    float3 rayY = (ray - (across.y * upward));
    // The surface sample nearest the pixel: its point on its own jittered ray, and its geometric normal.
    uint record = sdfVisibilityRecord(render, 0u, passGroup.imageExtent);
    SdfVisibility visibility = sdfLoadVisibility(record);
    bool hit = sdfVisibilityHit(visibility);
    float3 surfaceNormal = (hit ? sdfVisibilityUnpackNormal(sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord]) : float3(0.0, 0.0, 0.0));
    float3 surfacePoint = (origin + (cameraRayDirection(worldView(), ((float2(render) + 0.5) / float2(passGroup.imageExtent))) * visibility.t));
    bool surfaced = (hit && (dot(surfaceNormal, surfaceNormal) > 0.0) && !sdfGridMoves(visibility));
    SdfGridPatch surface;

    surface.distance = 0.0;
    if (surfaced) {
        surface = sdfGridPatchOf(origin, ray, rayX, rayY, surfaceNormal, surfacePoint);
    }

    float width = max(passGroup.gridLineWidth, 0.25);
    float4 worldFrame = passGroup.gridWorldFrame;

    if ((flags & SDF_GRID_SURFACE) != 0u) {
        if (surface.distance > 0.0) {
            float3 position;
            float3 steps;

            sdfGridLattice(surface, passGroup.gridWorldOrigin, worldFrame, position, steps);

            float coverage = sdfGridProjected(position, steps, rotatePointByInverseQuaternion(surfaceNormal, worldFrame), passGroup.gridWorldPitch, width, passGroup.gridMajorEvery);

            color = lerp(color, passGroup.gridWorldColor.rgb, ((coverage * sdfGridWithin(surface.distance, passGroup.gridReach)) * passGroup.gridWorldColor.a));
        }
    } else if ((flags & SDF_GRID_WORLD) != 0u) {
        // The working plane: the lattice's plane at the plane's height, drawn wherever the view sees it, over open air as
        // over a floor that lies in it. A surface between the view and the plane hides it: the sample stands on the
        // view's side of the plane, farther from it than a band that widens with distance.
        float3 planeUp = rotatePointByQuaternion(float3(0.0, 1.0, 0.0), worldFrame);
        float3 planePoint = (passGroup.gridWorldOrigin + (planeUp * passGroup.gridPlaneY));
        SdfGridPatch plane = sdfGridPatchOf(origin, ray, rayX, rayY, planeUp, planePoint);
        float above = dot(planeUp, (surfacePoint - planePoint));
        bool hidden = (hit && ((above * dot(planeUp, (origin - planePoint))) > 0.0) && (abs(above) > (0.02 + (0.002 * visibility.t))));

        if ((plane.distance > 0.0) && !hidden) {
            float3 position;
            float3 steps;

            sdfGridLattice(plane, passGroup.gridWorldOrigin, worldFrame, position, steps);

            float coverage = max(
                sdfGridAxis(position.x, steps.x, passGroup.gridWorldPitch.x, width, passGroup.gridMajorEvery),
                sdfGridAxis(position.z, steps.z, passGroup.gridWorldPitch.z, width, passGroup.gridMajorEvery));

            color = lerp(color, passGroup.gridWorldColor.rgb, ((coverage * sdfGridWithin(plane.distance, passGroup.gridReach)) * passGroup.gridWorldColor.a));
        }
    }

    if (((flags & SDF_GRID_OBJECT) != 0u) && (surface.distance > 0.0)) {
        // The reference's own lattice, on its faces and on everything around it inside the patch radius, fading to its
        // edge.
        float4 frame = passGroup.gridObjectFrame;
        float radius = passGroup.gridObjectPatchRadius;
        float3 position;
        float3 steps;

        sdfGridLattice(surface, passGroup.gridObjectOrigin, frame, position, steps);

        float away = length(position);

        if ((radius > 0.0) && (away < radius)) {
            float coverage = sdfGridProjected(position, steps, rotatePointByInverseQuaternion(surfaceNormal, frame), passGroup.gridObjectPitch, width, passGroup.gridMajorEvery);

            color = lerp(color, passGroup.gridObjectColor.rgb, ((coverage * saturate((1.0 - (away / radius)))) * passGroup.gridObjectColor.a));
        }
    }

    // The mark, a ring on the surfaces about what the seat selected, then the cursor over it: a ring of its radius and
    // a dot at its centre, on the surface under it.
    float4 mark = passGroup.gridMark;
    float4 cursor = passGroup.gridCursor;

    if ((mark.w > 0.0) && (surface.distance > 0.0)) {
        color = lerp(color, passGroup.gridMarkColor.rgb, (sdfGridRing(surface, mark, width, 0.0) * passGroup.gridMarkColor.a));
    }
    if ((cursor.w > 0.0) && (surface.distance > 0.0)) {
        color = lerp(color, passGroup.gridCursorColor.rgb, (sdfGridRing(surface, cursor, width, 1.5) * passGroup.gridCursorColor.a));
    }

    return color;
}

#endif
