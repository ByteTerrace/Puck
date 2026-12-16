using System.CommandLine;

namespace Puck.Cli;

/// <summary>
/// One family of checked-in generated files and the generator that owns it: a subcommand of <c>puck generate</c> that
/// writes the family from its sources, or under <c>--check</c> compares it and writes nothing.
/// </summary>
/// <param name="Create">Creates the product's subcommand, named for the product, carrying <c>--check</c> and any option of
/// its own.</param>
/// <param name="Run">Writes the product, or with <see langword="true"/> compares it, with every option of its own at its
/// default; returns the exit code (<see cref="CliExit"/>).</param>
/// <param name="Builds">Whether generating the product builds and runs a project (a World boot, a test run), so the
/// default <c>puck generate --check</c> leaves it out and the gate runs it as a step of its own.</param>
public sealed record CliGeneratedProduct(Func<Command> Create, Func<bool, int> Run, bool Builds = false);

/// <summary>
/// The <c>puck generate</c> verb: the one registry of checked-in generated files. Each product is a subcommand; with no
/// product, <c>--check</c> runs every product that builds nothing, which is the list both the gate and CI run, so the two
/// cannot disagree about which generated files are checked.
/// </summary>
public static class GenerateCommand {
    /// <summary>The verb's name.</summary>
    public const string Verb = "generate";

    /// <summary>Creates the verb over the registry.</summary>
    /// <param name="products">Every generated product, each once.</param>
    /// <returns>The <c>generate</c> command with one subcommand per product, in ordinal name order.</returns>
    public static Command Create(IReadOnlyList<CliGeneratedProduct> products) {
        var check = CliOptions.Check(description: "Regenerate every product that builds nothing in memory and compare each with the checked-in files; write nothing, and exit 1 naming each stale one.");
        var command = new Command(
            description: "Write the checked-in generated files from their sources, or check them.",
            name: Verb
        ) { check };
        var created = products.Select(selector: static product => (Product: product, Command: product.Create()))
            .OrderBy(keySelector: static entry => entry.Command.Name, comparer: StringComparer.Ordinal)
            .ToArray();

        foreach (var (_, subcommand) in created) {
            command.Subcommands.Add(item: subcommand);
        }
        command.SetAction(action: parseResult => RunAll(
            check: parseResult.GetValue(option: check),
            products: [.. created.Where(predicate: static entry => !entry.Product.Builds).Select(selector: static entry => (entry.Command.Name, entry.Product.Run))]
        ));
        command.Detail(detail: $"""
            Each subcommand is one product: `puck generate <product>` writes it from its sources and
            `puck generate <product> --check` compares it, writing nothing. With no product,
            `puck generate --check` checks every product that builds nothing ({string.Join(separator: ", ", values: created.Where(predicate: static entry => !entry.Product.Builds).Select(selector: static entry => entry.Command.Name))}),
            the list the gate and CI both run. The products that build and run a project
            ({string.Join(separator: ", ", values: created.Where(predicate: static entry => entry.Product.Builds).Select(selector: static entry => entry.Command.Name))}) run only by name; the gate runs each as a step of its own.

            Exit codes: 0 every product written or matched; 1 a check found a product stale; 2 a
            product could not run (each product's line on standard error names it).
            """);

        return command;
    }
    /// <summary>Runs products in order, every one even after one fails, and folds their exit codes: a refusal outranks a
    /// stale product, which outranks success.</summary>
    /// <param name="check">Compare rather than write.</param>
    /// <param name="products">The products by name.</param>
    /// <returns><see cref="CliExit.Refused"/> when any product refused; else <see cref="CliExit.Failed"/> when any was
    /// stale; else <see cref="CliExit.Success"/>.</returns>
    public static int RunAll(bool check, IReadOnlyList<(string Name, Func<bool, int> Run)> products) {
        var stale = new List<string>();
        var refused = new List<string>();

        foreach (var (name, run) in products) {
            var code = run(arg: check);

            if (code == CliExit.Refused) {
                refused.Add(item: name);
            } else if (code != CliExit.Success) {
                stale.Add(item: name);
            }
        }
        Console.Error.WriteLine(value: $"puck {Verb}: {products.Count} product(s) {(check ? "checked" : "written")}{((stale.Count > 0) ? $"; stale: {string.Join(separator: ", ", values: stale)}" : string.Empty)}{((refused.Count > 0) ? $"; could not run: {string.Join(separator: ", ", values: refused)}" : string.Empty)}.");

        return ((refused.Count > 0)
            ? CliExit.Refused
            : ((stale.Count > 0) ? CliExit.Failed : CliExit.Success));
    }
}
