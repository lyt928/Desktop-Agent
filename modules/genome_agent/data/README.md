# 공개 데이터 관리 — GD01

사용자 요청에 따라 원본을 이 저장소 내부 `data/public/`에 보관합니다. 원본 데이터 전체와 다운로드 영수증은 Git 제외 대상입니다. `sources.json`, 이 문서와 관리 도구는 Git에 포함할 수 있습니다. 현재는 자동 업데이트나 분석 연동이 아닌 명시적인 수동 다운로드 관리 단계입니다.

## 관리 명령

`modules/genome_agent`에서 실행:

```powershell
py -3.11 scripts/manage_public_data.py fetch
py -3.11 scripts/manage_public_data.py verify
py -3.11 scripts/manage_public_data.py fetch --id clingen-gene_validity
```

fetch는 공식 URL에서 다운로드합니다. 기존 파일은 다시 받지 않고 SHA-256을 검사합니다. 출처 URL, 버전, genome build, 다운로드 UTC 시각, HTTP 수정 시각, 용량, SHA-256, 제공자 MD5(제공되는 경우)를 각 파일의 `.receipt.json`에 남깁니다. 부분 다운로드는 성공 파일로 취급하지 않습니다. 체크섬 불일치나 영수증 없는 기존 파일은 덮어쓰지 않고 오류를 반환합니다. `verify`는 네트워크 없이 로컬 파일을 검증합니다.

## 확보 대상과 역할

| 폴더 | 데이터 | 용도 |
| --- | --- | --- |
| public/clinvar/GRCh38/20260913 | ClinVar VCF·index·MD5 | 현재 비교용 DB 스냅샷 |
| public/clinvar/GRCh38/20260804 | ClinVar VCF·index·MD5 | 과거 스냅샷, 변경 비교 개발 |
| public/giab/HG001/v4.2.1 | GIAB VCF·BED·index·README·MD5 | 공개 샘플 입력, 신뢰 영역과 함께 검증 |
| public/clingen/retrieved-20260915 | 유전자–질환 CSV·성인 actionability JSON | 질환 관계·유전 방식·임상 대응 근거 검토 |

GIAB는 HG001/NA12878, GRCh38, 상염색체 1–22, v4.2.1로 고정했습니다. 전체 유전체 모든 위치의 정답이나 임상 진단 정답 데이터로 취급하지 않습니다. BED의 benchmark 영역과 공식 README를 함께 사용합니다.

ClinVar VCF는 요약 DB이며 개인 sample GT가 없습니다. 현재 파서는 전체 ClinVar 데이터의 모든 변이 유형을 지원하지 않습니다. 데이터 다운로드 완료는 annotation 구현 완료를 의미하지 않습니다. Reference FASTA·정규화·genome build·염색체 별칭 처리 후 allele 단위로 매칭해야 합니다. ClinVar의 germline, somatic clinical impact, oncogenicity 분류를 혼합하지 않습니다.

실제 다운로드 검사: ClinVar 두 파일은 VCF **4.1**로 현재 사용자 입력 파서(4.2/4.3)에 직접 넣을 수 없습니다. annotation 전용 reader를 추가해야 합니다. 20260804는 4,461,470행, 20260913은 4,471,671행, GIAB VCF 4.2는 3,893,341행입니다. 세 압축 파일 모두 EOF까지 읽기/CRC 검사를 통과했습니다. 이는 의료적 해석 정확성이나 전체 VCF 스키마 검증을 의미하지 않습니다.

ClinGen URL은 살아 있는 데이터입니다. `retrieved-20260915`는 수집 시점을 구분하는 로컬 스냅샷 이름이지 공식 릴리스 번호가 아닙니다. 파일 내부 생성일과 개별 평가일을 구분해야 합니다. 다른 PC에서 재다운로드하면 내용이 달라질 수 있습니다. 정확히 같은 내용 재현에는 기존 원본과 영수증이 필요합니다. 새로운 수집 시에는 sources.json에 새 ID/경로를 추가해 과거 파일을 보존합니다.

Actionability 원본에는 철회·미완료·평가 실패 등도 있을 수 있습니다. 전체 행을 사용자 권고로 바로 표시하면 안 됩니다. 제출자 상세 conflict용 ClinVar XML과 1000 Genomes는 이번 다운로드에서 제외하고 sources.json의 deferred 목록에 기록했습니다. XML은 annotation 구현 시 필요한 버전을 선택합니다.

## 출처 및 재사용

- ClinVar: https://www.ncbi.nlm.nih.gov/clinvar/docs/downloads/
- GIAB: https://www.nist.gov/programs-projects/genome-bottle
- ClinGen: https://search.clinicalgenome.org/kb/downloads

원본을 수정하지 않고 파생 데이터는 별도 경로에 저장하며 원본 SHA-256·추출 조건을 남깁니다. 공개 데이터를 실제 개인 데이터 또는 합성 환자 데이터와 혼합하지 않습니다. 배포 시 각 제공기관의 인용·재사용 조건을 확인하고, 대용량 원본은 Git에 강제로 추가하지 않습니다.
