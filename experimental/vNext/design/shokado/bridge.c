// Pin the native layout here. C# issues the IR builder calls, verifier and optimizer itself.
#include <stdlib.h>
#include "skd_host.h"
#include "skd_ir_image.h"
#include "skd_ir_verify.h"
#include "skd_gen.h"

typedef const SKDType *Type;
typedef SKDIROperand Op;
_Static_assert(sizeof(Op) == 12, "managed operand ABI");
typedef struct {
    SKDIRBuilder builder;
    SKDIRModule module;
    Host host;
    SKDBufferStream buffer;
} Session;

typedef struct {
    SKDIRModule *module;
    SKDContext *ctx;
    Type i, f, u, b, v2, v4, u3, result, buffer, element;
    unsigned input, vertex, dispatch, sub, eq, select, mul, add, extract, construct, access, store, iadd;
} Api;

SKD_API Session *open_session(void) {
    Session *s = calloc(1, sizeof *s);
    if (s) host_init(&s->host);
    return s;
}

SKD_API void close_session(Session *s) {
    host_fini(&s->host);
    free(s);
}

static Type ref(Session *s, Type target, SKDSpace space) {
    Type t = NULL;
    skd_type_intern_ref(&s->module.types, &s->host.context, target, space, &t);
    return t;
}

// 1 = vertex, 2 = fragment, 3 = compute, as in tab/ir_stage.inl.
SKD_API int begin_shader(Session *s, unsigned stage, Api *api) {
    SKDContext *c = &s->host.context;
    SKDIRBuilder *b = &s->builder;
    SKDTypeTable *t = &s->module.types;
    skd_ir_module_init(&s->module, c);
    skd_buffer_stream_init(&s->buffer, c, &s->host.heap);
    skd_ir_builder_init(b, &s->module, c);
    Api a = { &s->module, c, &SKD_TYPE_I32, &SKD_TYPE_F32, &SKD_TYPE_U32, &SKD_TYPE_B32,
        NULL, NULL, NULL, &SKD_TYPE_VOID, NULL, NULL,
        SKD_IR_INPUT, SKD_IR_CONTEXT_VERTEXID, SKD_IR_CONTEXT_DISPATCHTHREADID,
        SKD_IR_ISUB, SKD_IR_IEQ, SKD_IR_SELECT, SKD_IR_FMUL, SKD_IR_FADD, SKD_IR_EXTRACT,
        SKD_IR_CONSTRUCT, SKD_IR_ACCESS, SKD_IR_STORE, SKD_IR_IADD };
    const int graphics = stage != SKD_IR_STAGE_COMPUTE;
    if (graphics) {
        if (!skd_type_intern_vector(t,c,skd_type_scalar_of(a.f),4,&a.v4) ||
            !skd_type_intern_vector(t,c,skd_type_scalar_of(a.f),2,&a.v2)) return 1;
        const SKDString name = SKD_STRING("value");
        SKDStructSpec spec = { SKD_STRING("Output"), { &a.v4, 1 }, &name };
        if (!skd_type_make_struct(t,c,b->allocator,&spec,&a.result)) return 1;
        SKDIRBinding push = { 0, SKD_IR_BIND_IMMEDIATE };
        skd_ir_global_bind(b, SKD_STRING("offset"), a.v2, push);
        push.number = 8;
        skd_ir_global_bind(b, SKD_STRING("scale"), a.f, push);
        push.number = 16;
        skd_ir_global_bind(b, SKD_STRING("colour"), a.v4, push);
    } else {
        Type array;
        if (!skd_type_intern_vector(t,c,skd_type_scalar_of(a.u),3,&a.u3) ||
            !skd_type_intern_array(t,c,a.u,64,&array)) return 1;
        SKDIRBinding ssbo = { 0, SKD_IR_BIND_STORAGE };
        skd_ir_global_bind(b, SKD_STRING("dst"), array, ssbo);
        a.buffer = ref(s,array,SKD_SPACE_STORAGE);
        a.element = ref(s,a.u,SKD_SPACE_STORAGE);
        if (!a.buffer || !a.element) return 1;
    }
    Type sig;
    SKDSigSpec signature = { a.result };
    if (!skd_type_make_sig(t,c,&signature,&sig)) return 1;
    SKDIRFunction *fn = skd_ir_function_begin(b, SKD_STRING("main"), sig, SKD_IR_LINKAGE_EXPORT, false);
    fn->stage = stage;
    fn->stages = 1u << stage;
    fn->workgroup[0] = graphics ? 1 : 64;
    fn->workgroup[1] = fn->workgroup[2] = 1;
    if (graphics) {
        SKDIRBinding output = { 0, SKD_IR_BIND_COLOR };
        if (stage == SKD_IR_STAGE_VERTEX) {
            output.kind = SKD_IR_BIND_BUILTIN;
            output.number = SKD_IR_BUILTIN_POSITION;
        }
        skd_slice_new(c,&fn->outputs,b->allocator,&output,1);
    }
    *api = a;
    return b->status;
}

