#!/usr/bin/env dotnet
#:sdk Microsoft.NET.Sdk
#:property PublishAot=false
/*
    Builds the Puck website from the newest commit of its branch and hosts it at its own host names (puckSite.bicep).

        dotnet run --file puckSite.cs -- build     Builds the site and stages it. Writes only under artifacts/puck-site.
        dotnet run --file puckSite.cs -- plan      Reads Azure and says what the next two would change.
        dotnet run --file puckSite.cs -- upload    Makes the container and the rule set, and uploads. Visitors see nothing of it.
        dotnet run --file puckSite.cs -- route     Shows the site at its host names.
        dotnet run --file puckSite.cs -- check     Asks the public address for every file and for what has to be missing.
        dotnet run --file puckSite.cs -- undo      Shows the old website there again.

    `upload`, `route` and `undo` only say what they would do until `--apply` is given.

        --commit <commit>      build: this commit of the branch and not its newest. Uploading an older build takes a release back.
        --site <folder>        build: stage this finished build and make none.
        --before-route         check: the uploaded files, at the address that they have before `route`.
        --address <address>    check: this address and not the public one.

    It needs git and the Azure CLI, signed in to the deployment's subscription, and no package. It is no verb of `puck`,
    whose build needs the whole engine and its shader compiler.
*/

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

const string Branch = "vnext-0.0.1";
const string ResourceGroup = "byteterrace";
const string RuleSetName = "puckSite";

// A file without an ending is data, and one with an ending that is not here stops the build: a browser refuses a script
// or a module of the wrong type, so a guess would only show in the browser.
var types = new Dictionary<string, string>(comparer: StringComparer.Ordinal) {
    [""] = "application/octet-stream",
    [".bin"] = "application/octet-stream",
    [".css"] = "text/css; charset=utf-8",
    [".gif"] = "image/gif",
    [".html"] = "text/html; charset=utf-8",
    [".ico"] = "image/x-icon",
    [".jpg"] = "image/jpeg",
    [".js"] = "text/javascript; charset=utf-8",
    [".json"] = "application/json",
    [".map"] = "application/json",
    [".mjs"] = "text/javascript; charset=utf-8",
    [".mp3"] = "audio/mpeg",
    [".mp4"] = "video/mp4",
    [".ogg"] = "audio/ogg",
    [".png"] = "image/png",
    [".puck"] = "text/plain; charset=utf-8",
    [".svg"] = "image/svg+xml",
    [".txt"] = "text/plain; charset=utf-8",
    [".wasm"] = "application/wasm",
    [".wav"] = "audio/wav",
    [".webmanifest"] = "application/manifest+json",
    [".webp"] = "image/webp",
    [".woff2"] = "font/woff2",
    [".xml"] = "application/xml",
    // The page unpacks these itself, so they are data and no encoding.
    [".zlib"] = "application/octet-stream",
};
using var http = new HttpClient(handler: new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None }) { Timeout = TimeSpan.FromMinutes(minutes: 5) };
var options = new Dictionary<string, string>(comparer: StringComparer.Ordinal);
var verb = ((0 < args.Length) ? args[0] : "");
var allowed = (verb switch {
    "build" => new[] { "--commit", "--site" },
    "check" => ["--address", "--before-route"],
    "plan" => [],
    "route" or "undo" or "upload" => ["--apply"],
    _ => null,
});

if (allowed is null) {
    Console.Error.WriteLine(value: "Name one of build, plan, upload, route, check, undo. The head of puckSite.cs says what each does.");
    return 2;
}
for (var index = 1; (index < args.Length); index++) {
    var name = args[index];

    if (!allowed.Contains(value: name)) {
        Console.Error.WriteLine(value: $"`{verb}` does not take `{name}`.");
        return 2;
    }
    if (name is "--apply" or "--before-route") {
        options[name] = "";
    } else if (++index < args.Length) {
        options[name] = args[index];
    } else {
        Console.Error.WriteLine(value: $"`{name}` needs a value.");
        return 2;
    }
}

var apply = options.ContainsKey(key: "--apply");
var root = Run(arguments: ["rev-parse", "--show-toplevel"], directory: Directory.GetCurrentDirectory(), program: "git").Trim();
var resources = Path.Combine(path1: root, path2: "src", path3: "Puck.Azure.Resources");
var home = Path.Combine(path1: root, path2: "artifacts", path3: "puck-site");
var staged = Path.Combine(path1: home, path2: "files");
var manifest = Path.Combine(path1: home, path2: "site.json");
var before = Path.Combine(path1: home, path2: "before-route.json");

