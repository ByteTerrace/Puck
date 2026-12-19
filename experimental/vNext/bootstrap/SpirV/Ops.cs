namespace Puck.SpirV;

/// <summary>How an instruction's operand words read, left to right (SPIR-V 1.6, §3 "Instructions"). The last kind of a
/// shape may be a list (<see cref="Ids"/>, <see cref="Literals"/>), which takes every remaining word.</summary>
public enum Word { Type, Result, Id, Literal, String, Ids, Literals }

/// <summary>The execution models an instruction is legal in (SPIR-V's per-instruction capability and model rules for
/// the ones the subset could meet).</summary>
[Flags]
public enum Stages { Vertex = 1, Fragment = 2, Compute = 4, All = Vertex | Fragment | Compute }

/// <summary>What an instruction does, so the rules can reason about classes instead of opcodes.</summary>
public enum OpEffect { Header, Debug, Annotation, Declare, Value, Read, Write, Address, Control, Call, Function }

/// <summary>One SPIR-V instruction as this back end knows it: its opcode, its operand shape, its effect and the
/// stages it may appear in.</summary>
public sealed record OpInfo(ushort Code, string Name, Word[] Shape, OpEffect Effect, Stages Stages = Stages.All);

/// <summary>
/// The one opcode table (Shokado's idea 2: ir_opcode.inl keeps operand kinds, stage legality and effects in one row
/// per opcode). The assembler checks every instruction it writes against its row, the GPU rules decode every module
/// they read through it, and an opcode without a row is refused: the subset is exactly this table. Numbers and shapes
/// are the SPIR-V 1.6 specification's (Khronos, rev. 4, §3.52).
/// </summary>
public static class Ops {
    public const ushort Name = 5, MemberName = 6, Extension = 10, ExtInstImport = 11, ExtInst = 12, MemoryModel = 14,
        EntryPoint = 15, ExecutionMode = 16, Capability = 17, TypeVoid = 19, TypeBool = 20, TypeInt = 21, TypeFloat = 22,
        TypeVector = 23, TypeArray = 28, TypeRuntimeArray = 29, TypeStruct = 30, TypePointer = 32, TypeFunction = 33, ConstantTrue = 41,
        ConstantFalse = 42, Constant = 43, ConstantComposite = 44, Function = 54, FunctionEnd = 56, FunctionCall = 57,
        Variable = 59, Load = 61, Store = 62, AccessChain = 65, InBoundsAccessChain = 66, Decorate = 71, MemberDecorate = 72,
        CompositeConstruct = 80, CompositeExtract = 81, CompositeInsert = 82, ConvertFToU = 109, ConvertFToS = 110,
        ConvertSToF = 111, ConvertUToF = 112, FConvert = 115, Bitcast = 124, SNegate = 126, FNegate = 127, IAdd = 128,
        FAdd = 129, ISub = 130, FSub = 131, IMul = 132, FMul = 133, Dot = 148, UDiv = 134, SDiv = 135, FDiv = 136, UMod = 137,
        SRem = 138, SMod = 139, FRem = 140, FMod = 141, LogicalEqual = 164, LogicalNotEqual = 165, LogicalOr = 166,
        LogicalAnd = 167, LogicalNot = 168, Select = 169, IEqual = 170, INotEqual = 171, UGreaterThan = 172,
        SGreaterThan = 173, UGreaterThanEqual = 174, SGreaterThanEqual = 175, ULessThan = 176, SLessThan = 177,
        ULessThanEqual = 178, SLessThanEqual = 179, FOrdEqual = 180, FUnordNotEqual = 183, FOrdLessThan = 184,
        FOrdGreaterThan = 186, FOrdLessThanEqual = 188, FOrdGreaterThanEqual = 190, ShiftRightLogical = 194,
        ShiftRightArithmetic = 195, ShiftLeftLogical = 196, BitwiseOr = 197, BitwiseXor = 198, BitwiseAnd = 199, Not = 200, BitCount = 205,
        DPdx = 207, DPdy = 208, Phi = 245, LoopMerge = 246, SelectionMerge = 247, Label = 248, Branch = 249,
        BranchConditional = 250, Kill = 252, Return = 253, ReturnValue = 254, Unreachable = 255;

    static readonly Word[] TR = [Word.Type, Word.Result];
    static readonly Word[] TRIds = [Word.Type, Word.Result, Word.Ids];

    static readonly Word[] UnaryShape = [Word.Type, Word.Result, Word.Id];
    static readonly Word[] BinaryShape = [Word.Type, Word.Result, Word.Id, Word.Id];

    static OpInfo Unary(ushort code, string name, Stages stages = Stages.All) => new(code, name, UnaryShape, OpEffect.Value, stages);
    static OpInfo Binary(ushort code, string name) => new(code, name, BinaryShape, OpEffect.Value);

