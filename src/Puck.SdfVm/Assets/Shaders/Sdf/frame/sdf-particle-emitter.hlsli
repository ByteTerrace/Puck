// The frame's particle emitters (SdfParticleEmitter), read from the frame's sampled table (SdfFrameSampled's emitter
// layout) and the pass block's drift (passGroup.particleDrift). A particle is generated, never stored: its place is a
// closed form of its emitter's seed, its index and the emitter's drift, hashed by the integer PCG3D
// (field/sdf-hash.hlsli), so it reads the same on every backend and in every view.
//
// The field repeats every cell (twice the emitter's half extent along each axis) and stands in the world. Along one axis
// a particle has gone `home + drift * speed` cells, where the drift is the whole crossings n and the share of one more
// the pass block carries, and its speed is one plus m steps of 1 / SDF_PARTICLE_SPEED_STEPS. The whole part of n * m /
// steps needs only n modulo the steps squared, which is what the block holds, so the place is exact however large n has
// grown. A view draws the copy of each particle nearest its camera, and names the crossing that copy is on by the
// copy's index less the particle's whole crossings: one number all the way along one physical path, changing only where
// the nearest copy changes, at the faces of the cell about the camera. The places on the other two axes are hashed with
// the crossing along the emitter's fastest axis, so each crossing follows a path of its own.
//
// An anchored emitter's cell stands at its own anchor and every view draws that one copy. An emitter that accelerates
// moves each particle along the fastest axis as a thing let fall: from rest at the face it enters by, across in the
// time a steady one takes. A cell may be turned about the world's up (the emitter's yaw), so an anchored cell lies along
// an edge across the world's axes: the field is laid out, and its extent, velocity and fastest axis read, in the turned
// cell's axes.
// Requires sdfFrameSampled and passGroup.particleDrift from the including interface.
#ifndef SDF_PARTICLE_EMITTER_HLSLI
#define SDF_PARTICLE_EMITTER_HLSLI
#include "../isa/sdf-render.hlsli"
#include "../field/sdf-hash.hlsli"

// The emitters the table holds: none for a table shorter than its header or than the emitters it names.
uint sdfParticleEmitterCount() {
    uint words;
    uint stride;

    sdfFrameSampled.GetDimensions(words, stride);
    if (words < SDF_FRAME_SAMPLED_TABLE_HEADER_WORDS) { return 0u; }

    uint emitters = min(sdfFrameSampled[SDF_FRAME_SAMPLED_EMITTER_COUNT_WORD], SDF_PARTICLE_MAX_EMITTERS);
    uint base = sdfFrameSampled[SDF_FRAME_SAMPLED_EMITTER_BASE_WORD];

    return (((base <= words) && ((emitters * SDF_PARTICLE_EMITTER_WORDS) <= (words - base))) ? emitters : 0u);
}
// The first word of emitter `emitter`.
uint sdfParticleEmitterWord(uint emitter) {
    return (sdfFrameSampled[SDF_FRAME_SAMPLED_EMITTER_BASE_WORD] + (emitter * SDF_PARTICLE_EMITTER_WORDS));
}
// Four float words of an emitter from `word` on.
float4 sdfParticleEmitterFloats(uint word) {
    return asfloat(uint4(sdfFrameSampled[word], sdfFrameSampled[word + 1u], sdfFrameSampled[word + 2u], sdfFrameSampled[word + 3u]));
}
// The emitter whose particles hold the frame's particle `index`, or -1: the last emitter whose first particle is at or
// before it, in the table's order.
int sdfParticleEmitterOf(uint index, uint count) {
    int found = -1;

    [unroll]
    for (uint emitter = 0u; (emitter < SDF_PARTICLE_MAX_EMITTERS); emitter++) {
        if ((emitter < count) && (sdfFrameSampled[sdfParticleEmitterWord(emitter) + SDF_PARTICLE_EMITTER_FIRST_WORD] <= index)) { found = int(emitter); }
    }
    return found;
}

