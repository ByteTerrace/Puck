# Development

These pages cover the practical work of changing, verifying, packaging, and
deploying Puck.

- [Contributing to Puck](contributing.md) explains how to set up a machine,
  find code, change world documents, run the relevant verification commands,
  and account for hardware and toolchain constraints.
- [Recurring hazards](hazards.md) names the code shapes most review findings
  come from, with real instances, the fix that closes each, and the analyzer or
  `puck scan` heuristic that detects it.
- [Writing documentation](documentation.md) describes the shared prose, naming,
  navigation, README ownership, and example conventions, how documents are kept
  from rotting, and how agent skills are written and evaluated.
- [Security review](security-review.md) gives an external researcher the context,
  first priorities, known gaps, and runnable checks, with a detailed reference.
- [Branding](../../branding/README.md) identifies the maintained logo, visual
  assets, and distribution process.
- [CI and releases](ci.md) explains the GitHub Actions workflows, artifact
  boundaries, release batches, and Azure deployment procedures.
- [Qualifying a package](qualification.md) explains how `puck qualify` holds a
  published `Puck.World` package to the release profile, and what each verdict
  means.

The [architecture guide](../architecture/README.md) explains the engine
boundaries that the development procedures verify.
