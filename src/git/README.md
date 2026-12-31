# Git

Repositories of Git, read and written by Puck itself: history, branches, worktrees, commits, and what goes to and comes
from a server. Nothing here starts the program `git`. No host has a name here; who signs in where is up to a section
such as [GitHub](../github/README.md). Not for use in a world.

```puck
let r = stack(Git.Repository)
let refs = stack(GitRefs.Refs)
let why = stack(GitTroubles.Trouble)
if not Git.open(&r, "/home/ada/things", user, &source, &why) {
  Console.write_error(why.said_of(r.naming, stack([u8; GitTroubles.longest])))
}
refs.open(&source)
let head = refs.resolve(&r, "HEAD", &why) else { return false }
let h = stack(GitHistory.History)
h.open(&source)
let is_there = h.add(&r.store, head.id, false, &why)
while h.next(&r.store, &why) unbounded { say(h.commit.subject()) }
```

[A small tool](../../tools/git/gittool.puck) uses all of it, and [trials](../../tests/gittrials/README.md) work in
repositories of every form.

## Which module

| For | Take |
|---|---|
| a repository, a new one, its settings | [Git](git.puck), [GitConfigs](gitconfigs.puck) |
| branches and tags, one or many at once, and their logs | [GitRefs](gitrefs.puck) |
| `main~3`, `v1^{commit}`, `main:a.txt`, `52d26c9` | [GitRevisions](gitrevisions.puck) |
| one object, and what stands in it | [GitStores](gitstores.puck), [GitObjects](gitobjects.puck) |
| history, how far two branches are apart | [GitHistory](githistory.puck) |
| the files of a commit | [GitTrees](gittrees.puck) |
| the files on the disk, and what changed | [GitWorktrees](gitworktrees.puck) |
| the worktrees beside the first one, one more, one less | [GitSides](gitsides.puck) |
| another commit on the disk | [GitCheckouts](gitcheckouts.puck) |
| a commit | [GitCommits](gitcommits.puck) |
| a copy from a server, what is new there, what goes there | [GitClones](gitclones.puck), [GitFetches](gitfetches.puck), [GitPushes](gitpushes.puck) |

Below them lie the forms of Git: [names](gitids.puck), [packs](gitpacks.puck), [changes](gitdeltas.puck), the
[index](gitindexes.puck), the [tables](gittables.puck) of references and how they [lie over each other](gitstacks.puck),
[patterns](gitpatterns.puck) and [rules](gitrules.puck), [ends of lines](gittexts.puck), and
the [lines](gitlines.puck) of the protocol.

## What it promises

- A failure is a [Trouble](gittroubles.puck): its kind for the program, and words for the user. Nothing panics on what
  stands in a repository or comes from a server.
- Memory comes from the caller and goes back all at once with it. Texts in results hold until then, or until the next
  call where a function says so.
- Names are SHA-1 or SHA-256, as the repository has them. A SHA-1 is watched for the known ways to make two texts with
  one name ([Sha1Collisions](../std/hashing/sha1collisions.puck)), as Git does.
- What comes from a server is a stranger's. Each object gets its name from its own bytes, is judged as
  `git fsck --strict` does, and all that it leads to has to be there before a branch moves.
- A path that leads out of the checkout or into `.git`, also as Windows and macOS spell that, is refused with the whole
  commit ([GitNames](gitnames.puck)). Files are made new, so none goes through a link.
- A new repository keeps its references in `reftable` unless its [Shape](git.puck) says `files`. In the tables any number
  of them changes in one step, and a repository with very many is as quick as a small one. Git reads them from version
  2.45 on, and an older one says that it cannot. Both forms are read and written, whoever made them.
- A history that was cloned with a depth ends where it was cut, for everybody who asks the store for parents
  ([GitStores.parents_of](gitstores.puck)).
- Files that others read too go in by a lock and a rename: at each moment the old one or the new one is there.
- Work of the user is not lost. A checkout looks at everything first and changes nothing if something is in the way. Git
  overwrites files that are ignored; this does not.
- A sign-in goes only to the host that it is for.

Only what Git and GitHub recommend today is spoken: version 2 of the protocol, indexes of packs of version 2, OAuth. For a
push Git itself has no version 2, so that part is the older protocol. It is refused by name, and not done halfway:
partial clones, a split or sparse index, signing, and the filters of `gitattributes` such as LFS, whose files
stay as they are in the repository ([Worktree.untreated](gitworktrees.puck)).
