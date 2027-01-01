#!/usr/bin/env python3
"""Generate catalogue seed recipes from knowledge/template-catalogue.jsonl.

One recipe per catalogue category, using that category's most common
sheet/column structure (structure only: sanitized ASCII keys + inferred
types, no labels/values). Emits:
  - src/OMNIX.Core/Agent/Database/CatalogueRecipes.cs (bundled seeds)
  - knowledge/knowledge-pack.json (existing recipes + catalogue recipes,
    version bumped, checksum recomputed with the canonical form in
    RecipeMemory.cs)
Run after regenerating the catalogue. Deterministic.
"""
import collections, hashlib, json, re, sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
STAMP = "2026-12-31T00:00:00Z"
PACK_VERSION = "1.3.0"
# RecipeMemory.SanitizeKind resolves these catalogue categories to the
# matching template kind; mirror it so pack JSON == bundled pack.
KIND_ALIASES = {"attendance_leave": "attendance_payroll",
                "payroll": "attendance_payroll",
                "restaurant_cafe": "restaurant",
                "mobile": "mobile_shop", "gold_jewelry": "gold_shop"}

def key(raw, fallback):
    k = re.sub(r"[^a-z0-9_]", "", (raw or "").lower().replace(" ", "_").replace("-", "_"))
    k = re.sub(r"_+", "_", k).strip("_")[:40]
    if not k or k[0].isdigit():
        return fallback
    return k

def camel_key(raw, fallback):
    # Catalogue columns are CamelCase (AccountCode); split humps first.
    spaced = re.sub(r"(?<=[a-z0-9])(?=[A-Z])", "_", raw or "")
    return key(spaced, fallback)

TYPE_HINTS = [
    (r"(^|_)(date|dob|deadline|expiry|due)($|_)", "date"),
    (r"(price|amount|salary|wage|fee|rent|balance|debit|credit|total|cost|payment|income|expense|revenue|profit|tax|discount|rate|value|budget|loan|interest|premium|deposit|withdrawal|capital|equity|asset|liabilit)", "money"),
    (r"(qty|quantity|count|stock|age|year|month|day|hours|days|score|marks|weight|height|size|capacity|number_of|units|pages|seats|rooms)", "number"),
    (r"(phone|mobile|contact_no)", "phone"),
    (r"(^|_)(id|code|no|number|serial)($|_)", "id"),
    (r"(status|type|category|gender|unit|method|priority|grade|level|stage|condition|result|mode)", "choice"),
    (r"(formula|remaining|net_|gross|average|percentage|percent|ratio|margin)", "formula"),
]

def infer_type(col_key):
    for pat, t in TYPE_HINTS:
        if re.search(pat, col_key):
            return t
    return "text"

def canonical(obj):
    if obj is None: return "null"
    if isinstance(obj, bool): return "true" if obj else "false"
    if isinstance(obj, int): return str(obj)
    if isinstance(obj, str):
        out = '"'
        for c in obj:
            out += {'"': '\\"', "\\": "\\\\", "\b": "\\b", "\f": "\\f",
                    "\n": "\\n", "\r": "\\r", "\t": "\\t"}.get(
                        c, "\\u%04x" % ord(c) if ord(c) < 0x20 else c)
        return out + '"'
    if isinstance(obj, list):
        return "[" + ",".join(canonical(x) for x in obj) + "]"
    if isinstance(obj, dict):
        return "{" + ",".join(canonical(k) + ":" + canonical(obj[k])
                              for k in sorted(obj)) + "}"
    raise TypeError(type(obj))

def sha(text):
    return hashlib.sha256(text.encode("utf-8")).hexdigest()

