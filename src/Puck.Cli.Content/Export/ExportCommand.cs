using System.CommandLine;
using System.ComponentModel;
using Puck.Assets;
using Puck.HumbleGamingBrick;
using Puck.HumbleGamingDeck.Forge;

namespace Puck.Cli.Export;

/// <summary><c>puck export</c>: writes a binary the engine derives from maintained source to a file, with its SHA-256:
/// the HGB boot ROMs, the AGB BIOS, the Humble Gaming Deck's cartridges and the Rust addon guests. The engine derives
/// the same images through its counted cache where it needs them (a World's loaders, <c>puck assemble</c>'s prewarm);
/// this verb is the door that writes one out.</summary>
public static class ExportCommand {
    // The deck folder the gallery's toybox loads its authored cartridges from.
    private const string DeckSource = "worlds/gallery/cartridges/deck";

    /// <summary>Creates the <c>export</c> verb.</summary>
    /// <returns>The verb.</returns>
    public static Command Create() => new(
        description: "Write a binary the engine derives from maintained source (HGB boot ROMs, the AGB BIOS, Deck cartridges, Rust guests) to a file, with its SHA-256.",
        name: "export"
    ) {
        HgbBoot(), AgbBios(), Deck(), Wasm(),
    };

    private static bool IsReported(Exception exception) =>
        (exception is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or Puck.Abstractions.Machines.MachineContentException);

