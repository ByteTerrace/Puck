using System.CommandLine;
using System.Globalization;
using System.Text;

using Puck.Assets;
using Puck.SdfVm;

namespace Puck.Cli.Mesh;

/// <summary>
/// <c>puck mesh identity</c>: prints the bake identity a build keys its stored meshes by (<see cref="SdfMeshBakeIdentity"/>)
/// with its parts: the code the bake runs (<see cref="SdfMeshBakeClosure"/>), counted by assembly, and the hashes of its
/// bake kernels' bytecode. With <c>--against</c> it names what differs from another build's identity, member by member, so
/// an edit can be checked to keep or move the stored meshes before any World boots; the value is also the key a cache of
/// the store is restored and saved under. Uses each target build's own identity code in an isolated, collectible
/// context and copies its results before unloading. With <c>--strict</c>, unlisted hidden members fail the check.
/// </summary>
public static class MeshIdentityCommand {
    private const string Verb = "mesh identity";

    /// <summary>Creates the <c>identity</c> subverb.</summary>
    /// <returns>The subverb.</returns>
    public static Command Create() {
        var buildOption = new Option<string?>(name: "--build") { Description = "The directory of the World build to read (its Puck.World.dll's directory); absent reads this tool's own build." };
        var againstOption = new Option<string?>(name: "--against") { Description = "Another build's directory: name each part and code member whose hash differs between the two." };
        var backendOption = new Option<string>(name: "--backend") { DefaultValueFactory = static _ => "auto", Description = "The backend whose bake kernels key the meshes: auto (the one this machine runs, Direct3D 12 on Windows and Vulkan elsewhere), directx or vulkan." };
        var membersOption = new Option<bool>(name: "--members") { Description = "Also print every code member the bake runs with its hash." };
        var strictOption = new Option<bool>(name: "--strict") { Description = "Fail if a build has hidden members without a neutrality reason." };
        var whyOption = new Option<string?>(name: "--why") { Description = "Print, for each code member whose name holds this text, the chain of members that reached it from a root of the bake." };
        var command = new Command(
            description: "Prints the bake identity a build keys its stored meshes by: its value, the code the bake runs counted by assembly, and its bake kernels' hashes; with --against, what differs from another build's; with --why, how the walk reached a member.",
            name: "identity"
        ) { buildOption, againstOption, backendOption, membersOption, strictOption, whyOption };

        command.SetAction(action: parseResult => Run(
            against: parseResult.GetValue(option: againstOption),
            backend: parseResult.GetValue(option: backendOption)!,
            build: parseResult.GetValue(option: buildOption),
            members: parseResult.GetValue(option: membersOption),
            strict: parseResult.GetValue(option: strictOption),
            why: parseResult.GetValue(option: whyOption)
        ));

        return command;
    }

