import argparse
import json
import sys

from .service import inspect_vcf
from .vcf_parser import VCFError


def main():
    parser = argparse.ArgumentParser(description="Offline Personal Genome Agent: inspect VCF")
    parser.add_argument("path", help="Local .vcf or .vcf.gz file")
    parser.add_argument("--preview-limit", type=int, default=20)
    args = parser.parse_args()
    try:
        result = inspect_vcf(args.path, args.preview_limit)
    except (VCFError, ValueError, OSError, EOFError) as exc:
        # I/O errors can contain sensitive paths; return a stable code instead.
        message = str(exc) if isinstance(exc, ValueError) and not isinstance(exc, UnicodeError) else "Unable to read VCF (I/O, compression or encoding error)"
        print(json.dumps({"schema_version": "1.0", "error": {"code": "VCF_INPUT_ERROR", "message": message}}), file=sys.stderr)
        return 2
    print(json.dumps(result, ensure_ascii=True))
    return 0


if __name__ == "__main__":
    sys.exit(main())
