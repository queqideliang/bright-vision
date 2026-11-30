"""Convert a local BV JSON ZIP to BV binary geometry; source is never overwritten.

Usage: python convert-geometry-binary.py input.zip output.zip [--store-geometry]
Geometry IDs are opaque associations: legacy JSON can have lost the original
negative-zero bits used in the exporter's hash. This is a transport conversion,
not a reconstruction of those original bits or a Revit re-export.
"""
import array
import hashlib
import json
import math
import os
import re
from pathlib import Path
import shutil
import struct
import sys
import time
import uuid
import zipfile

MAX_BYTES = 64 * 1024**2
TARGET_BYTES = 16 * 1024**2
FIELDS = ("positions", "indices", "normals", "uv")


def encode(key, value):
    if not isinstance(key, str) or not key or len(key.encode('utf-16-le')) // 2 > 1024 or key in ("__proto__", "prototype", "constructor"):
        raise ValueError("Invalid geometry identifier")
    raw_id = key.encode("utf-8")
    if len(raw_id) > 4096 or value.get("type") != "MESH":
        raise ValueError("Invalid geometry record")
    values = [value.get(field, []) for field in FIELDS]
    if any(not isinstance(items, list) for items in values):
        raise ValueError("Invalid numeric array")
    p, i, n, uv = map(len, values)
    if not p or p % 3 or not i or i % 3 or n not in (0, p) or uv not in (0, p // 3 * 2):
        raise ValueError("Invalid mesh layout")
    size = ((32 + len(raw_id) + 7) // 8) * 8
    for count, width in zip((p, i, n, uv), (8, 4, 8, 8)):
        size = ((size + 7) // 8) * 8 + count * width
    size = ((size + 7) // 8) * 8
    if size > MAX_BYTES - 16:
        raise ValueError("A geometry record exceeds 64 MiB")
    for index in values[1]:
        if type(index) not in (int, float) or not math.isfinite(index) or index != int(index) or not 0 <= index < p // 3 or index > 0xffffffff:
            raise ValueError("Invalid triangle index")
    for index in (0, 2, 3):
        if any(type(v) not in (int, float) or not math.isfinite(v) for v in values[index]):
            raise ValueError("Non-finite numeric value")
    result = bytearray(32)
    result.extend(raw_id)
    for index, items in enumerate(values):
        result.extend(bytes((-len(result)) % 8))
        data = array.array("I" if index == 1 else "d", map(int, items) if index == 1 else items)
        if data.itemsize != (4 if index == 1 else 8):
            raise ValueError("Host numeric width is unsupported")
        if sys.byteorder != "little":
            data.byteswap()
        result.extend(data.tobytes())
    result.extend(bytes((-len(result)) % 8))
    if len(result) > MAX_BYTES - 16:
        raise ValueError("A geometry record exceeds 64 MiB")
    struct.pack_into("<8I", result, 0, len(result), len(raw_id), p, i, n, uv, 0, 0)
    return result


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError("Duplicate JSON key: " + key)
        result[key] = value
    return result


def json_number_integer(text):
    # JSON.parse retains the sign of a literal -0; Python's default int parser does not.
    return -0.0 if text == '-0' else int(text)


def convert(source, destination, store_geometry=False):
    source, destination = Path(source).resolve(), Path(destination).resolve()
    if source == destination or destination.exists():
        raise ValueError("Choose a new output path; existing files are never replaced")
    before = source.stat()
    temporary = destination.with_name("." + destination.name + ".binary-" + uuid.uuid4().hex + ".tmp")
    started = time.perf_counter()
    geometries, old_bytes, binary_bytes, chunks = 0, 0, 0, 0
    seen = set()
    try:
        with zipfile.ZipFile(source) as input_zip, zipfile.ZipFile(temporary, "x", compression=zipfile.ZIP_DEFLATED, compresslevel=1, allowZip64=True) as output_zip:
            names = input_zip.namelist()
            if len(names) != len(set(n.lower() for n in names)):
                raise ValueError("Duplicate ZIP entry")
            if "manifest.json" not in names or any(n.endswith(".bin") and n.startswith("geometries/") for n in names):
                raise ValueError("Expected one root-level legacy BV JSON model")
            if input_zip.getinfo("manifest.json").file_size > 1024**2:
                raise ValueError("Manifest exceeds 1 MiB")
            manifest = json.loads(input_zip.read("manifest.json"), object_pairs_hook=unique_object)
            if manifest.get("geometryEncoding") not in (None, "json"):
                raise ValueError("Unsupported source geometry encoding")
            payload = bytearray(b"BVGEOM01" + bytes(8))
            count = 0

            def flush():
                nonlocal payload, count, chunks, binary_bytes
                if not count:
                    return
                struct.pack_into("<I", payload, 8, count)
                chunks += 1
                binary_bytes += len(payload)
                output_zip.writestr(f"geometries/g{chunks:05d}.bin", payload,
                    compress_type=zipfile.ZIP_STORED if store_geometry else zipfile.ZIP_DEFLATED)
                payload = bytearray(b"BVGEOM01" + bytes(8))
                count = 0

            for info in input_zip.infolist():
                if info.filename == "manifest.json":
                    continue
                if re.fullmatch(r"geometries/[^/]+\.json", info.filename):
                    if info.file_size > MAX_BYTES:
                        raise ValueError("Legacy JSON entry exceeds bounded 64 MiB conversion input")
                    raw = json.loads(input_zip.read(info), object_pairs_hook=unique_object, parse_int=json_number_integer)
                    if not isinstance(raw, dict):
                        raise ValueError("Expected geometry object")
                    old_bytes += info.file_size
                    for key, value in raw.items():
                        if key in seen:
                            raise ValueError("Duplicate geometry identifier")
                        seen.add(key)
                        encoded = encode(key, value)
                        if count and len(payload) + len(encoded) > TARGET_BYTES:
                            flush()
                        payload.extend(encoded)
                        count += 1
                        geometries += 1
                    print(json.dumps({"entry": info.filename, "geometries": geometries}), flush=True)
                else:
                    # Byte-for-byte logical content, including source properties and attachments.
                    with input_zip.open(info) as src, output_zip.open(info.filename, "w", force_zip64=True) as dst:
                        shutil.copyfileobj(src, dst, 1024**2)
            flush()
            if not geometries:
                raise ValueError("No source geometry")
            manifest["geometryEncoding"] = "bv-geometry-v1"
            # Original export timing/bytes remain historical provenance, explicitly labeled.
            manifest["geometryTransportConversion"] = {"schema": "BV.GeometryTransportConversion/1", "sourceGeometryJsonBytes": old_bytes,
                "binaryGeometryBytes": binary_bytes, "geometries": geometries, "chunks": chunks,
                "sourceExportStatisticsUnchanged": True, "compression": "stored" if store_geometry else "deflate-fastest",
                "precision": "legacy JSON parsed float64; original hash IDs retained as opaque associations"}
            output_zip.writestr("manifest.json", json.dumps(manifest, ensure_ascii=False, separators=(",", ":")).encode("utf-8"))
        after = source.stat()
        if (before.st_size, before.st_mtime_ns) != (after.st_size, after.st_mtime_ns):
            raise ValueError("Source changed during conversion")
        # link creation fails atomically if the destination already exists, on Windows and POSIX.
        os.link(temporary, destination)
        temporary.unlink()
    finally:
        if temporary.exists():
            temporary.unlink()
    digest = hashlib.sha256()
    with destination.open("rb") as file:
        while block := file.read(8 * 1024**2):
            digest.update(block)
    return {"result": "PASS", "source": str(source), "destination": str(destination), "geometries": geometries,
        "sourceBytes": before.st_size, "outputBytes": destination.stat().st_size, "sourceGeometryJsonBytes": old_bytes,
        "binaryGeometryBytes": binary_bytes, "chunks": chunks, "seconds": time.perf_counter() - started, "sha256": digest.hexdigest()}


if __name__ == "__main__":
    if len(sys.argv) not in (3, 4) or (len(sys.argv) == 4 and sys.argv[3] != '--store-geometry'):
        raise SystemExit(__doc__)
    print(json.dumps(convert(sys.argv[1], sys.argv[2], len(sys.argv) == 4), ensure_ascii=False), flush=True)