// How far along one axis of its cell a particle stands, as the share of a crossing in [0, 1), and the whole crossings it
// has made modulo the speed steps: `home` its hashed place, `share` and `whole` the emitter's drift, `step` its speed
// step.
float sdfParticleAlong(float home, float share, uint whole, uint step, out uint crossings) {
    uint product = (whole * step);
    float along = ((home + (share * (1.0 + (float(step) / float(SDF_PARTICLE_SPEED_STEPS))))) +
        (float(product % SDF_PARTICLE_SPEED_STEPS) / float(SDF_PARTICLE_SPEED_STEPS)));
    float turns = floor(along);

    crossings = (((whole + (product / SDF_PARTICLE_SPEED_STEPS)) + uint(turns)) % SDF_PARTICLE_SPEED_STEPS);
    return (along - turns);
}
// The copy of a place in the cell nearest `about` along one axis: its offset from `about`, in [-half, half), and which
// crossing the copy is on (the particle's own path's number, modulo the speed steps).
float sdfParticleNearest(float along, uint crossings, float about, float halfExtent, out uint crossing) {
    float cell = (2.0 * halfExtent);
    float offset = ((along * cell) - about);
    float copies = floor((offset / cell) + 0.5);

    crossing = (uint(int(crossings) + int(copies)) % SDF_PARTICLE_SPEED_STEPS);
    return (offset - (copies * cell));
}

// Turns a vector of an emitter's turned cell into world axes: the cell's yaw about the world's up, right-handed
// (SdfParticleEmitter.Yaw), undoing the turn the host gave the emitter's velocity (SdfParticleEmitter.CellVelocity).
float3 sdfParticleTurn(float3 v, float sine, float cosine) {
    return float3(((cosine * v.x) + (sine * v.z)), v.y, ((cosine * v.z) - (sine * v.x)));
}
// The same turn undone: a world vector in the cell's axes.
float3 sdfParticleUnturn(float3 v, float sine, float cosine) {
    return float3(((cosine * v.x) - (sine * v.z)), v.y, ((sine * v.x) + (cosine * v.z)));
}

struct SdfParticle {
    // The point the field is drawn about: the one the caller named, or an anchored emitter's own centre.
    float3 about;
    // Its offset from that point, world axes.
    float3 offset;
    // For a particle that gathers speed along the emitter's fastest axis: the seconds since its crossing began, and
    // its acceleration along that axis's travel, metres a second squared. Both zero for a steady particle.
    float since;
    float gathers;
    // Its own velocity: the emitter's at its speed step.
    float3 velocity;
    // Its light's share at its place in the cell: one inside, falling to none at the cell's faces.
    float fade;
    // Which crossing of the cell along the emitter's fastest axis this copy is on, modulo the speed steps: one number
    // all along one path, so what a particle does once a crossing is hashed with it.
    uint crossing;
};

