using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Puck.Vulkan;

/// <summary>Thrown when the binding tool cannot locate or interpret its inputs.</summary>
public sealed class BindingFailure(string message) : Exception(message);

/// <summary>Describes a parsed C struct member or command parameter declaration from <c>vk.xml</c>.</summary>
/// <param name="Pointers">Pointer indirection depth.</param>
/// <param name="Constant">Whether the pointed-to value is <c>const</c>-qualified.</param>
/// <param name="Length">Optional length attribute for pointer arrays, or <see langword="null"/>.</param>
/// <param name="Values">Optional required enumerant value (for example <c>sType</c>).</param>
public sealed record Declared(string Name, string Type, int Pointers, bool Constant, int? Count, string? Length, string? Values);

/// <summary>
/// Parses Khronos's Vulkan registry (https://github.com/KhronosGroup/Vulkan-Docs/blob/main/xml/vk.xml) for 64-bit desktop layouts, enums, extensions, constants, and commands.
/// </summary>
public sealed partial class Registry {
    readonly Dictionary<string, XElement> types = new(StringComparer.Ordinal), commands = new(StringComparer.Ordinal);
    readonly Dictionary<string, List<(string Name, BigInteger Number)>> groups = new(StringComparer.Ordinal);
    readonly Dictionary<string, (string Group, BigInteger Number)> values = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> constants = new(StringComparer.Ordinal);
    readonly HashSet<string> wide = new(StringComparer.Ordinal), extensions = new(StringComparer.Ordinal);

    /// <summary>Gets the Vulkan header version string (for example <c>1.4.363</c>).</summary>
    public string Version { get; }

    [GeneratedRegex(@"VK_MAKE_API_VERSION\s*\(\s*0\s*,\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+|VK_HEADER_VERSION)\s*\)")] private static partial Regex Made();
    [GeneratedRegex(@"\[([A-Za-z0-9_]+)\]")] private static partial Regex Bracket();

    static bool Ours(XElement e) => e.Attribute("api") is not { } a || a.Value.Split(',').Contains("vulkan");

    public Registry(string path) {
        var root = XDocument.Load(path, LoadOptions.PreserveWhitespace).Root!;
        foreach (var t in root.Element("types")!.Elements("type").Where(Ours)) {
            types[NameOf(t)] = t;
        }
        foreach (var c in root.Elements("commands").Elements("command").Where(Ours)) {
            commands[c.Attribute("name")?.Value ?? c.Element("proto")!.Element("name")!.Value] = c;
        }
        foreach (var e in root.Elements("enums")) {
            var group = e.Attribute("name")!.Value;
            if (e.Attribute("bitwidth")?.Value == "64") {
                wide.Add(group);
            }
            foreach (var v in e.Elements("enum").Where(Ours)) {
                if (group == "API Constants") {
                    constants[v.Attribute("name")!.Value] = v.Attribute("value")?.Value ?? v.Attribute("alias")!.Value;
                } else {
                    Add(group, v, 0);
                }
            }
        }
        foreach (var set in root.Elements("feature").Where(Ours).Concat(root.Elements("extensions").Elements("extension").Where(x => x.Attribute("supported")!.Value.Split(',').Contains("vulkan")))) {
            if (set.Name == "extension") {
                extensions.Add(set.Attribute("name")!.Value);
            }
            foreach (var v in set.Elements("require").Where(Ours).Elements("enum").Where(Ours)) {
                if (v.Attribute("extends")?.Value is { } group) {
                    Add(group, v, int.Parse(v.Attribute("extnumber")?.Value ?? (set.Name == "extension" ? set.Attribute("number")!.Value : "0"), CultureInfo.InvariantCulture));
                }
            }
        }
        Version = ReadVersion(types);
    }

    static string ReadVersion(Dictionary<string, XElement> defines) {
        if (!defines.TryGetValue("VK_HEADER_VERSION_COMPLETE", out var complete) || !defines.TryGetValue("VK_HEADER_VERSION", out var version)
            || Made().Match(complete.Value) is not { Success: true } m || !uint.TryParse(version.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[^1], out var patch)) {
            throw new BindingFailure("Cannot read `VK_HEADER_VERSION` or `VK_HEADER_VERSION_COMPLETE` from `vk.xml`");
        }
        return $"{m.Groups[1].Value}.{m.Groups[2].Value}.{patch}";
    }

