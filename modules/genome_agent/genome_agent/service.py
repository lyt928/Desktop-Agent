from collections import Counter
from dataclasses import asdict

from .vcf_parser import VCFReader


def inspect_vcf(path, preview_limit=20):
    """Read every record, retaining only a bounded preview. Raises on any bad row."""
    if not isinstance(preview_limit, int) or not 0 <= preview_limit <= 1000:
        raise ValueError("preview_limit must be an integer between 0 and 1000")
    counts = Counter()
    chromosomes = Counter()
    types = Counter()
    preview = []
    with VCFReader(path) as reader:
        header = asdict(reader.header)
        for variant in reader:
            counts["total_records"] += 1
            counts["variant_records"] += bool(variant.alts)
            counts["alternate_alleles"] += len(variant.alts)
            counts["pass_records"] += variant.filter == "PASS"
            counts["unfiltered_records"] += variant.filter == "."
            counts["failed_filter_records"] += variant.filter not in ("PASS", ".")
            chromosomes[variant.chrom] += 1
            types.update(variant.variant_types)
            if len(preview) < preview_limit:
                preview.append(asdict(variant))
    warnings = []
    if not header["genome_build"]:
        warnings.append("Genome build unknown; do not perform coordinate-based annotation until confirmed")
    if not header["samples"]:
        warnings.append("Sites-only VCF: no personal genotype information")
    return {
        "schema_version": "1.0",
        "operation": "inspect_vcf",
        "header": header,
        "statistics": {k: counts[k] for k in ("total_records", "variant_records", "alternate_alleles",
                       "pass_records", "unfiltered_records", "failed_filter_records")},
        "chromosomes": dict(chromosomes),
        "allele_types": dict(types),
        "preview": preview,
        "preview_truncated": counts["total_records"] > len(preview),
        "warnings": warnings,
        "notice": "Structural data inspection only; no clinical annotation or medical diagnosis performed.",
    }