// Particle `particle` of the emitter at `word`, the table's emitter `emitter`, as the copy nearest `about`, or, for an
// anchored emitter, the copy in the cell about its anchor.
SdfParticle sdfParticleAt(uint emitter, uint word, uint particle, float3 about) {
    SdfParticle result;
    uint flags = sdfFrameSampled[word + SDF_PARTICLE_EMITTER_FLAGS_WORD];
    uint seed = sdfFrameSampled[word + SDF_PARTICLE_EMITTER_SEED_WORD];

    if ((flags & SDF_PARTICLE_EMITTER_ANCHORED_FLAG) != 0u) { about = sdfParticleEmitterFloats(word + SDF_PARTICLE_EMITTER_ANCHOR_WORD).xyz; }
    // The field is laid out in the turned cell's axes, so the point it is drawn about is taken into them, and the
    // particle's offset and velocity are turned back into the world's at the end.
    float sine;
    float cosine;

    sincos(asfloat(sdfFrameSampled[word + SDF_PARTICLE_EMITTER_YAW_WORD]), sine, cosine);
    float3 world = about;

    about = sdfParticleUnturn(world, sine, cosine);
    uint axis = min(sdfFrameSampled[word + SDF_PARTICLE_EMITTER_AXIS_WORD], 2u);
    uint spread = min(sdfFrameSampled[word + SDF_PARTICLE_EMITTER_SPREAD_WORD], SDF_PARTICLE_SPEED_STEPS);
    float4 extent = sdfParticleEmitterFloats(word + SDF_PARTICLE_EMITTER_EXTENT_WORD);
    float4 velocity = sdfParticleEmitterFloats(word + SDF_PARTICLE_EMITTER_VELOCITY_WORD);
    float fadeShare = max(asfloat(sdfFrameSampled[word + SDF_PARTICLE_EMITTER_SCATTER_WORD + 3u]), 1.0e-3);
    float3 share = passGroup.particleDrift[2u * emitter].xyz;
    uint3 whole = uint3(passGroup.particleDrift[(2u * emitter) + 1u].xyz);
    uint3 h0 = sdfPcg3d(uint3(seed, particle, 0x70617274u));
    uint step = ((spread == 0u) ? 0u : (h0.y % (spread + 1u)));
    float3 halfExtent = max(extent.xyz, 1.0e-4);

    // The fastest axis first: its place, and the crossing the copy nearest the view is on. Each of its values is
    // selected, never indexed by the axis.
    bool3 fast = bool3((axis == 0u), (axis == 1u), (axis == 2u));
    float3 pick = float3((fast.x ? 1.0 : 0.0), (fast.y ? 1.0 : 0.0), (fast.z ? 1.0 : 0.0));
    uint fastWhole = (fast.x ? whole.x : (fast.y ? whole.y : whole.z));
    uint fastCrossings;
    uint crossing;
    float fastAlong = sdfParticleAlong((float(h0.x) * SDF_INV_2POW32), dot(share, pick), fastWhole, step, fastCrossings);
    float fastOffset = sdfParticleNearest(fastAlong, fastCrossings, dot(about, pick), dot(halfExtent, pick), crossing);

    // The other two axes take their places from a hash with the crossing, so each crossing has its own.
    uint3 h1 = sdfPcg3d(uint3((seed ^ 0x9E3779B9u), particle, crossing));
    float3 homes = (float3(h1) * SDF_INV_2POW32);
    uint crossingsX;
    uint crossingsY;
    uint crossingsZ;
    uint unused;
    float alongX = sdfParticleAlong(homes.x, share.x, whole.x, step, crossingsX);
    float alongY = sdfParticleAlong(homes.y, share.y, whole.y, step, crossingsY);
    float alongZ = sdfParticleAlong(homes.z, share.z, whole.z, step, crossingsZ);
    float offsetX = sdfParticleNearest(alongX, crossingsX, about.x, halfExtent.x, unused);
    float offsetY = sdfParticleNearest(alongY, crossingsY, about.y, halfExtent.y, unused);
    float offsetZ = sdfParticleNearest(alongZ, crossingsZ, about.z, halfExtent.z, unused);
    float3 offset = float3((fast.x ? fastOffset : offsetX), (fast.y ? fastOffset : offsetY), (fast.z ? fastOffset : offsetZ));

    float3 own = (velocity.xyz * (1.0 + (float(step) / float(SDF_PARTICLE_SPEED_STEPS))));

    result.since = 0.0;
    result.gathers = 0.0;
    if ((flags & SDF_PARTICLE_EMITTER_ACCELERATES_FLAG) != 0u) {
        // Where a steady particle has done a share of its crossing's time, one that starts at rest and crosses in the
        // same time has covered the square of that share and moves at twice the share of the steady speed.
        float cell = (2.0 * dot(halfExtent, pick));
        float speed = dot(own, pick);
        float way = ((speed < 0.0) ? -1.0 : 1.0);
        float done = saturate(0.5 + ((way * dot(offset, pick)) / cell));
        float seconds = (cell / max(abs(speed), 1.0e-6));

        offset += (pick * ((way * cell) * ((done * done) - done)));
        own += (pick * (speed * ((2.0 * done) - 1.0)));
        result.since = (done * seconds);
        result.gathers = ((2.0 * abs(speed)) / seconds);
    }

    float3 inside = saturate((1.0 - (abs(offset) / halfExtent)) / fadeShare);

    result.about = world;
    result.offset = sdfParticleTurn(offset, sine, cosine);
    result.velocity = sdfParticleTurn(own, sine, cosine);
    result.fade = ((inside.x * inside.y) * inside.z);
    result.crossing = crossing;
    return result;
}

#endif
