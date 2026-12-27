#!/bin/sh
# Tries Key Vault on a vault that is there for this alone: makes it, gives whoever `az` is signed in as the role
# `Key Vault Secrets Officer` on it, runs the trials, and takes the role and the vault away again, also out of the bin.
#
#   SUBSCRIPTION GROUP   where the vault goes for some minutes
#   NETTRIALS            the program, linked for this system
set -eu
# Git Bash would take the id of a resource for a path.
export MSYS_NO_PATHCONV=1
az() { command az "$@" --subscription "$SUBSCRIPTION" --only-show-errors; }
vault="puck-idtest-$(od -An -N5 -tx1 /dev/urandom | tr -d ' \n')"
place=$(az group show -n "$GROUP" --query location -o tsv | tr -d '\r')
me=$(command az ad signed-in-user show --query id -o tsv | tr -d '\r')
# Beside the checkout, since `az` on Windows does not know the `/tmp` of a shell.
work=out/live-$$
mkdir -p "$work"
tidy() {
  rm -rf "$work"
  az role assignment delete --assignee "$me" --scope "$id" --role 'Key Vault Secrets Officer' || true
  az keyvault delete -n "$vault" -g "$GROUP" -o none || true
  az keyvault purge -n "$vault" -l "$place" -o none || true
  echo "vaults left: $(az keyvault list -g "$GROUP" --query "length([?name=='$vault'])" -o tsv), in the bin: $(az keyvault list-deleted --query "length([?name=='$vault'])" -o tsv) (look for $vault if one is)"
}
id=$(az keyvault create -g "$GROUP" -n "$vault" -l "$place" --sku standard --enable-rbac-authorization true --retention-days 7 --query id -o tsv | tr -d '\r')
trap tidy EXIT
az role assignment create --role 'Key Vault Secrets Officer' --assignee-object-id "$me" --assignee-principal-type User --scope "$id" -o none
echo 'A new role takes some minutes until the vault knows it.'
sleep 180
PUCK_LIVE_VAULT_TOKEN=$(az account get-access-token --resource https://vault.azure.net --query accessToken -o tsv | tr -d '\r\n')
export PUCK_LIVE_VAULT_TOKEN
PUCK_LIVE_VAULT="https://$vault.vault.azure.net" "$NETTRIALS" live "$work"
