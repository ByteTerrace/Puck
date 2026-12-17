# Puck.Cli.Tools

The checkout launcher and local Operator use this executable. Its graph includes
the source tools, worktrees, agents, leases and World process launcher.
An edit to any project in that graph rebuilds the tools in every worktree that
holds it, so the `Puck.Cli.Tools` profile in `build/Architecture.props` names
the only projects it may reach. The architecture gate and
`CliResolverLawTests` hold the build to that list.
[The complete CLI](../Puck.Cli/README.md) supplies the commands that execute
engine code. Run `puck generate cli` after changing their command surface.
The generated contract supplies help, guidance and documentation checks.

[CLI reference](../../docs/reference/cli.md) · [Composition tests](../../tests/Puck.Cli.Tests/README.md)
