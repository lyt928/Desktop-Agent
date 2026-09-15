import gzip
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from genome_agent import inspect_vcf
from genome_agent.vcf_parser import VCFError, VCFReader


ROOT = Path(__file__).resolve().parents[1]
HEADER = "##fileformat=VCFv4.3\n#CHROM\tPOS\tID\tREF\tALT\tQUAL\tFILTER\tINFO"
ROW = "1\t100\trs123;synthetic\tA\tG\t.\tPASS\t."


class VCFTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.path = Path(self.temp.name) / "test.vcf"

    def write(self, content):
        self.path.write_text(content, encoding="utf-8")
        return self.path

    def test_synthetic_summary_and_genotypes(self):
        result = inspect_vcf(ROOT / "sample_data/synthetic.vcf")
        self.assertEqual(result["header"]["genome_build"], "GRCh38")
        self.assertEqual(result["statistics"], {"total_records": 4, "variant_records": 4,
            "alternate_alleles": 5, "pass_records": 2, "unfiltered_records": 1, "failed_filter_records": 1})
        self.assertEqual(result["allele_types"], {"SNV": 4, "indel": 1})
        preview = result["preview"]
        self.assertEqual(preview[0]["zygosity"]["SYNTHETIC_B"], "homozygous_reference")
        self.assertEqual(preview[1]["zygosity"]["SYNTHETIC_A"], "homozygous_alternate")
        self.assertEqual(preview[1]["zygosity"]["SYNTHETIC_B"], "missing")
        self.assertEqual(preview[2]["alts"], ("T", "G"))
        self.assertEqual(preview[2]["genotypes"]["SYNTHETIC_A"], "1|2")
        self.assertEqual(preview[2]["zygosity"]["SYNTHETIC_B"], "partial_missing")
        self.assertEqual(preview[3]["zygosity"]["SYNTHETIC_A"], "haploid_alternate")

    def test_sites_only_unknown_build(self):
        result = inspect_vcf(self.write(HEADER + "\n" + ROW + "\n"))
        self.assertIsNone(result["header"]["genome_build"])
        self.assertEqual(len(result["warnings"]), 2)
        self.assertEqual(result["preview"][0]["rsids"], ("rs123",))
        self.assertEqual(result["preview"][0]["genotypes"], {})

    def test_gzip(self):
        path = self.path.with_suffix(".vcf.gz")
        with gzip.open(path, "wt", encoding="utf-8") as stream:
            stream.write(HEADER + "\n" + ROW + "\n")
        self.assertEqual(inspect_vcf(path)["statistics"]["total_records"], 1)

    def test_corrupt_deflate_returns_input_error(self):
        path = self.path.with_suffix('.vcf.gz')
        # Valid gzip header, reserved deflate BTYPE=3: deterministic zlib.error.
        path.write_bytes(bytes.fromhex('1f8b0800000000000003') + b'\x07' + b'\x00' * 20)
        with self.assertRaisesRegex(VCFError, 'compression'):
            inspect_vcf(path)
        result = subprocess.run([sys.executable, '-m', 'genome_agent', str(path)],
                                cwd=ROOT, capture_output=True, text=True)
        self.assertEqual(result.returncode, 2)
        self.assertEqual(result.stdout, '')
        self.assertEqual(json.loads(result.stderr)['error']['code'], 'VCF_INPUT_ERROR')
        self.assertNotIn('Traceback', result.stderr)

    def test_preview_does_not_stop_validation(self):
        self.write(HEADER + "\n" + ROW + "\n" + ROW.replace("\t100\t", "\tbad\t"))
        with self.assertRaisesRegex(VCFError, "Line 4"):
            inspect_vcf(self.path, preview_limit=0)

    def test_bounded_preview_large_input(self):
        self.write(HEADER + "\n" + "\n".join(ROW.replace("\t100\t", f"\t{i}\t") for i in range(1, 10001)))
        result = inspect_vcf(self.path, 2)
        self.assertEqual(result["statistics"]["total_records"], 10000)
        self.assertEqual(len(result["preview"]), 2)
        self.assertTrue(result["preview_truncated"])

    def test_no_alternate_and_empty_file(self):
        result = inspect_vcf(self.write(HEADER + "\n" + ROW.replace("\tG\t", "\t.\t")))
        self.assertEqual(result["statistics"]["variant_records"], 0)
        result = inspect_vcf(self.write(HEADER + "\n"))
        self.assertEqual(result["statistics"]["total_records"], 0)

    def test_reject_invalid_rows(self):
        for bad in (ROW.replace("\t100\t", "\t0\t"), ROW.replace("\tA\t", "\tZ\t"),
                    ROW.replace("\tG\t", "\tG,G\t"), ROW.replace("\tG\t", "\tA\t"),
                    ROW.replace("\tG\t", "\t<DEL>\t"), ROW.replace("\tG\t", "\t<NON_REF>\t"),
                    ROW.replace("\tG\t", "\tA[2:30[\t"), ROW.replace("PASS", "PASS;q10"),
                    ROW.replace("\t.\tPASS", "\tnan\tPASS"), ROW.replace("\t.\tPASS", "\t-1\tPASS"),
                    ROW + "\textra", ROW.replace("\t", " "), ""):
            with self.subTest(row=bad), self.assertRaises(VCFError):
                inspect_vcf(self.write(HEADER + "\n" + bad + "\n"))

    def test_invalid_headers(self):
        for content in ("", ROW, "##fileformat=VCFv4.3\n", HEADER.replace("4.3", "4.5"),
                        HEADER + "\tFORMAT\n", HEADER + "\tFORMAT\tA\tA\n",
                        HEADER.replace("#CHROM", "##fileformat=VCFv4.3\n#CHROM")):
            with self.subTest(content=content), self.assertRaises(VCFError):
                inspect_vcf(self.write(content))

    def test_genotype_indices_and_format(self):
        for fmt, gt in (("GT", "0/2"), ("GT", "0//1"), ("GT", "-1/0"),
                        ("DP:GT", "2:0/1"), ("GT:GT", "0/1:0/1"), ("GT", "0/1:3")):
            with self.subTest(gt=gt), self.assertRaises(VCFError):
                inspect_vcf(self.write(HEADER + "\tFORMAT\tS\n" + ROW + f"\t{fmt}\t{gt}\n"))

    def test_no_gt_and_trailing_format_missing(self):
        for fmt, value, expected in (("DP", "10", None), ("GT:DP", "0/1", "0/1")):
            result = inspect_vcf(self.write(HEADER + "\tFORMAT\tS\n" + ROW + f"\t{fmt}\t{value}\n"))
            self.assertEqual(result["preview"][0]["genotypes"]["S"], expected)

    def test_build_conflict_and_unknown(self):
        with self.assertRaisesRegex(VCFError, "Conflicting genome"):
            inspect_vcf(self.write(HEADER.replace("#CHROM", "##reference=GRCh37\n##contig=<ID=1,assembly=GRCh38>\n#CHROM")))
        result = inspect_vcf(self.write(HEADER.replace("#CHROM", "##reference=custom\n#CHROM")))
        self.assertIsNone(result["header"]["genome_build"])

    def test_context_closes_file(self):
        with VCFReader(self.write(HEADER + "\n" + ROW)) as reader:
            list(reader)
        self.assertTrue(reader.stream.closed)

    def test_cli_success_and_errors(self):
        for name, expected in (("synthetic.vcf", 0), ("invalid.vcf", 2), ("absent.vcf", 2)):
            result = subprocess.run([sys.executable, "-m", "genome_agent", str(ROOT / "sample_data" / name)],
                                    cwd=ROOT, capture_output=True, text=True)
            self.assertEqual(result.returncode, expected, result.stderr)
            payload = json.loads(result.stdout if expected == 0 else result.stderr)
            self.assertEqual(payload["schema_version"], "1.0")
            if expected:
                self.assertEqual(result.stdout, "")
                self.assertNotIn("Traceback", result.stderr)


if __name__ == "__main__":
    unittest.main()
