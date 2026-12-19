using System.Text;
using Puck.Crypto;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>The life of an install (spec/release.md §4): the real selector and stubs, step after step drawn at random, beside a model of what its player has.</summary>
public static partial class StubLaws {
    /// <summary>
    /// Installed, launched, updated, killed, refused by its disk and run twice at once, over and over. The model knows what a player has and nothing of how it
    /// is kept: the release that runs, the worlds there are, and how far each has come. After every step a whole release runs, the one the steps
    /// allow; no world is ever lost or begun again; and none is behind what a run said it kept, but where its newest save was damaged.
    /// </summary>
    public static void Life() => Life(2026_12_19, 8, 40);

    internal static void Life(int seed, int lives, int steps) {
        var happened = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var broken = new SortedDictionary<int, string>();
        Parallel.For(0, lives, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => {
            try {
                new InstallLife(seed + i, happened).Live(steps).GetAwaiter().GetResult();
            } catch (LawFailure e) {
                lock (happened) {
                    broken[i] = e.Message;
                }
            }
        });
        Assert.True(broken.Count == 0, string.Join("\n\n", broken.Values));
        Console.WriteLine($"life: {lives} installs of {steps} steps; {string.Join(", ", happened.Select(h => $"{h.Key} {h.Value}"))}");
        Assert.True(lives * steps < 300 || happened.Count == InstallLife.Steps.Distinct().Count() + InstallLife.Seen.Length, $"every kind of step was taken, and everything befell a run: {string.Join(", ", InstallLife.Steps.Concat(InstallLife.Seen).Except(happened.Keys))}");
    }

    /// <summary>A node that plays each world of its boot record as the real one does, for two ticks: a save as it plays, and the checkpoint as it ends. Each line is a verb, the WorldId, the tick and the family.</summary>
    const string Player = """
        fn digit(v: u8) -> u8 {
          let d = v & 15
          return if d < 10 then d + 48 else d + 87
        }
        fn say(host: Host, verb: ptr, entry: ptr, tick: u64) {
          let line = stack(160)
          for j in 0..8 { store(u8, line + j, load(u8, verb + j)) }
          store(u8, line + 8, 32)
          for j in 0..32 {
            let b = load(u8, entry + 32 + j)
            store(u8, line + 9 + u64(j) * 2, digit(b >> 4))
            store(u8, line + 10 + u64(j) * 2, digit(b))
          }
          store(u8, line + 73, 32)
          var rest = tick
          for j in 0..10 {
            store(u8, line + 74 + u64(9 - j), u8(48 + rest % 10))
            rest = rest / 10
          }
          store(u8, line + 84, 32)
          let length = min(load(u32, entry + 96), 64)
          for j in 0..length bound 64 { store(u8, line + 85 + u64(j), load(u8, entry + 100 + u64(j))) }
          host.log(line, u64(85 + length))
        }
        fn copy(to: ptr, from: ptr) { for j in 0..32 { store(u8, to + j, load(u8, from + j)) } }
        fn play(host: Host, entry: ptr, kept: ptr) {
          let from = stack(32)
          var tick: u64 = 0
          var blank = true
          for j in 0..32 { if load(u8, kept + j) != 0 { blank = false } }
          copy(from, kept)
          if not blank {
            var found = false
            let length = stack(8)
            for k in 0..2 {
              copy(from, kept + u64(k) * 32)
              let fetched = host.fetch(from)
              if fetched == 4 {
                say(host, "busy    ", entry, 0)
                return
              }
              if fetched == 0 {
                let bytes = host.object(from, length)
                if bytes != null and load(u64, length) == 175 and host.fetch(bytes + 143) == 0 {
                  tick = load(u64, bytes + 55)
                  found = true
                  break
                }
              }
              say(host, "refused ", entry, 0)
            }
            if not found {
              say(host, "stopped ", entry, 0)
              return
            }
          }
          say(host, "plays   ", entry, tick)
          let body = stack(176)
          let snapshot = stack(40)
          let name = stack(32)
          let wanted = stack(8)
          let tag: ptr = "puck.checkpoint.v2"
          for j in 0..175 { store(u8, body + j, 0) }
          for j in 0..18 { store(u8, body + j, load(u8, tag + j)) }
          copy(body + 19, entry + 32)
          copy(snapshot, entry + 32)
          store(u64, body + 55, wrap(tick + 1))
          store(u64, snapshot + 32, wrap(tick + 1))
          store(u32, wanted, 1)
          if host.save(body, from, snapshot, 40, wanted, name) == 0 {
            copy(from, name)
            say(host, "kept    ", entry, wrap(tick + 1))
          }
          store(u64, body + 55, wrap(tick + 2))
          store(u64, snapshot + 32, wrap(tick + 2))
          if host.store(snapshot, 40, body + 143) == 0 and host.store(body, 175, name) == 0 and host.checkpoint(entry + 32, from, name) == 0 { say(host, "kept    ", entry, wrap(tick + 2)) }
        }
        """;

