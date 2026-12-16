using System.Text.Json.Nodes;

using Puck.Cli.Schema;
using Puck.World;

namespace Puck.Cli.Official;

// Builds the worldSchemaBundle from the model in-process (WorldSchema.Export then WorldSchema.Bundle, the single-file
// schema `puck generate schema` writes its TypeScript from), and reads the same x-puck identity block that call stamps into it
// back out — so official build's build.generator/build.worldSchema agree with what `puck generate schema` itself reports, with
// no second resolution path to drift from it. The bundle's x-puck.identity is the schema's content identity, which the
// engine the tree ships must report (OfficialEngineScanner.TryReadSchemaIdentity); its x-puck.commit names the build of
// the generator as provenance, and build.commit names the worlds tree instead (OfficialBuildCommand.TryReadTree).
internal static class OfficialSchemaBundle {
    public static (JsonObject Bundle, string Generator, string WorldSchemaId, string Identity) Build(string repositoryRoot) {
        var split = WorldSchema.Export(postProcessPackages: SchemaCommand.PostProcessPackages());
        var bundle = WorldSchema.Bundle(split: split);
        var identity = (bundle["x-puck"] as JsonObject)!;
        var generator = (identity["generator"]?.GetValue<string>() ?? WorldSchema.SchemaId);
        var worldSchemaId = (identity["schemaVersion"]?.GetValue<string>() ?? WorldSchema.SchemaId);

        return (bundle, generator, worldSchemaId, identity["identity"]!.GetValue<string>());
    }
}
