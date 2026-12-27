# Agents: coding CLIs without a terminal

`puck-agents` gives a task to Claude Code, Codex or Antigravity, and writes down all that comes of it. Whoever started
a run can go: a [supervisor](supervising.puck) of its own keeps it. Any process in any worktree of the repository can
wait for the run, tell the agent something while it works, go on with its session or end it, by the id alone.

    puck-agents start --cli codex --name shapes --brief brief.md
    puck-agents send shapes --prompt "Leave the tests alone."
    puck-agents wait shapes

| Verb | What it does |
|---|---|
| `start` | Begins a run and prints its id. `--cli` says which CLI. The task comes from `--prompt` or from the file of `--brief`, where `-` is standard input. The agent works in `--worktree`, or in the worktree that you are in. `--model` and `--effort` go to the CLI as they are, and so does all behind `--`. `--name` is the id, else it is made of the CLI and the time. `--timeout-minutes` ends the turn behind so many |
| `send` | Hands a message to the turn that runs. If none does, the message opens a new turn of the same session, with the messages in front of it that no turn has taken |
| `wait` | Waits for the end, prints the last message and tells the state by its exit code. `--seconds` ends only the waiting |
| `status` | Tells the same at once |
| `list` | Has a line for each run, the latest first. `--running` leaves out those that ended |
| `stop` | Ends the turn, with all that the agent started. `send` can go on with the session |
| `probe` | Tells which CLIs are installed, their versions and whether somebody is signed in, and which runs go on or ended last |

`start` and `send` take `--wait`. With `--json` each answers with one line of JSON, a [Status](records.puck) for most.
What is refused changes nothing, says why and ends with 2.

## Build it

    bootstrap/seed/puckc link tools/agents src/puckc/letters.puck src/puckc/repositories.puck src/host/faults.puck src/host/gates.puck src/host/linux --platform linux --out-file out/agents/puck-agents

For Windows take `src/host/win`, `--platform windows` and `out/agents/puck-agents.exe`.
To check it, give `check` the same paths, and `src/system/*.puck` with
`src/system/linux` or `src/system/win` besides, which `link` finds by itself.

## States

| State | When | `wait` ends with |
|---|---|---|
| `running` | Its summary is at most 90 seconds old, a process of it lives, or it was claimed in the last two minutes | 3, if its `--seconds` ran out |
| `succeeded` | The CLI said that its turn went well, and then ended with 0 or was ended for lingering | 0 |
| `failed` | It ended in any other way, or never began | 1 |
| `exhausted` | It failed because the provider refused the account for a quota or a rate | 1 |
| `timed-out` | Its `--timeout-minutes` were over | 1 |
| `lost` | It has no end, and nothing shows that it lives | 1 |
| `stopped` | Somebody asked for that | 6 |

The end of a turn alone is no success, and neither is the exit code. A CLI that still runs a minute after the end of
its turn, mostly for a server that the agent left behind, is ended with all that it started. What its turn said then
decides: a turn that went well has `succeeded`, and its `note` says that the CLI was ended.

## The store

A run is a folder in `.claude/agents` of the main checkout, which Git ignores. [Stores](stores.puck) lists its files and
[Records](records.puck) says what is in them. Each record is written beside its place and moved there. A turn begins
with its claim. Its supervisor writes the summary at most every 5 seconds while events come and every 30 seconds while
none do: it has what the events say up to a byte, so that a reader reads only what came behind that, and it is the sign
that the supervisor lives. The end comes last.

Who claims a turn, puts in a message or ends a turn holds the lock of the run. So a message is either there before the
turn ends, and then its supervisor opens the next turn with it if the turn went well, or its sender finds the turn ended
and opens one.

A process is known by its number and the time when it began. The number alone can be that of another one by now.

Prompts lie there as `.txt`: Claude Code takes each `.md` below `.claude/agents` for the description of an agent.

## The CLIs