    sealed class InstallLife(int seed, SortedDictionary<string, int> happened) {
        internal static readonly string[] Steps = ["launched", "launched offline", "a release", "a release", "a fault", "a fault", "a fault", "a start that fails", "a save damaged", "two saves away", "a stub damaged", "the record damaged", "held", "two copies", "two copies", "worlds that are not free",
            "another copy in a download", "installed again", "a wrong clock", "an older head", "a release in a download", "a signer expired"];
        /// <summary>What a disk or a kill must have done to some run, by what the run itself left behind.</summary>
        internal static readonly string[] Seen = ["an install cut short", "(killed)", "(refused by its disk)", "(a start cut short)", "(a trial rolled back)"];

        sealed record Version(char Stub, bool Good, string[] Families);
        sealed class World {
            public string? Id;
            /// <summary>The ticks it was said to be kept at, the newest last; and whether a run that was cut short may have kept one more.</summary>
            public List<ulong> Ticks = [0];
            public bool More, Broken;
        }
        /// <summary>What a node said of a world; of one that it plays, also the ticks it was then kept at.</summary>
        sealed record Line(string Verb, string Id, ulong Tick, string Family) {
            public List<ulong> Kept { get; } = [];
        }

        readonly Random random = new(seed);
        readonly List<Version> versions = [new('-', true, [])];
        readonly SortedDictionary<string, World> worlds = new(StringComparer.Ordinal) { ["farm"] = new(), ["slice"] = new(), ["town"] = new() };
        readonly HashSet<string> damaged = [];
        /// <summary>The release that runs, the newest one published, and those between that a launch cut short may have left to be tried.</summary>
        int runs = 1, head;
        readonly HashSet<int> between = [];
        /// <summary>Whether the newest was tried and did not hold; whether its one trial may have been cut short; whether it may be in place already; and whether a start of it was cut short, which costs it nothing the first time.</summary>
        bool spent, doubt, may, cut;
        /// <summary>How often the newest, if it is bad, has run; and how many launches since it came were cut short, each of which may have it tried once more.</summary>
        int ill, cuts;
        readonly List<Manifest> heads = [];
        TestChannel channel = null!, gone = null!;
        string store = "", told = "";

        static readonly Certificate Expired = Signatures.Sign(Releases.Cert with { NotAfter = 1000 }, Releases.RootSecret);
        static (string Hex, byte[] Bytes) Stub(char letter) => letter == 'a' ? Faulty.Value.A : Faulty.Value.B;
        void Happened(string what) {
            lock (happened) {
                happened[what] = happened.GetValueOrDefault(what) + 1;
            }
        }

