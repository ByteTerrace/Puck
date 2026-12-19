using System.Text;

namespace Puck.SpirV;

/// <summary>
/// Writes a SPIR-V module in the logical layout of SPIR-V 1.6 §2.4: capabilities, extension imports, the memory model,
/// entry points, execution modes, debug names, annotations, then types, constants and global variables, then the
/// function. Types and constants are deduplicated by their structure, because SPIR-V forbids two identical
/// non-aggregate types (§2.8). Every instruction is checked against its row in <see cref="Ops"/> as it is written, so
/// the assembler cannot write an operand shape the table does not describe.
/// </summary>
public sealed class Assembler {
    enum Section { Capability, Import, Memory, Entry, Mode, Debug, Annotation, Global, Code }

    readonly List<uint>[] sections = [.. Enumerable.Range(0, 9).Select(_ => new List<uint>())];
    readonly Dictionary<string, uint> unique = new(StringComparer.Ordinal);
    uint next = 1;

    /// <summary>A fresh result id.</summary>
    public uint Id() => next++;

    void Put(Section s, ushort op, ReadOnlySpan<uint> operands) {
        var info = Ops.Find(op) ?? throw new InvalidOperationException($"opcode {op} has no row in the opcode table; add its row before writing it");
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

    /// <summary>A literal string as SPIR-V words: UTF-8, NUL-terminated, zero-padded to a word.</summary>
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

    /// <summary>A struct type. Structs are not deduplicated: each carries its own decorations (a push block's Block
    /// and Offsets), so two blocks of one shape stay two types.</summary>
    public uint TypeStruct(params uint[] members) {
        var id = Id();
        Put(Section.Global, Ops.TypeStruct, [id, .. members]);
        return id;
    }

    public uint Constant(uint type, uint bits) => Unique($"const {type} {bits}", Section.Global, Ops.Constant, id => [type, id, bits]);
    public uint ConstantBool(uint type, bool value) => Unique($"bool {type} {value}", Section.Global, value ? Ops.ConstantTrue : Ops.ConstantFalse, id => [type, id]);
    public uint ConstantComposite(uint type, params uint[] parts) => Unique($"composite {type} ({string.Join(',', parts)})", Section.Global, Ops.ConstantComposite, id => [type, id, .. parts]);

    /// <summary>A module-scope variable (Input, Output, PushConstant, ...).</summary>
    public uint Variable(uint pointerType, uint storage) {
        var id = Id();
        Put(Section.Global, Ops.Variable, [pointerType, id, storage]);
        return id;
    }

    /// <summary>An instruction in the function body, operands as given (result type and id included where its shape
    /// has them).</summary>
    public void Code(ushort op, params uint[] operands) => Put(Section.Code, op, operands);

    /// <summary>An instruction with a result type, writing a fresh result id, which it returns.</summary>
    public uint Result(ushort op, uint type, params uint[] operands) {
        var id = Id();
        Put(Section.Code, op, [type, id, .. operands]);
        return id;
    }

    /// <summary>The module's words: the five-word header (magic, version 1.6, generator 0, bound, schema 0), then
    /// every section in order.</summary>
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
