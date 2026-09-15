import hashlib
from contextlib import closing
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

from genome_agent.database import GenomeStore, ImportFailure, default_db_path
from genome_agent.database.schema import APPLICATION_ID, SCHEMA_VERSION
from genome_agent import inspect_vcf

ROOT = Path(__file__).resolve().parents[1]
HEADER = '##fileformat=VCFv4.3\n#CHROM\tPOS\tID\tREF\tALT\tQUAL\tFILTER\tINFO\n'
ROW = '1\t100\t.\tA\tG\t.\tPASS\t.\n'


class DatabaseTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.folder = Path(self.temp.name)
        self.db = self.folder / 'genome.sqlite3'
        self.input = self.folder / 'input.vcf'

    def write(self, content):
        self.input.write_text(content, encoding='utf-8')
        return self.input

    def test_roundtrip_reopen_full_gt_and_summary(self):
        path = ROOT / 'sample_data/synthetic.vcf'
        with GenomeStore(self.db) as store:
            run = store.import_vcf(path)
            self.assertEqual(run['status'], 'COMPLETED')
            self.assertEqual(run['input_sha256'], hashlib.sha256(path.read_bytes()).hexdigest())
            self.assertEqual(run['summary']['statistics'], inspect_vcf(path)['statistics'])
            self.assertEqual(store.connection.execute('PRAGMA foreign_keys').fetchone()[0], 1)
        with GenomeStore(self.db, create=False) as store:
            self.assertEqual(store.get_run(run['run_id']), run)
            rows = store.variants(run['run_id'])
            expected = json.loads(json.dumps(inspect_vcf(path)['preview']))
            for actual, original in zip(rows, expected):
                self.assertEqual({key: actual[key] for key in original}, original)
            self.assertEqual(rows[2]['genotypes']['SYNTHETIC_A'], '1|2')
            self.assertEqual(rows[2]['alts'], ['T','G'])
            self.assertEqual(store.connection.execute('SELECT COUNT(*) FROM samples').fetchone()[0], 2)
        self.assertFalse(list(self.folder.glob('genome-import-*')))

    def test_all_10000_records_saved_and_pagination(self):
        self.write(HEADER + ''.join(ROW.replace('\t100\t', f'\t{i}\t') for i in range(1,10001)))
        with GenomeStore(self.db) as store:
            run = store.import_vcf(self.input)
            self.assertEqual(run['summary']['statistics']['total_records'],10000)
            self.assertEqual(store.connection.execute('SELECT COUNT(*) FROM variants').fetchone()[0],10000)
            self.assertEqual(store.variants(run['run_id'],offset=9999,limit=1)[0]['position'],10000)
            self.assertEqual(store.variants(run['run_id'],offset=10000),[])
            with self.assertRaises(ValueError): store.variants(run['run_id'],limit=1001)

    def test_failed_late_row_rolls_back_but_keeps_run(self):
        self.write(HEADER + ROW * 40 + ROW.replace('\t100\t','\tbroken\t'))
        with GenomeStore(self.db) as store:
            with self.assertRaises(ImportFailure) as error: store.import_vcf(self.input)
            run = store.get_run(error.exception.run_id)
            self.assertEqual(run['status'],'FAILED')
            self.assertEqual(run['error_code'],'VCF_INPUT_ERROR')
            self.assertIsNotNone(run['finished_at'])
            self.assertIsNone(run['summary'])
            for table in ('variants','samples','genotypes'):
                self.assertEqual(store.connection.execute('SELECT COUNT(*) FROM '+table).fetchone()[0],0)
            with self.assertRaises(ValueError): store.variants(run['run_id'])
        self.assertFalse(list(self.folder.glob('genome-import-*')))

    def test_same_bytes_create_separate_linked_runs(self):
        with GenomeStore(self.db) as store:
            first=store.import_vcf(self.write(HEADER+ROW))
            second=store.import_vcf(self.input)
            self.assertNotEqual(first['run_id'],second['run_id'])
            self.assertEqual(second['same_input_as'],first['run_id'])
            self.assertEqual(len(store.list_runs()),2)
            self.assertEqual(len(store.variants(first['run_id'])),1)

    def test_raw_info_quality_and_format_survive(self):
        sample="sample'quoted"
        header=HEADER.rstrip('\n')+'\tFORMAT\t'+sample+'\n'
        row='1\t100\t.\tA\tC,G\t55\tq10\tDP=42\tGT:DP:GQ:PS\t0/2:42:99:123\n'
        with GenomeStore(self.db) as store:
            run=store.import_vcf(self.write(header+row))
            saved=store.variants(run['run_id'],include_raw=True)[0]
            self.assertEqual(saved['raw_record'],row.rstrip('\n'))
            self.assertEqual(saved['genotypes'][sample],'0/2')
            self.assertEqual(run['header']['samples'],[sample])
            raw_header=store.connection.execute('SELECT raw_header FROM analysis_runs').fetchone()[0]
            self.assertEqual(raw_header,header)

    def test_empty_sites_only_and_missing_gt(self):
        with GenomeStore(self.db) as store:
            empty=store.import_vcf(self.write(HEADER))
            self.assertEqual(store.variants(empty['run_id']),[])
            self.assertEqual(empty['summary']['statistics']['total_records'],0)
            self.assertEqual(len(empty['summary']['warnings']),2)
            row=ROW.rstrip('\n')+'\tDP\t10\n'
            run=store.import_vcf(self.write(HEADER.rstrip('\n')+'\tFORMAT\tS\n'+row))
            self.assertIsNone(store.variants(run['run_id'])[0]['genotypes']['S'])

    def test_missing_input_retains_failure_without_path_leak(self):
        with GenomeStore(self.db) as store:
            with self.assertRaises(ImportFailure) as error: store.import_vcf(self.input)
            run=store.get_run(error.exception.run_id)
            self.assertEqual(run['status'],'FAILED')
            self.assertEqual(run['error_code'],'INPUT_IO_ERROR')
            self.assertNotIn(str(self.folder),run['error_message'])

    def test_cancel_during_records_rolls_back(self):
        self.write(HEADER+ROW*100)
        calls=0
        def cancel():
            nonlocal calls
            calls+=1
            return calls==10
        with GenomeStore(self.db) as store:
            with self.assertRaises(ImportFailure) as error: store.import_vcf(self.input,cancel_check=cancel)
            run=store.get_run(error.exception.run_id)
            self.assertEqual(run['status'],'CANCELLED')
            self.assertEqual(store.connection.execute('SELECT COUNT(*) FROM variants').fetchone()[0],0)
        self.assertFalse(list(self.folder.glob('genome-import-*')))

    def test_source_changed_during_snapshot_fails(self):
        self.write(HEADER+ROW)
        changed=False
        def change():
            nonlocal changed
            if not changed:
                with self.input.open('a') as f: f.write(ROW)
                changed=True
            return False
        with GenomeStore(self.db) as store:
            with self.assertRaises(ImportFailure) as error: store.import_vcf(self.input,cancel_check=change)
            self.assertIn('Input changed',str(error.exception))

    def test_read_queries_never_create_missing_database(self):
        with self.assertRaises(sqlite3.OperationalError): GenomeStore(self.db,create=False)
        self.assertFalse(self.db.exists())

    def test_other_database_and_newer_schema_refused(self):
        with closing(sqlite3.connect(self.db)) as db: db.execute('CREATE TABLE unrelated(x)')
        with self.assertRaisesRegex(ValueError,'non-Genome'): GenomeStore(self.db)
        with closing(sqlite3.connect(self.db)) as db:
            self.assertEqual(db.execute('PRAGMA user_version').fetchone()[0],0)
            self.assertEqual(db.execute("SELECT name FROM sqlite_master WHERE type='table'").fetchall(),[('unrelated',)])
        fresh=self.folder/'future.sqlite3'
        with GenomeStore(fresh) as store:
            store.connection.execute('PRAGMA user_version=99')
        with self.assertRaisesRegex(ValueError,'migration'): GenomeStore(fresh)

    def test_locked_database_is_clear_error(self):
        with GenomeStore(self.db) as store:
            store.connection.execute('BEGIN IMMEDIATE')
            with self.assertRaises(sqlite3.OperationalError): GenomeStore(self.db,timeout=0.01)
            store.connection.rollback()

    def test_default_location_and_no_side_effect_on_import(self):
        with patch.dict(os.environ,{'LOCALAPPDATA':str(self.folder)}):
            self.assertEqual(default_db_path(),self.folder/'DesktopAgent/Genome/genome.sqlite3')
            self.assertFalse(default_db_path().exists())

    def test_cli_import_query_and_missing_error(self):
        def cli(*args):
            return subprocess.run([sys.executable,'-m','genome_agent.database',*args,'--db',str(self.db)],cwd=ROOT,capture_output=True,text=True)
        result=cli('import',str(ROOT/'sample_data/synthetic.vcf'))
        self.assertEqual(result.returncode,0,result.stderr)
        run_id=json.loads(result.stdout)['result']['run_id']
        rows=cli('variants',run_id,'--limit','1','--offset','2')
        self.assertEqual(json.loads(rows.stdout)['result'][0]['record_index'],3)
        self.assertEqual(cli('show',run_id).returncode,0)
        bad=cli('show','missing')
        self.assertEqual(bad.returncode,2)
        self.assertEqual(json.loads(bad.stderr)['error']['code'],'DATABASE_ERROR')

    def test_abrupt_process_exit_never_commits_partial_records(self):
        self.write(HEADER+ROW*100)
        code='''
import os,sys
from genome_agent.database import GenomeStore
calls=0
def cancel():
    global calls
    calls+=1
    if calls==10: os._exit(33)
    return False
with GenomeStore(sys.argv[1]) as store: store.import_vcf(sys.argv[2],cancel_check=cancel)
'''
        result=subprocess.run([sys.executable,'-c',code,str(self.db),str(self.input)],cwd=ROOT,capture_output=True,text=True)
        self.assertEqual(result.returncode,33,result.stderr)
        # Opening read-write lets SQLite recover an interrupted transaction.
        with GenomeStore(self.db) as store:
            self.assertEqual(store.list_runs()[0]['status'],'RUNNING')
            self.assertEqual(store.connection.execute('SELECT COUNT(*) FROM variants').fetchone()[0],0)


if __name__ == '__main__': unittest.main()
