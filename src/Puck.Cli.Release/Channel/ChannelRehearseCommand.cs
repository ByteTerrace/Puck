using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Puck.Assets;
using Puck.Assets.Documents;
using Puck.Confinement;
using Puck.Launcher.Release;

namespace Puck.Cli.Channel;

/// <summary><c>puck channel rehearse</c>: takes a player release through everything that happens to one on a person's machine:
/// install, start, start without a network, update, an update cut off halfway, a machine that sleeps during a download and
/// during play, a damaged download, an update that does not start, a killed game, a report and an uninstall. The programs are the
/// release's own, over a real connection. After every scenario a version must start, and the person's saves, and those of
/// a developer on the same machine, must be as they were.</summary>
public static class ChannelRehearseCommand {
    private const string Channel = "rehearsal";
    private const string Verb = "channel rehearse";
    // What an update may take at least: long enough to interrupt, on the line the releases are judged at.
    private const int SlowMegabits = 50;

    /// <summary>Creates the <c>channel rehearse</c> verb.</summary>
    /// <returns>The verb.</returns>
    public static Command Create() {
        var tree = new Argument<string>(name: "tree") { Description = "A release tree that holds a player release, signed or not, as `puck channel release` writes it (<output>/channel)." };
        var on = new Option<string?>(name: "--on") { Description = "A command that runs a shell on a clean Linux machine, such as \"wsl -d my-clean-linux --\" or \"docker exec -i clean\". Absent, this Windows machine, with nothing of its developer's environment and nothing written outside --output." };
        var reach = new Option<string?>(name: "--reach") { Description = "With --on: the address that machine reaches this one at, when something of yours relays it to --port here, such as a machine whose firewall lets only that relay listen. Absent, this machine listens on that machine's default gateway." };
        var port = CliOptions.Count(defaultValue: 0, description: "The port to serve the releases on. Absent, a free one.", maximum: 65535, minimum: 0, name: "--port");
        var output = CliOptions.Output(description: "The folder for the rehearsal's releases, its measurements and, without --on, its install.", required: true);
        var command = new Command(description: "Take a player release through every scenario a person meets, on a clean machine: install, offline, update, interruption, damage, sleep, a release that does not start, uninstall.", name: "rehearse") { tree, on, reach, port, output };

        command.Detail(detail: """
            Signs the tree's release again under a key and a channel of its own ('rehearsal'), with further versions made from
            it: ordinary updates, and one of a later state generation whose engine does not start. It serves them to the
            machine and runs the release's own installer and launcher there, the engine headless. The machine's folder first
            gets a developer's data and a foreign `puck` on the PATH, neither of which may be touched or run.

            With --on the install goes where a person's does, icons included; use a machine made for it. Prints each
            scenario with what it measured, and writes them to <output>/rehearsal.json.

            Exit codes: 0 every scenario passed; 1 one did not; 2 the tree holds no player release for the machine, or the
            machine cannot be reached.
            """);
        command.SetAction(action: async (parse, cancellationToken) => {
            var folder = Path.GetFullPath(path: parse.GetRequiredValue(option: output));

            try {
                using var rehearsal = new Rehearsal(machine: ((parse.GetValue(option: on) is { } prefix) ? new LinuxRehearsalMachine(host: parse.GetValue(option: reach), prefix: prefix) : new LocalRehearsalMachine(folder: Directory.CreateDirectory(path: Path.Combine(path1: folder, path2: "machine")).FullName)),
                    output: folder, port: parse.GetRequiredValue(option: port), relayed: (parse.GetValue(option: reach) is not null), source: Path.GetFullPath(path: parse.GetRequiredValue(argument: tree)));

                return await rehearsal.RunAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            } catch (Exception exception) when ((exception is IOException or InvalidOperationException or JsonException or System.ComponentModel.Win32Exception)) {
                return CliExit.Refuse(verb: Verb, what: "the rehearsal", why: $"could not begin: {exception.Message}");
            }
        });
        return command;
    }

    private sealed class Rehearsal : IDisposable {
        private readonly ReleaseManifest m_base;

        private readonly ECDsa m_key = ECDsa.Create(curve: ECCurve.NamedCurves.nistP256);

        private readonly RehearsalMachine m_machine;
        private readonly string m_output;
        private readonly int m_port;
        private readonly bool m_relayed;

