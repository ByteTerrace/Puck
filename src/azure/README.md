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
| a server on Azure, as itself | `AzureChains.usual`, or `ManagedIdentities.user_assigned` by the client id |
| a server on Azure, as an application | `AzureChains.app_with_managed_identity` and `Entra.client_credentials` |
| a server that calls others for its caller | the same application and `Entra.on_behalf_of` |
| a page | `Entra.browser` |
| a program with a user in front of it | `Entra.device_code` |

There is no secret and no certificate of an application here. One proves itself by a federated credential: the managed
identity of the host, or the workload identity of its pod. So an application, and what goes on for a caller, runs
where one of the two is. At a desk take a device code, or the stand-ins of the [trials](../../tests/nettrials/README.md).

`AzureChains.usual` asks the workload identity, then the managed identity, and last a user by a device code, if the
program hands over a way to show it. One that the host does not have is passed over. Any other failure ends the search.
The one that worked is the only one asked from then on, and if none did the failure says why, one after the other.

`Entra.Options.display_device_code` takes the address of a function that shows the code of a device sign-in. It takes one
`ptr`, reads `Entra.prompt_at` and returns `1u32` to go on or `0u32` to give up. Make a credential for each user. End
their requests before the sign-out.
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
