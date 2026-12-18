---
name: azure-infra
description: >-
  Use when modifying src/Puck.Azure.Resources: Azure Bicep modules,
  bicepconfig.json, AVM Template Specs, bootstrap.cs, remote MCP TLS/Caddy, or
  puck azure verbs. Not for C# provider runtime.
---

# Azure infrastructure (`src/Puck.Azure.Resources`)

## Toolchain & commands

Requires Azure CLI + Bicep `v0.50.24` (pinned in `.github/workflows/azure.yml`) and .NET 11 for file-based `bootstrap.cs`:

```text
az bicep format --file <path>
puck azure build-infrastructure                  # offline lint + format check + compile (errors on warnings)
puck azure check-template-specs                  # verify published Template Specs match avm/ptn sources
puck azure publish-template-specs                # publish updated AVM Template Specs in dependency order
dotnet build src/Puck.Azure.Resources/bootstrap.cs -c Release -p:PublishAot=false
```

## Hazards & contracts that bite

- **`puck azure` is an extension verb:** It exists only with `Puck.Cli.Azure` installed at the checkout root (`dotnet publish src/Puck.Cli.Azure -c Release -o extensions/Puck.Cli.Azure`); a missing install, or one built from other sources than the CLI, is refused with that command ([extensions in the CLI](../../../docs/reference/extensions.md#extensions-in-the-cli)). Reinstall after pulling.
- **Error-level Bicep linting:** `bicepconfig.json` enforces almost every linter rule and compiler warning as an error. Suppress only proven false positives with `#disable-next-line` stating why. Order top-level sections consistently: `Imports`, `Types`, `Functions`, `Parameters`, `Variables`, `Resources`, `Outputs`.
- **Template Specs before app deploys:** Local `avm/ptn` patterns are referenced by relative path at compile time and tracked in `template-specs.json` for `bvm` Template Spec checks; bump manifest versions on contract changes and publish before dependent deployments.
- **Stable names & deterministic RBAC GUIDs:** Preserve existing `<prefix><abbrev>p<index>` resource names (use `PetName` tags for human labels). Role assignment names must stay on AVM's `guid(scopeResourceId, principalId, roleDefinitionId)` helper—Azure cannot rename or duplicate an existing assignment.
- **Bootstrap vs. CI boundary:** `bootstrap.cs` is operator-only and refuses to run in CI; CI never creates the deployment identity, edits its federation, or modifies Graph/Owner delegations. Put production values in `main.bicepparam`, never hardcoded in modules.
- **Remote MCP & TLS (`worldMcp.bicep` / Caddy):** Subnet/NSG rules (`WorldMcp` TCP 8443) are owned solely by the platform template, so enabling MCP needs a platform reconcile before `worldMcp.bicep` (`puck azure deploy-world-mcp --plan-only`) opens 8443. Caddy strips headers containing `_` or `.` and caps request headers at 16 KiB; `WorldHostTlsKeeper` serializes Let's Encrypt issuance via blob CAS locks to avoid weekly rate limits.
- **ACR quick builds:** Use `--source-acr-auth-id '[caller]'` under ABAC—never enable registry passwords.

Full infrastructure reference: [`src/Puck.Azure.Resources/README.md`](../../../src/Puck.Azure.Resources/README.md).

## Route adjacent work

| Skill | Use when the task involves |
|---|---|
| [puck-world](../puck-world/SKILL.md) | `Puck.World.Azure` C# provider, silo hosting, and `WorldHostTlsKeeper`. |
| [tooling](../tooling/SKILL.md) | `puck` CLI commands, release channels, and host packaging. |
| [dashboard](../dashboard/SKILL.md) | Web portal build deployed onto Azure Front Door/Storage. |
