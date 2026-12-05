#Requires -Version 7.0
# opaque-command: a form the classifier recognizes but cannot see into (a computed command name, -EncodedCommand,
# eval or Invoke-Expression of a variable, a shell reading its script from stdin) could run anything the other
# policies refuse, so it never passes silently. A form the author computes at run time (a program name, a `bash -c`
# or `cmd /c` text, eval) is refused for the lead too, since the author can write it out literally and the permission
# checks would send it to the owner anyway; a script read from stdin or an encoded command asks the lead and refuses a lane.

function Test-OpaqueCommandPolicy {
    param([hashtable] $Context, $Invocation)
    if (-not $Invocation.Opaque) { return }
    $passing = 'Write the program name as a literal word (puck compile, never $P compile or cmd /c $x); a variable belongs in an argument, not the name. A long wait goes to run_in_background or Monitor, never bash -c with a loop; a multi-step command goes in a reviewed script file whose first word is a literal program.'
    $reason = "The command policies cannot see inside $($Invocation.Opaque): $($Invocation.Text). $passing"
    if ($Invocation.Opaque -match 'computed at run time') { return New-PolicyDecision 'deny' $reason }
    return New-PolicyRoleDecision $Context $reason $reason
}
