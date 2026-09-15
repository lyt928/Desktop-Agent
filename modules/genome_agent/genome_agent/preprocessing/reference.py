import hashlib
import os
from pathlib import Path
import re


class PreprocessingError(ValueError):
    def __init__(self, code, message):
        super().__init__(message)
        self.code = code


def canonical_build(value):
    if value is None:
        return None
    builds = {"grch37": "GRCh37", "hg19": "GRCh37", "grch38": "GRCh38", "hg38": "GRCh38"}
    try:
        return builds[value.lower()]
    except (KeyError, AttributeError):
        raise PreprocessingError("UNSUPPORTED_BUILD", "Supported nuclear builds: GRCh37/GRCh38") from None


def canonical_chrom(value):
    chrom = value[3:] if value.lower().startswith("chr") else value
    chrom = chrom.upper()
    if chrom in {str(i) for i in range(1, 23)} | {"X", "Y"}:
        return chrom
    raise PreprocessingError("UNSUPPORTED_CONTIG", "Only nuclear chromosomes 1-22, X and Y are supported")


class FastaReference:
    """Read-only, checksum-pinned, uncompressed FASTA with regular line widths.

    Index and SHA-256 are built in one sequential scan. Only contig offsets are
    retained; sequence queries seek to the required bases. Build is a caller
    declaration, not an assembly identity inferred from sequence matches.
    """

    def __init__(self, path, *, build, expected_sha256):
        self.build = canonical_build(build)
        if self.build is None:
            raise PreprocessingError("BUILD_REQUIRED", "Reference build declaration is required")
        if not isinstance(expected_sha256, str) or not re.fullmatch(r"[a-fA-F0-9]{64}", expected_sha256):
            raise PreprocessingError("REFERENCE_CHECKSUM_REQUIRED", "Expected reference SHA-256 is required")
        self.stream = Path(path).open("rb")
        try:
            before = os.fstat(self.stream.fileno())
            self.index = {}
            digest = hashlib.sha256()
            current = None
            previous = None
            def finish():
                if current is not None and current["length"] == 0:
                    raise PreprocessingError("INVALID_FASTA", "Empty reference contig")
            while True:
                offset = self.stream.tell()
                raw = self.stream.readline()
                if not raw:
                    break
                digest.update(raw)
                line = raw.rstrip(b"\r\n")
                if line.startswith(b">"):
                    finish()
                    try:
                        name = line[1:].split()[0].decode("ascii")
                    except (IndexError, UnicodeError):
                        raise PreprocessingError("INVALID_FASTA", "Invalid FASTA sequence name") from None
                    try:
                        key = canonical_chrom(name)
                    except PreprocessingError:
                        key = "other:" + name
                    if key in self.index:
                        raise PreprocessingError("AMBIGUOUS_CONTIG", "Duplicate or ambiguous reference contig aliases")
                    current = {"name": name, "length": 0, "offset": self.stream.tell(), "bases": 0, "width": 0}
                    self.index[key] = current
                    previous = None
                else:
                    if current is None or not line or not re.fullmatch(b"[ACGTNacgtn]+", line):
                        raise PreprocessingError("INVALID_FASTA", "Uncompressed ACGTN FASTA required")
                    if previous is not None and previous != (current["bases"], current["width"]):
                        raise PreprocessingError("INVALID_FASTA", "Only the final sequence line may have a different width")
                    if current["length"] == 0:
                        current.update(offset=offset, bases=len(line), width=len(raw))
                    elif len(line) > current["bases"]:
                        raise PreprocessingError("INVALID_FASTA", "Irregular FASTA sequence line length")
                    previous = (len(line), len(raw))
                    current["length"] += len(line)
            finish()
            if not self.index:
                raise PreprocessingError("INVALID_FASTA", "Empty reference FASTA")
            self.sha256 = digest.hexdigest()
            if self.sha256 != expected_sha256.lower():
                raise PreprocessingError("REFERENCE_CHECKSUM_MISMATCH", "Reference SHA-256 does not match")
            self.signature = (before.st_size, before.st_mtime_ns)
            self._check_unchanged()
        except BaseException:
            self.stream.close()
            raise

    def __enter__(self):
        return self

    def __exit__(self, *args):
        self.stream.close()

    def _check_unchanged(self):
        now = os.fstat(self.stream.fileno())
        if (now.st_size, now.st_mtime_ns) != self.signature:
            raise PreprocessingError("REFERENCE_CHANGED", "Reference file changed during use")

    @property
    def provenance(self):
        return {"build": self.build, "build_provenance": "caller_declared",
                "sha256": self.sha256, "checksum_verified": True,
                "format": "uncompressed_fasta", "scope": "nuclear_primary_chromosomes"}

    def fetch(self, chrom, position, length):
        self._check_unchanged()
        key = canonical_chrom(chrom)
        if key not in self.index:
            raise PreprocessingError("REFERENCE_CONTIG_MISSING", "Chromosome missing from reference")
        entry = self.index[key]
        if type(position) is not int or type(length) is not int or position < 1 or length < 1 or position + length - 1 > entry["length"]:
            raise PreprocessingError("REFERENCE_BOUNDS", "Variant exceeds reference contig bounds")
        # Convert 1-based sequence position to byte offsets, skipping line endings.
        start = position - 1
        end = start + length - 1
        byte_start = entry["offset"] + start // entry["bases"] * entry["width"] + start % entry["bases"]
        byte_end = entry["offset"] + end // entry["bases"] * entry["width"] + end % entry["bases"]
        self.stream.seek(byte_start)
        sequence = self.stream.read(byte_end - byte_start + 1).replace(b"\n", b"").replace(b"\r", b"").upper()
        self._check_unchanged()
        if len(sequence) != length or not re.fullmatch(b"[ACGTN]+", sequence):
            raise PreprocessingError("REFERENCE_READ_ERROR", "Reference sequence read is inconsistent")
        return sequence.decode("ascii")
