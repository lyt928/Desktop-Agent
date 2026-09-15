"""Streaming reader for the documented small-variant VCF 4.2/4.3 subset."""

import gzip
import math
import re
import zlib
from pathlib import Path

from .models import Header, Variant


class VCFError(ValueError):
    """Invalid input or a valid VCF feature outside this reader's scope."""


def fail(line: int, message: str):
    raise VCFError(f"Line {line}: {message}")


def zygosity(gt: str | None) -> str:
    if gt is None:
        return "unavailable"
    alleles = re.split(r"[/|]", gt)
    if "." in alleles:
        return "missing" if all(a == "." for a in alleles) else "partial_missing"
    if len(alleles) == 1:
        return "haploid_reference" if alleles[0] == "0" else "haploid_alternate"
    if len(set(alleles)) > 1:
        return "heterozygous"
    return "homozygous_reference" if alleles[0] == "0" else "homozygous_alternate"


def variant_type(ref: str, alt: str) -> str:
    if alt == "*":
        return "spanning_deletion"
    if len(ref) == len(alt) == 1:
        return "SNV"
    return "MNV" if len(ref) == len(alt) else "indel"


class VCFReader:
    """Use as a context manager; errors never include the full genotype row."""

    def __init__(self, path: str | Path):
        self.path = Path(path)
        self.line = 0
        self.stream = None
        self.header = None
        self.header_lines = []
        self.raw_record = None

    def __enter__(self):
        if not (self.path.name.endswith(".vcf") or self.path.name.endswith(".vcf.gz")):
            raise VCFError("Supported input extensions: .vcf, .vcf.gz (BCF unsupported)")
        opener = gzip.open if self.path.name.endswith(".gz") else open
        self.stream = opener(self.path, "rt", encoding="utf-8")
        try:
            self.header = self._header()
        except BaseException:
            self.stream.close()
            raise
        return self

    def __exit__(self, *args):
        self.stream.close()

    def _read(self):
        try:
            row = self.stream.readline()
        except (gzip.BadGzipFile, EOFError, zlib.error, UnicodeError) as exc:
            raise VCFError("Unable to decode VCF (compression or encoding error)") from exc
        self.line += 1
        return row.rstrip("\r\n") if row else None

    def _header(self):
        first = self._read()
        if first not in ("##fileformat=VCFv4.2", "##fileformat=VCFv4.3"):
            fail(1, "Expected ##fileformat=VCFv4.2 or VCFv4.3; other versions unsupported")
        self.header_lines.append(first)
        references = []
        assemblies = []
        while (row := self._read()) is not None:
            self.header_lines.append(row)
            if row.startswith("##"):
                if "=" not in row[2:] or row.startswith("##fileformat="):
                    fail(self.line, "Invalid or repeated metadata declaration")
                if row.startswith("##reference="):
                    references.append(row.split("=", 1)[1])
                if row.startswith("##contig="):
                    assemblies.extend(re.findall(r'assembly="?([^,>" ]+)', row))
                continue
            columns = row.split("\t")
            if columns[:8] != ["#CHROM", "POS", "ID", "REF", "ALT", "QUAL", "FILTER", "INFO"]:
                fail(self.line, "Expected tab-separated #CHROM header with 8 fixed columns")
            if len(columns) == 9 or (len(columns) > 8 and columns[8] != "FORMAT"):
                fail(self.line, "FORMAT requires at least one sample column")
            samples = tuple(columns[9:])
            if len(set(samples)) != len(samples) or any(not s or re.search(r"\s", s) for s in samples):
                fail(self.line, "Sample names must be nonempty and unique without whitespace")
            builds = set()
            for text in references + assemblies:
                for token, canonical in (("GRCh37", "GRCh37"), ("hg19", "GRCh37"),
                                         ("GRCh38", "GRCh38"), ("hg38", "GRCh38")):
                    if re.search(r"(?<![A-Za-z0-9])" + token + r"(?![A-Za-z0-9])", text, re.I):
                        builds.add(canonical)
            if len(builds) > 1:
                fail(self.line, "Conflicting genome build declarations")
            return Header(first.split("=", 1)[1], tuple(references), next(iter(builds), None), samples)
        fail(self.line, "Missing #CHROM header")

    def __iter__(self):
        if self.header is None:
            raise RuntimeError("Use VCFReader inside a with statement")
        while (row := self._read()) is not None:
            if not row or row.startswith("#"):
                fail(self.line, "Empty row or unexpected header inside data")
            fields = row.split("\t")
            expected = 9 + len(self.header.samples) if self.header.samples else 8
            if len(fields) != expected or any(not f for f in fields):
                fail(self.line, f"Expected {expected} nonempty tab-separated fields")
            chrom, pos, ids, ref, alt, qual, filters, info = fields[:8]
            if re.search(r"\s", row):
                # Tabs delimit columns; spaces are not legal in this supported subset.
                if any(re.search(r"\s", f) for f in fields):
                    fail(self.line, "Whitespace within a field is unsupported")
            if chrom == "." or ":" in chrom:
                fail(self.line, "Invalid chromosome")
            if not re.fullmatch(r"[0-9]+", pos) or int(pos) < 1:
                fail(self.line, "POS must be a positive 1-based integer; telomeric sites unsupported")
            if not re.fullmatch(r"[ACGTNacgtn]+", ref):
                fail(self.line, "REF must contain nucleotide bases")
            alts = () if alt == "." else tuple(alt.split(","))
            for allele in alts:
                if not re.fullmatch(r"[ACGTNacgtn]+|\*", allele):
                    fail(self.line, "Unsupported ALT: symbolic/gVCF/breakend alleles require a full VCF backend")
            if len(set(a.upper() for a in alts)) != len(alts) or ref.upper() in [a.upper() for a in alts]:
                fail(self.line, "ALT alleles must be unique and different from REF")
            if qual != ".":
                try:
                    value = float(qual)
                except ValueError:
                    fail(self.line, "QUAL must be numeric or '.'")
                if not math.isfinite(value) or value < 0:
                    fail(self.line, "QUAL must be finite and nonnegative")
            filter_ids = filters.split(";")
            if any(not f for f in filter_ids) or len(set(filter_ids)) != len(filter_ids) or "0" in filter_ids:
                fail(self.line, "Invalid FILTER list")
            if len(filter_ids) > 1 and ({"PASS", "."} & set(filter_ids)):
                fail(self.line, "PASS and '.' cannot be combined with filter failures")
            genotypes = {}
            if self.header.samples:
                keys = fields[8].split(":")
                if any(not k for k in keys) or len(set(keys)) != len(keys) or "." in keys:
                    fail(self.line, "Invalid FORMAT keys")
                if "GT" in keys and keys[0] != "GT":
                    fail(self.line, "GT must be the first FORMAT key")
                for sample, value in zip(self.header.samples, fields[9:]):
                    values = value.split(":")
                    if len(values) > len(keys) or any(not v for v in values):
                        fail(self.line, "Sample fields do not match FORMAT")
                    gt = values[0] if keys[0] == "GT" else None
                    if gt is not None:
                        if not re.fullmatch(r"(?:0|[1-9][0-9]*|\.)(?:[/|](?:0|[1-9][0-9]*|\.))*", gt):
                            fail(self.line, "Malformed GT allele indices")
                        if any(int(a) > len(alts) for a in re.split(r"[/|]", gt) if a != "."):
                            fail(self.line, "GT index exceeds ALT allele count")
                    genotypes[sample] = gt
            identifiers = () if ids == "." else tuple(ids.split(";"))
            if any(not i for i in identifiers):
                fail(self.line, "Empty ID in identifier list")
            self.raw_record = row
            yield Variant(chrom, int(pos), identifiers,
                          tuple(i for i in identifiers if re.fullmatch(r"rs[0-9]+", i)),
                          ref, alts, filters, genotypes,
                          {s: zygosity(gt) for s, gt in genotypes.items()},
                          tuple(variant_type(ref, a) for a in alts))
