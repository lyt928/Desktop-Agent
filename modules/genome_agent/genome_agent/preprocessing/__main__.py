import argparse
from contextlib import ExitStack
import json
import sqlite3
import sys

from ..database import GenomeStore
from .normalize import preprocess_run, resolve_build
from .reference import FastaReference, PreprocessingError


def main():
    parser = argparse.ArgumentParser(description="Reference-checked allele preprocessing of a stored run page")
    parser.add_argument("run_id")
    parser.add_argument("--db")
    parser.add_argument("--build", help="Explicit input build; may not override conflicting header")
    parser.add_argument("--reference", help="Uncompressed FASTA, no automatic download")
    parser.add_argument("--reference-build", help="Assembly declared by reference provider")
    parser.add_argument("--reference-sha256", help="Expected SHA-256 from reference provenance")
    parser.add_argument("--limit", type=int, default=20)
    parser.add_argument("--offset", type=int, default=0)
    args = parser.parse_args()
    try:
        if bool(args.reference) != bool(args.reference_build) or bool(args.reference) != bool(args.reference_sha256):
            raise PreprocessingError("REFERENCE_ARGUMENTS", "Reference path, build and SHA-256 must be supplied together")
        with ExitStack() as stack:
            store = stack.enter_context(GenomeStore(args.db, create=False))
            reference = stack.enter_context(FastaReference(args.reference, build=args.reference_build,
                          expected_sha256=args.reference_sha256)) if args.reference else None
            result = preprocess_run(store, args.run_id, reference=reference, declared_build=args.build,
                                    limit=args.limit, offset=args.offset)
        print(json.dumps(result))
        return 0
    except (PreprocessingError, ValueError, OSError, sqlite3.Error, LookupError) as exc:
        error = {"code": exc.code if isinstance(exc, PreprocessingError) else "PREPROCESSING_ERROR",
                 "message": str(exc) if isinstance(exc, (ValueError, LookupError)) else "Unable to read preprocessing inputs"}
        print(json.dumps({"schema_version": "1.0", "error": error}), file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
