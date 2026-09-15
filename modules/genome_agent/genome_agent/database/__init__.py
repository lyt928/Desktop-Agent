"""Local persistence; importing this package does not create a database."""
from .store import GenomeStore, ImportFailure, default_db_path

__all__ = ["GenomeStore", "ImportFailure", "default_db_path"]