try {
    switch (verb) {
        case "build": await BuildAsync(); break;
        case "plan": await PlanAsync(); break;
        case "upload": await UploadAsync(); break;
        case "route": await RouteAsync(shows: true); break;
        case "undo": await RouteAsync(shows: false); break;
        default: await CheckAsync(); break;
    }
} catch (Exception error) when (error is Win32Exception or HttpRequestException or InvalidDataException or InvalidOperationException or IOException or JsonException) {
    Console.Error.WriteLine(value: $"puckSite: {error.Message}");
    return 1;
}
if (!apply && (verb is "route" or "undo" or "upload")) { Console.WriteLine(value: $"Nothing was changed. `{verb} --apply` does it."); }
return 0;

// ---- Building

async Task BuildAsync() {
    var source = Path.Combine(path1: home, path2: "source");
    string commit;
    string site;

    if (options.TryGetValue(key: "--site", value: out var given)) {
        site = Path.GetFullPath(path: given);
        commit = Run(arguments: ["rev-parse", "HEAD"], directory: site, program: "git").Trim();
    } else {
        Run(arguments: ["fetch", "origin", Branch], directory: root, program: "git");
        commit = Run(arguments: ["rev-parse", "--verify", (options.GetValueOrDefault(key: "--commit", defaultValue: "FETCH_HEAD") + "^{commit}")], directory: root, program: "git").Trim();
        Run(arguments: ["merge-base", "--is-ancestor", commit, "FETCH_HEAD"], directory: root, program: "git");
        // A build that stopped leaves its checkout, which holds nothing but that build.
        if (Directory.Exists(path: source)) { Run(arguments: ["worktree", "remove", "--force", source], directory: root, program: "git"); }
        Run(arguments: ["worktree", "add", "--detach", source, commit], directory: root, program: "git");
        Console.WriteLine(value: $"Building {commit[..9]} of {Branch}.");

        // The three commands of src/site/README.md there, without its server.
        var windows = OperatingSystem.IsWindows();
        var maker = Path.Combine(path1: source, path2: "out", path3: (windows ? "sitemaker.exe" : "sitemaker"));

        Run(
            arguments: ["link", "tools/site", "src/site/site_home.puck", "src/site/site_looks.puck", "--platform", (windows ? "windows" : "linux"), "--out-file", maker],
            directory: source,
            program: Path.Combine(path1: source, path2: "bootstrap", path3: "seed", path4: (windows ? "puckc.exe" : "puckc"))
        );
        Run(arguments: ["--out", "out/site"], directory: source, program: maker);
        site = Path.Combine(path1: source, path2: "out", path3: "site");
    }
    if (Directory.Exists(path: staged)) { Directory.Delete(path: staged, recursive: true); }
    var files = new ConcurrentBag<SiteFile>();

    // `made` holds what the build needed on its way and no server gives out.
    await Parallel.ForEachAsync(
        body: (path, _) => {
            files.Add(item: Stage(path: path, site: site));
            return ValueTask.CompletedTask;
        },
        source: Directory.EnumerateFiles(path: site, searchOption: SearchOption.AllDirectories, searchPattern: "*")
            .Where(predicate: path => !Relative(path: path, site: site).StartsWith(comparisonType: StringComparison.Ordinal, value: "made/"))
    );
    if (!files.Any(predicate: file => (file.Path == "index.html"))) { throw new InvalidDataException(message: $"{site} has no index.html."); }
    WriteJson(path: manifest, value: new Site(Commit: commit, Files: [.. files.OrderBy(comparer: StringComparer.Ordinal, keySelector: file => file.Path)]));
    if (!options.ContainsKey(key: "--site")) { Run(arguments: ["worktree", "remove", "--force", source], directory: root, program: "git"); }
    Console.WriteLine(value: $"Staged {files.Count} files of {commit[..9]}: {Megabytes(bytes: files.Sum(selector: file => file.Length))}, and {Megabytes(bytes: files.Sum(selector: file => file.Stored))} as a browser gets them.");
}
SiteFile Stage(string path, string site) {
    var name = Relative(path: path, site: site);
    var bytes = File.ReadAllBytes(path: path);

    if (!types.TryGetValue(key: Path.GetExtension(path: name), value: out var type)) { throw new InvalidDataException(message: $"{name} has an ending without a type here. Add it to `types` in puckSite.cs."); }
    // A path of this machine in a file that everybody gets would name whoever built it. A home folder right under the
    // root, as `/root`, names nobody.
    foreach (var place in new[] { root, Environment.GetFolderPath(folder: Environment.SpecialFolder.UserProfile) }.Where(predicate: place => (Path.GetDirectoryName(path: place) is { } above && (above != Path.GetPathRoot(path: place))))) {
        foreach (var form in new[] { place, place.Replace(newChar: '/', oldChar: '\\') }) {
            if ((0 <= bytes.AsSpan().IndexOf(value: Encoding.UTF8.GetBytes(s: form)))) { throw new InvalidDataException(message: $"{name} holds the path {form} of this machine."); }
        }
    }
    using var output = new MemoryStream();

    // Front Door compresses nothing of 8 MB or more and nothing that it does not keep, so the files are stored compressed.
    using (var brotli = new BrotliStream(compressionLevel: CompressionLevel.SmallestSize, leaveOpen: true, stream: output)) { brotli.Write(buffer: bytes); }
    var smaller = ((output.Length * 10) <= (bytes.LongLength * 9));
    var stored = (smaller ? output.ToArray() : bytes);
    var target = Path.Combine(path1: staged, path2: name);

    Directory.CreateDirectory(path: Path.GetDirectoryName(path: target)!);
    File.WriteAllBytes(bytes: stored, path: target);
    return new SiteFile(
        Encoding: (smaller ? "br" : ""),
        Length: bytes.LongLength,
        Md5: Convert.ToBase64String(inArray: MD5.HashData(source: stored)),
        Path: name,
        Sha256: Convert.ToHexStringLower(inArray: SHA256.HashData(source: bytes)),
        Stored: stored.LongLength,
        Type: type
    );
}

