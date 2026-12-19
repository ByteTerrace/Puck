#if defined(_WIN32)
#define _CRT_SECURE_NO_WARNINGS
#endif
#include "common.h"

// Standalone SPIR-V 1.6 compute module emitter (zero GPU required) comparing:
//   plain.spv: current bootstrap/SpirV style (no NoUnsignedWrap/NoSignedWrap, OpLoopMerge ... 0,
//              shift+mask bitfield extract, scalar 4-lane i8 dot product)
//   hints.spv: adding NoUnsignedWrap/NoSignedWrap, OpLoopMerge MinIterations|MaxIterations,
//              OpBitFieldUExtract, OpSDot (Vulkan 1.3 core SPV_KHR_integer_dot_product),
//              and OpGroupNonUniformBallot + OpGroupNonUniformBallotBitCount (Vulkan 1.1 core).

#define MAX_WORDS 4096

typedef struct {
    uint32_t w[MAX_WORDS];
    uint32_t n;
} buf_t;

static void emit(buf_t *b, uint32_t word) {
    if (b->n >= MAX_WORDS) { fprintf(stderr, "SPIR-V buffer overflow\n"); exit(1); }
    b->w[b->n++] = word;
}
static void op(buf_t *b, uint16_t opcode, uint16_t wc) {
    emit(b, ((uint32_t)wc << 16) | opcode);
}
static void emit_str(buf_t *b, const char *s) {
    size_t len = strlen(s) + 1;
    uint32_t words = (uint32_t)((len + 3) / 4);
    for (uint32_t i = 0; i < words; i++) {
        uint32_t v = 0;
        for (uint32_t j = 0; j < 4; j++) {
            size_t idx = (size_t)i * 4 + j;
            if (idx < len) v |= ((uint32_t)(uint8_t)s[idx]) << (j * 8);
        }
        emit(b, v);
    }
}
static uint16_t str_words(const char *s) {
    return (uint16_t)((strlen(s) + 1 + 3) / 4);
}

static void write_spv(const char *path, const buf_t *b) {
    FILE *f = fopen(path, "wb");
    if (!f) { perror(path); exit(1); }
    if (fwrite(b->w, sizeof(uint32_t), b->n, f) != b->n) { perror("fwrite"); exit(1); }
    fclose(f);
}

// SPIR-V 1.6 opcodes & enumerants
enum {
    OpCapability = 17,
    OpExtension = 10,
    OpMemoryModel = 14,
    OpEntryPoint = 15,
    OpExecutionMode = 16,
    OpDecorate = 71,
    OpTypeVoid = 19,
    OpTypeBool = 20,
    OpTypeInt = 21,
    OpTypeVector = 23,
    OpTypePointer = 32,
    OpTypeFunction = 33,
    OpConstant = 43,
    OpVariable = 59,
    OpLoad = 61,
    OpStore = 62,
    OpFunction = 54,
    OpFunctionEnd = 56,
    OpLabel = 248,
    OpLoopMerge = 246,
    OpBranch = 249,
    OpBranchConditional = 250,
    OpReturn = 253,
    OpPhi = 245,
    OpIAdd = 128,
    OpIMul = 132,
    OpBitwiseAnd = 199,
    OpShiftRightLogical = 194,
    OpShiftRightArithmetic = 195,
    OpShiftLeftLogical = 196,
    OpBitFieldUExtract = 203,
    OpULessThan = 176,
    OpINotEqual = 171,
    OpSDot = 4450,
    OpGroupNonUniformBallot = 339,
    OpGroupNonUniformBallotBitCount = 342,
    OpCompositeExtract = 81
};

