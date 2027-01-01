# Puck.Azure.Resources

Puck.Azure.Resources defines the Azure infrastructure used by Puck's hosted applications. Its infrastructure-as-code (IaC) modules describe network boundaries, identity, storage, delivery, and application services.

## Capabilities

- *Zero Trust:* Uses one CI deployment identity and scoped runtime permissions, including repository ABAC, with managed identities and OIDC.
- *Virtual Networking:* Supports private endpoints, subnet integration, and service-specific network restrictions.
- *HTTP Delivery:* Uses Azure Front Door with Web Application Firewall (WAF); the world silo exposes QUIC separately.
- *Dynamic DNS:* Automatically maintains both public and private DNS zones.
- *Azure DevOps Integration:* Includes managed agent pools to provide self-hosted CI/CD agents that can securely deploy into the virtual network.
- *Serverless Compute:* Uses Azure Functions Flex Consumption for scalable, event-driven API logic.

## Architecture

```mermaid
graph TB
    AzureDevOps(["🔗 dev.azure.com/&lt;org&gt;"])
    Internet(["🌐 Internet"])

    FrontDoor(["🛡️🚪 Front Door + WAF"])
    DnsApi(["🔗 api.&lt;domain&gt;.com"])
    DnsDevOps(["🔗 devops.&lt;domain&gt;.com"])
    DnsPortal(["🔗 portal.&lt;domain&gt;.com"])
    FunctionApp(["⚙️ Function App"])
    RedisCache(["🪣 Redis Cache"])
    StorageAccountFunction(["🗄️ Storage Account (Function)"])
    StorageAccountPublic(["🗄️ Storage Account (Public)"])
    ConfigurationStore(["🎛️ Configuration Store"])
    KeyVault(["🔐 Key Vault"])
    DevOpsPool(["🖥️ DevOps Pool"])

    subgraph Networking ["🖧 Virtual Network"]
        DevOpsPoolSubnet(["🕸️ DevOps Pool Subnet"])
        FunctionAppSubnet(["🕸️ Function App Subnet"])
        PrivateEndpointSubnet{{"🕸️ Private Endpoint Subnet"}}
        NatGateway(["🚪➡️ NAT Gateway"])
    end

    Internet --> FrontDoor
    FrontDoor --> DnsApi
    FrontDoor --> DnsDevOps
    FrontDoor --> DnsPortal
    DnsApi --> |🌐🔒 HTTPS| FunctionApp
    DnsDevOps --> |🌐🔒 HTTPS| AzureDevOps
    DnsPortal --> |🌐🔒 HTTPS| StorageAccountPublic
    FunctionApp -.-> |🕸️🔒 PE| ConfigurationStore
    FunctionApp -.-> |🕸️🔒 PE| RedisCache
    FunctionApp -.-> |🕸️🔒 PE| StorageAccountFunction
    FunctionApp --> FunctionAppSubnet
    ConfigurationStore -.-> |🕸️🔒 PE| KeyVault
    RedisCache -.-> |🕸️🔒 PE| KeyVault
    StorageAccountFunction -.-> |🕸️🔒 PE| KeyVault
    StorageAccountPublic -.-> |🕸️🔒 PE| KeyVault
    DevOpsPool <--> DevOpsPoolSubnet
    DevOpsPoolSubnet --> NatGateway
    FunctionAppSubnet --> NatGateway
    NatGateway --> Internet
```
## Prerequisites