// ---- Azure

async Task PlanAsync() {
    await PlanTemplateAsync();
    await SyncAsync(applies: false, container: $"https://{Parameter(name: "storageAccountName")}.blob.core.windows.net/{Parameter(name: "containerName")}");
    await RouteAsync(shows: true);
}
async Task UploadAsync() {
    await PlanTemplateAsync();
    if (!apply) {
        await SyncAsync(applies: false, container: $"https://{Parameter(name: "storageAccountName")}.blob.core.windows.net/{Parameter(name: "containerName")}");
        return;
    }
    var outputs = Json(text: Az("deployment", "group", "create", "-g", ResourceGroup, "-n", "puck-site", "--parameters", Path.Combine(path1: resources, path2: "puckSite.bicepparam"), "--query", "properties.outputs", "-o", "json"));

    Console.WriteLine(value: "The container and the rule set are there.");
    await SyncAsync(applies: true, container: Text(node: outputs["containerUrl"]?["value"]));
}
// Refuses a plan that touches anything but what puckSite.bicep declares.
Task PlanTemplateAsync() {
    var account = Json(text: Az("account", "show", "-o", "json"));
    var container = Regex.Escape(str: Parameter(name: "containerName"));
    var plan = Json(text: Az("deployment", "group", "what-if", "-g", ResourceGroup, "--parameters", Path.Combine(path1: resources, path2: "puckSite.bicepparam"), "--no-pretty-print"));

    Console.WriteLine(value: $"Azure: {Text(node: account["user"]?["name"])} in {Text(node: account["name"])}, resource group {ResourceGroup}.");
    if (((string?)plan["status"]) != "Succeeded") { throw new InvalidOperationException(message: "Azure could not plan puckSite.bicep."); }
    foreach (var change in (plan["changes"]?.AsArray() ?? [])) {
        var kind = Text(node: change!["changeType"]);
        var id = Text(node: change["resourceId"]);

        if (kind is "Ignore" or "NoChange") { continue; }
        if ((kind == "Delete") || !Regex.IsMatch(
            input: id,
            options: RegexOptions.IgnoreCase,
            pattern: $"/(ruleSets/{RuleSetName}(/rules/[^/]+)?|containers/{container}(/providers/Microsoft\\.Authorization/roleAssignments/.+)?)$"
        )) { throw new InvalidOperationException(message: $"The plan would {kind.ToLowerInvariant()} {id}, which is not the website's."); }
        Console.WriteLine(value: $"  {kind,-11} {id[(id.IndexOf(comparisonType: StringComparison.OrdinalIgnoreCase, value: "/providers/") + "/providers/".Length)..]}");
    }
    return Task.CompletedTask;
}
// Makes `public/` of the container hold the staged build and nothing else. Pages go up after what they load, and files
// that the build no longer has go last, since a missing `tree` has to be missing. The account keeps deleted and
// overwritten blobs for 13 days.
async Task SyncAsync(bool applies, string container) {
    var site = ReadSite();
    var token = Az("account", "get-access-token", "--resource", "https://storage.azure.com/", "--query", "accessToken", "-o", "tsv").Trim();
    var held = await HeldAsync(applies: applies, container: container, token: token);
    var changed = site.Files.Where(predicate: file => (!held.TryGetValue(key: file.Path, value: out var other) || (other != (file.Md5, file.Type, file.Encoding)))).ToArray();
    var retired = held.Keys.Except(second: site.Files.Select(selector: file => file.Path), comparer: StringComparer.Ordinal).Order(comparer: StringComparer.Ordinal).ToArray();

    Console.WriteLine(value: $"Build {site.Commit[..9]}: {changed.Length} of {site.Files.Count} files to upload ({Megabytes(bytes: changed.Sum(selector: file => file.Stored))}), {retired.Length} to remove{((retired.Length == 0) ? "" : (": " + string.Join(separator: ", ", values: retired)))}.");
    if (!applies) { return; }
    foreach (var wave in changed.GroupBy(keySelector: file => file.Path.EndsWith(comparisonType: StringComparison.Ordinal, value: ".html")).OrderBy(keySelector: wave => wave.Key)) {
        await Parallel.ForEachAsync(
            body: async (file, cancellation) => {
                var bytes = await File.ReadAllBytesAsync(cancellationToken: cancellation, path: Path.Combine(path1: staged, path2: file.Path));

                if (Convert.ToBase64String(inArray: MD5.HashData(source: bytes)) != file.Md5) { throw new InvalidDataException(message: $"The staged {file.Path} changed after the build."); }
                using var response = await StoreAsync(
                    address: BlobAddress(container: container, name: file.Path),
                    edit: request => {
                        request.Content = new ByteArrayContent(content: bytes);
                        request.Content.Headers.ContentMD5 = Convert.FromBase64String(s: file.Md5);
                        request.Headers.Add(name: "x-ms-blob-type", value: "BlockBlob");
                        request.Headers.Add(name: "x-ms-blob-cache-control", value: "no-cache");
                        request.Headers.Add(name: "x-ms-blob-content-type", value: file.Type);
                        request.Headers.Add(name: "x-ms-meta-commit", value: site.Commit);
                        if (file.Encoding != "") { request.Headers.Add(name: "x-ms-blob-content-encoding", value: file.Encoding); }
                    },
                    method: HttpMethod.Put,
                    token: token
                );

                Require(response: response, what: $"uploading {file.Path}");
            },
            parallelOptions: new ParallelOptions { MaxDegreeOfParallelism = 8 },
            source: wave
        );
    }
    foreach (var name in retired) {
        using var response = await StoreAsync(address: BlobAddress(container: container, name: name), method: HttpMethod.Delete, token: token);

        Require(response: response, what: $"removing {name}");
    }
    Console.WriteLine(value: "Uploaded.");
}
// The files that the container holds. A grant of a moment ago takes minutes to count, so an upload waits for it.
async Task<Dictionary<string, (string Md5, string Type, string Encoding)>> HeldAsync(bool applies, string container, string token) {
    var held = new Dictionary<string, (string Md5, string Type, string Encoding)>(comparer: StringComparer.Ordinal);
    var marker = "";
    var waited = Stopwatch.StartNew();

    do {
        using var response = await StoreAsync(address: $"{container}?restype=container&comp=list&prefix=public/&marker={Uri.EscapeDataString(stringToEscape: marker)}", method: HttpMethod.Get, token: token);

        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound) {
            if (!applies) {
                Console.WriteLine(value: "The container is not there yet, or you may not read it yet: every file counts as new.");
                return held;
            }
            if (waited.Elapsed < TimeSpan.FromMinutes(minutes: 10)) {
                Console.WriteLine(value: "Waiting for the grant on the container.");
                await Task.Delay(delay: TimeSpan.FromSeconds(seconds: 20));
                continue;
            }
        }
        Require(response: response, what: "listing the container");
        var list = XDocument.Parse(text: (await response.Content.ReadAsStringAsync()).TrimStart(trimChar: '\uFEFF')).Root!;

        foreach (var blob in list.Descendants(name: "Blob")) {
            var properties = blob.Element(name: "Properties")!;

            held[blob.Element(name: "Name")!.Value["public/".Length..]] = (
                (properties.Element(name: "Content-MD5")?.Value ?? ""),
                (properties.Element(name: "Content-Type")?.Value ?? ""),
                (properties.Element(name: "Content-Encoding")?.Value ?? "")
            );
        }
        marker = (list.Element(name: "NextMarker")?.Value ?? "");
        if (marker == "") { return held; }
    } while (true);
}
async Task<HttpResponseMessage> StoreAsync(string address, HttpMethod method, string token, Action<HttpRequestMessage>? edit = null) {
    using var request = new HttpRequestMessage(method: method, requestUri: address);

    request.Headers.Authorization = new AuthenticationHeaderValue(parameter: token, scheme: "Bearer");
    request.Headers.Add(name: "x-ms-version", value: "2023-11-03");
    edit?.Invoke(obj: request);
    return await http.SendAsync(request: request);
}

