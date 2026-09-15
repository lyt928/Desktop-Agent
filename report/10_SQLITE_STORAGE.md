# G02 — SQLite 저장·조회 구현

2026-09-15 갱신. G01-FIX와 G02 완료, 테스트 **34개 통과**. 다음 작업은 G03 annotation 전처리입니다. ClinVar annotation·질환별 보고서·history는 여전히 미구현입니다.

## 실행

`modules/genome_agent`에서 PowerShell:

```powershell
# 기본 DB는 %LOCALAPPDATA%\DesktopAgent\Genome\genome.sqlite3
py -3.11 -m genome_agent.database import sample_data/synthetic.vcf
py -3.11 -m genome_agent.database runs

# import/runs 결과의 run_id를 아래에 넣습니다.
py -3.11 -m genome_agent.database show RUN_ID
py -3.11 -m genome_agent.database variants RUN_ID --limit 20 --offset 0

# 원본 INFO/QUAL/FORMAT까지 조회할 때만 명시합니다.
py -3.11 -m genome_agent.database variants RUN_ID --include-raw
```

각 명령에 `--db 경로`를 추가하면 다른 SQLite 파일을 명시할 수 있습니다. 조회 명령은 읽기 전용으로 열며 없는 DB를 생성하지 않습니다. 실제 개인 DB를 저장소에 두거나 공유하면 안 됩니다. 이번 검증은 임시 폴더의 합성 입력·DB만 사용했습니다. 사용자의 기본 경로에 개인 DB를 미리 생성하지 않았습니다.

기존 `py -3.11 -m genome_agent PATH`는 저장하지 않는 검사 CLI로 유지합니다.

## Python 인터페이스

```python
from genome_agent.database import GenomeStore, ImportFailure

with GenomeStore(db_path) as store:
    run = store.import_vcf(vcf_path)
    run_id = run["run_id"]
    page = store.variants(run_id, limit=20, offset=0)

with GenomeStore(db_path, create=False) as store:
    runs = store.list_runs(limit=20, offset=0)
    saved = store.get_run(run_id)
```

`import_vcf(path, cancel_check=callable)`은 콜백이 True면 취소합니다. GUI 취소 버튼은 아직 없습니다. 샘플 하나를 선택해 제외하는 기능은 아직 없고 모든 샘플을 보존합니다. 읽기 페이지 `limit`은 1–1000, `offset`은 앞에서 건너뛸 레코드 수입니다. 순서가 연속적인 record_index를 사용합니다. FAILED/CANCELLED/RUNNING 실행의 변이는 완료 결과로 조회하지 않습니다.

## 실제 schema v1

`PRAGMA application_id=0x47454E41`, `user_version=1`, foreign_keys=ON. 빈 DB만 초기화하며 다른 앱의 기존 테이블이나 알 수 없는 버전은 자동 덮어쓰기하지 않습니다. 현재 0→1 초기 생성만 있고 향후 버전 migration은 아직 없습니다.

| 테이블 | 실제 저장 내용 |
| --- | --- |
| analysis_runs | run_id, RUNNING/COMPLETED/FAILED/CANCELLED, UTC 시작/종료, parser_version, input_sha256, input_bytes, same_input_as, header_json, raw_header, summary_json, 안전한 오류 코드/메시지 |
| samples | run_id, sample_name, 원본 sample_index |
| variants | run_id, record_index, chrom/position/REF, ALT·ID·rsID·종류 JSON, FILTER, raw_record |
| genotypes | run_id, record_index, sample_name, genotype, zygosity |

multi-ALT 순서, GT 인덱스, `0/0`, `0/2`, `1|2`, 결측·GT 부재를 보존합니다. db 원본 `raw_record`에 INFO·QUAL·GT 외 FORMAT이 남습니다. 이것은 **원문 보존**이며 해당 필드의 규격 전체 검증이나 임상 해석 완료가 아닙니다. 기본 JSON Variant 모델 자체에는 아직 그 필드가 없습니다. `raw_header`는 DB에만 보존하고 일반 run 조회에서 노출하지 않습니다.

