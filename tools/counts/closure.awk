# Reads the names of files, a line each, and prints those that the first one reaches by its imports. Of two files with
# one module the earlier wins.
function word(text) { sub(/[^A-Za-z0-9_].*/, "", text); return text }
{
  file = $0; if (NR == 1) root = file
  while ((getline line < file) > 0) {
    if (line !~ /^(raw module|module|interface|import) /) continue
    split(line, w, " ")
    if (w[1] == "import") takes[file] = takes[file] " " word(w[2])
    else { name = word(w[1] == "raw" ? w[3] : w[2]); if (!(name in home)) home[name] = file }
  }
  close(file)
}
END {
  todo[1] = root; count = 1; seen[root] = 1
  for (at = 1; at <= count; at++) {
    many = split(takes[todo[at]], names, " ")
    for (k = 1; k <= many; k++) if (names[k] in home) {
      file = home[names[k]]
      if (!(file in seen)) { seen[file] = 1; todo[++count] = file }
    }
  }
  for (at = 2; at <= count; at++) print todo[at]
}
