# The Codex plugin's session hook grows the Bash environment until Bash breaks

## What breaks

After a long Claude Code session on Windows, every Bash tool call fails before running anything,
`echo hello` included:

```text
/usr/bin/bash: -c: line 76: unexpected EOF while looking for matching `''
```

The PowerShell tool keeps working, and so do the hooks.

## Where

- The OpenAI Codex plugin for Claude Code, version 1.0.6:
  `scripts/session-lifecycle-hook.mjs`, function `appendEnvVar`.
- Claude Code on Windows, through Git Bash.

The plugin's SessionStart hook appends three `export` lines (`CODEX_COMPANION_SESSION_ID`,
`CODEX_COMPANION_TRANSCRIPT_PATH` and `CLAUDE_PLUGIN_DATA`) to `CLAUDE_ENV_FILE` with
`fs.appendFileSync`. It never truncates the file or checks for an existing line.

Claude Code gives the hook the same file, `~/.claude/session-env/<session>/sessionstart-hook-<n>.sh`,
each time SessionStart runs again in that session (on a resume or a compaction). So the file grows by
about 311 bytes per restart. One session reached 84 lines, or 8.7 KB.

Claude Code puts that file's contents into each Bash command line. Windows truncates the argument
past about 8 KB (the same limit `.claude/hooks/bash-transport.ps1` works around for long commands).
The cut falls inside a quoted value, so Bash never finds the closing quote.

## Reproduction

1. Run a session with the Codex plugin enabled until SessionStart has run about 27 times.
2. Check `~/.claude/session-env/<session>/sessionstart-hook-*.sh`. It holds the same three lines
   repeated, and once it passes about 8 KB, every Bash call fails as shown above.

Removing the duplicate lines from the file fixes Bash on the next call, without restarting.

## What Puck does about it

There is no workaround in the repository. A hook can't help, because the environment prefix is added
after hooks run. When Bash fails this way, remove the duplicate lines from that session's env file;
the lines are identical, so keeping one copy of each changes nothing. A long session can need this
again after more compactions.

## Report

Filed upstream and still open as
[openai/codex-plugin-cc#661](https://github.com/openai/codex-plugin-cc/issues/661). Later duplicates
are #788, #819, #824 and #830; #830 describes this Windows Bash failure. Version 1.0.6 is the latest
release, so updating the plugin doesn't help yet. The fix it needs: `appendEnvVar` should replace a
variable's existing line rather than append another. Separately, Claude Code could hand SessionStart
a fresh env file on each run.