SKD_API Op push_load(Session *s, unsigned id, Type t) {
    SKDIRBuilder *b = &s->builder;
    Op ptr = skd_ir_build_unary(b,SKD_IR_GLOBAL,ref(s,t,SKD_SPACE_CONSTANT),skd_ir_literal(id));
    return skd_ir_build_unary(b,SKD_IR_LOAD,t,ptr);
}

SKD_API Op storage(Session *s, Type t) {
    return skd_ir_build_unary(&s->builder,SKD_IR_GLOBAL,t,skd_ir_literal(0));
}

SKD_API int finish_shader(Session *s, Op *result) {
    SKDIRBuilder *b = &s->builder;
    skd_ir_build_terminator(b,SKD_IR_RETURN,result,result ? 1 : 0);
    skd_ir_function_end(b);
    int status = skd_ir_builder_finish(b);
    skd_ir_builder_fini(b);
    return status;
}

SKD_API int emit_shader(Session *s, unsigned opt, unsigned target, unsigned char **data, int *length) {
    SKDGenOptions gen = skd_gen_default_options();
    if (target == 1) {
        gen.target = SKD_STRING("DXIL");
        gen.environment = SKD_STRING("sm6.9");
    } else if (target == 2) {
        gen.target = SKD_STRING("AIR");
        gen.environment = SKD_STRING("macos14");
    } else {
        gen.target = SKD_STRING("SPIRV");
        gen.environment = SKD_STRING("vulkan1.3");
    }
    gen.entry = SKD_STRING("main");
    gen.opt = opt ? SKD_OPT_ALL : 0;
    SKDStatus status = skd_gen(&gen,&s->module,&s->buffer.stream,&s->host.context);
    if (status) return status;
    SKDString bytes;
    status = skd_buffer_stream_result(&s->buffer,&bytes);
    if (!status) {
        *data = skd_slice_data(bytes);
        *length = (int)skd_string_length(bytes);
    }
    return status;
}

SKD_API void release_shader(Session *s) {
    skd_buffer_stream_fini(&s->buffer);
    skd_ir_module_fini(&s->module);
}

// Exercise image_read's real serialization contract (mutable, aligned, live through fini).
SKD_API int round_trip(Session *s, int variant) {
    SKDContext *c = &s->host.context;
    SKDIRModule m;
    SKDBufferStream buf;
    SKDString bytes;
    SKDStatus status = skd_ir_image_write(&s->module,skd_buffer_stream_init(&buf,c,&s->host.heap),c);
    if (status || skd_buffer_stream_result(&buf,&bytes)) return -1;
    size_t n = skd_string_length(bytes);
    skd_ir_module_init(&m,c);
    SKDUint8 *p = skd_alloc(c,&m.arena.allocator,n,16,false);
    if (!p) return -1;
    skd_memory_copy(p,skd_slice_data(bytes),n);
    skd_buffer_stream_fini(&buf);
    if (variant == 1) n = 0;
    if (variant == 2) n--;
    if (variant == 3) p[0] ^= 1;
    status = skd_ir_image_read(&m,skd_string_make(p,n),c);
    if (!status) status = skd_ir_verify(&m,c);
    skd_ir_module_fini(&m);
    return status;
}