        private readonly List<(string Scenario, string? Failure, string Measured)> m_results = [];

        private readonly string m_source;
        private readonly string m_tree;

        private string m_data = string.Empty;
        private string m_developer = string.Empty;
        private string m_root = string.Empty;
        private string m_saves = string.Empty;

        private ulong m_sequence;

        private ChannelServer m_server = null!;

        public Rehearsal(RehearsalMachine machine, string source, string output, int port, bool relayed) {
            m_machine = machine;
            m_output = output;
            m_port = port;
            m_relayed = relayed;
            m_source = source;
            m_tree = Path.Combine(path1: output, path2: "channel");

            var found = Directory.EnumerateDirectories(path: source).Select(selector: static channel => Path.Combine(path1: channel, path2: ChannelSubscription.ManifestFileName)).Where(predicate: File.Exists)
                .Select(selector: static path => JsonSerializer.Deserialize<ReleaseManifest>(options: DocumentJsonOptions.Shared, utf8Json: File.ReadAllBytes(path: path)))
                .FirstOrDefault(predicate: manifest => ((manifest?.Schema == ReleaseManifest.CurrentSchema) && manifest.Payloads.Any(predicate: payload => (payload.Rid == machine.Rid))));

            m_base = (found ?? throw new InvalidOperationException(message: $"{CliPaths.ToDisplay(fullPath: source)} holds no player release for {machine.Rid}"));
        }

        private string Address => m_machine.AddressOf(port: m_server.Port);
        private string Extension => ((m_machine.Rid == "win-x64") ? ".exe" : string.Empty);
        private string Installer => m_machine.Join(m_root, $"Puck.Launcher.Setup{Extension}");
        private string LogsFolder => m_machine.Join(m_data, "logs", Channel);
        private string Stub => m_machine.Join(m_root, $"Puck.Launcher.Stub{Extension}");

        public void Dispose() => m_key.Dispose();
        public async Task<int> RunAsync(CancellationToken cancellationToken) {
            var port = ((m_port == 0) ? FreePort() : m_port);

            Directory.CreateDirectory(path: m_tree);

            var outside = new Uri(uriString: m_machine.AddressOf(port: port)).Host;
            IPAddress[] addresses = ((!m_relayed && IPAddress.TryParse(address: out var reached, ipString: outside) && !IPAddress.IsLoopback(address: reached)) ? [IPAddress.Loopback, reached] : [IPAddress.Loopback]);

            m_server = await ChannelServer.StartAsync(addresses: addresses, cancellationToken: cancellationToken, port: port, roots: [m_tree, m_source]).ConfigureAwait(continueOnCapturedContext: false);
            try {
                Prepare();
                await PlayAsync().ConfigureAwait(continueOnCapturedContext: false);
            } finally {
                m_machine.Kill(text: "Puck.World");
                await m_server.DisposeAsync().ConfigureAwait(continueOnCapturedContext: false);
            }
            CliFiles.WriteJson(path: Path.Combine(path1: m_output, path2: "rehearsal.json"), value: new System.Text.Json.Nodes.JsonObject {
                ["release"] = m_base.Version,
                ["runtime"] = m_machine.Rid,
                ["scenarios"] = new System.Text.Json.Nodes.JsonArray([.. m_results.Select(selector: static result => new System.Text.Json.Nodes.JsonObject { ["scenario"] = result.Scenario, ["passed"] = (result.Failure is null), ["failure"] = result.Failure, ["measured"] = result.Measured })]),
            });

            var failed = m_results.Count(predicate: static result => (result.Failure is not null));

            Console.Out.WriteLine(value: $"{Verb}: {(m_results.Count - failed)} of {m_results.Count} scenarios passed on {m_machine.Rid}.");
            return ((failed == 0) ? CliExit.Success : CliExit.Failed);
        }

        private static int FreePort() {
            using var free = new TcpListener(localaddr: IPAddress.Loopback, port: 0);

            free.Start();
            return ((IPEndPoint)free.LocalEndpoint).Port;
        }
        // --- the releases -----------------------------------------------------------------------------------------------

