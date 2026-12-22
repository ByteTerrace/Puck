using System.Collections.Immutable;
using System.Numerics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Puck.Bindings;

/// <summary>
/// Reads Microsoft's win32metadata (https://github.com/microsoft/win32metadata), one or more <c>.winmd</c> files that refer to each other, as x64 sees them.
/// </summary>
public sealed class Metadata : IDisposable {
    /// <summary>The bit of x64 in <c>SupportedArchitectureAttribute</c>.</summary>
    const int X64 = 2;

    /// <summary>A type of the metadata. A struct may hold pointers to itself, so its size and that of an array stay open until <see cref="Full"/> is asked for them.</summary>
    /// <param name="Inside">The struct that it is, or null.</param>
    /// <param name="Element">What an array holds, or null.</param>
    sealed record Laid(Kind Kind, int Align, Place? Inside = null, Laid? Element = null, int Count = 0);
    sealed record Place(MetadataReader In, TypeDefinitionHandle At);

    readonly List<PEReader> files = [];
    readonly List<MetadataReader> readers = [];
    readonly Dictionary<(string Space, string Name), Place> types = [];
    readonly Dictionary<string, Place> byName = new(StringComparer.Ordinal);
    readonly Dictionary<string, (MetadataReader In, MethodDefinitionHandle At)> methods = new(StringComparer.Ordinal);
    readonly Dictionary<string, (MetadataReader In, FieldDefinitionHandle At)> fields = new(StringComparer.Ordinal);

    public Metadata(IEnumerable<string> paths) {
        foreach (var path in paths) {
            var file = new PEReader(File.OpenRead(path));
            files.Add(file);
            var r = file.GetMetadataReader();
            readers.Add(r);
            foreach (var handle in r.TypeDefinitions) {
                var type = r.GetTypeDefinition(handle);
                if (!type.GetDeclaringType().IsNil || !OnX64(r, type.GetCustomAttributes())) {
                    continue;
                }
                var (space, name) = (r.GetString(type.Namespace), r.GetString(type.Name));
                types.TryAdd((space, name), new(r, handle));
                byName.TryAdd(name, new(r, handle));
                foreach (var m in type.GetMethods()) {
                    if ((r.GetMethodDefinition(m).Attributes & MethodAttributes.PinvokeImpl) != 0 && OnX64(r, r.GetMethodDefinition(m).GetCustomAttributes())) {
                        methods.TryAdd(r.GetString(r.GetMethodDefinition(m).Name), (r, m));
                    }
                }
                foreach (var f in type.GetFields()) {
                    if (!r.GetFieldDefinition(f).GetDefaultValue().IsNil || Attribute(r, r.GetFieldDefinition(f).GetCustomAttributes(), "ConstantAttribute") is not null) {
                        fields.TryAdd(r.GetString(r.GetFieldDefinition(f).Name), (r, f));
                    }
                }
            }
        }
    }

    public void Dispose() => files.ForEach(f => f.Dispose());

    public Model Read(Wanted wanted) {
        var model = new Model("win32metadata");
        foreach (var name in wanted.Functions) {
            if (Function(name) is { } function) {
                model.Functions[name] = function;
            }
        }
        foreach (var name in wanted.Constants) {
            if (fields.TryGetValue(name, out var f) && Constant(f.In, f.At) is { } value) {
                model.Constants[name] = value;
            }
        }
        foreach (var (name, paths) in wanted.Structs) {
            if (byName.TryGetValue(name, out var at)) {
                model.Structs[name] = Struct(name, at, paths);
            }
        }
        return model;
    }

    Function? Function(string name) {
        if (methods.TryGetValue(name, out var found)) {
            var method = found.In.GetMethodDefinition(found.At);
            return Function(name, found.In.GetString(found.In.GetModuleReference(method.GetImport().Module).Name), found.In, method);
        }
        // The type of a function that the system calls.
        if (byName.TryGetValue(name, out var type) && Base(type) == "MulticastDelegate") {
            return Function(name, null, type.In, type.In.GetTypeDefinition(type.At).GetMethods().Select(type.In.GetMethodDefinition).Single(m => type.In.GetString(m.Name) == "Invoke"));
        }
        return null;
    }

