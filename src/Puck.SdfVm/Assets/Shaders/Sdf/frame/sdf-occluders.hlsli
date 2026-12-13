// The analytic occluders (sdfOccluders, SdfOccluder records generated from Puck.SignedDistance.SdfOccluder): a sphere,
// capsule or box standing in for a creation, which takes away the share of a surface's ambient and indirect light its
// covered hemisphere holds and casts a soft shadow toward a ranged light (a point, spot, line or face light). A view walks the
// occluders of its mask (the pass block's occluderMask, SdfLightSelection), which a views tile narrows to those reaching
// its clusters' hit points and kept light lists (sdfViewsTileLights) and glass to those reaching its tile's
// (sdfGlassTileLights), by the set bits; a view whose mask is empty reads no record.
//
// The invariant every mask rests on: an occluder adds nothing at a point where neither of its terms reaches. Its ambient
// term is scaled by the window a point light's falloff eases to zero by (sdfLightWindow over the distance to the center
// against Reach), so it adds nothing Reach or farther from its center (sdfOccluderReachesBox). Its shadow toward a light
// is cast as far as the light reaches, as a real shadow is, and is exactly zero wherever the segment from the point to
// the light passes the occluder's bounding sphere by the shadow's penumbra or more (sdfOccludersShadow), so it adds
// nothing at a point outside the hull of that sphere, grown by the penumbra, and the light (sdfOccluderShadowsBox). A mask
// may leave out an occluder that neither test keeps over every point its lanes shade, for every light those lanes walk,
// and nothing else.
//
// A surface of the moving body an occluder stands for (its frame slot within OwnSlot..OwnSlot + OwnSlots) is never
// darkened or shadowed by that occluder, which only approximates the body's own shape.
//
// Presentation float: nothing here reads the field or feeds the simulation.
#ifndef FRAME_SDF_OCCLUDERS_HLSLI
#define FRAME_SDF_OCCLUDERS_HLSLI
#include "sdf-lights.hlsli"

// Both the declared count and the actual bound buffer constrain a read.
uint worldOccluderCount() {
    uint count;
    uint stride;
    sdfOccluders.GetDimensions(count, stride);
    return min(passGroup.occluderCount, min(count, SDF_MAX_OCCLUDERS));
}

// Whether an occluder can add anything at a point of the box `low`..`high`: whether the box meets its sphere of reach.
bool sdfOccluderReachesBox(SdfOccluder occluder, float3 low, float3 high) {
    float reach = (occluder.Reach * (1.0 + SdfLightReachMargin));

    return (sdfBoxDistanceSquared(occluder.Center, low, high) <= (reach * reach));
}
// The radius about its center that holds an occluder's solid (SdfOccluder.BoundingRadius, KEEP IN SYNC).
float sdfOccluderBound(SdfOccluder occluder) {
    if (occluder.Shape == SDF_OCCLUDER_BOX) {
        return sqrt((dot(occluder.AxisX, occluder.AxisX) + dot(occluder.AxisY, occluder.AxisY)) + dot(occluder.AxisZ, occluder.AxisZ));
    }

    return ((occluder.Shape == SDF_OCCLUDER_CAPSULE) ? (length(occluder.AxisX) + occluder.Radius) : occluder.Radius);
}
// Whether an occluder can shadow, toward a light standing within `lightExtent` of `light` whose disc is `lightRadius`
// wide (sdfOccludersShadow's target and radius), any point of the box `low`..`high`. sdfOccludersShadow darkens a point
// only where the segment from it to the light passes the occluder's solid by less than the penumbra's half width, which is
// at most the light's radius plus the segment's length times the occluder's Softness, so only where the segment passes
// its bounding sphere by less than that. Every such segment lies in the hull of the light's sphere and the sphere about
// the box, which is the union of the spheres about the points of the segment between their centers whose radii run
// between theirs, so the occluder shadows nothing in the box while that segment passes its center by more than its
// bound, the penumbra, the box's radius and the light's extent together.
bool sdfOccluderShadowsBox(SdfOccluder occluder, float3 light, float lightExtent, float lightRadius, float3 low, float3 high) {
    if (occluder.Shadow <= 0.0) {
        return false;
    }

    float3 center = ((low + high) * 0.5);
    float boxRadius = (0.5 * length(high - low));
    float3 span = (center - light);
    float spanSquared = dot(span, span);
    float along = ((spanSquared > 1.0e-12) ? saturate(dot((occluder.Center - light), span) / spanSquared) : 0.0);
    float3 offset = (occluder.Center - (light + (span * along)));
    float far = ((sqrt(spanSquared) + boxRadius) + lightExtent);
    float reach = (((((sdfOccluderBound(occluder) + lightRadius) + (far * occluder.Softness)) + 1.0e-4) + boxRadius) + lightExtent);

    reach *= (1.0 + SdfLightReachMargin);
    return (dot(offset, offset) <= (reach * reach));
}
// Whether a surface riding `frameSlot` is the body's whose slots start at `ownSlot` and number `ownSlots`.
bool sdfOccluderOwnsSlot(int ownSlot, uint ownSlots, int frameSlot) {
    return ((ownSlots != 0u) && (frameSlot != SDF_TRANSFORM_SLOT_NONE) && (((uint)(frameSlot - ownSlot)) < ownSlots));
}
// Whether a surface riding `frameSlot` is the occluder's own body's.
bool sdfOccluderOwns(SdfOccluder occluder, int frameSlot) {
    return sdfOccluderOwnsSlot(occluder.OwnSlot, occluder.OwnSlots, frameSlot);
}
// The occluder's window at a point, one at its center and exactly zero at and past its reach (sdfLightWindow).
float sdfOccluderWindow(SdfOccluder occluder, float3 position) {
    float3 offset = (position - occluder.Center);

    return sdfLightWindow(dot(offset, offset), occluder.Reach);
}