    /// <summary>Writes the HGB boot ROM of every <see cref="ConsoleModel"/>, one lowercase model-name <c>.bin</c> each.</summary>
    /// <param name="output">The directory that receives the images.</param>
    /// <returns>0 written; 2 a revision did not build or an image could not be written.</returns>
    public static int RunHgbBoot(string output) {
        const string Verb = "export hgb-boot";

        try {
            var directory = Path.GetFullPath(path: output);
            var images = Enum.GetValues<ConsoleModel>().AsParallel().AsOrdered().Select(selector: static model => (
                Name: (model.ToString().ToLowerInvariant() + ".bin"),
                Bytes: HgbFirmware.GetImage(model: model)
            )).ToArray();

            foreach (var image in images) {
                GeneratedArtifact.Write(bytes: image.Bytes, path: Path.Combine(path1: directory, path2: image.Name), verb: Verb);
            }
            return CliExit.Success;
        } catch (AggregateException exception) when (exception.Flatten().InnerExceptions.All(predicate: IsReported)) {
            // A revision that fails to calibrate surfaces from the concurrent build wrapped with any others that failed.
            foreach (var inner in exception.Flatten().InnerExceptions) {
                Console.Error.WriteLine(value: $"puck {Verb}: {inner.Message}");
            }
            return CliExit.Refused;
        } catch (Exception exception) when (IsReported(exception: exception)) {
            return CliExit.Refuse(verb: Verb, what: "the build", why: exception.Message);
        }
    }
    /// <summary>Builds the Puck AGB BIOS from its freestanding C and ARM sources and writes it.</summary>
    /// <param name="source">The directory of the maintained sources, or <see langword="null"/> for those embedded in this
    /// build.</param>
    /// <param name="output">The 16 KiB image's path.</param>
    /// <param name="clang">The native Clang with the ARM target.</param>
    /// <param name="linker">The native ld.lld.</param>
    /// <returns>0 written; 2 the sources, the toolchain or the output were refused, and nothing was written.</returns>
    public static int RunAgbBios(string? source, string output, string clang, string linker) {
        const string Verb = "export agb-bios";

        try {
            var bytes = Puck.AdvancedGamingBrick.AgbFirmwareCompiler.GetImage(
                source: ((source is null) ? null : Path.GetFullPath(path: source)), clang: clang, linker: linker);

            GeneratedArtifact.Write(bytes: bytes, path: Path.GetFullPath(path: output), verb: Verb);
            return CliExit.Success;
        } catch (Exception exception) when (IsReported(exception: exception)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: Path.GetFullPath(path: output)), why: exception.Message);
        }
    }
    /// <summary>Builds the Humble Gaming Deck's cartridges, the diagnostic programs and the authored <c>*.hgd.puck</c>
    /// cartridges, and writes one <c>.nes</c> image each.</summary>
    /// <param name="output">The directory that receives the images.</param>
    /// <param name="source">The directory of authored cartridges, or <see langword="null"/> for the checkout's own.</param>
    /// <returns>0 written; 2 a cartridge did not compile or an image could not be written.</returns>
    public static int RunDeck(string output, string? source) {
        const string Verb = "export deck";

        try {
            var directory = Path.GetFullPath(path: output);
            var provider = new DeckContentProvider();
            var images = DeckTestCartridges.All.Select(selector: cartridge => (cartridge.FileName, Bytes: provider.Prepare(
                content: System.Text.Encoding.UTF8.GetBytes(s: Path.GetFileNameWithoutExtension(path: cartridge.FileName)), contentPath: Path.ChangeExtension(path: cartridge.FileName, extension: ".deck")).Image)).ToList();
            // The authored hgd cartridges compile through the same provider a Deck machine binds them with.
            var folder = (source ?? (CliPaths.TryGetRepositoryRoot(repositoryRoot: out var root) ? Path.Combine(path1: root, path2: DeckSource) : null));

            if ((folder is not null) && Directory.Exists(path: folder)) {
                foreach (var path in Directory.EnumerateFiles(path: folder, searchPattern: "*.hgd.puck").Order(comparer: StringComparer.Ordinal)) {
                    images.Add(item: ($"{Path.GetFileName(path: path)[..^".hgd.puck".Length]}.nes", provider.Prepare(content: File.ReadAllBytes(path: path), contentPath: path).Image));
                }
            }
            foreach (var (fileName, bytes) in images) {
                GeneratedArtifact.Write(bytes: bytes, path: Path.Combine(path1: directory, path2: fileName), verb: Verb);
            }
            return CliExit.Success;
        } catch (Exception exception) when (IsReported(exception: exception)) {
            return CliExit.Refuse(verb: Verb, what: "the cartridges", why: exception.Message);
        }
    }
    /// <summary>Writes every Rust guest variant <c>wasm/builds.json</c> declares, from its counted cache, to each of its
    /// output paths under the checkout.</summary>
    /// <returns>0 written; 2 outside a checkout, or a variant did not build or could not be written.</returns>
    public static int RunWasm() {
        const string Verb = "export wasm";

        if (!CliPaths.TryGetRepositoryRoot(repositoryRoot: out var root)) {
            return CliExit.Refused;
        }
        try {
            var workspace = Path.Combine(path1: root, path2: "wasm");
            var builds = WasmGuestBuild.ReadBuilds(workspace);

            foreach (var build in builds) {
                var bytes = build.GetImage(workspace);

                foreach (var output in build.Outputs) {
                    GeneratedArtifact.Write(bytes: bytes, path: Path.Combine(path1: root, path2: output), verb: Verb);
                }
            }
            Console.WriteLine(value: $"{Verb}: exported {builds.Count} source-backed variant(s); the outputs are ignored caches.");
            return CliExit.Success;
        } catch (Exception exception) when (IsReported(exception: exception)) {
            return CliExit.Refuse(verb: Verb, what: "the guests", why: exception.Message);
        }
    }

    private static Command HgbBoot() {
        var output = CliOptions.Output(description: "Directory receiving one lowercase model-name .bin image per hardware revision.", required: true);
        var command = new Command(description: "Write the Puck-compatible HGB boot ROM of every ConsoleModel.", name: "hgb-boot") { output };

        command.Detail(detail: "Exit codes: 0 every image written; 2 a revision did not build or an image could not be written.");
        command.SetAction(action: result => RunHgbBoot(output: result.GetRequiredValue(option: output)));
        return command;
    }
    private static Command AgbBios() {
        var source = new Option<string?>(name: "--source") { Description = "Directory containing the maintained C/ARM sources, puck.h, and firmware.ld; the sources embedded in this build when omitted." };
        var output = CliOptions.Output(description: "Destination 16 KiB BIOS image.", required: true);
        var clang = new Option<string>(name: "--clang") { DefaultValueFactory = static _ => "clang", Description = "The native Clang executable with the ARM target, on PATH or an explicit path (default clang)." };
        var linker = new Option<string>(name: "--linker") { DefaultValueFactory = static _ => "ld.lld", Description = "The native ld.lld ELF linker executable, on PATH or an explicit path (default ld.lld)." };
        var command = new Command(description: "Build the Puck AGB BIOS from its freestanding C and ARM sources and write it.", name: "agb-bios") { source, output, clang, linker };

        command.Detail(detail: "Exit codes: 0 written; 2 the sources, the toolchain or the output were refused, and nothing was written.");
        command.SetAction(action: result => RunAgbBios(
            clang: result.GetRequiredValue(option: clang),
            linker: result.GetRequiredValue(option: linker),
            output: result.GetRequiredValue(option: output),
            source: result.GetValue(option: source)
        ));
        return command;
    }
    private static Command Deck() {
        var output = CliOptions.Output(description: "Directory receiving one .nes image per Humble Gaming Deck cartridge.", required: true);
        var source = new Option<string?>(name: "--source") { Description = $"Directory of authored *.hgd.puck cartridges to compile; the checkout's {DeckSource} when omitted." };
        var command = new Command(description: "Build the Humble Gaming Deck cartridges, the diagnostic programs DeckProgram assembles and the authored hgd cartridges the Deck compiler builds, as .nes images.", name: "deck") { output, source };

        command.Detail(detail: "Exit codes: 0 every image written; 2 a cartridge did not compile or an image could not be written.");
        command.SetAction(action: result => RunDeck(output: result.GetRequiredValue(option: output), source: result.GetValue(option: source)));
        return command;
    }
    private static Command Wasm() {
        var command = new Command(description: "Write the Rust addon guest variants wasm/builds.json declares from their counted cache to their output paths.", name: "wasm");

        command.Detail(detail: "Needs Rust with the wasm32-unknown-unknown target when a variant's cache misses. Exit codes: 0 every variant written; 2 outside a checkout, or a variant did not build or could not be written.");
        command.SetAction(action: _ => RunWasm());
        return command;
    }
}