    Function Function(string name, string? library, MetadataReader r, MethodDefinition method) {
        var signature = method.DecodeSignature(new Types(this), null);
        var parameters = signature.ParameterTypes.Select((t, i) => new Parameter($"{i}", Full(t).Kind)).ToArray();
        foreach (var p in method.GetParameters().Select(r.GetParameter).Where(p => p.SequenceNumber > 0)) {
            int? length = null;
            if (Attribute(r, p.GetCustomAttributes(), "NativeArrayInfoAttribute") is { } info) {
                foreach (var given in info.NamedArguments.Where(a => a.Name == "CountParamIndex")) {
                    length = Convert.ToInt32(given.Value);
                }
            }
            parameters[p.SequenceNumber - 1] = new(r.GetString(p.Name), parameters[p.SequenceNumber - 1].Type,
                (p.Attributes & ParameterAttributes.In) != 0, (p.Attributes & ParameterAttributes.Out) != 0, (p.Attributes & ParameterAttributes.Optional) != 0, length);
        }
        return new(name, library, parameters, Full(signature.ReturnType).Kind, signature.Header.CallingConvention == SignatureCallingConvention.VarArgs);
    }

    BigInteger? Constant(MetadataReader r, FieldDefinitionHandle at) {
        var field = r.GetFieldDefinition(at);
        if (field.GetDefaultValue().IsNil) {
            return Attribute(r, field.GetCustomAttributes(), "ConstantAttribute") is { } said && said.FixedArguments[0].Value is string text ? Wanted.Number(text) : null;
        }
        var constant = r.GetConstant(field.GetDefaultValue());
        return r.GetBlobReader(constant.Value).ReadConstant(constant.TypeCode) switch {
            byte x => x, sbyte x => x, short x => x, ushort x => x, int x => x, uint x => x, long x => x, ulong x => x,
            _ => null,
        };
    }

    Struct Struct(string name, Place at, IEnumerable<string> paths) {
        var all = Members(at).ToArray();
        var members = new Dictionary<string, Member>(StringComparer.Ordinal);
        foreach (var path in paths) {
            var (plain, index) = path.EndsWith(']') && path.LastIndexOf('[') is var open and > 0 ? (path[..open], int.Parse(path[(open + 1)..^1])) : (path, 0);
            // Headers derive some structs where the metadata nests them, so a path may leave out what comes before it, if one member alone has it.
            var found = all.Where(m => m.Path == plain).ToArray() is { Length: > 0 } same ? same : all.Where(m => m.Path.EndsWith("." + plain, StringComparison.Ordinal)).ToArray();
            if (found.Length == 1) {
                var laid = found[0].Type;
                var step = laid.Element?.Kind.Bytes ?? 0;
                members[path] = plain == path ? new(found[0].Offset, laid.Kind.Bytes) : new(found[0].Offset + index * step, step);
            }
        }
        return new(name, Measure(at).Bytes, members);
    }

    /// <summary>All members of a struct, with those of the structs in it. Members without a name of their own only pass theirs on.</summary>
    IEnumerable<(string Path, int Offset, Laid Type)> Members(Place at) {
        foreach (var (name, offset, type) in Measure(at).Members) {
            var hidden = name.StartsWith("Anonymous", StringComparison.Ordinal);
            if (!hidden) {
                yield return (name, offset, type);
            }
            if (type.Inside is { } inside) {
                foreach (var m in Members(inside)) {
                    yield return (hidden ? m.Path : $"{name}.{m.Path}", offset + m.Offset, m.Type);
                }
            }
        }
    }

