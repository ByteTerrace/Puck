using System.Text;
using Puck.World;
using Puck.World.Transpiler;

namespace Puck.Testing;

/// <summary>A world document's carrying file read as the game reads it: a <c>.puck</c> source is compiled, and a
/// <c>.world.json</c> document is read as written. Linking this file also installs the composer as the test host's
/// local document source, as the game's host installs it.</summary>
internal static class ShippedWorldDocuments {
    // A test host resolves local documents as the game does: a document with a .puck source is that source.
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void InstallDocumentSource() => WorldDefinitionFileSource.UseLocalDocuments(source: WorldCompileSession.Shared);

    /// <summary>Returns the document a carrying file holds, compiling a <c>.puck</c> source.</summary>
    /// <param name="path">The full path of the carrying file.</param>
    /// <returns>The document's UTF-8 JSON.</returns>
    public static byte[] Read(string path) => (WorldDocumentName.IsSourceFile(path: path)
        ? Encoding.UTF8.GetBytes(s: WorldCompileSession.Shared.CompileFile(path: path).RequireJson().ToJsonString())
        : File.ReadAllBytes(path: path)
    );
}