    private static int Run(string? build, string? against, string backend, bool members, bool strict, string? why) {
        if (!CliWorldDocuments.TryExtension(backend: backend, extension: out var extension, verb: Verb)) {
            return 2;
        }

        var buildDirectory = Path.GetFullPath(path: (build ?? AppContext.BaseDirectory));

        if (!TryRead(directory: buildDirectory, extension: extension, identity: out var identity)) { return CliExit.Refused; }

        var output = new StringBuilder();
        var assemblies = identity.Members.Keys
            .GroupBy(keySelector: static member => member[..member.IndexOf(comparisonType: StringComparison.Ordinal, value: '!')], comparer: StringComparer.Ordinal)
            .Select(selector: static group => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{group.Key} {group.Count()}"));

        output.Append(provider: CultureInfo.InvariantCulture, handler: $"mesh identity {identity.Value:x32} ({backend}, build {buildDirectory}, entry version {identity.EntryVersion})\n");
        output.Append(provider: CultureInfo.InvariantCulture, handler: $"  code {identity.Code:x32}: {identity.Members.Count} members ({string.Join(separator: ", ", values: assemblies)})\n");
        output.Append(provider: CultureInfo.InvariantCulture, handler: $"  mask kernel {identity.MaskKernel:x32}, bake kernel {identity.BakeKernel:x32}\n");
        foreach (var (stage, hash) in identity.Stages) {
            output.Append(provider: CultureInfo.InvariantCulture, handler: $"  {stage} {hash:x32}\n");
        }
        var unlisted = AppendHidden(output, identity);

        if (members) {
            foreach (var (member, hash) in identity.Members) {
                output.Append(provider: CultureInfo.InvariantCulture, handler: $"    {hash:x32} {member}\n");
            }
        }
        if (why is not null) {
            var reasons = identity.Reasons;

            foreach (var member in reasons.Keys.Where(predicate: member => member.Contains(comparisonType: StringComparison.Ordinal, value: why))) {
                output.Append(value: "  why ").Append(value: member).Append(value: '\n');
                for (var step = reasons[member]; ((step != "root") && reasons.TryGetValue(key: step, value: out var next)); step = next) {
                    output.Append(value: "    from ").Append(value: step).Append(value: '\n');
                }
            }
        }
        if (against is not null) {
            var againstDirectory = Path.GetFullPath(path: against);

            if (!TryRead(directory: againstDirectory, extension: extension, identity: out var other)) { return CliExit.Refused; }

            var changed = SdfMeshBakeClosure.Changed(earlier: other.Members, members: identity.Members);

            output.Append(provider: CultureInfo.InvariantCulture, handler: $"  against {other.Value:x32} (build {againstDirectory}): {((other.Value == identity.Value) ? "the same identity" : "another identity")}\n");
            output.Append(provider: CultureInfo.InvariantCulture, handler: $"    entry version {((other.EntryVersion == identity.EntryVersion) ? "same" : $"{other.EntryVersion} -> {identity.EntryVersion}")}, mask kernel {((other.MaskKernel == identity.MaskKernel) ? "same" : "differs")}, bake kernel {((other.BakeKernel == identity.BakeKernel) ? "same" : "differs")}, code {changed.Count} member(s) differ\n");
            foreach (var (stage, hash) in identity.Stages) {
                output.Append(provider: CultureInfo.InvariantCulture, handler: $"    {stage} {((other.Stages[stage] == hash) ? "reusable" : "invalidated")}\n");
            }
            foreach (var member in changed) {
                output.Append(provider: CultureInfo.InvariantCulture, handler: $"      {(identity.Members.ContainsKey(key: member) ? (other.Members.ContainsKey(key: member) ? "changed" : "added") : "removed")} {member}\n");
            }
            unlisted += AppendHidden(alreadyPrinted: identity, identity: other, output: output);
        }

        if (unlisted > 0) { output.Append(value: "  ").AppendLine(value: CodeClosure.UnlistedGuidance); }
        Console.Out.Write(value: output.ToString());

        return ((strict && (unlisted > 0)) ? CliExit.Failed : 0);
    }
    private static int AppendHidden(StringBuilder output, MeshBuildIdentity identity, MeshBuildIdentity? alreadyPrinted = null) {
        var unlisted = identity.Hidden.Count(predicate: static entry => (entry.Value.Reason is null));

        output.Append(provider: CultureInfo.InvariantCulture, handler: $"  hidden members {identity.Hidden.Count} ({unlisted} unlisted)\n");
        foreach (var (member, finding) in identity.Hidden) {
            if ((alreadyPrinted is not null) && alreadyPrinted.Hidden.TryGetValue(key: member, value: out var prior) && (prior == finding)) { continue; }
            var explanation = (finding.Reason ?? "Unlisted. Folded into the identity.");

            output.Append(provider: CultureInfo.InvariantCulture, handler: $"    {member}\n      {explanation}\n      from {finding.Chain}\n");
        }
        return unlisted;
    }
    private static bool TryRead(string directory, string extension, out MeshBuildIdentity identity) {
        try {
            identity = MeshBuildIdentity.Read(buildDirectory: directory, extension: extension);
            return true;
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException)) {
            Console.Error.WriteLine(value: $"{Verb}: cannot read the bake identity of the build in '{directory}' — {exception.Message}");
            identity = null!;
            return false;
        }
    }
}