def main():
    rows = [json.loads(l) for l in
            (ROOT / "knowledge/template-catalogue.jsonl").open(encoding="utf-8")]
    by_cat = collections.defaultdict(list)
    for r in rows:
        by_cat[r["category"]].append(r)

    recipes = []
    for cat in sorted(by_cat):
        # Most common structure in the category; ties -> first seen.
        sigs = collections.Counter()
        exemplars = {}
        for r in by_cat[cat]:
            sig = tuple((s["name"], tuple(s["columns"])) for s in r["sheets"])
            sigs[sig] += 1
            exemplars.setdefault(sig, r)
        best = max(sigs, key=lambda s: sigs[s])
        exemplar = exemplars[best]
        lang = "fa" if cat == "persian_afghan" else "en"
        entities, used_e = [], set()
        for sheet in exemplar["sheets"][:8]:
            ekey = camel_key(sheet["name"], "entity")
            base, n = ekey, 2
            while ekey in used_e:
                ekey = f"{base}_{n}"; n += 1
            used_e.add(ekey)
            fields, used_f = [], set()
            for col in sheet["columns"][:24]:
                fkey = camel_key(col, "field")
                base, n = fkey, 2
                while fkey in used_f:
                    fkey = f"{base}_{n}"; n += 1
                used_f.add(fkey)
                fields.append({"key": fkey, "type": infer_type(fkey)})
            if fields:
                entities.append({"key": ekey, "fields": fields})
        kind = KIND_ALIASES.get(key(cat, "custom"), key(cat, "custom"))
        shape = {"entities": entities, "language": lang}
        recipes.append({
            "hash": sha(canonical(shape)), "kind": kind, "template": "",
            "language": lang, "entities": entities, "stageCount": 0,
            "verified": False, "corrections": 0, "successCount": 0,
            "failureCount": 0, "appVersion": "0.4",
            "firstSeenUtc": STAMP, "lastSeenUtc": STAMP,
            "_category": cat, "_types": len(by_cat[cat]),
        })

    # Dedupe by hash (identical structures across categories keep first).
    seen, unique = set(), []
    for r in recipes:
        if r["hash"] not in seen:
            seen.add(r["hash"]); unique.append(r)
    recipes = unique
    print(f"categories={len(by_cat)} recipes={len(recipes)}")

    # --- C# seed file ---
    lines = [
        "using System.Collections.Generic;",
        "",
        "namespace OMNIX.Core.Agent.Database",
        "{",
        "    /// <summary>",
        "    /// Seed recipes generated from knowledge/template-catalogue.jsonl",
        "    /// (1,459 catalogued Excel database types) by",
        "    /// build/generate-catalogue-recipes.py: one recipe per category,",
        "    /// most common sheet/column structure, structure only (sanitized",
        "    /// ASCII keys + inferred types; no labels or values). Regenerate,",
        "    /// do not hand-edit.",
        "    /// </summary>",
        "    internal static class CatalogueRecipes",
        "    {",
        "        public static readonly string[] Kinds =",
        "        {",
    ]
    kinds = sorted({r["kind"] for r in recipes})
    for i in range(0, len(kinds), 4):
        lines.append("            " + ", ".join(f'"{k}"' for k in kinds[i:i+4]) + ",")
    lines += ["        };", "",
              "        public static List<BuildRecipe> Seeds()",
              "        {",
              "            var seeds = new List<BuildRecipe>();"]
    for r in recipes:
        lines.append(f'            seeds.Add(Recipe("{r["kind"]}", "{r["language"]}",')
        ents = []
        for e in r["entities"]:
            fields = ", ".join(f'F("{f["key"]}", "{f["type"]}")' for f in e["fields"])
            ents.append(f'                E("{e["key"]}", {fields})')
        lines.append(",\n".join(ents) + "));")
    lines += [
        "            return seeds;",
        "        }",
        "",
        "        private static BuildRecipe Recipe(string kind, string language,",
        "            params RecipeEntityShape[] entities)",
        "        {",
        "            var recipe = new BuildRecipe",
        "            {",
        "                Kind = kind, Template = \"\", Language = language,",
        "                Entities = new List<RecipeEntityShape>(entities),",
        "                Verified = false, AppVersion = \"0.4\",",
        f'                FirstSeenUtc = "{STAMP}", LastSeenUtc = "{STAMP}"',
        "            };",
        "            recipe.Hash = RecipeMemory.StructuralHash(",
        "                recipe.Entities, recipe.Language);",
        "            return recipe;",
        "        }",
        "",
        "        private static RecipeEntityShape E(string key,",
        "            params RecipeFieldShape[] fields)",
        "        {",
        "            return new RecipeEntityShape",
        "            {",
        "                Key = key,",
        "                Fields = new List<RecipeFieldShape>(fields)",
        "            };",
        "        }",
        "",
        "        private static RecipeFieldShape F(string key, string type)",
        "        {",
        "            return new RecipeFieldShape { Key = key, Type = type };",
        "        }",
        "    }",
        "}",
        "",
    ]
    (ROOT / "src/OMNIX.Core/Agent/Database/CatalogueRecipes.cs").write_text(
        "\n".join(lines), encoding="utf-8")

    # --- knowledge-pack.json: keep existing (template) recipes, replace
    # any previous catalogue recipes, bump version, restamp checksum. ---
    pack_path = ROOT / "knowledge/knowledge-pack.json"
    pack = json.loads(pack_path.read_text(encoding="utf-8"))
    kept = [r for r in pack["recipes"] if r.get("template")]
    merged = kept + [{k: v for k, v in r.items() if not k.startswith("_")}
                      for r in recipes]
    merged.sort(key=lambda r: r["hash"])
    pack["version"] = PACK_VERSION
    pack["generatedUtc"] = STAMP
    pack["recipes"] = merged
    body = {k: pack[k] for k in
            ("version", "generatedUtc", "recipes", "templateDefaults")}
    pack["checksum"] = sha(canonical(body))
    pack_path.write_text(json.dumps(pack, ensure_ascii=False, indent=2) + "\n",
                         encoding="utf-8")
    print(f"pack recipes={len(merged)} (template={len(kept)} "
          f"catalogue={len(recipes)}) checksum={pack['checksum']}")

if __name__ == "__main__":
    sys.exit(main())
