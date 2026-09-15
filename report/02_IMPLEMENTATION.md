# 실제 구현과 호출 계약

## 저장소 구조

```text
Desktop-Agent/
├─ src/DesktopAgent/                # 팀 WPF 캐릭터 앱
├─ tests/DesktopAgent.SmokeTests/    # 기존 팀 WPF 검사
├─ scripts/dev.ps1                  # 기존 .NET 빌드/실행/검사
├─ modules/genome_agent/
│  ├─ genome_agent/
│  │  ├─ __init__.py               # inspect_vcf 공개
│  │  ├─ __main__.py               # CLI 입출력·오류 처리
│  │  ├─ models.py                 # Header, Variant dataclass
│  │  ├─ vcf_parser.py             # VCFReader, VCFError, genotype/type 분류
│  │  ├─ service.py                # inspect_vcf, 통계·미리보기
│  │  └─ database/                 # schema/store/CLI, G02 구현
│  ├─ scripts/manage_public_data.py # 공개 자료 fetch / verify
│  ├─ data/sources.json             # 다운로드 대상 URL/버전/경로
│  ├─ data/download_inventory.json  # 수집 당시 영수증 집계
│  ├─ data/public/                  # 실제 공개 원본·영수증, Git 제외
│  ├─ sample_data/                  # synthetic.vcf, invalid.vcf
│  ├─ tests/                        # test_vcf.py, test_public_data.py
│  ├─ requirements.txt              # 외부 의존성 없음, 설명 주석만 존재
│  └─ README.md
└─ report/                          # 이 공유 인수인계
```

처음 제안했던 `core/annotation/analysis/database/api/` 전체 트리는 아직 없습니다. G02에서 실제 필요한 `genome_agent/database/`만 추가했습니다. 미래 인터페이스만을 위해 빈 모듈을 만들지 않았고, 초기 단계에 필요한 파일만 있습니다.

## 완료한 동작

- 텍스트 VCF 4.2/4.3, `.vcf` 및 gzip 순차 읽기. 헤더·컬럼 수·염기·GT 인덱스·일부 FILTER/QUAL 오류 검사.
- 여러 샘플, multi-allelic ALT 순서와 GT 인덱스 보존. haploid/polyploid, `|`/`/`, 전체·부분 결측, GT 부재 구분.
- SNV / MNV / indel / spanning_deletion(`*`) 구분. `ALT=.`은 ALT 없음으로 처리.
- PASS·미평가 `.`·실패 FILTER를 구분하되 레코드를 자동 제외하지 않음.
- 헤더 reference/contig assembly의 GRCh37/hg19·GRCh38/hg38 표기를 탐지. 불명은 null+경고, 상충은 오류.
- 한 줄씩 읽고 최대 1,000개 미리보기만 보존. 미리보기 제한에 도달해도 EOF까지 검사.
- 공개 데이터 파일의 명시적 다운로드, 크기 제한, 해시/제공자 MD5 비교, 영수증, 기존 파일 검증·보존.

## Python API

현재 디렉터리가 `modules/genome_agent`일 때:

```python
from genome_agent import inspect_vcf
result = inspect_vcf("sample_data/synthetic.vcf", preview_limit=20)
```

`inspect_vcf(path, preview_limit=20)`은 dict를 반환합니다. 미리보기는 0–1000 정수 범위입니다. `VCFReader(path)`는 `with` 안에서 쓰는 iterator로 모든 Variant를 순차 처리할 때 사용합니다. **향후 DB 저장은 preview 결과가 아니라 reader 전체 레코드를 사용해야 합니다.**

`VCFError`는 `ValueError`의 하위 타입입니다. Python 직접 호출에서는 파일 I/O·인코딩·압축 예외도 전달될 수 있으므로 호출자가 경계를 처리해야 합니다.

| 모델 | 실제 필드 |
| --- | --- |
| Header | `version`, `references`, `genome_build`, `samples` |
| Variant | `chrom`, `position`, `ids`, `rsids`, `ref`, `alts`, `filter`, `genotypes`, `zygosity`, `variant_types` |

단일 `alt`/`genotype` 필드가 아닌 **ALT tuple + sample별 dict**입니다. `ids`는 모든 ID, `rsids`는 `rs`+숫자 형식에 해당하는 ID들입니다. JSON에서는 tuple이 배열로 변환됩니다. 원본 INFO, QUAL, GT 외 FORMAT 값은 Variant 모델 필드로 해석하지 않습니다. G02 DB에서는 reader의 raw_record와 header_lines를 보존해 원문 조회가 가능합니다.

