"""Three-way merge of cadgit (Python port of core-ts/src/merge.ts, object and layer rules).

A snapshot is {"layers": {key: info}, "objects": {oid: {"layer": key, "blob": hash}}}.
Run this file to check the port against the 29 test vectors shared by the
TypeScript and C# implementations.
"""
import json
from pathlib import Path

CONFLICT = object()


def three_way(b, o, t):
    """Rule (5) of the paper for one value; None means 'absent'."""
    if o == t: return o
    if o == b: return t
    if t == b: return o
    return CONFLICT


def merge_object(b, o, t):
    """Return (merged state, conflict kind or None) for one object."""
    part = lambda s, k: None if s is None else s[k]
    layer, blob = (three_way(part(b, k), part(o, k), part(t, k)) for k in ("layer", "blob"))
    if layer is None and blob is None: return None, None
    kind = None
    if (layer is None) != (blob is None): kind = "delete-edit" if o is None else "edit-delete"
    elif b is None: kind = "add-add" if o is not None and t is not None and o != t else None
    elif o is None: kind = "delete-edit" if t != b else None
    elif t is None: kind = "edit-delete" if o != b else None
    elif blob is CONFLICT: kind = "edit-edit"
    elif layer is CONFLICT: kind = "layer-layer"
    return (o, kind) if kind else ({"layer": layer, "blob": blob}, None)


def merge(base, ours, theirs):
    """Return (merged snapshot, [(oid or layer key, kind)])."""
    out, conflicts = {"layers": {}, "objects": {}}, []
    for oid in sorted(base["objects"].keys() | ours["objects"].keys() | theirs["objects"].keys()):
        state, kind = merge_object(*(s["objects"].get(oid) for s in (base, ours, theirs)))
        if kind: conflicts.append((oid, kind))
        if state is not None: out["objects"][oid] = state
    for key in sorted(base["layers"].keys() | ours["layers"].keys() | theirs["layers"].keys()):
        o = ours["layers"].get(key); r = three_way(base["layers"].get(key), o, theirs["layers"].get(key))
        if r is CONFLICT: conflicts.append((key, "layer-props")); r = o
        if r is not None: out["layers"][key] = r
    return out, conflicts


def check():
    vectors = json.load(open(Path(__file__).parent / "data" / "merge_vectors.json", encoding="utf-8"))
    for v in vectors:
        got, conflicts = merge(v["base"], v["ours"], v["theirs"])
        assert got == v["expected"]["merged"], v["name"]
        assert conflicts == [(c["oid"] or c["layer"], c["kind"]) for c in v["expected"]["conflicts"]], v["name"]
    return len(vectors)


if __name__ == "__main__":
    print(check(), "merge vectors passed")