    (int Bytes, int Align, List<(string Name, int Offset, Laid Type)> Members) Measure(Place at) {
        var type = at.In.GetTypeDefinition(at.At);
        var pack = type.GetLayout() is { PackingSize: > 0 } layout ? layout.PackingSize : 8 * 2;
        var union = (type.Attributes & TypeAttributes.LayoutMask) == TypeAttributes.ExplicitLayout;
        var (end, align, members) = (0, 1, new List<(string, int, Laid)>());
        foreach (var f in type.GetFields().Select(at.In.GetFieldDefinition).Where(f => (f.Attributes & FieldAttributes.Static) == 0)) {
            var laid = Full(f.DecodeSignature(new Types(this), null));
            var step = Math.Min(laid.Align, pack);
            var offset = union ? Math.Max(f.GetOffset(), 0) : (end + step - 1) / step * step;
            members.Add((at.In.GetString(f.Name), offset, laid));
            (end, align) = (Math.Max(end, offset + laid.Kind.Bytes), Math.Max(align, step));
        }
        // CONTEXT and the like ask for more than their members do, which the metadata does not say; the headers do.
        return ((end + align - 1) / align * align, align, members);
    }

    static string Base(Place at) => at.In.GetTypeDefinition(at.At).BaseType is { IsNil: false, Kind: HandleKind.TypeReference } b ? at.In.GetString(at.In.GetTypeReference((TypeReferenceHandle)b).Name) : "";

    static CustomAttributeValue<Laid>? Attribute(MetadataReader r, CustomAttributeHandleCollection all, string name) {
        foreach (var a in all.Select(r.GetCustomAttribute)) {
            var parent = a.Constructor.Kind == HandleKind.MemberReference ? r.GetMemberReference((MemberReferenceHandle)a.Constructor).Parent : r.GetMethodDefinition((MethodDefinitionHandle)a.Constructor).GetDeclaringType();
            var said = parent.Kind == HandleKind.TypeReference ? r.GetTypeReference((TypeReferenceHandle)parent).Name : r.GetTypeDefinition((TypeDefinitionHandle)parent).Name;
            if (r.StringComparer.Equals(said, name)) {
                return a.DecodeValue(new Types(null));
            }
        }
        return null;
    }

    static bool OnX64(MetadataReader r, CustomAttributeHandleCollection all) =>
        Attribute(r, all, "SupportedArchitectureAttribute") is not { } said || (Convert.ToInt32(said.FixedArguments[0].Value) & X64) != 0;

    Place Find(MetadataReader r, TypeReferenceHandle handle) {
        var type = r.GetTypeReference(handle);
        var name = r.GetString(type.Name);
        if (type.ResolutionScope.Kind == HandleKind.TypeReference) {
            // A type within another.
            var home = Find(r, (TypeReferenceHandle)type.ResolutionScope);
            return new(home.In, home.In.GetTypeDefinition(home.At).GetNestedTypes().First(n => home.In.StringComparer.Equals(home.In.GetTypeDefinition(n).Name, name)));
        }
        var space = r.GetString(type.Namespace);
        return types.TryGetValue((space, name), out var at) ? at : throw new BindingFailure($"The metadata refers to `{space}.{name}`, which none of its files has");
    }

    Laid Of(Place at) {
        var type = at.In.GetTypeDefinition(at.At);
        var name = at.In.GetString(type.Name);
        if ((type.Attributes & TypeAttributes.Interface) != 0) {
            return new(Kind.Pointer(name), 8);
        }
        switch (Base(at)) {
            case "MulticastDelegate":
                return new(Kind.Pointer(name), 8);
            case "Enum": {
                var whole = at.In.GetFieldDefinition(type.GetFields().First(f => (at.In.GetFieldDefinition(f).Attributes & FieldAttributes.Static) == 0)).DecodeSignature(new Types(this), null);
                return whole with { Kind = whole.Kind with { Name = name } };
            }
        }
        if (Attribute(at.In, type.GetCustomAttributes(), "NativeTypedefAttribute") is not null) {
            var inner = at.In.GetFieldDefinition(type.GetFields().First()).DecodeSignature(new Types(this), null);
            return inner with { Kind = inner.Kind with { Name = name } };
        }
        return new(new(Shape.Record, 0, false, name), 0, at);
    }

    Laid Full(Laid type) {
        if (type.Inside is { } inside) {
            var (bytes, align, _) = Measure(inside);
            return type with { Kind = type.Kind with { Bytes = bytes }, Align = align };
        }
        return type.Element is { } element && Full(element) is var one ? type with { Kind = type.Kind with { Bytes = one.Kind.Bytes * type.Count }, Align = one.Align, Element = one } : type;
    }

