using System.Collections.Concurrent;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

static partial class Both {
    /// <summary>
    /// What a module gets of others once no checker in C# stands beside: the interfaces and the code that the checker in Puck itself makes of these, each made of those before it, in
    /// the order of the imports. Beside C#, `both` hands over what C# makes, so that a mistake in an interface would never reach the modules that read it.
    /// </summary>
    internal sealed class Chain {
        /// <summary>What Puck makes of a module that others see.</summary>
        /// <param name="Differs">Whether others see another interface than C# makes. It has that of C# where Puck does not take the module.</param>
        internal sealed record One(ModuleInterface Face, Module? Pir, bool Differs);
        readonly ConcurrentDictionary<Digest, Lazy<One>> known = [];

        /// <summary>The modules that <paramref name="module"/> can see. All see the three that some steps of the language call, but these and what they import, which would go round in a circle.</summary>
        static Dictionary<string, ModuleProduct> Below(Compiled made, Syntax module) {
            ModuleProduct? Find(string name) => made.Modules.GetValueOrDefault(name);
            string[] always = [Checker.ViewsIn, Hashing.In, Checker.PlacesIn];
            var imports = Checker.ImportsOf(module).Select(i => i.Name);
            if (ModuleProduct.Reach(always, Find).All(m => m.Name != module.Name(1))) imports = imports.Concat(always);
            return ModuleProduct.Reach(imports, Find).ToDictionary(m => m.Name, StringComparer.Ordinal);
        }

        One Of(Compiled made, string name) {
            var m = made.Modules[name];
            using var tree = Only(m.Source!, name);
            var below = Below(made, tree.Root.All(SyntaxKind.Module).First());
            // Cases have modules of the same name. The same text over the same texts is the same module.
            var key = Bodies.Hash(string.Join('\n', below.Values.Select(b => $"{b.Name} {Bodies.Hash(b.Source!.Text)}").Order(StringComparer.Ordinal).Prepend($"{name} {Bodies.Hash(m.Source!.Text)}")));
            return known.GetOrAdd(key, _ => new(() => {
                using var own = Only(m.Source!, name);
                var r = Checked(own, made, below, Front.Asked.None, null);
                return r.Why is not null || r.Interface.Length == 0 ? new(m.Interface, m.Pir, false)
                    : new(ModuleInterface.Decode(r.Interface), Lowering.Passed(Parser.Parse(r.Pir), new Stages()), !m.Interface.Encoded.AsSpan().SequenceEqual(r.Interface));
            })).Value;
        }

        Front.CheckResult Checked(Tree tree, Compiled made, Dictionary<string, ModuleProduct> below, Front.Asked asked, Diagnostics? said, LayoutDescriptor? before = null) {
            var ones = below.Keys.ToDictionary(n => n, n => Of(made, n), StringComparer.Ordinal);
            return Front.Checked(tree, [.. ones.Values.Select(o => o.Face)], names => Bodies.Lent(names, o => below.GetValueOrDefault(o) is { Travels: true } ? ones[o].Pir : null), asked: asked, said: said, interfaces: made.Interfaces.Values, before: before);
        }

        /// <summary>
        /// What the checker in Puck says of <paramref name="tree"/> with all that it makes itself of the others, and what of that is other than in C#, or null where nothing is: then
        /// it is asked the same again. <paramref name="lent"/> are the functions whose code it asked for to work out constants, and null where it asked for none.
        /// </summary>
        public (Front.CheckResult Says, string By)? Again(Tree tree, Compiled made, Front.Asked asked, string[]? lent, Diagnostics? said = null, LayoutDescriptor? before = null) {
            var below = Below(made, tree.Root.All(SyntaxKind.Module).First());
            var by = below.Keys.Where(n => Of(made, n).Differs).Order(StringComparer.Ordinal).Select(n => $"the interface of {n}").ToList();
            string Code(Func<string, Module?> of) => Bodies.Lent(lent!, o => below.GetValueOrDefault(o) is { Travels: true } ? of(o) : null);
            if (lent is not null && Code(o => below[o].Pir) != Code(o => Of(made, o).Pir)) by.Add($"the code of {string.Join(", ", lent)} for constants");
            return by.Count == 0 ? null : (Checked(tree, made, below, asked, said, before), string.Join(", ", by));
        }
    }
}
