# Puck.Cli.Gate

Puck.Cli.Gate holds the verbs that choose and run verification: `affected`, `gate`, `baselines` and `deps`; and `profile`, which reads another .NET process's heap, allocation and thread time through its diagnostics port. The gate shares `locks` with [Core](../Puck.Cli.Core/README.md). These verbs reference none of the verbs composed beside them and no World runtime.

`puck gate --fast --merge-base <base> --suite-jobs 1` projects the expanded plan onto changed-source formatting, selected docs checks and affected CPU suites outside the heavy set. Each selected project builds under the build lease. Tests run after that hold is released. Full qualification retains the same selection and adds solution-wide and heavy steps.

## Documentation

- [`puck affected`](../../docs/reference/cli.md#puck-affectedthe-checks-a-change-needs)
- [`puck gate`](../../docs/reference/cli.md#puck-gatethe-change-scoped-gate)
- [`puck profile`](../../docs/reference/cli.md#puck-profile-heapthe-large-object-heap-of-another-process)
- [`puck generate`](../../docs/reference/cli.md#puck-generate-browser-paritytest-baselines)
- [`puck locks`](../../docs/reference/cli.md#puck-locksrestore-lock-files)
- [`puck deps`](../../docs/reference/cli.md#puck-depsupdate-external-dependencies)
- [Puck.Cli.Gate.Tests](../../tests/Puck.Cli.Gate.Tests/README.md) — the laws that hold this assembly's verbs.
- [Puck.Cli](../Puck.Cli/README.md) — the `puck` root that composes every verb assembly.