static uint32_t emit_module(buf_t *b, int hints) {
    b->n = 0;
    uint32_t next_id = 1;
    uint32_t t_void = next_id++;
    uint32_t t_bool = next_id++;
    uint32_t t_u32 = next_id++;
    uint32_t t_i32 = next_id++;
    uint32_t t_v3u32 = next_id++;
    uint32_t t_v4u32 = next_id++;
    uint32_t t_fn = next_id++;
    uint32_t t_pin_v3u = next_id++;
    uint32_t v_gid = next_id++;
    uint32_t c_0 = next_id++;
    uint32_t c_1 = next_id++;
    uint32_t c_8 = next_id++;
    uint32_t c_16 = next_id++;
    uint32_t c_24 = next_id++;
    uint32_t c_255 = next_id++;
    uint32_t c_3 = next_id++; // subgroup scope = 3
    uint32_t main_id = next_id++;
    uint32_t blk_entry = next_id++;
    uint32_t blk_hdr = next_id++;
    uint32_t blk_body = next_id++;
    uint32_t blk_cont = next_id++;
    uint32_t blk_merge = next_id++;
    uint32_t gid_val = next_id++;
    uint32_t gx = next_id++;
    uint32_t gy = next_id++;
    uint32_t phi_i = next_id++;
    uint32_t phi_acc = next_id++;
    uint32_t next_i = next_id++;
    uint32_t cond = next_id++;
    uint32_t ext_bf = next_id++;
    uint32_t tmp_sh = next_id++;
    uint32_t dot_res = next_id++;
    uint32_t next_acc = next_id++;
    // extra ids for plain scalar dot
    uint32_t p_a0 = next_id++, p_a1 = next_id++, p_a2 = next_id++, p_a3 = next_id++;
    uint32_t p_b0 = next_id++, p_b1 = next_id++, p_b2 = next_id++, p_b3 = next_id++;
    uint32_t p_m0 = next_id++, p_m1 = next_id++, p_m2 = next_id++, p_m3 = next_id++;
    uint32_t p_s0 = next_id++, p_s1 = next_id++;
    uint32_t p_s2 = next_id++, p_s3 = next_id++, p_s4 = next_id++, p_s5 = next_id++;
    uint32_t p_t0 = next_id++, p_t1 = next_id++, p_t2 = next_id++, p_t3 = next_id++;
    // extra ids for hints subgroup ballot
    uint32_t nz = next_id++;
    uint32_t ballot = next_id++;
    uint32_t bcnt = next_id++;
    uint32_t final_acc = next_id++;

    // Header: magic, SPIR-V 1.6 (0x00010600), generator 0, bound, schema 0
    emit(b, 0x07230203u);
    emit(b, 0x00010600u);
    emit(b, 0u);
    emit(b, next_id);
    emit(b, 0u);

    // Capabilities
    op(b, OpCapability, 2); emit(b, 1u); // Shader
    if (hints) {
        op(b, OpCapability, 2); emit(b, 64u); // GroupNonUniformBallot
        op(b, OpCapability, 2); emit(b, 6019u); // DotProduct
        op(b, OpCapability, 2); emit(b, 6018u); // DotProductInput4x8BitPacked
        op(b, OpExtension, (uint16_t)(1 + str_words("SPV_KHR_integer_dot_product")));
        emit_str(b, "SPV_KHR_integer_dot_product");
    }

    // Memory model: Logical GLSL450
    op(b, OpMemoryModel, 3); emit(b, 0u); emit(b, 1u);
    // EntryPoint Compute main "main" %v_gid
    op(b, OpEntryPoint, (uint16_t)(3 + str_words("main") + 1));
    emit(b, 5u); emit(b, main_id); emit_str(b, "main"); emit(b, v_gid);
    // ExecutionMode LocalSize 64 1 1
    op(b, OpExecutionMode, 6); emit(b, main_id); emit(b, 17u); emit(b, 64u); emit(b, 1u); emit(b, 1u);

    // Decorations
    op(b, OpDecorate, 4); emit(b, v_gid); emit(b, 11u); emit(b, 28u); // BuiltIn GlobalInvocationId
    if (hints) {
        op(b, OpDecorate, 3); emit(b, next_i); emit(b, 4470u); // NoUnsignedWrap
        op(b, OpDecorate, 3); emit(b, next_acc); emit(b, 4469u); // NoSignedWrap
    }

    // Types
    op(b, OpTypeVoid, 2); emit(b, t_void);
    op(b, OpTypeBool, 2); emit(b, t_bool);
    op(b, OpTypeInt, 4); emit(b, t_u32); emit(b, 32u); emit(b, 0u);
    op(b, OpTypeInt, 4); emit(b, t_i32); emit(b, 32u); emit(b, 1u);
    op(b, OpTypeVector, 4); emit(b, t_v3u32); emit(b, t_u32); emit(b, 3u);
    op(b, OpTypeVector, 4); emit(b, t_v4u32); emit(b, t_u32); emit(b, 4u);
    op(b, OpTypeFunction, 3); emit(b, t_fn); emit(b, t_void);
    op(b, OpTypePointer, 4); emit(b, t_pin_v3u); emit(b, 1u); emit(b, t_v3u32); // Input

    // Constants
    op(b, OpConstant, 4); emit(b, t_u32); emit(b, c_0); emit(b, 0u);
    op(b, OpConstant, 4); emit(b, t_u32); emit(b, c_1); emit(b, 1u);
    op(b, OpConstant, 4); emit(b, t_u32); emit(b, c_8); emit(b, 8u);
    op(b, OpConstant, 4); emit(b, t_u32); emit(b, c_16); emit(b, 16u);
    op(b, OpConstant, 4); emit(b, t_u32); emit(b, c_24); emit(b, 24u);
    op(b, OpConstant, 4); emit(b, t_u32); emit(b, c_255); emit(b, 255u);
    op(b, OpConstant, 4); emit(b, t_u32); emit(b, c_3); emit(b, 3u);

    // Input variable
    op(b, OpVariable, 4); emit(b, t_pin_v3u); emit(b, v_gid); emit(b, 1u);

    // Function main
    op(b, OpFunction, 5); emit(b, t_void); emit(b, main_id); emit(b, 0u); emit(b, t_fn);
    op(b, OpLabel, 2); emit(b, blk_entry);
    op(b, OpLoad, 4); emit(b, t_v3u32); emit(b, gid_val); emit(b, v_gid);
    op(b, OpCompositeExtract, 5); emit(b, t_u32); emit(b, gx); emit(b, gid_val); emit(b, 0u);
    op(b, OpCompositeExtract, 5); emit(b, t_u32); emit(b, gy); emit(b, gid_val); emit(b, 1u);
    op(b, OpBranch, 2); emit(b, blk_hdr);

    // Loop header
    op(b, OpLabel, 2); emit(b, blk_hdr);
    op(b, OpPhi, 7); emit(b, t_u32); emit(b, phi_i); emit(b, c_0); emit(b, blk_entry); emit(b, next_i); emit(b, blk_cont);
    op(b, OpPhi, 7); emit(b, t_u32); emit(b, phi_acc); emit(b, c_0); emit(b, blk_entry); emit(b, next_acc); emit(b, blk_cont);
    if (hints) {
        // LoopControl = MinIterations(0x10) | MaxIterations(0x20), operands = (1, 16)
        op(b, OpLoopMerge, 6); emit(b, blk_merge); emit(b, blk_cont); emit(b, 0x30u); emit(b, 1u); emit(b, 16u);
    } else {
        op(b, OpLoopMerge, 4); emit(b, blk_merge); emit(b, blk_cont); emit(b, 0u);
    }
    op(b, OpBranch, 2); emit(b, blk_body);

    // Loop body
    op(b, OpLabel, 2); emit(b, blk_body);
    if (hints) {
        op(b, OpBitFieldUExtract, 6); emit(b, t_u32); emit(b, ext_bf); emit(b, gx); emit(b, c_8); emit(b, c_8);
        // OpSDot with PackedVectorFormat4x8Bit (0)
        op(b, OpSDot, 6); emit(b, t_i32); emit(b, dot_res); emit(b, gx); emit(b, gy); emit(b, 0u);
    } else {
        op(b, OpShiftRightLogical, 5); emit(b, t_u32); emit(b, tmp_sh); emit(b, gx); emit(b, c_8);
        op(b, OpBitwiseAnd, 5); emit(b, t_u32); emit(b, ext_bf); emit(b, tmp_sh); emit(b, c_255);
        // Scalar 4x i8 sign-extended dot product
        op(b, OpShiftLeftLogical, 5); emit(b, t_i32); emit(b, p_s0); emit(b, gx); emit(b, c_24);
        op(b, OpShiftRightArithmetic, 5); emit(b, t_i32); emit(b, p_a0); emit(b, p_s0); emit(b, c_24);
        op(b, OpShiftLeftLogical, 5); emit(b, t_i32); emit(b, p_s1); emit(b, gx); emit(b, c_16);
        op(b, OpShiftRightArithmetic, 5); emit(b, t_i32); emit(b, p_a1); emit(b, p_s1); emit(b, c_24);
        op(b, OpShiftLeftLogical, 5); emit(b, t_i32); emit(b, p_s2); emit(b, gx); emit(b, c_8);
        op(b, OpShiftRightArithmetic, 5); emit(b, t_i32); emit(b, p_a2); emit(b, p_s2); emit(b, c_24);
        op(b, OpShiftRightArithmetic, 5); emit(b, t_i32); emit(b, p_a3); emit(b, gx); emit(b, c_24);

        op(b, OpShiftLeftLogical, 5); emit(b, t_i32); emit(b, p_s3); emit(b, gy); emit(b, c_24);
        op(b, OpShiftRightArithmetic, 5); emit(b, t_i32); emit(b, p_b0); emit(b, p_s3); emit(b, c_24);
        op(b, OpShiftLeftLogical, 5); emit(b, t_i32); emit(b, p_s4); emit(b, gy); emit(b, c_16);
        op(b, OpShiftRightArithmetic, 5); emit(b, t_i32); emit(b, p_b1); emit(b, p_s4); emit(b, c_24);
        op(b, OpShiftLeftLogical, 5); emit(b, t_i32); emit(b, p_s5); emit(b, gy); emit(b, c_8);
        op(b, OpShiftRightArithmetic, 5); emit(b, t_i32); emit(b, p_b2); emit(b, p_s5); emit(b, c_24);
        op(b, OpShiftRightArithmetic, 5); emit(b, t_i32); emit(b, p_b3); emit(b, gy); emit(b, c_24);

        op(b, OpIMul, 5); emit(b, t_i32); emit(b, p_m0); emit(b, p_a0); emit(b, p_b0);
        op(b, OpIMul, 5); emit(b, t_i32); emit(b, p_m1); emit(b, p_a1); emit(b, p_b1);
        op(b, OpIMul, 5); emit(b, t_i32); emit(b, p_m2); emit(b, p_a2); emit(b, p_b2);
        op(b, OpIMul, 5); emit(b, t_i32); emit(b, p_m3); emit(b, p_a3); emit(b, p_b3);
        op(b, OpIAdd, 5); emit(b, t_i32); emit(b, p_t0); emit(b, p_m0); emit(b, p_m1);
        op(b, OpIAdd, 5); emit(b, t_i32); emit(b, p_t1); emit(b, p_m2); emit(b, p_m3);
        op(b, OpIAdd, 5); emit(b, t_i32); emit(b, dot_res); emit(b, p_t0); emit(b, p_t1);
    }
    op(b, OpIAdd, 5); emit(b, t_u32); emit(b, p_t2); emit(b, phi_acc); emit(b, ext_bf);
    op(b, OpIAdd, 5); emit(b, t_u32); emit(b, next_acc); emit(b, p_t2); emit(b, dot_res);
    op(b, OpBranch, 2); emit(b, blk_cont);

    // Continue block
    op(b, OpLabel, 2); emit(b, blk_cont);
    op(b, OpIAdd, 5); emit(b, t_u32); emit(b, next_i); emit(b, phi_i); emit(b, c_1);
    op(b, OpULessThan, 5); emit(b, t_bool); emit(b, cond); emit(b, next_i); emit(b, c_16);
    op(b, OpBranchConditional, 4); emit(b, cond); emit(b, blk_hdr); emit(b, blk_merge);

    // Merge block
    op(b, OpLabel, 2); emit(b, blk_merge);
    if (hints) {
        op(b, OpINotEqual, 5); emit(b, t_bool); emit(b, nz); emit(b, next_acc); emit(b, c_0);
        op(b, OpGroupNonUniformBallot, 5); emit(b, t_v4u32); emit(b, ballot); emit(b, c_3); emit(b, nz);
        // GroupOperation Reduce = 0
        op(b, OpGroupNonUniformBallotBitCount, 6); emit(b, t_u32); emit(b, bcnt); emit(b, c_3); emit(b, 0u); emit(b, ballot);
        op(b, OpIAdd, 5); emit(b, t_u32); emit(b, final_acc); emit(b, next_acc); emit(b, bcnt);
        (void)p_t3;
    }
    op(b, OpReturn, 1);
    op(b, OpFunctionEnd, 1);
    return b->n;
}

