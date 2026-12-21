using Puck.Pir;
using Kind = Puck.Formats.Kind;

namespace Puck.SpirV;

/// <summary>
/// Encodes a verified <see cref="Cfg"/> as a SPIR-V 1.6 module for Vulkan 1.3 (<c>Shader</c>, <c>Logical</c>, <c>GLSL450</c>).
/// </summary>
/// <remarks>
/// Emits a single <c>main</c> entry point listing all referenced globals. Push constants use a <c>Block</c>-decorated struct
/// with explicit member offsets in <c>PushConstant</c> storage; shown frame data uses a read-only <c>StorageBuffer</c> at descriptor set 0, binding 0.
/// </remarks>
sealed class Emitter {
    // SPIR-V enumerants (SPIR-V 1.6 §3): storage classes, decorations, built-ins, execution models and modes.
    const uint Input = 1, Output = 3, PushConstant = 9, BlockDecoration = 2, BuiltIn = 11, Location = 30, Offset = 35, Flat = 14,
        StorageBuffer = 12, ArrayStride = 6, NonWritable = 24, BoundTo = 33, DescriptorSet = 34;

    readonly Assembler asm = new();
    readonly Dictionary<Val, uint> ids = [];
    readonly Dictionary<Block, uint> labels = [];
    uint glsl;

    public static byte[] Emit(Cfg cfg, EntryInterface iface) => new Emitter().Write(cfg, iface);

    bool integers64;
    readonly Dictionary<Kind, uint> pairs = [];

    uint Type(PType t) {
        if (t.Width >= 64 && !integers64) {
            asm.Capability(11); // Int64
            integers64 = true;
        }
        if (t.Width == 128) {
            if (!pairs.TryGetValue(t.Kind, out var pair)) {
                var word = asm.TypeInt(64, t.IsSigned);
                pairs[t.Kind] = pair = asm.TypeStruct(word, word);
            }
            return pair;
        }
        var scalar = t.Kind switch {
            Kind.Bool => asm.TypeBool(),
            Kind.I32 => asm.TypeInt(32, true),
            Kind.U32 => asm.TypeInt(32, false),
            Kind.Float32 => asm.TypeFloat(32),
            Kind.I64 or Kind.Fixed64 or Kind.Unit64 => asm.TypeInt(64, true),
            Kind.U64 => asm.TypeInt(64, false),
            Kind.U8 or Kind.I8 or Kind.U16 or Kind.I16 or Kind.Fixed32 or Kind.Snorm16 or Kind.Float16 or Kind.U128 or Kind.I128 or Kind.U256 or Kind.I256 or Kind.Open or Kind.Ptr => throw new BackEndDefect($"Unsupported type `{t}` reached SPIR-V emission"),
        };
        return t.IsVector ? asm.TypeVector(scalar, (uint)t.Lanes) : scalar;
    }

    uint Ref(Val v) {
        if (v.IsConstant) {
            var scalar = v.Type.Element;
            uint Lane(ulong bits) => scalar.Kind == Kind.Bool ? asm.ConstantBool(Type(scalar), bits != 0) : scalar.Width == 64 ? asm.Constant64(Type(scalar), bits) : asm.Constant(Type(scalar), (uint)bits);
            return v.Type.IsVector ? asm.ConstantComposite(Type(v.Type), [.. v.Lanes!.Select(Lane)]) : Lane(v.Lanes![0]);
        }
        if (!ids.TryGetValue(v, out var id)) {
            id = asm.Id();
            ids[v] = id;
        }
        return id;
    }

    uint Label(Block b) {
        if (!labels.TryGetValue(b, out var id)) {
            id = asm.Id();
            labels[b] = id;
        }
        return id;
    }

    static (uint Model, string Name) Model(Stage s) => s switch {
        Stage.Vertex => (0, "vertex"),
        Stage.Fragment => (4, "fragment"),
        Stage.Compute => (5, "compute"),
        Stage.None => throw new BackEndDefect("SPIR-V emission requires a supported shader stage"),
    };

    static uint BuiltInOf(string name) => name switch {
        "position" => 0,
        "frag_coord" => 15,
        "frag_depth" => 22,
        "vertex_index" => 42,
        "instance_index" => 43,
        "global_id" => 28,
        "local_id" => 27,
        "group_id" => 26,
        _ => throw new BackEndDefect($"No SPIR-V built-in for `@{name}`"),
    };

    uint Interface(Binding b, PType t, uint storage, bool flat) {
        var v = asm.Variable(asm.TypePointer(storage, Type(t)), storage);
        if (b.Location >= 0) {
            asm.Decorate(v, Location, (uint)b.Location);
            if (flat) {
                asm.Decorate(v, Flat);
            }
        } else {
            asm.Decorate(v, BuiltIn, BuiltInOf(b.Builtin));
        }
        return v;
    }