        // Publishes the rehearsed release as a version of its own. A changed file makes it another payload, as any real
        // update is.
        private void Publish(int version, int stateGeneration = 1, bool broken = false) {
            var store = new ContentAddressedStore(root: m_tree);

            ReleasePayloadFile Put(string path, byte[] content, bool executable) => new(Executable: executable, Hash: store.Put(content: content).ToString(), Path: path, Size: content.LongLength);

            var payloads = m_base.Payloads.Select(selector: payload => {
                var files = payload.Files.Append(element: Put(content: Encoding.UTF8.GetBytes(s: $"version {version}"), executable: false, path: "rehearsal.txt")).ToList();

                if (broken) {
                    var engine = files.FindIndex(match: static file => ((file.Path == "Puck.World") || (file.Path == "Puck.World.exe")));
                    // The launcher without a configuration beside it ends at once, badly; a script does on Linux.
                    var stub = files.Find(match: static file => (file.Path == "launcher/Puck.Launcher.Stub.exe"));

                    files[engine] = ((payload.Rid == "win-x64") ? (stub! with { Path = files[engine].Path }) : Put(content: "#!/bin/sh\necho 'this engine does not start' >&2\necho unreadable > \"$(dirname \"$0\")/../../broken-ran\"\nexit 7\n"u8.ToArray(), executable: true, path: files[engine].Path));
                }
                return (payload with { Files = files });
            }).ToArray();
            var manifest = (m_base with { Channel = Channel, MinimumSupported = null, Notes = null, Payloads = payloads, Revoked = null, Rollout = new ReleaseRollout(Percent: 100), Signature = null, StateGeneration = stateGeneration, Version = Version(number: version) });
            var signed = ReleaseSigner.Sign(manifest: manifest, root: m_key, sequence: ++m_sequence);

            Directory.CreateDirectory(path: Path.Combine(path1: m_tree, path2: Channel));
            AtomicFile.WriteAllBytes(bytes: ChannelSubscription.SerializeAnchor(anchor: signed.TrustAnchor), path: Path.Combine(path1: m_tree, path2: Channel, path3: ChannelSubscription.TrustFileName));
            AtomicFile.WriteAllBytes(bytes: JsonSerializer.SerializeToUtf8Bytes(options: DocumentJsonOptions.Shared, value: signed.Manifest), path: Path.Combine(path1: m_tree, path2: Channel, path3: ChannelSubscription.ManifestFileName));
        }
        // Prereleases of one version, so the step from 9 to 10 is in every rehearsal.
        private static string Version(int number) => string.Create(provider: CultureInfo.InvariantCulture, handler: $"1.0.0-rehearsal.{number}");
        // --- what must hold after every scenario ---------------------------------------------------------------------------

        private async Task ScenarioAsync(string name, Func<Task<string>> act, int? runs = null) {
            var started = Stopwatch.StartNew();
            string? failure = null;
            var measured = string.Empty;

            try {
                measured = await act().ConfigureAwait(continueOnCapturedContext: false);
                if (runs is { } version) {
                    // Whatever happened, the game starts, offline or not, and nothing of anybody's is gone.
                    Start(expected: version);
                }
                Expect(condition: (m_developer == m_machine.Digest(path: m_machine.Join(m_data, "world"))), message: "a developer's data in the same folder changed");
                Expect(condition: (m_machine.Read(path: m_machine.Join(m_machine.Folder, "foreign-puck-ran")) is null), message: "the foreign `puck` on the PATH was run");
                if (m_saves.Length > 0) {
                    foreach (var line in m_saves.Split(separator: '\n')) { Expect(condition: Saves().Split(separator: '\n').Contains(value: line), message: $"a save is gone or changed: {line}"); }
                }
            } catch (Exception exception) when ((exception is InvalidOperationException or IOException or TimeoutException or InvalidDataException)) {
                failure = exception.Message.ReplaceLineEndings(replacementText: " | ");
            }
            m_results.Add(item: (name, failure, measured));
            Console.Out.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{((failure is null) ? "PASS" : "FAIL")}  {name} ({started.Elapsed.TotalSeconds:F0} s){((measured.Length > 0) ? $": {measured}" : string.Empty)}{((failure is null) ? string.Empty : $" -- {failure}")}"));
        }
        private static void Expect(bool condition, string message) {
            if (!condition) { throw new InvalidOperationException(message: message); }
        }
        private string Saves() => m_machine.Digest(path: m_machine.Join(m_data, "saves", Channel));
        private ReleasePolicy Policy() {
            var text = (m_machine.Read(path: m_machine.Join(m_root, InstallLayout.StateDirectoryName, InstallLayout.ReleasePolicyFileName)) ?? throw new InvalidOperationException(message: "the install has no release record"));
            var copy = Directory.CreateDirectory(path: Path.Combine(path1: m_output, path2: "record", path3: InstallLayout.StateDirectoryName)).FullName;

            File.WriteAllText(contents: text, path: Path.Combine(path1: copy, path2: InstallLayout.ReleasePolicyFileName));
            return ReleasePolicy.ReadUnlocked(installRoot: Path.GetDirectoryName(path: copy)!);
        }
        private void Holds(int version) {
            var current = Policy().Current;

            Expect(condition: (current == Version(number: version)), message: $"the install holds {current}, not {Version(number: version)}");
        }
        private string LatestLog(string kind) {
            var names = m_machine.Digest(path: LogsFolder).Split(separator: '\n').Select(selector: static line => line).ToArray();
            // A digest line carries the file's name and its hash; the names sort by time.
            var name = names.SelectMany(selector: static line => line.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: ' ')).Select(selector: static part => part.Replace(comparisonType: StringComparison.Ordinal, newValue: string.Empty, oldValue: "./"))
                .Where(predicate: part => (part.Contains(comparisonType: StringComparison.Ordinal, value: $"-{kind}-") && part.EndsWith(comparisonType: StringComparison.Ordinal, value: RunLog.Extension))).Order(comparer: StringComparer.Ordinal).LastOrDefault();