    /// <summary>Every opcode the subset may contain, by number.</summary>
    public static IReadOnlyDictionary<ushort, OpInfo> Table { get; } = new OpInfo[] {
        new(Name, "OpName", [Word.Id, Word.String], OpEffect.Debug),
        new(MemberName, "OpMemberName", [Word.Id, Word.Literal, Word.String], OpEffect.Debug),
        new(Extension, "OpExtension", [Word.String], OpEffect.Header),
        new(ExtInstImport, "OpExtInstImport", [Word.Result, Word.String], OpEffect.Header),
        new(ExtInst, "OpExtInst", [Word.Type, Word.Result, Word.Id, Word.Literal, Word.Ids], OpEffect.Value),
        new(MemoryModel, "OpMemoryModel", [Word.Literal, Word.Literal], OpEffect.Header),
        new(EntryPoint, "OpEntryPoint", [Word.Literal, Word.Id, Word.String, Word.Ids], OpEffect.Header),
        new(ExecutionMode, "OpExecutionMode", [Word.Id, Word.Literal, Word.Literals], OpEffect.Header),
        new(Capability, "OpCapability", [Word.Literal], OpEffect.Header),
        new(TypeVoid, "OpTypeVoid", [Word.Result], OpEffect.Declare),
        new(TypeBool, "OpTypeBool", [Word.Result], OpEffect.Declare),
        new(TypeInt, "OpTypeInt", [Word.Result, Word.Literal, Word.Literal], OpEffect.Declare),
        new(TypeFloat, "OpTypeFloat", [Word.Result, Word.Literal], OpEffect.Declare),
        new(TypeVector, "OpTypeVector", [Word.Result, Word.Id, Word.Literal], OpEffect.Declare),
        new(TypeArray, "OpTypeArray", [Word.Result, Word.Id, Word.Id], OpEffect.Declare),
        new(TypeRuntimeArray, "OpTypeRuntimeArray", [Word.Result, Word.Id], OpEffect.Declare),
        new(TypeStruct, "OpTypeStruct", [Word.Result, Word.Ids], OpEffect.Declare),
        new(TypePointer, "OpTypePointer", [Word.Result, Word.Literal, Word.Id], OpEffect.Declare),
        new(TypeFunction, "OpTypeFunction", [Word.Result, Word.Id, Word.Ids], OpEffect.Declare),
        new(ConstantTrue, "OpConstantTrue", TR, OpEffect.Declare),
        new(ConstantFalse, "OpConstantFalse", TR, OpEffect.Declare),
        new(Constant, "OpConstant", [Word.Type, Word.Result, Word.Literals], OpEffect.Declare),
        new(ConstantComposite, "OpConstantComposite", TRIds, OpEffect.Declare),
        new(Function, "OpFunction", [Word.Type, Word.Result, Word.Literal, Word.Id], OpEffect.Function),
        new(FunctionEnd, "OpFunctionEnd", [], OpEffect.Function),
        new(FunctionCall, "OpFunctionCall", [Word.Type, Word.Result, Word.Id, Word.Ids], OpEffect.Call),
        new(Variable, "OpVariable", [Word.Type, Word.Result, Word.Literal, Word.Ids], OpEffect.Declare),
        new(Load, "OpLoad", [Word.Type, Word.Result, Word.Id, Word.Literals], OpEffect.Read),
        new(Store, "OpStore", [Word.Id, Word.Id, Word.Literals], OpEffect.Write),
        new(AccessChain, "OpAccessChain", [Word.Type, Word.Result, Word.Id, Word.Ids], OpEffect.Address),
        new(InBoundsAccessChain, "OpInBoundsAccessChain", [Word.Type, Word.Result, Word.Id, Word.Ids], OpEffect.Address),
        new(Decorate, "OpDecorate", [Word.Id, Word.Literal, Word.Literals], OpEffect.Annotation),
        new(MemberDecorate, "OpMemberDecorate", [Word.Id, Word.Literal, Word.Literal, Word.Literals], OpEffect.Annotation),
        new(CompositeConstruct, "OpCompositeConstruct", TRIds, OpEffect.Value),
        new(CompositeExtract, "OpCompositeExtract", [Word.Type, Word.Result, Word.Id, Word.Literals], OpEffect.Value),
        new(CompositeInsert, "OpCompositeInsert", [Word.Type, Word.Result, Word.Id, Word.Id, Word.Literals], OpEffect.Value),
        Unary(ConvertFToU, "OpConvertFToU"), Unary(ConvertFToS, "OpConvertFToS"), Unary(ConvertSToF, "OpConvertSToF"),
        Unary(ConvertUToF, "OpConvertUToF"), Unary(FConvert, "OpFConvert"), Unary(Bitcast, "OpBitcast"),
        Unary(SNegate, "OpSNegate"), Unary(FNegate, "OpFNegate"), Binary(IAdd, "OpIAdd"), Binary(FAdd, "OpFAdd"),
        Binary(ISub, "OpISub"), Binary(FSub, "OpFSub"), Binary(IMul, "OpIMul"), Binary(FMul, "OpFMul"), Binary(Dot, "OpDot"), Binary(UDiv, "OpUDiv"),
        Binary(SDiv, "OpSDiv"), Binary(FDiv, "OpFDiv"), Binary(UMod, "OpUMod"), Binary(SRem, "OpSRem"), Binary(SMod, "OpSMod"),
        Binary(FRem, "OpFRem"), Binary(FMod, "OpFMod"), Binary(LogicalEqual, "OpLogicalEqual"),
        Binary(LogicalNotEqual, "OpLogicalNotEqual"), Binary(LogicalOr, "OpLogicalOr"), Binary(LogicalAnd, "OpLogicalAnd"),
        Unary(LogicalNot, "OpLogicalNot"),
        new(Select, "OpSelect", [Word.Type, Word.Result, Word.Id, Word.Id, Word.Id], OpEffect.Value),
        Binary(IEqual, "OpIEqual"), Binary(INotEqual, "OpINotEqual"),
        Binary(UGreaterThan, "OpUGreaterThan"), Binary(SGreaterThan, "OpSGreaterThan"),
        Binary(UGreaterThanEqual, "OpUGreaterThanEqual"), Binary(SGreaterThanEqual, "OpSGreaterThanEqual"),
        Binary(ULessThan, "OpULessThan"), Binary(SLessThan, "OpSLessThan"), Binary(ULessThanEqual, "OpULessThanEqual"),
        Binary(SLessThanEqual, "OpSLessThanEqual"), Binary(FOrdEqual, "OpFOrdEqual"), Binary(FUnordNotEqual, "OpFUnordNotEqual"),
        Binary(FOrdLessThan, "OpFOrdLessThan"), Binary(FOrdGreaterThan, "OpFOrdGreaterThan"),
        Binary(FOrdLessThanEqual, "OpFOrdLessThanEqual"), Binary(FOrdGreaterThanEqual, "OpFOrdGreaterThanEqual"),
        Binary(ShiftRightLogical, "OpShiftRightLogical"), Binary(ShiftRightArithmetic, "OpShiftRightArithmetic"),
        Binary(ShiftLeftLogical, "OpShiftLeftLogical"), Binary(BitwiseOr, "OpBitwiseOr"), Binary(BitwiseXor, "OpBitwiseXor"),
        Binary(BitwiseAnd, "OpBitwiseAnd"), Unary(Not, "OpNot"), Unary(BitCount, "OpBitCount"),
        Unary(DPdx, "OpDPdx", Stages.Fragment), Unary(DPdy, "OpDPdy", Stages.Fragment),
        new(Phi, "OpPhi", TRIds, OpEffect.Value),
        new(LoopMerge, "OpLoopMerge", [Word.Id, Word.Id, Word.Literals], OpEffect.Control),
        new(SelectionMerge, "OpSelectionMerge", [Word.Id, Word.Literal], OpEffect.Control),
        new(Label, "OpLabel", [Word.Result], OpEffect.Control),
        new(Branch, "OpBranch", [Word.Id], OpEffect.Control),
        new(BranchConditional, "OpBranchConditional", [Word.Id, Word.Id, Word.Id, Word.Literals], OpEffect.Control),
        new(Kill, "OpKill", [], OpEffect.Control, Stages.Fragment),
        new(Return, "OpReturn", [], OpEffect.Control),
        new(ReturnValue, "OpReturnValue", [Word.Id], OpEffect.Control),
        new(Unreachable, "OpUnreachable", [], OpEffect.Control),
    }.ToDictionary(o => o.Code);

