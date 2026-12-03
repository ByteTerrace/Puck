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

No Puck hook can work around this, because Claude Code adds the environment prefix after hooks run.
Each machine with the plugin patches it locally instead. In both
`~/.claude/plugins/cache/openai-codex/codex/<version>/scripts/session-lifecycle-hook.mjs` and
`~/.claude/plugins/marketplaces/openai-codex/plugins/codex/scripts/session-lifecycle-hook.mjs`, the
`appendEnvVar` body changes so it replaces the variable's line instead of appending:

```js
const file = process.env.CLAUDE_ENV_FILE;
const prefix = `export ${name}=`;
let kept = [];
try {
  kept = fs.readFileSync(file, "utf8").split("\n").filter((line) => line !== "" && !line.startsWith(prefix));
} catch {
  kept = [];
}
kept.push(`${prefix}${shellEscape(value)}`);
fs.writeFileSync(file, `${kept.join("\n")}\n`, "utf8");
```

A plugin update overwrites the patch, so check the function again after one. A session whose env
file already grew needs its duplicate lines removed once. The lines are identical, so keeping one
copy of each changes nothing.

## Report

Filed upstream and still open as
[openai/codex-plugin-cc#661](https://github.com/openai/codex-plugin-cc/issues/661). Later duplicates
are #788, #819, #824 and #830; #830 describes this Windows Bash failure. Version 1.0.6 is the latest
release, so updating the plugin doesn't help yet. The fix it needs: `appendEnvVar` should replace a
variable's existing line rather than append another. Separately, Claude Code could hand SessionStart
a fresh env file on each run.