// The share of the cosine-weighted hemisphere about `normal` at `position` that a sphere covers: its form factor, as a
// sphere light's illuminance over pi (Quilez, "sphere ambient occlusion"; where the horizon cuts the sphere, Lagarde and
// de Rousiers, "Moving Frostbite to Physically Based Rendering", 2014, eq. 31). A point inside the sphere answers as one
// on its surface, so the answer is continuous across it.
float sdfSphereOcclusion(float3 position, float3 normal, float3 center, float radius) {
    float3 offset = (center - position);
    float distance = length(offset);
    float cosine = clamp((dot(normal, offset) / max(distance, 1.0e-6)), -1.0, 1.0);
    // The sphere's angular radius's sine squared, at most just under one.
    float sineSquared = min(((radius * radius) / max((distance * distance), 1.0e-12)), 0.9999);

    if ((cosine * cosine) > sineSquared) {
        return saturate(sineSquared * max(cosine, 0.0));
    }

    float sine = sqrt(max((1.0 - (cosine * cosine)), 1.0e-6));
    float x = sqrt((1.0 / sineSquared) - 1.0);
    float y = clamp((-x * (cosine / sine)), -1.0, 1.0);
    float sineRoot = (sine * sqrt(1.0 - (y * y)));

    return saturate(((((cosine * acos(y)) - (x * sineRoot)) * sineSquared) + atan(sineRoot / x)) / SDF_PI);
}
// The point of a capsule's axis, from `center` less `halfSegment` to it plus `halfSegment`, nearest `position`.
float3 sdfOccluderAxisNearest(float3 center, float3 halfSegment, float3 position) {
    float halfSquared = dot(halfSegment, halfSegment);
    float along = ((halfSquared > 1.0e-12) ? clamp((dot((position - center), halfSegment) / halfSquared), -1.0, 1.0) : 0.0);

    return (center + (halfSegment * along));
}
// One edge's term of Lambert's polygon formula: the angle the edge from unit direction `from` to `to` subtends, times
// the normal's share of the unit normal of the plane through both; nothing for an edge seen end on.
float sdfPolygonEdge(float3 from, float3 to, float3 normal) {
    float3 plane = cross(from, to);
    float planeLength = sqrt(dot(plane, plane));

    return ((planeLength > 1.0e-6) ? (acos(clamp(dot(from, to), -1.0, 1.0)) * (dot(normal, plane) / planeLength)) : 0.0);
}
// The form factor of a box's face along its first axis seen from `p` (in the box's frame, its axes cyclically permuted
// so that face's axis comes first, which keeps the frame right-handed), unclipped by the horizon: Lambert's polygon
// formula, the sum of the edges' terms (sdfPolygonEdge) over 2 pi (Quilez, "box occlusion"). The corners run so a face
// above the horizon gives a positive sum; a face whose slab holds the point shows only its edge and gives nothing.
// `band` is how far the receiver's own position is uncertain across the face's plane, in world units (the pixel's
// footprint at its hit): the face is taken whole half a band past its plane, half in the plane and not at all half a band
// inside it, evaluated no nearer the plane than half a band, so coverage is continuous across the plane and a receiver
// lying in it reads half the face.
float sdfBoxFaceOcclusion(float3 p, float3 n, float3 extent, float band) {
    float halfBand = (0.5 * max(band, 1.0e-6));
    float beyond = (abs(p.x) - extent.x);
    float taken = saturate(0.5 + (beyond / (2.0 * halfBand)));

    if (taken <= 0.0) {
        return 0.0;
    }

    float side = ((p.x > 0.0) ? 1.0 : -1.0);
    float3 q = float3((side * (extent.x + max(beyond, halfBand))), p.y, p.z);
    float3 c0 = normalize(float3((side * extent.x), extent.y, extent.z) - q);
    float3 c1 = normalize(float3((side * extent.x), -extent.y, extent.z) - q);
    float3 c2 = normalize(float3((side * extent.x), -extent.y, -extent.z) - q);
    float3 c3 = normalize(float3((side * extent.x), extent.y, -extent.z) - q);
    float sum = (((sdfPolygonEdge(c0, c1, n) + sdfPolygonEdge(c1, c2, n)) + sdfPolygonEdge(c2, c3, n)) + sdfPolygonEdge(c3, c0, n));

    return ((taken * (-side * sum)) / (2.0 * SDF_PI));
}
// A box occluder's half extents along its axes, and a point's and a direction's coordinates along its unit axes about its
// center, in world units.
float3 sdfOccluderBoxExtent(SdfOccluder occluder) {
    return float3(length(occluder.AxisX), length(occluder.AxisY), length(occluder.AxisZ));
}
float3 sdfOccluderBoxDirection(SdfOccluder occluder, float3 extent, float3 direction) {
    return (float3(dot(direction, occluder.AxisX), dot(direction, occluder.AxisY), dot(direction, occluder.AxisZ)) / max(extent, 1.0e-6));
}
float3 sdfOccluderBoxPoint(SdfOccluder occluder, float3 extent, float3 position) {
    return sdfOccluderBoxDirection(occluder, extent, (position - occluder.Center));
}
// The share of the hemisphere about `normal` at `position` an occluder covers, before its strength and window. `band` is
// the receiver's position uncertainty, over which a box's face planes blend (sdfBoxFaceOcclusion); a sphere's and a
// capsule's coverage is already continuous across their surface.
float sdfOccluderCoverage(SdfOccluder occluder, float3 position, float3 normal, float band) {
    if (occluder.Shape == SDF_OCCLUDER_BOX) {
        float3 extent = sdfOccluderBoxExtent(occluder);
        float3 p = sdfOccluderBoxPoint(occluder, extent, position);
        float3 n = sdfOccluderBoxDirection(occluder, extent, normal);

        return saturate((sdfBoxFaceOcclusion(p, n, extent, band) + sdfBoxFaceOcclusion(p.yzx, n.yzx, extent.yzx, band))
            + sdfBoxFaceOcclusion(p.zxy, n.zxy, extent.zxy, band));
    }

    float3 center = ((occluder.Shape == SDF_OCCLUDER_CAPSULE) ? sdfOccluderAxisNearest(occluder.Center, occluder.AxisX, position) : occluder.Center);

    return sdfSphereOcclusion(position, normal, center, occluder.Radius);
}
// What reaches a surface of the ambient and indirect light the occluders of `mask` leave it: the product over them of
// one less each's strength times its window times the share of the hemisphere it covers (sdfOccluderCoverage). One where
// the mask holds none. `footprint` is the receiver's pixel footprint at its hit in world units, the band a box's face
// planes blend over.
float sdfOccludersAmbient(uint4 mask, float3 position, float3 normal, int frameSlot, float footprint) {
    float ambient = 1.0;
    uint count = worldOccluderCount();

    [loop] for (uint word = 0u; (word < 4u); word++) {
        uint bits = puckComponent(mask, word);

        [loop] while (bits != 0u) {
            uint index = ((word * 32u) + firstbitlow(bits));

            bits &= (bits - 1u);
            if (index >= count) {
                break;
            }

            SdfOccluder occluder = sdfOccluders[index];

            if (sdfOccluderOwns(occluder, frameSlot)) {
                continue;
            }

            float window = sdfOccluderWindow(occluder, position);

            if ((window > 0.0) && (occluder.Strength > 0.0)) {
                ambient *= (1.0 - saturate((occluder.Strength * window) * sdfOccluderCoverage(occluder, position, normal, footprint)));
            }
        }
    }

    return ambient;
}

