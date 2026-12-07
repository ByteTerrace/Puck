#Requires -Version 7.0
# git-safety: the git and gh commands that reach what every lane shares. One table for all three tools:
#
# | Command                                                     | Claude lead | Lane (Claude subagent, Codex, Antigravity) |
# |-------------------------------------------------------------|-------------|--------------------------------------------|
# | Push or gh write reaching main, force, delete, mirror, all, | ask         | deny                                       |
# | prune, or a destination that cannot be resolved             |             |                                            |
# | Push to the integration branch (lead/*)                     | abstain     | deny                                       |
# | Any other push (the lane's own branch)                      | abstain     | abstain                                    |
# | gh pr create, gh release writes                             | abstain     | deny                                       |
# | Shared state: stash but list/show, branch/tag delete, move, | abstain     | deny                                       |
# | copy or force, checkout -B, switch -C, worktree changes,    |             |                                            |
# | fetch --prune or into a local ref, reflog expire/delete,    |             |                                            |
# | update-ref, symbolic-ref writes, remote and notes writes,   |             |                                            |
# | gc, prune, repack, maintenance, pack-refs, filter-branch,   |             |                                            |
# | filter-repo, replace, rebase, commit-tree, read-tree,       |             |                                            |
# | config writes; git -C, -c,                                  |             |                                            |
# | --git-dir, --work-tree and GIT_DIR-style variables          |             |                                            |
# | A git verb or global option known only at run time, or an   | ask         | deny                                       |
# | argument of a push or gh call known only at run time        |             |                                            |
# | Such an argument to a verb refused only for some options    | abstain     | deny                                       |
#
# Abstain means the tool's own rules decide: Claude's settings ask rules, Codex's git.rules (which matches the lane
# column where a prefix rule can say it). A lane pushes its own branch, fast-forward; main and the integration branch are
# the owner's and the lead's (owner).

# The verbs Get-GitSharedStateReason refuses only for some options or operands.
$script:GitConditionalVerbs = @('stash', 'branch', 'checkout', 'switch', 'fetch', 'pull', 'worktree', 'tag', 'reflog', 'symbolic-ref', 'remote', 'notes', 'config', 'replace')
$script:GitLanePush ='A lane pushes only its own branch, fast-forward: main, the integration branch (lead/*), force, delete, mirror and every-branch pushes are the lead''s or the owner''s.'

# Returns 'main' when a push reaches main, rewrites or deletes remote refs, pushes every branch, or lands somewhere
# it cannot resolve; 'integration' when it reaches an integration branch (lead/*); otherwise 'branch'.
function Get-GitPushTarget {
    param([hashtable] $Git)
    $rest = $Git.Rest
    # An option, remote or refspec known only at run time could name main.
    if (Test-GitDynamicRest $Git) { return 'main' }
    if (Test-GitOption $rest 'fd' 'o' @('--all', '--branches', '--mirror', '--delete', '--force', '--force-with-lease', '--force-if-includes', '--prune') @('--repo', '--push-option', '--receive-pack', '--exec')) {
        return 'main'
    }
    $operands = @(Get-GitOperands $rest 'o' @('--repo', '--push-option', '--receive-pack', '--exec'))
    $refspecs = @($operands | Select-Object -Skip 1)
    if (-not $refspecs.Count) {
        # A bare push follows configuration: a configured push refspec or push.default=matching can name any branch.
        $configured = Invoke-PolicyGit $Git.Cwd $Git.Globals @('config', '--get-regexp', '^remote\..*\.push$')
        if ($configured.Code -eq 0 -and $configured.Out.Trim()) { return 'main' }
        $default = Invoke-PolicyGit $Git.Cwd $Git.Globals @('config', '--get', 'push.default')
        if ($default.Out.Trim() -eq 'matching') { return 'main' }
        $push = Invoke-PolicyGit $Git.Cwd $Git.Globals @('rev-parse', '--abbrev-ref', '--symbolic-full-name', '@{push}')
        if ($push.Code -ne 0) { return 'main' }
        $branch = ($push.Out.Trim() -split '/', 2)[-1]
        if ($branch -eq 'main') { return 'main' }
        return ($branch.StartsWith('lead/')) ? 'integration' : 'branch'
    }
    $integration = $false
    foreach ($refspec in $refspecs) {
        if ($refspec.StartsWith('+') -or $refspec -eq ':' -or $refspec.Contains('*')) { return 'main' }
        $parts = $refspec -split ':', 2
        if ($parts.Count -eq 2 -and $parts[0] -eq '') { return 'main' }
        $destination = $parts[-1]
        if ($parts.Count -eq 1) {
            $mapped = Invoke-PolicyGit $Git.Cwd $Git.Globals @('config', '--get-regexp', '^remote\..*\.push$')
            if ($mapped.Code -eq 0 -and $mapped.Out.Trim()) { return 'main' }
            if ($destination -in @('HEAD', '@')) {
                $head = Invoke-PolicyGit $Git.Cwd $Git.Globals @('symbolic-ref', '--short', '-q', 'HEAD')
                if ($head.Code -ne 0) { return 'main' }
                $destination = $head.Out.Trim()
            }
        }
        $named = ($destination -replace '^refs/heads/', '')
        if ($named -eq 'main') { return 'main' }
        if ($named.StartsWith('lead/')) { $integration = $true }
    }
    return ($integration) ? 'integration' : 'branch'
}

