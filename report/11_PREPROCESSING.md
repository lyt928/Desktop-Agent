# G03 — 참조 확인·변이 정규화 전처리

2026-09-15: 지원 범위 내 구현·합성 검증 완료. 테스트 **48개**. 다음은 G04: 실제 참조 데이터 확보와 ClinVar annotation 연결입니다.

## 현재 가능한 것

- 입력 build의 GRCh37/hg19·GRCh38/hg38 표기를 표준화. 명시 값이 헤더와 충돌하면 거부하며 헤더를 덮어쓰지 않음.
- 핵 염색체 `chr1`/`1`부터 22, X, Y까지 별칭 정리. 23/24, 앞자리 0, RefSeq accession, mitochondrial/alternate contig는 추측 변환하지 않음.
- 비압축 FASTA를 순차 검사하며 SHA-256·contig offset을 생성. 참조의 기대 SHA-256을 반드시 입력받아 비교.
- 좌표 범위와 REF를 실제 참조 염기와 대조. REF/ALT 뒤집기나 자동 좌표 변환을 하지 않음.
- biallelic suffix/prefix trim과 참조 기반 indel left alignment. MNV는 한 allele로 유지하고 독립 SNV로 쪼개지 않음.
- multi-ALT는 각 allele을 별도로 처리하되 `original_alt_index`, 원래 GT, 관찰된 allele copy 수, 결측 여부를 보존.
- 저장된 SQLite run의 페이지를 읽어 JSON 결과 출력. 기존 원본 DB·변이·GT는 변경하지 않음.

