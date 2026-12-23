using Puck.Formats;

namespace Puck.Compiler;

/// <summary>Says where in the source of a module or a world the reason stands that a running state does not fit a new plan (<c>spec/layout.md §7</c>).</summary>
/// <remarks>The composer in Puck finds what does not fit. Its place is a declaration of a module, which only the checker of modules knows.</remarks>
static class Unfit {
    /// <summary>Resolves a rejected layout path (<c>spec/layout.md §5</c>) to its owning module, declaration, syntax item, and prior types.</summary>
    static (ModuleSymbol Module, Syntax Holder, Syntax? Item, LType? Held, LType? Was)? Declared(string[] path, ModuleSymbol module, IReadOnlyDictionary<string, ModuleProduct> modules, StructType running) {
        static string? Key(Syntax item) => Checker.NameOf(item, item.Kind == SyntaxKind.Retired ? 1 : 0);
        if (module.Syntax.Child(SyntaxKind.State) is not { } holder) {
            return null;
        }
        LType? was = running;
        Ty? type = null;
        for (var i = 1; ; i++) {
            var item = holder.Nodes.Where(n => n.Kind is SyntaxKind.Field or SyntaxKind.Member or SyntaxKind.EnumValue or SyntaxKind.Retired && Key(n) == path[i]).Select(n => (Syntax?)n).FirstOrDefault();
            // Match predecessor fields under any name listed in a `from` lineage clause.
            string[] names = [path[i], .. item?.Child(SyntaxKind.Lineage)?.All(SyntaxKind.Name).Select(n => n.Text) ?? []];
            var held = was;
            was = was switch { StructType st => st.Fields.FirstOrDefault(f => names.Contains(f.Key))?.Type, EnumType e => e.Values.FirstOrDefault(v => names.Contains(v.Key))?.Of, _ => null };
            if (i == path.Length - 1) {
                return (module, holder, item, held, was);
            }
            while (was is ArrayType or PoolType or EnumType { Optional: true }) {
                was = was switch { ArrayType a => a.Element, PoolType p => p.Element, _ => ((EnumType)was).Values[1].Of };
            }
            type = type is null ? module.Fields.FirstOrDefault(f => f.Variable.Name == path[i])?.Variable.Type : type is Ty.Enum { } e2 ? e2.Find(path[i])?.Of : ((Ty.Record)type).Members.FirstOrDefault(m => m.Name == path[i])?.Type;
            while (type is Ty.Array or Ty.Population or Ty.Enum { Optional: true }) {
                type = type switch { Ty.Array b => b.Element, Ty.Population p => p.Element, _ => ((Ty.Enum)type).Some.Of };
            }
            var (name, home) = type switch { Ty.Record r => (r.Name, r.Home), Ty.Enum e => (e.Name, e.Home), _ => ("", null) };
            if (home is null || (home.Length == 0 ? module : modules.GetValueOrDefault(home)?.Symbol) is not { } next || !next.Declarations.TryGetValue(name, out holder)) {
                return null;
            }
            module = next;
        }
    }

    /// <summary>Builds the edit for an enum variant payload transition (<c>spec/layout.md §7</c>): default value, <c>from</c> clause, or empty-parentheses marker.</summary>
    static Edit Holds(Syntax name, string key) {
        if (key == "=" && name.Nodes[0] is var type) {
            return new Edit(Span.At(type.Span.End), $" = {(type.Text is [>= 'A' and <= 'Z', ..] ? $"{type.Text}()" : "0")}", Trust: Trust.Placeholder);
        }
        if (name.Child(SyntaxKind.Lineage) is not { } lineage) {
            return new Edit(Span.At(name.Span.End), $" from {key}");
        }
        if (lineage.All(SyntaxKind.Name).Where(n => n.Text == key.TrimEnd('(', ')')).Select(n => (Syntax?)n).FirstOrDefault() is not { } there) {
            return new Edit(Span.At(lineage.Span.End), $", {key}");
        }
        return key.EndsWith(')') ? new Edit(Span.At(there.Span.End), "()") : new Edit(new Span(there.Span.End, there.Span.End + name.Tree.Source.Text.AsSpan(there.Span.End).IndexOf(')') + 1), "");
    }

    /// <summary>Appends an earlier name to an item's <c>from</c> lineage clause.</summary>
    static Edit Earlier(Syntax item, string name) => item.Child(SyntaxKind.Lineage) is { } lineage ? new(Span.At(lineage.Span.End), $", {name}") : new(Span.At(item.Span.End), $" from {name}");

    static IEnumerable<Syntax> Names(Syntax s) => s.Kind == SyntaxKind.Name ? [s] : s.Nodes.SelectMany(Names);

    static string Free(string name, IEnumerable<string> taken) => Enumerable.Range(2, 1000).Select(n => $"{name}{n}").First(n => !taken.Contains(n));

