#!/usr/bin/env python3
"""
check_catalog.py — preflight checker for the Sprite Tracker master catalog CSV.

Run it BEFORE you push a new/edited catalog CSV (or new sprite images) to
GitHub. It applies the same rules the Streamer.bot code applies, and tells
you about problems on your own machine instead of on stream.

    python check_catalog.py full-catalog.csv
    python check_catalog.py full-catalog.csv --sprites "C:\\path\\to\\Fortnite-Sprite-Overlay\\sprites"
    python check_catalog.py full-catalog.csv --sprites filelist.txt
    python check_catalog.py full-catalog.csv --rules SpriteCatalogRules.cs

--sprites  a folder of the sprite images (e.g. your local clone of the repo's
           sprites/ folder), OR a text file with one image filename per line.
           Without it the image-existence check is skipped.
--rules    path to SpriteCatalogRules.cs (default: next to this script).
           The variant-suffix table and slug overrides are READ from that
           file, so this checker can never disagree with the C# code.

Exit code: 0 = no errors (warnings are fine), 1 = at least one error.
No third-party packages needed — plain Python 3.
"""
import argparse
import os
import re
import sys

REQUIRED = ["Season", "Sprite", "Variant", "Rarity", "Available"]
KNOWN_OPTIONAL = ["Disabled", "State", "Image", "Returning", "Status"]
RARITIES = {"Rare", "Epic", "Legendary", "Mythic", "Special", "N/A"}
STATES = {"not-found", "found", "mastered"}


# ----------------------------------------------------------------------
# Ports of the C# rules (CsvUtil / SpriteCatalogRules)
# ----------------------------------------------------------------------
def parse_line(line):
    """Exact port of CsvUtil.ParseLine — quote-toggling, line based."""
    fields, cur, in_q, i = [], [], False, 0
    while i < len(line):
        c = line[i]
        if in_q:
            if c == '"':
                if i + 1 < len(line) and line[i + 1] == '"':
                    cur.append('"'); i += 1
                else:
                    in_q = False
            else:
                cur.append(c)
        else:
            if c == '"':
                in_q = True
            elif c == ',':
                fields.append("".join(cur)); cur = []
            else:
                cur.append(c)
        i += 1
    fields.append("".join(cur))
    return fields


def name_key(text):
    return "".join(ch.lower() for ch in (text or "") if ch.isalnum())


def slugify(text):
    return re.sub(r"[^a-z0-9]+", "-", (text or "").lower()).strip("-")


def strip_to_alnum(text):
    return re.sub(r"[^a-z0-9]", "", (text or "").lower())


def read_cs_dict(cs_text, field_name):
    """Pulls `{ "A", "b" },` pairs out of a named Dictionary in the C# file."""
    m = re.search(r"\b" + re.escape(field_name) + r"\b\s*=\s*new Dictionary<string, string>[^{]*\{(.*?)\n        \};",
                  cs_text, re.S)
    if not m:
        return {}
    return {a.lower(): b for a, b in re.findall(r'\{\s*"([^"]*)"\s*,\s*"([^"]*)"\s*\}', m.group(1))}


class Rules:
    def __init__(self, cs_path):
        try:
            text = open(cs_path, encoding="utf-8").read()
        except OSError:
            text = ""
            print(f"WARNING: couldn't read {cs_path} — using no suffix table / overrides.", file=sys.stderr)
        self.suffix = read_cs_dict(text, "VariantToSuffix")
        # keyed by name_key, same as the C# lookup
        self.slug_over = {name_key(k): v for k, v in read_cs_dict(text, "SpriteSlugOverrides").items()}

    def variant_suffix(self, variant):
        return self.suffix.get((variant or "").lower(), strip_to_alnum(variant))

    def sprite_slug(self, sprite):
        return self.slug_over.get(name_key(sprite), strip_to_alnum(sprite))

    def image_for(self, sprite, variant, image_col):
        if image_col.strip():
            return image_col.strip()
        return f"{self.sprite_slug(sprite)}_{self.variant_suffix(variant)}.png"


