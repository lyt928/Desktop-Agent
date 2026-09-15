"""Explicit public-data fetch/verify commands; never run at application startup."""
import argparse
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path
import re
import tempfile
from urllib.request import urlopen

MODULE = Path(__file__).resolve().parents[1]
ROOT = MODULE / "data" / "public"
CATALOG = MODULE / "data" / "sources.json"


def digests(path):
    sha, md5 = hashlib.sha256(), hashlib.md5()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            sha.update(chunk)
            md5.update(chunk)
    return sha.hexdigest(), md5.hexdigest()


def target(entry, root):
    root = root.resolve()
    path = (root / entry["path"]).resolve()
    if not path.is_relative_to(root) or path == root:
        raise ValueError("Dataset path escapes data/public")
    return path


def provider_checksum(entry):
    if not entry.get("md5_url"):
        return None
    with urlopen(entry["md5_url"], timeout=60) as response:
        body = response.read(100000).decode("utf-8")
    name = entry["url"].rsplit("/", 1)[-1]
    for line in body.splitlines():
        parts = line.strip().split()
        if len(parts) == 2 and re.fullmatch(r"[a-fA-F0-9]{32}", parts[0]):
            if parts[1].lstrip("*").replace("\\", "/").rsplit("/", 1)[-1] == name:
                return parts[0].lower()
    raise ValueError("Provider checksum file has no matching filename")


def verify(entry, root=ROOT):
    path = target(entry, root)
    receipt = json.loads(path.with_name(path.name + ".receipt.json").read_text(encoding="utf-8"))
    sha, md5 = digests(path)
    if receipt["source_url"] != entry["url"] or receipt["path"] != entry["path"]:
        raise ValueError("Receipt source mismatch")
    if sha != receipt["sha256"] or path.stat().st_size != receipt["bytes"]:
        raise ValueError("Local data integrity mismatch")
    if receipt.get("provider_md5") and md5 != receipt["provider_md5"]:
        raise ValueError("Provider MD5 mismatch")
    return {"id": entry["id"], "status": "verified", "bytes": path.stat().st_size}


def fetch(entry, root=ROOT):
    path = target(entry, root)
    if path.exists():
        return verify(entry, root)
    receipt_path = path.with_name(path.name + ".receipt.json")
    if receipt_path.exists():
        raise ValueError("Receipt already exists without data; inspect before recovery")
    path.parent.mkdir(parents=True, exist_ok=True)
    expected = provider_checksum(entry)
    temporary = None
    try:
        with tempfile.NamedTemporaryFile(dir=path.parent, suffix=".part", delete=False) as out:
            temporary = Path(out.name)
            with urlopen(entry["url"], timeout=60) as response:
                length = response.headers.get("Content-Length")
                modified = response.headers.get("Last-Modified")
                resolved_url = response.geturl()
                size = 0
                for chunk in iter(lambda: response.read(1024 * 1024), b""):
                    size += len(chunk)
                    if size > entry.get("max_bytes", 350 * 1024 * 1024):
                        raise ValueError("Download exceeds catalog size limit")
                    out.write(chunk)
        if not size or (length and int(length) != size):
            raise ValueError("Empty or incomplete download")
        sha, md5 = digests(temporary)
        if expected and expected != md5:
            raise ValueError("Downloaded file does not match provider MD5")
        if entry["format"] == "json":
            json.loads(temporary.read_text(encoding="utf-8"))
        if entry["format"] == "csv" and "GENE SYMBOL" not in temporary.read_text(encoding="utf-8")[:3000]:
            raise ValueError("Unexpected ClinGen CSV header")
        if entry["format"] == "vcf.gz":
            import gzip
            with gzip.open(temporary, "rt", encoding="utf-8") as stream:
                if not stream.readline().startswith("##fileformat=VCF"):
                    raise ValueError("Unexpected VCF header")
        receipt = {"id": entry["id"], "path": entry["path"], "source_url": entry["url"],
                   "resolved_url": resolved_url, "release": entry["release"], "build": entry.get("build"),
                   "downloaded_at_utc": datetime.now(timezone.utc).isoformat(),
                   "http_last_modified": modified, "bytes": size, "sha256": sha,
                   "provider_md5": expected, "provider_md5_url": entry.get("md5_url"),
                   "note": "Raw public reference data, not a personal clinical interpretation"}
        # Path.rename on Windows refuses to overwrite an existing destination.
        temporary.rename(path)
        temporary = None
        with receipt_path.open("x", encoding="utf-8") as out:
            json.dump(receipt, out, indent=2, ensure_ascii=False)
            out.write("\n")
        return {"id": entry["id"], "status": "downloaded", "bytes": size}
    finally:
        if temporary is not None:
            temporary.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["fetch", "verify"])
    parser.add_argument("--id", action="append", help="Specific catalog IDs; default: all")
    args = parser.parse_args()
    entries = json.loads(CATALOG.read_text(encoding="utf-8"))["datasets"]
    if args.id:
        unknown = set(args.id) - {e["id"] for e in entries}
        if unknown:
            parser.error("Unknown dataset IDs: " + ", ".join(sorted(unknown)))
        entries = [e for e in entries if e["id"] in args.id]
    def run(entry):
        try:
            return fetch(entry) if args.action == "fetch" else verify(entry)
        except Exception as exc:
            return {"id": entry["id"], "status": "error", "message": str(exc)}
    with ThreadPoolExecutor(max_workers=3) as pool:
        results = list(pool.map(run, entries))
    print(json.dumps(results, indent=2))
    return int(any(r["status"] == "error" for r in results))


if __name__ == "__main__":
    raise SystemExit(main())
