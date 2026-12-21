using System.Text;

namespace Puck.SpirV;

/// <summary>
/// Assembles a SPIR-V 1.6 module in canonical section order with structural deduplication of non-struct types and constants.
/// </summary>
/// <remarks>
/// Follows SPIR-V 1.6 §2.4 layout and §2.8 uniqueness rules. Every emitted instruction is validated against <see cref="Ops"/>.
/// </remarks>
public sealed class Assembler {
    enum Section { Capability, Import, Memory, Entry, Mode, Debug, Annotation, Global, Code }

    readonly List<uint>[] sections = [.. Enumerable.Range(0, 9).Select(_ => new List<uint>())];
    readonly Dictionary<string, uint> unique = new(StringComparer.Ordinal);
    uint next = 1;

    /// <summary>Allocates and returns a fresh SPIR-V result ID.</summary>
    public uint Id() => next++;

    void Put(Section s, ushort op, ReadOnlySpan<uint> operands) {
        var info = Ops.Find(op) ?? throw new InvalidOperationException($"Cannot assemble opcode `{op}` without an entry in `Ops.Table`");
        Ops.Operands(info, operands);
        var list = sections[(int)s];
        list.Add(((uint)(operands.Length + 1) << 16) | op);
        list.AddRange(operands);
    }

    uint Unique(string key, Section s, ushort op, Func<uint, uint[]> operands) {
        if (unique.TryGetValue(key, out var id)) {
            return id;
        }
        id = Id();
        unique[key] = id;
        Put(s, op, operands(id));
        return id;
    }

    /// <summary>Encodes <paramref name="s"/> as NUL-terminated, zero-padded UTF-8 SPIR-V literal words.</summary>
    public static uint[] String(string s) {
        var bytes = Encoding.UTF8.GetBytes(s + "\0");
        var words = new uint[(bytes.Length + 3) / 4];
        Buffer.BlockCopy(bytes, 0, words, 0, bytes.Length);
        return words;
    }

    public void Capability(uint capability) => Put(Section.Capability, Ops.Capability, [capability]);
    public uint Import(string set) => Unique("import " + set, Section.Import, Ops.ExtInstImport, id => [id, .. String(set)]);
    public void MemoryModel(uint addressing, uint memory) => Put(Section.Memory, Ops.MemoryModel, [addressing, memory]);
    public void EntryPoint(uint model, uint function, string name, IEnumerable<uint> iface) => Put(Section.Entry, Ops.EntryPoint, [model, function, .. String(name), .. iface]);
    public void ExecutionMode(uint function, uint mode, params uint[] literals) => Put(Section.Mode, Ops.ExecutionMode, [function, mode, .. literals]);
    public void Name(uint target, string name) => Put(Section.Debug, Ops.Name, [target, .. String(name)]);
    public void Decorate(uint target, uint decoration, params uint[] literals) => Put(Section.Annotation, Ops.Decorate, [target, decoration, .. literals]);
    public void MemberDecorate(uint type, uint member, uint decoration, params uint[] literals) => Put(Section.Annotation, Ops.MemberDecorate, [type, member, decoration, .. literals]);

    public uint TypeVoid() => Unique("void", Section.Global, Ops.TypeVoid, id => [id]);
    public uint TypeBool() => Unique("bool", Section.Global, Ops.TypeBool, id => [id]);
    public uint TypeInt(uint width, bool signed) => Unique($"int {width} {signed}", Section.Global, Ops.TypeInt, id => [id, width, signed ? 1u : 0u]);
    public uint TypeFloat(uint width) => Unique($"float {width}", Section.Global, Ops.TypeFloat, id => [id, width]);
    public uint TypeVector(uint element, uint lanes) => Unique($"vec {element} {lanes}", Section.Global, Ops.TypeVector, id => [id, element, lanes]);
    public uint TypeArray(uint element, uint lengthConstant) => Unique($"array {element} {lengthConstant}", Section.Global, Ops.TypeArray, id => [id, element, lengthConstant]);
    public uint TypeRuntimeArray(uint element) => Unique($"array {element}", Section.Global, Ops.TypeRuntimeArray, id => [id, element]);
    public uint TypePointer(uint storage, uint type) => Unique($"ptr {storage} {type}", Section.Global, Ops.TypePointer, id => [id, storage, type]);
    public uint TypeFunction(uint result, params uint[] parameters) => Unique($"fn {result} ({string.Join(',', parameters)})", Section.Global, Ops.TypeFunction, id => [id, result, .. parameters]);

    /// <summary>Emits a new struct type without deduplication so distinct blocks can carry independent decorations.</summary>
    public uint TypeStruct(params uint[] members) {
        var id = Id();
        Put(Section.Global, Ops.TypeStruct, [id, .. members]);
        return id;
    }

    public uint Constant(uint type, uint bits) => Unique($"const {type} {bits}", Section.Global, Ops.Constant, id => [type, id, bits]);
    public uint Constant64(uint type, ulong bits) => Unique($"const {type} {bits}", Section.Global, Ops.Constant, id => [type, id, (uint)bits, (uint)(bits >> 32)]);
    public uint ConstantBool(uint type, bool value) => Unique($"bool {type} {value}", Section.Global, value ? Ops.ConstantTrue : Ops.ConstantFalse, id => [type, id]);
    public uint ConstantComposite(uint type, params uint[] parts) => Unique($"composite {type} ({string.Join(',', parts)})", Section.Global, Ops.ConstantComposite, id => [type, id, .. parts]);

    /// <summary>Declares a module-scope variable (for example <c>Input</c>, <c>Output</c>, or <c>PushConstant</c>).</summary>
    public uint Variable(uint pointerType, uint storage) {
        var id = Id();
        Put(Section.Global, Ops.Variable, [pointerType, id, storage]);
        return id;
    }

    /// <summary>Appends an instruction to the code section using the exact operand words provided, including result type and ID when required.</summary>
    public void Code(ushort op, params uint[] operands) => Put(Section.Code, op, operands);

    /// <summary>Appends an instruction with a fresh result ID and returns that ID.</summary>
    public uint Result(ushort op, uint type, params uint[] operands) {
        var id = Id();
        Put(Section.Code, op, [type, id, .. operands]);
        return id;
    }

    /// <summary>Returns the assembled SPIR-V words starting with the 5-word header (magic, version 1.6, generator 0, bound, schema 0).</summary>
    public uint[] Words() {
        var w = new List<uint> { 0x07230203, 0x00010600, 0, next, 0 };
        foreach (var s in sections) {
            w.AddRange(s);
        }
        return [.. w];
    }

    public byte[] Bytes() {
        var w = Words();
        var b = new byte[w.Length * 4];
        Buffer.BlockCopy(w, 0, b, 0, b.Length);
        return b;
    }
}
