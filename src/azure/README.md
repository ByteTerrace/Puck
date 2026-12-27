# Azure

Sign-in with Entra ID, Blob Storage and Key Vault, on the [interface](../../spec/identity.md) of the standard modules.
Not for use in a world.

```puck
let who = stack(Credentials.Credential)
let box = stack(Storage.Box)
let is_done = AzureChains.usual(&j, &who, &stack(AzureChains.Options))
    and AzureBlobs.open(&j, &box, "https://<account>.blob.core.windows.net", "saves", &who)
    and Storage.upload_file(&j, &box, "a.bin", "out/a.bin", &stack(Storage.How), &thing)
```

Texts and lists that go into a call live in the memory of the job: `j.room.copy(stack([...]))`.

Three whole programs: [a file from a server](../../examples/guide/upload/upload.puck),
[the same from a page](../../examples/guide/page/page_upload.puck), and
[a server that reads for its caller](../../examples/guide/server/downstream.puck).

## Which credential

| For | Take |
|---|---|
| a server on Azure, as itself | `AzureChains.usual`, or `ManagedIdentities.user_assigned` with the client id |
| a server on Azure, as an application | `EntraApps.with_managed_identity`, or `EntraApps.of_workload` in a pod, then `Entra.client_credentials` |
| a server that calls others for its caller | the same application, then `Entra.on_behalf_of` |
| a page | `Entra.browser` |
| any other program with a user in front of it | `Entra.device_code` |

An application proves itself by a federated credential: it trusts the managed identity of a host or the workload identity
of a pod. There is no secret and no certificate. So on behalf of a caller, and as an application, a program runs where
one of the two is. Somebody at a desk takes a device code, or the stand-ins of the
[trials](../../tests/nettrials/README.md).

`AzureChains.usual` asks the workload identity, then the managed identity, and last a user by a device code, if the
program hands over a way to show it. One that the host does not have is passed over. Any other failure ends the search.
The one that worked is the only one asked from then on. If none did, the failure says why, one after the other.

- `Entra.Options.shows_code` is the address of a function that shows the code. It reads it with
  `EntraDevice.prompt_at`. Without one the program says it on its console.
- Each user has a credential of their own. `Entra.sign_out` forgets that one user. End their requests before.
- `Entra.Options.lasts` with `Credentials.keep_in` keeps a user signed in for the next start of the program.
- A service can name a tenant for its tokens. A credential with a tenant of its own asks another one only if
  `allowed_tenants` has it.
- Any `https` host can be the authority: `EntraTenants` has the names for the public cloud, the US government and
  China. A proof goes to that host alone.

## Links

`Storage.link` signs by the key of an account if the credential is one, else by a user delegation.
`AzureBlobs.delegated_link` also takes an address range, a correlation id, and whom the link is for. The service only
writes that agent (`saoid`) into its log and does not check it.

## What a page needs

- The application is registered as a single-page application, with the exact address of
  [`back.html`](../net/web/back.html) as a redirect. A sign-in by leaving the page needs the address of the page itself.
- The account has a CORS rule for the origin of the page: the methods `GET`, `HEAD`, `PUT` and `DELETE`; the request
  headers `authorization`, `content-type`, `if-match`, `if-none-match` and `x-ms-*`; and the exposed headers `etag`,
  `content-range`, `content-length`, `last-modified`, `retry-after`, `www-authenticate` and `x-ms-*`. The
  [module for the trials](live/main.bicep) has such a rule.
- The user has a role on the container, and the application the permission `user_impersonation` for Azure Storage.
- The redirect page must not send `Cross-Origin-Opener-Policy`.
- A page reaches neither a key vault nor a device code: those services answer no other origin.

## Trials

[The trials](../../tests/nettrials/README.md) say how to run all of it, and [`live`](live/README.md) what a real account needs.
