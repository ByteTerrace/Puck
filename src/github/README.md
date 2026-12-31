# GitHub

Sign-in for users of GitHub, on the [interface](../../spec/identity.md) of the standard modules, for
[Git](../git/README.md) over HTTPS and for the REST API. Not for use in a world.

```puck
let who = stack(Credentials.Credential)
let options = stack(GitHub.Options(shows_code = u64(address(show_code))))
let is_done = GitHub.device_code(&j, &who, "<client id>", &options)
    and GitPushes.run(&p, &r, &refs, &j, &who, &source, &why)
```

- The user opens a page of GitHub in any browser and types a code there. The program never sees a password, and holds no
  secret of its own.
- It takes a GitHub App with the device flow enabled and tokens that expire. Its permissions say what a program may do,
  `Contents: write` for a push, and its installation on which repositories.
- A token holds for 8 hours and is renewed without the user for up to 6 months. `GitHub.Options.lasts` with
  `Credentials.keep_in` keeps the sign-in for the next start of the program.
- `GitHub.sign_out` forgets the user here. In their settings on GitHub they take the App back everywhere.
- A token goes to `github.com` and `api.github.com` alone, or to the one host that `GitHub.Options.host` names.
