#!/bin/sh
# Finds what the live trials need in the resources that Bicep made for Puck, shows it, and asks before it goes on:
#
#   find.sh machine [yes]     the identity of the machine, and a call on behalf of whoever is signed in (on_machine.sh)
#   find.sh vault [yes]       a vault that is there for some minutes (vault.sh)
#
# Up to the question it only reads. Where nobody can answer it, as behind a `!`, `yes` at the end is the answer. The
# programs are `out/nettrials` for Linux and `out/nettrials.exe` for Windows.
set -eu
# Git Bash would take the id of a resource for a path.
export MSYS_NO_PATHCONV=1
what=${1:-}
answer=${2:-}
case "$what" in machine|vault) ;; *) echo 'find.sh machine|vault [yes]'; exit 2;; esac
here=src/azure/live
cd "$(dirname "$0")/../../.."
az() { command az "$@" --only-show-errors; }
one() { tr -d '\r' | head -n 1; }
# Of an id 4 letters, and nothing of a token or a signature.
hide() { sed -u -E 's/([0-9a-fA-F]{4})[0-9a-fA-F]{4}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}/\1.../g; s/eyJ[A-Za-z0-9._-]+/<token>/g; s/sig=[^& "]+/sig=.../g'; }
echo 'Looking, which changes nothing ...'
SUBSCRIPTION='' ; MACHINE='' ; GROUP=''
for each in $(az account list --query "[?state=='Enabled'].id" -o tsv | tr -d '\r'); do
  row=$(az vm list -d --subscription "$each" --query "[?tags.Application=='Puck' && tags.ManagedBy=='Bicep' && powerState=='VM running' && storageProfile.osDisk.osType=='Linux' && identity.userAssignedIdentities].[name,resourceGroup] | [0]" -o tsv 2>/dev/null | tr '\r\n' '  ' || true)
  set -- $row
  if [ $# -ge 2 ]; then SUBSCRIPTION=$each; MACHINE=$1; GROUP=$2; break; fi
done
[ -n "$SUBSCRIPTION" ] || { echo 'No running machine with the tags of Puck was found.'; exit 1; }
say() { printf '  %-22s %s\n' "$1" "$2"; }
found() {
  say subscription "$(az account show --subscription "$SUBSCRIPTION" --query name -o tsv | one)"
  say group "$GROUP"
  if [ "$what" = machine ]; then
    say machine "$MACHINE"
    say 'its identity' "$IDENTITY"
    say application "$CLIENT"
    say tenant "$TENANT"
    say 'token of the caller for' "$AUDIENCE"
    say 'storage account' "$ACCOUNT"
    say container "$CONTAINER, under $FOLDER/"
  fi
}
if [ "$what" = machine ]; then
  me=$(az ad signed-in-user show --query id -o tsv | one)
  TENANT=$(az account show --subscription "$SUBSCRIPTION" --query tenantId -o tsv | one)
  IDENTITY='' ; CLIENT=''
  for id in $(az vm show --subscription "$SUBSCRIPTION" -g "$GROUP" -n "$MACHINE" --query 'keys(identity.userAssignedIdentities)' -o tsv | tr -d '\r'); do
    who=$(az identity show --ids "$id" --query principalId -o tsv | one)
    for app in $(az ad app list --show-mine --query '[].appId' -o tsv | tr -d '\r'); do
      trusts=$(az ad app federated-credential list --id "$app" --query "length([?subject=='$who'])" -o tsv | one)
      if [ "$trusts" != 0 ]; then IDENTITY=$(az identity show --ids "$id" --query clientId -o tsv | one); CLIENT=$app; fi
    done
  done
  [ -n "$CLIENT" ] || { echo 'No application of yours trusts the identity of the machine.'; exit 1; }
  AUDIENCE=$(az ad app show --id "$CLIENT" --query "identifierUris[?starts_with(@,'https:')] | [0] || identifierUris[0]" -o tsv | one)
  # Each user has a container of their own, whose name is their object id.
  ACCOUNT='' ; CONTAINER=$me ; FOLDER=private/puck-identity-test
  for each in $(az storage account list --subscription "$SUBSCRIPTION" -g "$GROUP" --query "[?tags.Application=='Puck'].name" -o tsv | tr -d '\r'); do
    there=$(az storage container exists --subscription "$SUBSCRIPTION" --account-name "$each" --name "$me" --auth-mode login --query exists -o tsv 2>/dev/null | one || true)
    if [ "$there" = true ]; then ACCOUNT=$each; break; fi
  done
  [ -n "$ACCOUNT" ] || { echo 'No storage account there has a container of yours.'; exit 1; }
  PROGRAM=out/nettrials
  export SUBSCRIPTION GROUP MACHINE IDENTITY TENANT CLIENT AUDIENCE ACCOUNT CONTAINER FOLDER PROGRAM
  script=on_machine.sh
else
  NETTRIALS=out/nettrials ; [ -f out/nettrials.exe ] && [ -n "${SYSTEMROOT:-}" ] && NETTRIALS=out/nettrials.exe
  PROGRAM=$NETTRIALS
  export SUBSCRIPTION GROUP NETTRIALS
  script=vault.sh
fi
[ -f "$PROGRAM" ] || { echo "There is no $PROGRAM in $(pwd): it has to be linked first."; exit 1; }
found | hide
if [ "$what" = machine ]; then
  echo "This puts the program and a token of yours for that application there for a minute, runs the program once on the machine as root, and takes all of it away."
else
  echo "This makes one vault and one role on it in that group, runs the trials, and deletes and purges both."
fi
if [ "$answer" != yes ]; then
  if [ -t 0 ]; then printf 'go on? (y/n) '; read -r answer; else echo "Nothing was done. To go on, run the same line with \`yes\` behind it."; exit 0; fi
fi
case "$answer" in y|yes) ;; *) echo 'Nothing was done.'; exit 0;; esac
sh "$here/$script" 2>&1 | hide
