# CI and releases

GitHub Actions validates every pull request and push to `main` through **Release Azure** (`azure.yml`), which builds each artifact once and hands it to the verification and deployment jobs. A push to `main` deploys; a manual run's `deploy` input set to false validates only. **Release NuGet packages** (`publish.yml`) reuses the same artifact producer before publishing a chosen batch. The workflow files are the authority on every step; this page explains how the pieces fit and the procedures a person runs.

External actions are pinned to full commit SHAs with their version in a comment, as the repository's Actions policy requires. The composite actions under `.github/actions/` are the only steps that run before a CLI exists: `setup-dotnet`, `setup-dxc`, `setup-quic` and `setup-toolchains` install pinned tools, `setup-puck` installs the run's candidate CLI, `shader-cache` and `brotli-cache` hold caches, and `azure-login` and `claude-federation` hold the OIDC federations. Mapping keys in workflow and action files are alphabetized, and steps carry no blank lines between them. Everything else runs as `puck` verbs ([repository automation](#repository-automation)).

## Build and validate

| Workflow | What it does |
|---|---|
| `artifacts.yml` (**Build release artifacts**) | On Windows: installs the pinned SDK in a directory of its own with `wasm-tools`, restores in locked mode, builds Release with warnings as errors, packs the NuGet packages (`puck nuget pack --no-build`), publishes the Functions payload and `Puck.World` as a framework-dependent ReadyToRun artifact, prewarms the AGB BIOS and Rust addon caches (`puck prewarm`), compiles only the packages the official world reads into the package (`puck compile --tree worlds --entry worlds/official`, the shipment `puck world player` plans), boots the official world headless from it, and archives the compiled outputs with their test manifest (`puck artifacts capture`). |
| `browser.yml` (**Build the WebAssembly payload**) | Publishes the WebAssembly payload (Mono AOT) beside the solution build, since it is the longest step, and runs it under the Node harness. Its `stage` input selects one job; the harness only reports. |
| `build.yml` (**Test compiled solution**) | Restores the archive on four Windows runners and runs one round-robin shard of the test assemblies each (`puck artifacts test-windows --shard <i> --shards <n>`), two at a time, with the CPU selection (`--filter-not-trait Category=Gpu`) and without the `BuildTree` laws, which need an `obj` tree. Every assembly runs and measures line coverage; a shard names each failure. |
| `verify.yml` (**Verify runtime behavior**) | Runs the emulator batteries on Linux (the HGB battery is informational: a failing ROM shows red and fails nothing, while an AGB failure fails its job), the Linux world tests (`puck artifacts test-world`), `puck docs links` over the whole corpus, the generated-file checks (`schema`, `registry`, `shaders generate`, `wasm-stdlib`, `architecture` and `branding`, each with `--check`, and `shaders function-memory --tree src/Puck.SdfVm/Assets/Shaders/Sdf`), and the cross-host shader comparison below. |
| `pack.yml` (**Verify package installation**) | Installs the candidate CLI package on clean Windows and Linux runners and exercises it (`puck nuget smoke`). |
| `docs.yml` (**Build API documentation**) | Builds the API reference with DocFX from a design-time build, with no CLI and no Azure credentials, using exactly the arguments `puck docs build` runs. |
| `format.yml` (**Check source formatting**), `format-submit.yml` (**Apply formatting**) | [Automatic PR formatting](#automatic-pr-formatting). |

The **Check line coverage** job merges every shard's coverage (`puck artifacts coverage`) and writes the uncovered lines to `coverage.txt`. The coverage target is suspended during the refactoring campaign, so the job reports and holds nothing. Code only a GPU, a real mouse or a foreground window reaches is excluded in one list, `build/CoverageHardwareOnly.txt`; the `Puck.*.Post` batteries are not instrumented.

The `shader-bytecode` job compiles every shader on Linux with the pinned DXC into an empty cache and holds each SPIR-V output byte for byte to the Windows build's (`puck shaders compare --build`). DXIL is compiled on Windows alone and is not compared. On a mismatch both sides' SPIR-V are uploaded for `spirv-dis`; on a pass the job saves the Linux shader cache, so a cache existing under a key records a passing comparison, and a later run with that key skips.

The shader compiler cache's key lives in the `shader-cache` action: a hash of every HLSL source, project file, the shader build and compiler, and the DXC pin. Entries are content-addressed, so a restore falls back to the newest cache for the OS. On a key miss the producer prunes what its build did not use (`puck shaders cache prune --unused-minutes 90`) before saving.

The Azure graph also builds the actors container image and the host release on Linux, assembles the application bundle from the producers' Functions payload, browser payload and documentation site, and compiles the Bicep infrastructure once after linting it ([Bicep conventions](../../src/Puck.Azure.Resources/README.md#bicep-sources)). No deployment job compiles Puck or rebuilds an image, and a missing artifact fails rather than starting a fallback build.

A push to `main` deploys once the artifacts build (including the published World's startup check), the infrastructure compiles, the application bundle assembles, the host release builds and rehearses, and the actors image verifies. While test requirements are suspended, the test shards, runtime verification, package installation, the browser harness and coverage run beside the deploy and report; a red one holds nothing. The `player` job publishes the player channel after a deploy. While the canaries and the determinism manifest are quarantined, CI runs neither, and the hosted runners have no GPU for them anyway.

The SDK pin is `global.json`'s, with roll-forward disabled, and every workflow installs it through `setup-dotnet`. Upgrade the SDK and the lock files together with `puck locks --update` across the whole solution, and update the Dockerfile's SDK image tag in the same change. The Functions app builds with the Azure Functions MSBuild SDK, which `global.json` pins and which supports .NET 11.

### Which CI checks the local gate runs

Every cheap static check a workflow runs is also a step of [`puck gate`](../reference/cli.md#puck-gatethe-change-scoped-gate), where it fails in seconds. When a workflow gains such a check, the gate gains the step in the same change.

| CI step | Workflow | Gate step |
|---|---|---|
| `dotnet restore Puck.slnx --locked-mode` | `artifacts.yml`, `format.yml` | `locks` (`puck locks --check`) |
| `dotnet build src/Puck.Azure.Resources/bootstrap.cs -c Release` | `artifacts.yml` | `bootstrap` |
| `dotnet build Puck.slnx -c Release --no-restore` | `artifacts.yml`, `format.yml` | `build` |
| `puck shaders generate --check` | `format.yml`, `verify.yml` | `shaders generate` |
| `puck shaders function-memory --tree src/Puck.SdfVm/Assets/Shaders/Sdf` | `verify.yml` | `shaders function-memory` |
| `puck schema`, `registry`, `wasm-stdlib`, `architecture` and `branding --check` | `verify.yml` | the step of the same name |
| `puck pull-request format` | `format.yml` | `format`, over the change's C# and `.puck` sources |
| `puck docs links` | `verify.yml` | `affected`, when the change touches a corpus page or a C# source, or deletes a file |
| The test assemblies, the Linux world tests and the formatter laws | `build.yml`, `verify.yml`, `format.yml` | `affected`, for the suites the change reaches, with the same CPU selection; it also runs the `BuildTree` laws, and `--gpu` adds the device laws |

The gate leaves out runs, packages and other platforms: the emulator batteries, the WebAssembly harness, the Linux SPIR-V comparison, the published World's startup check, `puck nuget pack` and `smoke`, DocFX, Bicep, container images and deployment. Every restore is locked locally as in CI (`RestoreLockedMode` in `Directory.Build.props`), so a reference change fails the first local build, and [`puck locks`](../reference/cli.md#puck-locksrestore-lock-files) re-records the lock files.

## Automatic PR formatting

`format.yml` builds the pull request's own CLI and the solution, and `puck pull-request format` formats only the added or modified C# and `.puck` sources (never generated code or `experimental/`), checks that a second pass changes nothing, and recompiles when formatting changed files. Its **Formatting** check fails while a fix is needed; make it a required status check, since workflow YAML cannot.

For a branch in this repository, `format-submit.yml`, a `workflow_run` job on the default branch with the write token, runs `puck pull-request submit-format`, which reads the formatter's artifact as data and appends a `style: apply Puck formatting` commit through GitHub's atomic `expectedHeadOid` operation, so a stale run cannot overwrite a newer push. Only default-branch code ever holds the write token. A push made with `GITHUB_TOKEN` starts no workflow, so the submitter then dispatches formatting and a validation-only Release Azure for the branch. Pull before continuing work locally.

A fork's pull request gets the same check and a `puck-format` artifact holding `format.patch`, kept for seven days. Apply it with `git apply --check format.patch`, then `git apply format.patch`, and commit. Locally, in a clean checkout at the PR head, `puck pull-request format <base-sha> <head-sha> --output artifacts/format` prepares the same artifact without committing.

## Claude in CI

Three workflows run Claude Code with no Anthropic secret: each exchanges its job's GitHub OIDC token for a short-lived Claude API token through workload identity federation, with the identifiers in the `claude-federation` action. The federation rule accepts only jobs whose ref is `main`, so pull request events, forks included, cannot mint a token; a refused exchange returns `401`, and the Claude Console's authentication history names why.

- **Claude** (`claude.yml`) answers a write-access user's `@claude` in an issue or PR conversation, through the Claude GitHub App.
- **Diagnose CI failures** (`claude-ci-failure.yml`) reads a failed run of Release Azure, the formatting check or the NuGet release and reports its cause once, as a `ci-failure` issue or a comment on the open one. It changes nothing.
- **Run skill evals** (`skill-evals.yml`) runs `puck evals run` for one skill at a chosen `revision`, capped by `max-cost-usd`.

## Dependency updates

`deps.yml` runs every Monday and on dispatch: [`puck deps update`](../reference/cli.md#puck-depsupdate-external-dependencies) moves the NuGet packages (through `puck locks`), the npm manifests and locks, the SDK pin with the Dockerfile's SDK image, `.config/dotnet-tools.json` and the Actions SHA pins, and `puck deps submit` force-pushes the result to `deps/update` and opens or refreshes one pull request whose description lists what moved and a **Held** table of what a declared range or pin kept back. A scheduled run stays inside declared ranges; a dispatch with `major` crosses them. The submitter dispatches the formatting check and Release Azure's validation for the branch, and merging is the owner's. The repository setting **Allow GitHub Actions to create and approve pull requests** must be on. The verb does not move the Node.js version, the native toolchain pins in `setup-dxc` and `setup-toolchains`, or base images other than the SDK's.

## Shared repository tooling

Repository tools and the bootstrap file app find the checkout through `build/RepositoryPaths.cs`, so a tool built in one checkout acts on the one it runs from, never on a compiler source path such as `/_/` ([`tooling-files`](../../.claude/skills/tooling-files/SKILL.md)). To validate packages as the producer does, run `puck nuget pack --output artifacts/packages` from the root into an empty directory: it packs every `IsPackable` project and opens the packages to check identities, symbols, README, licence, icon and dependency closure.

The full local build, with DXC on `PATH`:

```powershell
dotnet workload install wasm-tools
$env:CI = 'true'
dotnet restore Puck.slnx --locked-mode
dotnet build Puck.slnx -c Release --no-restore
dotnet test --solution Puck.slnx -c Release --no-build --max-parallel-test-modules 1
```

Publish the browser project with [its own command](../../src/Puck.World.Browser/README.md#build-and-publish); a global `-r browser-wasm` would change the shared libraries' lock graphs.

## The CLI used by CI

`ByteTerrace.Puck.Cli` is a .NET tool package with the command `puck`. There is no CI pin: every job but the artifact producer installs the run's own candidate through `setup-puck`, from this run's `nuget-packages` artifact or a local package directory, into a fresh `.tmp/puck-ci` with an exclusive feed, and checks `puck --version`. A failed install fails the job; nothing falls back to a source build. The producer runs the assembly its solution build just compiled (`dotnet src/Puck.Cli/bin/Release/net11.0/Puck.Cli.dll`), so a release compiles and packs the CLI once. The exceptions are the formatting workflows, which pack the PR's or the default branch's CLI, and the host release, which publishes the CLI self-contained for the worker's runtime (`puck world host build`). After a NuGet release containing the CLI, `puck nuget verify-published` installs the published version and runs it.

## Publish

The shared `Version` in `build/Packaging.targets` names the release (`major.minor.patch`, optionally with a lowercase prerelease suffix such as `1.2.0-rc.1`), and every selected package gets it. A package left out of a batch keeps its last published version.

Publishing is the owner's action. Bumping the version or merging does not upload anything: run **Release NuGet packages** on `main` with `packages` set to `all`, a full package ID or comma-separated IDs. `publish` defaults to false, which validates and prepares artifacts without a tag, release or upload.

```sh
gh workflow run publish.yml --ref main -f packages=ByteTerrace.Puck.Maths -F publish=false
gh workflow run publish.yml --ref main -f packages=all -F publish=true
```

`puck nuget gate` checks the source commit belongs to `main`'s history, and `puck nuget prepare` selects exactly the requested IDs. An omitted internal dependency must already be on NuGet.org at the shared version, or preparation fails naming it; the workflow never widens a selection. The `nuget-release` artifact holds the selected packages and a `release.json` of version, commit, checksums and dependencies, which the publisher verifies and uploads in dependency order, without rebuilding, once the test, verification, documentation and browser jobs pass. Before the first upload it reserves the tag `v<Version>` at that commit, so a different commit needs a new version. Retry with GitHub's rerun; to publish another batch at the same version after `main` moved, dispatch from the tag (`--ref v1.2.0`). Uploads are not transactional: a retry skips versions already published.

[NuGet Trusted Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing) exchanges the job's OIDC token for a short-lived key, so no API key is stored. Setup the YAML cannot do:

- The `NuGet` environment and the ByteTerrace Trusted Publishing policy agree on this repository, `publish.yml` and the environment name. The policy is scoped to `ByteTerrace.Puck.*` and allows new packages as well as new versions for a first release. The environment's deployment rules allow `main` and `v*` tags, and `v*` tags are protected against change and deletion.
- Branch protection requires the build, package and verification jobs and the formatting check.

Hosted validation proves no GPU behaviour or end-user install. [`puck qualify`](qualification.md) qualifies the published World on a GPU machine, and `puck canary self-update` exercises a signed local install, update and rollback with development keys.

### The player channel

The consumer build is a signed release on the `player` channel under the deployment's official content, `<officialContentBaseUrl>/releases` ([decision](../decisions/runtime-and-delivery.md#the-player-channel)). Release Azure's `player` job runs after a deploy, and nothing waits on it:

1. `puck world player worlds/official --no-bake …` assembles the folder: the self-contained engine, the launcher, the deployment's sign-in provider and the sign-in file the deploy wrote, the compiled package, kernels, cartridges and device-free caches.
2. `puck world caches fetch --store "$PLAYER_CHANNEL_URL"` takes each backend's mesh cache set whose bake identity matches this build and which was produced for the groups this world plans, verifying every mesh. With `--wait` it looks again each minute, so a set finished after the push still ships; after that the job warns and ships without it, and players derive what is missing.
3. `puck publish … --bootstrap launcher` writes the unsigned tree, with the installer at the stable `<channel>/<rid>/` path.
4. `puck channel push --host azure` signs the manifest with the channel root key from the deployment vault and uploads the objects the store lacks, manifest last. The version is `0.1.<run number>`.

The cache sets come from a GPU machine (the lead's), once the code they carry is final, since a set fits only builds with its mesh bake identity:

```sh
puck world player worlds/official --output <folder> --target rtx2060@1920x1080 --target rtx4070@2560x1440
puck world caches produce <folder> --host azure
```

`world player` fills the store with every detail tier the world's spawn points draw, then boots each target as a player's build does; it marks the folder incomplete when a boot does not settle or a check boot bakes, naming what held it or what it missed, and `produce` refuses an incomplete folder. Run the fill under `puck lease gpu --cold`. `produce` uploads only the meshes the store lacks, from the repository root with the Azure extension installed, as the Azure CLI's account. That account needs **Storage Blob Data Contributor** on the official-content container, conditioned to the `public/puck/official/releases` tree (the deployment's `officialContentPublisherCondition` with that path), which the owner grants once.

Every Azure run's `player-caches` job runs `puck world caches status worlds/official --build artifacts/world --store "$PLAYER_CHANNEL_URL"` and warns, without holding anything, when a backend's set is missing or stale. `produce --to <directory>` writes a local store instead, and `puck channel push --to <directory> --signing-key <file>` with `puck official serve --tree <directory>` mirrors a channel locally for testing the installer.

## Azure production deployment

`Puck.Cli.Azure` contributes the `azure` release host and the `puck azure` verbs (`--help` lists them). Install it locally with `dotnet publish src/Puck.Cli.Azure -c Release -o extensions/Puck.Cli.Azure`; CI installs the run's `cli-azure-extension` artifact through `setup-puck`. `puck azure` reads and writes the checkout's `artifacts/` by their place in the checkout, wherever it runs from.

**Identity.** The `Puck` GitHub environment supplies `AZURE_CLIENT_ID`, `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID` for the one CI identity, `bytrcidpzzz`. The identity team creates it, its federation, its delegated roles and its Graph grants outside CI; the [bootstrap process](../../src/Puck.Azure.Resources/README.md#bootstrap-process) holds that deployment access contract. CI refreshes its OIDC login before each long phase, because a cached token does not outlive the GitHub assertion (`AADSTS700024`). The optional `WORLD_MCP` environment variable holds the [remote MCP policy](../../src/Puck.Azure.Resources/README.md#remote-mcp); after a deploy, `puck azure test-world-mcp` checks it with the operator's own token.

**Infrastructure.** `puck azure build-infrastructure` compiles offline from the pattern modules in `src/Puck.Azure.Resources/avm`. Trusted builds then run `puck azure check-template-specs`, which refuses a pattern whose pinned Template Spec version is unpublished or differs from its source; `puck azure publish-template-specs` (the owner or the lead) publishes or republishes one. One concurrency lock covers reconcile and deploy, and a run first checks its commit is still the branch tip and every artifact's hash. The reconcile records a what-if plan, refuses any resource deletion, and is skipped when the compiled template and parameters hash to the identity the last successful `puck-production-platform` deployment recorded; a change made in Azure by hand needs a manual run with `full-reconcile` (`deploy-infrastructure --full`). Before the apply, `FrontDoorRuleOrders` moves live Front Door rules out of the orders the template declares, since Front Door refuses two rules at one order.

**Website.** The bundle's site is published to `$web` with AzCopy: content-hashed `assets/` first, then the tree without deletion, then a deletion pass that keeps the last distinct release's hashed files, then the `release.json` marker. Front Door's `portal` rule set caches hashed directories for a year as `immutable`, serves everything else `no-cache`, and `release.json` `no-store`; nothing is purged. Set `AZCOPY_AUTO_LOGIN_TYPE=AZCLI` and `AZCOPY_TENANT_ID` to run `publish-static` locally. Live checks then request the marker, shell, entry points, federation manifest and every hashed script through Front Door.

**The world worker.** The primary world, `official`, runs on one worker of the Flexible scale set `bytrcvmssp000` at `play.puck.byteterrace.com`, UDP 7825, behind a static IP and load balancer. The worker runs at Spot priority while `compute.spot` is set in `main.bicepparam`; a fixed-count autoscale setting recreates an evicted worker when capacity allows, and the world is offline until then. It does not claim continuous availability or more than one worker.

The `host-release` job builds the host release (`puck world host build worlds/official --tls-front`; it lays out the packages the official world reads under `worlds/<package>/` as `puck world player` does, and composes the hosted documents into `worlds/official`, the silo's `documentDirectory`), writes the `server` channel tree, signs a copy with a throwaway root, installs it as a worker does (`puck world host fetch`), boots it twice against a fixture store (`puck azure test-world-host --install`) and rehearses a first deployment through it (`puck world release rehearse --install`). The deploy signs and pushes the tree to the `server` channel; the worker's VM extension installs it into `/opt/puck/world` and runs `puck world host install`, which writes the configuration, credentials, sandboxed units and firewall rules and waits for private health ([hosting machines](../decisions/runtime-and-delivery.md#hosting-machines)). The deployment is the one place that binds every interface (`AzureCommand.DeploymentListenAddress`); everything else listens on loopback.

**Hosted data.** A deploy follows `worldSiloHostedData` in `main.bicepparam` ([releases](../decisions/runtime-and-delivery.md#releases)). While it is `scratch`, `puck world release deploy` qualifies the candidate on a fresh fixture while the serving world runs, then deletes the group's compute and hosted data and bootstraps the new release; a qualification failure leaves the serving world alone. Only `durable` runs the maintenance transaction: the source drains and saves protected roots, the candidate starts with admission closed, and the coordinator commits and opens admission or recovers the source. Under `durable`, a definition change outside metadata or an undecodable checkpoint resets the world's state with a `reset:` history entry. `puck world release rehearse --mode durable` keeps that path proven locally; run it before a change to the release transaction, the silo's release routes or the root store reaches `main`.

The silo writes its logs and narration to Application Insights through the `azure.monitor` telemetry sink (`AzureMonitorTelemetrySink`), so a worker a failed deploy deletes leaves its evidence; a local silo uses the `file` sink.

### World maintenance and recovery

Run these from the repository root with the deployment's outputs and Azure credentials; the release verbs sign in through `AzureAmbientCredential`, which prefers your own sign-in. The [CLI reference](../reference/cli.md#automation-commands) states what each `puck world release` verb reports and refuses. A deploy ends any other release's pending operation first (`WorldReleaseCoordinator.SupersedeAsync`) and closes an open rollback window; rollback is the operator's and does neither, so finish pending work first.

1. Inspect `puck world release status`.
2. Let Release Azure deploy the candidate, or run `puck world release deploy artifacts/world-release`.
3. Expect a maintenance interruption. Afterwards check `puck world release status --json` for the intended active release, open admission and no unfinished work, and keep the operation ID and qualification evidence.
4. Reconnect and check player progress. To withdraw the release, run `puck world release rollback` with a fresh `--operation` and check again; it refuses when current state is incompatible with the predecessor.
5. Optionally close the rollback window with `puck world release finalize`; the next deploy closes it anyway.

To rewind deliberately, take `puck world release checkpoint` while the group serves and keep its request ID; `puck world release restore <request-id>` previews the point, and `--discard-progress` applies it to the whole group, protecting current state first.

After a disconnect, cancellation, failed command or controller restart, start with `status`: a lost response does not say whether the commit happened, and no exit code authorizes a manual storage change. Then `resume`, or deploy the next release:

| Durable status | What resume does | What a deploy of another release does first |
|---|---|---|
| `Prepare` | Rechecks the pending inputs; the source has not drained. | Abandons the operation. |
| `Drain` | Finishes the drain and protected capture. | Finishes the capture, then recovers the source. |
| `Activate` or `Verify` | Continues activation and verification, or recovers on failure. | Recovers: stops the candidate, restores the protected roots and admits the source. |
| `Recover` or `RecoverActivate` | Restores and admits the protected source. | Finishes that recovery. |
| `Commit`, admission closed | Resumes the committed target and opens admission. | The same, and refuses with its cause if it cannot, holding every later deploy until that is fixed. |
| Admission open, nothing pending | Nothing; the response may have been lost after success. | Accepts the active release and closes its rollback window. |

If resume refuses, keep its diagnostic and operation ID, fix the named cause and resume again. Never choose an image by hand, replace authority pointers or clear the group record.

### Hosted worker runtime

- **Health.** `/healthz` withdraws load-balancer readiness when simulation progress, checkpoint freshness or journal persistence fails, and stays withdrawn on a managed worker until its release commits. `/livez` reports simulation progress alone, so a storage outage does not get a worker holding unsaved state replaced; Azure's Application Health extension probes `/livez/azure`, which answers in its `ApplicationHealthState` JSON form.
- **Draining.** The lifecycle extension watches Azure Scheduled Events and drains on notice: all rows freeze at one pump boundary, ingress closes, and final checkpoints are written. A reboot gives 15 minutes' notice and a Spot eviction 30 seconds ([event scheduling](https://learn.microsoft.com/en-us/azure/virtual-machines/linux/scheduled-events#event-scheduling)), so recovery from the last checkpoint and journal must also hold for abrupt termination. Qualify a Spot worker with `az vm simulate-eviction`.
- **Isolation.** The silo unit runs as the unprivileged `puck` account with a read-only system, private temporary files and devices, no capabilities, a system-call filter, and its keys as systemd credentials. The silo identity `bytrcidp008` has only the custom `Puck World Store` role on its own container: read, create and write, no delete. CI passes the signing keys and the pin of the retained deployment inputs in the protected VM extension settings, and admits its runner to the vault firewall only for the run.
- **Sign-in.** Members of ByteTerrace API Users may join, up to sixteen network players. Players sign in at the silo's issuer, whose root key is the vault secret `puck-world-issuer-root` ([the deployment's issuer](../decisions/runtime-and-delivery.md#the-deployments-issuer)); the `world-authentication.json` artifact names the provider and pins the server's key, and the player channel ships it ([connecting](../../src/Puck.World/README.md#usage)).
- **Log volume.** Log Analytics bills per ingested gigabyte, so `main.bicep` keeps storage diagnostics to writes and deletes, probes Front Door origins at its longest interval, drops the Functions host's own runtime metrics at ingestion (`hostRuntimeMetricNamePrefixes`), and caps a day with `logAnalyticsWorkspace.dailyQuotaGb`; the hosts log at `Warning` (`Puck` at `Information`) and rate-limit traces.
- **Registry.** ACR uses `AbacRepositoryPermissions`: CI pushes through Repository Contributor, and each runtime identity reads only its own repository. Incremental Bicep deployments remove no grant, so a broad existing grant is removed by hand.

Resource names and settings come from `main.bicepparam`, following the [naming conventions](../../src/Puck.Azure.Resources/README.md#naming-and-module-configuration).

## Repository automation

Maintained repository automation is a verb on the one `puck` root (`src/Puck.Cli/PuckRootCommand.cs`), never a script or inline PowerShell in a workflow. Workflows orchestrate `puck` verbs and the bash composite actions under `.github/actions/`. Builds install no Git hooks and change no Git configuration. The [harness hooks](../../.claude/hooks/README.md) in `.claude/hooks/`, registered for Claude, Codex and Antigravity, run inside an agent's harness and are the one exception; [C# file apps](contributing.md#c-file-apps) covers the bootstrap file app and the candidate installer's file-based bootstrap.
