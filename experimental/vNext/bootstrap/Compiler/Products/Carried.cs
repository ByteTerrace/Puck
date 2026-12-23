using System.Globalization;
using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Writes the `migrate` that a changed state asks for, as a placeholder that the author completes.</summary>
static class Carried {
    /// <summary>Builds or replaces a migration as a placeholder. The author must choose how to convert live state.</summary>
    internal static Edit Suggest(Syntax module, LayoutDescriptor state, Ty.Record stateType, LayoutDescriptor previous) {
        var open = Front.Open(previous, state);
        var text = $"migrate {{\n{string.Join('\n', stateType.Members.Where(m => open.Contains(m.Name)).SelectMany(m => Carries(m, previous)).Select(line => "  " + line))}\n}}";
        return module.Child(SyntaxKind.Migrate) is { } done ? new Edit(done.Span, text, Trust: Trust.Placeholder)
            : new Edit(Span.At((module.Child(SyntaxKind.Tick) ?? module.Child(SyntaxKind.State)!.Value).Span.End), $"\n{text}\n", Trust: Trust.Placeholder);
    }

    /// <summary>Generates placeholder migration statements for a state field that cannot be migrated automatically.</summary>
    internal static IEnumerable<string> Carries(Ty.Member f, LayoutDescriptor previous) {
        // Arrays that shrink are not derived automatically, regardless of element type.
        IEnumerable<string> InPlace(Ty to, Ty from, string target, string read, int depth, bool all = false) {
            if (Suffixes.IsScript(to)) {
                yield return $"{target}.stop()";
                yield break;
            }
            // Two layouts of a script are alike to `Same`, which passes over a variant that is gone.
            static bool Scripted(Ty t) => t is Ty.Record r && (Suffixes.IsScript(r) || r.Members.Any(m => Scripted(m.Type))) || t is Ty.Array a && Scripted(a.Element) || t is Ty.Population p && Scripted(p.Element);
            var stops = Scripted(to) && to.ToLayout() != from.ToLayout();
            if (Same(from, to) && !stops && (!all || !to.InPlace)) {
                if (all) yield return $"{target} = {read}";
                yield break;
            }
            if ((from, to) is (Ty.Enum { Optional: true } there, Ty.Enum { Optional: true } here)) {
                var held = Told(there.Some.Of!, here.Some.Of!) ? $"if let held = {read} {{ {InPlace(here.Some.Of!, there.Some.Of!, target, "held", depth).Single()} }}"
                    : $"if let was = {read} {{ {target} = {Carry(there.Some.Of!, here.Some.Of!, "was")} }}";
                yield return $"{held} else {{ {target} = none }}";
                yield break;
            }
            if (Told(from, to)) {
                // Extract any variant payload inside its arm.
                var (now, arms) = ((Ty.Enum)to, new List<string>());
                foreach (var v in ((Ty.Enum)from).Values) {
                    var heir = now.Successor(v.Name) ?? now.Values[0];
                    var carried = heir.Of is null ? "" : $"({(v.Of is null || heir.Bare.Contains(v.Name) ? Zero(heir.Of) : Carry(v.Of, heir.Of, "was"))})";
                    arms.Add($"{v.Name}{(carried.Contains("was", StringComparison.Ordinal) ? "(was)" : "")} {{ {target} = .{heir.Name}{carried} }}");
                }
                yield return $"match {read} {{ {string.Join(' ', arms)} }}";
                yield break;
            }
            if (to is Ty.Population of && from is Ty.Population was0 && stops) {
                // Each member that lived is there already, and only what the script holds is gone.
                var lines = InPlace(of.Element, was0.Element, "one", "was", depth + 1).ToList();
                yield return lines.Exists(l => l.Contains("was", StringComparison.Ordinal)) ? $"for (id, was) in {read} {{ if let one = &{target}[id] {{ {string.Join(' ', lines)} }} }}" : $"for (id, one) in &{target} {{ {string.Join(' ', lines)} }}";
                yield break;
            }
            if (to is Ty.Population crowd) {
                var i = depth == 0 ? "i" : $"i{depth}";
                yield return from switch {
                    Ty.Array { Element: Ty.Enum { Optional: true, Some.Of: { } some } } many => $"for {i} in 0..{many.Count} {{ if let was = {read}[{i}] {{ {target}.add({Carry(some, crowd.Element, "was")}) }} }}",
                    Ty.Array many => $"for {i} in 0..{many.Count} {{ {target}.add({Carry(many.Element, crowd.Element, $"{read}[{i}]")}) }}",
                    Ty.Population before => $"for (id, was) in {read} {{ {target}[id] = {Carry(before.Element, crowd.Element, "was")} else {{ continue }} }}",
                    _ => $"{target}.clear()",
                };
            } else if (to is Ty.Array a && from is Ty.Array b) {
                var i = depth == 0 ? "i" : $"i{depth}";
                foreach (var line in InPlace(a.Element, b.Element, $"{target}[{i}]", $"{read}[{i}]", depth + 1, all || a.Count < b.Count))
                    yield return $"for {i} in 0..{Math.Min(a.Count, b.Count)} {{ {line} }}";
            } else if (to is Ty.Record r && from is Ty.Record old && (r.InPlace || stops || depth > 0 && old.Members.Any(o => r.Members.Any(m => (m.Name == o.Name || m.Was.Contains(o.Name)) && Told(o.Type, m.Type))))) {
                foreach (var m in r.Members) {
                    if (old.Members.FirstOrDefault(o => o.Name == m.Name || m.Was.Contains(o.Name)) is { } o && !(stops && !Scripted(m.Type) && Same(o.Type, m.Type)))
                        foreach (var line in !Scripted(m.Type) && Same(o.Type, m.Type) && !r.InPlace ? [$"{target}.{m.Name} = {read}.{o.Name}"] : InPlace(m.Type, o.Type, $"{target}.{m.Name}", $"{read}.{o.Name}", depth, all)) yield return line;
                }
            } else if (!to.InPlace) {
                yield return $"{target} = {Carry(from, to, read)}";
            }
        }
        var name = f.Name;
        if (Suffixes.IsScript(f.Type)) {
            return [$"{name}.stop()"];
        }
        var old = previous.Root.Fields.First(x => x.Key == name || f.Was.Contains(x.Key));
        var (type, read) = (Ty.FromLayout(old.Type, old.Key), $"old.{old.Key}");
        return f.Type.InPlace || Told(type, f.Type) ? InPlace(f.Type, type, name, read, 0) : [$"{name} = {Carry(type, f.Type, read)}"];
    }

