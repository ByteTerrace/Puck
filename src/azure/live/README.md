# A live run on Azure

`nettrials live` ([trials](../../../tests/nettrials/README.md)) needs an account and a container, and an identity of the machine
that it runs on or tokens in variables. Two ways to give it that:

- `find.sh machine` and `find.sh vault` find what Puck has deployed already, show it and ask. They need `az`, signed in as
  somebody who may use it, and the program linked to `out/nettrials` for Linux and `out/nettrials.exe` for Windows.
- [`main.bicep`](main.bicep) describes a group of its own: an account with one container, a vault, an identity, the least
  roles, and, if it gets the address of the program, a container that runs it once as the identity. It has been compiled
  and never deployed.

| Resource | What it costs |
|---|---|
| storage account | the bytes kept, the requests, and what goes out: 256 MiB for each run |
| key vault, standard | each operation |
| identity, role assignments | nothing |
| container instance, if there is one | each second that it runs, with 1 core and 1 GB. It stops by itself. |

Look the prices up for the region before. `az group delete` on that group takes all of it away, and
`az keyvault purge` the vault, whose name stays taken for 7 days otherwise.

What an operator makes by hand, since Bicep does not have it here:

1. An application for the server, with the scope `user_impersonation`, the permission `user_impersonation` for Azure
   Storage with consent, and a federated credential: issuer `https://login.microsoftonline.com/<tenant>/v2.0`, subject
   the output `identityPrincipalId`, audience `api://AzureADTokenExchange`.
2. Without a consent the server can go on to a second application of yours, if that has the first one in its
   `preAuthorizedApplications`. `PUCK_LIVE_SCOPE` is then `api://<the second>/.default`.
3. For a page, the redirect of a single-page application, such as `http://127.0.0.1:18506/back`.
