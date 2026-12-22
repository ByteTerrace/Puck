using System.Buffers.Binary;
using Puck.Formats;

namespace Puck.Compiler;

internal static partial class Why {
    sealed partial class History {
        // Like src/node/inputs.puck, neutralize seats and last tick's replies, but keep port
        // samples until a different world is bound. Label only evidence in the recording.
        void Input(TickInput input) {
            var plan = world.Plan;
            void Clear(int at, int size, string why) {
                Memory.AsSpan(at, size).Clear();
                External(at, size, why);
            }
            foreach (var seat in plan.Seats)
                Clear((int)seat.Offset, world.Layout(seat.Layout).Size, $"no command for {seat.Key}");
            foreach (var ask in plan.Asks) {
                int size = world.Layout(ask.Answer).Size;
                for (int i = 0; i < ask.Places; i++)
                    Clear(Place(ask, i) + (int)ask.AnswerAt, size, $"no answer on {ask.Key}[{i}]");
            }

            foreach (var route in input.Routes) {
                if (route.Port >= plan.Ports.Count) {
                    var ask = plan.Asks[route.Port - plan.Ports.Count];
                    route.World.Bytes.CopyTo(Memory.AsSpan((int)ask.Offset));
                    External((int)ask.Offset, 32, $"route to {ask.Source}");
                } else {
                    var port = plan.Ports[route.Port];
                    int at = (int)port.Offset;
                    if (Memory.AsSpan(at, 32).SequenceEqual(route.World.Bytes)) continue;
                    Clear(at, Tag(port) + world.Layout(port.Layout).Align + (int)port.Size - at, $"changed route to {port.Source}");
                    route.World.Bytes.CopyTo(Memory.AsSpan(at));
                }
            }

            foreach (var player in input.Players) {
                var seat = plan.Seats[player.Seat];
                Sits(seat, player.Place, player.Player);
                External((int)(seat.Players + 8 * player.Place), 8, $"who has place {player.Place} of {seat.Key}");
            }
            foreach (var command in input.Commands) {
                var seat = plan.Seats[command.Seat];
                command.Bytes.CopyTo(Memory, (int)seat.Offset);
                External((int)seat.Offset, command.Bytes.Length, $"command for {seat.Key}");
            }
            foreach (var sample in input.Samples) {
                var port = plan.Ports[sample.Port];
                int tag = Tag(port), payload = tag + world.Layout(port.Layout).Align;
                int sender = (int)port.Offset + 32;
                BinaryPrimitives.WriteUInt64LittleEndian(Memory.AsSpan(sender), sample.SenderTick);
                Memory[tag] = 1;
                sample.Bytes.CopyTo(Memory, payload);
                External(sender, payload + sample.Bytes.Length - sender, $"sample from {port.Source} at sender tick {sample.SenderTick}", peer: true);
            }
            foreach (var joined in input.Joins) {
                var answer = plan.Answers[joined.Answer];
                var row = Row(answer, joined.Asker);
                if (Memory.AsSpan(row, 32).IndexOfAnyExcept((byte)0) >= 0) continue;
                joined.World.Bytes.CopyTo(Memory.AsSpan(row));
                BinaryPrimitives.WriteUInt32LittleEndian(Memory.AsSpan(row + (int)Answer.PlaceAt), joined.Place);
                External(row, (int)Answer.AnswerFrom, $"new asker {joined.Asker} from {joined.World}");
            }
            foreach (var reply in input.Replies) {
                var ask = plan.Asks[reply.Ask];
                var record = Place(ask, (int)reply.Place);
                var waiting = record + (int)Ask.WaitsAt;
                if (Memory[waiting] == 0 || BinaryPrimitives.ReadUInt64LittleEndian(Memory.AsSpan(record)) != reply.Number) continue;
                Memory[waiting] = 0;
                BinaryPrimitives.WriteUInt64LittleEndian(Memory.AsSpan(record + (int)Ask.AnsweredAt), reply.Number);
                int at = record + (int)ask.AnswerAt;
                reply.Bytes.CopyTo(Memory, at);
                string origin = $"answer from {ask.Source} to {ask.Key}[{reply.Place}] asked at tick {reply.Number}";
                External(record + (int)Ask.AnsweredAt, waiting + 1 - record - (int)Ask.AnsweredAt, origin, peer: true);
                External(at, reply.Bytes.Length, origin, peer: true);
            }
        }

