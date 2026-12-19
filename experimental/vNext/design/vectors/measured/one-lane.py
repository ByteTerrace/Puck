"""Writes the pieces as programs today's compiler (with views) can check: python one-lane.py <pieces> <out>.

loop/   the loop forms without the word 'together'.
named/  the named forms as one lane sees them: u8x32 becomes u8, and a load or a view of vectors keeps the proof that all its lanes lie
        inside. What the language would prove of a vector is what it proves here, since a range covers every lane.
"""
import pathlib, re, sys

LANES = {"u8x32": ("u8", 32), "u32x8": ("u32", 8), "u64x4": ("u64", 4), "fixedx4": ("fixed", 4)}
ANY = "|".join(LANES)
HELPERS = {
    "bits(": "fn bits(m: bool) -> u32 { return if m then 4294967295 else 0 }\n",
    "even(": "fn even(a: u8, b: u8) -> u8 { return a }\n",
    "odd(": "fn odd(a: u8, b: u8) -> u8 { return b }\n",
    "pack(": "fn pack(v: u32, m: bool) -> u32 { return if m then v else 0 }\n",
    "load_part(": "fn load_part(v: [u8]) -> u8 { return if length(v) > 0 then 1 else 0 }\n",
}

def argument(text, at):
    depth, i = 1, at
    while depth:
        depth += {"(": 1, "[": 1, ")": -1, "]": -1}.get(text[i], 0)
        i += 1
    return text[at:i - 1], i

def one_lane(text):
    text = re.sub(rf"load_part\(({ANY}), ", "load_part(", text)
    while m := re.search(rf"(?<!\w)load\(({ANY}), ", text):
        (lane, count), (view, end) = LANES[m[1]], argument(text, m.end())
        bytes_of = re.search(r"\b(data|key|secret)\b", view) and lane != "u8"
        value = f"load({lane}, {view}[0..{count * 8}])" if bytes_of else f"{view}[0..{count}][0]"
        text = text[:m.start()] + value + text[end:]
    while m := re.search(rf"(&?)\[({ANY}); (\d+)\]\(", text):
        view, end = argument(text, m.end())
        text = text[:m.start()] + f"{m[1]}{view}[0..{LANES[m[2]][1] * int(m[3])}]" + text[end:]
    text = re.sub(r"\((\w+)\.y, \1\.x, \1\.w, \1\.z\)", r"\1", text).replace("boolx32", "bool")
    text = re.sub(rf"\b({ANY})\b", lambda m: LANES[m[1]][0], text)
    return text + "".join(h for name, h in HELPERS.items() if name in text)

pieces, out = map(pathlib.Path, sys.argv[1:3])
for path in sorted(pieces.glob("*.puck")):
    items = [i for i in re.split(r"(?m)^(?=(?:export fn|fn|struct|const|module|//) ?)", path.read_text("utf-8")) if i.strip() and not i.startswith("//")]
    loop = lambda i: re.search(r"together|fn digit\(|struct Axis \{|fn bounce\(|_loop", i)
    lanes = lambda i: re.search(rf"{ANY}|boolx32", i)
    for form, text in (("loop", "".join(i for i in items if not lanes(i)).replace(" together", "")), ("named", one_lane("".join(i for i in items if not loop(i))))):
        (out / form).mkdir(parents=True, exist_ok=True)
        (out / form / path.name).write_text(text, "utf-8", newline="\n")