# Returns 'main', 'branch' or $null for a gh call: merges, ref and contents writes reach main without a git push.
function Get-GhPushTarget {
    param($Invocation)
    $argv = $Invocation.Argv
    $flags = [bool[]]@($Invocation.Dynamic)
    if ($argv.Count -lt 2 -or $flags.Count -ne $argv.Count) { return $null }
    # A command group or subcommand known only at run time could be a merge.
    if ($flags[1] -or ($argv.Count -gt 2 -and $flags[2] -and $argv[1] -ne 'api')) { return 'main' }
    $group = $argv[1]
    $verb = ($argv.Count -gt 2) ? $argv[2] : ''
    if (($group -eq 'pr' -and $verb -eq 'merge') -or ($group -eq 'repo' -and $verb -in @('sync', 'delete', 'rename', 'archive')) -or ($group -eq 'workflow' -and $verb -eq 'run')) {
        return 'main'
    }
    if (($group -eq 'pr' -and $verb -eq 'create') -or ($group -eq 'release' -and $verb -in @('create', 'delete', 'edit', 'upload', 'delete-asset'))) {
        return 'branch'
    }
    if ($group -ne 'api') { return $null }
    $method = $null
    $fields = [Collections.Generic.List[string]]::new()
    $hasInput = $false
    $endpoint = $null
    for ($j = 2; $j -lt $argv.Count; $j++) {
        $t = $argv[$j]
        # A word known only at run time could be -X POST or a write endpoint; a field's value cannot change the method.
        if ($flags[$j]) { return 'main' }
        if ($t -cin @('-X', '--method')) {
            if (++$j -ge $argv.Count -or $flags[$j]) { return 'main' }
            $method = $argv[$j]
        }
        elseif ($t -cmatch '^(-X|--method=)(.+)$') { $method = $Matches[2] }
        elseif ($t -cin @('-f', '-F', '--field', '--raw-field')) { $fields.Add([string]$argv[++$j]) }
        elseif ($t -cmatch '^(-f|-F|--field=|--raw-field=)(.+)$') { $fields.Add($Matches[2]) }
        elseif ($t -ceq '--input' -or $t.StartsWith('--input=')) { $hasInput = $true; if ($t -ceq '--input') { $j++ } }
        elseif ($t -cin @('-H', '--header', '-q', '--jq', '-t', '--template', '--cache', '--hostname', '-p', '--preview')) { $j++ }
        elseif (-not $t.StartsWith('-') -and $null -eq $endpoint) { $endpoint = $t }
    }
    if ($endpoint -eq 'graphql') {
        if ($hasInput -or @($fields | Where-Object { $_ -match '\bmutation\b' }).Count) { return 'main' }
        return $null
    }
    # Fields and --input make gh send a POST unless -X says otherwise.
    $verbUsed = $method ?? (($fields.Count -or $hasInput) ? 'POST' : 'GET')
    if ($verbUsed.ToUpperInvariant() -in @('GET', 'HEAD')) { return $null }
    return 'main'
}

# A gh call passes its known target; a git push is resolved from its options, refspecs and configuration.
function Get-GitPushDecision {
    param([hashtable] $Context, $Invocation, [hashtable] $Git, [string] $Known)
    $resolved = if ($Known) { $Known } elseif ($Git) { Get-GitPushTarget $Git } else { 'main' }
    if ($Context.Role -eq 'lane') {
        return ($resolved -eq 'branch' -and -not $Known) ? $null : (New-PolicyDecision 'deny' $script:GitLanePush)
    }
    if ($resolved -eq 'main') {
        return New-PolicyDecision 'ask' "This push reaches main, rewrites or deletes remote refs, or lands where git-safety cannot resolve it: $($Invocation.Text). A push to main deploys; confirm it is the owner's."
    }
    return $null
}