        void Sits(Seat seat, uint place, ulong player) => BinaryPrimitives.WriteUInt64LittleEndian(Memory.AsSpan((int)(seat.Players + 8 * place)), player);
        static int Place(Ask ask, int i) => (int)(ask.Offset + Ask.RecordAt + ask.Stride * i);
        static int Row(Answer answer, uint i) => (int)(answer.Offset + answer.Stride * i);
        int Tag(Port port) => (int)port.Offset + Measure.Round(40, world.Layout(port.Layout).Align);

        void External(int offset, int size, string text, bool peer = false) {
            Written(CallRecords.Begins + offset, size);
            if (slice == null) return;
            var source = new Cause($"{text}, received at tick {now}", []) { FromPeer = peer };
            for (var k = 0; k < size; k++) slice.Writes[CallRecords.Begins + offset + k] = source;
        }

        // Decisions are after begin and before tick. Repeating a question reuses its earlier decision.
        void Decide(IReadOnlyList<CallRecords.Step> steps) {
            foreach (var q in InputOf(now)!.Questions) {
                var answer = world.Plan.Answers[q.Answer];
                int row = Row(answer, q.Asker);
                var decided = Memory.AsSpan(row + (int)Answer.DecidedAt);
                var last = BinaryPrimitives.ReadUInt64LittleEndian(decided);
                var again = last == q.Number && answer.AnswerAt < answer.Stride && Memory[row + answer.AnswerAt] == 0;
                if (last >= q.Number && !again || Memory.AsSpan(row, 32).IndexOfAnyExcept((byte)0) < 0 || Running(answer).Any()) continue;
                BinaryPrimitives.WriteUInt64LittleEndian(decided, q.Number);
                if (answer.Later) Memory[row + Answer.RunsAt] = 1;
                var block = world.Plan.Blocks[(int)answer.Block];
                var step = steps.Single(s => s.Block == block);
                var name = world.Made[block.Key].Roots[(int)answer.Ordinal];
                int room = Memory.Length - q.Bytes.Length;
                q.Bytes.CopyTo(Memory, room);
                if (slice is not null) {
                    Enter(step, name);
                    var sender = Convert.ToHexStringLower(Memory.AsSpan(row, 32));
                    var origin = new Cause($"question from world {sender} at tick {q.Number}, decided at tick {now}", []) { FromPeer = true };
                    for (int i = 0; i < q.Bytes.Length; i++) slice.Writes[CallRecords.Begins + room + i] = origin;
                }
                step.Run.Steps = 1_000_000_000;
                step.Run.Call(name, [[step.Self], [CallRecords.Begins + room], [CallRecords.Begins + row + answer.AnswerAt], [q.Asker]]);
                if (q.Player != 0 && world.Plan.Seats.FirstOrDefault(s => s.From == q.Answer) is { } seat && Memory[row + answer.AnswerAt + seat.Taken] != 0) Sits(seat, q.Asker, q.Player);
            }
        }

        // The rows whose question a script works on: one at most.
        IEnumerable<uint> Running(Answer answer) => !answer.Later ? [] : Enumerable.Range(0, (int)answer.Askers).Select(i => (uint)i).Where(i => Memory[Row(answer, i) + Answer.RunsAt] != 0);

        // After the ticks a script that has returned gives its answer to the one who asked.
        void Answered(IReadOnlyList<CallRecords.Step> steps) {
            foreach (var answer in world.Plan.Answers) {
                foreach (var i in Running(answer).ToList()) {
                    var block = world.Plan.Blocks[(int)answer.Block];
                    var step = steps.Single(s => s.Block == block);
                    var (row, name) = (Row(answer, i), world.Made[block.Key].Roots[(int)answer.Ordinal]);
                    if (slice is not null) Enter(step, name);
                    step.Run.Steps = 1_000_000_000;
                    var runs = step.Run.Call(name, [[step.Self], [0], [CallRecords.Begins + row + answer.AnswerAt], [i]]);
                    Memory[row + Answer.RunsAt] = (byte)runs[0][0];
                    var decided = Memory.AsSpan(row + (int)Answer.DecidedAt);
                    if (runs[0][0] == 0 && Memory[row + answer.AnswerAt] == 0) BinaryPrimitives.WriteUInt64LittleEndian(decided, BinaryPrimitives.ReadUInt64LittleEndian(decided) - 1);
                }
            }
        }
    }
}
