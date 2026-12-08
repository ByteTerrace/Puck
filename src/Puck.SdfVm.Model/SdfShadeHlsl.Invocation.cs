namespace Puck.SdfVm;

public static partial class SdfShadeHlsl {
    // Generated once with the interpreter. Both opaque and glass callers supply this same stamp and use these
    // phase doors; neither can omit sanitization or invent a second register/stamp convention.
    // A plain kernel (SDF_SHADE_EMPTY) runs only for a frame with no active program, so its binding is none by
    // construction and folds to a constant. While the live world.styled off suppresses every shade style, a styled
    // material's binding is unstyled (sdfStyleAuthored, shade/sdf-style.hlsli, which every includer reaches first): its
    // program's surface phase still runs, so a terrain or weathered surface under cel keeps its surface, and its light and
    // compose phases read as omitted (sdfShadeHas), so the engine's continuous response lights it. A specialized kernel
    // binds none for a program it holds no arm of, so a program edited or added while its set compiles shades as a
    // material with no program, exactly as the plain kernels shade it, rather than as a program with no phases.
    private const string Invocation = """
uint4 sdfShadeMaterialRange(int material) {
    uint address;
    if (passGroup.shadePrograms == 0u || !sdfMaterialBase(material, address)) return 0u;
    uint4 own = asuint(sdfWords[sdfShadeBindingRow(material, address)]);
    return own.y != 0u ? own : passGroup.shadeDefault;
}
// The interpreter owns every unprogrammed pixel and every program no published permutation of the calling kernel holds
// (`ready`, the kernel's SDF_SHADE_READY_* bit). Each published permutation owns only its own identity. The host writes
// readiness, one bit a kernel its program's unit holds, into material row 33.z in the same ring slot as the bindings, and
// the default program's into shadeDemand.w.
bool sdfShadeOwnsMaterial(int material, uint ready) {
#if SDF_SHADE_ARMS != 0u
    uint address;
    if (passGroup.shadePrograms == 0u || !sdfMaterialBase(material, address)) return false;
#if defined(SDF_SHADE_OMIT_PAINTS)
    if (sdfWords[address + 20u].y != 0u) return false;
#endif
    uint4 own = asuint(sdfWords[sdfShadeBindingRow(material, address)]);
    uint4 range = (own.y != 0u ? own : passGroup.shadeDefault);
    return range.y != 0u && sdfShadeArm(range.xy) != 0u;
#else
    uint address;
    if (passGroup.shadePrograms == 0u || !sdfMaterialBase(material, address)) return true;
    uint row = sdfShadeBindingRow(material, address);
    uint4 own = asuint(sdfWords[row]);
    uint bits = (own.y != 0u ? asuint(sdfWords[row + 1u]).z : uint(passGroup.shadeDemand.w));
    if ((ready == SDF_SHADE_READY_VIEWS_BINNED) && (own.y == 0u) && ((bits & 0x100u) != 0u) && (sdfWords[address + 20u].y != 0u)) return true;
    return (bits & ready) == 0u;
#endif
}
bool sdfShadeOwnsBinding(int material, uint ready, out SdfShadeBinding binding) {
    binding = (SdfShadeBinding)0;
#ifdef SDF_SHADE_EMPTY
    return sdfShadeOwnsMaterial(material, ready);
#elif SDF_SHADE_ARMS != 0u
    uint address;
    if (passGroup.shadePrograms == 0u || !sdfMaterialBase(material, address)) return false;
#if defined(SDF_SHADE_OMIT_PAINTS)
    if (sdfWords[address + 20u].y != 0u) return false;
#endif
    uint4 own = asuint(sdfWords[sdfShadeBindingRow(material, address)]);
    binding.range = (own.y != 0u ? own : passGroup.shadeDefault);
    if (binding.range.y == 0u) return false;
    binding.arm = sdfShadeArm(binding.range.xy);
    if (binding.arm == 0u) return false;
    binding.unstyled = sdfStyleSuppressed() && sdfStyleAuthored(asfloat(sdfWords[address + 22u]).x);
    return true;
#else
    uint address;
    if (passGroup.shadePrograms == 0u || !sdfMaterialBase(material, address)) return true;
    uint row = sdfShadeBindingRow(material, address);
    uint4 own = asuint(sdfWords[row]);
    uint bits = (own.y != 0u ? asuint(sdfWords[row + 1u]).z : uint(passGroup.shadeDemand.w));
    bool paintedDefault = ((ready == SDF_SHADE_READY_VIEWS_BINNED) && (own.y == 0u) && ((bits & 0x100u) != 0u) && (sdfWords[address + 20u].y != 0u));
    if (!paintedDefault && ((bits & ready) != 0u)) return false;
    binding.range = (own.y != 0u ? own : passGroup.shadeDefault);
    if (binding.range.y != 0u) {
        binding.unstyled = sdfStyleSuppressed() && sdfStyleAuthored(asfloat(sdfWords[address + 22u]).x);
    }
    return true;
#endif
}
SdfShadeBinding sdfShadeBinding(int material) {
    SdfShadeBinding binding = (SdfShadeBinding)0;
#ifndef SDF_SHADE_EMPTY
    uint address;
    if (passGroup.shadePrograms == 0u || !sdfMaterialBase(material, address)) return binding;
    binding.unstyled = sdfStyleSuppressed() && sdfStyleAuthored(asfloat(sdfWords[address + 22u]).x);
    binding.range = sdfShadeMaterialRange(material);
    if (binding.range.y != 0u) binding.arm = sdfShadeArm(binding.range.xy);
    if ((SDF_SHADE_ARMS != 0u) && (binding.arm == 0u)) return (SdfShadeBinding)0;
#endif
    return binding;
}
bool sdfShadeHas(SdfShadeBinding binding, uint phase) { return (phase == 0u || !binding.unstyled) && sdfShadeHeader(binding, phase).y != 0u; }
uint sdfShadeReadsOf(SdfShadeBinding binding) { return sdfShadeHeader(binding, 0u).w; }
uint sdfShadeAssigned(SdfShadeBinding binding, uint phase) { return phase != 0u ? sdfShadeHeader(binding, phase).w : 0u; }
bool sdfShadeBound(SdfShadeBinding binding) { return binding.range.y != 0u; }
float3 sdfShadeDiagnostic(int material, int mode) {
    SdfShadeBinding binding = sdfShadeBinding(material);
    if (mode == SDF_DEBUG_VIEW_SHADE_TIER) return sdfShadeBound(binding) ? (binding.arm != 0u ? float3(0.0, 1.0, 0.2) : float3(0.0, 0.8, 1.0)) : 0.15;
    float work = float(sdfShadeHeader(binding, 0u).z + sdfShadeHeader(binding, 1u).z + sdfShadeHeader(binding, 2u).z + sdfShadeHeader(binding, 3u).z) / float(SDF_SHADE_MAX_PHASE_WORK);
    return float3(work, work * work, 0.0);
}
// A pixel's edges, which a program reads as its edge.* members: the distance in display pixels to the nearest edge of
// each class on the pixel's own surface (x an occlusion, y a crease, z an object boundary, w a material boundary), each
// SDF_SHADE_EDGE_FAR where none lies within the search's reach, the cosine between the two faces at the nearest
// crease, and the overhang clearance in pixel footprints at the nearest occlusion. A pixel whose view searched no edge
// has none, as every glass interface has.
struct SdfShadeEdges { float4 distance; float creaseCosine; float depthGap; };
SdfShadeEdges sdfShadeNoEdges() {
    SdfShadeEdges edges;
    edges.distance = SDF_SHADE_EDGE_FAR;
    edges.creaseCosine = 1.0;
    edges.depthGap = 0.0;
    return edges;
}
void sdfShadeSetEdges(inout SdfShadeStamp stamp, SdfShadeEdges edges) {
    sdfShadeSet_edge_depth(stamp, edges.distance.x);
    sdfShadeSet_edge_crease(stamp, edges.distance.y);
    sdfShadeSet_edge_object(stamp, edges.distance.z);
    sdfShadeSet_edge_material(stamp, edges.distance.w);
    sdfShadeSet_edge_creaseCosine(stamp, edges.creaseCosine);
    sdfShadeSet_edge_depthGap(stamp, edges.depthGap);
}
// Starts the thread's one stamp: cleared, then the surface's. Specialized kernels omit unused fields, frame transforms,
// and object-position reconstruction at compile time.
void sdfShadeStamp(out SdfShadeStamp stamp, SdfMaterialData material, float3 position, float3 layerPosition, float3 normal,
    float3 ray, float curvature, float footprint, float4 lanes, float contact, float thickness, float4 rotation, int frameSlot, SdfMeshHit hit,
    float4 barycentric, bool hasDirection, float3x3 direction) {
    stamp = (SdfShadeStamp)0;
#ifdef SDF_SHADE_EMPTY
    return;
#else
    uint record = hit.record;
    float3x3 drawDirection = float3x3(1,0,0,0,1,0,0,0,1);
#ifdef SDF_SHADE_USES_DRAW_DIRECTION
    if (hasDirection) {
        drawDirection = direction;
    } else if (frameSlot == SDF_TRANSFORM_SLOT_NONE) {
        drawDirection = transpose(float3x3(
            sdfMeshCarryDirection(record, sdfMeshWorldDirection(record, float3(1,0,0))),
            sdfMeshCarryDirection(record, sdfMeshWorldDirection(record, float3(0,1,0))),
            sdfMeshCarryDirection(record, sdfMeshWorldDirection(record, float3(0,0,1)))));
    }
#endif
    sdfShadeSetFrame(stamp, rotation, drawDirection);
    sdfShadeSet_surface_position(stamp, position);
    sdfShadeSet_surface_layerPosition(stamp, layerPosition);
#ifdef SDF_SHADE_USES_OBJECT_POSITION
    float3 objectPosition = frameSlot != SDF_TRANSFORM_SLOT_NONE ? layerPosition :
        (sdfMeshBends(record) ? sdfMeshTriangleRestPoint(hit, barycentric.xyz) : sdfMeshObjectPoint(record, position));
    sdfShadeSet_surface_objectPosition(stamp, objectPosition);
#endif
    sdfShadeSet_surface_geometricNormal(stamp, normal);
    sdfShadeSet_surface_normal(stamp, normal);
    sdfShadeSet_surface_curvature(stamp, curvature);
    sdfShadeSet_surface_footprint(stamp, footprint);
    sdfShadeSet_surface_pixel(stamp, footprint / max(passGroup.displayPixels.x, 1.0e-6));
    sdfShadeSetEdges(stamp, sdfShadeNoEdges());
    sdfShadeSet_surface_rayDirection(stamp, ray);
    sdfShadeSet_surface_contact(stamp, contact);
    sdfShadeSet_surface_thickness(stamp, thickness);
    sdfShadeSet_clock(stamp, passGroup.flowClock);
    sdfShadeSet_material_albedo(stamp, material.albedo);
    sdfShadeSet_material_roughness(stamp, material.roughness);
    sdfShadeSet_material_metal(stamp, material.metal);
    sdfShadeSet_material_specular(stamp, material.specular);
    sdfShadeSet_material_coat(stamp, material.coat);
    sdfShadeSet_material_sheen(stamp, material.sheen);
    sdfShadeSet_material_wrap(stamp, material.wrap);
    sdfShadeSet_material_fill(stamp, material.fill);
    sdfShadeSet_material_emissive(stamp, material.emissive);
    sdfShadeSet_lanes_slot0(stamp, sdfLane(lanes, 0u));
    sdfShadeSet_lanes_slot1(stamp, sdfLane(lanes, 1u));
    sdfShadeSet_lanes_slot2(stamp, sdfLane(lanes, 2u));
    sdfShadeSet_lanes_slot3(stamp, sdfLane(lanes, 3u));
    sdfShadeSet_lanes_world0(stamp, sdfLane(lanes, 4u));
    sdfShadeSet_lanes_world1(stamp, sdfLane(lanes, 5u));
    sdfShadeSet_lanes_world2(stamp, sdfLane(lanes, 6u));
    sdfShadeSet_lanes_world3(stamp, sdfLane(lanes, 7u));
#endif
}
void sdfShadeSurfaceInputs(inout SdfShadeStamp stamp, SdfMaterialData material, float3 normal, float reveal) {
    sdfShadeSet_surface_normal(stamp, normal);
    sdfShadeSet_surface_albedo(stamp, material.albedo);
    sdfShadeSet_surface_roughness(stamp, material.roughness);
    sdfShadeSet_surface_metal(stamp, material.metal);
    sdfShadeSet_surface_specular(stamp, material.specular);
    sdfShadeSet_surface_coat(stamp, material.coat);
    sdfShadeSet_surface_sheen(stamp, material.sheen);
    sdfShadeSet_surface_wrap(stamp, material.wrap);
    sdfShadeSet_surface_fill(stamp, material.fill);
    sdfShadeSet_surface_emissive(stamp, material.emissive);
    sdfShadeSet_surface_reveal(stamp, reveal);
}
float sdfShadeUnit(uint4 value, float fallback) { return sdfShadeSanitize(asfloat(value), fallback.xxxx, 0.0, 1.0).x; }
float3 sdfShadeColor(uint4 value, float3 fallback) { return sdfShadeSanitize(asfloat(value), float4(fallback,0), 0.0, 3.402823466e+38).xyz; }
void sdfShadeSurfacePhase(SdfShadeBinding binding, inout SdfShadeStamp stamp, inout SdfMaterialData material, inout float3 normal, out float reveal) {
    reveal = 0.0;
    if (sdfShadeHas(binding, 0u)) {
        SdfShadeOutputs o;
        sdfShadeExecute0(binding, stamp, (SdfShadeCarry)0, o);
        if ((o.assigned & 1u) != 0u) material.albedo = sdfShadeColor(o.o0, material.albedo);
        if ((o.assigned & 2u) != 0u) material.roughness = sdfShadeUnit(o.o1, material.roughness);
        if ((o.assigned & 4u) != 0u) material.metal = sdfShadeUnit(o.o2, material.metal);
        if ((o.assigned & 8u) != 0u) material.specular = sdfShadeColor(o.o3, material.specular.xxx).x;
        if ((o.assigned & 16u) != 0u) material.coat = sdfShadeUnit(o.o4, material.coat);
        if ((o.assigned & 32u) != 0u) material.sheen = sdfShadeUnit(o.o5, material.sheen);
        if ((o.assigned & 64u) != 0u) material.wrap = sdfShadeUnit(o.o6, material.wrap);
        if ((o.assigned & 128u) != 0u) material.fill = sdfShadeColor(o.o7, material.fill);
        if ((o.assigned & 256u) != 0u) material.emissive = sdfShadeColor(o.o8, material.emissive.xxx).x;
        if ((o.assigned & 512u) != 0u) normal = sdfShadeSanitizeNormal(asfloat(o.o9).xyz, normal);
        if ((o.assigned & 1024u) != 0u) reveal = sdfShadeUnit(o.o10, 0.0);
    }
    sdfShadeSurfaceInputs(stamp, material, normal, reveal);
}
// The light phase's values that read no light input, computed once before the walk (a specialized arm's carry; the
// interpreter carries nothing), after the surface phase has written the stamp's surface members.
SdfShadeCarry sdfShadeLightPrologue(SdfShadeBinding binding, inout SdfShadeStamp stamp) {
    SdfShadeCarry carry = (SdfShadeCarry)0;
    if (sdfShadeHas(binding, 1u)) carry = sdfShadeLightCarry(binding, stamp);
    return carry;
}
SdfLightResponse sdfShadeLightPhase(SdfShadeBinding binding, inout SdfShadeStamp stamp, SdfShadeCarry carry, SdfLightSource light, SdfShadeSurface surface) {
    bool authored = sdfShadeHas(binding, 1u);
    SdfLightInputs inputs = sdfLightInputs(light, surface, authored, authored && (sdfShadeReadsOf(binding) & SDF_SHADE_READ_PROBE_SHARE) != 0u);
    sdfWorkLightsWithoutResponse += (inputs.none ? 1u : 0u);
    // The light arrives in the colour coloured glass left it, for the default response and a program alike.
    light.color *= inputs.transmitted;
    SdfLightResponse response = sdfLightResponse(light, surface, inputs, authored ? sdfShadeAssigned(binding, 1u) : 0u);
    // A light that reaches nothing here, and a traced light no probe about the surface sees, adds nothing, whatever the
    // program (SdfLightInputs.none): the default response is already none there, and a views tile leaves such a light
    // out on that guarantee.
    if (!authored || inputs.none) return response;
    sdfShadeSet_light_direction(stamp, inputs.direction);
    sdfShadeSet_light_position(stamp, light.position);
    sdfShadeSet_light_color(stamp, light.color);
    sdfShadeSet_light_weight(stamp, light.weight);
    sdfShadeSet_light_kind(stamp, light.kind);
    sdfShadeSet_light_reach(stamp, inputs.reach);
    sdfShadeSet_light_visibility(stamp, inputs.visibility);
    sdfShadeSet_light_occlusion(stamp, surface.ambientOcclusion);
    sdfShadeSet_light_probeShare(stamp, inputs.probeShare);
    sdfShadeSet_light_cosine(stamp, dot(surface.normal, inputs.direction));
    SdfShadeOutputs o;
    sdfShadeExecute1(binding, stamp, carry, o);
    if ((o.assigned & 1u) != 0u) response.diffuse = sdfShadeColor(o.o0, response.diffuse);
    if ((o.assigned & 2u) != 0u) response.rim = sdfShadeColor(o.o1, response.rim);
    if ((o.assigned & 4u) != 0u) response.specular = sdfShadeColor(o.o2, response.specular);
    if ((o.assigned & 8u) != 0u) response.attenuation = sdfShadeUnit(o.o3, response.attenuation);
    if ((o.assigned & 16u) != 0u) response.linework = sdfShadeUnit(o.o4, 0.0);
    return response;
}
// `line` enters as the largest line any light of the walk raised and leaves as the compose phase's own when it assigns
// one: the channel the ink phase reads as ink.line.
float3 sdfShadeComposePhase(SdfShadeBinding binding, inout SdfShadeStamp stamp, float3 radiance, float3 rim, float3 specular,
    float attenuation, float3 indirect, float3 reflection, float3 environment, float adaptation, float3 fallback, inout float linework) {
    if (!sdfShadeHas(binding, 2u)) return fallback;
    sdfShadeSet_compose_line(stamp, linework);
    sdfShadeSet_compose_radiance(stamp, radiance);
    sdfShadeSet_compose_rim(stamp, rim);
    sdfShadeSet_compose_specular(stamp, specular);
    sdfShadeSet_compose_attenuation(stamp, attenuation);
    sdfShadeSet_compose_indirect(stamp, indirect);
    sdfShadeSet_compose_reflection(stamp, reflection);
    sdfShadeSet_compose_environment(stamp, environment);
    sdfShadeSet_compose_adaptation(stamp, adaptation);
    sdfShadeSet_compose_exposure(stamp, passGroup.exposure);
    SdfShadeOutputs o;
    sdfShadeExecute2(binding, stamp, (SdfShadeCarry)0, o);
    if ((o.assigned & 2u) != 0u) linework = sdfShadeUnit(o.o1, linework);
    return (o.assigned & 1u) != 0u ? sdfShadeColor(o.o0, fallback) : fallback;
}
// The ink phase, the one door a program's ink is drawn through: it runs only where one of its line inputs is live (an
// edge of any class within the search's reach, or a line the light or compose phase raised), and shows the colour under
// it moved toward its colour by its coverage. Elsewhere the pixel keeps the colour under it and no ink instruction runs.
float3 sdfShadeInkPhase(SdfShadeBinding binding, inout SdfShadeStamp stamp, float3 under, float linework, SdfShadeEdges edges) {
    if (!sdfShadeHas(binding, 3u)) return under;
    if (!(linework > 0.0) && all(edges.distance >= SDF_SHADE_EDGE_FAR)) return under;
    sdfShadeSetEdges(stamp, edges);
    sdfShadeSet_ink_under(stamp, under);
    sdfShadeSet_ink_line(stamp, linework);
    sdfShadeSet_ink_exposure(stamp, passGroup.exposure);
    SdfShadeOutputs o;
    sdfShadeExecute3(binding, stamp, (SdfShadeCarry)0, o);
    float3 color = (o.assigned & 1u) != 0u ? sdfShadeColor(o.o0, under) : under;
    float coverage = (o.assigned & 2u) != 0u ? sdfShadeUnit(o.o1, 0.0) : 0.0;
    return lerp(under, color, coverage);
}
""";
}
