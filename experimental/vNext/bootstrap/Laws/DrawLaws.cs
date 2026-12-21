using System.Buffers.Binary;
using System.Numerics;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

// Random draws (spec/arithmetic.md §4) on a real node in virtual time, held to the words computed here.
public static unsafe partial class NodeLaws {
    const string Dice = """
        module Dice
        random sea
        random land timeless
        random spray from foam
        random pond
        state {
          first: u32 = 0
          words: [u32; 4] = 0
          kept: [u32; 2] = 0
          pairs: [u32; 4] = 0
          ticks: u64 = 0
        }
        begin { first = next(spray) }
        tick {
          ticks = wrap(ticks + 1)
          for k in 0..4 { words[k] = next(sea) }
          kept[0] = draw(land, 0)
          kept[1] = draw(land, ticks)
          for k in 0..2 {
            pairs[2 * k] = draw(pond, 4 * k + 3)
            pairs[2 * k + 1] = draw(pond, 4 * k)
          }
        }

        world throw {
          rate 60
          near: Dice()
          far: Dice()
          budget { cpu 64 KiB, gpu 1 MiB }
        }

        """;

    // Plays two instances of one module for two seconds and records the run. Each instance's words at the last checkpoint must be the
    // words of spec/arithmetic.md §4 for its world, key, source, block and tick, those of the PIR interpreter run alone, and those of a
    // replay of the recording, which must reach the same checkpoint.
    public static void Draws() {
        var session = new Session();
        using var store = new StoreDirectory();
        var c = session.Compile([new Source("throw.puck", Dice)], true);
        Assert.True(c.Succeeded, $"the dice world failed to compose:\n{string.Join('\n', c.Diagnostics)}");
        store.Put(c.Products);
        var world = c.Worlds.Single();
        session.Accept(world);
        var of = new Identity(Release, default, world.World, new string('3', 32));
        new InstallRecord { Active = Digest.Of("the active stub"u8), Manifest = Release, Sequence = 1, Worlds = new[] { new InstallRecord.World(of) } }.Write(store.Path);
        const ulong stop = 120;
        using (var host = new NodeHost(Product, MappedModules.Headless.Value.Node.Products, store: store)) {
            host.Between = () => { if (host.Number("worlds[0]/tick") >= stop) host.Quit(); };
            host.Start(Boot(new BootWorld(of, world.Plan.Hash, default)) with { Record = true });
            Assert.Equal(0u, host.Finish(), "dice node exit code");
            var tape = Digest.Parse(host.Log.Single(l => l.Contains(": recorded ", StringComparison.Ordinal)).Split(' ')[^1], "LAW", "dice recording");
            var saved = InstallRecord.Of(store.Path).Worlds.Single().Newer;
            var at = Checkpoint.Decode(store.Get(saved));
            Assert.True(at.Tick >= stop, $"dice checkpoint tick {at.Tick} precedes stop tick {stop}");
            var arena = PlaySnapshot.Arena(at, store.Get(at.Snapshot));
            var module = new Session().Compile([new Source("throw.puck", Dice)], false).Modules["Dice"].Pir!;
            var seen = new List<uint>();
            foreach (var block in world.Plan.Blocks.Skip(1)) {
                var layout = world.Layouts[block.Layout];
                var mine = arena.Slice((int)block.Offset, (int)block.Size);
                uint U32(ReadOnlySpan<byte> b, string path, int k = 0) => BinaryPrimitives.ReadUInt32LittleEndian(b[(layout.Locate(path).Offset + 4 * k)..]);
                var instance = Philox.Instance(of.World.Bytes, block.Key);
                Assert.Equal(at.Tick, BinaryPrimitives.ReadUInt64LittleEndian(mine[layout.Locate("ticks").Offset..]), $"{block.Key}: ticks");
                Assert.Equal(Philox.Draw(instance, Philox.Source("foam", "begin"), false, 1, 0), U32(mine, "first"), $"{block.Key}: `begin` draws from `spray` by its oldest name at tick 1");
                for (var k = 0; k < 4; k++) {
                    Assert.Equal(Philox.Draw(instance, Philox.Source("sea", "tick"), false, at.Tick, (ulong)k), U32(mine, "words", k), $"{block.Key}: word {k} of `sea` at tick {at.Tick}");
                }
                Assert.Equal(Philox.Draw(instance, Philox.Source("land", ""), true, 0, 0), U32(mine, "kept"), $"{block.Key}: timeless word 0");
                Assert.Equal(Philox.Draw(instance, Philox.Source("land", ""), true, 0, at.Tick), U32(mine, "kept", 1), $"{block.Key}: timeless word {at.Tick}");
                for (var k = 0; k < 2; k++) {
                    Assert.Equal(Philox.Draw(instance, Philox.Source("pond", "tick"), false, at.Tick, (ulong)(4 * k + 3)), U32(mine, "pairs", 2 * k), $"{block.Key}: `pond` word {4 * k + 3}");
                    Assert.Equal(Philox.Draw(instance, Philox.Source("pond", "tick"), false, at.Tick, (ulong)(4 * k)), U32(mine, "pairs", 2 * k + 1), $"{block.Key}: `pond` word {4 * k}");
                }
                seen.Add(U32(mine, "words"));

                // The PIR interpreter, given the same TickEnv, plays the same ticks to the same bytes.
                var room = (int)(block.Size + 7) / 8 * 8;
                var memory = new byte[room + 40];
                world.Layouts[block.Layout].Defaults.CopyTo(memory, 0);
                var play = new Pir.Interpreter(module, memory);
                for (ulong t = 1; t <= at.Tick; t++) {
                    TickEnv(memory.AsSpan(room), of.World, block.Key, t);
                    if (t == 1) play.Call("begin", [0], [room]);
                    play.Call("tick", [0], [room]);
                }
                Assert.True(memory.AsSpan(0, (int)block.Size).SequenceEqual(mine), $"{block.Key}: the node's bytes differ from the PIR interpreter's after {at.Tick} ticks");
            }
            Assert.True(seen.Distinct().Count() == seen.Count, "two instances drew the same first word");

            using var replay = new NodeHost(Product, MappedModules.Headless.Value.Node.Products, store: store);
            replay.Between = () => { if (replay.Number("worlds[0]/state") == 3) replay.Quit(); };
            replay.Start(Boot(new BootWorld(of, world.Plan.Hash, tape)));
            Assert.Equal(0u, replay.Finish(), "dice replay node exit code");
            var end = $"checkpoint {InstallRecord.Of(store.Path).Worlds.Single().Newer} after tick {at.Tick}";
            Assert.True(replay.Log.Any(l => l.EndsWith(end, StringComparison.Ordinal)), $"the dice replay did not reach checkpoint {saved} after tick {at.Tick}");
            Console.WriteLine($"random/replay: {world.Plan.Blocks.Count - 1} instances, {at.Tick} ticks, state {at.State}, replayed");
        }
    }

    // Writes a TickEnv without inputs for one instance at one tick (spec/abi.md §1).
    internal static void TickEnv(Span<byte> env, Digest world, string instance, ulong tick) {
        env[..40].Clear();
        BinaryPrimitives.WriteUInt64LittleEndian(env, tick);
        var (d0, d1, d2) = Philox.Instance(world.Bytes, instance);
        BinaryPrimitives.WriteUInt32LittleEndian(env[16..], d0);
        BinaryPrimitives.WriteUInt32LittleEndian(env[20..], d1);
        BinaryPrimitives.WriteUInt32LittleEndian(env[24..], d2);
    }
}
