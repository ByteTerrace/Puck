#ifndef FRAME_SDF_VIEW_TURN_HLSLI
#define FRAME_SDF_VIEW_TURN_HLSLI

// A 3x3 reconstruction crosses one tile at an edge, and two edges at a corner.
// Light a one-tile border around the block on turn so every core sample has a
// complete footprint. The same tile can help its neighbour on another turn.
bool sdfViewsSampleTurn(uint2 tile, uint frames, uint period) {
    uint cycle = frames / period;
    uint phase = frames - (cycle * period);
    // Rotate the class at a fixed phase, even if the period is odd.
    uint turn = (phase + cycle) & 3u;
    uint2 block = uint2(turn & 1u, turn >> 1u);
    // Four 8-tile blocks repeat on a square of side 16. Offset by one before
    // wrapping so the two borders occupy positions zero and nine.
    uint2 local = ((tile + 1u + 8u * block) & 15u);
    return all(local < 10u);
}

#endif
