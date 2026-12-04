---
name: content-search
description: "Searches Puck repository text with puck search, including literal flags, uncapped matches, file lists, globs, counts, and regex intersection and complement."
---

# Content search

Use the checkout's CLI. `puck search --help` owns the options and exit codes. [Search reference](../../../docs/reference/cli.md#puck-searchcontent-search)

```text
puck search -M 0 -F -l 'world.reload' src docs
puck search -M 0 -F -- '--headless' src
puck search -i -M 0 '^(.*A.*&~(.*B.*))$' src
```

- Supply existing literal roots. Use `--files` to see the walk. Repeat `-g` for each extension and use basename globs for any depth. Braces and bracket classes in globs are literal, and `**` requires an intermediate directory.
- Use `-M 0` for an exhaustive answer. Read the exit status before calling an empty result absence. A caps notice goes to stderr. Use `-F` for a literal string and `--` before an option-shaped pattern.
- The regex engine supports intersection and complement. Anchor the whole-line expression to exclude lines containing the second term. Use `-s` for a match spanning lines.
- Search the authored cartridge and its imports. For a lowered default or expansion, compile into scratch and inspect the output. The default walk excludes ignored derived artifacts.

## Route adjacent work

| Skill | For |
|---|---|
| [symbol-analysis](../symbol-analysis/SKILL.md) | C# references, declarations and rename or deletion evidence. |
| [puck-dsl](../puck-dsl/SKILL.md) | Name lookup and scope in authored files. |
| [rom-forge](../rom-forge/SKILL.md) | Native cartridge compile products. |
