"""Parse Il2CppDumper `dump.cs` into a structured machine-readable JSON schema."""

from __future__ import annotations

import hashlib
import json
import re
from pathlib import Path
from typing import Any

NAMESPACE_RE = re.compile(r"^// Namespace:\s*(.*)$")
TYPE_DECL_RE = re.compile(
    r"^(?P<mods>(?:(?:public|internal|private|protected|sealed|abstract|static)\s+)*)"
    r"(?P<kind>class|struct|interface|enum)\s+"
    r"(?P<name>[^\s:{]+)"
    r"(?:\s*:\s*(?P<bases>[^{/]+))?"
    r"\s*//\s*TypeDefIndex:\s*(?P<idx>\d+)\s*$"
)
CONST_RE = re.compile(
    r"^\t(?P<vis>public|private|protected|internal)\s+const\s+(?P<type>\S+)\s+(?P<name>\w+)\s*=\s*(?P<val>.+);\s*$"
)
FIELD_RE = re.compile(
    r"^\t(?P<vis>public|private|protected|internal)\s+"
    r"(?P<static>static\s+)?"
    r"(?P<ro>readonly\s+)?"
    r"(?P<type>.+?)\s+(?P<name>[A-Za-z0-9_<>]+);\s*//\s*(?P<off>0x[0-9A-Fa-f]+)\s*$"
)
RVA_RE = re.compile(
    r"^\t//\s*RVA:\s*(?P<rva>-?0x[0-9A-Fa-f]+|-1)\s+Offset:\s*(?P<off>-?0x[0-9A-Fa-f]+|-1)\s+VA:\s*(?P<va>-?0x[0-9A-Fa-f]+|-1)(?:\s+Slot:\s*(?P<slot>\d+))?\s*$"
)
METHOD_RE = re.compile(
    r"^\t(?P<mods>(?:(?:public|private|protected|internal|static|virtual|override|abstract|sealed|extern)\s+)*)"
    r"(?P<ret>[^\s(]+(?:\s*<[^>]+>)?)\s+"
    r"(?P<name>[A-Za-z0-9_.<>]+)\((?P<params>.*)\)\s*\{\s*\}\s*$"
)


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as fh:
        for chunk in iter(lambda: fh.read(4 * 1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def _parse_literal(raw: str) -> Any:
    text = raw.strip()
    if len(text) >= 2 and text[0] == '"' and text[-1] == '"':
        return text[1:-1]
    if text in ("true", "True"):
        return True
    if text in ("false", "False"):
        return False
    try:
        return int(text, 0)
    except ValueError:
        pass
    try:
        return float(text)
    except ValueError:
        return text


def _should_keep_type(ns: str, name: str, target_set: set[str], include_all_game: bool) -> bool:
    full = f"{ns}.{name}" if ns else name
    if full in target_set or name in target_set:
        return True
    if "<" in name or "$" in name:
        return False
    if not include_all_game:
        return False
    if ns.startswith(("Sekai", "CP", "CriWare")):
        return True
    if not ns and (name.startswith(("Master", "Live", "Sekai", "AssetBundle")) or name in target_set):
        return True
    return False


def parse_dump_cs(
    dump_path: Path,
    *,
    target_types: list[str] | None = None,
    include_all_game_types: bool = True,
) -> dict[str, Any]:
    """Parse `dump.cs` into a deterministic dictionary of types, fields, enums, constants, and methods."""
    if not dump_path.is_file():
        raise FileNotFoundError(f"dump.cs not found at {dump_path}")

    target_set = set(target_types or [])
    dump_sha = sha256_file(dump_path)
    lines = dump_path.read_text(encoding="utf-8", errors="replace").splitlines()

    current_ns = ""
    pending_type_attrs: list[str] = []
    types_out: dict[str, dict[str, Any]] = {}
    total_types_seen = 0

    i = 0
    n = len(lines)
    while i < n:
        line = lines[i]
        ns_match = NAMESPACE_RE.match(line)
        if ns_match:
            current_ns = ns_match.group(1).strip()
            pending_type_attrs = []
            i += 1
            continue

        if line.startswith("[") and not line.startswith("\t"):
            pending_type_attrs.append(line.strip())
            i += 1
            continue

        decl_match = TYPE_DECL_RE.match(line)
        if not decl_match:
            if not line.strip():
                pending_type_attrs = []
            i += 1
            continue

        total_types_seen += 1
        kind = decl_match.group("kind")
        name = decl_match.group("name")
        bases_raw = decl_match.group("bases") or ""
        bases = [b.strip() for b in bases_raw.split(",") if b.strip()]
        idx = int(decl_match.group("idx"))
        mods = decl_match.group("mods").split()
        full_name = f"{current_ns}.{name}" if current_ns else name
        keep = _should_keep_type(current_ns, name, target_set, include_all_game_types)
        type_attrs = list(pending_type_attrs)
        pending_type_attrs = []

        # Advance to opening brace `{`
        i += 1
        while i < n and lines[i].strip() != "{":
            i += 1
        if i >= n:
            break
        i += 1  # step inside `{`

        depth = 1
        if not keep:
            while i < n and depth > 0:
                depth += lines[i].count("{") - lines[i].count("}")
                i += 1
            continue

        constants: list[dict[str, Any]] = []
        fields: list[dict[str, Any]] = []
        enum_members: list[dict[str, Any]] = []
        methods: list[dict[str, Any]] = []
        member_attrs: list[str] = []
        pending_rva: dict[str, Any] | None = None

        while i < n and depth > 0:
            body_line = lines[i]
            depth += body_line.count("{") - body_line.count("}")
            if depth <= 0:
                i += 1
                break

            stripped = body_line.strip()
            if not stripped or stripped.startswith("// Fields") or stripped.startswith("// Methods") or stripped.startswith("// Properties"):
                member_attrs = []
                i += 1
                continue

            if body_line.startswith("\t["):
                member_attrs.append(stripped)
                i += 1
                continue

            rva_m = RVA_RE.match(body_line)
            if rva_m:
                pending_rva = {
                    "rva": rva_m.group("rva"),
                    "file_offset": rva_m.group("off"),
                    "va": rva_m.group("va"),
                    "slot": int(rva_m.group("slot")) if rva_m.group("slot") else None,
                }
                i += 1
                continue

            const_m = CONST_RE.match(body_line)
            if const_m:
                val = _parse_literal(const_m.group("val"))
                if kind == "enum":
                    enum_members.append({"name": const_m.group("name"), "value": val})
                else:
                    constants.append(
                        {
                            "name": const_m.group("name"),
                            "type": const_m.group("type"),
                            "value": val,
                            "visibility": const_m.group("vis"),
                        }
                    )
                member_attrs = []
                i += 1
                continue

            field_m = FIELD_RE.match(body_line)
            if field_m:
                fields.append(
                    {
                        "name": field_m.group("name"),
                        "type": field_m.group("type").strip(),
                        "offset": field_m.group("off"),
                        "visibility": field_m.group("vis"),
                        "is_static": bool(field_m.group("static")),
                        "is_readonly": bool(field_m.group("ro")),
                        "attributes": list(member_attrs),
                    }
                )
                member_attrs = []
                i += 1
                continue

            method_m = METHOD_RE.match(body_line)
            if method_m:
                m_mods = method_m.group("mods").split()
                methods.append(
                    {
                        "name": method_m.group("name"),
                        "return_type": method_m.group("ret"),
                        "params": method_m.group("params").strip(),
                        "modifiers": m_mods,
                        "attributes": list(member_attrs),
                        **(pending_rva or {"rva": None, "file_offset": None, "va": None, "slot": None}),
                    }
                )
                member_attrs = []
                pending_rva = None
                i += 1
                continue

            i += 1

        types_out[full_name] = {
            "full_name": full_name,
            "namespace": current_ns,
            "name": name,
            "kind": kind,
            "type_def_index": idx,
            "modifiers": mods,
            "base_types": bases,
            "attributes": type_attrs,
            "constants": constants,
            "fields": fields,
            "enum_members": enum_members,
            "methods": methods,
        }

    # Verify every requested target_type was actually found in dump.cs
    missing = []
    for wanted in target_types or []:
        if wanted not in types_out and not any(v["name"] == wanted for v in types_out.values()):
            missing.append(wanted)
    if missing:
        raise KeyError(f"Target type(s) missing from {dump_path}: {missing}")

    return {
        "schema_version": "1.0.0",
        "source_dump": dump_path.name,
        "source_dump_sha256": dump_sha,
        "source_dump_size": dump_path.stat().st_size,
        "total_types_in_dump": total_types_seen,
        "extracted_type_count": len(types_out),
        "types": {k: types_out[k] for k in sorted(types_out)},
    }


def write_schema_json(schema: dict[str, Any], out_path: Path) -> str:
    out_path.parent.mkdir(parents=True, exist_ok=True)
    payload = json.dumps(schema, ensure_ascii=False, indent=2, sort_keys=True) + "\n"
    out_path.write_text(payload, encoding="utf-8", newline="\n")
    return hashlib.sha256(payload.encode("utf-8")).hexdigest()