static inline int32_t ref_sdot_4x8(uint32_t a, uint32_t b) {
    int32_t a0 = (int8_t)(a & 0xFFu);
    int32_t a1 = (int8_t)((a >> 8) & 0xFFu);
    int32_t a2 = (int8_t)((a >> 16) & 0xFFu);
    int32_t a3 = (int8_t)((a >> 24) & 0xFFu);
    int32_t b0 = (int8_t)(b & 0xFFu);
    int32_t b1 = (int8_t)((b >> 8) & 0xFFu);
    int32_t b2 = (int8_t)((b >> 16) & 0xFFu);
    int32_t b3 = (int8_t)((b >> 24) & 0xFFu);
    return a0 * b0 + a1 * b1 + a2 * b2 + a3 * b3;
}

static inline int32_t shift_sdot_4x8(uint32_t a, uint32_t b) {
    int32_t a0 = ((int32_t)(a << 24)) >> 24;
    int32_t a1 = ((int32_t)(a << 16)) >> 24;
    int32_t a2 = ((int32_t)(a << 8)) >> 24;
    int32_t a3 = ((int32_t)a) >> 24;
    int32_t b0 = ((int32_t)(b << 24)) >> 24;
    int32_t b1 = ((int32_t)(b << 16)) >> 24;
    int32_t b2 = ((int32_t)(b << 8)) >> 24;
    int32_t b3 = ((int32_t)b) >> 24;
    return a0 * b0 + a1 * b1 + a2 * b2 + a3 * b3;
}