# Returns the reason a lane may not run this git verb, or $null.
function Get-GitSharedStateReason {
    param([hashtable] $Git)
    $rest = $Git.Rest
    $first = $rest.Count ? $rest[0] : $null
    switch -CaseSensitive ($Git.Verb) {
        'stash' {
            if ($first -in @('list', 'show')) { return $null }
            return 'The stash stack is shared by every worktree; set work aside with a WIP commit on your own branch.'
        }
        'branch' {
            if (Test-GitOption $rest 'dDmMcCf' 'u' @('--delete', '--force', '--move', '--copy') @('--set-upstream-to', '--contains', '--no-contains', '--merged', '--no-merged', '--points-at', '--format', '--sort')) {
                return 'Branch refs are shared by every lane; the lead deletes, moves, copies and force-resets branches.'
            }
        }
        { $_ -in @('checkout', 'switch') } {
            $flag = ($Git.Verb -eq 'checkout') ? 'B' : 'C'
            if (Test-GitOption $rest $flag 'bc' @('--force-create')) {
                return 'Resetting a branch by name can overwrite another lane''s branch; create a new branch or reset your own with git reset.'
            }
        }
        { $_ -in @('fetch', 'pull') } {
            $values = 'jo'
            $longValues = @('--depth', '--deepen', '--shallow-since', '--shallow-exclude', '--refmap', '--server-option', '--jobs', '--upload-pack', '--negotiation-tip', '--filter', '--recurse-submodules-default', '--strategy', '--strategy-option')
            if (Test-GitOption $rest 'pP' $values @('--prune', '--prune-tags') $longValues) {
                return 'Pruning rewrites the remote-tracking refs every lane shares; fetch without --prune and merge.'
            }
            if (-not (Test-GitOption $rest '' $values @('--all', '--multiple') $longValues)) {
                foreach ($refspec in @(Get-GitOperands $rest $values $longValues | Select-Object -Skip 1)) {
                    $parts = $refspec.TrimStart('+') -split ':', 2
                    if ($parts.Count -eq 2 -and $parts[1]) {
                        return 'Fetching into a local ref rewrites a ref every lane shares; fetch without a destination and merge.'
                    }
                }
            }
        }
        'worktree' {
            if ($first -in @('add', 'remove', 'prune', 'move', 'lock', 'unlock', 'repair')) { return 'The worktree list is shared by every lane; the lead manages worktrees.' }
        }
        'tag' {
            if (Test-GitOption $rest 'df' 'mFun' @('--delete', '--force') @('--message', '--file', '--local-user', '--sort', '--format', '--contains', '--no-contains', '--points-at', '--merged', '--no-merged', '--cleanup')) {
                return 'Tags are shared by every lane; the lead deletes and moves tags.'
            }
        }
        'reflog' {
            if ($first -in @('expire', 'delete')) { return 'The reflog is the shared recovery log; the lead decides.' }
        }
        'symbolic-ref' {
            if ((Test-GitOption $rest 'd' '' @('--delete')) -or @(Get-GitOperands $rest 'm').Count -ge 2) { return 'Symbolic refs are shared by every lane; the lead decides.' }
        }
        'remote' {
            if ($first -in @('add', 'remove', 'rm', 'rename', 'set-url', 'set-head', 'set-branches', 'prune', 'update')) { return 'Remote configuration is shared by every lane; the lead decides.' }
        }
        'notes' {
            $sub = @(Get-GitOperands $rest '' @('--ref')) | Select-Object -First 1
            if ($sub -in @('add', 'copy', 'append', 'edit', 'merge', 'remove', 'prune')) { return 'Notes refs are shared by every lane; the lead decides.' }
        }
        'config' {
            if (Test-GitConfigWrite $rest) { return 'Repository configuration is shared by every lane; read it with --get or --list, and let the lead change it.' }
        }
        { $_ -in @('commit-tree', 'read-tree') } {
            return "git $($Git.Verb) builds a commit or index from raw trees, which can record an empty or unrelated tree that deletes the repository; commit with git commit over an index you inspected."
        }
        { $_ -in @('update-ref', 'filter-branch', 'filter-repo', 'replace', 'gc', 'prune', 'repack', 'maintenance', 'pack-refs', 'rebase') } {
            if ($Git.Verb -eq 'replace' -and ($rest.Count -eq 0 -or $first -in @('-l', '--list'))) { return $null }
            return "git $($Git.Verb) rewrites shared history, refs or objects; the lead decides."
        }
    }
    return $null
}

