#!/usr/bin/env python3
"""Checks the UI strings. Run from anywhere:  python3 src/Conduit.App/Resources/check-strings.py

- Strings.resx (EN) and Strings.nl.resx (NL) have the same keys, none empty.
- Both translations use the same {n} placeholders.
- Every key used in XAML ({l:Loc Key}) or C# (Loc.Get/Format("Key") and other "Area_Name" literals) exists;
  a literal passed to Loc.Plural needs Key_One and Key_Other.
"""
import pathlib, re, sys
import xml.etree.ElementTree as ET

APP = pathlib.Path(__file__).resolve().parents[1]

def load(name):
    root = ET.parse(APP / "Resources" / name).getroot()
    return {d.get("name"): (d.findtext("value") or "") for d in root.findall("data")}

en, nl = load("Strings.resx"), load("Strings.nl.resx")
errors = []
for k in sorted(set(en) - set(nl)): errors.append(f"missing in NL: {k}")
for k in sorted(set(nl) - set(en)): errors.append(f"missing in EN: {k}")
for k in sorted(set(en) & set(nl)):
    if not en[k].strip() or not nl[k].strip(): errors.append(f"empty value: {k}")
    if sorted(re.findall(r"\{\d+\}", en[k])) != sorted(re.findall(r"\{\d+\}", nl[k])):
        errors.append(f"placeholders differ: {k}")

used = set()
for f in APP.rglob("*.xaml"):
    if "obj" in f.parts or "bin" in f.parts: continue
    used |= set(re.findall(r"l:Loc (\w+)", f.read_text(encoding="utf-8")))
key_literal = re.compile(r'"([A-Z][A-Za-z]+_[A-Z][A-Za-z]*)"')
for f in APP.rglob("*.cs"):
    if "obj" in f.parts or "bin" in f.parts: continue
    used |= set(key_literal.findall(f.read_text(encoding="utf-8")))
# Loc.Plural("Key", n) uses Key_One and Key_Other.
for k in [k for k in used if k not in en and f"{k}_One" in en and f"{k}_Other" in en]:
    used = (used - {k}) | {f"{k}_One", f"{k}_Other"}
for k in sorted(used - set(en)): errors.append(f"used but not defined: {k}")

unused = sorted(set(en) - used)
for e in errors: print("ERROR", e)
if unused: print(f"note: {len(unused)} key(s) not referenced literally: {', '.join(unused)}")
print(f"{len(en)} keys, {len(used)} referenced, {len(errors)} error(s)")
sys.exit(1 if errors else 0)
