using Puck.Formats;

namespace Puck.Laws;

/// <summary>Writes a plan that no composer makes, for the laws that give the node and the launcher a wrong one or a small one.</summary>
static class PlanText {
    /// <summary>Returns the plan as its reader has it, with the digests that go with its text.</summary>
    public static Plan Read(this Plan plan) => Plan.Decode(plan.Encode());

    public static byte[] Encode(this Plan plan) {
        var sim = SimSection(plan);
        var present = PresentSection(plan);
        var budget = BudgetSection(plan);
        return new ByteWriter().Bytes(Plan.Magic).U32((uint)plan.Kind).U32((uint)plan.Os).U32(sim.Length).U32(present.Length).U32(budget.Length).U32(0)
            .Bytes(sim).Bytes(present).Bytes(budget).ToArray();
    }

    static byte[] SimSection(Plan plan) {
        var w = new ByteWriter().Str(plan.Family).U32(plan.Rate).U32(plan.ArenaSize).U32(plan.EntryBlock).U32(plan.RunOrdinal);
        w.U32(plan.Code.Count);
        foreach (var c in plan.Code) {
            w.U32(c.Images.Count);
            foreach (var i in c.Images) {
                w.U32(i.Isa).D(i.Image);
            }
            w.U32(c.Slots.Count);
            foreach (var s in c.Slots) {
                w.U32(s.Target).U32(s.Ordinal);
            }
        }
        w.U32(plan.Blocks.Count);
        foreach (var b in plan.Blocks) {
            w.Str(b.Key).U16(b.Was.Count);
            foreach (var was in b.Was) {
                w.Str(was);
            }
            w.D(b.Layout).U32(b.Offset).U32(b.Size).U32(b.Code).U32(b.Tick).U32(b.Migrate);
            w.U32(b.Inputs.Count);
            foreach (var i in b.Inputs) {
                w.U32(i);
            }
        }
        w.U32(plan.Schedule.Count);
        foreach (var s in plan.Schedule) {
            w.U32(s);
        }
        Copies(w, plan.PrevCopies);
        w.U32(plan.Seats.Count);
        foreach (var s in plan.Seats) {
            w.Str(s.Key).D(s.Layout).U32(s.Offset).U32(s.Places).D(s.Record).U32(s.Players).U32(s.From).U32(s.Taken);
        }
        w.U32(plan.Ports.Count);
        foreach (var p in plan.Ports) {
            w.Str(p.Key).D(p.Layout).U32(p.Offset).U32(p.Size).Str(p.Source);
        }
        w.U32(plan.Exports.Count);
        foreach (var e in plan.Exports) {
            w.Str(e.Key).D(e.Layout).U32(e.Offset).U32(e.Size);
        }
        w.U32(plan.Asks.Count);
        foreach (var a in plan.Asks) {
            w.Str(a.Key).D(a.Question).D(a.Answer).U32(a.Offset).U32(a.Places).U32(a.Stride).U32(a.QuestionAt).U32(a.AnswerAt).U16(a.New ? 1 : 0).U32(a.KeyAt).U32(a.KeyBytes).Str(a.Source);
        }
        w.U32(plan.Answers.Count);
        foreach (var a in plan.Answers) {
            w.Str(a.Key).D(a.Question).D(a.Reply).U32(a.Block).U32(a.Ordinal).U16((int)a.Askers).U16(a.Later ? 1 : 0).U32(a.Offset).U32(a.Stride).U32(a.AnswerAt);
        }
        w.U32(plan.Rest).D(plan.Before).U32(plan.Migrations.Count);
        foreach (var m in plan.Migrations) {
            w.D(m.From);
            w.Bytes(m.Program.ToArray());
        }
        return w.ToArray();
    }

    static byte[] PresentSection(Plan plan) {
        var w = new ByteWriter().U32(plan.PresentSize);
        Copies(w, plan.PresentFields);
        w.U32(plan.FramePrograms.Count);
        foreach (var f in plan.FramePrograms) {
            w.U32(f.Target).D(f.Program);
        }
        return w.ToArray();
    }

    static byte[] BudgetSection(Plan plan) {
        var b = plan.Budget;
        var w = new ByteWriter().U64(b.CpuDeclared).U64(b.CpuNeed).U64(b.GpuDeclared).U64(b.GpuNeed)
            .U64(b.FrameOps).U64(b.StackBytes).U64(b.BakeDeclared).U32(b.Targets.Count);
        foreach (var t in b.Targets) {
            w.Str(t.Profile).U64(t.TickNs).U64(t.FrameNs);
        }
        w.U32(b.MaxWorlds).U32(b.MaxRetiring).U32(b.Pools.Count);
        foreach (var p in b.Pools) {
            w.Str(p.Name).U64(p.Bytes);
        }
        return w.ToArray();
    }

    static void Copies(ByteWriter w, Seq<Copy> copies) {
        w.U32(copies.Count);
        foreach (var c in copies) {
            w.U32(c.From).U32(c.To).U32(c.Length);
        }
    }
}
