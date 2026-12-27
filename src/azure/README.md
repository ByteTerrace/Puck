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

## Links

`Storage.link` returns a `Secrets.Secret`. Reveal it only to send the request. An account key signs a service SAS.
With an Entra principal the box obtains and reuses a user delegation key for up to seven days. A supplied SAS
cannot sign another one. Use `AzureSignatures.sas` with the exact account endpoint to consume a SAS query.

`AzureBlobs.delegated_link` takes `AzureSignatures.Sas`. An authorized object ID (`saoid`) asserts authorization
without an extra POSIX ACL check. A delegated user object ID (`sduoid`) requires that user's bearer token too.

## Secrets

`KeyVaults.put` takes a `Secrets.Secret` and creates a version. `get` returns one. `list` replaces a
`KeyVaults.Page` while its marker leads to another page. `remove` soft-deletes all versions and reserves the name.
Use `Jobs.code` for known error codes. The complete untrusted response is available in `j.error_body` and can
contain secrets. Never log it.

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