        public async Task Live(int steps) {
            await using var first = channel = new TestChannel();
            await using var second = gone = new TestChannel();                  // it answers 404 to everything, and at once
            store = Path.Combine(Fresh($"life-{seed}"), "store");
            Publish();
            await Install();
            for (var i = 0; i < steps; i++) {
                var what = Steps[i < Steps.Length && seed % 2 == 0 ? i : random.Next(Steps.Length)];
                told = $"seed {seed}, step {i}, {what}";
                Happened(what);
                await Take(what);
            }
            told = $"seed {seed}, after all";
            await Launch();
        }

        /// <summary>A release after the one before: the other stub or the same, and any of the three worlds' families. One with the other stub may be bad: its node never calls itself healthy.</summary>
        void Publish(bool trial = false, bool expires = false) {
            if (head > runs && !spent && (may || doubt)) {
                between.Add(head);
            }
            var before = head == 0 ? "ab"[random.Next(2)] : versions[runs].Stub;
            var stub = !trial && random.Next(3) == 0 ? before : before == 'a' ? 'b' : 'a';
            var good = trial || head == 0 || stub == before || doubt || may || random.Next(4) > 0;
            var families = worlds.Keys.Where(_ => random.Next(2) == 0).DefaultIfEmpty("slice").ToArray();
            versions.Add(new(stub, good, families));
            var k = ++head;
            (spent, doubt, may, cut, ill, cuts) = (false, false, false, false, 0, 0);
            // A bad one ends as well as it can, or as a program that could not be started seems to.
            heads.Add(channel.Release(k, Stub(stub).Bytes, good
                ? $"  host.ready()\n  let n = load(u32, boot + 88)\n  for i in 0..n bound 48 {{ play(host, boot + 96 + u64(i) * 168, boot + 96 + u64(n) * 168 + u64(i) * 64) }}\n  host.log(\"release {k}\", {$"release {k}".Length})\n  return 0"
                : $"  host.log(\"bad {k}\", {$"bad {k}".Length})\n  return {(random.Next(2) == 0 ? "0" : Windows ? "0xFFFFFFFF" : "127")}",
                worlds: [.. families.Select(f => (f, OneWorld[0].Plan))], globals: Player, cert: expires ? Expired : null));
        }

        /// <summary>The first install, cut short at any step and started again until it is done.</summary>
        async Task Install() {
            for (var cut = 0; ; cut++) {
                var fault = cut < 4 ? $"{(random.Next(2) == 0 ? 's' : Stub(versions[1].Stub) == Stub('a') ? 'a' : 'b')}{"khfd"[random.Next(4)]}{random.Next(1, 40)}" : "none";
                told = $"seed {seed}, installed under {fault}";
                var ran = await RunFaulty(fault, "install", store, channel.At, "test", Stub(versions[1].Stub).Hex);
                if (!ran.Output.Contains("FAULT at ", StringComparison.Ordinal)) {
                    Assert.Equal(0, ran.Exit, $"{told}: {ran.Output}");
                    return;
                }
                Happened("an install cut short");
            }
        }

