import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from genome_agent.database import GenomeStore
from genome_agent.preprocessing import FastaReference, PreprocessingError, prepare_variant, preprocess_run
from genome_agent.preprocessing.normalize import normalize_allele, resolve_build
from genome_agent.preprocessing.reference import canonical_chrom, canonical_build

ROOT = Path(__file__).resolve().parents[1]


class PreprocessingTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.folder = Path(self.tmp.name)
        self.fasta = self.folder / 'synthetic.fa'

    def reference(self, sequence='CAAAAATATATG', name='chr1', newline='\n', width=5, build='GRCh38'):
        data=('>'+name+' synthetic test only'+newline+newline.join(sequence[i:i+width] for i in range(0,len(sequence),width))+newline).encode()
        self.fasta.write_bytes(data)
        return FastaReference(self.fasta,build=build,expected_sha256=hashlib.sha256(data).hexdigest())

    def test_primary_aliases_and_rejected_ambiguous_names(self):
        for value,expected in [('chr1','1'),('chrX','X'),('22','22'),('y','Y')]:
            self.assertEqual(canonical_chrom(value),expected)
        for value in ('chr01','23','chrM','MT','NC_000001.11','chr1_random'):
            with self.subTest(value=value),self.assertRaises(PreprocessingError):canonical_chrom(value)
        self.assertEqual(canonical_build('hg19'),'GRCh37')
        self.assertEqual(canonical_build('hg38'),'GRCh38')

    def test_build_resolution_never_uses_reference_to_guess_input(self):
        with self.reference() as ref:
            self.assertIsNone(resolve_build(None,None,ref))
            self.assertEqual(resolve_build(None,'hg38',ref),'GRCh38')
            with self.assertRaisesRegex(PreprocessingError,'conflicts'):resolve_build('GRCh37','GRCh38',ref)
            with self.assertRaisesRegex(PreprocessingError,'differ'):resolve_build('GRCh37',None,ref)

    def test_reference_queries_across_wrapped_crlf_lines(self):
        with self.reference('ACGTACGTACGT',newline='\r\n',width=4) as ref:
            self.assertEqual(ref.fetch('1',3,8),'GTACGTAC')
            self.assertEqual(ref.fetch('chr1',12,1),'T')
            for position,length in ((0,1),(12,2),(1,0)):
                with self.assertRaises(PreprocessingError):ref.fetch('1',position,length)
            with self.assertRaises(PreprocessingError):ref.fetch('2',1,1)

    def test_bad_reference_hash_layout_and_alias_collision(self):
        self.fasta.write_bytes(b'>1\nACGT\n')
        with self.assertRaisesRegex(PreprocessingError,'SHA-256'):
            FastaReference(self.fasta,build='GRCh38',expected_sha256='0'*64)
        for data in (b'>1\nACGT\n>chr1\nACGT\n',b'>1\nACGT\nAC\nACGT\n',b'>1\n',b'not fasta',b'>1\nACZT\n'):
            self.fasta.write_bytes(data)
            with self.subTest(data=data),self.assertRaises(PreprocessingError):
                FastaReference(self.fasta,build='GRCh38',expected_sha256=hashlib.sha256(data).hexdigest())

    def test_modified_reference_rejected(self):
        with self.reference() as ref:
            with self.fasta.open('ab') as stream:stream.write(b'A\n')
            with self.assertRaises(PreprocessingError) as error:ref.fetch('1',1,1)
            self.assertEqual(error.exception.code,'REFERENCE_CHANGED')

    def test_snv_case_and_ref_mismatch(self):
        with self.reference('ACGT') as reference:
            n=normalize_allele('chr1',2,'c','t','GRCh38',reference)
            self.assertEqual(n['key'],['GRCh38','1',2,'C','T'])
            with self.assertRaises(PreprocessingError) as error:
                normalize_allele('1',2,'A','G','GRCh38',reference)
            self.assertEqual(error.exception.code,'REF_MISMATCH')

    def test_equivalent_homopolymer_deletions_and_insertions(self):
        with self.reference('CAAAAAG') as reference:
            deletions=[normalize_allele('1',p,'AA','A','GRCh38',reference)['key'] for p in range(2,6)]
            insertions=[normalize_allele('1',p,'A','AA','GRCh38',reference)['key'] for p in range(2,7)]
            self.assertTrue(all(k==['GRCh38','1',1,'CA','C'] for k in deletions))
            self.assertTrue(all(k==['GRCh38','1',1,'C','CA'] for k in insertions))

    def test_tandem_repeat_rotation(self):
        with self.reference('GATATATC') as reference:
            a=normalize_allele('1',2,'ATA','A','GRCh38',reference)
            b=normalize_allele('1',4,'ATA','A','GRCh38',reference)
            self.assertEqual(a['key'],b['key'])
            self.assertEqual(a['key'],['GRCh38','1',1,'GAT','G'])

    def test_mnv_trims_padding_without_atomizing(self):
        with self.reference('AACCGT') as reference:
            n=normalize_allele('1',2,'ACCG','ATAG','GRCh38',reference)
            self.assertEqual(n['key'],['GRCh38','1',3,'CC','TA'])

    def test_position_one_boundary_and_shift_limit(self):
        with self.reference('AAAAA') as reference:
            n=normalize_allele('1',2,'AA','A','GRCh38',reference)
            self.assertEqual(n['key'],['GRCh38','1',1,'AA','A'])
            with self.assertRaises(PreprocessingError) as error:
                normalize_allele('1',4,'AA','A','GRCh38',reference,max_shift=1)
            self.assertEqual(error.exception.code,'SHIFT_LIMIT')

    def test_normalization_preserves_haplotype_and_is_idempotent(self):
        sequence='GATATATCAAAAAGCT'
        with self.reference(sequence,width=4) as reference:
            for position in range(1,len(sequence)):
                for length in (1,2):
                    ref=sequence[position-1:position-1+length]
                    for alt in ('A','G','AT',ref+'A'):
                        if ref==alt:continue
                        n=normalize_allele('1',position,ref,alt,'GRCh38',reference)
                        original=sequence[:position-1]+alt+sequence[position-1+len(ref):]
                        normalized=sequence[:n['position']-1]+n['alt']+sequence[n['position']-1+len(n['ref']):]
                        self.assertEqual(original,normalized)
                        again=normalize_allele('1',n['position'],n['ref'],n['alt'],'GRCh38',reference)
                        self.assertEqual(n,again)

    def test_blocked_alleles_emit_no_key(self):
        base={'chrom':'1','position':1,'ref':'C','alts':['G'],'filter':'.','genotypes':{}}
        unknown=prepare_variant(base,build=None)
        self.assertEqual(unknown['alleles'][0]['reason'],'BUILD_REQUIRED')
        no_ref=prepare_variant(base,build='GRCh38')
        self.assertEqual(no_ref['alleles'][0]['reason'],'REFERENCE_REQUIRED')
        with self.reference() as reference:
            for alt in ('*','<DEL>','N','A[2:10['):
                result=prepare_variant({**base,'alts':[alt]},build='GRCh38',reference=reference)
                self.assertIsNone(result['alleles'][0]['normalized'])
                self.assertEqual(result['alleles'][0]['reason'],'UNSUPPORTED_ALLELE')

    def test_multi_alt_keeps_original_gt_indices_and_partial_calls(self):
        with self.reference() as reference:
            row={'chrom':'1','position':1,'ref':'C','alts':['A','G'],'filter':'q10',
                 'genotypes':{'one':'0/2','both':'1|2','partial':'./2','ref':'0/0','missing':None}}
            result=prepare_variant(row,build='GRCh38',reference=reference)
            self.assertEqual(result['filter'],'q10')
            self.assertEqual([a['original_alt_index'] for a in result['alleles']],[1,2])
            self.assertEqual(result['alleles'][0]['calls']['one']['observed_copies'],0)
            self.assertEqual(result['alleles'][1]['calls']['one']['observed_copies'],1)
            self.assertFalse(result['alleles'][1]['calls']['partial']['call_complete'])
            self.assertIsNone(result['alleles'][1]['calls']['missing']['observed_copies'])
            self.assertEqual(result['alleles'][0]['calls']['both']['original_gt'],'1|2')

    def test_db_page_preprocessing_and_cli_without_mutating_import(self):
        vcf=self.folder/'input.vcf'
        vcf.write_text('##fileformat=VCFv4.3\n##reference=GRCh38\n#CHROM\tPOS\tID\tREF\tALT\tQUAL\tFILTER\tINFO\n1\t1\t.\tC\tA,G\t.\tPASS\t.\n1\t2\t.\tA\tG\t.\tPASS\t.\n')
        db=self.folder/'db.sqlite3'
        with GenomeStore(db) as store:run=store.import_vcf(vcf)
        before=db.read_bytes()
        with GenomeStore(db,create=False) as store,self.reference() as reference:
            page=preprocess_run(store,run['run_id'],reference=reference,limit=1,offset=1)
            self.assertEqual(page['returned_records'],1)
            self.assertEqual(page['records'][0]['record_index'],2)
            self.assertFalse(page['has_more'])
        self.assertEqual(before,db.read_bytes())
        result=subprocess.run([sys.executable,'-m','genome_agent.preprocessing',run['run_id'],'--db',str(db)],cwd=ROOT,capture_output=True,text=True)
        self.assertEqual(result.returncode,0,result.stderr)
        self.assertEqual(json.loads(result.stdout)['records'][0]['alleles'][0]['reason'],'REFERENCE_REQUIRED')
        checked=subprocess.run([sys.executable,'-m','genome_agent.preprocessing',run['run_id'],'--db',str(db),
                                '--reference',str(self.fasta),'--reference-build','GRCh38',
                                '--reference-sha256',reference.sha256],cwd=ROOT,capture_output=True,text=True)
        self.assertEqual(checked.returncode,0,checked.stderr)
        self.assertEqual(json.loads(checked.stdout)['records'][0]['alleles'][0]['status'],'NORMALIZED')
        error=subprocess.run([sys.executable,'-m','genome_agent.preprocessing',run['run_id'],'--db',str(db),'--build','GRCh37'],cwd=ROOT,capture_output=True,text=True)
        self.assertEqual(error.returncode,2)
        self.assertEqual(json.loads(error.stderr)['error']['code'],'BUILD_CONFLICT')


if __name__ == '__main__':unittest.main()
