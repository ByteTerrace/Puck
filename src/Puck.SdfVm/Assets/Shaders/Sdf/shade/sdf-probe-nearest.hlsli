// Nearest point on a triangle, in world units. Projection onto the face is
// admissible only inside all three edges. Otherwise minimize over segments.
float3 sdfProbeSegment(float3 q, float3 a, float3 e) {
    return a + e * saturate(dot(q - a, e) / max(dot(e, e), 1e-30));
}

float3 sdfProbeClosest(float3 q, float3 a, float3 b, float3 c, float3 n) {
    float3 ab = b - a, bc = c - b, ca = a - c;
    if (dot(cross(ab, q - a), n) >= 0 && dot(cross(bc, q - b), n) >= 0 && dot(cross(ca, q - c), n) >= 0) {
        return q - n * (dot(q - a, n) / dot(n, n));
    }
    float3 x = sdfProbeSegment(q, a, ab), y = sdfProbeSegment(q, b, bc), z = sdfProbeSegment(q, c, ca);
    if (dot(q - y, q - y) < dot(q - x, q - x)) { x = y; }
    return dot(q - z, q - z) < dot(q - x, q - x) ? z : x;
}

float sdfProbeBoxSquared(float3 q, float3 low, float3 high) {
    float3 delta = max(max(low - q, q - high), 0.0);
    return dot(delta, delta);
}

float sdfProbePackedSquared(uint node, float3 q, float3 base, float3 stepSize) {
    uint3 w = uint3(sdfProbeScene[node], sdfProbeScene[node + 1], sdfProbeScene[node + 2]);
    precise float3 low = base + float3(w.x & 65535u, w.x >> 16, w.y & 65535u) * stepSize;
    precise float3 high = base + float3(w.y >> 16, w.z & 65535u, w.z >> 16) * stepSize;
    return sdfProbeBoxSquared(q, low, high);
}

// SdfMeshIrradianceScene.NearestNode. Non-uniform placements need world-space
// triangle distances. The inverse column lengths bound the sphere in local space.
// The exported object transform is inverted once per instance, outside the leaf walk.
bool sdfProbeNearest(float3 q, float radius, uint lane, bool anyHit, out float3 offset) {
    offset = 0;
    uint root = sdfProbeRootWord(0);
    if (root == 0 || radius <= 0) { return false; }
    uint top = 1, steps = 0, foundInstance = 0, foundTriangle = 0;
    float best = radius * radius;
    float3 closest = q;
    const uint countMask = (1u << SDF_PROBE_NODE_COUNT_BITS) - 1u;
    sdfProbeTopStack[lane] = root;
    [loop] while (top != 0) {
        if (++steps > SDF_PROBE_MAX_WALK_STEPS) { sdfProbeTraversalFault(); return false; }
        uint node = sdfProbeTopStack[(--top) * SDF_PROBE_GROUP_SIZE + lane];
        if (sdfProbeBoxSquared(q, sdfProbeVector(node), sdfProbeVector(node + 3)) > best) { continue; }
        uint link = sdfProbeScene[node + 6];
        uint count = link & countMask, first = link >> SDF_PROBE_NODE_COUNT_BITS;
        if (count == 0) {
            if (top + 2 > SDF_PROBE_STACK_DEPTH) { sdfProbeTraversalFault(); return false; }
            uint left = first, right = first + SDF_PROBE_NODE_WORDS;
            bool leftFirst = sdfProbeBoxSquared(q, sdfProbeVector(left), sdfProbeVector(left + 3)) <=
                sdfProbeBoxSquared(q, sdfProbeVector(right), sdfProbeVector(right + 3));
            sdfProbeTopStack[(top++) * SDF_PROBE_GROUP_SIZE + lane] = leftFirst ? right : left;
            sdfProbeTopStack[(top++) * SDF_PROBE_GROUP_SIZE + lane] = leftFirst ? left : right;
            continue;
        }
        [loop] for (uint i = 0; i < count; i++) {
            uint entry = first + i * SDF_PROBE_ENTRY_WORDS, instance = sdfProbeScene[entry];
            bool placed = sdfProbeScene[instance + SDF_PROBE_IDENTITY_WORD] == 0;
            float3 x = sdfProbeVector(instance), y = sdfProbeVector(instance + 4), z = sdfProbeVector(instance + 8);
            float3 t = sdfProbeVector(instance + 12);
            float3 localQ = placed ? (q.x * x + q.y * y + q.z * z + t) : q;
            float bound = placed ? dot(x, x) + dot(y, y) + dot(z, z) : 1.0;
            float3x3 toWorld = float3x3(cross(y, z), cross(z, x), cross(x, y)) / dot(x, cross(y, z));
            uint frame = sdfProbeScene[entry + 2];
            float3 base = sdfProbeVector(frame), stepSize = sdfProbeVector(frame + 3);
            uint depth = 1;
            sdfProbeGeometryStack[lane] = sdfProbeScene[entry + 1];
            [loop] while (depth > 0) {
                if (++steps > SDF_PROBE_MAX_WALK_STEPS) { sdfProbeTraversalFault(); return false; }
                uint inner = sdfProbeGeometryStack[(--depth) * SDF_PROBE_GROUP_SIZE + lane];
                if (sdfProbePackedSquared(inner, localQ, base, stepSize) > best * bound) { continue; }
                uint child = sdfProbeScene[inner + 3];
                uint leaves = child & countMask, item = child >> SDF_PROBE_NODE_COUNT_BITS;
                if (leaves == 0) {
                    if (depth + 2 > SDF_PROBE_STACK_DEPTH) { sdfProbeTraversalFault(); return false; }
                    uint right = item + SDF_PROBE_PACKED_NODE_WORDS;
                    bool leftFirst = sdfProbePackedSquared(item, localQ, base, stepSize) <= sdfProbePackedSquared(right, localQ, base, stepSize);
                    sdfProbeGeometryStack[(depth++) * SDF_PROBE_GROUP_SIZE + lane] = leftFirst ? right : item;
                    sdfProbeGeometryStack[(depth++) * SDF_PROBE_GROUP_SIZE + lane] = leftFirst ? item : right;
                    continue;
                }
                [loop] for (uint j = 0; j < leaves; j++) {
                    uint primitive = sdfProbeScene[item + j];
                    float3 a, ab, ac;
                    sdfProbeTriangle(instance, primitive, a, ab, ac);
                    if (placed) {
                        a = mul(toWorld, a - t);
                        ab = mul(toWorld, ab);
                        ac = mul(toWorld, ac);
                    }
                    float3 n = cross(ab, ac);
                    if (dot(n, n) <= 0) { continue; }
                    float3 candidate = sdfProbeClosest(q, a, a + ab, a + ac, n);
                    float d = dot(candidate - q, candidate - q);
                    if (!(d <= best)) { continue; }
                    if (anyHit) { return true; }
                    closest = candidate;
                    best = d;
                    foundInstance = instance;
                    foundTriangle = primitive;
                }
            }
        }
    }
    if (foundInstance == 0) { return false; }
    float3 normal;
    uint material;
    uint2 identity;
    sdfProbeSurface(foundInstance, foundTriangle, normal, material, identity);
    offset = closest + normal * (1.25 * SDF_MESH_IRRADIANCE_CLEARANCE) - q;
    return true;
}
