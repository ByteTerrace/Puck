#!/bin/sh
# Tries the identity of a virtual machine, and a call on behalf of its caller, on a machine that is there. It goes by
# `az vm run-command`, as root, and takes away all that it put anywhere. The caller is whoever `az` is signed in as.
#
#   GROUP MACHINE       the resource group and the name of a Linux machine with a user-assigned identity
#   SUBSCRIPTION        theirs
#   IDENTITY            the client id of that identity, which the application trusts by a federated credential
#   TENANT CLIENT       the application
#   AUDIENCE            its identifier, such as `api://<client id>`, for which the caller has a token
#   ACCOUNT CONTAINER   where the program and that token lie for a minute, and FOLDER in it, such as `private/trials`
#   PROGRAM             `nettrials`, linked for Linux
set -eu
# Git Bash would take the id of a resource for a path.
export MSYS_NO_PATHCONV=1
az() { command az "$@" --subscription "$SUBSCRIPTION" --only-show-errors; }
run=$(od -An -N6 -tx1 /dev/urandom | tr -d ' \n')
# Beside the checkout, since `az` on Windows does not know the `/tmp` of a shell.
work=out/live-$$
mkdir -p "$work"
place="$FOLDER/$run"
blob() { what=$1; shift; az storage blob "$what" --account-name "$ACCOUNT" --container-name "$CONTAINER" --auth-mode login "$@"; }
remote() { az vm run-command invoke -g "$GROUP" -n "$MACHINE" --command-id RunShellScript --scripts "$1" --query 'value[0].message' -o tsv; }
tidy() {
  rm -rf "$work"
  for name in program caller; do blob delete --name "$place/$name" -o none 2>/dev/null || true; done
  echo "blobs left: $(blob list --prefix "$place/" --query 'length(@)' -o tsv)"
  remote "rm -rf /tmp/trials-$run; echo folders left: \$(ls -d /tmp/trials-$run 2>/dev/null | wc -l)" | grep 'folders left'
}
trap tidy EXIT
umask 077
az account get-access-token --resource "$AUDIENCE" --query accessToken -o tsv | tr -d '\r\n' > "$work/caller"
blob upload --name "$place/program" --file "$PROGRAM" --no-progress -o none
blob upload --name "$place/caller" --file "$work/caller" --no-progress -o none
until=$(date -u -d '+15 minutes' +%Y-%m-%dT%H:%M:%SZ)
# `--full-uri` encodes the slash behind the container as well, and the service answers 400 to that.
link() {
  signature=$(blob generate-sas --name "$place/$1" --as-user --permissions r --expiry "$until" --https-only -o tsv | tr -d '\r')
  echo "https://$ACCOUNT.blob.core.windows.net/$CONTAINER/$place/$1?$signature"
}
# Its key begins with this second by the clock here, which can be ahead of that of the service. So nothing goes to the
# machine before the service takes both links.
ready() {
  for _ in 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 19 20; do
    answer=$(curl -sS -I -o "$work/head" -w '%{http_code}' "$1" || true)
    if [ "$answer" = 200 ]; then return 0; fi
    sleep 3
  done
  echo "the service does not take a link: $answer"
  return 1
}
program=$(link program)
caller=$(link caller)
ready "$program"
ready "$caller"
cat > "$work/script" <<END
umask 077
mkdir /tmp/trials-$run && cd /tmp/trials-$run || exit 1
trap 'rm -rf /tmp/trials-$run' EXIT
curl -fsS -o nettrials '$program' && PUCK_LIVE_CALLER="\$(curl -fsS '$caller')" || exit 1
chmod 700 nettrials
export PUCK_LIVE_CALLER HOME=/tmp/trials-$run PUCK_LIVE_MACHINE=$IDENTITY PUCK_LIVE_IDENTITY=$IDENTITY
export PUCK_LIVE_TENANT=$TENANT PUCK_LIVE_CLIENT=$CLIENT PUCK_LIVE_SCOPE=https://storage.azure.com/.default
timeout 120 ./nettrials live /tmp/trials-$run 2>&1
END
remote "@$work/script"
