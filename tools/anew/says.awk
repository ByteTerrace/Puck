# Holds what the compiler said to a faulty program against its lines with `// says CODE`: the program comes first, then what
# was said. `code` is how the compiler ended. Prints right, other, passes, stops or `none` (it says no code), and the codes.
# A line of its own speaks of the next line that is no `//`. Further messages, words and edits are not looked at.
function wants(line, text,    many, words, k) {
  gsub(/"[^"]*"/, "", text); gsub(/[^A-Za-z0-9_]/, " ", text)
  many = split(text, words, " ")
  for (k = 1; k <= many; k++) if (words[k] ~ /^[A-Z][A-Z]?[A-Z]?[0-9][0-9][0-9]?$/) { want[line " " words[k]] = 1; codes = codes " " words[k]; count++ }
}
{ sub(/\r$/, "") }
FNR == NR { last = FNR }
FNR == NR {
  if (FNR == 1) { name = FILENAME; sub(/.*\//, "", name) }
  bare = $0; sub(/^[ \t]+/, "", bare)
  if (waiting != "" && (bare !~ /^\/\// || bare ~ /^\/\/\//)) { wants(FNR, waiting); waiting = "" }
  if ((at = index($0, "// says ")) > 0) {
    if (bare ~ /^\/\/ says/) waiting = waiting " " substr($0, at + 8)
    else wants(FNR, substr($0, at + 8))
  }
  next
}
{
  if ((at = index($0, ".puck:")) == 0) next
  path = substr($0, 1, at + 4); sub(/.*[\/\\]/, "", path)
  if (path != name) next
  split(substr($0, at + 6), parts, ":"); said = parts[3]; is_info = sub(/^ info/, "", said); sub(/^ error/, "", said); gsub(/ /, "", said)
  got[parts[1] " " said] = 1; if (is_info) info[parts[1] " " said] = 1
}
END {
  if (waiting != "") wants(last + 1, waiting)
  # What is only a remark refuses nothing, so that a program with no other fault is right although it passes.
  met = 1; remarks = 1; for (one in want) { if (!(one in got)) met = 0; if (!(one in info)) remarks = 0 }
  print (count == 0 ? "none" : code == 0 && remarks ? "right" : code == 0 ? "passes" : code != 4 ? "stops" : met ? "right" : "other") "\t" codes
}