        async Task Take(string what) {
            switch (what) {
                case "launched":
                    await Launch();
                    break;
                case "launched offline":
                    await Launch(online: false);
                    break;
                case "a release":
                    Publish();
                    await Launch(online: random.Next(4) > 0);
                    break;
                case "a signer expired":                         // since it signed a release that this install skips
                    Publish(expires: true);
                    Publish();
                    await Launch();
                    break;
                case "a fault":
                    if (random.Next(2) == 0) {
                        Publish();
                    }
                    var who = "sab"[random.Next(3)];
                    await Launch($"{who}{(random.Next(6) == 0 && who != 's' ? $"w{random.Next(1, 5)}" : $"{"khfd"[random.Next(4)]}{1 + (int)(70 * Math.Pow(random.NextDouble(), 2))}")}");
                    break;
                case "a start that fails":
                    await Launch();
                    Publish(trial: true);
                    await Launch($"s{"xq"[random.Next(2)]}2");              // the first start is the active stub's, which stages the trial
                    if (random.Next(2) == 0) {
                        await Launch($"s{"xq"[random.Next(2)]}1");
                    }
                    await Launch();
                    break;
                case "a save damaged":
                    if (Known(w => w.Ticks.Count > 1 && w.Ticks[^2] > 0 && !w.More && !w.Broken) is { } one) {
                        var (checkpoint, snapshot) = SaveOf(one, one.Ticks[^1]);
                        var path = random.Next(2) == 0 ? checkpoint : snapshot;
                        damaged.Add(Path.GetFileName(path));
                        if (random.Next(2) == 0) {
                            File.Delete(path);
                        } else {
                            File.WriteAllBytes(path, File.ReadAllBytes(path)[..^1]);
                        }
                        one.Broken = true;
                    }
                    await Launch(online: random.Next(2) == 0);
                    break;
                case "two saves away" when Known(w => !w.More && !w.Broken) is { } both: {
                    var away = both.Ticks.TakeLast(2).Where(t => t > 0).Select(t => SaveOf(both, t).Checkpoint).ToArray();
                    foreach (var path in away) {
                        File.Move(path, path + ".away");
                    }
                    await Launch(stopped: both);
                    foreach (var path in away) {
                        File.Move(path + ".away", path);
                    }
                    break;
                }
                case "a stub damaged": {
                    var path = StubFile(store, Stub(versions[runs].Stub).Hex);
                    if (random.Next(2) == 0) {
                        File.Delete(path);
                    } else {
                        File.WriteAllBytes(path, File.ReadAllBytes(path)[..^1]);
                    }
                    await Launch(online: random.Next(2) == 0);
                    break;
                }
                case "the record damaged":
                    await RecordDamaged();
                    break;
                case "held" when OperatingSystem.IsWindows(): {
                    var save = random.Next(2) == 0 ? Known(w => !w.More && !w.Broken) : null;
                    using (new FileStream(save is null ? Path.Combine(store, "install") : SaveOf(save, save.Ticks[^1]).Checkpoint, FileMode.Open, FileAccess.Read, random.Next(2) == 0 ? FileShare.None : FileShare.Read)) {
                        await Launch("none", disturbed: true);
                    }
                    break;
                }
                case "two copies": {
                    if (random.Next(2) == 0) {
                        Publish();
                    }
                    var both = await Task.WhenAll(RunFaulty("none", store, channel.At), RunFaulty("none", store, channel.At));
                    foreach (var ran in both) {
                        Assert.True(ran.Exit is 0 or 3, $"{told}: a copy ends well; exit {ran.Exit}: {ran.Output}");
                        Runs(ran, online: true, disturbed: true, harmless: true);        // neither takes the other's trial from it
                    }
                    var output = string.Join("\n--\n", both.Select(r => r.Output));
                    Plays(both.SelectMany(Lines).ToList(), disturbed: true, output);
                    Assert.True(both.SelectMany(Lines).All(l => l.Verb != "plays" || l.Kept.Count == 2), $"{told}: each copy keeps what it plays; {output}");
                    break;
                }
                case "worlds that are not free": {
                    var all = random.Next(2) == 0;                          // a trial that finds no world free costs nothing
                    if (all) {
                        await Launch();
                        Publish(trial: true);
                    }
                    var theirs = worlds.Values.Where(w => w.Id is not null && (all || random.Next(3) > 0)).ToList();
                    var holders = theirs.Select(w => new FileStream(Path.Combine(store, "worlds", w.Id!), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)).ToList();
                    var ran = await RunFaulty("none", store, channel.At);
                    var none = ran.Exit == 3;
                    holders.ForEach(h => h.Dispose());
                    Assert.True(Lines(ran).All(l => theirs.All(w => w.Id != l.Id)), $"{told}: what another copy runs is not played; {ran.Output}");
                    Assert.True(ran.Exit == 0 || (ran.Exit == 3 && Lines(ran).Count == 0), $"{told}: exit {ran.Exit}: {ran.Output}");
                    Judge(ran, online: true, disturbed: true, null, harmless: none);
                    if (none) {
                        await Launch();
                    }
                    break;
                }
                case "another copy in a download": {
                    Publish();
                    Ran? other = null;
                    var asked = 0;
                    channel.Requested = path => {
                        if (path.StartsWith("/o/", StringComparison.Ordinal) && Interlocked.Exchange(ref asked, 1) == 0) {
                            other = RunFaulty("none", store, channel.At).GetAwaiter().GetResult();
                        }
                    };
                    var ran = await RunFaulty("none", store, channel.At);
                    channel.Requested = null;
                    if (other is not null) {
                        told += ", the other copy";
                        Judge(other, online: true, disturbed: false, null, alone: false);
                    }
                    Judge(ran, online: true, disturbed: false, null);
                    break;
                }
                case "installed again":
                    await RunFaulty("none", "install", store, channel.At, "test", Stub(versions[1].Stub).Hex);
                    await Launch(online: random.Next(2) == 0);
                    break;
                case "a wrong clock":
                    var past = random.Next(2) == 0;
                    await Launch(past ? "*c1" : "*c4102444800", online: past);           // in 2100 no certificate is valid, so no head is taken
                    break;
                case "a release in a download": {
                    Publish();
                    var asked = 0;
                    channel.Requested = path => {
                        if (path.StartsWith("/o/", StringComparison.Ordinal) && Interlocked.Exchange(ref asked, 1) == 0) {
                            may = true;                  // this launch has taken the one before
                            Publish();
                        }
                    };
                    var ran = await RunFaulty("none", store, channel.At);
                    channel.Requested = null;
                    Judge(ran, online: true, disturbed: false, null);
                    break;
                }
                case "an older head":
                    channel.Head = heads[random.Next(heads.Count)];
                    await Launch(online: channel.Head == heads[^1]);
                    channel.Head = heads[^1];
                    break;
                default:
                    await Launch();
                    break;
            }
        }

