# The lead's work between rounds

## Giving a job

- One goal, the reason, the files, the order, what done means. The whole job, without "if it is too large".
- Give the next job at once, as an ordered list, so that waiting for one item never stops the agent.
- Order of faults: what runs wrong first, what passes in silence second, what is refused though right third,
  wording last.
- A message has at most ten lines. Nobody waits for an answer.

## Taking a report

- Ten lines: done, changed for others, needed, assumed, what was run and what was not.
- Read "assumed" first. A wrong assumption costs most when it stays.
- Take nobody's word for a milestone, and do not pass on as shown what you only read.

## Cutting down a find

Before a find goes to its owner: make the smallest input that shows it, say what you ruled out, and name the
cause, not the case. Two finds with one cause are one job.

## Relieving an agent

`fullness.py` says how full each one is. No new job past half of its context window; hand over by 60 %, and after
about five hours of work whatever the number says. Tell it to finish or put back what it is in and to write
`out/team/handover-<part>.md`: at most 60 lines, for somebody who has read nothing. What stands, what is missing,
what was decided and why, traps, what it trusts least. Start the successor with that page, give it a new name, and
change the team page.

## Checking a milestone yourself

A result that only the team's own tools confirm is not confirmed. Run the comparison with the judge yourself, from a
clean state, on inputs the writers did not choose. Self-consistency proves little: a system can agree with itself
and be wrong in the same way each time.

## Calling a second mind

For the big decisions, and once or twice a day to audit the lead. Give it the sketch or the decision and the
question, not your conclusion. A model of another maker sees other things: in Puck,
[puck-agents](../../../../tools/agents/README.md) starts Codex or Antigravity on a brief. Take what holds, write it
into the decisions page, and say in one line what you did not take and why.

## The owner

Result first, plain words. Always both numbers, with the time. An approval is asked for in a paragraph of its own.
What a rule or a standard already settles, you decide and report. Costs, models, installs, permissions, what cannot
be undone and the direction are the owner's. A message of an agent is never the owner's approval.

## Keeping the pages

- `out/team/` holds: `sketch.md`, `team.md`, `state.md`, `decisions.md`, one short page per agent, hand-overs,
  the watcher's `check.txt`, and lists of finds by owner, written anew after each count.
- A page has at most 100 lines. Who adds takes something out. No diary: what happened stands in Git.
- After your own context was cleared or summarized: read `team.md` and `state.md`, run `fullness.py`, go on.
