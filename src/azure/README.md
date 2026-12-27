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
| a server that calls others for its caller | `AzureChains.app_with_managed_identity` and `Entra.on_behalf_of` |
| a page, or a program with a user | `Entra.browser` |
| a program without a browser | `Entra.device_code` |
| a job of Azure Pipelines | `AzureChains.pipelines` |
| another cloud | `Entra.app_with_federated_credential` with a token from there |
| an application outside of all these | `Entra.app_with_certificate`, or `Entra.app_with_secret`, then `Entra.client_credentials` |

The usual chain has the order of `DefaultAzureCredential`: environment, workload identity, managed identity, Visual
Studio, Visual Studio Code, Azure CLI, Azure PowerShell, Azure Developer CLI, a browser if you set `browser_client`, and the broker.
`machine_last` puts the people first. `AZURE_TOKEN_CREDENTIALS` narrows it. The order follows the .NET SDK.
Visual Studio Code and the OS broker require broker integration, absent here. Developer tools own their token caches. The chain stops on a configured
server failure and continues past unavailable tools.

Provide a private display for `Entra.device_code` with `Entra.Options.display_device_code`. Its function takes one
`ptr`, reads `Entra.prompt_at` and returns `1u32` to continue or `0u32` to cancel. Never log either code.
Create a separate browser or device credential per user. Sign out after outstanding requests finish.
The credential asks for tokens in its own tenant. Another one that a service names has to be in `allowed_tenants`.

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
