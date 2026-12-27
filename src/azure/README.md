# Azure

Sign-in with Entra ID, Blob Storage and Key Vault, on the [interface](../../spec/identity.md) of the standard modules.
Not for use in a world.

```puck
let who = stack(Credentials.Credential)
let box = stack(Storage.Box)
let is_done = AzureChains.usual(&j, &who, &stack(AzureChains.Options))
    and AzureBlobs.open(&j, &box, "https://<account>.blob.core.windows.net", "saves", &who, &stack(AzureBlobs.Options))
    and Storage.upload_file(&j, &box, "a.bin", "out/a.bin", &stack(Storage.How), &thing)
```

Texts and lists that go into a call live in the memory of the job: `j.room.copy(stack([...]))`.

Three whole programs: [a file from a desk or a server](../../examples/guide/upload/upload.puck),
[the same from a page](../../examples/guide/page/page_upload.puck), and
[a server that reads for its caller](../../examples/guide/server/downstream.puck).

## Which credential

| For | Take |
|---|---|
| a program that runs at a desk and on a server | `AzureChains.usual` |
| a server on Azure | `ManagedIdentities.user_assigned`, by the client id |
| a server that calls others for its caller | `AzureChains.app_with_machine` and `Entra.on_behalf_of` |
| a page, or a program with a user | `Entra.browser` |
| a program without a browser | `Entra.device_code` |
| a job of Azure Pipelines | `AzureChains.pipelines` |
| another cloud | `Entra.app_with_source` with a token from there |
| an application outside of all these | `Entra.app_with_certificate`, or `app_with_secret` |

The usual chain has the order of `DefaultAzureCredential`: environment, workload identity, managed identity, Visual
Studio, Visual Studio Code, Azure CLI, Azure PowerShell, Azure Developer CLI, a browser if asked for, and the broker.
`machine_last` puts the people first. `AZURE_TOKEN_CREDENTIALS` narrows it. Visual Studio Code and the broker need a
library of the vendor's and say so.

A token is wanted of the tenant of the credential. Another one that a service names has to be in `allowed_tenants`.

## An account under another name

The endpoint of a container can be that of Azure Front Door or of a domain before it. The program vouches for the name,
and whatever lets it in goes there and nowhere else. The [page of the module](azure_blobs.puck) says what to set up. What
is public, and what Front Door signs in to by itself, takes `Credentials.anonymous`.

## Links

A link is a user delegation SAS. The principal that opened the container gets a key for that from the service, which is
kept in memory for as long as it holds. Its role has to allow that on the account, as `Storage Blob Delegator` does, and
the link lets nobody do what the principal may not.

- `Storage.link` makes one for a blob or the container: what it lets do, how long, from where.
- `AzureBlobs.delegated_link` takes all that such a signature can say ([`BlobLinks.Terms`](blob_links.puck)): a version, a
  snapshot or a folder, a start, headers for the answer, and the one user who may use it, with a token beside it.
- `AzureBlobs.open_link` opens a container with a link that somebody handed over.

A link is a `Secrets.Secret`, since whoever has the address has the right that is in it.

The key of an account opens nothing here and signs nothing, on purpose: whoever has it may do anything, and it never ends.
Take a principal with a role, and a link by it for whoever has none. The account can be set to refuse its keys.

## Secrets

`KeyVaults` gets, puts, lists and removes secrets, and holds each as a `Secrets.Secret`. A removed one keeps its name for
as long as the vault is set up to recover it. `Jobs.code` has the narrower code of the vault, such as
`ObjectIsDeletedButRecoverable`.

## What a page needs

- The application is registered as a single-page application, with the exact address of
  [`back.html`](../net/web/back.html) as a redirect. A sign-in by leaving the page needs the address of the page itself.
- The account has a CORS rule for the origin of the page: the methods `GET`, `HEAD`, `PUT`, `DELETE`, and `POST` for
  links; the request headers `authorization`, `content-type`, `if-match`, `if-none-match`, `range` and `x-ms-*`; and the
  exposed headers `etag`, `content-range`, `content-length`, `date`, `last-modified`, `retry-after`, `www-authenticate`
  and `x-ms-*`. The [module for the trials](live/main.bicep) has such a rule.
- The user has a role on the container, and the application the permission `user_impersonation` for Azure Storage.
- The redirect page must not send `Cross-Origin-Opener-Policy`.
- A page reaches neither a key vault nor a device code: those services answer no other origin.

## Trials

[The trials](../../tests/nettrials/README.md) say how to run all of it, and [`live`](live/README.md) what a real account needs.