        World? Known(Func<World, bool> which) => worlds.Values.Where(w => w.Id is not null && w.Ticks[^1] > 0 && which(w)).OrderBy(_ => random.Next()).FirstOrDefault();

        /// <summary>Where a world's save of that tick lies, found by what is in it.</summary>
        (string Checkpoint, string Snapshot) SaveOf(World w, ulong tick) {
            var objects = Path.Combine(store, "objects");
            var found = Directory.GetFiles(objects).Where(f => new FileInfo(f).Length == Checkpoint.Size).Select(f => (Path: f, Save: Checkpoint.Decode(File.ReadAllBytes(f)))).Single(c => Hex(c.Save.World) == w.Id && c.Save.Tick == tick);
            return (found.Path, Path.Combine(objects, Hex(found.Save.Snapshot)));
        }

        /// <summary>What says where the worlds are is damaged or gone. A launch goes on all the same, or it runs nothing, changes nothing and says so, and the player puts a copy back.</summary>
        async Task RecordDamaged() {
            var files = Directory.GetFiles(store, "install*");
            var path = files[random.Next(files.Length)];
            var bytes = File.ReadAllBytes(path);
            if (random.Next(6) == 0) {
                File.Delete(path);
            } else {
                var changed = (byte[])bytes.Clone();
                changed[random.Next(changed.Length)] ^= (byte)(1 << (random.Next(4) == 0 ? random.Next(8) : 0));      // the lowest bit makes a digit another
                File.WriteAllBytes(path, random.Next(3) > 0 ? changed : bytes[..random.Next(bytes.Length)]);
            }
            var ran = await RunFaulty("none", store, channel.At);
            if (ran.Exit == 0) {
                Judge(ran, online: true, disturbed: false, null);
                return;
            }
            Assert.True(ran.Exit == 1 && ran.Output.StartsWith("refused", StringComparison.Ordinal) && Lines(ran).Count == 0, $"{told}: it says why it runs nothing; exit {ran.Exit}: {ran.Output}");
            File.WriteAllBytes(path, bytes);
        }