    /// <summary>Renames the declaration and its recorded local references.</summary>
    static IEnumerable<Edit> Another(ModuleSymbol module, Syntax holder, Syntax item) {
        var (name, at) = (Checker.NameOf(item, 0)!, item.Token(TokenKind.Name)!.Value.Span);
        var of = holder.Kind == SyntaxKind.State ? "state" : holder.TextOf(holder.Declared!.Value);
        var fresh = Free(name, holder.Nodes.SelectMany(n => n.Kind == item.Kind || n.Kind == SyntaxKind.Retired ? Names(n).Select(x => x.Text).Append(Checker.NameOf(n, 0)!) : []));
        return module.References.Where(r => r.Module.Length == 0 && r.Name == of && r.Member == name).Select(r => r.At).Prepend(at).Distinct().Select(a => new Edit(a, fresh));
    }

    /// <summary>Reports a layout migration error (<c>spec/layout.md §7</c>) at the offending declaration without modifying the running plan.</summary>
    public static void Tell(Refusal r, Syntax world, Instance[] instances, IReadOnlyDictionary<string, ModuleProduct> modules, WorldProduct old, Diagnostics diagnostics) {
        var path = r.Path?.Split('/') ?? [];
        var instance = instances.FirstOrDefault(i => path.Length > 0 && i.Key == path[0]);
        if (instance is null || modules[instance.Module].Symbol is not { } symbol) {
            diagnostics.Add(r.Code, world.Tree.Source, world.Span, r.Text);
            return;
        }
        if (path.Length == 1 && r.Key is { } earlier) {
            if (instances.FirstOrDefault(i => i.Key == earlier) is { } late) {
                // Update references to the renamed instance key as well.
                var asks = instances.SelectMany(i => i.Syntax.Nodes).Where(n => n.Kind != SyntaxKind.Lineage).SelectMany(Names).Where(n => n.Text == earlier).Select(n => n.Span);
                diagnostics.Add(r.Code, world.Tree.Source, late.Span, r.Text, [Earlier(instance.Syntax, earlier), .. asks.Prepend(late.Span).Distinct().Select(a => new Edit(a, Free(earlier, instances.Select(i => i.Key))))]);
                return;
            }
            diagnostics.Add(r.Code, world.Tree.Source, instance.Span, r.Text, new Edit(Span.At(instance.Syntax.Span.End), instance.Was.Count == 0 ? $" from {earlier}" : $", {earlier}"));
            return;
        }
        if (r.Key == Scripts.Stops && symbol.Syntax.All(SyntaxKind.Script).Where(s => Checker.NameOf(s, 1) == path[1]).Select(s => (Syntax?)s).FirstOrDefault() is { } script) {
            var stop = $"{path[1]}.stop()";
            diagnostics.Add(r.Code, symbol.Source, script.Declared!.Value.Span, r.Text, symbol.Syntax.Child(SyntaxKind.Migrate)?.Child(SyntaxKind.Block) is { } migrate
                ? new Edit(Span.At(migrate.Span.Start + 1), $" {stop}", Trust: Trust.Placeholder) : new Edit(Span.At(script.Span.End), $"\n\nmigrate {{ {stop} }}", Trust: Trust.Placeholder));
            return;
        }
        if (r.Key == Scripts.Stops && symbol.Fields.FirstOrDefault(f => f.Variable.Name == path[1]) is { } holder) {
            diagnostics.Add(r.Code, symbol.Source, holder.Name, r.Text, Checker.SuggestMigration(symbol, old.Layout(old.Plan.Blocks.First(b => b.Key == instance.Key || instance.Was.Contains(b.Key)).Layout)));
            return;
        }
        var running = old.Layout(old.Plan.Blocks.First(b => b.Key == instance.Key || instance.Was.Contains(b.Key)).Layout);
        if (path.Length < 2 || Declared(path, symbol, modules, running.Root) is not { } at) {
            var gone = r.Key ?? path[^1];
            diagnostics.Add(r.Code, symbol.Source, symbol.Syntax.Span, r.Text, symbol.Syntax.Child(SyntaxKind.State) is { } state
                ? new Edit(Span.At(state.Span.End - 1), $"  retired {gone}\n") : new Edit(Span.At(symbol.Syntax.Token(TokenKind.Name, 1)!.Value.End), $"\nstate {{ retired {gone} }}"));
            return;
        }
        if (r.Code == "LAY08") {
            if (at.Item is { Kind: SyntaxKind.EnumValue } item && at.Holder.Token(TokenKind.Name) is { } word && at.Holder.TextOf(word) != "flags" && r.Key is { } said) {
                diagnostics.Add(r.Code, at.Module.Source, item.Token(TokenKind.Name)!.Value.Span, r.Text, said.EndsWith('!') ? [Earlier(item, said[..^1] + "()"), .. Another(at.Module, at.Holder, item)] : [Holds(item, said)]);
                return;
            }
            if (at.Item is { Kind: SyntaxKind.EnumValue or SyntaxKind.Retired } value && r.Key is not null) {
                var number = value.Nodes[0].Span;
                diagnostics.Add(r.Code, at.Module.Source, number, r.Text, new Edit(number, r.Key!, Trust: Trust.Placeholder));
                return;
            }
            var field = symbol.Fields.First(f => f.Variable.Name == path[1]);
            var (before, now) = (path.Length == 2 ? at.Was : null, field.Variable.Type.ToLayout());
            var narrower = (before, now) is (ScalarType a, ScalarType b) && a.Kind == b.Kind || (before, now) is (VecType c, VecType d) && (c.Element, c.Count) == (d.Element, d.Count);
            diagnostics.Add(r.Code, symbol.Source, field.Type, !narrower ? r.Text : new Message($"Range of `{path[1]}` changed from `{before}` to `{now}`") {
                Note = "Earlier saves can hold a value outside the new range.",
                Help = $"Write `migrate {{ {Checker.Carries(field, running).Single()} }}` to clamp out-of-range values to the nearest bound.",
            }, Checker.SuggestMigration(symbol, running));
            return;
        }
        if (at.Item is { } first && r.Key is { } lost && at.Holder.Nodes.Where(x => x.Kind == first.Kind && x != first && Checker.NameOf(x, 0) == lost).Select(x => (Syntax?)x).FirstOrDefault() is { } taken) {
            diagnostics.Add(r.Code, at.Module.Source, taken.Token(TokenKind.Name)!.Value.Span, r.Text, [Earlier(first, lost), .. Another(at.Module, at.Holder, taken)]);
            return;
        }
        if (at.Held is EnumType { Set: false } had) {
            // Only a variant that the refusal names is certain. That a new one stands for the lost one is a guess, and saved values would turn into it.
            static IEnumerable<string> Before(Syntax v) => v.Child(SyntaxKind.Lineage)?.All(SyntaxKind.Name).Select(n => n.Text) ?? [];
            var names = at.Holder.All(SyntaxKind.EnumValue).ToList();
            var fresh = names.Where(v => !had.Values.Any(o => o.Key == Checker.NameOf(v, 0) || Before(v).Contains(o.Key))).ToList();
            var heir = at.Item ?? (fresh.Count == 1 ? fresh[0] : names[0]);
            diagnostics.Add(r.Code, at.Module.Source, heir.Token(TokenKind.Name)!.Value.Span, r.Text,
                new Edit(Span.At(heir.Span.End), $"{(Before(heir).Any() ? "," : " from")} {r.Key}", Trust: at.Item is null ? Trust.Suggestion : Trust.Fix));
            return;
        }
        // Retire removed names, or restore a dropped `from` lineage entry.
        var name = r.Key ?? path[^1];
        if (at.Item is { } kept && (kept.Kind != SyntaxKind.Retired || at.Held is EnumType)) {
            var lineage = kept.Child(SyntaxKind.Lineage);
            diagnostics.Add(r.Code, at.Module.Source, kept.Token(TokenKind.Name, kept.Kind == SyntaxKind.Retired ? 1 : 0)!.Value.Span, r.Text, new Edit(Span.At(kept.Span.End), lineage is null ? $" from {name}" : $", {name}"));
            return;
        }
        var (text, place) = ((Message)r.Text, at.Holder.Kind == SyntaxKind.State ? at.Holder.Token(TokenKind.Name)!.Value.Span : at.Holder.Declared!.Value.Span);
        if (at.Held is StructType own && own.Fields.FirstOrDefault(f => f.Key == name || f.Was.Contains(name)) is { } removed) {
            var current = at.Holder.Kind == SyntaxKind.State ? at.Module.State!.Root : (StructType)at.Module.Structs[at.Holder.TextOf(at.Holder.Declared!.Value)].ToLayout();
            var added = current.Fields.Where(f => f.Type == removed.Type && !own.Fields.Any(o => o.Key == f.Key || f.Was.Contains(o.Key))).ToList();
            if (removed.Key != name) {
                text = new($"`{name}`, the earlier name of `{removed.Key}`, is not retired") { Note = $"A save from before the rename holds the field as `{name}`.", Help = $"Write `retired {name}` as well." };
            } else if (added.Count != 1) {
                text = new($"Field `{name}` was removed but not retired") { Note = "Earlier saves hold its value. Retiring the field discards it.", Help = $"Write `retired {name}`, or add `from {name}` to the field that replaces it." };
            } else {
                var heir = at.Holder.Nodes.First(n => n.Kind is SyntaxKind.Field or SyntaxKind.Member && Checker.NameOf(n, 0) == added[0].Key);
                diagnostics.Add(r.Code, at.Module.Source, heir.Token(TokenKind.Name)!.Value.Span, new($"Field `{added[0].Key}` is new while `{name}` was removed") {
                    Note = $"Earlier saves hold `{name}`, which has the same type.",
                    Help = $"Add `from {name}` if this is a rename; otherwise write `retired {name}`, which discards the value.",
                }, Earlier(heir, name));
                return;
            }
        }
        var numbered = at.Held is EnumType held && held.Values.Concat(held.Retired).FirstOrDefault(v => v.Key == name) is { } former ? $" = {former.Number}" : "";
        diagnostics.Add(r.Code, at.Module.Source, place, text,
            new Edit(Span.At(at.Holder.Span.End - 1), $"  retired {name}{numbered}\n"));
    }
}
