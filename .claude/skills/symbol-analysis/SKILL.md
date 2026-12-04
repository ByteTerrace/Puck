---
name: symbol-analysis
description: "Finds C# declarations, references, implementers, derived types and overrides with puck declarations and puck references. Use for rename or deletion evidence."
---

# Symbol analysis

| Need | Command |
|---|---|
| Inventory C# declarations in a file or directory | `puck declarations <path> --members` reads syntax, including files outside a project. |
| Find compiled uses, including aliases and extension calls | `puck references <name> --containing <type>` resolves symbols in the loaded solution. Use `--no-doc` when evaluating executable uses. |
| Trace an inheritance or dispatch family | Use `--derived`, `--implementers` or `--overrides` with `puck references`. Narrow same-named members with `--containing`. |

From the checkout, use the lane's CLI. A semantic search needs a restored workspace. When load fails, report the failure and repair the workspace before claiming absence. `--allow-partial` leaves the result incomplete. A syntax inventory also checks files outside the compiler's closure. Neither a text match nor a declaration is a semantic use.

For a rename or deletion, inspect the symbol group the reference was resolved against. Interface calls can appear under the interface and construction under the constructor. `--strict` on a type hides every construction site. `--project` narrows the closure silently; never use it to ask whether something is used. [CLI reference](../../../docs/reference/cli.md#puck-referencessemantic-symbol-queries)

## Route adjacent work

| Skill | For |
|---|---|
| [content-search](../content-search/SKILL.md) | Text, regex, and file discovery. |
| [puck-dsl](../puck-dsl/SKILL.md) | Authored .puck symbols and import scope. |
| [verification](../verification/SKILL.md) | Rebuilding affected callers and confirming provenance. |
