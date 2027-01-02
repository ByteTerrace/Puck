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

[A small tool](../../tools/git/gitcommands.puck) uses all of it, [trials](../../tests/gittrials/README.md) work in
repositories of every form, and [others](../../tests/gitfaults/README.md) have the disk fail at every step.

## Which module

| For | Take |
|---|---|
| a repository, a new one, its settings | [Git](git.puck), [GitConfigs](gitconfigs.puck) |
| who the user is, and where the user's settings lie on this system | [GitUsers](gitusers.puck) |
| branches and tags, one or many at once, and their logs | [GitRefs](gitrefs.puck) |
| `main~3`, `v1^{commit}`, `main:a.txt`, `52d26c9` | [GitRevisions](gitrevisions.puck) |
| one object, and what stands in it | [GitStores](gitstores.puck), [GitObjects](gitobjects.puck) |
| history, how far two branches are apart | [GitHistory](githistory.puck) |
| the files of a commit | [GitTrees](gittrees.puck) |
| the files on the disk, and what changed | [GitWorktrees](gitworktrees.puck) |
| the worktrees beside the first one, one more, one less | [GitSides](gitsides.puck) |
| to go to another branch or commit | [GitSwitches](gitswitches.puck) |
| to merge a branch or commit into HEAD | [GitMerges](gitmerges.puck), [GitMergeLines](gitmergelines.puck) |
| only its files, on the disk | [GitCheckouts](gitcheckouts.puck) |
| whether all is there that a commit leads to | [GitWholes](gitwholes.puck) |
| to add files, and a commit | [GitCommits](gitcommits.puck) |
| whether a merge, a rebase or another act of Git is not ended | [GitStates](gitstates.puck) |
| a copy from a server, what is new there, what goes there | [GitClones](gitclones.puck), [GitFetches](gitfetches.puck), [GitPushes](gitpushes.puck) |

Below them lie the forms of Git: [names](gitids.puck), [packs](gitpacks.puck), [changes](gitdeltas.puck), the
[index](gitindexes.puck), the [tables](gittables.puck) of references and how they [lie over each other](gitstacks.puck),
[patterns](../std/text/gitpatterns.puck) and [rules](../std/text/gitrules.puck), [ends of lines](gittexts.puck), what the disk
[calls a file](gitplaces.puck), what may stand in [`.gitmodules`](gitmodules.puck), and the [lines](gitlines.puck) of the
protocol.

## What it promises

- A failure is a [Trouble](gittroubles.puck): its kind for the program, and words for the user. Nothing panics on what
  stands in a repository or comes from a server.
- Who hears of a failure finds everything as it was. The one exception has a name: if the disk does not say whether the
  last step was done, [GitTroubles.is_open](gittroubles.puck) holds, and nothing is undone, since that could take away
  what is there. What was done but may not last, or left something behind, is no failure. It stands in
  [Repository.notes](git.puck).
- What was read once is looked at again before it goes: a file, a lock, a branch, a worktree. Something that the system
  does not let anybody look at is never taken for something that is not there.
- Memory comes from the caller and goes back all at once with it. Texts in results hold until then, or until the next
  call where a function says so.
- Names are SHA-1 or SHA-256, as the repository has them. A SHA-1 is watched for the known ways to make two texts with
  one name ([Sha1Collisions](../std/hashing/sha1collisions.puck)), as Git does.
- What comes from a server is a stranger's. Each object gets its name from its own bytes, is judged as
  `git index-pack --strict` does, tags and the texts of `.gitmodules` and `.gitattributes` too, and all that it leads to
  has to be there, and to be of the kind that it says, before a branch moves. An address in `.gitmodules` that no `curl`
  could go to is refused where Git lets it pass ([GitModules](gitmodules.puck)). Who has to read an old history with
  harmless faults sets `transfer.fsckObjects` to `false`; what could do harm is refused also then.
- A branch moves only to a history that is all here, also where a part of it lay in the repository before and somebody
  has lost the rest ([GitWholes](gitwholes.puck)). A server does not say where a history ends unless it was asked for a
  part of one, and one that is all here never gets shorter by it.
- One reference that cannot be here, since another one is in its way or the disk cannot have its name, does not keep the
  others from moving. It is named ([GitFetches.Refusal](gitfetches.puck)). Those of a server whose names nobody can have
  are counted. What a server says a tag leads to is not believed: the tag itself is read.
- What became of a push is told for each reference: it moved, it did not, or nobody knows since the server did not say
  ([GitPushes.Move](gitpushes.puck)).
- How much a server may send has [limits](gitreceives.puck), which a caller can change: 8 GiB for a pack and 2 GiB for one
  object, and what the threads hold at once has one too. A limit that is met refuses. None has something pass for
  checked that was not.
- A path that leads out of the checkout or into `.git`, also as Windows and macOS spell that, is refused with the
  whole commit ([GitNames](gitnames.puck)). Files are made new, so none goes through a link, and a folder that somebody
  makes one meanwhile is noticed.