# ----------------------------------------------------------------------
def main():
    ap = argparse.ArgumentParser(description="Preflight-check a Sprite Tracker master catalog CSV.")
    ap.add_argument("csv")
    ap.add_argument("--sprites")
    ap.add_argument("--rules", default=os.path.join(os.path.dirname(os.path.abspath(__file__)), "SpriteCatalogRules.cs"))
    args = ap.parse_args()

    errors, warns = [], []
    err = lambda ln, msg: errors.append(f"  line {ln}: {msg}" if ln else f"  {msg}")
    warn = lambda ln, msg: warns.append(f"  line {ln}: {msg}" if ln else f"  {msg}")

    rules = Rules(args.rules)

    with open(args.csv, encoding="utf-8-sig") as f:
        lines = f.read().splitlines()
    if not lines:
        print("ERROR: file is empty."); return 1

    header = parse_line(lines[0])
    for col in REQUIRED:
        if col not in header:
            err(1, f'missing required column "{col}"')
    for col in header:
        if col not in REQUIRED + KNOWN_OPTIONAL:
            warn(1, f'unrecognized column "{col}" — the code ignores it (typo?)')
    if errors:
        report(errors, warns, 0); return 1

    # ---- parse rows -------------------------------------------------
    rows = []  # (line_no, dict)
    for n, line in enumerate(lines[1:], start=2):
        if not line.strip():
            continue
        fields = parse_line(line)
        if len(fields) != len(header):
            err(n, f"has {len(fields)} fields, header has {len(header)} — a stray comma or quote is shifting the columns: {line}")
            continue
        rows.append((n, dict(zip(header, [x for x in fields]))))

    get = lambda r, k: (r.get(k) or "")

    # ---- per-row value checks --------------------------------------
    for n, r in rows:
        for col in ("Season", "Sprite", "Variant"):
            v = get(r, col)
            if not v.strip():
                err(n, f"{col} is blank")
            elif v != v.strip():
                warn(n, f'{col} "{v}" has leading/trailing spaces — it will split from the same name without them')
            elif "  " in v:
                warn(n, f'{col} "{v}" contains a double space')
        if get(r, "Rarity") not in RARITIES:
            err(n, f'Rarity "{get(r, "Rarity")}" is not one of {sorted(RARITIES)}')
        for col in ("Available", "Disabled"):
            if col in r and get(r, col).strip().lower() not in ("yes", "no"):
                err(n, f'{col} "{get(r, col)}" must be yes or no (blank counts as no)')
        if get(r, "Available").strip().lower() == "no" and get(r, "Rarity") not in ("N/A",):
            warn(n, 'Available is "no" but Rarity is not N/A')
        if get(r, "Available").strip().lower() == "yes" and get(r, "Rarity") == "N/A":
            warn(n, 'Available is "yes" but Rarity is N/A')
        if "State" in r and get(r, "State") and get(r, "State") not in STATES:
            warn(n, f'State "{get(r, "State")}" — master files ignore State, but use not-found/found/mastered if you fill it in')

    # ---- structure: seasons / sprites / variants --------------------
    seasons = {}   # season -> sprite -> {variant: (line,row)}
    seen = {}
    for n, r in rows:
        s, sp, v = get(r, "Season"), get(r, "Sprite"), get(r, "Variant")
        key = (s, sp, v)
        if key in seen:
            err(n, f'duplicate row for {s} / {sp} / {v} (first on line {seen[key]})')
        seen[key] = n
        seasons.setdefault(s, {}).setdefault(sp, {})[v] = (n, r)

    for s, sprites in seasons.items():
        by_key = {}
        for sp in sprites:
            by_key.setdefault(name_key(sp), []).append(sp)
        for names in by_key.values():
            if len(names) > 1:
                err(0, f'{s}: sprite names {names} differ only by spacing/case/punctuation — they will be split into separate sprites')
        for sp, variants in sprites.items():
            vk = {}
            for v in variants:
                vk.setdefault(name_key(v), []).append(v)
            for names in vk.values():
                if len(names) > 1:
                    err(0, f'{s} / {sp}: variant names {names} differ only by spacing/case/punctuation')

    # sprite names reused across seasons without a Returning link
    owners = {}
    for s, sprites in seasons.items():
        for sp, variants in sprites.items():
            for v, (n, r) in variants.items():
                if not get(r, "Returning").strip():
                    owners.setdefault((name_key(sp), name_key(v)), []).append((s, n))
    for (sk, vk), where in owners.items():
        if len(where) > 1:
            places = ", ".join(f"{s} (line {n})" for s, n in where)
            warn(0, f'same sprite+variant listed as a new row in more than one season: {places} — if it is a RETURNING sprite, fill in the Returning column instead')

    # ---- Status: one consistent value per season -------------------
    for s, sprites in seasons.items():
        vals = {}
        for variants in sprites.values():
            for v, (n, r) in variants.items():
                st = get(r, "Status").strip()
                if st:
                    vals.setdefault(st.lower(), []).append(n)
        if len(vals) > 1:
            warn(0, f'{s}: Status has conflicting values {sorted(vals)} — only the FIRST non-blank one counts')
        for st in vals:
            if st not in ("ended", "inactive", "active"):
                warn(0, f'{s}: Status "{st}" is not Ended/Active — it will be treated as Active')

    # ---- Returning links resolve -----------------------------------
    season_by_slug = {slugify(s): s for s in seasons}
    linked_lines = set()   # Returning rows that WILL link to an existing entry
    for n, r in rows:
        ret = get(r, "Returning").strip()
        if not ret:
            continue
        sp, v, s = get(r, "Sprite"), get(r, "Variant"), get(r, "Season")
        home = season_by_slug.get(slugify(ret))
        if home is None:
            warn(n, f'Returning "{ret}" is not a season in this file (it may live in another CSV) — if it is not found at sync, this row becomes a normal new row')
            continue
        if home == s:
            warn(n, "Returning points at its own season — it will be treated as a normal row")
            continue
        sprite_hit = [x for x in seasons[home] if name_key(x) == name_key(sp)]
        if not sprite_hit:
            warn(n, f'Returning: "{sp}" does not exist in {home} — this row becomes a normal NEW sprite in {s}')
            continue
        variant_hit = [x for x in seasons[home][sprite_hit[0]] if name_key(x) == name_key(v)]
        if not variant_hit:
            warn(n, f'Returning: "{sp}" exists in {home} but has no "{v}" variant — this row becomes a normal new variant under {s}')
            continue
        linked_lines.add(n)

    # ---- images ----------------------------------------------------
    files = None
    if args.sprites:
        if os.path.isdir(args.sprites):
            files = set(os.listdir(args.sprites))
        else:
            with open(args.sprites, encoding="utf-8") as f:
                files = {ln.strip() for ln in f if ln.strip()}
    checked = 0
    if files is not None:
        lower = {x.lower(): x for x in files}
        for n, r in rows:
            if get(r, "Available").strip().lower() != "yes":
                continue
            # a Returning row that links to an existing entry doesn't use its own image
            if n in linked_lines and not get(r, "Image").strip():
                continue
            want = rules.image_for(get(r, "Sprite"), get(r, "Variant"), get(r, "Image"))
            checked += 1
            if want in files:
                continue
            alt = re.sub(r"\.png$", ".webp", want, flags=re.I)
            if want.lower().endswith(".png") and alt in files:
                warn(n, f'{want} not found, but {alt} exists — the overlay will fall back to it (OK); or put "{alt}" in the Image column')
            elif want.lower() in lower:
                err(n, f'{want} is a CASE mismatch with repo file "{lower[want.lower()]}" — GitHub is case-sensitive, rename the file (two-step rename)')
            else:
                err(n, f'no image file {want}  ({get(r, "Sprite")} / {get(r, "Variant")}) — upload it, or set the Image column to the real filename')

    report(errors, warns, len(rows), checked if files is not None else None)
    return 1 if errors else 0


def report(errors, warns, nrows, checked=None):
    print(f"\nChecked {nrows} data row(s)" + (f" and {checked} image reference(s)." if checked is not None else ". (Image check skipped — pass --sprites.)"))
    if errors:
        print(f"\nERRORS ({len(errors)}) — fix before pushing:")
        print("\n".join(errors))
    if warns:
        print(f"\nWARNINGS ({len(warns)}) — worth a look:")
        print("\n".join(warns))
    if not errors and not warns:
        print("\nAll clear.")
    elif not errors:
        print("\nNo errors.")


if __name__ == "__main__":
    sys.exit(main())
