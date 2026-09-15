# 공개 데이터 파일 안내

## 실제 저장 위치와 수량

저장소 기준: `modules/genome_agent/data/public/`

현재 PC: `C:\Users\leej1\Documents\GitHub\Desktop-Agent\modules\genome_agent\data\public`

다운로드 원본 **13개, 532,309,505바이트**입니다. 각 원본에 붙는 `.receipt.json` 13개는 원본 개수·용량에 포함하지 않았습니다. Git은 원본과 영수증 폴더를 추적하지 않습니다. 출처 카탈로그와 수집 목록은 [sources.json](../modules/genome_agent/data/sources.json), [download_inventory.json](../modules/genome_agent/data/download_inventory.json)에 있습니다.

| 묶음 | 원본 구성 | 용도 | 연결 상태 |
| --- | --- | --- | --- |
| ClinVar GRCh38 20260804 | VCF gzip, TBI, MD5 | 과거 annotation DB 스냅샷 | 다운로드·검증만 완료 |
| ClinVar GRCh38 20260913 | VCF gzip, TBI, MD5 | 수집 시점의 현재 annotation DB 스냅샷 | 다운로드·검증만 완료 |
| GIAB HG001 v4.2.1 GRCh38 | VCF gzip, TBI, BED, README, MD5 목록 | 공개 실제 샘플·benchmark 영역 | 파일 검증만 완료 |
| ClinGen 수집 스냅샷 | gene_validity.csv, actionability_adult.json | 유전자–질환 관계·유전 방식·성인 대응 근거 | 해석/화면 미연결 |

전체 상대 경로·URL·바이트·SHA-256은 [기계용 목록](evidence/data_inventory.json)에 빠짐없이 있습니다. 목록의 `files[].path`는 위 `data/public/` 기준입니다.

## 형식에서 주의할 점

### ClinVar

두 파일은 VCF **4.1**, 샘플 없는 8개 고정 컬럼입니다. 개인 유전체 입력이 아니라 비교용 지식 DB입니다. 과거판 4,461,470개, 현재판 4,471,671개 레코드이며 GD01에서 EOF/CRC까지 확인했습니다. 레코드 수 차이가 곧 분류 변경 수는 아닙니다. 개별 변이의 변화를 비교하는 엔진은 아직 없습니다.