    /// <summary>The row for <paramref name="code"/>, or null when the subset does not contain it.</summary>
    public static OpInfo? Find(ushort code) => Table.GetValueOrDefault(code);

    /// <summary>
    /// Reads one instruction's operand words by its shape: each operand with its kind. Throws
    /// <see cref="FormatException"/> when the words do not fit the shape (too few, an unterminated string, extra words
    /// after a fixed shape).
    /// </summary>
    public static List<(Word Kind, uint Value)> Operands(OpInfo info, ReadOnlySpan<uint> words) {
        var result = new List<(Word, uint)>();
        var at = 0;
        foreach (var kind in info.Shape) {
            switch (kind) {
                case Word.Ids or Word.Literals:
                    while (at < words.Length) {
                        result.Add((kind == Word.Ids ? Word.Id : Word.Literal, words[at++]));
                    }
                    break;
                case Word.String: {
                    var ended = false;
                    while (at < words.Length && !ended) {
                        var w = words[at++];
                        result.Add((Word.String, w));
                        ended = (w & 0xFF000000) == 0 || (w & 0xFF0000) == 0 || (w & 0xFF00) == 0 || (w & 0xFF) == 0;
                    }
                    if (!ended) {
                        throw new FormatException($"{info.Name}'s string operand is not terminated");
                    }
                    break;
                }
                default:
                    if (at >= words.Length) {
                        throw new FormatException($"{info.Name} has {words.Length} operand words, fewer than its shape needs");
                    }
                    result.Add((kind, words[at++]));
                    break;
            }
        }
        if (at != words.Length) {
            throw new FormatException($"{info.Name} has {words.Length - at} words past its shape");
        }
        return result;
    }
}
