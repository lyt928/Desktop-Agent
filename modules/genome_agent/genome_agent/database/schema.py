SCHEMA_VERSION = 1
APPLICATION_ID = 0x47454E41  # GENA

# No clinical annotation tables until their evidence model is implemented.
STATEMENTS = [
    """CREATE TABLE analysis_runs (
        run_id TEXT PRIMARY KEY,
        status TEXT NOT NULL CHECK(status IN ('RUNNING','COMPLETED','FAILED','CANCELLED')),
        started_at TEXT NOT NULL, finished_at TEXT,
        parser_version TEXT NOT NULL,
        input_sha256 TEXT, input_bytes INTEGER,
        same_input_as TEXT REFERENCES analysis_runs(run_id),
        header_json TEXT, raw_header TEXT, summary_json TEXT,
        error_code TEXT, error_message TEXT
    )""",
    """CREATE TABLE samples (
        run_id TEXT NOT NULL REFERENCES analysis_runs(run_id),
        sample_name TEXT NOT NULL, sample_index INTEGER NOT NULL,
        PRIMARY KEY(run_id, sample_name), UNIQUE(run_id, sample_index)
    )""",
    """CREATE TABLE variants (
        run_id TEXT NOT NULL REFERENCES analysis_runs(run_id),
        record_index INTEGER NOT NULL CHECK(record_index > 0),
        chrom TEXT NOT NULL, position INTEGER NOT NULL CHECK(position > 0),
        ref TEXT NOT NULL, alts_json TEXT NOT NULL,
        ids_json TEXT NOT NULL, rsids_json TEXT NOT NULL,
        filter TEXT NOT NULL, variant_types_json TEXT NOT NULL,
        raw_record TEXT NOT NULL,
        PRIMARY KEY(run_id, record_index)
    )""",
    """CREATE TABLE genotypes (
        run_id TEXT NOT NULL, record_index INTEGER NOT NULL, sample_name TEXT NOT NULL,
        genotype TEXT, zygosity TEXT NOT NULL,
        PRIMARY KEY(run_id, record_index, sample_name),
        FOREIGN KEY(run_id,record_index) REFERENCES variants(run_id,record_index),
        FOREIGN KEY(run_id,sample_name) REFERENCES samples(run_id,sample_name)
    )""",
    "CREATE INDEX run_input_hash ON analysis_runs(input_sha256, status)",
    "CREATE INDEX variant_location ON variants(run_id, chrom, position)",
]