- A new repository keeps its references in `reftable` unless its [Shape](git.puck) says `files`. In the tables any
  number of them changes in one step, and a repository with very many is as quick as a small one. Git reads them from
  version 2.45 on, and an older one says that it cannot. Both forms are read and written, whoever made them.
- A new repository and a clone are made beside their place, in a folder with a draft's name, and come there with one
  rename. If somebody has made one there meanwhile, theirs stays.
- A history that was cloned with a depth ends where it was cut, for everybody who asks the store for parents
  ([GitStores.parents_of](gitstores.puck)).
- An object that is there already gets a new time when it is used again, and a pack that a server sent has a `.keep`
  until the references have moved. So nobody who clears up meanwhile takes what a commit or a branch is about to lead to.
- A branch that a worktree stands at, or that a rebase or a search there comes back to, is in use: nothing takes it away,
  fetches into it or checks it out a second time. The parts of another repository and those with their files elsewhere
  have such a worktree too. One goes only if nothing in it would be lost: not what was added, no commit that nothing else
  leads to, no repository of a part, and no file, unless it is ignored. A worktree that is gone keeps the first three.
- Files that others read too go in by a lock and a rename: at each moment the old one or the new one is there. Who
  changes the index holds its lock from the moment of reading, so other programs lose nothing by it.
- Work of the user is not lost. A checkout goes by the rule of Git, which compares the last commit, the index, the
  disk and the new commit. It looks at everything first and changes nothing if something is in the way: what was added
  and not committed, what was changed on the disk, also in files that Git was told not to look at, and files that are
  ignored, which Git overwrites. A new file never takes the place of another: old ones are moved aside first, and go once
  all has succeeded. What cannot be ended is undone. What cannot be undone either, since somebody has written there
  meanwhile or the disk refuses it, is named to the caller, and the old file stays aside. A change is known by the size
  and the times of a file, as with Git. Of one that keeps them all, in the instant in which the file goes, nobody hears.
- A checkout that is ended in the middle leaves the lock of the index, some files of the new commit, and the old ones in a
  folder `puck-old-` and a number, in `.git`. Where the worktree lies on another disk than that, the folder is
  `.puck-old-` in the worktree itself, and nobody takes it for a file of the user. The file `paths` in it says which old
  file belongs where. Whoever takes the lock away can do the same checkout again, which goes on from there. Then nothing
  needs the folder any more. Nobody takes it away unasked.
- Where a disk takes `A` for `a`, or `é` for `É`, the disk itself is asked which file a name means. So two commits that
  differ in the letters of a name can follow each other, and two files that such a disk has one place for are refused.
- Nothing goes because a word was empty. A branch goes only if the caller says so ([GitRefs.Change](gitrefs.puck)),
  and on a server only if it still stands where the caller saw it ([GitPushes.Move](gitpushes.puck)). The same holds
  for a push that is forced. There is no way to force one without looking.
- A merge accepts one other commit. It refuses unrelated histories and multiple merge bases. A three-way merge also
  refuses submodules and staged changes. It compares paths literally and combines changes to regular files with
  [line edits](../std/text/linediffs.puck). It does not detect renames or run custom merge drivers. For conflicts it
  keeps the versions in the index and marks the worktree for resolution. Use `add` and `commit` to finish.
- A commit during a merge has both parents. During a rebase or a row of picks it is refused, since Git has to end
  these. If Git was to learn how a conflict was settled (`rerere`), it learns nothing of a commit made here.
- Hooks are not run. Where one would have had a say in a commit or a push, that is refused until the caller says that
  it may go without. One that only hears of it afterwards does not.
- The settings are those of Git: of the machine, the user, the repository and the worktree, and of `GIT_CONFIG_COUNT`.
  A server that a setting has another one stand for (`url.<base>.insteadOf`) is refused and not asked.
- A sign-in goes only to the host that it is for.

Only what Git and GitHub recommend today is spoken: version 2 of the protocol, indexes of packs of version 2, OAuth. For
a push Git itself has no version 2, so that part is the older protocol. These are refused by name, and not done halfway:
repositories for more than one user (`core.sharedRepository`), a split or sparse index, files that lie elsewhere
(`core.worktree`), signing, and to add a file that goes through a filter of `gitattributes` such as LFS or has another
encoding. A checkout leaves such files as they are in the repository ([Worktree.untreated](gitworktrees.puck)). In a
sparse checkout, what is left out stays out. A partial clone (`git clone --filter`) lacks objects that a server promised
to have. It is refused too, unless the caller says that it does without them ([Repository.takes_partial](git.puck)):
nothing here fetches one on the way, as Git does. What is missing and was not promised is a loss there as well. Of a
repository in another one (a submodule) only its commit is looked at, and not whether its files have changed.
