"""Writes the pieces as programs today's compiler (with views) can check: python one-lane.py <pieces> <out>.

loop/   the loop forms without the word 'together'.
named/  the named forms as one lane sees them: u8x32 becomes u8, and a load or a view of vectors keeps the proof that all its lanes lie
        inside. Stubs exercise the calls' scalar types and view rights only. They cannot check lane
        order, masks, eager evaluation, compression, vector range proofs or returned values.
"""
import pathlib, re, sys

LANES = {"u8x32": ("u8", 32), "u32x8": ("u32", 8), "u64x4": ("u64", 4), "fixedx4": ("fixed", 4)}
ANY = "|".join(LANES)
HELPERS = {
    "bits(": "fn bits(m: bool) -> u32 { return if m then 4294967295 else 0 }\n",
    "unzip(": """struct Pairs { even: u8 odd: u8 }
fn unzip(a: u8, b: u8) -> Pairs { return Pairs(even = a, odd = b) }
""",
    "compress(": """fn compress(to: &[u32], v: u32, m: bool) -> u64? {
  if not m { return 0 }
  to[0] = v else { return none }
  return 1
}
""",
}

def argument(text, at):
    depth, i = 1, at
    while depth:
        depth += {"(": 1, "[": 1, ")": -1, "]": -1}.get(text[i], 0)
        i += 1
    return text[at:i - 1], i

def one_lane(text):
    while m := re.search(rf"(?<!\w)load\(({ANY}), ", text):
        (lane, count), (view, end) = LANES[m[1]], argument(text, m.end())
        # Only XXH3 loads wider words from bytes. All other loads take their own element type.
        value = f"load(u64, {view}[0..32])" if lane == "u64" else f"{view}[0..{count}][0]"
        text = text[:m.start()] + value + text[end:]
    while m := re.search(rf"(&?)\[({ANY}); (\d+)\]\(", text):
        view, end = argument(text, m.end())
        # First demand enough underlying elements, then bound indexing by the number of groups.
        size = LANES[m[2]][1] * int(m[3])
        text = text[:m.start()] + f"{m[1]}{view}[0..{size}][0..{m[3]}]" + text[end:]
    text = re.sub(r"\((\w+)\.y, \1\.x, \1\.w, \1\.z\)", r"\1", text)
    text = re.sub(rf"\b({ANY})\b", lambda m: LANES[m[1]][0], text)
    return text + "".join(h for name, h in HELPERS.items() if name in text)

pieces, out = map(pathlib.Path, sys.argv[1:3])
for path in sorted(pieces.glob("*.puck")):
    named, loop = path.read_text("utf-8").split("// As a loop")
    common = "".join(re.findall(r"^(?:module|const) .*\n", named, re.M))
    loop = common + loop.split("\n", 1)[1]
    if " together" not in loop or "export fn" not in loop or "export fn" not in named:
        raise ValueError(f"{path} needs both forms")
    for form, text in (("loop", loop.replace(" together", "")), ("named", one_lane(named))):
        (out / form).mkdir(parents=True, exist_ok=True)
        (out / form / path.name).write_text(text, "utf-8", newline="\n")