    byte[] Write(Cfg cfg, EntryInterface iface) {
        asm.Capability(1);                      // Shader
        asm.MemoryModel(0, 1);                  // Logical GLSL450
        var inputs = iface.Inputs.Select(x => Interface(x.Binding, x.Type, Input, iface.Stage == Stage.Fragment && !x.Type.IsFloat)).ToList();
        var outputs = iface.Outputs.Where(x => iface.Stage != Stage.Compute).Select(x => Interface(x.Binding, x.Type, Output, false)).ToList();
        uint pushVar = 0, pushStruct = 0;
        if (iface.Push is { } p) {
            pushStruct = asm.TypeStruct([.. p.Members.Select(m => Type(m.Type))]);
            asm.Decorate(pushStruct, BlockDecoration);
            for (var i = 0; i < p.Members.Count; i++) {
                asm.MemberDecorate(pushStruct, (uint)i, Offset, (uint)p.Members[i].Offset);
            }
            pushVar = asm.Variable(asm.TypePointer(PushConstant, pushStruct), PushConstant);
        }
        var blocks = cfg.ReversePostorder().ToList();
        uint array = 0;
        uint Buffer(uint binding, bool writable) {
            // Each binding has its own block. Both blocks use the same array type.
            if (array == 0) {
                array = asm.TypeRuntimeArray(Type(PType.U32));
                asm.Decorate(array, ArrayStride, 4);
            }
            var block = asm.TypeStruct(array);
            asm.Decorate(block, BlockDecoration);
            if (!writable) asm.MemberDecorate(block, 0, NonWritable);
            asm.MemberDecorate(block, 0, Offset, 0);
            var words = asm.Variable(asm.TypePointer(StorageBuffer, block), StorageBuffer);
            asm.Decorate(words, DescriptorSet, 0);
            asm.Decorate(words, BoundTo, binding);
            return words;
        }
        var words = blocks.Any(b => b.Body.Any(n => n is LoadShown { Computed: false })) ? Buffer(0, false) : 0;
        var computed = blocks.Any(b => b.Body.Any(n => n is StoreWord or LoadShown { Computed: true })) ? Buffer(1, iface.Stage == Stage.Compute) : 0;
        var main = asm.Id();
        var (model, _) = Model(iface.Stage);
        asm.EntryPoint(model, main, "main", [.. inputs, .. outputs, .. new[] { pushVar, words, computed }.Where(v => v != 0)]);
        if (iface.Stage == Stage.Fragment) {
            asm.ExecutionMode(main, 7);         // OriginUpperLeft
            if (iface.Outputs.Any(x => x.Binding.Builtin == "frag_depth")) {
                asm.ExecutionMode(main, 12);    // DepthReplacing
                asm.ExecutionMode(main, 15);    // DepthLess: the shader guarantees depth is no greater than rasterized depth.
            }
        } else if (iface.Stage == Stage.Compute) {
            asm.ExecutionMode(main, 17, [.. iface.LocalSize.Select(n => (uint)n)]);   // LocalSize
        }
        var voidType = asm.TypeVoid();
        asm.Code(Ops.Function, voidType, main, 0, asm.TypeFunction(voidType));
        foreach (var b in blocks) {
            asm.Code(Ops.Label, Label(b));
            foreach (var phi in b.Phis) {
                asm.Code(Ops.Phi, [Type(phi.Result.Type), Ref(phi.Result), .. phi.Incoming.SelectMany(x => new[] { Ref(x.Value), Label(x.From) })]);
            }
            foreach (var n in b.Body) {
                switch (n) {
                    case Compute c:
                        asm.Code(c.Op, [Type(c.Out.Type), Ref(c.Out), .. c.Args.Select(Ref), .. c.Literals]);
                        break;
                    case Glsl g:
                        if (glsl == 0) {
                            glsl = asm.Import("GLSL.std.450");
                        }
                        asm.Code(Ops.ExtInst, [Type(g.Out.Type), Ref(g.Out), glsl, g.Instruction, .. g.Args.Select(Ref)]);
                        break;
                    case LoadInput l:
                        asm.Code(Ops.Load, Type(l.Out.Type), Ref(l.Out), inputs[l.Input]);
                        break;
                    case LoadPush l: {
                        var member = asm.Constant(asm.TypeInt(32, true), (uint)l.Member);
                        var at = asm.Result(Ops.AccessChain, asm.TypePointer(PushConstant, Type(l.Out.Type)), pushVar, member);
                        asm.Code(Ops.Load, Type(l.Out.Type), Ref(l.Out), at);
                        break;
                    }
                    case LoadShown l: {
                        var at = asm.Result(Ops.AccessChain, asm.TypePointer(StorageBuffer, Type(PType.U32)), l.Computed ? computed : words, asm.Constant(asm.TypeInt(32, true), 0), Ref(l.Index));
                        asm.Code(Ops.Load, Type(l.Out.Type), Ref(l.Out), at);
                        break;
                    }
                    case StoreWord s: {
                        var at = asm.Result(Ops.AccessChain, asm.TypePointer(StorageBuffer, Type(PType.U32)), computed, asm.Constant(asm.TypeInt(32, true), 0), Ref(s.Index));
                        asm.Code(Ops.Store, at, Ref(s.Word));
                        break;
                    }
                    case StoreOutput s:
                        asm.Code(Ops.Store, outputs[s.Output], Ref(s.Value));
                        break;
                    default:
                        throw new BackEndDefect($"Missing SPIR-V emission for `{n.GetType().Name}`");
                }
            }
            switch (b.Merge) {
                case SelectionMerge s:
                    asm.Code(Ops.SelectionMerge, Label(s.Block), 0);
                    break;
                case LoopMerge l:
                    asm.Code(Ops.LoopMerge, Label(l.Block), Label(l.Continue), 0);
                    break;
            }
            switch (b.Exit) {
                case Jump j:
                    asm.Code(Ops.Branch, Label(j.To));
                    break;
                case Branch br:
                    asm.Code(Ops.BranchConditional, Ref(br.Condition), Label(br.True), Label(br.False));
                    break;
                case Ret:
                    asm.Code(Ops.Return);
                    break;
                case Dropped:
                    asm.Code(Ops.Kill);
                    break;
            }
        }
        asm.Code(Ops.FunctionEnd);
        return asm.Bytes();
    }
}
