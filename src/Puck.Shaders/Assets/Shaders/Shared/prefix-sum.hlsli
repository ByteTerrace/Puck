// Shared wave-ballot compaction and workgroup exclusive prefix-sum primitives, independent of the device's wave width.
//
// Wave helpers operate over the active lanes of the current wave; group scans operate uniformly over a fixed workgroup of
// `groupSize` invocations in groupshared scratch and synchronize before returning so a loop can scan chunk after chunk.
// Two non-negative counts whose group totals stay below 65536 may share one scan word (puckPackScanPair): neither the
// Hillis-Steele additions nor the exclusive subtraction carries across bit 16.
#ifndef PUCK_PREFIX_SUM_HLSLI
#define PUCK_PREFIX_SUM_HLSLI

uint puckWaveCompactRank(bool keep) {
    return WavePrefixCountBits(keep);
}
uint puckWaveCompactCount(bool keep) {
    return WaveActiveCountBits(keep);
}
uint puckWaveExclusiveScan(uint value, out uint total) {
    total = WaveActiveSum(value);
    return WavePrefixSum(value);
}

uint puckPackScanPair(uint low, uint high) {
    return ((low & 0xFFFFu) | (high << 16u));
}
uint puckUnpackScanLow(uint packed) {
    return (packed & 0xFFFFu);
}
uint puckUnpackScanHigh(uint packed) {
    return (packed >> 16u);
}

#define PUCK_DECLARE_GROUP_SCAN(scanFn, scratchName, groupSize) \
    groupshared uint scratchName[groupSize]; \
    uint scanFn(uint lane, uint value, out uint total) { \
        scratchName[lane] = value; \
        GroupMemoryBarrierWithGroupSync(); \
        [unroll] \
        for (uint reach = 1u; (reach < (groupSize)); reach <<= 1u) { \
            uint before = ((lane >= reach) ? scratchName[(lane - reach)] : 0u); \
            GroupMemoryBarrierWithGroupSync(); \
            scratchName[lane] += before; \
            GroupMemoryBarrierWithGroupSync(); \
        } \
        uint inclusive = scratchName[lane]; \
        total = scratchName[((groupSize) - 1u)]; \
        GroupMemoryBarrierWithGroupSync(); \
        return (inclusive - value); \
    }

#endif
