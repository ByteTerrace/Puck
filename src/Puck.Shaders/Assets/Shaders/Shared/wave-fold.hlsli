// Folds lanes' values into a groupshared word with one atomic a wave rather than one a lane: the wave reduces the values
// its holding lanes offer, and its first lane folds the result. Min, max and or are exact whatever order and grouping
// the lanes fold in, so the word ends as the lanes' own atomics would leave it, on any wave width. Every lane of the wave
// reaches the fold (its wave operation needs them all), a lane that holds no value passing `holds` false; the target is
// a groupshared word or element, which HLSL passes to no function by reference, hence the macros.
#ifndef PUCK_WAVE_FOLD_HLSLI
#define PUCK_WAVE_FOLD_HLSLI

#define PUCK_WAVE_FOLD_MIN(target, value, holds) { \
    uint puckFolded = WaveActiveMin((holds) ? (uint)(value) : 0xFFFFFFFFu); \
    if (WaveIsFirstLane() && (puckFolded != 0xFFFFFFFFu)) { InterlockedMin((target), puckFolded); } \
}
#define PUCK_WAVE_FOLD_MAX(target, value, holds) { \
    uint puckFolded = WaveActiveMax((holds) ? (uint)(value) : 0u); \
    if (WaveIsFirstLane() && (puckFolded != 0u)) { InterlockedMax((target), puckFolded); } \
}
#define PUCK_WAVE_FOLD_OR(target, value, holds) { \
    uint puckFolded = WaveActiveBitOr((holds) ? (uint)(value) : 0u); \
    if (WaveIsFirstLane() && (puckFolded != 0u)) { InterlockedOr((target), puckFolded); } \
}

#endif
