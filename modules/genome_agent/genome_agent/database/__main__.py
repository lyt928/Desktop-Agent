import argparse
import json
import sqlite3
import sys

from .store import GenomeStore, ImportFailure


def main():
    parser = argparse.ArgumentParser(description="Local Genome SQLite import/query")
    sub = parser.add_subparsers(dest="action", required=True)
    for name in ("import", "runs", "show", "variants"):
        command = sub.add_parser(name)
        command.add_argument("--db", help="SQLite file; default is local app data")
        if name == "import":
            command.add_argument("path")
        if name in ("show", "variants"):
            command.add_argument("run_id")
        if name in ("runs", "variants"):
            command.add_argument("--limit", type=int, default=20)
            command.add_argument("--offset", type=int, default=0)
        if name == "variants":
            command.add_argument("--include-raw", action="store_true")
    args = parser.parse_args()
    try:
        with GenomeStore(args.db, create=args.action == "import") as store:
            if args.action == "import":
                result = store.import_vcf(args.path)
            elif args.action == "runs":
                result = store.list_runs(limit=args.limit, offset=args.offset)
            elif args.action == "show":
                result = store.get_run(args.run_id)
            else:
                result = store.variants(args.run_id, limit=args.limit, offset=args.offset, include_raw=args.include_raw)
        print(json.dumps({"schema_version": "1.0", "operation": "database_" + args.action, "result": result}))
        return 0
    except ImportFailure as exc:
        error = {"code": exc.code, "message": str(exc), "run_id": exc.run_id}
        code = 3 if exc.code == "IMPORT_CANCELLED" else 2
    except (sqlite3.Error, OSError, ValueError, LookupError) as exc:
        error = {"code": "DATABASE_ERROR", "message": str(exc) if isinstance(exc, (ValueError, LookupError)) else "Unable to access Genome database"}
        code = 2
    print(json.dumps({"schema_version": "1.0", "error": error}), file=sys.stderr)
    return code


if __name__ == "__main__":
    raise SystemExit(main())