// The signed distance from a point to a box of half extents `extent` about the origin.
float sdfOccluderBoxDistance(float3 p, float3 extent) {
    float3 q = (abs(p) - extent);

    return (length(max(q, 0.0)) + min(max(q.x, max(q.y, q.z)), 0.0));
}
// The golden section's ratio, which a box's gap search narrows its interval by at each step.
static const float SdfOccluderGolden = 0.6180339887;
// The least signed distance from the ray segment `origin` + t `direction` (t in 0..far, `direction` a unit vector) to an
// occluder's solid, in x, and the ray parameter where it is least, in y: a sphere's and a capsule's in closed form
// (Quilez, "sphere soft shadow" and "capsule soft shadow"), a box's by a golden-section search over the part of the
// segment within its bounding sphere, along which a box's distance is convex.
// A box's gap (sdfOccluderRayGap) from the segment's origin `p` and unit-free direction `d` in the box's frame
// (sdfOccluderBoxPoint, sdfOccluderBoxDirection), its half extents, and the interval low..high of the segment within its
// bounding sphere: the golden-section search over that interval.
float2 sdfOccluderBoxGap(float3 p, float3 d, float3 extent, float low, float high) {
    float a = (high - (SdfOccluderGolden * (high - low)));
    float b = (low + (SdfOccluderGolden * (high - low)));
    float atA = sdfOccluderBoxDistance((p + (d * a)), extent);
    float atB = sdfOccluderBoxDistance((p + (d * b)), extent);

    [loop] for (uint step = 0u; (step < 8u); step++) {
        if (atA < atB) {
            high = b;
            b = a;
            atB = atA;
            a = (high - (SdfOccluderGolden * (high - low)));
            atA = sdfOccluderBoxDistance((p + (d * a)), extent);
        } else {
            low = a;
            a = b;
            atA = atB;
            b = (low + (SdfOccluderGolden * (high - low)));
            atB = sdfOccluderBoxDistance((p + (d * b)), extent);
        }
    }

    float t = (0.5 * (low + high));

    return float2(sdfOccluderBoxDistance((p + (d * t)), extent), t);
}
float2 sdfOccluderRayGap(SdfOccluder occluder, float3 origin, float3 direction, float far) {
    if (occluder.Shape == SDF_OCCLUDER_BOX) {
        float3 extent = sdfOccluderBoxExtent(occluder);
        float bound = length(extent);
        float middle = dot((occluder.Center - origin), direction);

        return sdfOccluderBoxGap(sdfOccluderBoxPoint(occluder, extent, origin), sdfOccluderBoxDirection(occluder, extent, direction), extent,
            clamp((middle - bound), 0.0, far), clamp((middle + bound), 0.0, far));
    }
    if (occluder.Shape == SDF_OCCLUDER_CAPSULE) {
        float3 start = (occluder.Center - occluder.AxisX);
        float3 span = (2.0 * occluder.AxisX);
        float spanSquared = dot(span, span);
        float3 fromStart = (origin - start);
        float rayAlong = dot(fromStart, direction);
        float spanAlong = dot(direction, span);
        float spanFrom = dot(fromStart, span);
        float denominator = (spanSquared - (spanAlong * spanAlong));
        // The two lines' nearest points, then each clamped to its segment and the ray's taken again from the axis's.
        float along = ((denominator > (1.0e-6 * max(spanSquared, 1.0e-12))) ? saturate((spanFrom - (rayAlong * spanAlong)) / denominator)
            : ((spanSquared > 1.0e-12) ? saturate(spanFrom / spanSquared) : 0.0));
        float t = clamp(dot(((start + (span * along)) - origin), direction), 0.0, far);

        along = ((spanSquared > 1.0e-12) ? saturate(dot(((origin + (direction * t)) - start), span) / spanSquared) : 0.0);

        return float2((length((origin + (direction * t)) - (start + (span * along))) - occluder.Radius), t);
    }

    float t = clamp(dot((occluder.Center - origin), direction), 0.0, far);

    return float2((length((origin + (direction * t)) - occluder.Center) - occluder.Radius), t);
}
// The share of a light the occluders of `mask` leave a surface at `position`, the light at `target`, its radius (the
// half size of the disc it is taken as) `lightRadius`: for each occluder, the light's visible share across the occluder's
// silhouette, smoothstepped over a penumbra centred on it whose half width at a distance t along the ray is t times the
// wider of the light's half slope from the surface (its radius over its distance) and the occluder's Softness, scaled by
// its Shadow strength, multiplied together. The shadow reaches as far as the light does, with no window about the
// occluder: a lamp high to one side throws a body's shadow well past the body's reach. One where the mask holds none.
float sdfOccludersShadow(uint4 mask, float3 position, float3 target, float lightRadius, int frameSlot) {
    float visible = 1.0;
    float3 toLight = (target - position);
    float far = length(toLight);

    if (far <= 1.0e-4) {
        return 1.0;
    }

    float3 direction = (toLight / far);
    float lightSlope = (lightRadius / far);
    // The widest penumbra half width any point of the segment takes, before an occluder's own Softness widens it.
    float slopeWidth = (far * lightSlope);
    uint count = worldOccluderCount();

    // The walk visits the union of the wave's masks, so the occluder it reads is the same in every lane and its record
    // loads once for the wave, into scalar registers; a lane whose own mask leaves that occluder out passes over it. A
    // binned views tile is one wave and shares one mask, so the union is every lane's own.
    [loop] for (uint word = 0u; (word < 4u); word++) {
        uint own = puckComponent(mask, word);
        uint bits = WaveActiveBitOr(own);

        [loop] while (bits != 0u) {
            uint bit = firstbitlow(bits);
            uint index = ((word * 32u) + bit);

            bits &= (bits - 1u);
            if (index >= count) {
                break;
            }
            if (((own >> bit) & 1u) == 0u) {
                continue;
            }

            // This walk runs inside the light walk, where the views kernels' live state peaks, so the record is read a
            // field at a time where each is needed: the reject reads only the strength and the owner, and a box's frame
            // is built an axis at a time, so no more than one axis is live at once.
            float shadow = sdfOccluders[index].Shadow;

            if ((shadow <= 0.0) || sdfOccluderOwnsSlot(sdfOccluders[index].OwnSlot, sdfOccluders[index].OwnSlots, frameSlot)) {
                continue;
            }

            float softness = sdfOccluders[index].Softness;
            float2 gap;

            if (sdfOccluders[index].Shape == SDF_OCCLUDER_BOX) {
                // A box's gap is a golden-section search. The segment's least distance to its bounding sphere bounds its
                // distance to the box from below, and the half width is at most `widest`, so a segment that passes the
                // sphere by that much or more sees the whole light past this box (its share is one): the search is
                // skipped. A sphere's or a capsule's gap is a closed form no cheaper than this test, so it takes none.
                float3 center = sdfOccluders[index].Center;
                float middle = dot((center - position), direction);
                float centerGap = length((position + (direction * clamp(middle, 0.0, far))) - center);
                float3 offset = (position - center);
                // sdfOccluderBound's squared sum, sdfOccluderBoxExtent, and sdfOccluderBoxPoint's and
                // sdfOccluderBoxDirection's dots, an axis at a time, in their order.
                float3 axis = sdfOccluders[index].AxisX;
                float boundSquared = dot(axis, axis);
                float3 extent;
                float3 p;
                float3 d;

                extent.x = length(axis);
                p.x = dot(offset, axis);
                d.x = dot(direction, axis);
                axis = sdfOccluders[index].AxisY;
                boundSquared += dot(axis, axis);
                extent.y = length(axis);
                p.y = dot(offset, axis);
                d.y = dot(direction, axis);
                axis = sdfOccluders[index].AxisZ;
                boundSquared += dot(axis, axis);
                extent.z = length(axis);
                p.z = dot(offset, axis);
                d.z = dot(direction, axis);

                if ((centerGap - sqrt(boundSquared)) >= max(max(slopeWidth, (far * softness)), 1.0e-4)) {
                    continue;
                }

                float bound = length(extent);

                gap = sdfOccluderBoxGap((p / max(extent, 1.0e-6)), (d / max(extent, 1.0e-6)), extent,
                    clamp((middle - bound), 0.0, far), clamp((middle + bound), 0.0, far));
            } else {
                gap = sdfOccluderRayGap(sdfOccluders[index], position, direction, far);
            }

            float width = max((gap.y * max(lightSlope, softness)), 1.0e-4);
            float share = saturate(0.5 + ((0.5 * gap.x) / width));

            visible *= (1.0 - (shadow * (1.0 - ((share * share) * (3.0 - (2.0 * share))))));
        }
    }

    return visible;
}
#endif