    /// <summary>Gives each type of a signature its form. Without metadata it only serves to read attributes.</summary>
    sealed class Types(Metadata? all) : ISignatureTypeProvider<Laid, object?>, ICustomAttributeTypeProvider<Laid> {
        static Laid Whole(int bytes, bool signed, string name) => new(new(Shape.Integer, bytes, signed, name), bytes);

        public Laid GetPrimitiveType(PrimitiveTypeCode code) => code switch {
            PrimitiveTypeCode.Void => new(Kind.None, 1),
            PrimitiveTypeCode.Boolean => Whole(1, false, "bool"),
            PrimitiveTypeCode.Char => Whole(2, false, "u16"),
            PrimitiveTypeCode.SByte => Whole(1, true, "i8"),
            PrimitiveTypeCode.Byte => Whole(1, false, "u8"),
            PrimitiveTypeCode.Int16 => Whole(2, true, "i16"),
            PrimitiveTypeCode.UInt16 => Whole(2, false, "u16"),
            PrimitiveTypeCode.Int32 => Whole(4, true, "i32"),
            PrimitiveTypeCode.UInt32 => Whole(4, false, "u32"),
            PrimitiveTypeCode.Int64 or PrimitiveTypeCode.IntPtr => Whole(8, true, "i64"),
            PrimitiveTypeCode.UInt64 or PrimitiveTypeCode.UIntPtr => Whole(8, false, "u64"),
            PrimitiveTypeCode.Single => new(new(Shape.Real, 4, true, "float32"), 4),
            PrimitiveTypeCode.Double => new(new(Shape.Real, 8, true, "float64"), 8),
            PrimitiveTypeCode.String or PrimitiveTypeCode.Object => new(Kind.Pointer("text"), 8),
            _ => throw new BindingFailure($"The metadata has a value of type `{code}`, which no function of an operating system takes"),
        };
        public Laid GetPointerType(Laid of) => new(Kind.Pointer($"{of.Kind.Name}*"), 8);
        public Laid GetByReferenceType(Laid of) => GetPointerType(of);
        public Laid GetFunctionPointerType(MethodSignature<Laid> signature) => new(Kind.Pointer("function"), 8);
        public Laid GetArrayType(Laid of, ArrayShape shape) => Repeated(of, shape.Sizes is [var count, ..] ? count : 1);
        public Laid GetSZArrayType(Laid of) => Repeated(of, 1);
        static Laid Repeated(Laid of, int count) => new(new(Shape.Record, 0, false, $"{of.Kind.Name}[{count}]"), 0, null, of, count);
        public Laid GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle handle, byte raw) => all is null ? Whole(4, false, "") : all.Of(new(r, handle));
        public Laid GetTypeFromReference(MetadataReader r, TypeReferenceHandle handle, byte raw) {
            var type = r.GetTypeReference(handle);
            var (space, name) = (r.GetString(type.Namespace), r.GetString(type.Name));
            if (all is null) {
                return Whole(4, false, name);
            }
            if ((space, name) == ("System", "Guid")) {
                return new(new(Shape.Record, 16, false, name), 4);
            }
            return all.Of(all.Find(r, handle));
        }
        public Laid GetTypeFromSpecification(MetadataReader r, object? context, TypeSpecificationHandle handle, byte raw) => r.GetTypeSpecification(handle).DecodeSignature(this, context);
        public Laid GetGenericInstantiation(Laid of, ImmutableArray<Laid> with) => of;
        public Laid GetGenericMethodParameter(object? context, int index) => Whole(4, false, "");
        public Laid GetGenericTypeParameter(object? context, int index) => Whole(4, false, "");
        public Laid GetModifiedType(Laid modifier, Laid of, bool required) => of;
        public Laid GetPinnedType(Laid of) => of;
        public Laid GetSystemType() => Whole(4, false, "Type");
        public bool IsSystemType(Laid type) => type.Kind.Name == "Type";
        public Laid GetTypeFromSerializedName(string name) => Whole(4, false, name);
        public PrimitiveTypeCode GetUnderlyingEnumType(Laid type) => PrimitiveTypeCode.Int32;
    }
}