실행별 summary는 전체 레코드/ALT/FILTER/chrom/type 통계와 `sample_zygosity_counts`입니다. 이 수치도 개인 발병 위험이나 임상적으로 중요한 변이 수가 아닙니다. build 불명과 sites-only 경고를 보존합니다.

## 입력 snapshot·트랜잭션

1. RUNNING 실행 기록을 먼저 저장합니다.
2. DB 디렉터리 안의 임시 `genome-import-*` 폴더에 입력 바이트를 복사하면서 SHA-256을 계산합니다. 원본 파일은 수정하지 않습니다.
3. 복사 중 크기/mtime 변화를 검사하고, 복사된 고정 파일을 순차 파싱합니다. fingerprint는 실제 파싱한 snapshot 바이트의 해시입니다. gzip과 비압축 내용이 같아도 바이트가 다르면 별도 fingerprint입니다.
4. samples/variants/genotypes 전체를 하나의 트랜잭션에 저장합니다. 미리보기 20건을 저장 입력으로 사용하지 않습니다.
5. 임시 파일 정리가 끝나면 COMPLETED 상태와 summary를 함께 commit합니다.
6. 오류나 협력적 취소는 변이 저장을 rollback하고 FAILED/CANCELLED 실행·오류 요약을 남깁니다.

같은 파일을 다시 import해도 **새 run_id**를 생성합니다. 기존 성공 실행과 같은 바이트면 `same_input_as`로 연결합니다. 이것은 자동 재분석/annotation update 기능이 아니며 중복 데이터의 디스크 사용은 증가합니다.

임시 snapshot 때문에 입력 파일 크기만큼의 추가 여유 공간과 DB/rollback journal 공간이 필요합니다. RAM에는 전체 파일을 적재하지 않습니다. 운영 DB는 암호화하지 않은 SQLite이므로 개인 원문/샘플/변이가 저장되는 로컬 민감 파일입니다. 보고서·원격 로그에 DB를 포함하지 않습니다.

## 종료·오류 계약

- 성공: stdout `{"schema_version":"1.0","operation":"database_import|database_runs|database_show|database_variants","result":...}`, exit 0.
- 처리 가능한 import 오류: stderr JSON의 `error.code`, `message`, `run_id`, exit 2.
- 협력적 취소/키보드 중단: `IMPORT_CANCELLED`, exit 3.
- DB 접근/조회 오류: `DATABASE_ERROR`, exit 2. DB를 열거나 최초 RUNNING 기록을 쓸 수 없으면 run_id가 없을 수 있습니다.
- argparse 인수 오류는 기존처럼 일반 텍스트입니다.

압축 VCF의 `zlib.error`, 잘못된 gzip/EOF, 인코딩 오류는 reader에서 VCFError로 정리합니다. 기존의 손상 deflate traceback 문제는 회귀 테스트로 해결했습니다.

**강제 프로세스 종료**는 협력적 취소가 아닙니다. SQLite는 부분 트랜잭션을 복구하지만 실행은 RUNNING으로 남을 수 있고 임시 입력 폴더도 남을 수 있습니다. 테스트에서 부분 variants가 0건임을 확인했습니다. 다음 실행이 자동으로 해당 run을 재개하거나 FAILED로 바꾸지 않습니다. 실제 작업이 종료됐는지 확인한 후 DB를 쓰기 가능하게 열어 복구하고, 임시 파일을 확인·정리한 뒤 새 import를 수행하세요. 디스크 오류로 실패 상태 기록조차 불가능한 경우도 성공으로 표시하지 않습니다.

## 검증과 다음 단계

총 34개: 기존 18 + 손상 deflate 회귀 1 + SQLite 15. 전수 10,000행·재열기·원문/GT/ALT 보존·동일 입력 별도 실행·후반 invalid row rollback·취소·입력 변경·잠금·잘못된 schema·읽기 시 파일 생성 금지·CLI·강제 종료를 확인했습니다.

아직 대규모 GIAB 전량 SQLite 성능, 여러 프로세스 동시 import, 실제 UI 취소, 암호화/마이그레이션/복구 UI는 미검증 또는 미구현입니다. G03에서는 build·참조·정규화 정책을 마련하고 G04에서 ClinVar 4.1 전용 reader와 annotation을 연결합니다.