        async Task Launch(string fault = "none", bool online = true, bool disturbed = false, World? stopped = null) {
            var ran = await RunFaulty(fault, store, online || fault != "none" ? channel.At : gone.At);
            var special = fault.Length > 1 && fault[1] is 'x' or 'q' or 'w';
            var hit = ran.Output.Contains("FAULT at ", StringComparison.Ordinal);
            told += $", under {fault}{(online ? "" : " offline")}";
            // A fault in the stub that runs the release before costs the newest one nothing; one in the selector or in the trial may cost its trial.
            var harmless = (hit && fault[0] == versions[runs].Stub) || (special && (fault[1] == 'x' || (fault[1] == 'q' && !cut)));
            cut |= special && fault[1] == 'q';
            Judge(ran, online, disturbed || hit || special, stopped, harmless);
            if ((hit && fault[1] is 'f' or 'd') || (special && fault[1] == 'w')) {
                Assert.True(ran.Output.Split('\n').Any(l => l.StartsWith("release ", StringComparison.Ordinal)), $"{told}: a disk that refuses keeps no release from running; exit {ran.Exit}: {ran.Output}");
            }
        }

        void Judge(Ran ran, bool online, bool disturbed, World? stopped, bool harmless = false, bool alone = true) {
            foreach (var (what, seen) in new[] { ("(killed)", ran.Output.Contains("FAULT at ", StringComparison.Ordinal) && ran.Exit == 77), ("(refused by its disk)", ran.Output.Contains(Windows ? "OS error 112" : "OS error 28", StringComparison.Ordinal)),
                ("(a start cut short)", cut && disturbed && ran.Exit == 77), ("(a trial rolled back)", ran.Output.Contains("rolled back the trial", StringComparison.Ordinal)) }) {
                if (seen) {
                    Happened(what);
                }
            }
            if (!disturbed) {
                Assert.Equal(0, ran.Exit, $"{told}: {ran.Output}");
                Assert.True(!online || !ran.Output.Split('\n').Any(l => l.StartsWith("refused", StringComparison.Ordinal) && Lines(ran).All(n => !l.Contains(n.Id, StringComparison.Ordinal))), $"{told}: nothing is refused; {ran.Output}");
            }
            Runs(ran, online, disturbed, harmless);
            Plays(Lines(ran), disturbed, ran.Output, stopped);
            if (disturbed) {
                return;
            }
            Assert.Equal("", !alone ? "" : string.Join(' ', Directory.GetFiles(Path.Combine(store, "tmp")).Select(Path.GetFileName)), $"{told}: files left in tmp; {ran.Output}");
            damaged.RemoveWhere(n => File.Exists(Path.Combine(store, "objects", n)) && Hex(Digest.Of(File.ReadAllBytes(Path.Combine(store, "objects", n)))) == n);
            foreach (var file in Directory.GetFiles(Path.Combine(store, "objects")).Where(f => !f.EndsWith(".away", StringComparison.Ordinal) && !damaged.Contains(Path.GetFileName(f)))) {
                Assert.Equal(Path.GetFileName(file), Hex(Digest.Of(File.ReadAllBytes(file))), $"{told}: an object's bytes hash to its name");
            }
        }