    /// <summary>Scans for both header version defines from <paramref name="path"/> without loading the full registry.</summary>
    public static string HeaderVersion(string path) {
        using var xml = XmlReader.Create(path);
        var defines = new Dictionary<string, XElement>(StringComparer.Ordinal);
        while (xml.ReadToFollowing("type")) {
            if (xml.GetAttribute("category") != "define") {
                continue;
            }
            using var subtree = xml.ReadSubtree();
            var t = XElement.Load(subtree);
            if (Ours(t) && NameOf(t) is "VK_HEADER_VERSION" or "VK_HEADER_VERSION_COMPLETE") {
                defines[NameOf(t)] = t;
                if (defines.Count == 2) {
                    break;
                }
            }
        }
        return ReadVersion(defines);
    }

    static string NameOf(XElement t) => t.Attribute("name")?.Value ?? t.Element("name")?.Value ?? t.Element("proto")?.Element("name")?.Value ?? "";

    /// <summary>Registers an enum value from a literal, bit position, or extension offset (<c>1000000000 + (ext - 1) * 1000 + offset</c>, negated when <c>dir</c> is present).</summary>
    void Add(string group, XElement v, int extension) {
        var name = v.Attribute("name")!.Value;
        if (v.Attribute("alias") is not null || values.ContainsKey(name)) {
            return;                                  // Ignore aliases and duplicate definitions across extensions.
        }
        var number = v.Attribute("bitpos") is { } bit ? BigInteger.One << int.Parse(bit.Value, CultureInfo.InvariantCulture)
            : v.Attribute("offset") is { } offset ? (1000000000 + ((extension - 1) * 1000) + int.Parse(offset.Value, CultureInfo.InvariantCulture)) * (v.Attribute("dir") is null ? 1 : -1)
            : Number(v.Attribute("value")!.Value);
        values.Add(name, (group, number));
        if (!groups.TryGetValue(group, out var list)) {
            groups.Add(group, list = []);
        }
        list.Add((name, number));
    }

    static BigInteger Number(string text) => text.StartsWith("0x", StringComparison.Ordinal) ? BigInteger.Parse("0" + text[2..].TrimEnd('U', 'L'), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
        : BigInteger.Parse(text, CultureInfo.InvariantCulture);

    public bool HasExtension(string name) => extensions.Contains(name);

    /// <summary>Returns the owning group name and numeric value for enum/flag constant <paramref name="name"/>.</summary>
    public (string Group, BigInteger Number) Value(string name) => values.TryGetValue(name, out var v) ? v : throw new BindingFailure($"Unknown Vulkan value `{name}`. Check the registry version and use a non-alias name.");
    /// <summary>Returns the first enumerant name matching <paramref name="number"/> in <paramref name="group"/>, or <see langword="null"/>.</summary>
    public string? Named(string group, BigInteger number) => groups.GetValueOrDefault(group)?.Where(v => v.Number == number).Select(v => v.Name).FirstOrDefault();

    /// <summary>Returns the bit width and numeric value of API constant <paramref name="name"/>.</summary>
    public (int Bits, BigInteger Number) Constant(string name) {
        try {
            return ReadConstant(name);
        } catch (FormatException) {
            throw new BindingFailure($"Cannot parse Vulkan constant `{name}` as a supported integer");
        }
    }

    (int Bits, BigInteger Number) ReadConstant(string name) {
        if (types.TryGetValue(name, out var t) && Made().Match(t.Value) is { Success: true } m) {
            return (32, (BigInteger.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) << 22) | (BigInteger.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) << 12) | BigInteger.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
        }
        return constants.GetValueOrDefault(name) switch {
            null => throw new BindingFailure($"Unknown Vulkan constant `{name}`"),
            "(~0U)" => (32, uint.MaxValue), "(~0ULL)" => (64, ulong.MaxValue),
            var text when text.StartsWith("VK_", StringComparison.Ordinal) => Constant(text),
            var text => (32, Number(text)),
        };
    }

    XElement Type(string name) => types.TryGetValue(name, out var t) ? t : throw new BindingFailure($"Unknown Vulkan type `{name}`");
    public string Category(string name) => Type(name).Attribute("category")?.Value ?? "base";

    /// <summary>Returns whether a struct is populated exclusively by the driver (<c>returnedonly="true"</c>).</summary>
    public bool Returned(string name) => Type(name).Attribute("returnedonly")?.Value == "true";

    /// <summary>Resolves type aliases to their canonical name.</summary>
    public string Settled(string name) => Type(name).Attribute("alias")?.Value is { } a ? Settled(a) : name;

