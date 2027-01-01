# Files, arguments and output

A tool, a converter or a server reads files, takes arguments, runs other programs and says what came of it. Six modules of
[`src/system`](../src/system/README.md) do that in the same way on Windows, Linux and in a page of the web. No tick can
call them (`E002`): what a world needs of outside comes as an [input](input.md).

| Module | For |
|---|---|
| [`Program`](../src/system/program.puck) | memory, a deep stack, an exit code that tells the truth |
| [`Environment`](../src/system/environment.puck) | arguments, variables, the folder that it stands in, its own path, which system this is, chance |
| [`Console`](../src/system/console.puck) | text for a person, bytes for another program, and what comes in |
| [`FileSystem`](../src/system/filesystem.puck) | files and folders, and locks |
| [`Children`](../src/system/children.puck) | other programs |
| [`Time`](../src/system/time.puck) | how long something took, what time it is, a pause |

## A program

This one puts the lines of a file in reverse order. Save it as `out/turned/turned.puck`:

```
module Turned takes Arenas, Bytes, Console, Disk, Environment, Memory, Pages, Program, Services, Startup, Streams, Threads, Turned
import Console
import Environment
import FileSystem
import Lists
import Program
import SystemErrors
import Texts

entry(start: ptr) -> u32 {
  let p = stack(Program.Program)
  let why = stack(SystemErrors.Failure)
  if unsafe { not p.open(start, &why) } { return p.end(1) }
  let words = stack(Lists.List(Environment.Argument))
  if not p.environment.arguments(&p.room, &words, &why) or words.count != 2 {
    Console.write_error("turned <from> <to>\n")
    return p.end(2)
  }
  if turned(&p, words.used()[0].text else "", words.used()[1].text else "", &why) { return p.end(0) }
  for part in stack([why.path, ": ", p.reason(&why), "\n"]) { Console.write_error(part) }
  return p.end(1)
}

positional fn turned(p: &Program.Program, from: [u8], to: [u8], why: &SystemErrors.Failure) -> bool {
  let text = FileSystem.read(from, 1 << 26, &p.room, &why) else { return false }
  let made = stack(Lists.List(u8))
  var end = length(text)
  while end > 0 bound greatest(u32) {
    var at = end - 1
    while at > 0 and (text[at - 1] else '\n') != '\n' bound greatest(u32) { at -= 1 }
    p.room.push_all(&made, text[at..end] else "")
    end = at
  }
  return FileSystem.write(to, made.used(), .stored, FileSystem.How(), &why)
}
```

`puckc link` finds the modules of `src/system` that a program imports, with those of the system that it is for:

    puckc link out/turned/turned.puck --platform linux --out-file out/turned/turned

`check` has to be given them: `src/system/*.puck` and one of `src/system/win`, `linux`, `web` and `memory`. The program
names in `takes` each other module whose `node` functions it reaches, and the names are the same for every system.

## When something fails

A function gives `false` or `none`, and writes to the [Failure](../src/std/text/systemerrors.puck) that it was handed:

- `kind` says what a program may do about it: `absent`, `held`, `no_room` and others.
- `code` is the number of the system, for a log. `p.reason(&why)` puts it into words, and `SystemErrors.said_of` does so
  without memory.
- `path` is what was refused. It can be a folder on the way.
- `left` says what is there now: all `as_it_was`, all `done` but for the disk, which does not say that it has it, or
  `unknown`.

`Console.write` may be left without a look. The first text that does not arrive makes 1 of the exit code 0 of `p.end`, and
so does memory that was short. The bytes of a product go by `Console.send`, whose answer has to be taken.

## Paths that somebody names

`p.environment.whole_path(path, &p.room, &why)` gives a path from the root on, for another program that stands elsewhere
and for what people read. `FileSystem` takes a path as it is.

`FileSystem.kind_of` says of a link that it is one, and `FileSystem.kind_behind` what it leads to. Take `kind_behind` for a
folder that a person named, and `kind_of` before you take something away. `FileSystem.is_file` and `is_folder` answer
for what lies behind a link, and say `false` where the system does not tell.

`FileSystem.read_whole` reads a file of any reasonable size, and `FileSystem.read` one up to a limit of your own.
`p.environment.variable_or_empty` is for a variable that may be missing.

## Writing a file

`FileSystem.write` puts a whole file in the place of an old one, or none. Two things are for the caller to say:

- `.visible`: everybody finds the new file from now on. A loss of power can take it away. It is for what can be made again.
- `.stored`: it also lies on the disk, as far as the system says so. It is for what a person made and nobody can make again.
  It takes a few milliseconds.

`FileSystem.How(over = .nothing)` never writes over anything, whoever was quicker, and `rights = .private` is for a key.
What each disk promises for these words stands with its sources in the head of
[`FileSystem`](../src/system/filesystem.puck). No link is written over or gone into. `\` is a letter on Linux.

`FileSystem.lock` keeps others who ask for the same file out until `close`, or until the program ends, whatever ends it. A
number in a file does not do that: the program that wrote it can be gone, and another one can have its number.

## Other programs

```
fn head_of(m: &Program.Program, why: &SystemErrors.Failure) -> [u8]? {
  let folders = m.environment.variable("PATH", &m.room, &why) else { return none }
  let git = FileSystem.find_program("git", folders, &m.room, &why) else { return none }
  let said = stack(Lists.List(u8))
  let order = Children.Order(path = git, output = .pipe)
  let end = Children.run(order, ["rev-parse", "HEAD"], Children.Within(milliseconds = 5000), &m.room, &said, &why)
      else { return none }
  if end.code != 0 { return none }
  return said.used()
}
```

| | For |
|---|---|
| `Children.run` | one that is waited for. What it says comes into memory or goes to a file |
| `Children.start` | one that goes on beside this program, to `send` to and to `read` from. `close` ends it with all that it started |
| `Children.detach` | one that goes on when this program has ended |

A program gets its arguments as they are, and no shell is between: there is nothing to quote. All that is started ends
with this program, but for `detach`. The head of [`Children`](../src/system/children.puck) says what each system does, and
what Windows and Linux do not promise.

A process is a [Process](../src/system/children.puck): its number and when it began. Write down both if you want to find
it again.

## Trying what goes wrong

Check a module with `src/system/memory` in the place of a system. Its [disk](../src/system/memory/disk.puck) lies in an
example and refuses any call that you name:

```
example {
  let w = stack(Disk.World)
  let path = room.joined([Disk.begin(&w), "/a.txt"])
  Disk.refuse(&w, 3, 28, 1)            // From now on the third call finds the disk full.
  not keep(path, "a text", &why) and why.kind == .no_room
}
```

A function of an example can also play [another program](../src/system/memory/processes.puck): one that says too much, one
that ends with a code, or one that never ends.