// ---- The route

// The route is the one thing that the old website and this one share, and its list of rule sets the one thing here that
// changes it. `az afd route update` reads the route, changes that list and writes the whole; what it wrote is compared
// with what was there.
async Task RouteAsync(bool shows) {
    var subscription = Text(node: Json(text: Az("account", "show", "-o", "json"))["id"]);
    var profile = $"/subscriptions/{subscription}/resourceGroups/{ResourceGroup}/providers/Microsoft.Cdn/profiles/{Parameter(name: "frontDoorName")}";
    var place = new[] { "-g", ResourceGroup, "--profile-name", Parameter(name: "frontDoorName"), "--endpoint-name", "default", "-n", "portal" };
    var hosts = HostNames();
    var shown = string.Join(separator: ", ", values: hosts);
    var route = Json(text: Az(["afd", "route", "show", .. place, "-o", "json"]));
    var old = RuleSets(route: route);
    var own = $"{profile}/ruleSets/{RuleSetName}";
    var others = old.Where(predicate: id => !id.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: $"/ruleSets/{RuleSetName}")).ToArray();
    var wanted = (shows ? others.Prepend(element: own) : others).ToArray();

    Console.WriteLine(value: $"Route `portal`, rule sets: {Names(ids: old)} -> {Names(ids: wanted)}.");
    if (old.SequenceEqual(comparer: StringComparer.OrdinalIgnoreCase, second: wanted)) {
        Console.WriteLine(value: $"It is so already: {shown} show the {(shows ? "new" : "old")} website.");
        return;
    }
    foreach (var host in hosts) { if (!route["customDomains"]!.AsArray().Any(predicate: domain => Text(node: domain!["id"]).EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: ("/" + host.Replace(newChar: '-', oldChar: '.'))))) { throw new InvalidOperationException(message: $"The route `portal` does not carry {host}."); } }
    if (others.Length == 0) { throw new InvalidOperationException(message: "The route `portal` has no rule set for the old website."); }
    if (!apply) { return; }
    if (shows) {
        // What every other address answers now, which `check` holds against what it answers then.
        var rules = Json(text: Az("afd", "rule", "list", "-g", ResourceGroup, "--profile-name", Parameter(name: "frontDoorName"), "--rule-set-name", RuleSetName, "-o", "json"));

        if (rules.AsArray().Count == 0) { throw new InvalidOperationException(message: "The rule set has no rules yet: run `upload --apply` first."); }
        WriteJson(path: before, value: await Task.WhenAll(tasks: OtherAddresses(hosts: hosts, route: route).Select(selector: AnswerAsync)));
    }
    Az(["afd", "route", "update", .. place, "--formatted-rule-sets", $"[{string.Join(separator: ",", values: wanted.Select(selector: id => $"{{id:{id}}}"))}]", "-o", "none"]);
    var now = Json(text: Az(["afd", "route", "show", .. place, "-o", "json"]));

    if (!RuleSets(route: now).SequenceEqual(comparer: StringComparer.OrdinalIgnoreCase, second: wanted)) { throw new InvalidOperationException(message: "The route did not take the rule sets."); }
    foreach (var side in new[] { route, now }) { foreach (var name in new[] { "deploymentStatus", "etag", "provisioningState", "ruleSets", "systemData" }) { side.AsObject().Remove(propertyName: name); } }
    if (!JsonNode.DeepEquals(node1: now, node2: route)) { throw new InvalidOperationException(message: $"The route changed in more than its rule sets. It was: {route.ToJsonString()}"); }
    Console.WriteLine(value: $"{shown} will show the {(shows ? "new" : "old")} website. Microsoft says that a change can take up to 15 minutes to reach every place.");
}
static IEnumerable<string> OtherAddresses(JsonNode route, string[] hosts) => route["customDomains"]!.AsArray()
    .Select(selector: domain => Text(node: domain!["id"]).Split(separator: '/')[^1])
    .Where(predicate: name => !hosts.Any(predicate: host => (name == host.Replace(newChar: '-', oldChar: '.'))))
    .Select(selector: name => $"https://{name.Replace(newChar: '.', oldChar: '-')}/")
    .Concat(second: hosts.Select(selector: host => $"https://{host}/official/stable/manifest.json"));
