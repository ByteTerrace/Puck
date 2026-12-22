using System.Globalization;
using System.Numerics;
using System.Text;
using Puck.Compiler;

namespace Puck.Vulkan;

/// <summary>
/// Generates Puck <c>raw module Vk</c> bindings from a Vulkan <see cref="Registry"/> and an explicit allowlist (<c>engine.txt</c>).
/// </summary>
/// <remarks>
/// Strips <c>Vk</c>, <c>vk</c>, and <c>VK_</c> prefixes. Every member has a default, its zero or the prescribed <c>sType</c>, so a struct is written with only the members that matter. A command takes the one struct that it reads by value.
/// </remarks>
public sealed class Bindings {
    readonly Registry registry;
    readonly Dictionary<string, List<string>> listed = new(StringComparer.Ordinal);
    readonly HashSet<string> structures = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> unions = new(StringComparer.Ordinal);
    /// <summary>Maps each enum or flag-bits registry group to its selected numeric values and C names.</summary>
    readonly SortedDictionary<string, SortedDictionary<BigInteger, string>> groups = new(StringComparer.Ordinal);
    readonly SortedDictionary<string, (int Bits, BigInteger Number)> constants = new(StringComparer.Ordinal);

    static readonly string[] Vendors = ["KHR", "EXT"];
    static readonly HashSet<string> Kinds = new(StringComparer.Ordinal) { "registry", "extensions", "constants", "instance", "device", "structures", "unions", "values" };

    /// <summary>Puck reserved words (<c>bootstrap/Compiler/Front/Parser.cs</c>); matching Vulkan names receive a trailing underscore.</summary>
    static readonly HashSet<string> Reserved = new(StringComparer.Ordinal) {
        "let", "var", "if", "then", "else", "for", "in", "while", "bound", "return", "break", "continue", "true", "false", "null", "not", "and", "or", "old", "match",
    };