- An [Azure](https://azure.microsoft.com/en-us/resources/cloud-computing-dictionary/what-is-azure) subscription with the permissions required to create a resource group and assign roles.
- An [Azure DevOps](https://learn.microsoft.com/en-us/azure/devops/user-guide/what-is-azure-devops) organization that is [integrated with Microsoft Entra ID](https://learn.microsoft.com/en-us/azure/devops/organizations/accounts/connect-organization-to-azure-ad) and a project that one has ownership rights to.
- [Azure CLI](https://learn.microsoft.com/en-us/cli/azure/what-is-azure-cli) installed.
- [PowerShell](https://learn.microsoft.com/en-us/powershell/scripting/overview) (`pwsh`) installed.

## Usage

Use the provided [📋checklist](./CHECKLIST.md) to help track your progress.

The current monorepo entry point is the
[Azure GitHub Actions workflow](../../docs/contributing.md).
It pins Bicep (`az bicep install --version` in `.github/workflows/azure.yml`)
and authenticates with the CI managed identity before checking that the
published, versioned Template Specs match the local `avm` sources. The `bvm`
alias in `bicepconfig.json` selects their subscription and resource group; the
templates themselves import the `avm` pattern modules from this directory, so
compiling them restores nothing from Azure. The
`main.bicep` template owns the existing production platform. Supply `actorsImage` as an immutable registry digest
when updating the shared platform with a new actor release.

The `.azure-devops/pipelines` definitions describe a standalone repository
deployment. Their checkout paths and service connections are not the GitHub
Actions deployment contract. A new platform still needs the identity
and access setup described in the [checklist](./CHECKLIST.md) and bootstrap below.

### Bootstrap process

#### 📦 *.NET*

The identity team runs [bootstrap.cs](./bootstrap.cs) from this directory with
.NET 11 and its operator credentials. It creates the CI identity and federation,
authors its constrained Owner delegation and Graph grants, and prepares the
groups, custom roles, Azure DevOps connection and Template Specs. It refuses to
run inside CI, and one-time repairs are an operator's, outside the repository,
never workflow steps. The [Azure workflow](../../docs/contributing.md)
consumes this setup under the deployment access contract:

- Bootstrap delegates an explicit set of deployment roles to service principals
  (the CI identity included) and the application user group. The set excludes
  Owner, Contributor and access administrator roles, and covers the custom World
  Store role before the silo identity exists. Existing Owner assignments are
  updated in place.
- The CI identity holds ACR Repository Contributor at resource-group scope, so
  the image jobs can push before platform reconciliation. That grant is CI's
  alone; runtime pull grants stay repository-specific.
- Application deployment references the CI identity as existing. Within the
  bootstrap delegation it assigns itself the declared data roles on App
  Configuration, Key Vault, ACR and the publishing containers; runtime
  assignments keep their resource scopes and ABAC conditions. CI never creates
  the identity, changes its federation, or manages its Owner condition or Graph
  grants.
- Reconciling the declared application permission assignments needs Microsoft
  Graph's `Application.Read.All` and `AppRoleAssignment.ReadWrite.All`, which
  Azure Owner does not provide. Bootstrap declares them beside
  `Application.ReadWrite.OwnedBy` and `GroupMember.Read.All`, and the
  infrastructure deployment checks the Graph grants before changing resources
  ([Microsoft's requirements](https://learn.microsoft.com/en-us/graph/api/serviceprincipal-post-approleassignedto?view=graph-rest-1.0)).

The script header lists its required platform arguments. For the existing Puck
GitHub environment, also supply:

```text
--managed-identity-name bytrcidpzzz
--github-credential-name 77854d2e-f1a3-4c91-bd8b-b05a5e2b9608
--github-subject repo:ByteTerrace@18753984/Puck@1271519029:environment:Puck
```

Reuse the existing credential name when reconciling federation. Compile without
executing setup using `dotnet build bootstrap.cs -p:PublishAot=false`; run setup
with `dotnet run --file bootstrap.cs --` followed by the required arguments.

### Naming and module configuration

Azure resource names follow `<prefix><resource abbreviation>p<index>` in the
production parameter file. For example, `bytrccap001` is the Actors Container App,
`bytrcvmssp000` is the world VM scale set, and `bytrcidp008` is its managed
identity. Existing resource names remain stable. Human names belong in `PetName`
tags, such as `Puck Actors` and `Puck World`. Shared `Application`, `Environment`
and `ManagedBy` tags are combined with resource-specific tags wherever supported.
DNS names and identity-owned blob container names retain their service contracts.

Role assignments use AVM's `guid(scopeResourceId, principalId, roleDefinitionId)`
formula, with the fully qualified role-definition ID also used in the assignment
properties. The resource-role-assignment helper supplies this default. Azure
cannot rename an assignment or create its duplicate under a new name, so an
assignment that exists under another name is an operator repair outside the
repository and CI. The bootstrap is the repeatable identity-team setup contract.

## Remote MCP

`main.bicepparam` accepts `BICEPPARAM_WORLD_MCP` as a JSON object with
`participants: [{ "subject": "<Entra user oid>", "grants": [] }]`, optional
`observations` in the [delegated format](../Puck.World.Azure/README.md#delegated-observations),
and optional `testLocations` for Azure availability probes. Null disables MCP.
Each participant explicitly receives Replica disclosure for the configured World;
the same list generates gateway access and authored OAuth admission. Empty grants
permit no World writes. Additional grants use the ordinary admission schema.
The root exposes delegated `user_impersonation` on the existing Entra application and
supplies the World managed identity's federated credential. The existing Function
onboarding endpoint and ARM delegation still require user consent.

The existing load balancer maps public TCP 443 to Caddy on 8443 (the official Linux
release `puck assemble host --tls-front` pins by its archive's digest). Caddy uses
ACME TLS-ALPN-01 to issue, renew and hot-swap the certificate, forwarding only to
the loopback MCP listener. That rule has its own TCP probe of 8443, not the world's
`/healthz` probe: a worker that finds no stored certificate obtains one through the rule
before its release commits, and `/healthz` answers 503 until then. The world subnet's
security group admits 8443 through a `WorldMcp` rule that `main.bicepparam` declares
whenever `BICEPPARAM_WORLD_MCP` is set. The platform is the only template that writes
that subnet and its group; [worldSiloCompute.bicep](./worldSiloCompute.bicep) only
references them, because each platform reconcile replaces the group's whole rule set.
Turning MCP on with `deploy-world-mcp` alone therefore opens 8443 only at the next
platform reconcile, which every release runs first. No DNS plugin, stored Azure
credential, PFX secret, port 80 listener or renewal restart is needed.

Caddy keeps its certificate, key and ACME account in `/var/lib/puck-tls`, a state
directory the silo's unit cannot reach. The TLS state keeper (`puck silo tls`,
`WorldHostTlsKeeper`, a systemd service beside Caddy) carries that state between workers through the world owner's private
container, at `private/puck/hosted/tls/<hostname>/state.json`, with the worker's own
managed identity, which already owns that container. Let's Encrypt allows five new
certificates per exact set of names in seven days, so a worker that issued on every
bootstrap, Spot replacement or priority change would lock the hostname out of TLS.
Caddy starts only after the keeper reports ready: the restored or local certificate
is outside Caddy's renewal window (the last third of its lifetime), or this worker
holds the issuance lease, a `lock` document beside the state that the keeper replaces
only by compare-and-swap. The keeper's systemd unit is the
one door. Caddy's unit is `Requisite=` on it and is never enabled itself, and the
keeper `Upholds=` Caddy, so systemd starts Caddy each time the keeper becomes ready,
including after a failed keeper start that systemd retried. A second worker that finds no
fresh certificate waits for the holder to store one, so a hostname issues once
however many workers start. The keeper then stores whichever certificate is newer,
so a renewal reaches the store, and a worker that sees another's renewal loads it
before its own renewal comes due (Caddy reads storage again before renewing).
Renewals Caddy makes with ACME Renewal Information are exempt from Let's Encrypt's
rate limits. The state blob is encrypted at rest by the storage service. It is
readable by every identity that can read the owner's container: the worker's, which
the World container on the host network can also reach through instance metadata,
and the publishing identity's container grant.
DNS must resolve to this load balancer and CAA policy must permit Let's Encrypt.
The release probe validates the public hostname and certificate before succeeding.
Azure availability tests check HTTPS readiness and seven days of certificate
lifetime every fifteen minutes, alerting the existing World hosting action group.

Caddy drops request header fields whose names contain `_` or `.`. It aborts a
request-body read or response write that makes no progress for a minute; the pauses
between streamed events don't count. Neither character appears in the headers the
MCP endpoint reads: `Authorization` and `Origin` in Puck's own code, and
`Mcp-Session-Id`, `MCP-Protocol-Version`, `Last-Event-ID`, `Mcp-Method` and
`Mcp-Name` in the MCP SDK. The SDK also reads `Mcp-Param-*` headers, but only for
tool parameters annotated `x-mcp-header`, and Puck's tools annotate none. Caddy and
the loopback listener both cap request headers at 16 KiB.

This avoids an additional paid gateway and network hop for the current single
worker. It does not turn the worker into a highly available cluster: the release
lane still refuses multiple authoritative workers. The CLI hosts MCP as a silo
extension in the same published image; base silo assemblies have no MCP dependency.
For an existing World platform, apply MCP policy through the shared
[worldMcp.bicep](./worldMcp.bicep) module without redeploying unrelated resources:

```powershell
# Set BICEPPARAM_WORLD_MCP to the participant/observation JSON above.
puck azure deploy-world-mcp --plan-only
puck azure deploy-world-mcp
```

The command resolves the existing API and World identity from deployed outputs,
checks the enabled delegated scope, retains the what-if plan and refuses deletion.
It installs the same identity trust and monitoring used by `main.bicep`, then
merges the resulting MCP policy into deployment outputs. Publish the candidate
image and run the ordinary release lane (`puck azure prepare-world-release`, then
`puck deployment deploy artifacts/world-release`) to apply runtime policy,
with its drain, persistence snapshot, verification and rollback. Later World
platform deployments preserve the newest successful MCP policy. An ABAC-enabled
ACR quick build needs `--source-acr-auth-id '[caller]'` to use the signed-in Entra
identity; do not enable registry passwords.

## The website at `puck.byteterrace.com`, `byteterrace.com` and `www.byteterrace.com`

The newer engine's website has these host names for itself. Its files lie in the container `puck-site` of the public
storage account, and the Front Door rule set `puckSite` leads them there. The rule set stands first on the
shared `portal` route and ends at these host names, so the other host names, `/api`, `/official` and `$web` stay as
they are. [puckSite.bicep](./puckSite.bicep) declares both and [main.bicep](./main.bicep) includes them, so a platform
reconcile keeps them.

[puckSite.cs](./puckSite.cs) builds the newest commit of the website's branch and hosts it. It needs git, .NET 11 and a
signed-in Azure CLI. From this directory:

```sh
dotnet run --file puckSite.cs -- build                 # build and stage; changes nothing in Azure
dotnet run --file puckSite.cs -- plan                  # say what the next steps would change
dotnet run --file puckSite.cs -- upload --apply        # container, rule set and files; no visitor sees them
dotnet run --file puckSite.cs -- check --before-route  # ask for the uploaded files through Front Door
dotnet run --file puckSite.cs -- route --apply         # show the website at its host names
dotnet run --file puckSite.cs -- check                 # ask the public addresses for every file
```

A later version takes `build`, `upload --apply` and `check`. `undo --apply` takes the rule set off the route, which
shows the old website there again and leaves the files. Front Door can take 15 minutes for a change of a route.

The files are stored compressed because Front Door compresses none of 8 MB or more, and the edge keeps none of them,
because the files of one build belong together and keep their names.

## Bicep sources

Compilation and local tests do not issue certificates, deploy resources or grant live consent.
Deployment choices belong in `main.bicepparam`. Typed configuration objects carry
names, tags, DNS settings, ports and capacity into modules. Deployment scripts use
the same configuration through Bicep outputs. Module sources retain protocol and
schema constants but contain no production-specific silo names or hostnames.

Bicep is held to the same bar as C#. [bicepconfig.json](./bicepconfig.json) sets
every linter rule to error, apart from the `use-description-*` rules (optional,
like CS1591), `what-if-short-circuiting` (principal IDs flow between modules by
design) and `use-recent-module-versions` (it reports unresolved version
metadata on the command line). It also fixes the formatter settings.
`puck azure build-infrastructure` lints and format-checks every source in this
directory first and fails on any diagnostic, compiler warnings included. Run
`az bicep format --file <path>` to fix formatting. Suppress a rule only with a
`#disable-next-line` that states why the finding is a false positive.
Sources group top-level declarations under `Imports`, `Types`, `Functions`,
`Parameters`, `Variables`, `Resources` and `Outputs` banners, in that order.

Public AVM references pin the latest published versions. Nothing refreshes them
automatically, so check a module's registry tags when touching it.
Reusable platform patterns live under `avm/ptn` and are imported by relative path.
They are also published as Template Specs, and the `bvm` alias selects the
`byteterrace` registry that holds them. Their source paths,
versions and dependency order are recorded in [template-specs.json](./template-specs.json).
Publish changed patterns before updating application deployments:

```powershell
puck azure publish-template-specs
```

Run that command from the repository root after authenticating Azure CLI and
installing the CI-pinned Bicep version. Bootstrap calls the same publisher.
The publisher compiles sources in dependency order, skips identical published
versions and republishes changed content under an existing version in place (a published version is greenfield: this repository's deployments are its only clients). The comparison
ignores the compiler's `_generator` stamp, so a Bicep upgrade alone needs no new
version. Bump the manifest
version when a pattern's contract changes. Application CI checks the pins without
bootstrapping identities: `puck azure check-template-specs` runs the same
comparison without publishing and refuses a pattern whose pinned version is
unpublished or differs from its source. `puck azure build-infrastructure` reads
none of them.

## Documentation

📚 [Engine manual](../../docs/README.md) · 🛠️ [Contributing](../../docs/contributing.md)

[Project board](https://dev.azure.com/byteterrace/0fdb7e64-61cc-4f63-b6aa-ee63e5426233/_boards/board/t/e42b904c-8125-438b-8415-988be75611ea/Stories/) · [Infrastructure release history](https://dev.azure.com/byteterrace/Koholint/_build/latest?definitionId=88&branchName=main)
