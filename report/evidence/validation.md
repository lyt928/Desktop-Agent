# 최신 검증: G03

2026-09-15: 전체 **48 tests, OK**. 새 전처리 14개 테스트 포함. 실제 사람 참조/ClinVar annotation은 미검증·미구현입니다. [합성 전처리 예시](preprocessing_example.json). 아래 G02/GH01 검증은 과거 단계 기록입니다.

# 최신 검증: G02 완료

2026-09-15: `py -3.11 -m unittest discover -s tests -v` → **34 tests, OK, exit 0**. 기존 18개 + 압축 회귀 1개 + SQLite 15개. 아래 기존 GH01 기록은 역사적 증거입니다. 당시 zlib.error 결함은 G01-FIX로 해결됐습니다. 현재 예시는 [sqlite_example.json](sqlite_example.json)에 있습니다. 데이터 원본은 G02에서 변경하지 않았으며 GH01 검증을 반복하지 않았습니다.

# 검증 기록

기준일: 2026-09-15. 이 기록은 이번 문서 작업에서 관찰한 결과와 이전 GD01에서 검증한 결과를 구분합니다.

| 검사 | 명령/근거 | 결과 | 시점 |
| --- | --- | --- | --- |
| Python 테스트 | `py -3.11 -m unittest discover -s tests -v` / modules/genome_agent | 18 tests, OK, exit 0 | 이번 보고서에서 재확인 |
| 정상 CLI | `py -3.11 -m genome_agent sample_data/synthetic.vcf --preview-limit 1` | exit 0, stdout JSON. 첨부 synthetic_result.json | 이번 보고서에서 확인 |
| 잘못된 VCF CLI | test_cli_success_and_errors의 invalid.vcf·없는 파일 | exit 2 / stderr JSON | 이번 테스트 포함 |
| 공개 원본 검사 | `py -3.11 scripts/manage_public_data.py verify` | 13개 모두 verified, exit 0 | 이번 보고서에서 재확인 |
| 제공기관 MD5 | 최초 fetch / ClinVar VCF 2개, GIAB VCF·TBI·BED | 5개 일치 | GD01 수집 시, 이번 verify는 저장된 MD5 비교 |
| gzip EOF/CRC | gzip.open 후 세 VCF의 모든 행 읽기 | 오류 없음 | GD01 검증 기록, 이번에는 반복하지 않음 |
| Git ref | `git rev-list --left-right --count origin/main...wan` | 0 / 0 | 이번 확인, 원격 fetch 아님 |
| WPF 빌드/UI | 실행 안 함 | 미검증 | 이번 Genome 작업에서 미실시 |
| 임상 해석·질환 보고서 | 기능 없음 | 미구현 | 전수 질환 정확성 검증도 없음 |

VCF 관련 테스트 13개: synthetic 통계/genotype, sites-only/unknown build, gzip, preview 이후 invalid row, 10,000행 제한 미리보기, ALT 없음/헤더만, invalid rows/headers, GT 인덱스/FORMAT, GT 없음/후행 필드 생략, build conflict, context close, CLI 오류.

데이터 관리 테스트 5개: 다운로드 영수증·기존 검증·손상, 크기 제한/부분파일 정리, MD5 불일치 거부, 영수증 없는 기존 파일 보존, 경로 이탈 거부. 이 테스트의 네트워크는 모형이며 실제 서버 다운로드 검증과 구분합니다.

## 미해결 결함 재현

읽기 감사에서 유효한 gzip 헤더 뒤에 손상된 deflate payload를 넣은 임시 합성 VCF로 `zlib.error` 미처리를 확인했습니다. CLI 종료 코드 1, traceback 있음, `zlib.error: Error -3 while decompressing data: invalid block type`. 제품 코드는 수정하지 않았습니다. 기존 18개 테스트에 이 케이스가 없으므로 테스트 통과를 모든 오류 경계 보장으로 확대하지 않습니다.

## 검증 의미의 한계

해시는 파일 일치, CRC는 압축 스트림 건전성을 확인합니다. 전체 VCF 스키마·REF-FASTA 정합성·변이 매칭·질환 해석 정확성·UI 동작을 증명하지 않습니다. GIAB 입력 전체를 현재 VCFReader로 처리하는 테스트도 아직 없습니다. 10,000행 테스트에서 시간/메모리 성능을 측정하지 않았습니다.

## G02 검증 범위

SQLite 재열기·10,000행 전수 저장·pagination·GT/ALT와 raw QUAL/INFO/FORMAT 보존·sites-only/빈 입력·동일 바이트 새 run·후반 오류 rollback·실패 기록·취소·snapshot 도중 변경·파일 없는 조회·다른 DB/미지원 schema 거부·DB 잠금·subprocess CLI·프로세스 강제 종료 rollback 통과. 임시 합성 파일만 사용했습니다. WPF·ClinVar annotation은 미실시/미구현입니다.
