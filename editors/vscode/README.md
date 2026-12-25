# Puck for VS Code

Live errors with their fixes, completion, hover, go to definition, uses, rename, formatting and tests for `.puck`
files. All of it comes from `puckc language`, the compiler itself, so the editor says what `puckc check` says.

## Install

1. In VS Code open **Extensions**, then **...** at its top, and take **Install from VSIX...**. Or run
   `code --install-extension puck.vsix`.
2. Open a folder with `.puck` files and trust it.

3. Open a `.puck` file and write `let x: u32 = -1` into a function. The mistake is underlined as you type. Hold the
   mouse over any name to see what it is, press `F12` to go there, and `Ctrl+Space` for what can stand at the cursor.

Nothing else is needed: the extension brings `puckc` for Windows and Linux on x64 and the standard library along. In a
checkout of Puck it takes `bootstrap/seed/puckc` if that has the `language` command, so that the errors are those of
that checkout.

Several folders can be open at once. Those of one checkout share a server, and each other one has its own, with the
compiler and the library of that folder.

Version 2 is for Puck as this repository has it now. Sources of the engine before need version 1.

## What it does

- **Errors** show while you type, with their note, their help and, where the compiler has one, a fix (`Ctrl+.`). Mistakes
  that only the whole program shows come a moment after you stop. Nothing has to be saved.
- **Hover** shows how something is declared, its comment, and between which numbers a value lies there.
- **Rename** changes a name in all files of the program. For names in modules it checks the program with the new name
  first, and changes nothing if more than names would change. Where a save goes by the old name, it writes `from`.
- **Symbols**: `Ctrl+T` finds a declaration by its name in all files, and `Ctrl+Shift+O` in this one.
- **Examples**: each `example`, `property` and `identity` has a mark at its line that tries it, also in a text that is
  not saved. `Ctrl+Alt+Enter` tries the one at the cursor, and saving a file tries all of its blocks.
- **Formatting** writes what `puckc format` writes, on each save.

| | Hover | Definition, uses | Rename | Completion |
|---|---|---|---|---|
| Modules, functions, types, members, variants, constants | yes | yes | yes | yes |
| Variables, parameters, labels of arguments | yes | yes | yes | yes |
| Inputs and random sources | yes | yes | yes | yes |
| Scripts | yes | yes | no: a save knows them by name | yes |
| `state`, `begin`, `tick` | yes | yes | no: the language names them | yes |
| Ports, instances and exports of a world | yes | yes | yes | yes |
| Worlds, nodes and seats | yes | yes | no: other files know them by name | yes |
| Words of the language | yes | | | yes |

What a shader passes on by name, such as `ink` from `vertex` to `fragment`, has to be renamed by hand in both.

## Settings

| Setting | |
|---|---|
| `puck.programs` | What is checked together, such as `["worlds/slice"]`. A file that no entry has is checked with its folder, and in a checkout of Puck with the program that it belongs to. |
| `puck.tryOnSave` | Whether saving a file tries its blocks. |
| `puck.server.path` | Another `puckc` to use. |

**Puck: Restart Language Server** starts it anew. What it says of itself is in the output **Puck**.

## Work on it

```sh
npm install
npm run server    # takes the seed of this checkout and the library along
npm run package   # makes puck.vsix
npm test          # colouring, and the server: set PUCKC to try another puckc than the seed
```

`test/extension-host.js` and `test/extension-host-folders.js` run inside VS Code, with `--extensionDevelopmentPath` at
this folder and `--extensionTestsPath` at that file.