    /// <summary>Generates a default conversion expression from a previous field value for a <c>migrate</c> placeholder edit.</summary>
    static string Carry(Ty type, Ty to, string read) {
        if (type is Ty.Enum { Optional: true } && !Same(type, to)) {
            return $"{read} else {Zero(to)}";
        }
        if (to is Ty.Enum { Optional: true } kept && !Same(type, to)) {
            return Carry(type, kept.Some.Of!, read);
        }
        if (to is Ty.Plain p) {
            if (type.Pir == p.Type) return type.Domain.Within(p.Domain) ? read : $"clamp({read})";
            if (p.Limits is not null) return $"clamp({Carry(type, p.Bare, read)})";
        }
        if (Same(type, to)) {
            return read;
        }
        if (type is Ty.Record before && to is Ty.Record after) {
            var parts = after.Members.Select(m => {
                var old = before.Members.FirstOrDefault(o => m.Name == o.Name || m.Was.Contains(o.Name));
                var value = old is null ? Zero(m.Type) : Carry(old.Type, m.Type, $"{read}.{old.Name}");
                return $"{m.Name} = {value}";
            });
            return $"{after}({string.Join(", ", parts)})";
        }
        if (to is Ty.Enum now) {
            var (number, whole) = (type is Ty.Enum ? $"{type.Held}({read})" : read, type.Held);
            if (whole is not { IsInt: true, IsVector: false }) {
                return Zero(now);
            }
            var fits = whole == now.Whole ? number : Range.Of(whole).Within(Range.Of(now.Whole)) ? $"{now.Whole}({number})" : $"sat({now.Whole}({number}))";
            if (now.Set) {
                return $"{now}({fits})";
            }
            // Map each old variant by name; unmatched variants fall back to the first variant for author review.
            var told = type is Ty.Enum old2 ? old2.Values.Select(v => (v.Number, Name: now.Successor(v.Name)?.Name ?? now.Values[0].Name)).ToList() : now.Values.Select(v => (v.Number, v.Name)).ToList();
            return string.Concat(told.SkipLast(1).Select(v => $"if {number} == {v.Number} then .{v.Name} else ")) + $".{told[^1].Name}";
        }
        if (type is Ty.Enum numbers && to.Scalar is { IsInt: true } plain) {
            return Range.Of(numbers.Whole).Within(Range.Of(plain)) ? $"{plain}({read})" : $"sat({plain}({read}))";
        }
        if (type.Pir is { } a && to.Pir is { } b && a.Lanes == b.Lanes) {
            if (a.IsFixed && b.IsInt) {
                return b.Kind == Kind.I64 ? $"round({read})" : $"sat(round({read}))";
            }
            if (a.IsInt && b.IsInt) {
                var cast = $"{b.Element}({read})";
                return Range.Of(a).Within(Range.Of(b)) ? cast : $"sat({cast})";
            }
        }
        return ConvertText(type, to, read);
    }