    /// <summary>Returns the flag-bits enum name associated with a bitmask type (for example <c>VkAccessFlagBits2</c>), or <see langword="null"/>.</summary>
    public string? Bits(string flags) => Category(flags) == "enum" ? flags : Type(flags).Attribute("requires")?.Value ?? Type(flags).Attribute("bitvalues")?.Value;
    /// <summary>Returns the bitmask wrapper type for a flag-bits enum (for example <c>VkAccessFlags2</c>).</summary>
    public string Flags(string bits) => types.Where(t => t.Value.Attribute("alias") is null && (t.Value.Attribute("requires")?.Value == bits || t.Value.Attribute("bitvalues")?.Value == bits)).Select(t => t.Key).Single();
    public bool IsBits(string name) => Category(name) == "bitmask" || (Category(name) == "enum" && types.Values.Any(t => t.Attribute("category")?.Value == "bitmask" && (t.Attribute("requires")?.Value == name || t.Attribute("bitvalues")?.Value == name)));
    public bool IsWide(string flags) => Bits(flags) is { } bits && wide.Contains(bits) || Type(flags).Element("type")?.Value == "VkFlags64";
    public bool IsDispatchable(string handle) => Type(handle).Element("type")!.Value == "VK_DEFINE_HANDLE";

    public IReadOnlyList<Declared> Members(string name) {
        var t = Type(name);
        return t.Attribute("category")?.Value is "struct" or "union" ? [.. t.Elements("member").Where(Ours).Select(Declare)] : throw new BindingFailure($"Expected a Vulkan struct or union, found `{name}`");
    }

    /// <summary>Returns the return type and parsed parameters for Vulkan command <paramref name="name"/>.</summary>
    public (string Result, IReadOnlyList<Declared> Parameters) Command(string name) {
        if (!commands.TryGetValue(name, out var c)) {
            throw new BindingFailure($"Unknown Vulkan command `{name}`");
        }
        return c.Attribute("alias")?.Value is { } a ? Command(a) : (c.Element("proto")!.Element("type")!.Value, [.. c.Elements("param").Where(Ours).Select(Declare)]);
    }

    Declared Declare(XElement e) {
        var name = e.Element("name")!;
        var comment = e.Element("comment");
        var after = string.Concat(name.NodesAfterSelf().Where(n => n != comment).Select(n => n is XElement x ? x.Value : ((XText)n).Value)).Trim();
        var type = e.Element("type")!;
        var between = string.Concat(type.NodesAfterSelf().TakeWhile(n => n != name).OfType<XText>().Select(x => x.Value));
        if (after.Length != 0 && Bracket().Match(after).Length != after.Length) {
            throw new BindingFailure($"{e.Parent!.Attribute("name")?.Value}.{name.Value} has unsupported declarator `{after}`");
        }
        int? count = Bracket().Match(after) is { Success: true } m ? (int)(char.IsDigit(m.Groups[1].Value[0]) ? Number(m.Groups[1].Value) : Constant(m.Groups[1].Value).Number) : null;
        return new(name.Value, type.Value, between.Count(c => c == '*'), string.Concat(type.NodesBeforeSelf().OfType<XText>().Select(x => x.Value)).Contains("const", StringComparison.Ordinal), count, e.Attribute("len")?.Value, e.Attribute("values")?.Value);
    }

    /// <summary>Returns the 64-bit C byte size and alignment of <paramref name="type"/>.</summary>
    public (int Size, int Align) Layout(string type) {
        if (Scalars.TryGetValue(type, out var known)) {
            return (known, known);
        }
        type = Settled(type);
        switch (Category(type)) {
            case "handle" or "funcpointer": return (8, 8);
            case "enum": return wide.Contains(type) ? (8, 8) : (4, 4);
            case "bitmask": return IsWide(type) ? (8, 8) : (4, 4);
            case "basetype": return Layout(Type(type).Element("type")!.Value);
            case var category and ("struct" or "union"): {
                var (size, align) = (0, 1);
                foreach (var m in Members(Settled(type))) {
                    var (s, a) = m.Pointers > 0 ? (8, 8) : Layout(m.Type);
                    (s, align) = (s * (m.Count ?? 1), Math.Max(align, a));
                    size = category == "union" ? Math.Max(size, s) : ((size + a - 1) / a * a) + s;
                }
                return ((size + align - 1) / align * align, align);
            }
            case var other: throw new BindingFailure($"Cannot compute the layout of `{type}` in Vulkan category `{other}`");
        }
    }

    static readonly Dictionary<string, int> Scalars = new(StringComparer.Ordinal) {
        ["char"] = 1, ["int8_t"] = 1, ["uint8_t"] = 1, ["int16_t"] = 2, ["uint16_t"] = 2, ["int32_t"] = 4, ["uint32_t"] = 4, ["int"] = 4, ["float"] = 4, ["int64_t"] = 8, ["uint64_t"] = 8, ["size_t"] = 8, ["double"] = 8,
    };
}
