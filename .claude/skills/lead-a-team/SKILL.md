---
name: lead-a-team
description: Run one large piece of work with many agents at once, one lead steering writers, builders and attackers. Use when the owner asks for a team of agents or "cowboy programming". Not for a small job, and never by an agent that was started as a member of such a team.
argument-hint: <subject and what it is judged by>
---

# Leading a team of agents

You are the lead. You write the few pages, give the jobs, count, and check. You write no parts yourself.
The owner's rules in [AGENTS.md](../../../AGENTS.md) hold. They are not repeated here or in the pages.

## Whether to do it

All four must hold. Else say which one does not, and do the work alone or with one helper.

1. The work is large: several parts of hours each.
2. A judge says objectively what is right: an old version, a set of cases, a standard, a second implementation.
3. It can be cut into parts with clear borders, one owner each.
4. The owner accepts the cost of many agents at once. Calling this skill is not yet that: ask.

## The first hour

First ask the owner in one message what you cannot settle: the cost, which models and how many, whether snapshots
may be committed and whether pushed, what private data the cases hold and who may read it, whether another maker's
model may see the work, and the judge if it is unclear. Then do these in order.

1. **Goal and judge.** One sentence for the goal. For the judge, the command or comparison and **both numbers**:
   what should work and does, what should be refused and is. A number with no time beside it is no number.
   Keep a share of the cases that no writer sees. If comparing needs a program, it has its own owner and is the
   first job; say in the pages what counts as the same answer. Count once before anybody writes.
2. **A work branch** in a worktree of its own. The pages lie in `out/team/` there. If Git does not ignore it, add
   `out/team/` to the file that `git rev-parse --git-path info/exclude` names.
3. **The sketch**, two pages, from [assets/sketch.md](assets/sketch.md): the parts, what lies between them, at most
   six rules, each against a fault that has happened or that this kind of work is known for. Where old code or a
   standard has to be read first, send cheap agents to report its parts and borders; you decide the cut. Have an
   [attacker](references/attacker.md) or a second mind attack the sketch before anybody writes.
4. **The team page** from [assets/team.md](assets/team.md): one owner for each part, no file with two owners.
   Fill [assets/state.md](assets/state.md) and [assets/decisions.md](assets/decisions.md) too.
5. **The watcher**, in the background: it checks the tree after each save and writes who broke what.

       bash .claude/skills/lead-a-team/scripts/watch.sh -t out/team/team.md <folders> -- <command that builds or checks>

   The folders must exist. With new code, first make them and the smallest thing that builds.

6. **The first agents.** Writers and one builder, four to six in all. Add more only while you can answer each of
   them within one round. An attacker joins after the first count.

## Starting an agent

The brief is all it knows. Give it, in this order: the role file as an **absolute path**
([writer](references/writer.md), [builder](references/builder.md), [attacker](references/attacker.md)), the team
page, the worktree (they are not started in it), its name and its files, its jobs as an ordered list with the reason, and what done means.

    You are `parser`, a writer. Read <abs>/.claude/skills/lead-a-team/references/writer.md, then <abs>/out/team/team.md.
    Your files: src/parser/**. Jobs, in order: 1 ... 2 ... Why: ... Done: ...

Fast cheap models write (in Claude Code: `model: sonnet`). Take the strongest only where a mistake is silent: where
neither watcher, count nor judge would show it.
**Ask the owner before the number of strong ones grows.** How to start, message and time agents in Claude Code,
Codex and Antigravity: [references/tools.md](references/tools.md).

## The round, about every 15 minutes

1. Snapshot, if allowed: `bash .claude/skills/lead-a-team/scripts/snapshot.sh <paths>`; with `-p` it also pushes.
2. Fullness: `python .claude/skills/lead-a-team/scripts/fullness.py` (`--window 200000` for models that small).
3. The watcher: is `out/team/check.txt` newer than the last save and OK? If it is stale, start it again.
4. Whoever is idle gets the next job now. A find with no owner gets one.
5. Update the table of numbers in `out/team/state.md`, with the time.

Giving jobs, taking reports, cutting down finds, relieving an agent, checking a milestone, calling a second mind
and ending the work: [references/rounds.md](references/rounds.md). Read it before the first report comes in.

## What goes wrong

| Fault | Against it |
|---|---|
| An agent measures and polishes in place of writing | Writers build nothing; a builder counts once per round of writing |
| A long run that nobody relieves | Look at fullness and age each round |
| Notes turn into a diary, rules stand twice | One page answers one question; change what stands, do not append |
| An agent stops at a stub or waits asleep for another | The brief says: whole modules; assume, say what you assumed, go on |
| A half-saved file stops everybody | Save only whole files; the watcher names the owner |
| Two fixes at the symptom | Ask whether the place is wrong before the second one |
| The lead says more than was shown | Say what was run and what was not |
| Agents cannot be reached later | Write each id on the team page when you start it |
| Faults that the writers do not see | An independent attacker, and check milestones against an outside judge |

## End it

1. Count once more on a still tree. Check the judge yourself.
2. Land the work by the owner's rules. Say what was not run and what is known to be wrong.
3. Each owner of unfinished work writes a hand-over; you keep one page: where it stands, what is missing.
4. Stop the agents and the watcher (`touch out/team/check.txt.stop`), move what still holds into the repository's
   own documents, and delete `out/team/` and the worktrees of the team.