    Bindings(Registry registry, string list) {
        this.registry = registry;
        foreach (var line in list.ReplaceLineEndings("\n").Split('\n')) {
            var words = line.Split('#')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) {
                continue;
            }
            if (!Kinds.Contains(words[0])) {
                throw new BindingFailure($"Unknown `engine.txt` section `{words[0]}`. Expected {string.Join(", ", Kinds)}.");
            }
            if (!listed.TryGetValue(words[0], out var names)) {
                listed.Add(words[0], names = []);
            }
            foreach (var name in words.Skip(1)) {
                names.Add(listed.Values.Any(l => l.Contains(name)) ? throw new BindingFailure($"Duplicate `engine.txt` entry `{name}`") : name);
            }
        }
    }

    string Wanted => listed.GetValueOrDefault("registry") is [var version] ? version : throw new BindingFailure("`engine.txt` must specify exactly one registry version");

    /// <summary>Returns the registry version declared by <paramref name="list"/>.</summary>
    public static string VersionOf(string list) => new Bindings(null!, list).Wanted;

    /// <summary>Generates formatted Puck source for <paramref name="list"/> against <paramref name="registry"/>. Unsupported entries can throw <see cref="BindingFailure"/>.</summary>
    public static string Write(Registry registry, string list) {
        var b = new Bindings(registry, list);
        return b.Wanted is var wanted && wanted == registry.Version ? b.Text()
            : throw new BindingFailure($"Vulkan registry version `{registry.Version}` differs from `{wanted}` in `engine.txt`");
    }

    /// <summary>Returns each generated enumerant's C name, Puck type name, and Puck member name.</summary>
    public static IReadOnlyList<(string C, string Type, string Name)> Values(Registry registry, string list) {
        var b = new Bindings(registry, list);
        b.Gather();
        return [.. b.groups.SelectMany(g => g.Value.Select(v => (v.Value, Own(registry.IsBits(g.Key) ? registry.Flags(g.Key) : g.Key), ValueName(g.Key, v.Value))))];
    }

    IEnumerable<string> Listed(string kind) => listed.GetValueOrDefault(kind) ?? [];

    // ---- names

    /// <summary>Converts a CamelCase type name to the UPPER_SNAKE_CASE enumerant prefix (for example <c>VkPipelineStageFlagBits2</c> to <c>VK_PIPELINE_STAGE_2</c>).</summary>
    static string Prefix(string type) {
        var s = new StringBuilder();
        var bare = Bare(type).Replace("FlagBits", "", StringComparison.Ordinal);
        for (var i = 0; i < bare.Length; i++) {
            if (i > 0 && (char.IsAsciiLetterUpper(bare[i]) || (char.IsAsciiDigit(bare[i]) && !char.IsAsciiDigit(bare[i - 1])))) {
                s.Append('_');
            }
            s.Append(char.ToUpperInvariant(bare[i]));
        }
        return s.ToString();
    }

    static string Bare(string type) => Vendors.FirstOrDefault(v => type.EndsWith(v, StringComparison.Ordinal)) is { } vendor ? type[..^vendor.Length] : type;

    /// <summary>
    /// Drops the type prefix, <c>_BIT</c>, and matching vendor suffix. Keeps the last prefix word before a leading digit (for example <c>type_2d</c>).
    /// </summary>
    static string ValueName(string group, string value) {
        var (prefix, name) = (Prefix(group), value);
        name = name.Replace("_BIT_", "_", StringComparison.Ordinal);
        name = name.EndsWith("_BIT", StringComparison.Ordinal) ? name[..^4] : name;
        if (Vendors.FirstOrDefault(v => group.EndsWith(v, StringComparison.Ordinal)) is { } vendor && name.EndsWith($"_{vendor}", StringComparison.Ordinal)) {
            name = name[..^(vendor.Length + 1)];
        }
        var rest = name.StartsWith(prefix + "_", StringComparison.Ordinal) ? name[(prefix.Length + 1)..] : name["VK_".Length..];
        return Word((char.IsAsciiDigit(rest[0]) ? $"{prefix.Split('_')[^1]}_{rest}" : rest).ToLowerInvariant());
    }

    static string Word(string name) => Reserved.Contains(name) ? name + "_" : name;
    static string Own(string type) => type["Vk".Length..];
    static string Call(string command) => char.ToLowerInvariant(command[2]) + command[3..];

    // ---- types

    /// <summary>Returns the generated enum or flag-set type name if listed, otherwise its backing integer type.</summary>
    string NumberType(string type) {
        if (registry.IsBits(type)) {
            var bits = registry.Bits(type);
            return bits is not null && groups.ContainsKey(bits) ? Own(registry.Category(type) == "enum" ? registry.Flags(type) : type) : registry.IsWide(type) ? "u64" : "u32";
        }
        return groups.ContainsKey(type) ? Own(type) : "i32";
    }

    string Scalar(string type) => type switch {
        "char" or "uint8_t" => "u8", "uint16_t" => "u16", "uint32_t" => "u32", "uint64_t" or "size_t" => "u64", "int8_t" => "i8", "int16_t" => "i16", "int32_t" or "int" => "i32", "int64_t" => "i64", "float" => "float32",
        _ => registry.Category(type) switch {
            "basetype" => Scalar(registry.Layout(type).Size == 8 ? "uint64_t" : "uint32_t"),
            "handle" => registry.IsDispatchable(type) ? "ptr" : "u64",
            "funcpointer" => "ptr",
            "enum" or "bitmask" => NumberType(type),
            var other => throw new BindingFailure($"Cannot map Vulkan type `{type}` in category `{other}` to a Puck scalar"),
        },
    };

    /// <summary>Returns the Puck field type; unlisted nested structs become aligned word arrays of matching size.</summary>
    string MemberType(Declared m, out string note) {
        note = "";
        var one = m.Pointers > 0 ? "ptr" : m.Type;
        if (m.Pointers == 0 && !IsScalar(m.Type)) {
            var settled = registry.Settled(m.Type);
            if (structures.Contains(settled) || unions.ContainsKey(settled)) {
                one = Own(settled);
            } else {
                var (size, align) = registry.Layout(settled);
                note = settled;
                return $"[u{align * 8}; {size / align * (m.Count ?? 1)}]";
            }
        } else if (m.Pointers == 0) {
            one = Scalar(m.Type);
        }
        return m.Count is { } n ? $"[{one}; {n}]" : one;
    }

    bool IsScalar(string type) => type is "char" or "float" or "double" or "int" or "size_t" || type.EndsWith("_t", StringComparison.Ordinal) || registry.Category(type) is not ("struct" or "union");

    /// <summary>Maps a single pointer to a listed struct to <c>&amp;T</c> if const or without a length. Other pointers become <c>ptr</c>.</summary>
    string ParameterType(Declared p) => p.Pointers == 0 ? Scalar(p.Type)
        : p.Pointers == 1 && !IsScalar(p.Type) && p.Type != "void" && structures.Contains(registry.Settled(p.Type)) && (p.Constant || p.Length is null) ? $"&{Own(registry.Settled(p.Type))}" : "ptr";

    // ---- the file

    /// <summary>Collects selected types, values and constants, including required structure tags and named zeros.</summary>
    void Gather() {
        foreach (var name in Listed("structures")) {
            structures.Add(registry.Category(name) == "struct" && registry.Settled(name) == name ? name : throw new BindingFailure($"Expected a non-alias struct name in `engine.txt`, found `{name}`"));
        }
        foreach (var spec in Listed("unions")) {
            if (spec.Split('.') is not [var union, var member] || !unions.TryAdd(union, member)) {
                throw new BindingFailure($"Invalid or repeated union selection `{spec}`. Specify one `Union.member` per union.");
            }
        }
        foreach (var value in Listed("values").Concat(structures.Select(TypeValue).OfType<string>())) {
            var (group, number) = registry.Value(value);
            if (!groups.TryGetValue(group, out var numbers)) {
                groups.Add(group, numbers = []);
            }
            numbers[number] = value;
        }
        foreach (var (group, numbers) in groups) {
            if (registry.Named(group, 0) is { } zero) {
                numbers[0] = zero;
            }
        }
        foreach (var name in Listed("constants")) {
            constants.Add(name, registry.Constant(name));
        }
    }

    string Text() {
        Gather();
        var s = new StringBuilder($"""
            // Vulkan's names, as Khronos's registry has them. bootstrap/Vulkan writes this file from the registry of version {registry.Version} and the list in
            // bootstrap/Vulkan/engine.txt: change the list and run it, and nothing here (dotnet run --project bootstrap/Vulkan).
            //
            // The registry is Copyright 2015-2026 The Khronos Group Inc., under Apache-2.0 OR MIT (SPDX-License-Identifier: Apache-2.0 OR MIT), and what is
            // taken from it here is under the same.
            //
            // A name is the one in C without its Vk, vk or VK_. A value's name leaves out its type's, and is in small letters; one that would begin with a
            // digit keeps the last word before it, as type_2d. A set's none is ours where the registry names no zero. A structure the engine does not read is
            // words of its size, named beside them. A union is the one member the engine uses, which has all of its size.
            //
            // A member that is left out is zero, and sType is the structure's own. A command takes the structure that it reads by value.
            raw module Vk


            """);
        Constants(s);
        Enums(s);
        Structures(s);
        Extensions(s);
        Commands(s);
        var d = new Diagnostics();
        return Front.Format(new Source("vulkan.puck", s.ToString()), d) ?? throw new BindingFailure($"{d.All[0]}");
    }

    /// <summary>Returns the required <c>sType</c> enumerant name for <paramref name="structure"/>, or <see langword="null"/> if absent.</summary>
    string? TypeValue(string structure) => registry.Members(structure) is [{ Name: "sType", Values: { } value }, ..] ? value : null;

    void Constants(StringBuilder s) {
        foreach (var (name, (bits, number)) in constants) {
            s.Append(CultureInfo.InvariantCulture, $"export const {name["VK_".Length..]}: u{bits} = {(number > 0xFFFFFF ? $"0x{number.ToString("X", CultureInfo.InvariantCulture).TrimStart('0')}" : number)}\n");
        }
    }

    void Enums(StringBuilder s) {
        foreach (var (group, numbers) in groups) {
            var set = registry.IsBits(group);
            var values = numbers.Select(n => (Name: ValueName(group, n.Value), n.Key)).ToList();
            if (set && !numbers.ContainsKey(0)) {
                values.Insert(0, ("none", 0));
            }
            var name = Own(set ? registry.Flags(group) : group);
            s.Append($"\nexport {(set ? "flags" : "enum")} {name}: {(set ? registry.IsWide(group) ? "u64" : "u32" : "i32")}");
            Braced(s, values.Select(v => $"{v.Name} = {(set && v.Key > 9 ? $"0x{v.Key.ToString("X", CultureInfo.InvariantCulture).TrimStart('0')}" : v.Key.ToString(CultureInfo.InvariantCulture))}"));
        }
    }

    static void Braced(StringBuilder s, IEnumerable<string> items) => s.Append($" {{ {string.Join(' ', items)} }}\n");

    void Structures(StringBuilder s) {
        foreach (var (name, chosen) in unions) {
            var m = registry.Members(name).SingleOrDefault(m => m.Name == chosen) ?? throw new BindingFailure($"Vulkan type `{name}` has no member `{chosen}`");
            var (size, align) = m.Pointers > 0 ? (8, 8) : registry.Layout(m.Type);
            if (registry.Category(name) != "union" || (size * (m.Count ?? 1), align) != registry.Layout(name)) {
                throw new BindingFailure($"Invalid selection `{name}.{chosen}`. Choose a union member matching the union's size and alignment.");
            }
            s.Append($"\nexport struct {Own(name)} {{ {Word(chosen)}: {MemberType(m, out _)}{Zero(m, MemberType(m, out _))} }}\n");
        }
        foreach (var name in Listed("structures")) {
            var notes = new List<string>();
            var members = registry.Members(name).Select(m => {
                var type = MemberType(m, out var note);
                // Driver-populated enum fields may hold values unknown to our enum; keep them as i32 (sType stays typed).
                if (m.Values is null && m.Pointers == 0 && m.Count is null && registry.Returned(name) && IsScalar(m.Type) && registry.Category(m.Type) == "enum" && !registry.IsBits(m.Type)) {
                    type = "i32";
                }
                if (note.Length > 0) {
                    notes.Add($"{m.Name} is a {note}");
                }
                return $"{Word(m.Name)}: {type}{(m.Name == "sType" ? $" = .{ValueName("VkStructureType", TypeValue(name)!)}" : Zero(m, type))}";
            }).ToList();
            s.Append('\n').Append(notes.Count > 0 ? $"// {string.Join(", ", notes)}.\n" : "").Append($"export {(members.Count < 4 && TypeValue(name) is null ? "positional " : "")}struct {Own(name)}");
            Braced(s, members);
        }
    }

    /// <summary>The default of a member: the zero of its type. An array and a structure have none, and start as zeros or as what their own members say.</summary>
    string Zero(Declared m, string type) => type == "ptr" ? " = null" : m.Count is not null || !IsScalar(m.Type) ? ""
        : groups.Keys.FirstOrDefault(g => Own(registry.IsBits(g) ? registry.Flags(g) : g) == type) is { } group ? $" = .{(groups[group].TryGetValue(0, out var zero) ? ValueName(group, zero) : "none")}" : " = 0";

    void Extensions(StringBuilder s) {
        s.Append("\n// ---- extensions, by the names a driver has for them\n\n");
        foreach (var name in Listed("extensions")) {
            s.Append(registry.HasExtension(name) ? $"export fn {name["VK_".Length..]}() -> ptr {{ return \"{name}\" }}\n" : throw new BindingFailure($"Extension `{name}` is absent from the registry's supported Vulkan extensions"));
        }
    }

    // ---- commands

    void Commands(StringBuilder s) {
        s.Append("\n// ---- commands\n\n// The first argument of each is its address. No allocator is ever given.\nforeign c {\n  positional fn vkGetProcAddr(scope: ptr, pName: ptr) -> ptr\n");
        foreach (var name in Listed("instance").Concat(Listed("device"))) {
            var (result, parameters) = registry.Command(name);
            s.Append($"  positional fn {name}({string.Join(", ", parameters.Select(p => $"{Word(p.Name)}: {ParameterType(p)}"))}){(result == Outcome ? " -> i32" : Gives(result))}\n");
        }
        s.Append("""
            }

            // What a command gives. A number that has no name here is an error that nobody tells from the others.
            positional fn known(n: i32) -> Result { return Result(n) else .error_unknown }

            /// An instance, and what gives its commands.
            export struct Instance { handle: ptr getInstanceProcAddr: ptr }

            // Each command of an instance is looked up as it is called: they run at open, at close and when a swapchain is built. Before there is an
            // instance its handle is null, as the commands that need none want it.
            positional fn find(i: &Instance, name: ptr) -> ptr { return vkGetProcAddr(i.getInstanceProcAddr, i.handle, name) }


            """);
        foreach (var name in Listed("instance")) {
            Wrapper(s, name, "i: &Instance", "VkInstance", "i.handle", $"i.find(\"{name}\")");
        }
        var commands = Listed("device").ToList();
        s.Append($$"""

            // The commands of a device: the place of each is its place in Device.at.
            const commands = [{{string.Join(", ", commands.Select(c => $"\"{c}\\0\""))}}]

            /// A device and the addresses of its commands, which loadDevice looks up once.
            export struct Device { handle: ptr at: [ptr; {{commands.Count}}] }

            export positional fn loadDevice(d: &Device, i: &Instance, device: ptr) {
              d.handle = device
              let get = i.find("vkGetDeviceProcAddr")
              for c in 0..length(commands) { d.at[c] = vkGetProcAddr(get, device, address(commands[c])) }
            }


            """);
        foreach (var (at, name) in commands.Index()) {
            Wrapper(s, name, "d: &Device", "VkDevice", "d.handle", $"d.at[{at}]");
        }
    }

    const string Outcome = "VkResult";
    string Gives(string result) => result == "void" ? "" : $" -> {Scalar(result)}";

    /// <summary>
    /// Emits a function that calls a command with the handle of its receiver and without <c>VkAllocationCallbacks</c>. The struct that a command reads comes by
    /// value; where the command could read many, their number is one and is no parameter.
    /// </summary>
    void Wrapper(StringBuilder s, string name, string of, string owner, string handle, string address) {
        var (result, parameters) = registry.Command(name);
        bool Read(Declared p) => p.Constant && ParameterType(p)[0] == '&';
        var one = parameters.SingleOrDefault(Read);
        bool Counts(Declared p) => p.Name == one?.Length;
        var given = parameters.Where(p => p.Type != "VkAllocationCallbacks" && !(p.Type == owner && p.Pointers == 0) && !Counts(p));
        var passed = parameters.Select(p => p.Type == "VkAllocationCallbacks" ? "null" : p.Type == owner && p.Pointers == 0 ? handle : Counts(p) ? "1" : Read(p) ? "&own" : ParameterType(p)[0] == '&' ? $"&{Word(p.Name)}" : Word(p.Name));
        var call = $"{name}({string.Join(", ", [address, .. passed])})";
        s.Append($"export positional fn {Call(name)}({string.Join(", ", [of, .. given.Select(p => $"{Word(p.Name)}: {(Read(p) ? ParameterType(p)[1..] : ParameterType(p))}")])}){Gives(result)} {{\n")
            .Append(one is null ? "" : $"  let own = stack({ParameterType(one)[1..]})\n  own = {Word(one.Name)}\n")
            .Append($"  {(result == "void" ? call : result == Outcome ? $"return known({call})" : $"return {call}")}\n}}\n");
    }
}