현 파서가 4.1을 거부하고 INFO를 보존하지 않으므로 전용 annotation reader가 필요합니다. 요약 VCF만으로 submitter별 모든 근거·Last Evaluated·새 해석을 충분히 수집할 수 있다고 가정하지 마세요. 상세 SCV/RCV/VCV와 XML 도입은 후속 과제입니다. germline 분류·somatic clinical impact·oncogenicity는 분리해야 합니다. [ClinVar 다운로드 안내](https://www.ncbi.nlm.nih.gov/clinvar/docs/downloads/), [형식별 범위](https://www.ncbi.nlm.nih.gov/clinvar/docs/ftp_primer/)

### GIAB

HG001/NA12878, NIST v4.2.1, GRCh38, 상염색체 1–22, VCF 4.2 / 10개 컬럼 / 3,893,341개 레코드입니다. 공개 실제 샘플이며 **합성 환자나 질환 진단 정답**이 아닙니다. `.bed` 신뢰 영역과 공식 `README_v4.2.1.txt`를 함께 사용합니다. 공개 파일 CRC 확인과 현재 `VCFReader`로 전량 파싱 성공은 서로 다르며 후자는 아직 검증하지 않았습니다. [NIST GIAB](https://www.nist.gov/programs-projects/genome-bottle)

### ClinGen

- CSV의 실제 내부 생성일은 **2026-09-14**. 로컬 폴더 이름 `retrieved-20260915`와 구분합니다. 처음 몇 행은 설명/구분선이며 실제 열 이름은 `GENE SYMBOL`, `GENE ID (HGNC)`, `DISEASE LABEL`, `DISEASE ID (MONDO)`, `MOI`, `SOP`, `CLASSIFICATION`, `ONLINE REPORT`, `CLASSIFICATION DATE`, `GCEP`입니다. 첫 행을 곧바로 CSV 데이터 헤더로 취급하지 마세요.
- Adult JSON은 `columns`와 `rows` 배열 구조입니다. `status-overall`, `status-stg1`, `status-stg2`, `status-scoring`, `release`, `releaseDate`, `outcome`, `intervention` 등을 보존합니다. 철회(Retracted)·미완료·실패 기록이 실제 포함되어 있습니다. 파일에 있다는 이유로 개인 예방/검진 권고에 그대로 사용하면 안 됩니다.
- URL은 동적이며 로컬 수집 스냅샷 이름은 공식 릴리스 번호가 아닙니다. 다시 받으면 다른 내용일 수 있습니다. 정확한 재현에는 기존 바이트와 SHA-256을 함께 보존해야 합니다. [ClinGen 공식 다운로드](https://search.clinicalgenome.org/kb/downloads)

## 네 가지 날짜를 구분

1. `release`: 제공자 파일명/버전 또는 로컬 수집 스냅샷 라벨.
2. `downloaded_at_utc`: 실제 내려받은 시각. 한국 날짜와 UTC 날짜가 다를 수 있습니다.
3. `http_last_modified`: HTTP 응답의 수정 시각. 없을 수도 있습니다.
4. 개별 변이/질환의 `Last Evaluated` 또는 평가일: 현재 다운로드 영수증만으로 알 수 없음.

이들을 모두 “최종 업데이트일” 하나로 합치지 마세요. 향후 analysis_runs는 사용한 정확한 스냅샷 해시와 분석 시각을 별도로 연결해야 합니다.

## 다운로드와 검사

`modules/genome_agent`에서:

```powershell
py -3.11 scripts/manage_public_data.py verify
py -3.11 scripts/manage_public_data.py fetch
py -3.11 scripts/manage_public_data.py fetch --id clingen-gene_validity
```

`verify`: 로컬 파일·영수증의 SHA-256, 크기, 출처와 저장된 제공자 MD5 비교. 네트워크 불필요.

`fetch`: 카탈로그의 고정 URL로 최대 3개 병렬 다운로드. 기존 파일은 검증하고 다시 받지 않음. 크기 제한·Content-Length·제공자 MD5(해당 항목)·기본 형식 검사 후 저장. 검증 실패 파일을 기존 정상 파일에 덮어쓰지 않음.

현재 SHA-256은 모든 파일에 있습니다. 제공자 MD5 대조는 ClinVar VCF 2개와 GIAB VCF/TBI/BED 3개에 적용됩니다. 나머지 파일은 제공자 MD5 독립 대조가 없으므로 모두 같은 검증 수준이라고 표현하지 않습니다.

카탈로그의 날짜 고정 URL도 제공자 정책상 나중에 이동/삭제될 수 있습니다. 404면 공식 archive 위치를 확인하고 기존 영수증을 보존한 채 카탈로그를 변경합니다. 기존 파일이 있는데 영수증이 없거나 해시가 다르면 자동 덮어쓰기를 시도하지 말고 백업 후 원인을 확인합니다.

새 스냅샷을 추가하려면 `sources.json`에 **새 ID·버전·경로**를 등록합니다. 다운로드 이후 `download_inventory.json`과 이 보고서의 목록을 갱신해야 합니다. 현재 도구는 영수증을 만들 뿐 집계 inventory를 자동 갱신하지 않습니다. `fetch`가 자동으로 최신 릴리스를 찾아주는 기능도 없습니다.

## 합성·공개·개인 데이터 경계

- `sample_data/synthetic.vcf`: 합성 입력, 실제 질환 판정 근거 아님. 4행·2샘플.
- `sample_data/invalid.vcf`: 오류 처리 검증용.
- `data/public`: 공식 원본, 직접 수정하지 않음.
- 향후 파생 소형 fixture: 추출 조건·원본 해시·build·합성 GT 여부를 명시. 아직 만들지 않음.
- 개인 VCF, 개인 DB, 개인 보고서는 Git/공유용 report에 넣지 않음. 공개 데이터 내부 보관 요청은 개인 DB 저장 위치를 확정한 지시가 아님.

1000 Genomes/IGSR, ClinVar XML, 참조 FASTA, PharmCAT/PGS 데이터는 아직 확보하지 않았습니다. OpenCRAVAT도 설치·실행하지 않았습니다. 발표에서 필요한 병원성·VUS·충돌·재분류 시연 fixture는 추후 작성해야 하며, 공개 GIAB에 그런 사례가 반드시 있다고 가정하지 않습니다.