            return (m_machine.Read(path: m_machine.Join(LogsFolder, (name ?? throw new InvalidOperationException(message: $"there is no {kind} log")))) ?? string.Empty);
        }
        // Starts the game as its icon does, headless and for a few seconds, and requires the version that ran.
        private (TimeSpan Took, string Log) Start(int expected) {
            var took = Stopwatch.StartNew();

            var (exitCode, output) = m_machine.Run(Stub, "--headless", "--devices", "none", "--exit-after-seconds", "3");

            Expect(condition: (exitCode == 0), message: $"the game ended with {exitCode}: {Tail(text: output)}");
            var log = LatestLog(kind: "play");

            Expect(condition: log.Contains(comparisonType: StringComparison.Ordinal, value: $"launching version {Version(number: expected)},"), message: $"another version than {Version(number: expected)} ran: {Tail(text: log)}");
            Expect(condition: log.Contains(comparisonType: StringComparison.Ordinal, value: "saves in "), message: "the log does not say which saves were opened");
            return (took.Elapsed, log);
        }
        private static string Tail(string text) => string.Join(separator: " | ", values: text.ReplaceLineEndings(replacementText: "\n").Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n').TakeLast(count: 6));
        private string[] SetupArguments() => (m_machine.IsDisposable
            ? []
            : ["--to", m_root, "--data", m_data, "--no-shortcuts"]);
        private (int ExitCode, string Output) Update() => m_machine.Run(Installer, SetupArguments());
        private string Measured(TimeSpan took, long bytes) => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{(bytes / 1e6):F1} MB downloaded in {took.TotalSeconds:F0} s");
        // Interrupt only a live download. A large mesh set can take many minutes even on a healthy line.
        private RehearsalProgram Downloading(long atLeast) {
            m_server.Megabits = SlowMegabits;
            var before = m_server.ObjectBytes;
            var running = m_machine.Start(Installer, SetupArguments());
            var progress = before;

            for (var waited = Stopwatch.StartNew(); ((m_server.ObjectBytes - before) < atLeast); Thread.Sleep(millisecondsTimeout: 50)) {
                if (m_server.ObjectBytes > progress) {
                    progress = m_server.ObjectBytes;
                    waited.Restart();
                }
                Expect(condition: (!running.Process.HasExited && (waited.Elapsed < TimeSpan.FromMinutes(minutes: 3))), message: $"the installer did not download: {Tail(text: running.Output())}");
            }
            return running;
        }
        // --- the scenarios --------------------------------------------------------------------------------------------------

        private void Prepare() {
            m_data = (m_machine.IsDisposable ? m_machine.Join(m_machine.Folder, ".local/share/Puck") : m_machine.Join(m_machine.Folder, "data"));
            m_root = m_machine.Join(m_data, $"player-{Channel}");
            m_machine.Kill(text: "Puck.World");
            foreach (var old in ((string[])[m_root, m_machine.Join(m_data, "saves", Channel), LogsFolder, m_machine.Join(m_machine.Folder, "foreign-puck-ran")])) { m_machine.Delete(path: old); }
            // What a developer's machine already holds: their own characters and worlds, and an old `puck` on the PATH.
            m_machine.Write(path: m_machine.Join(m_data, "world", "owned-worlds", "mine.world.json"), text: "{ \"a developer's\": \"world\" }");
            m_machine.Write(path: m_machine.Join(m_data, "world", "machine.id"), text: "11111111-2222-3333-4444-555555555555");
            m_developer = m_machine.Digest(path: m_machine.Join(m_data, "world"));
            m_machine.Write(executable: true, path: m_machine.Join(m_machine.Folder, "path", ((m_machine.Rid == "win-x64") ? "puck.cmd" : "puck")), text: ((m_machine.Rid == "win-x64")
                ? $"@echo ran> \"{m_machine.Join(m_machine.Folder, "foreign-puck-ran")}\"\r\n"
                : $"#!/bin/sh\necho ran > '{m_machine.Join(m_machine.Folder, "foreign-puck-ran")}'\n"));
        }
        private async Task PlayAsync() {
            var payload = m_base.Payloads.Single(predicate: candidate => (candidate.Rid == m_machine.Rid));
            var halfway = (payload.Files.DistinctBy(keySelector: static file => file.Hash).Sum(selector: static file => (file.Packed?.Size ?? file.Size)) / 2);

            Publish(version: 8);
            await ScenarioAsync(act: () => {
                m_server.Megabits = SlowMegabits;
                var took = Stopwatch.StartNew();
                // A person downloads the one file and opens it; where a desktop asks first, its Continue makes it a program.
                var (exitCode, output) = ((m_machine.Rid == "linux-x64")
                    ? m_machine.Run("sh", ["-c", $"curl -fsS -o \"$HOME/{ChannelDownloads.Linux}\" {Address}/{Channel}/{ChannelDownloads.Linux} && chmod +x \"$HOME/{ChannelDownloads.Linux}\" && exec \"$HOME/{ChannelDownloads.Linux}\" {string.Join(separator: ' ', values: SetupArguments())}"])
                    : InstallOnWindows());

                Expect(condition: (exitCode == 0), message: $"the installer ended with {exitCode}: {Tail(text: output)}");
                Holds(version: 8);
                return Task.FromResult(result: $"{Measured(bytes: m_server.Served, took: took.Elapsed)} at {SlowMegabits} Mbit/s");
            }, name: "install").ConfigureAwait(continueOnCapturedContext: false);
            await ScenarioAsync(act: () => {
                var (took, log) = Start(expected: 8);

                Expect(condition: Policy().ProvenInstalls.Any(predicate: static proof => (proof.Version == Version(number: 8))), message: "the started version was not recorded as healthy");
                // From here on the person has a character, and a file no engine knows, which no update may lose either.
                m_machine.Write(path: m_machine.Join(m_data, "saves", Channel, "a-persons-own-note.txt"), text: "level 7");
                m_saves = string.Join(separator: '\n', values: Saves().Split(separator: '\n').Where(predicate: static line => (line.Contains(comparisonType: StringComparison.Ordinal, value: "machine.id") || line.Contains(comparisonType: StringComparison.Ordinal, value: "own-note") || line.Contains(comparisonType: StringComparison.Ordinal, value: "owned-worlds"))));
                return Task.FromResult(result: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{took.TotalSeconds:F1} s from the launcher to a headless world's end, three of them asked for; {log.Split(separator: '\n').Length} log lines"));
            }, name: "start").ConfigureAwait(continueOnCapturedContext: false);
            await ScenarioAsync(act: () => {
                m_server.IsDown = true;
                try {
                    var (exitCode, output) = Update();

                    Expect(condition: (exitCode == 0), message: $"looking for an update without a network ended with {exitCode}: {Tail(text: output)}");
                    return Task.FromResult(result: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{Start(expected: 8).Took.TotalSeconds:F1} s"));
                } finally { m_server.IsDown = false; }
            }, name: "start offline").ConfigureAwait(continueOnCapturedContext: false);
            Publish(version: 9);
            await ScenarioAsync(act: () => {
                var (before, took) = (m_server.Served, Stopwatch.StartNew());
                var (exitCode, output) = Update();

                Expect(condition: (exitCode == 0), message: $"the update ended with {exitCode}: {Tail(text: output)}");
                Holds(version: 9);
                return Task.FromResult(result: Measured(bytes: (m_server.Served - before), took: took.Elapsed));
            }, name: "update", runs: 9).ConfigureAwait(continueOnCapturedContext: false);
            // The next releases carry every file anew, so each of them has a download to interrupt.
            Publish(version: 10);
            await ScenarioAsync(act: async () => {
                m_machine.Delete(path: m_machine.Join(m_root, "objects"));
                var first = m_server.ObjectBytes;
                var running = Downloading(atLeast: halfway);

                m_machine.Kill(text: "Puck.Launcher.Setup");
                _ = RehearsalMachine.Finish(running: running);
                var interrupted = (m_server.ObjectBytes - first);

                Holds(version: 9);
                _ = Start(expected: 9);
                var (before, took) = (m_server.Served, Stopwatch.StartNew());

                m_server.Megabits = null;
                var (exitCode, output) = Update();

                Expect(condition: (exitCode == 0), message: $"the update did not go on: {exitCode}: {Tail(text: output)}");
                Holds(version: 10);
                await Task.CompletedTask.ConfigureAwait(continueOnCapturedContext: false);
                return $"interrupted after {interrupted} bytes; the old version ran in between; the second run took {Measured(bytes: (m_server.Served - before), took: took.Elapsed)}";
            }, name: "update cut off halfway, then run again", runs: 10).ConfigureAwait(continueOnCapturedContext: false);
            Publish(version: 11);
            await ScenarioAsync(act: async () => {
                m_machine.Delete(path: m_machine.Join(m_root, "objects"));
                var running = Downloading(atLeast: Math.Min(val1: halfway, val2: 10_000_000L));
                var froze = m_machine.Freeze(stopped: true, text: "Puck.Launcher.Setup");

                // Asleep or not, the connections are gone when the machine wakes, and the network needs a moment.
                m_server.IsDown = true;
                await Task.Delay(delay: TimeSpan.FromSeconds(seconds: 40)).ConfigureAwait(continueOnCapturedContext: false);
                if (froze) { _ = m_machine.Freeze(stopped: false, text: "Puck.Launcher.Setup"); }
                await Task.Delay(delay: TimeSpan.FromSeconds(seconds: 5)).ConfigureAwait(continueOnCapturedContext: false);
                m_server.IsDown = false;
                m_server.Megabits = null;
                var (exitCode, output) = RehearsalMachine.Finish(running: running);

                Expect(condition: (exitCode == 0), message: $"the download did not go on: {exitCode}: {Tail(text: output)}");
                Holds(version: 11);
                return (froze ? "stopped for 40 s with its connections cut, then went on by itself" : "its connections cut for 45 s, then went on by itself");
            }, name: "the machine sleeps during a download", runs: 11).ConfigureAwait(continueOnCapturedContext: false);
            Publish(version: 12);
            await ScenarioAsync(act: () => {
                m_machine.Delete(path: m_machine.Join(m_root, "objects"));
                m_server.DamagesLargest = true;
                var (exitCode, output) = Update();

                m_server.DamagesLargest = false;
                Expect(condition: output.Contains(comparisonType: StringComparison.Ordinal, value: "refused rather than staged"), message: $"a damaged file was not refused: {exitCode}: {Tail(text: output)}");
                Holds(version: 11);
                _ = Start(expected: 11);
                (exitCode, output) = Update();
                Expect(condition: (exitCode == 0), message: $"the repaired download did not install: {exitCode}: {Tail(text: output)}");
                Holds(version: 12);
                return Task.FromResult(result: "refused, the old version ran, and the repaired file installed");
            }, name: "a damaged download", runs: 12).ConfigureAwait(continueOnCapturedContext: false);
            Publish(broken: true, stateGeneration: 2, version: 13);
            await ScenarioAsync(act: () => {
                var (exitCode, output) = Update();

                Expect(condition: (exitCode == 0), message: $"the update ended with {exitCode}: {Tail(text: output)}");
                Holds(version: 13);
                var starts = 0;

                // Started with arguments, a failing version is tried once for each start; an icon does all of this in one.
                do {
                    Expect(condition: (++starts <= 4), message: "the launcher never went back to the version that worked");
                    (exitCode, output) = m_machine.Run(Stub, "--headless", "--devices", "none", "--exit-after-seconds", "3");
                } while (exitCode != 0);
                Holds(version: 12);
                Expect(condition: (Policy().StateGenerationFloor == 1), message: "the state generation did not go back with the saves");
                Expect(condition: LatestLog(kind: "play").Contains(comparisonType: StringComparison.Ordinal, value: "the saves are as they were before it"), message: "the log does not say the saves were put back");
                // The same release is not offered again.
                (_, output) = Update();
                Holds(version: 12);
                return Task.FromResult(result: $"went back at start {starts}, with the saves from before the update");
            }, name: "an update that does not start, of a later state generation", runs: 12).ConfigureAwait(continueOnCapturedContext: false);
            Publish(stateGeneration: 2, version: 14);
            await ScenarioAsync(act: () => {
                var (exitCode, output) = Update();

                Expect(condition: (exitCode == 0), message: $"the repaired release did not install: {exitCode}: {Tail(text: output)}");
                Holds(version: 14);
                _ = Start(expected: 14);
                Expect(condition: ((Policy().StateGenerationFloor == 2) && (Policy().KeptSaves is null)), message: "the working release did not take over the saves");
                return Task.FromResult(result: string.Empty);
            }, name: "the next release of that generation", runs: 14).ConfigureAwait(continueOnCapturedContext: false);
            await ScenarioAsync(act: async () => {
                var running = m_machine.Start(Stub, "--headless", "--devices", "none");

                // Playing: the world is loaded and running, which takes a while after the run's first line.
                for (var waited = Stopwatch.StartNew(); !running.Output().Contains(comparisonType: StringComparison.Ordinal, value: "Application started"); await Task.Delay(delay: TimeSpan.FromMilliseconds(milliseconds: 200)).ConfigureAwait(continueOnCapturedContext: false)) {
                    Expect(condition: (!running.Process.HasExited && (waited.Elapsed < TimeSpan.FromMinutes(minutes: 3))), message: $"the game did not start: {Tail(text: running.Output())}");
                }
                await Task.Delay(delay: TimeSpan.FromSeconds(seconds: 8)).ConfigureAwait(continueOnCapturedContext: false);
                // A sleep stops the launcher and the game alike.
                var froze = m_machine.Freeze(stopped: true, text: $"player-{Channel}/");

                if (froze) {
                    await Task.Delay(delay: TimeSpan.FromSeconds(seconds: 25)).ConfigureAwait(continueOnCapturedContext: false);
                    _ = m_machine.Freeze(stopped: false, text: $"player-{Channel}/");
                    await Task.Delay(delay: TimeSpan.FromSeconds(seconds: 5)).ConfigureAwait(continueOnCapturedContext: false);
                    Expect(condition: !running.Process.HasExited, message: "the game did not survive the sleep");
                }
                m_machine.Kill(text: ((m_machine.Rid == "linux-x64") ? "versions/" : "Puck.World"));
                _ = RehearsalMachine.Finish(running: running);
                var log = LatestLog(kind: "play");

                Expect(condition: log.Contains(comparisonType: StringComparison.Ordinal, value: "ended with exit code"), message: $"the log does not say how the game ended: {Tail(text: log)}");
                if (froze) { Expect(condition: log.Contains(comparisonType: StringComparison.Ordinal, value: "stood still from"), message: $"the log does not say the machine slept: {Tail(text: log)}"); }
                return (froze ? "slept 25 s, woke, was killed; the log has both" : "killed; the log says so");
            }, name: "the machine sleeps during play, and the game is killed", runs: 14).ConfigureAwait(continueOnCapturedContext: false);
            // An install removed while its game runs, as a script that installed into a scratch folder does: the game ends with
            // it rather than run on unseen. Only Linux lets a folder go whose programs are running.
            if (m_machine.Rid == "linux-x64") {
                await ScenarioAsync(act: async () => {
                    var copy = $"{m_root}-copy";

                    m_machine.Delete(path: copy);
                    _ = m_machine.Run("cp", "-a", m_root, copy);
                    var running = m_machine.Start(m_machine.Join(copy, $"Puck.Launcher.Stub{Extension}"), "--headless", "--devices", "none");

                    for (var waited = Stopwatch.StartNew(); !running.Output().Contains(comparisonType: StringComparison.Ordinal, value: "Application started"); await Task.Delay(delay: TimeSpan.FromMilliseconds(milliseconds: 200)).ConfigureAwait(continueOnCapturedContext: false)) {
                        Expect(condition: (!running.Process.HasExited && (waited.Elapsed < TimeSpan.FromMinutes(minutes: 3))), message: $"the game did not start: {Tail(text: running.Output())}");
                    }
                    m_machine.Delete(path: copy);
                    var ended = running.Process.WaitForExit(timeout: TimeSpan.FromSeconds(seconds: 20));

                    if (!ended) { m_machine.Kill(text: $"{Path.GetFileName(path: copy)}/"); }
                    var (_, output) = RehearsalMachine.Finish(running: running);

                    Expect(condition: ended, message: $"the game ran on after its install was removed: {Tail(text: output)}");
                    Expect(condition: output.Contains(comparisonType: StringComparison.Ordinal, value: "is gone; ending the game"), message: $"the launcher did not say why the game ended: {Tail(text: output)}");
                    return "the game ended with its install";
                }, name: "the install is removed while the game runs", runs: 14).ConfigureAwait(continueOnCapturedContext: false);
            }
            await ScenarioAsync(act: () => {
                var path = m_machine.Join(m_machine.Folder, "report.zip");

                m_machine.Delete(path: path);
                var (exitCode, output) = m_machine.Run(Installer, "--report", path);

                Expect(condition: ((exitCode == 0) && (m_machine.Read(path: path) is not null)), message: $"the report ended with {exitCode}: {Tail(text: output)}");
                return Task.FromResult(result: output.Trim());
            }, name: "report").ConfigureAwait(continueOnCapturedContext: false);
            await ScenarioAsync(act: async () => {
                // A person uninstalls with the game still open: uninstalling ends it first.
                var game = m_machine.Start(Stub, "--headless", "--devices", "none");

                for (var waited = Stopwatch.StartNew(); !game.Output().Contains(comparisonType: StringComparison.Ordinal, value: "Application started"); await Task.Delay(delay: TimeSpan.FromMilliseconds(milliseconds: 200)).ConfigureAwait(continueOnCapturedContext: false)) {
                    Expect(condition: (!game.Process.HasExited && (waited.Elapsed < TimeSpan.FromMinutes(minutes: 3))), message: $"the game did not start: {Tail(text: game.Output())}");
                }
                var (exitCode, output) = m_machine.Run(Installer, [.. ((string[])["--uninstall"]), .. (m_machine.IsDisposable ? (string[])[] : ["--no-shortcuts"])]);
                var ended = game.Process.WaitForExit(timeout: TimeSpan.FromSeconds(seconds: 20));

                if (!ended) { m_machine.Kill(text: "Puck.World"); }
                _ = RehearsalMachine.Finish(running: game);
                Expect(condition: ended, message: "the game ran on after it was uninstalled");
                Expect(condition: (exitCode == 0), message: $"uninstalling ended with {exitCode}: {Tail(text: output)}");
                Expect(condition: (m_machine.Digest(path: m_root).Length == 0), message: "something of the install is left");
                if (m_machine.IsDisposable) { Expect(condition: (m_machine.Read(path: m_machine.Join(m_machine.Folder, ".local/share/applications", $"puck-player-{Channel}.desktop")) is null), message: "its icon is left"); }
                return "the game that was open ended, the install is gone, and the saves and logs stay";
            }, name: "uninstall while the game is open").ConfigureAwait(continueOnCapturedContext: false);
        }
        // A person opens the one file they downloaded; the rehearsal opens the same file, saying where instead of clicking.
        private (int ExitCode, string Output) InstallOnWindows() {
            var installer = m_machine.Join(m_machine.Folder, ChannelDownloads.Windows);
            using var client = new HttpClient();

            File.WriteAllBytes(bytes: client.GetByteArrayAsync(requestUri: $"{Address}/{Channel}/{ChannelDownloads.Windows}").GetAwaiter().GetResult(), path: installer);
            return m_machine.Run(installer, SetupArguments());
        }
    }
}