    /// <summary>Returns whether migrating between <paramref name="from"/> and <paramref name="to"/> requires a <c>match</c> over enum payloads.</summary>
    static bool Told(Ty from, Ty to) => (from, to) is (Ty.Enum a, Ty.Enum b) && a.Optional == b.Optional && (a.Holds || b.Holds) && !Same(a, b);

    /// <summary>Matches predecessor structs by members and old enum variants by retained numbers and payload types.</summary>
    static bool Same(Ty a, Ty b) => a == b || (a is Ty.Array left && b is Ty.Array right && left.Count == right.Count && Same(left.Element, right.Element))
        || (a is Ty.Record x && b is Ty.Record y && (Old(x.Name, x.Home) || Old(y.Name, y.Home))
        && x.Members.Count == y.Members.Count && x.Members.Zip(y.Members).All(p => p.First.Name == p.Second.Name && Same(p.First.Type, p.Second.Type)))
        || (a is Ty.Enum e && b is Ty.Enum f && Old(e.Name, e.Home) && e.Whole == f.Whole && e.Set == f.Set
            && e.Values.All(v => f.Successor(v.Name) is not { } w || w.Number == v.Number && (v.Of is null ? w.Of is null : w.Of is not null && Same(v.Of, w.Of)))
            && e.Placed == f.Placed)
        || (a is Ty.Enum { Optional: true } p && b is Ty.Enum { Optional: true } q && Same(p.Some.Of!, q.Some.Of!));
    static bool Old(string name, string? home) => name == "old" && home is null;

