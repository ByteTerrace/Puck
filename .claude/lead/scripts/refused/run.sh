# run.sh [-a | -v] [file.puck]...: -a says each program, -v also the code where it differs. Build the compiler first: this uses its puckc.dll and the
# sources of the checkout that this file lies in, wherever it is called from.
here=$(cd "$(dirname "$0")" && (pwd -W 2>/dev/null || pwd))
dotnet build "$here/refused.csproj" -c Release 2>&1 | grep -E "error" | sort -u
files=(); flags=()
for a in "$@"; do case $a in -*) flags+=("$a");; *) [ -f "$a" ] && files+=("$a") || files+=("$here/$a");; esac; done
[ ${#files[@]} = 0 ] && files=("$here"/*.puck)
run="$here/bin/Release/net11.0/Puck.Laws.dll"
[ -n "$GROWN" ] || dotnet "$run" grow "$here/../../../../experimental/vNext" || exit 1
dotnet "$run" "${flags[@]}" "${files[@]}"
