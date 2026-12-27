# Console

A person at a terminal and a coding agent say the same lines to worlds that run, and get the same
answers. A channel ([§6](#6-channels)) only carries them. What a line means is settled in one place,
[Consoling](../src/puckc/consoling.puck), and what it does in another, the
[node](../src/node/scheduler.puck).

Use standard input with `puckc run` or pass the same text as `lines` to the MCP tool `exec`.
A tick number names a position, as in `at(600, capture)`, `why --tick 600` and the MCP
`capture` parameter `tick`. A count advances from the current position, as in `step(3)`
and `run --ticks 3`. Use `run --json` for machine-readable console replies.

## 1. Lines

A request is a **script** of up to 32 KiB: one line or several. A line is a statement of Puck and is
read by the [parser of the language](../src/puckc/consolelines.puck), so comments, numbers and
messages are those of a source. These are all there are:

| Line | What it does |
|---|---|
| `Boats.hold`, `Meadow.flock[3].at.x`, `Boats` | Reads the state: an instance, a field of one, or a part of that. With a world in front, `tide.Tide.fish`, it means that world. |
| `tide.water` | Reads what the world `tide` exports. |
| `tide.cast(size = 20)` | Asks `tide` for a function or a script that it [exports](lang.md#ports), and answers with its result. |
| `at(600, <line>)` | Has a question decided in the tick 600 of its world, or reads or takes a picture of the state after it. |
| `wait 10`, `wait 2 seconds`, `wait(until = 600)` | Goes on once so many more ticks are over, or that one. |
| `pause`, `resume`, `step(3)` | Holds all worlds, lets them go on, or has them do three ticks and holds them. |
| `capture` | Puts the [picture of a tick](#4-reading-and-pictures) into the store. |
| `log(20)`, `log(20, from = 120)` | Tells lines of the log with their number and tick. |
| `describe`, `describe(tide)` | Tells what worlds export, with types and the first sentence of the comment, and the fields of their states. |
| `worlds` | Tells which worlds the node has. |
| `quit` | Has the worlds save and end. |

`wait`, `step` and `capture` mean the world in the window, or the one that would be there. `world = tide`
names another. A world is named by its family, and of a [family with several](input.md#a-question-that-starts-a-world)
that is the one without a key.

A declaration, an assignment or an expression with a question within is refused. A line changes a world only
by what that exports, as another world would.

A question is tried before anything of the script runs. [Askings](../src/puckc/askings.puck) writes a world with a
[port](lang.md#ports) for it, and has the checker compare that with the sources of the worlds. So an
argument that is missing, misspelt or [out of its range](lang.md#ranges) gets the message that a source would get, at
its place in the line. The interpreter then works out what the question is. So an argument can be any expression over
constants, and whatever a world exports can be asked for at once, with nothing to register.

A type of a module is named with that, as in `west.enter(sheep = Meadow.Sheep(at = (1.0, 4.0), pace = (0.5, 0.0), mark = 7, hop = 0))`.

A parameter `asker` is not given: the node assigns it, as it does for a port. So the line for
`export fn cast(sea: &State, asker: u32 in 0..rods, size: u32 in 1..=20)` is `tide.cast(size = 20)`.

The sources are those that the worlds were started with, named in the file `sources` of the store. If they changed and the
worlds have not switched yet, a question whose [form](layout.md#8-restore) no longer fits is refused.

## 2. Operations

A script that is in order goes to the node as an **operation** with 16 random bytes for its name. The node does its steps
one after the other, between two ticks: a step begins once the one before it is settled. So a sequence that belongs
together is one script, and `at` and `wait(until = …)` name ticks and race with nothing.

- Operations of one **session** go one after the other. Those of two sessions never wait for each other,
  and no tick waits for any.
- The node keeps what came of the last 64 operations, also when their channel is gone. Who asks again gets the same
  answer. No operation is done a second time, and none goes on after the node ends. A node with 64 under way, or
  one that is about to end, refuses another one and says which of the two it is.
- An operation ends at the first step that is refused or unknown. Those behind it are told as not done, since who wrote
  them counted on it.
- To end an operation refuses what it has not begun. A question that is with a world then is `unknown`.

A tick that is over cannot be named in `at`: the line is refused and changes nothing. While all worlds are held, a line that
needs a tick is refused, since none would come.

| Status | Meaning |
|---|---|
| `completed` | It is done, and `tick` says when. |
| `refused` | It changed nothing. `why` says what is wrong. |
| `pending` | It is not over. Ask for the operation again. |
| `unknown` | Nobody can say whether it changed something: the node ended, or forgot the operation. Look at the state before you say it again. |

## 3. Questions in the input of a tick

A question of the console enters the [input of a tick](input.md#2-tickinput) as one of another world does:
with a row in `askers`, whose world is the 32 bytes `puck.console.v1` with zeros behind it, and one in `questions`. No
WorldId is that, since those are digests. The place is that of the operation at the node, and the
number is the tick that decides. It needs a row like any other: if all are taken by places that keep theirs, it waits until
one is free, and the checker does not count it among the askers of the function. The world [decides](input.md#asking-for-a-function) it among the others of the tick,
so it cannot tell a console from a world.

So a recording has all that a console did to a world. It is replayed without a console, to the same state. What reads,
holds or steps worlds is in no recording, as it changes no state. Neither is a player's place taken: the devices of the
machine stay with whom they belong to.

## 4. Reading and pictures

A read copies bytes of the state between two ticks, by the [layout](layout.md) of the plan that the world
runs then. The world does not know of it. What a line tells is a value of [JSON](json.md): a struct is an object, an array
or a [population](lang.md#populations) a list, an enum the name of its variant, an optional value it or `null`, and a
number its shortest form. A row that nobody has is `null`. Of a population, `flock[3].at` reads that place alone, so its
size is no limit, and is refused if nobody is there. [Valued](../src/puckc/valued.puck) makes it from the layout
alone, and makes the text for people from that. `puckc run` says a state at its end by the same two.

A picture shows one tick: the frame is drawn from the scenes after that, with nothing between two ticks and
without what a device would add. The card draws it beside the frames of the window, at the size of that, so nobody waits for it. It
lies as `captures/<world>-<tick>-<digest>.png` in the store. Without a window nothing draws, and the line is refused.

With it come the `results` of each [compute pass](lang.md#passes), as the card has them for that picture: the name of the
pass, such as `Wilds.verdict`, how many elements it has, how many words of 32 bits each takes, the low one first, and the
`values` of all those words as whole numbers. Of a pass that gives more than 256 words, or that did not run for that
picture, there are no values, and `why` says so. No tick ever sees what a card worked out, so this is how a world tells whether its shaders
come to the same as its ticks: a small pass counts where they differ, and says where.

## 5. The endpoint

The host opens the [console](../src/host/endpoint.puck) only if somebody asks: with `--console`, or with the byte `c`
through the pipe of `--owner` ([ABI §5](abi.md#5-the-hosttable-v1)), which `puckc run` holds. It listens on a TCP port of
127.0.0.1 that the system chooses, and writes `<store>/console` with rights for the user alone:

```
puck-console <version>
process <number>
port <number>
opened <ns by the clock of the host>
secret <64 hexadecimal digits>
```

These lines are the same in each version, as is what the first message and a refusal look like. So a channel that meets
another version can say so at once, and says which.

The file goes when the host ends. One of a host that was killed leads to a port where nobody can prove the secret.

A message is a `u32` with the length of what follows, a byte with its [kind](../src/std/contracts/consoles.puck), and its
bytes. The channel speaks first, and gets one answer for each message. Both ends **prove** that they know the secret before
anything else: each sends 32 random bytes, and then

```
SHA-256("puck.console.proof.v1" ‖ 0 ‖ end ‖ secret ‖ channel's nonce ‖ node's nonce)
```

with 1 for the node and 2 for the channel as its `end`. The node proves it first. So neither another
program on the port nor one that read an earlier exchange learns the secret or gets in.

| Message | Answer |
|---|---|
| `hello`: a nonce | Version, nonce and proof of the node |
| `prove`: proof of the channel | The number of the process |
| `run`: operation, session, steps | Whether the node has it now |
| `outcome`: operation, how many ms to wait | How far it is, and once it is over what came of each step |
| `cancel`: operation | Whether the node knows it |
| `recent` | The operations that the node knows |

The length is looked at before anything is stored: at most 64 KiB of steps, at most 256 KiB of outcomes, 64 steps and 16
connections. An answer that has no room behind those before it is refused in its place. The host does all that with
threads of its own. It and the node meet at the [desk](../src/std/contracts/consoles.puck), which entry 33 of the
[HostTable](abi.md#5-the-hosttable-v1) returns, or null while the console is not open. The node looks at it between two instants, and an
operation rings its bell.

**Who asks** goes with each operation. Whoever proves the secret is the owner and may do all. `may` in the contract says
what somebody else could: read and ask for what a world exports, and nothing of the machine. No channel lets
anybody else in today.

## 6. Channels

| Channel | How it says a line |
|---|---|
| Standard input of [`puckc run`](../src/puckc/README.md#lines-for-worlds-that-run) | A line is a script. Answers go to standard output, and the log to standard error once there was one. |
| [`puckc mcp`](../src/puckc/README.md#coding-agents) | The tool `exec` takes a script, for coding agents. |

A channel calls `begin` of [Consoling](../src/puckc/consoling.puck) with a script and then `ask` until the answer is no
longer pending. It gives JSON or the text for people, both from there, and has no words of its own.

A session of `puckc mcp` starts worlds in a store of its own, which goes with the session, without the devices of the machine, and
only it can stop them. They end by the pipe of `--owner` if the session is killed. Of `out/run` in its checkout it reaches all runs with an open console.
