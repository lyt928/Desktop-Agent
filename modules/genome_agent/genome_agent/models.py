from dataclasses import dataclass


@dataclass(frozen=True)
class Header:
    version: str
    references: tuple[str, ...]
    genome_build: str | None
    samples: tuple[str, ...]


@dataclass(frozen=True)
class Variant:
    chrom: str
    position: int
    ids: tuple[str, ...]
    rsids: tuple[str, ...]
    ref: str
    alts: tuple[str, ...]
    filter: str
    genotypes: dict[str, str | None]
    zygosity: dict[str, str]
    variant_types: tuple[str, ...]
