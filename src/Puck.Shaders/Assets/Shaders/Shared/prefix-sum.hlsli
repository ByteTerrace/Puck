// Shared wave-ballot compaction and workgroup exclusive prefix-sum primitives, independent of the device's wave width.
//
// Wave helpers operate over the active lanes of the current wave; group scans operate uniformly over a fixed workgroup of
// `groupSize` invocations in groupshared scratch and synchronize before returning so a loop can scan chunk after chunk.
// A group scan is Hillis-Steele over two buffers of `groupSize` words it alternates between, so each doubling step reads
// one and writes the other behind one barrier, where a scan in place needs two: eight barriers a scan of 64 lanes, not 14.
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

// Defines `scanFn` over the 2 * `groupSize` words of an existing groupshared uint array from `base`, for a kernel that
// lends the scan a region of group memory it uses for something else between scans.
#define PUCK_DEFINE_GROUP_SCAN(scanFn, scratchName, base, groupSize) \
    uint scanFn(uint lane, uint value, out uint total) { \
        uint from = (base); \
        scratchName[from + lane] = value; \
        GroupMemoryBarrierWithGroupSync(); \
        [unroll] \
        for (uint reach = 1u; (reach < (groupSize)); reach <<= 1u) { \
            uint to = ((((base) + (groupSize)) + (base)) - from); \
            scratchName[to + lane] = (scratchName[from + lane] + ((lane >= reach) ? scratchName[(from + lane) - reach] : 0u)); \
            GroupMemoryBarrierWithGroupSync(); \
            from = to; \
        } \
        uint inclusive = scratchName[from + lane]; \
        total = scratchName[(from + (groupSize)) - 1u]; \
        GroupMemoryBarrierWithGroupSync(); \
        return (inclusive - value); \
    }
// Declares a scan's own scratch and defines `scanFn` over it.
#define PUCK_DECLARE_GROUP_SCAN(scanFn, scratchName, groupSize) \
    groupshared uint scratchName[2u * (groupSize)]; \
    PUCK_DEFINE_GROUP_SCAN(scanFn, scratchName, 0u, groupSize)

#endif