[Readings](readings.puck) is what is known of a turn whichever CLI runs it: session, last message, latest step, tokens,
error and end. For each CLI one module reads its events, and one knows what to say to it. Of the tokens, `input` is what
the model read for the first time. A CLI that does not tell a number leaves it out.

A message counts as taken once the CLI has acknowledged it. One that it did not take waits for the next turn.

| | Claude Code | Codex | Antigravity |
|---|---|---|---|
| Tried with | 2.1.358 | 0.180.0 (local response fixture) | 1.6.4 |
| Started as | `claude --print`, `stream-json` both ways | `codex app-server` | `agy acp` |
| Goes on with | `--resume` | `thread/resume` | `session/resume` |
| A message while it works | A line of the user. It is read when the tools that run are done | `turn/steer` | Another `session/prompt` |
| Acknowledged by | Its replay, with its `uuid` | The answer with the turn | The end of the prompt before, and then work under the new one |
| Ends with | `result` | `turn/completed` | The answer to the prompt |
| Read in | [ClaudeEvents](claudeevents.puck), [ClaudeTalks](claudetalks.puck) | [CodexEvents](codexevents.puck), [CodexTalks](codextalks.puck) | [AgyEvents](agyevents.puck), [AgyTalks](agytalks.puck) |

What an agent may do is what the user's own settings of the CLI say. Nobody is there to allow more, so what a CLI asks
for is denied, the agent hears that, and the turn goes on.

- **Claude Code** reports what a session has cost so far, as it estimates it. Its tokens are those of the agent itself,
  without the agents below it. A run that is started from within a session of Claude Code gets the variables of that one.
- **Codex** counts the tokens of the whole session. The turn has what the count rose by. If it reports tokens that went
  into the cache, `input` is left out, as nobody says whether they are part of the others.
  Trust the project in Codex before starting a run: start `codex` in the main checkout once and say so.
  Otherwise Codex skips the [project profile](../../.codex/config.toml), and the first session that may write there would
  have Codex note the project as trusted by itself. So `puck-agents` asks first and ends the run with that reason. With the `puck` profile active, `puck-agents` adds the common Git directory and the
  worktree's private Git directory to `thread/start` and `thread/resume` so the agent can commit.
  A legacy `sandbox_mode` overrides the profile.
- **Antigravity** has `--input-format stream-json` too, which takes no message while a turn runs. `agy acp` does, but it
  passes by `--settings`, so rules for one run alone cannot be given. Those of
  `~/.gemini/antigravity-cli/settings.json` hold, where on Windows a rule has to match the whole line of a command:
  `command(git reset)` does not stop `git reset --hard`, and `command(regex:(?i)git\s+reset.*)` does. A session begins
  in the mode that asks before each edit. Unless the settings chose another, it gets `auto`, as a headless run has.
  In a linked worktree, its terminal sandbox cannot reach the repository's `.git` directory outside the worktree.
  It also ends a turn in good order that has no answer, which counts as failed here and says so.

## What it cannot do

- All that an agent starts ends with its turn and with the supervisor, however that ends. Only what runs as another user
  can go on, as behind `sudo`.
- Some shells of Windows let no process out of their job, and the turn of an agent lets none go on. Then `start` says that
  the run ends with what it was started from.
- A CLI has to be a program. One that npm installed on Windows as a script is not found.
- Runs are not taken away. Delete the folder of one that ended.

## Try it

[AgentTrials](../../tests/agenttrials/agenttrials.puck) is a program that plays all three CLIs from scripts, and tries
`puck-agents` with that from the outside, without an account or cost. Link it for the same system, and give it a new
folder and the program:

    bootstrap/seed/puckc link tests/agenttrials src/host/faults.puck src/host/gates.puck src/host/linux --platform linux --out-file out/agents/agent-trials
    out/agents/agent-trials out/agents/trials out/agents/puck-agents

It takes about two minutes, since only then a run counts as lost. What the CLIs themselves do only a real run can show.
Do one with each after a new version of it.