원리 참고: [bcftools norm 공식 설명](https://samtools.github.io/bcftools/bcftools)에서는 REF 확인과 indel 정규화에 참조 FASTA를 사용합니다. 현재 구현은 표준 라이브러리의 제한된 자체 구현이며 bcftools를 설치/호출한 것이 아닙니다. bcftools와 전수 결과 비교도 아직 하지 않았습니다.

## 실행

`modules/genome_agent`에서, 기존 import의 RUN_ID를 사용합니다.

```powershell
# 참조 없이 무엇이 부족한지 확인: allele별 BLOCKED 사유가 나옴
py -3.11 -m genome_agent.preprocessing RUN_ID --db DB_PATH --limit 20

# 공식 출처·build·SHA-256이 확인된 비압축 참조를 마련한 뒤 사용
py -3.11 -m genome_agent.preprocessing RUN_ID --db DB_PATH --reference REFERENCE.fa --reference-build GRCh38 --reference-sha256 EXPECTED_SHA256 --limit 20 --offset 0

# 입력 헤더에 build가 없을 때만 근거를 확인한 뒤 --build GRCh38 등을 추가
```

REFERENCE.fa/EXPECTED_SHA256/DB_PATH/RUN_ID는 실제 값으로 대체할 자리입니다. 파일명만 보고 build를 추측하지 마세요. 참조 파일·build·hash는 세 인수를 함께 전달해야 합니다. CLI는 사람 전체 FASTA를 자동 다운로드하지 않습니다.

Python: `FastaReference(path, build=..., expected_sha256=...)`를 context manager로 열고 `preprocess_run(store, run_id, reference=..., declared_build=None, limit=20, offset=0)`를 호출합니다. allele 공통 함수는 `prepare_variant`와 `normalize_allele`입니다. 후속 annotation은 개인 입력과 DB 양쪽에 같은 정규화 정책·참조를 적용해야 합니다.

## 결과 계약

`operation=preprocess_run_page`, `run_id`, 입력 SHA-256, build와 그 선언 출처, reference SHA-256, `normalization_version=biallelic-left-v1`, offset/returned_records/total_records/has_more, records를 반환합니다.

각 ALT에는 `original_alt_index`, `original_alt`, `calls`, `status`, `reason`, `normalized`가 있습니다. 정규화 성공 키는 `[build, chrom, position, REF, ALT]`이고 reference SHA-256도 함께 보존합니다. `NORMALIZED`는 기술적 정규화 완료이며 ClinVar 일치나 임상적 중요성을 뜻하지 않습니다.

`calls`에는 sample별 original_gt, observed_copies, call_complete가 있습니다. 부분 결측 `./2`의 관찰 copy는 알려진 부분만 센 값이며 완전한 genotype이 아닙니다. `0/0`이면 ALT 관찰 copy는 0입니다. GT가 없으면 observed_copies=null입니다. 실패 FILTER도 결과에 남으며 자동 배제하지 않습니다. 개인 관심 변이 선별은 G05 범위입니다.

| 사유 예 | 처리 |
| --- | --- |
| BUILD_REQUIRED | 입력 build 불명, 참조 build에서 역으로 추측하지 않음 |
| BUILD_CONFLICT | 입력 헤더/명시/참조 선언 충돌, 전역 오류 |
| REFERENCE_REQUIRED | 참조 없으므로 SNV를 포함한 매칭 키를 만들지 않음 |
| REFERENCE_CHECKSUM_MISMATCH | 기대 hash와 다름, 참조 로딩 실패 |
| REF_MISMATCH | 입력 REF와 참조 다름, 키 생성 안 함 |
| UNSUPPORTED_CONTIG / UNSUPPORTED_ALLELE | mitochondrial·accession·SV·`*`·N 등 지원 밖 |
| REFERENCE_BOUNDS / REFERENCE_CONTIG_MISSING | 좌표/염색체를 참조에서 확인할 수 없음 |
| SHIFT_LIMIT | 10,000 base left-shift 제한 도달, 부분 정규화 키를 내보내지 않음 |

처리 가능한 allele별 문제는 status=BLOCKED / normalized=null로 반환합니다. 페이지 자체를 처리했으면 blocked만 있어도 CLI exit 0입니다. 참조 로딩·DB·build 충돌 같은 전역 오류는 stderr JSON+exit 2입니다. ALT 없는 레코드는 NO_ALT. argparse 오류는 일반 텍스트입니다.

## 성능·범위·한계

FASTA는 비압축, ACGTN, contig별 규칙적인 줄 길이를 지원하고 마지막 줄만 짧을 수 있습니다. LF/CRLF를 지원합니다. gzip FASTA·기존 FAI 재사용·가변 줄 길이는 미지원입니다. 초기 열기에서 파일 전체를 읽어 hash/index를 만들기 때문에 사람 참조에서는 초기 시간이 필요합니다. 모든 염기를 RAM에 적재하지는 않습니다. 조회 중 크기/mtime 변경은 감지하지만 악의적으로 동일 메타데이터를 유지한 변경까지 보호하는 저장소는 아닙니다.

build는 호출자가 공식 출처를 보고 선언하는 값이며 reference SHA 확인이 그 파일의 assembly 정체를 자동 인증하지 않습니다. 같은 짧은 REF 일치만으로 genome build를 알아낸 것으로 표시하면 안 됩니다.

현재 페이지 전처리만 있으며 결과의 DB 영구 저장/정규화 실행 history는 아직 없습니다. 전수 annotation은 페이지를 순서대로 처리하고 모든 페이지와 동일한 참조 해시·규칙 버전을 연결해야 합니다. 서로 다른 참조 바이트를 같은 build 이름만으로 섞지 않습니다.

## 검증 증거

새 14개 테스트: 염색체 별칭·build 충돌/불명, FASTA CRLF/범위/hash/형식/중복/변경, SNV REF 불일치, homopolymer insertion/deletion, tandem repeat 회전, MNV padding trim, 염색체 시작/shift 한계, 여러 합성 allele의 haplotype 보존과 정규화 반복 안정성, blocked 키 없음, multi-ALT/부분결측, DB 읽기 전용 페이지와 CLI.

정규화 전후 치환된 전체 합성 서열이 같은지와 정규화 두 번 결과가 같은지 검증했습니다. 실제 사람 FASTA·ClinVar 연결·질환 해석 정확성은 검증하지 않았습니다. 데이터 13개에 인간 참조 FASTA는 아직 없습니다. G04 착수 시 검증된 공식 참조를 선정·확보하고 같은 build의 ClinVar 4.1을 읽는 annotation adapter를 구현해야 합니다.
