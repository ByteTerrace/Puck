# Development

These pages cover changing, verifying, packaging and deploying Puck. The [architecture guide](../architecture/README.md) explains the engine boundaries they verify.

- [Contributing to Puck](contributing.md): machine setup, the edit-and-run loops, verification, and toolchain and hardware cautions.
- [Recurring hazards](hazards.md): the code shapes most review findings come from, what closes each and what detects it, and the silent-invariant classes that need review.
- [Writing documentation](documentation.md): prose, naming, each fact's home, and keeping documents from rotting.
- [CI and releases](ci.md): the GitHub Actions workflows, NuGet publishing, the player channel and Azure deployment.
- [Qualifying a package](qualification.md): how `puck qualify` holds a published `Puck.World` package to the release profile.
- [Security review](security-review.md): context, priorities, repaired boundaries and runnable checks for an external researcher.
- [Branding](../../branding/README.md): the maintained logo, assets and their distribution.