async Task<Answer> AnswerAsync(string address) {
    try {
        using var response = await http.GetAsync(requestUri: address);

        return new Answer(Address: address, Sha256: Convert.ToHexStringLower(inArray: SHA256.HashData(source: await response.Content.ReadAsByteArrayAsync())), Status: ((int)response.StatusCode));
    } catch (HttpRequestException error) {
        // An address that answers nobody, as one with an expired certificate, is none of this website's. It is said, and
        // held to stay as it is.
        Console.WriteLine(value: $"{address} does not answer: {error.HttpRequestError}.");
        return new Answer(Address: address, Sha256: error.HttpRequestError.ToString().PadRight(totalWidth: 8), Status: 0);
    }
}
static string[] RuleSets(JsonNode route) => [.. (route["ruleSets"]?.AsArray() ?? []).Select(selector: set => Text(node: set!["id"]))];
static string Names(IEnumerable<string> ids) => string.Join(separator: " + ", values: ids.Select(selector: id => id.Split(separator: '/')[^1]));

// ---- Checking

async Task CheckAsync() {
    foreach (var host in HostNames()) {
        await CheckHostAsync(host: host);
        if (options.ContainsKey(key: "--address")) { return; }
    }
}
async Task CheckHostAsync(string host) {
    var site = ReadSite();
    var early = options.ContainsKey(key: "--before-route");
    var address = options.GetValueOrDefault(
        defaultValue: (early ? $"https://{host}/public/{Parameter(name: "containerName")}" : $"https://{host}"),
        key: "--address"
    ).TrimEnd(trimChar: '/');
    var faults = new ConcurrentBag<string>();
    var asked = 0;

    await Parallel.ForEachAsync(
        body: async (file, _) => await ExpectAsync(file: file, path: file.Path),
        parallelOptions: new ParallelOptions { MaxDegreeOfParallelism = 8 },
        source: site.Files
    );
    var first = site.Files.Single(predicate: file => (file.Path == "index.html"));

    // Whatever the build has, a name of no file is missing, with an ending and without, and so is a file that it left out.
    foreach (var path in new[] { "no-such-file", "no-such-file.js", "play/no-such-world", "made/sitemaker", "tree" }) {
        if (site.Files.Any(predicate: file => (file.Path == path))) { continue; }
        using var response = await GetAsync(path: path);

        Expect(got: ((int)response.StatusCode).ToString(), name: "the status", path: path, wanted: "404");
    }
    if (!early) {
        await ExpectAsync(file: first, path: "");
        await ExpectAsync(file: first, path: "?code=x&state=y");
        foreach (var page in site.Files.Where(predicate: file => (file.Path is "play.html" or "workshop.html"))) { await ExpectAsync(file: page, path: $"{page.Path}?world=cells"); }
        // A browser keeps a file and asks whether it is still the same.
        using (var response = await GetAsync(path: first.Path)) {
            using var again = await GetAsync(path: first.Path, tag: response.Headers.ETag);

            Expect(got: ((int)again.StatusCode).ToString(), name: "the status of a file that the browser has", path: first.Path, wanted: "304");
        }
        if (File.Exists(path: before) && !options.ContainsKey(key: "--address")) {
            foreach (var was in JsonSerializer.Deserialize<Answer[]>(json: File.ReadAllText(path: before))!) {
                asked++;
                if (await AnswerAsync(address: was.Address) is var now && (now != was)) { faults.Add(item: $"{was.Address} answers {now.Status} with {now.Sha256[..8]}, and answered {was.Status} with {was.Sha256[..8]} before the route changed."); }
            }
        }
    }
    foreach (var fault in faults.Order(comparer: StringComparer.Ordinal).Take(count: 20)) { Console.Error.WriteLine(value: $"  {fault}"); }
    if (!faults.IsEmpty) { throw new InvalidDataException(message: $"{faults.Count} faults in {asked} answers of {address}{((20 < faults.Count) ? ", of which 20 are shown" : "")}."); }
    Console.WriteLine(value: $"{address} serves build {site.Commit[..9]}: {asked} answers, all as they have to be.");

    async Task ExpectAsync(SiteFile file, string path) {
        using var response = await GetAsync(path: path);
        var bytes = await response.Content.ReadAsByteArrayAsync();

        Expect(got: ((int)response.StatusCode).ToString(), name: "the status", path: path, wanted: "200");
        if (response.StatusCode != HttpStatusCode.OK) { return; }
        Expect(got: response.Content.Headers.ContentType?.ToString(), name: "the type", path: path, wanted: file.Type);
        Expect(got: string.Join(separator: ",", values: response.Content.Headers.ContentEncoding), name: "the encoding", path: path, wanted: file.Encoding);
        try { Expect(got: Convert.ToHexStringLower(inArray: SHA256.HashData(source: Decoded(bytes: bytes, encoding: file.Encoding))), name: "the content", path: path, wanted: file.Sha256); }
        catch (InvalidOperationException) { faults.Add(item: $"/{path}: the content is not {file.Encoding}."); }
        if (early) { return; }
        foreach (var (name, wanted) in new[] {
            ("Cross-Origin-Opener-Policy", "same-origin"), ("Cross-Origin-Embedder-Policy", "require-corp"), ("Cross-Origin-Resource-Policy", "same-origin"),
            ("X-Content-Type-Options", "nosniff"), ("Cache-Control", "no-cache"),
        }) { Expect(got: (response.Headers.TryGetValues(name: name, values: out var values) ? string.Join(separator: ",", values: values) : null), name: name, path: path, wanted: wanted); }
    }
    async Task<HttpResponseMessage> GetAsync(string path, EntityTagHeaderValue? tag = null) {
        using var request = new HttpRequestMessage(method: HttpMethod.Get, requestUri: $"{address}/{path}");

        Interlocked.Increment(location: ref asked);
        request.Headers.AcceptEncoding.Add(item: new StringWithQualityHeaderValue(value: "br"));
        if (tag is not null) { request.Headers.IfNoneMatch.Add(item: tag); }
        return await http.SendAsync(request: request);
    }
    void Expect(string? got, string name, string path, string wanted) {
        if (got != wanted) { faults.Add(item: $"/{path}: {name} is `{got}` and has to be `{wanted}`."); }
    }
}
static byte[] Decoded(byte[] bytes, string encoding) {
    if (encoding == "") { return bytes; }
    using var output = new MemoryStream();

    using (var brotli = new BrotliStream(mode: CompressionMode.Decompress, stream: new MemoryStream(buffer: bytes))) { brotli.CopyTo(destination: output); }
    return output.ToArray();
}

