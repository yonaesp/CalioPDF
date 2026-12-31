#!/usr/bin/env python3
"""Mete traducciones en las tablas de la app: scripts/idiomas-poner.py <fichero>… [--limpiar]
Cada línea: «castellano¦inglés¦francés¦alemán¦italiano¦portugués». Un salto de línea se escribe \\n; las comillas, siempre « ».
--limpiar quita lo que el código ya no usa (antes: scripts/idiomas.sh claves bench-out/idiomas/claves.json)."""
import json, re, sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
LANGS = ["en", "fr", "de", "it", "pt"]
TABLES = ROOT / "src/CalioPdf.Core/idiomas"
HARD = "\u00a0"


def typeset(text, lang):
    """Comillas y espacios como se escriben en cada idioma."""
    if lang == "fr":
        text = re.sub(r"« ?", "«" + HARD, text)
        text = re.sub(r" ?»", HARD + "»", text)
        return re.sub(r" ([:;?!%»])", HARD + r"\1", text)
    if lang == "de":
        return re.sub(r" ([…%])", HARD + r"\1", text.replace("«", "„").replace("»", "“"))
    return text.replace("«", "“").replace("»", "”")


def main(args):
    clean = "--limpiar" in args
    new = {}
    for path in (a for a in args if a != "--limpiar"):
        for number, line in enumerate(Path(path).read_text(encoding="utf-8").split("\n"), 1):
            if not line or line.startswith("#") and "¦" not in line:
                continue
            parts = line.replace("\\n", "\n").split("¦")
            if len(parts) != 6:
                sys.exit(f"{path}:{number}: hacen falta 6 partes y hay {len(parts)}")
            new[parts[0]] = parts[1:]
    used = {k["Key"] for k in json.loads((ROOT / "bench-out/idiomas/claves.json").read_text(encoding="utf-8"))} if clean else None
    for n, lang in enumerate(LANGS):
        file = TABLES / f"{lang}.json"
        table = json.loads(file.read_text(encoding="utf-8"))
        table.update({key: typeset(texts[n], lang) for key, texts in new.items()})
        if clean:
            table = {k: v for k, v in table.items() if k in used}
        file.write_text(json.dumps(dict(sorted(table.items())), ensure_ascii=False, indent=1) + "\n", encoding="utf-8")
        print(lang, len(table))


main(sys.argv[1:])