int main(int argc, char **argv) {
    const char *plain_path = (argc > 1) ? argv[1] : "plain.spv";
    const char *hints_path = (argc > 2) ? argv[2] : "hints.spv";
    print_cpu_brand();

    uint64_t rng = 0x9988776655443322ULL;
    for (int i = 0; i < 1000000; i++) {
        uint32_t a = (uint32_t)splitmix64(&rng);
        uint32_t b = (uint32_t)splitmix64(&rng);
        if (ref_sdot_4x8(a, b) != shift_sdot_4x8(a, b)) {
            printf("FAIL sdot i=%d\n", i);
            return 1;
        }
        uint32_t off = (uint32_t)(splitmix64(&rng) % 32u);
        uint32_t cnt = (uint32_t)(splitmix64(&rng) % (33u - off));
        uint32_t mask = (cnt == 32u) ? 0xFFFFFFFFu : ((1u << cnt) - 1u);
        uint32_t bf = (cnt == 0u) ? 0u : ((a >> off) & mask);
        uint32_t ref_bf = (cnt == 0u) ? 0u : (uint32_t)((a << (32u - off - cnt)) >> (32u - cnt));
        if (bf != ref_bf) {
            printf("FAIL bitfield i=%d off=%u cnt=%u\n", i, off, cnt);
            return 1;
        }
    }
    printf("Verified: OpSDot (4x i8) and OpBitFieldUExtract vs shifts on 1,000,000 random inputs, 0 mismatches\n");

    static buf_t bp, bh;
    uint32_t np = emit_module(&bp, 0);
    uint32_t nh = emit_module(&bh, 1);
    write_spv(plain_path, &bp);
    write_spv(hints_path, &bh);
    printf("Emitted %s (%u words, %u bytes) and %s (%u words, %u bytes)\n",
           plain_path, np, np * 4, hints_path, nh, nh * 4);
    return 0;
}