## CLI 계약 — 현재 버전 1.0

```powershell
py -3.11 -m genome_agent sample_data/synthetic.vcf --preview-limit 1
```

성공: exit 0, stdout 단일 JSON. 필드: `schema_version`, `operation`, `header`, `statistics`, `chromosomes`, `allele_types`, `preview`, `preview_truncated`, `warnings`, `notice`.

입력 검사·파일 오류: exit 2, stdout 비움, stderr JSON `{"schema_version":"1.0","error":{"code":"VCF_INPUT_ERROR","message":"..."}}`.

**예외:** 필수 CLI 인수 누락·알 수 없는 옵션·정수 변환 실패는 argparse의 일반 텍스트 오류이며 JSON 계약에 포함되지 않습니다. 예상치 못한 버그, 출력 실패, 강제 종료도 위 입력 오류 계약 밖입니다. 아직 영구 HTTP API나 JSON-RPC 서버가 아닙니다.

**G01-FIX 해결:** 손상된 gzip deflate payload의 zlib.error를 reader에서 VCFError로 변환합니다. 회귀 테스트에서 exit 2 / stderr JSON / traceback 없음으로 확인했습니다.

| statistics 키 | 의미 |
| --- | --- |
| total_records | ALT 없는 행도 포함하는 파일의 전체 데이터 행 |
| variant_records | ALT가 하나 이상 있는 행 |
| alternate_alleles | 모든 행의 ALT 개수 합계 |
| pass_records | FILTER가 PASS인 행 |
| unfiltered_records | FILTER가 `.`인 행 |
| failed_filter_records | 나머지 FILTER의 행 |

이 숫자는 샘플별 실제 보유 변이 수가 아닙니다. `0/0`을 보유 변이로 세지 않는 개인용 요약은 아직 구현하지 않았습니다. `chrom`과 대소문자·좌표는 정규화하지 않습니다.

## WPF와의 관계

기존 `App.xaml.cs`는 캐릭터 창을 띄우고 TrayController에 표시·숨김·종료를 연결합니다. Genome 호출 코드는 없습니다. .NET SDK는 `global.json`의 10.0.401이며 Python 모듈 실행과 별개입니다.

향후 연결 제안: 백그라운드 Python 프로세스 → 종료 코드/stdout JSON/stderr 처리 → WPF 결과 표시. `ProcessStartInfo.ArgumentList` 같은 인수 API를 사용하고 사용자 경로를 셸 문자열로 합치지 않습니다. 진행률·취소·작업 ID·타임아웃·동시 실행·Python 배포 방법은 미구현/미확정입니다.

## 지원 한계

전체 VCF 규격 검증, INFO/FORMAT Number/Type 검증, 참조 FASTA 일치, contig 길이/정렬/중복, 기존 파서 자체의 left alignment, liftover는 없습니다. 별도 G03 전처리에서 명시적 참조 기반 핵 염색체 small allele 정규화를 지원합니다. VCF 4.1/4.4/4.5, BCF, symbolic SV, gVCF, breakend, telomeric POS는 지원하지 않습니다. 무작정 허용 버전 문자열만 늘리면 해결되지 않습니다. [공식 VCF 명세](https://samtools.github.io/hts-specs/VCFv4.3.pdf)

다운로드 도구는 고정 카탈로그를 수동 실행하는 도구입니다. 앱의 자동 동기화, 새 릴리스 탐지, 중단 지점 재개, 영구 스케줄링은 없습니다. 안전 관련 알려진 공백은 [06 문서](06_DECISIONS_AND_RISKS.md)에 기록합니다.

## G02 추가 구현

SQLite 전수 저장·재조회·중복 입력 이력·오류/취소 트랜잭션과 원문 보존이 구현됐습니다. [저장 API/CLI 및 실제 schema](10_SQLITE_STORAGE.md)를 참고하세요. 저장 명령은 기존 검사 명령과 별개입니다.

## G03 전처리 추가

`genome_agent/preprocessing`의 reference/normalize/CLI가 SQLite 페이지를 읽어 build·REF를 확인하고 allele 단위 정규화 결과를 냅니다. 원본 DB는 변경하지 않습니다. 지원 범위·차단 이유·참조 provenance는 [11_PREPROCESSING.md](11_PREPROCESSING.md)에 있습니다. 사람 참조 FASTA는 아직 확보하지 않았습니다.
