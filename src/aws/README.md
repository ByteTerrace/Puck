# AWS

The credentials of the SDKs, Signature Version 4, S3 and Secrets Manager, on the [interface](../../spec/identity.md) of
the standard modules. Not for use in a world.

```puck
let who = stack(Credentials.Credential)
let box = stack(Storage.Box)
let is_done = AwsCredentials.usual(&j, &who, &stack(AwsCredentials.Options))
    and S3.open(&j, &box, "saves", &who, &stack(S3.Options))
    and Storage.upload_file(&j, &box, "a.bin", "out/a.bin", &stack(Storage.How), &thing)
```

The usual chain asks the variables, the token file of a pod, the profile, the endpoint of a container and the metadata
of the instance, in that order. A profile can have keys, a role over another profile or over `credential_source`, a web
identity, IAM Identity Center, a sign-in of the console (`aws login`), or a `credential_process`.

`AwsCredentials.role` opens a session with an external id, the code of a device, tags and a policy. `web_identity` does so
for a token of another issuer, such as [Entra ID](../azure/README.md), and `identity_token` gives one to another issuer.

S3 answers 403 and not 404 for a name that is not there to whoever may not list the bucket.

## What a page needs

- A pool of Amazon Cognito that lets guests in or knows the issuer of the sign-in, with a role that may do no more than
  the page: `AwsCredentials.identity_pool`.
- A CORS rule on the bucket for the origin of the page: `GET`, `HEAD`, `PUT`, `POST`, `DELETE`; all request headers; and
  the exposed headers `ETag`, `Content-Range`, `x-amz-checksum-crc64nvme`, `x-amz-version-id` and each `x-amz-meta-*` by
  its name, since S3 takes no pattern there.

## A live run

No account was used so far. `nettrials live` takes a bucket (`PUCK_LIVE_BUCKET`, `AWS_REGION`, `PUCK_LIVE_PREFIX`) and a
secret that is there (`PUCK_LIVE_SECRET`). The least that its principal needs: `s3:ListBucket` on the bucket with a
condition on `s3:prefix`; `s3:GetObject`, `s3:PutObject`, `s3:DeleteObject` and `s3:AbortMultipartUpload` under the
prefix; `secretsmanager:GetSecretValue` and `PutSecretValue` on that secret. A run stores 256 MiB for some seconds and
sends it out once. Look up the price of traffic and of a secret for the region first.
