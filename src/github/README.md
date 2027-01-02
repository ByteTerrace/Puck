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

## Without a connection of Git

GitHub answers Git over HTTPS to programs and not to a page of the web: the address of a repository sends no
`Access-Control-Allow-Origin`, and its REST API sends one. So for a page only the way changes. [Git](../git/README.md)
keeps the history, makes the commits, compares and merges as everywhere, and these modules carry its objects over the API:

| for | module |
|---|---|
| a token that the user made in the settings of GitHub, for GitHub alone | [GitHub.token](github.puck) |
| a request and the JSON that comes back, also without a token | [GitHubRest](github_rest.puck) |
| who the user is, what a repository is like, its branches and files, and a new one | [GitHubRepositories](github_repositories.puck) |
| a repository here of one branch, with only some of its files | [GitHubClones](github_clones.puck) |
| what is new on a branch there | [GitHubFetches](github_fetches.puck) |
| what is new here | [GitHubPushes](github_pushes.puck) |
| the bytes of a commit from what the API tells of it | [GitHubCommits](github_commits.puck) |

- What comes and what goes has the same names as with Git. The API tells no commit as it is, so each is made again and
  held against its name. Folders and files are judged as those from a stranger are.
- A copy is a partial clone with the newest commit: of a large repository only the files come that somebody works on,
  and the rest stays as it is. Git itself goes on with such a copy.
- A branch only ever goes forward. There is no way to force one. If somebody was quicker the push is refused with
  [GitTroubles.Kind.changed](../git/gittroubles.puck), and a fetch and a merge follow.
- An empty repository gets its first commit from GitHub itself, since the API takes no objects before that.
- A commit with a header that the API leaves out cannot be made again: one in another encoding than UTF-8, or the merge of
  a signed tag. That is said, and nothing is guessed.
- More than 100000 files, or folders of more than 7 MB in the listing, are refused: the API tells only a part of them.

[nettrials](../../tests/nettrials/README.md) has a stand-in for the API that keeps its repositories as Git does, so
`git fsck --strict` and `git log` can judge them behind a run.