// ---- Helpers

Site ReadSite() => (File.Exists(path: manifest)
    ? JsonSerializer.Deserialize<Site>(json: File.ReadAllText(path: manifest))!
    : throw new InvalidOperationException(message: "There is no staged build: run `build` first."));
// The parameter file is the one place for the names of the deployment, and its values are plain text.
string Parameter(string name) {
    var lines = File.ReadAllText(path: Path.Combine(path1: resources, path2: "puckSite.bicepparam"));
    var prefix = Regex.Match(input: lines, pattern: "(?m)^var prefix = '([^']*)'").Groups[1].Value;
    var match = Regex.Match(input: lines, pattern: $"(?m)^param {name} = '([^']*)'");

    return (match.Success ? match.Groups[1].Value.Replace(newValue: prefix, oldValue: "${prefix}") : throw new InvalidDataException(message: $"puckSite.bicepparam has no text `{name}`."));
}
string[] HostNames() {
    var match = Regex.Match(input: File.ReadAllText(path: Path.Combine(path1: resources, path2: "puckSite.bicepparam")), pattern: @"(?m)^param hostNames = \[([^\]]*)\]");
    var names = Regex.Matches(input: match.Groups[1].Value, pattern: "'([^']+)'").Select(selector: name => name.Groups[1].Value).ToArray();

    return ((names.Length != 0) ? names : throw new InvalidDataException(message: "puckSite.bicepparam names no host."));
}
string Az(params string[] arguments) {
    var program = "az";

    // The Azure CLI of Windows is a script, which a process starts only by its whole name.
    if (OperatingSystem.IsWindows()) {
        program = ((Environment.GetEnvironmentVariable(variable: "PATH") ?? "").Split(separator: Path.PathSeparator).Select(selector: folder => Path.Combine(path1: folder, path2: "az.cmd")).FirstOrDefault(predicate: File.Exists)
            ?? throw new InvalidOperationException(message: "The Azure CLI is not in PATH."));
    }
    return Run(arguments: arguments, directory: root, program: program);
}
static string Run(IEnumerable<string> arguments, string directory, string program) {
    var start = new ProcessStartInfo(fileName: program) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, WorkingDirectory = directory };

    foreach (var argument in arguments) { start.ArgumentList.Add(item: argument); }
    using var process = (Process.Start(startInfo: start) ?? throw new InvalidOperationException(message: $"{program} did not start."));
    var errors = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();

    process.WaitForExit();
    if (process.ExitCode != 0) { throw new InvalidOperationException(message: $"{Path.GetFileName(path: program)} {string.Join(separator: ' ', values: start.ArgumentList.Take(count: 3))} ended with {process.ExitCode}: {(output + errors.Result).Trim()}"); }
    return output;
}
static void Require(HttpResponseMessage response, string what) {
    if (!response.IsSuccessStatusCode) { throw new InvalidOperationException(message: $"{what} failed with {((int)response.StatusCode)} {(response.Headers.TryGetValues(name: "x-ms-error-code", values: out var codes) ? codes.First() : response.ReasonPhrase)}."); }
}
static void WriteJson<T>(string path, T value) {
    Directory.CreateDirectory(path: Path.GetDirectoryName(path: path)!);
    File.WriteAllText(contents: JsonSerializer.Serialize(options: new JsonSerializerOptions { WriteIndented = true }, value: value), path: path);
}
static JsonNode Json(string text) => (JsonNode.Parse(json: text) ?? throw new InvalidDataException(message: "Azure answered nothing."));
static string Text(JsonNode? node) => (((string?)node) ?? throw new InvalidDataException(message: "Azure left out a value."));
static string BlobAddress(string container, string name) => $"{container}/public/{string.Join(separator: '/', values: name.Split(separator: '/').Select(selector: Uri.EscapeDataString))}";
static string Relative(string path, string site) => Path.GetRelativePath(path: path, relativeTo: site).Replace(newChar: '/', oldChar: '\\');
static string Megabytes(long bytes) => $"{(bytes / 1_000_000.0):F1} MB";

/// <summary>A staged build.</summary>
/// <param name="Commit">The commit that it was built from.</param>
/// <param name="Files">Its files, by name.</param>
internal sealed record Site(string Commit, IReadOnlyList<SiteFile> Files);
/// <summary>A file of the website.</summary>
/// <param name="Path">Its name behind the address.</param>
/// <param name="Type">Its media type.</param>
/// <param name="Encoding">How it is stored: <c>br</c>, or empty for as it is.</param>
/// <param name="Length">Its size.</param>
/// <param name="Stored">Its size as it is stored.</param>
/// <param name="Sha256">The digest of its content.</param>
/// <param name="Md5">The digest of what is stored, as the storage service writes it.</param>
internal sealed record SiteFile(string Path, string Type, string Encoding, long Length, long Stored, string Sha256, string Md5);
/// <summary>What an address answered.</summary>
/// <param name="Address">The address.</param>
/// <param name="Status">The status.</param>
/// <param name="Sha256">The digest of the content.</param>
internal sealed record Answer(string Address, int Status, string Sha256);