        /// <summary>The release that ran, by its own line, against those the steps allow.</summary>
        void Runs(Ran ran, bool online, bool disturbed, bool harmless = false) {
            var line = ran.Output.Split('\n').LastOrDefault(l => l.StartsWith("release ", StringComparison.Ordinal));
            ill += ran.Output.Split('\n').Count(l => l == $"bad {head}");
            cuts += disturbed && !harmless ? 1 : 0;
            Assert.True(ill <= 1 + cuts, $"{told}: release {head}, which does not hold, was tried {ill} times; {ran.Output}");
            var ended = line is null ? 0 : int.Parse(line.AsSpan(8), System.Globalization.CultureInfo.InvariantCulture);
            var update = head > runs && !spent;
            var expected = update && versions[head].Good ? head : runs;
            var allowed = new HashSet<int>(between) { runs };
            if (update && versions[head].Good && (online || may || doubt)) {
                allowed.Add(head);
            }
            if (disturbed) {
                Assert.True(line is null || allowed.Contains(ended), $"{told}: release {ended} runs, not one of {string.Join(", ", allowed)}; {ran.Output}");
                if (update && online) {
                    may = true;
                    doubt |= (!harmless || between.Count > 0) && versions[head].Stub != versions[runs].Stub;
                }
                return;
            }
            Assert.True(between.Count == 0 && !doubt && (online || !may) ? ended == (online ? expected : runs) : allowed.Contains(ended),
                $"{told}: release {ended} runs; {runs} ran before, {head} is the newest{(doubt ? ", its trial perhaps cut short" : "")}{(spent ? ", tried" : "")}; {ran.Output}");
            if (ended != runs) {
                runs = ended;
                (doubt, may) = (ended != head && doubt, ended != head && may);
                between.Clear();
            } else if (online) {
                spent |= update && between.Count == 0;
                doubt = may = false;
                between.Clear();
            }
        }

        static List<Line> Lines(Ran ran) {
            var lines = new List<Line>();
            foreach (var line in ran.Output.Split('\n').Where(l => l.Length > 85 && l[8] == ' ' && l[73] == ' ' && l[..8].TrimEnd() is "plays" or "kept" or "busy" or "refused" or "stopped")
            .Select(l => new Line(l[..8].TrimEnd(), l[9..73], ulong.Parse(l.AsSpan(74, 10), System.Globalization.CultureInfo.InvariantCulture), l[85..]))) {
                if (line.Verb == "kept") {
                    lines.Last(l => l.Verb == "plays" && l.Id == line.Id).Kept.Add(line.Tick);
                } else {
                    lines.Add(line);
                }
            }
            return lines;
        }

        /// <summary>Every world that was played: the one it always was, from where it was kept.</summary>
        void Plays(List<Line> lines, bool disturbed, string output, World? stopped = null) {
            foreach (var (family, w) in worlds) {
                var mine = lines.Where(l => l.Family == family).ToList();
                foreach (var id in mine.Select(l => l.Id).Distinct()) {
                    Assert.Equal(w.Id ??= id, id, $"{told}: the world of {family} is the one it was; {output}");
                }
                Assert.True(mine.Count == 0 || w == stopped || disturbed || w.Broken == (mine[0].Verb == "refused"), $"{told}: a save of {family} is refused if it is damaged, and only then; {output}");
                if (w == stopped) {
                    Assert.True(mine.All(l => l.Verb is "refused" or "stopped"), $"{told}: {family} does not start without its saves; {output}");
                    continue;
                }
                // Two copies at once may each have played it, one after the other, and so may a trial and then the stub before it.
                foreach (var play in mine.Where(l => l.Verb == "plays").OrderBy(l => l.Tick)) {
                    var last = w.Ticks[^1];
                    var from = play.Tick;
                    Assert.True(w.Broken ? from == w.Ticks[^2] : from == last || (w.More && from > last && from <= last + 2), $"{told}: {family} goes on from {from}, and was kept at {string.Join(", ", w.Ticks.TakeLast(3))}{(w.More ? " or later" : "")}; {output}");
                    w.Ticks.RemoveAll(t => t > from);
                    if (w.Ticks[^1] != from) {
                        w.Ticks.Add(from);
                    }
                    w.Ticks.AddRange(play.Kept);
                    (w.Broken, w.More) = (false, play.Kept.Count < 2);
                }
                if (!disturbed) {
                    Assert.Equal(versions[runs].Families.Contains(family), mine.Any(l => l.Verb == "plays"), $"{told}: release {runs} plays {family} if it has it; {output}");
                    Assert.True(mine.Count == 0 || !w.More, $"{told}: {family} is kept twice; {output}");
                }
            }
        }
    }
}