# True when git config writes: a set or unset form, an editor, or a key with a value.
function Test-GitConfigWrite {
    param([string[]] $Rest)
    $reads = @('get', 'list', 'get-all', 'get-regexp', 'get-urlmatch', 'get-color', 'get-colorbool')
    $writes = @('set', 'unset', 'rename-section', 'remove-section', 'edit')
    $first = $Rest.Count ? $Rest[0] : $null
    if ($first -in $reads) { return $false }
    if ($first -in $writes) { return $true }
    $scopeValues = @('--file', '-f', '--blob', '--type', '--default', '--comment', '--value')
    if (Test-GitOption $Rest 'e' 'f' @('--unset', '--unset-all', '--add', '--replace-all', '--rename-section', '--remove-section', '--edit') $scopeValues) { return $true }
    if (Test-GitOption $Rest 'l' 'f' @('--get', '--get-all', '--get-regexp', '--get-urlmatch', '--get-color', '--get-colorbool', '--list') $scopeValues) { return $false }
    return @(Get-GitOperands $Rest 'f' $scopeValues).Count -ge 2
}

function Test-GitSafetyPolicy {
    param([hashtable] $Context, $Invocation, [int] $Depth = 0)
    if ($Invocation.Name -eq 'gh') {
        $target = Get-GhPushTarget $Invocation
        if ($null -eq $target) { return }
        return Get-GitPushDecision $Context $Invocation $null $target
    }
    if ($Invocation.Name -ne 'git') { return }
    $git = Split-GitInvocation $Invocation
    if ($Context.Role -eq 'lane' -and $git.Redirected) {
        return New-PolicyDecision 'deny' 'A lane runs git in its own worktree with its own configuration; -C, -c, --git-dir, --work-tree and GIT_DIR-style variables reach past these rules into another lane''s work.'
    }
    $unresolved = "git-safety cannot see {0}, which is known only at run time: $($Invocation.Text). Write it out literally."
    if ($git.Unresolved) { return New-PolicyRoleDecision $Context ($unresolved -f $git.Unresolved) ($unresolved -f $git.Unresolved) }
    # A global option's value known only at run time leaves the verb known: for the lead it can change only where a
    # push lands or what an alias expands to, so a builtin verb other than push goes on (`git -C $dir add`).
    if ($git.UnresolvedValue -and ($Context.Role -eq 'lane' -or $git.Verb -eq 'push' -or $git.Verb -cnotin $script:GitBuiltins)) {
        return New-PolicyRoleDecision $Context ($unresolved -f $git.UnresolvedValue) ($unresolved -f $git.UnresolvedValue)
    }
    $git = Resolve-GitAlias $git
    if ($git.ContainsKey('Shell')) {
        if ($Depth -ge 3) { return New-PolicyRoleDecision $Context 'A git alias nests too deeply to inspect.' 'A git alias nests too deeply to inspect.' }
        if (Test-GitDynamicRest $git) { return New-PolicyRoleDecision $Context ($unresolved -f 'an argument to a shell alias') ($unresolved -f 'an argument to a shell alias') }
        $words = @($git.Rest | ForEach-Object { "'" + $_.Replace("'", "'\''") + "'" })
        foreach ($inner in Get-PolicyInvocations ((@($git.Shell) + $words) -join ' ') 'posix' $git.Cwd) {
            Test-GitSafetyPolicy $Context $inner ($Depth + 1)
        }
        return
    }
    if ($git.Verb -eq 'push') { return Get-GitPushDecision $Context $Invocation $git }
    if ($Context.Role -ne 'lane') { return }
    $reason = Get-GitSharedStateReason $git
    if ($reason) { return New-PolicyDecision 'deny' $reason }
    # A conditional verb cannot be cleared while an argument is known only at run time. For fetch/pull, operands
    # after -- still include refspecs that can write shared local refs; other verbs only need their options checked.
    if ($git.Verb -in $script:GitConditionalVerbs -and (Test-GitDynamicRest $git -Options:($git.Verb -notin @('fetch', 'pull')))) {
        return New-PolicyDecision 'deny' ($unresolved -f "an argument to git $($git.Verb)")
    }
}