    /// <summary>Formats a possible conversion or a placeholder value of the target type.</summary>
    static string ConvertText(Ty from, Ty to, string text) {
        if (to is Ty.Enum e) {
            return Named(e, text) ?? (!e.Set ? Zero(to) : from == e.Number ? $"{e}({text})" : from.Scalar is { IsInt: true } ? $"{e}({e.Whole}({text}))" : Zero(to));
        }
        if (from is Ty.Enum { Numbered: false, Set: false }) {
            return Zero(to);
        }
        if (from is Ty.Enum && to.Scalar is { IsInt: true }) {
            return $"{to}({text})";
        }
        if (from == Ty.Ptr && to is Ty.Ref r) {
            return $"&{r.Target}({text})";  // Pointers must be given an explicit struct type.
        }
        if (from.Pir is not { } a || to.Pir is not { } b) {
            return Zero(to);
        }
        if (a.Element == b.Element && a.IsVector != b.IsVector) {
            return b.IsVector ? "(" + string.Join(", ", Enumerable.Repeat(text, b.Lanes)) + ")" : $"({text}).x";
        }
        if (a.Lanes != b.Lanes) {
            return Zero(to);
        }
        return (a.Kind, b.Kind) switch {
            (Kind.Fixed32 or Kind.Unit64, Kind.Fixed64) => $"fixed64({text})",
            (Kind.Fixed64, Kind.Unit64) => $"unit64(clamp({text}, -2, 1.99998))",
            (Kind.Fixed64, Kind.Fixed32) => $"fixed32({text})",
            (Kind.Bool, _) when !b.IsVector && b.IsNumeric => $"(if {text} then 1 else 0)",
            (_, Kind.Bool) when !a.IsVector && (a.IsNumeric || a.Kind == Kind.Ptr) => a.Kind == Kind.Ptr ? $"({text}) != null" : $"({text}) != 0",
            _ when a.IsInt && (b.IsFixed || b.IsInt || b.IsFloat) && !b.IsVector => $"{b}({text})",
            (Kind.Ptr, Kind.U64) => $"u64({text})",
            (Kind.U64, Kind.Ptr) => $"ptr({text})",
            _ when a.IsFixed && b.IsInt => $"round({text})",
            _ => Zero(to),
        };
    }

    /// <summary>Formats a source-level default expression for <paramref name="type"/>, used in placeholder edits.</summary>
    static string Zero(Ty type) => type switch {
        Ty.Plain { Limits: { } b } p when type.Domain.ExcludesZero => p.Type.IsVector
            ? $"({string.Join(", ", Enumerable.Repeat(Zero(p.Lane), p.Type.Lanes))})" : Bounds.Spell(p.Type.Kind, b.Low),
        Ty.Plain { Type: { IsVector: true } v } => "(" + string.Join(", ", Enumerable.Repeat(v.Kind == Kind.Bool ? "false" : "0", v.Lanes)) + ")",
        Ty.Plain { Type.Kind: Kind.Bool } => "false",
        Ty.Plain { Type.Kind: Kind.Ptr } => "null",
        _ when type.InPlace => "0",
        Ty.Enum e => (e.Values.FirstOrDefault(v => v.Of is null && v.Number.IsZero) ?? e.Values.FirstOrDefault(v => v.Of is null) ?? e.Values[0]) is var v ? $".{v.Name}{(v.Of is null ? "" : $"({Zero(v.Of)})")}" : "",
        Ty.Maybe or Ty.Enum { Optional: true } => "none",
        Ty.View { Writes: false, Count: null, Element: Ty.Plain { Type.Kind: Kind.U8 } } => "\"\"",
        Ty.View v => $"stack([{v.Element}; {v.Count ?? 1}])",
        Ty.Ref r => $"&{r.Target}(null)",
        // The place that takes it says the type that is left open.
        Ty.Record { Positional: true } r => $"{r with { Of = [] }}({Zeros(r)})",
        Ty.Record r => $"{r with { Of = [] }}({string.Join(", ", r.Members.Where(m => m.Start is null && !m.Type.Begins).Select(m => $"{m.Name} = {Zero(m.Type)}"))})",
        _ => "0",
    };

    /// <summary>Zeros for the members of a positional struct from number <paramref name="from"/> to the last that has no default.</summary>
    static string Zeros(Ty.Record r, int from = 0) => string.Join(", ", r.Members.Take(1 + Enumerable.Range(0, r.Members.Count).LastOrDefault(i => r.Members[i].Start is null && !r.Members[i].Type.Begins, -1)).Skip(from).Select(m => Zero(m.Type)));

    /// <summary>Returns the enum variant name matching a numeric literal, or null if none matches.</summary>
    static string? Named(Ty to, string text) {
        if (to is not Ty.Enum e) {
            return null;
        }
        var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return BigInteger.TryParse(hex ? "0" + text[2..] : text, hex ? NumberStyles.HexNumber : NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && e.Values.Any(v => v.Number == n) ? e.Spelled(n) : null;
    }
}
