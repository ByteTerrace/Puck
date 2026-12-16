using System.CommandLine;
using System.Net;
using System.Text.Json;

using Puck.Assets.Documents;
using Puck.Launcher.Release;

namespace Puck.Cli.Channel;

// The `puck channel serve` verb: a minimal static HTTP server over a channel tree (the release channels `channel publish`
// and `channel push --to` write, cache sets, the official tree `official build` writes), using System.Net.HttpListener
// (already in the BCL — no new package) rather than a hosting framework, since this is a local dev loop, not a production
// endpoint. Each request is answered on the thread pool, so a browser loading the engine's many files is not served one at
// a time. Content-Type comes from an official manifest's own per-object contentType where one names the object (an object
// under objects/sha256/... carries no extension of its own to sniff), and is application/octet-stream otherwise;
// Cache-Control is immutable for an object, max-age=60 for a manifest.json. CORS is permissive
// (Access-Control-Allow-Origin: *) so the portal's Vite dev server (http://localhost:61101) can fetch across origins.
internal static class ChannelServeCommand {
    private const string Verb = "channel serve";
    private const int DefaultPort = 61102;

    private static void HandleRequest(HttpListenerContext context, IReadOnlyDictionary<string, string> contentTypesByPath, string root) {
        var response = context.Response;

        response.AddHeader(
            name: "Access-Control-Allow-Origin",
            value: "*"
        );
        response.AddHeader(
            name: "Access-Control-Allow-Methods",
            value: "GET, HEAD, OPTIONS"
        );

        try {
            if (string.Equals(
                a: context.Request.HttpMethod,
                b: "OPTIONS",
                comparisonType: StringComparison.OrdinalIgnoreCase
            )) {
                response.StatusCode = ((int)HttpStatusCode.NoContent);

                return;
            }

            var relative = Uri.UnescapeDataString(stringToUnescape: context.Request.Url!.AbsolutePath.TrimStart(trimChar: '/'));

            if (
                (relative.Length == 0) ||
                relative.Contains(
                comparisonType: StringComparison.Ordinal,
                value: ".."
            )
            ) {
                response.StatusCode = ((int)HttpStatusCode.BadRequest);

                return;
            }

            var fullPath = Path.GetFullPath(path: Path.Combine(
                path1: root,
                path2: relative
            ));

            if (!Puck.Abstractions.PuckPaths.IsWithin(path: fullPath, root: root) || !File.Exists(path: fullPath)) {
                response.StatusCode = ((int)HttpStatusCode.NotFound);

                return;
            }

            var bytes = File.ReadAllBytes(path: fullPath);
            var isManifest = string.Equals(
                a: Path.GetFileName(path: fullPath),
                b: "manifest.json",
                comparisonType: StringComparison.Ordinal
            );

            response.ContentType = (contentTypesByPath.TryGetValue(
                key: Puck.Abstractions.PuckPaths.Slashed(path: relative),
                value: out var contentType
            )
                ? contentType
                : (isManifest
                    ? "application/json"
                    : "application/octet-stream"
            ));
            response.AddHeader(
                name: "Cache-Control",
                value: (isManifest
                ? "max-age=60"
                : "public, max-age=31536000, immutable")
            );
            response.ContentLength64 = bytes.LongLength;

            if (!string.Equals(
                a: context.Request.HttpMethod,
                b: "HEAD",
                comparisonType: StringComparison.OrdinalIgnoreCase
            )) {
                response.OutputStream.Write(
                    buffer: bytes,
                    offset: 0,
                    count: bytes.Length
                );
            }
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            response.StatusCode = ((int)HttpStatusCode.InternalServerError);
        } finally {
            response.OutputStream.Close();
        }
    }
    // Every object's Content-Type is decided by the manifest that names it, never sniffed from its extensionless
    // objects/sha256/... path — collected once at startup from every channel manifest and every builds/*/manifest
    // present under the tree.
    private static Dictionary<string, string> LoadContentTypes(string root) {
        var map = new Dictionary<string, string>(comparer: StringComparer.Ordinal);

        foreach (var manifestPath in Directory.EnumerateFiles(
            path: root,
            searchOption: SearchOption.AllDirectories,
            searchPattern: "manifest.json"
        )) {
            OfficialManifest? manifest;

            try {
                manifest = JsonSerializer.Deserialize<OfficialManifest>(
                    utf8Json: File.ReadAllBytes(path: manifestPath),
                    options: DocumentJsonOptions.Shared
                );
            } catch (JsonException) {
                continue;
            }

            // A tree can also hold release channels (puck channel push --to): their manifest.json is another document,
            // whose objects are served as octet streams.
            if ((manifest is null) || !string.Equals(a: manifest.Schema, b: OfficialManifest.CurrentSchema, comparisonType: StringComparison.Ordinal)) {
                continue;
            }

            map[Puck.Abstractions.PuckPaths.Slashed(path: manifest.WorldSchemaBundle.Path)] = manifest.WorldSchemaBundle.ContentType;

            foreach (var file in manifest.Engine.Files) {
                map[Puck.Abstractions.PuckPaths.Slashed(path: file.Path)] = file.ContentType;
            }

            foreach (var entry in manifest.Sources) {
                map[Puck.Abstractions.PuckPaths.Slashed(path: entry.Path)] = entry.ContentType;
            }

            foreach (var entry in manifest.Documents) {
                map[Puck.Abstractions.PuckPaths.Slashed(path: entry.Path)] = entry.ContentType;
            }

            foreach (var entry in manifest.Composed) {
                map[Puck.Abstractions.PuckPaths.Slashed(path: entry.Path)] = entry.ContentType;
            }

            foreach (var entry in manifest.Assets) {
                map[Puck.Abstractions.PuckPaths.Slashed(path: entry.Path)] = entry.ContentType;
            }
        }

        return map;
    }
    private static async Task<int> RunAsync(int port, string tree, CancellationToken cancellationToken) {
        var root = Path.GetFullPath(path: tree);

        if (!Directory.Exists(path: root)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: root), why: "the tree directory does not exist.");
        }

        var contentTypesByPath = LoadContentTypes(root: root);
        var prefix = $"http://localhost:{port}/";

        using var listener = new HttpListener();

        listener.Prefixes.Add(uriPrefix: prefix);

        try {
            listener.Start();
        } catch (HttpListenerException exception) {
            return CliExit.Refuse(verb: Verb, what: prefix, why: $"cannot listen: {exception.Message}");
        }

        Console.Out.WriteLine(value: $"{Verb}: serving {CliPaths.ToDisplay(fullPath: root)} at {prefix} (Ctrl+C to stop).");

        // Ctrl+C stops the listener, which ends the wait for the next request.
        using var stop = cancellationToken.Register(callback: listener.Stop);
        var inFlight = new List<Task>();

        while (listener.IsListening) {
            HttpListenerContext context;

            try {
                context = await listener.GetContextAsync().ConfigureAwait(continueOnCapturedContext: false);
            } catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException) {
                break;
            }

            _ = inFlight.RemoveAll(match: static request => request.IsCompleted);
            inFlight.Add(item: Task.Run(action: () => HandleRequest(contentTypesByPath: contentTypesByPath, context: context, root: root), cancellationToken: CancellationToken.None));
        }

        await Task.WhenAll(tasks: inFlight).ConfigureAwait(continueOnCapturedContext: false);
        return CliExit.Success;
    }

    public static Command Create() {
        var portOption = CliOptions.Count(defaultValue: DefaultPort, description: "The port to listen on, 1 to 65535.", maximum: 65535, minimum: 1, name: "--port");
        var treeOption = new Option<string>(name: "--tree") { Description = "The channel tree's root.", Required = true };
        var command = new Command(
            description: "Serve a channel tree (release channels, cache sets, an official tree) over local HTTP until Ctrl+C.",
            name: "serve"
        ) { portOption, treeOption };

        command.Detail(detail: """
            Serves every file under <tree> by its path (a channel or builds manifest.json, and every object under
            objects/sha256/...), answering requests concurrently. Content-Type comes from an enclosing official manifest's
            own per-object contentType when one names the object, application/octet-stream otherwise; Cache-Control is
            immutable for an object, max-age=60 for a manifest.json. CORS is permissive (Access-Control-Allow-Origin: *).
            Prints the base URL and blocks until Ctrl+C.

            Exit codes: 0 stopped; 2 the tree does not exist or the port cannot be listened on.
            """);

        command.SetAction(action: (parseResult, cancellationToken) => RunAsync(
            cancellationToken: cancellationToken,
            port: parseResult.GetRequiredValue(option: portOption),
            tree: parseResult.GetRequiredValue(option: treeOption)
        ));

        return command;
    }
}
