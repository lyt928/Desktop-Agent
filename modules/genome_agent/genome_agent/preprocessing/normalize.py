from dataclasses import asdict, is_dataclass
import re

from .reference import canonical_build, canonical_chrom, PreprocessingError

NORMALIZATION_VERSION = "biallelic-left-v1"


def resolve_build(header_build, declared_build=None, reference=None):
    header = canonical_build(header_build)
    declared = canonical_build(declared_build)
    if header and declared and header != declared:
        raise PreprocessingError("BUILD_CONFLICT", "Explicit build conflicts with VCF header; no liftover performed")
    build = declared or header
    if build and reference and build != reference.build:
        raise PreprocessingError("BUILD_CONFLICT", "VCF and reference builds differ")
    return build


def normalize_allele(chrom, position, ref, alt, build, reference, *, max_shift=10000):
    build = canonical_build(build)
    chrom = canonical_chrom(chrom)
    if type(position) is not int or position < 1:
        raise PreprocessingError("INVALID_POSITION", "Positive 1-based position required")
    ref, alt = ref.upper(), alt.upper()
    if not re.fullmatch(r"[ACGT]+", ref) or not re.fullmatch(r"[ACGT]+", alt):
        raise PreprocessingError("UNSUPPORTED_ALLELE", "Only explicit ACGT alleles can be normalized")
    if ref == alt:
        raise PreprocessingError("NO_ALLELE_CHANGE", "REF and ALT are identical")
    if build is None:
        raise PreprocessingError("BUILD_REQUIRED", "Genome build must be declared before matching")
    if reference is None:
        raise PreprocessingError("REFERENCE_REQUIRED", "Checksum-verified reference FASTA is required")
    if reference.build != build:
        raise PreprocessingError("BUILD_CONFLICT", "Reference and variant builds differ")
    if reference.fetch(chrom, position, len(ref)) != ref:
        raise PreprocessingError("REF_MISMATCH", "VCF REF differs from reference; no automatic allele swap")
    start = position
    # Suffix trim; extend one reference base left when an allele would be empty.
    while ref[-1] == alt[-1]:
        if min(len(ref), len(alt)) == 1:
            if position == 1:
                break
            if start - position >= max_shift:
                raise PreprocessingError("SHIFT_LIMIT", "Left-alignment search limit reached; no match key emitted")
            base = reference.fetch(chrom, position - 1, 1)
            if base not in "ACGT":
                raise PreprocessingError("AMBIGUOUS_REFERENCE", "Left-alignment reached ambiguous reference base")
            ref, alt = base + ref, base + alt
            position -= 1
        ref, alt = ref[:-1], alt[:-1]
    while len(ref) > 1 and len(alt) > 1 and ref[0] == alt[0]:
        ref, alt = ref[1:], alt[1:]
        position += 1
    if reference.fetch(chrom, position, len(ref)) != ref:
        raise PreprocessingError("NORMALIZATION_ERROR", "Normalized REF no longer matches reference")
    return {"build": build, "chrom": chrom, "position": position, "ref": ref, "alt": alt,
            "key": [build, chrom, position, ref, alt], "reference_sha256": reference.sha256,
            "normalization_version": NORMALIZATION_VERSION}


def prepare_variant(variant, *, build, reference=None):
    item = asdict(variant) if is_dataclass(variant) else variant
    alleles = []
    for index, alt in enumerate(item["alts"], 1):
        calls = {}
        for name, gt in item["genotypes"].items():
            parts = re.split(r"[/|]", gt) if gt is not None else []
            complete = bool(parts) and "." not in parts
            calls[name] = {"original_gt": gt, "observed_copies": parts.count(str(index)) if parts else None,
                           "call_complete": complete}
        entry = {"original_alt_index": index, "original_alt": alt, "calls": calls,
                 "status": "BLOCKED", "reason": None, "normalized": None}
        try:
            entry["normalized"] = normalize_allele(item["chrom"], item["position"], item["ref"], alt,
                                                   build, reference)
            entry["status"] = "NORMALIZED"
        except PreprocessingError as exc:
            entry["reason"] = exc.code
        alleles.append(entry)
    return {"record_index": item.get("record_index"), "original_chrom": item["chrom"],
            "original_position": item["position"], "original_ref": item["ref"],
            "filter": item["filter"], "alleles": alleles,
            "record_status": "NO_ALT" if not alleles else "PROCESSED"}


def preprocess_run(store, run_id, *, reference=None, declared_build=None, limit=20, offset=0):
    run = store.get_run(run_id)
    if run["status"] != "COMPLETED":
        raise PreprocessingError("RUN_NOT_COMPLETED", "Only completed imports can be preprocessed")
    build = resolve_build(run["header"]["genome_build"], declared_build, reference)
    records = store.variants(run_id, limit=limit, offset=offset)
    prepared = [prepare_variant(record, build=build, reference=reference) for record in records]
    return {"schema_version": "1.0", "operation": "preprocess_run_page", "run_id": run_id,
            "input_sha256": run["input_sha256"], "build": build,
            "build_provenance": "explicit_declaration" if declared_build else "vcf_header" if build else "unknown",
            "reference": reference.provenance if reference else None,
            "normalization_version": NORMALIZATION_VERSION,
            "offset": offset, "returned_records": len(prepared),
            "total_records": run["summary"]["statistics"]["total_records"],
            "has_more": offset + len(prepared) < run["summary"]["statistics"]["total_records"],
            "records": prepared, "notice": "Technical normalization only; no annotation or clinical inference"}
