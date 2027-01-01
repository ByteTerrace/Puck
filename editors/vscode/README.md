# Puck for VS Code

Puck is a programming language and engine for games and simulations: a program describes worlds, which advance in
fixed ticks and, from the same build, seed and inputs, reach the same state on every machine.

This extension helps you write `.puck` files. While you type, it shows errors and their fixes, completes names, shows
what a name is, goes to where it is declared, renames it, formats the file and runs its tests. It asks `puckc`, the
Puck compiler, so the editor reports what the command `puckc check` reports.

## Install

You need VS Code 1.91 or later. The extension contains `puckc` for Windows and Linux on x64, and the standard library,
so there is nothing else to install. On other systems, macOS among them, you get syntax coloring and snippets, and a
message that no `puckc` comes with the extension.

Search for **Puck** in the **Extensions** view, or run `code --install-extension ByteTerrace.vscode-puck`. To install
a `puck.vsix` file from a [release](https://github.com/ByteTerrace/Puck/releases) instead, run
`code --install-extension puck.vsix`.

## Your first file

1. Open an empty folder in VS Code and trust it. Before you trust a folder, only syntax coloring works.
2. Make a file `ferry.puck` with this text. It is a ferry that a gamepad steers from one bank to the other.

```puck
module Ferry
import Gamepads
input helm: Gamepads.Gamepad
state {
  x: fixed64 in -0.75..=0.75 = 0
}
const stride: fixed64 = 0.125
tick {
  x = clamp(x + helm.push.x * stride)
}
example {
  let ferry = stack(State)
  for i in 0..8 {
    tick(own = &ferry, helm = Gamepads.Gamepad(push = (1, 0)))
  }
  ferry.x == 0.75
}
```

3. Hold the mouse over `x` to see how it is declared. Press `F12` on `stride` to go to its declaration, and
   `Ctrl+Space` to see what you can write at the cursor.
4. Put the cursor in the `example` block and press `Ctrl+Alt+Enter`. The block runs as a test and passes: after eight
   ticks, the ferry is at `0.75`.
5. Add the line `let speed: u32 = -1` inside `tick`. VS Code underlines `-1`, since a `u32` cannot be negative.

## What it does

- **Errors** appear while you type, with their note, their help and, where the compiler has one, a fix (`Ctrl+.`).
  Syntax and name errors can appear first. While the status bar says **Puck checking program**, an unmarked text
  still awaits the whole check, including its worlds. Hover over **Puck check incomplete** to see why a text could
  not be judged. You do not have to save.
- **Hover** shows how something is declared, its comment, and the range of a value at that place.
- **Completion** and **signature help** list what you can write and the parameters of the call you are writing.
- **Go to definition** and **find references** lead to where a name is declared and used. `Ctrl+T` finds a declaration
  by name in all files, and `Ctrl+Shift+O` in the current file.
- **Rename** changes a name in all files of the program. For names in modules, it first checks the program with the new
  name and changes nothing if more than names would change. Where saved games go by the old name, it writes `from`,
  which keeps them readable. It cannot rename `state`, `begin` or `tick`, which are words of the language, or worlds,
  nodes and seats, which other files know by name. A name that one shader stage passes to another, such as from
  `vertex` to `fragment`, you have to rename by hand in both.
- **Tests**: each `example`, `property` and `identity` block has a mark at its line that runs it, also in a file that
  is not saved. Saving a file runs all of its blocks.
- **Formatting** writes what `puckc format` writes, each time you save.
- **Syntax coloring**, folding and snippets, such as `fn`, `struct` and `for`.

For `.puck` files, the extension turns on format on save, indents with two spaces, ends lines with LF and turns off
VS Code's word-based suggestions. Your own settings override these.

## Settings and commands

| Setting | |
|---|---|
| `puck.server.path` | The `puckc` that answers. Left empty, it is the one in `bootstrap/seed` of the checkout that is open if that one can, and otherwise the one that comes with the extension. |
| `puck.programs` | What is checked together, as `puckc check` takes it: each entry has paths with blanks between, such as `worlds/slice`. A file that none of them has is checked with its folder. |
| `puck.tryOnSave` | Try the `example` and `property` blocks of a file whenever you save it. |
| `puck.trace.server` | Write the messages between VS Code and puckc to the output. |

A *checkout* is a copy of the [Puck repository](https://github.com/ByteTerrace/Puck), and `bootstrap/seed` is the
folder in it that holds the compiler ready to run. In a checkout, a file that no entry of `puck.programs` has is checked
with the program that it belongs to. Folders of one checkout share a compiler. Each other folder that is open has its
own, with its own library.

| Command | |
|---|---|
| **Puck: Try the Block at the Cursor** | Runs the `example`, `property` or `identity` block around the cursor (`Ctrl+Alt+Enter`, or `Cmd+Alt+Enter` on a Mac). |
| **Puck: Restart Language Server** | Restarts the `puckc` that answers the editor. |

What that `puckc` writes about itself is in the **Output** view, under **Puck**.

## Documentation

- [Puck in one page](https://github.com/ByteTerrace/Puck/blob/vnext/spec/syntax.md), if you know another language
- [Make a world](https://github.com/ByteTerrace/Puck/blob/vnext/spec/author.md): this ferry, drawn on the screen and played
- [Language reference](https://github.com/ByteTerrace/Puck/blob/vnext/spec/lang.md)
- [Standard library](https://github.com/ByteTerrace/Puck/blob/vnext/src/std/README.md)
