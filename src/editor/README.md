# The editor

`<puck-editor>` is a code editor for Puck in a web page. It is a web component that is itself an
[interface](../../spec/interfaces.md) in Puck, and it speaks the
[Language Server Protocol](https://microsoft.github.io/language-server-protocol/) with
[`puckc language`](../puckc/README.md#editing). The [web player](../../spec/web.md#13-the-editor) shows it to authors.
It contains no code of another editor and has no dependencies.

| Module | Content |
|---|---|
| [`Editor`](editor.puck) | the model, the events, the view, and the messages between the page and the editor |
| [`EditorTexts`](editortexts.puck) | a text with its lines, its selection and its undo history |
| [`EditorDesks`](editordesks.puck) | the open files, and what the server has to hear of them |
| [`EditorKeys`](editorkeys.puck) | typing, pairs, indentation, moving and copying lines, and comments |
| [`EditorCarets`](editorcarets.puck) [`EditorMoves`](editormoves.puck) | several carets that write, move and undo together |
| [`EditorSeeks`](editorseeks.puck) | finds letters, words and [patterns](../std/text/patterns.puck), in the file and in all files |
| [`EditorTints`](editortints.puck) [`EditorFolds`](editorfolds.puck) | colors without a server, and the parts that fold |
| [`EditorPictures`](editorpictures.puck) | divides a line into pieces that look the same |
| [`EditorWires`](editorwires.puck) | the messages of the protocol |
| [`EditorAids`](editoraids.puck) | what the server answers: completions, problems, names, edits and tests |
| [`EditorLists`](editorlists.puck) [`EditorSnippets`](editorsnippets.puck) | lists that a query filters, and the snippets |

## How it works

The text is in a `textarea`, so the browser provides the caret, selection, clipboard, input methods, spelling of
accents, touch handles and what a screen reader reads. Its characters are invisible. A layer behind it, which screen
readers leave out, shows the same text in colors. The font is monospaced, and both have the same grid of characters.
Only the lines in sight and a few beside them are in that layer, so a long file costs no more to draw than a short one.

The program holds the text. Each event of the field tells it the new text, from which it computes one edit. It then
decides what the field shows. With several carets the field has one of them, and what it does is done again at each of the
others. Undo therefore covers every edit, whether the user, a snippet or the server made it, and
a rename that changes several files is one step in each.

The editor works without a server: it types, folds, searches, undoes and colors by itself. The server adds the rest. To
search all files, the page brings their texts piece by piece, and the editor replaces in them one file after the other.

The picture of the whole text at the side has one part for each color, cut to the shape of its words, and not a part for
each word. It is there only for a mouse and where the text keeps 72 columns beside it, and screen readers leave it out.

## Limits

A file has at most 512 KiB and 65,535 lines. The editor says so when one is too long. 12 files are open at once, and the
one that was shown longest ago closes first. A search keeps 8,192 matches, and says when there are more.
A search in all files lists 4,096 places and shows 200 of them. There are at most 256 carets, and a short line that one of
them comes through by up or down shortens its column for good. Undo keeps 4,096 edits with 1 MiB of text, and drops the
oldest half when it is full.

## Changing it

```
puckc link tools/interfaces/interfaces.puck --platform linux --out-file out/interfaces
out/interfaces src/editor/editor.puck --out out/editor --tag puck-editor --with src/editor
puckc check src/editor
```

`puckc page` needs the two modules under [`src/host/web/editor`](../host/web/editor) and its style sheet, which the
second command writes to `out/editor/made` and `out/editor`. Copy them after a change, and format them. The website makes its own
from these sources, and there its [workshop](../site/README.md#a-workshop-that-edits-itself) can change and rebuild them. The
[visit](../../tests/pagevisits/README.md) tries the editor in Chrome.
