"""Transactional local VCF import. Original inputs are never modified."""
from collections import Counter
from dataclasses import asdict
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import sqlite3
import tempfile
import uuid

from ..vcf_parser import VCFReader, VCFError
from .schema import APPLICATION_ID, SCHEMA_VERSION, STATEMENTS

PARSER_VERSION = "genome-vcf-0.2"


def utc_now():
    return datetime.now(timezone.utc).isoformat()


def default_db_path():
    base = os.environ.get("LOCALAPPDATA")
    if base:
        return Path(base) / "DesktopAgent" / "Genome" / "genome.sqlite3"
    # Fallback supports library tests/non-Windows development without a repo DB.
    return Path.home() / ".local" / "share" / "DesktopAgent" / "Genome" / "genome.sqlite3"


class ImportFailure(Exception):
    def __init__(self, run_id, code, message):
        super().__init__(message)
        self.run_id, self.code = run_id, code


class _Cancelled(Exception):
    pass


def _check_cancel(cancel_check):
    if cancel_check is not None and cancel_check():
        raise _Cancelled()


class GenomeStore:
    """Use with; one connection per operation/thread, bounded query pages."""

    def __init__(self, path=None, *, create=True, timeout=5.0):
        self.path = Path(path) if path is not None else default_db_path()
        self.connection = None
        if create:
            self.path.parent.mkdir(parents=True, exist_ok=True)
            target = str(self.path)
        else:
            target = self.path.resolve().as_uri() + "?mode=ro"
        try:
            self.connection = sqlite3.connect(target, timeout=timeout, isolation_level=None,
                                             uri=not create)
            self.connection.row_factory = sqlite3.Row
            self.connection.execute("PRAGMA foreign_keys=ON")
            if create:
                self.connection.execute("BEGIN IMMEDIATE")
                self._schema(allow_create=True)
                self.connection.commit()
            else:
                self._schema(allow_create=False)
        except BaseException:
            if self.connection is not None:
                self.connection.close()
            raise

    def _schema(self, allow_create):
        db = self.connection
        version = db.execute("PRAGMA user_version").fetchone()[0]
        app = db.execute("PRAGMA application_id").fetchone()[0]
        if version == 0 and app == 0 and allow_create:
            existing = db.execute("SELECT name FROM sqlite_master WHERE name NOT LIKE 'sqlite_%'").fetchall()
            if existing:
                raise ValueError("Refusing to initialize a non-Genome database")
            for statement in STATEMENTS:
                db.execute(statement)
            db.execute(f"PRAGMA application_id={APPLICATION_ID}")
            db.execute(f"PRAGMA user_version={SCHEMA_VERSION}")
        elif version != SCHEMA_VERSION or app != APPLICATION_ID:
            raise ValueError("Unsupported Genome database schema; migration is required")

    def __enter__(self):
        return self

    def __exit__(self, *args):
        self.connection.close()

    def import_vcf(self, path, *, cancel_check=None):
        """Each call creates a new run, even for the same bytes. No dedup overwrite.

        Snapshot raw input to a temporary file beside the DB while hashing; then
        stream that snapshot into a single transaction. Its hash identifies the
        actual bytes parsed, not an independently re-read source path.
        """
        db = self.connection
        run_id = uuid.uuid4().hex
        db.execute("INSERT INTO analysis_runs(run_id,status,started_at,parser_version) VALUES(?,?,?,?)",
                   (run_id, "RUNNING", utc_now(), PARSER_VERSION))
        try:
            source = Path(path)
            if not (source.name.endswith(".vcf") or source.name.endswith(".vcf.gz")):
                raise VCFError("Supported input extensions: .vcf, .vcf.gz (BCF unsupported)")
            with tempfile.TemporaryDirectory(prefix="genome-import-", dir=self.path.parent) as temporary:
                snapshot = Path(temporary) / ("input.vcf.gz" if source.name.endswith(".gz") else "input.vcf")
                sha, size = hashlib.sha256(), 0
                with source.open("rb") as incoming, snapshot.open("xb") as outgoing:
                    before = os.fstat(incoming.fileno())
                    for chunk in iter(lambda: incoming.read(1024 * 1024), b""):
                        _check_cancel(cancel_check)
                        sha.update(chunk)
                        size += len(chunk)
                        if size > before.st_size:
                            raise VCFError("Input changed during snapshot; retry with a stable file")
                        outgoing.write(chunk)
                    after = os.fstat(incoming.fileno())
                if (before.st_size, before.st_mtime_ns) != (after.st_size, after.st_mtime_ns):
                    raise VCFError("Input changed during snapshot; retry with a stable file")
                _check_cancel(cancel_check)
                fingerprint = sha.hexdigest()
                duplicate = db.execute("SELECT run_id FROM analysis_runs WHERE input_sha256=? AND status='COMPLETED' ORDER BY started_at DESC LIMIT 1",
                                       (fingerprint,)).fetchone()
                db.execute("UPDATE analysis_runs SET input_sha256=?, input_bytes=?, same_input_as=? WHERE run_id=?",
                           (fingerprint, size, duplicate[0] if duplicate else None, run_id))
                db.execute("BEGIN IMMEDIATE")
                with VCFReader(snapshot) as reader:
                    header = asdict(reader.header)
                    db.execute("UPDATE analysis_runs SET header_json=?, raw_header=? WHERE run_id=?",
                               (json.dumps(header), "\n".join(reader.header_lines) + "\n", run_id))
                    db.executemany("INSERT INTO samples VALUES(?,?,?)",
                                   [(run_id, name, i) for i, name in enumerate(reader.header.samples)])
                    counts, chromosomes, types = Counter(), Counter(), Counter()
                    sample_counts = {name: Counter() for name in reader.header.samples}
                    for index, variant in enumerate(reader, 1):
                        _check_cancel(cancel_check)
                        db.execute("INSERT INTO variants VALUES(?,?,?,?,?,?,?,?,?,?,?)",
                                   (run_id, index, variant.chrom, variant.position, variant.ref,
                                    json.dumps(variant.alts), json.dumps(variant.ids), json.dumps(variant.rsids),
                                    variant.filter, json.dumps(variant.variant_types), reader.raw_record))
                        db.executemany("INSERT INTO genotypes VALUES(?,?,?,?,?)",
                                       [(run_id, index, name, gt, variant.zygosity[name])
                                        for name, gt in variant.genotypes.items()])
                        counts["total_records"] += 1
                        counts["variant_records"] += bool(variant.alts)
                        counts["alternate_alleles"] += len(variant.alts)
                        counts["pass_records"] += variant.filter == "PASS"
                        counts["unfiltered_records"] += variant.filter == "."
                        counts["failed_filter_records"] += variant.filter not in ("PASS", ".")
                        chromosomes[variant.chrom] += 1
                        types.update(variant.variant_types)
                        for name, state in variant.zygosity.items():
                            sample_counts[name][state] += 1
                    _check_cancel(cancel_check)
                    summary = {"statistics": {key: counts[key] for key in
                               ("total_records", "variant_records", "alternate_alleles", "pass_records",
                                "unfiltered_records", "failed_filter_records")},
                               "chromosomes": dict(chromosomes), "allele_types": dict(types),
                               "sample_zygosity_counts": {name: dict(c) for name, c in sample_counts.items()},
                               "warnings": []}
                    if not header["genome_build"]:
                        summary["warnings"].append("Genome build unknown; annotation not ready")
                    if not header["samples"]:
                        summary["warnings"].append("Sites-only VCF; no personal genotype data")
                # Clean the transient copy before declaring import success.
            db.execute("UPDATE analysis_runs SET status='COMPLETED', finished_at=?, summary_json=? WHERE run_id=?",
                       (utc_now(), json.dumps(summary), run_id))
            db.commit()
        except BaseException as exc:
            db.rollback()
            cancelled = isinstance(exc, (_Cancelled, KeyboardInterrupt))
            status = "CANCELLED" if cancelled else "FAILED"
            code = "IMPORT_CANCELLED" if cancelled else (
                "VCF_INPUT_ERROR" if isinstance(exc, VCFError) else
                "STORAGE_ERROR" if isinstance(exc, sqlite3.Error) else
                "INPUT_IO_ERROR" if isinstance(exc, OSError) else "IMPORT_ERROR")
            message = ("Import cancelled" if cancelled else str(exc) if isinstance(exc, VCFError)
                       else "Import failed; no variant records were committed")
            try:
                db.execute("UPDATE analysis_runs SET status=?, finished_at=?, error_code=?, error_message=? WHERE run_id=?",
                           (status, utc_now(), code, message, run_id))
            except sqlite3.Error:
                # Severe storage failure may leave RUNNING; never report success.
                raise ImportFailure(run_id, "STORAGE_ERROR", "Unable to persist failure status; inspect run before retry") from exc
            if isinstance(exc, SystemExit):
                raise
            raise ImportFailure(run_id, code, message) from exc
        return self.get_run(run_id)

    @staticmethod
    def _run(row):
        item = dict(row)
        for field in ("header", "summary"):
            encoded = item.pop(field + "_json")
            item[field] = json.loads(encoded) if encoded else None
        # Raw header may contain input paths; return only via explicit SQL inspection.
        item.pop("raw_header")
        return item

    def get_run(self, run_id):
        row = self.connection.execute("SELECT * FROM analysis_runs WHERE run_id=?", (run_id,)).fetchone()
        if row is None:
            raise LookupError("Analysis run not found")
        return self._run(row)

    def list_runs(self, *, limit=20, offset=0):
        self._page(limit, offset)
        rows = self.connection.execute("SELECT * FROM analysis_runs ORDER BY started_at DESC, run_id LIMIT ? OFFSET ?",
                                       (limit, offset)).fetchall()
        return [self._run(row) for row in rows]

    @staticmethod
    def _page(limit, offset):
        if type(limit) is not int or not 1 <= limit <= 1000 or type(offset) is not int or offset < 0:
            raise ValueError("limit must be 1..1000 and offset must be nonnegative")

    def variants(self, run_id, *, limit=20, offset=0, include_raw=False):
        self._page(limit, offset)
        run = self.get_run(run_id)
        if run["status"] != "COMPLETED":
            raise ValueError("Variant results are available only for completed runs")
        rows = self.connection.execute("SELECT * FROM variants WHERE run_id=? AND record_index>? ORDER BY record_index LIMIT ?",
                                       (run_id, offset, limit)).fetchall()
        result = []
        for row in rows:
            item = dict(row)
            if not include_raw:
                item.pop("raw_record")
            for key in ("alts", "ids", "rsids", "variant_types"):
                item[key] = json.loads(item.pop(key + "_json"))
            genotypes = self.connection.execute("SELECT sample_name,genotype,zygosity FROM genotypes WHERE run_id=? AND record_index=?",
                                                (run_id, item["record_index"])).fetchall()
            item["genotypes"] = {r[0]: r[1] for r in genotypes}
            item["zygosity"] = {r[0]: r[2] for r in genotypes}
            result.append(item)
        return result
