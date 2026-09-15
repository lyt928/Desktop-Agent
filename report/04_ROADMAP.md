# 남은 구현과 완료 기준

이 표의 G02 이후 ID와 상세 기준은 **인수인계를 위한 개발 제안**입니다. 구현 완료나 사용자 최종 승인으로 읽지 마세요. 최초 요구의 개발 순서를 유지하되, 후속 요청으로 공개 데이터 준비와 보고서 작성을 먼저 수행했습니다.

| 작업 | 상태 | 완료 기준 |
| --- | --- | --- |
| G01 파서·기본 검증 | 지원 범위 내 완료 | 합성 VCF 구조·통계·입력 오류 검사. 전체 VCF 지원 아님 |
| GD01 공개 데이터 관리 | 완료 | 원본 13개, 영수증·카탈로그, 수동 fetch/verify |
| GH01 공유 인수인계 | 완료 | report 문서·실제 상태·실행·데이터·미구현·근거 연결 |
| G01-FIX 오류 경계 | 완료, 회귀 검사 통과 | 손상 deflate의 zlib.error도 안정된 CLI 입력 오류로 처리·회귀 테스트 |
| **G02 SQLite 저장** | **완료** | 전수 입력·샘플/GT/ALT 보존·실행/실패 기록·재조회·트랜잭션 |
| G03 annotation 전처리 | 지원 범위 내 완료 | 참조/build/염색체 별칭·정규화 정책, 지원 불가/불명 상태 구분 |
| G04 ClinVar annotation | 다음 구현, 공식 참조 확보 필요 | VCF 4.1 reader, 정확한 allele 매칭, 질환·분류·근거·버전 조회 |
| G05 관심 변이 선별 | 미구현 | genotype/FILTER 고려, HIGH/REVIEW/LOW 근거 설명, 미매칭 구분 |
| G06 Conflict Detector | 미구현 | 비교 맥락·원천 중복을 고려한 결정적 규칙과 충돌 테스트 |
| G07 History / 재분석 | 미구현 | 스냅샷별 불변 결과, 분류/근거 변경 및 추가/삭제 구분 |
| G08 결과 조회·질환 보고서 | 제안·미구현 | 요약·변이 상세·질환 관련 근거·불확실성·출처 표시 |
| G09 JARVIS 연결 | 미구현 | WPF 요청 실행·상태·취소·오류·결과, 시작 캐릭터 유지 |
| G10 자동 DB 갱신 | 구상·미구현 | 주기·동의·저장 용량·실패 복구 설계 후 새 DB 감지·재분석 |
| G11 통합 검증·PR 준비 | 미완료 | 새 환경 재현, 데이터/의학 해석 한계·사용 안내, 작은 커밋·검토 |

G10 자동 갱신의 MVP 포함 여부와 주기는 미확정입니다. G07의 명시적 재분석/변경 탐지는 원래 MVP 요구입니다. 대시보드 또는 REST interface는 선택 가능한 방향이었고, 둘 다 필수라고 확정하지 않습니다.

## G02 완료 기준과 설계 기록

G02는 구현됐습니다. 아래는 착수 시 사용한 기준이며 실제 구현/차이는 [SQLite 상세](10_SQLITE_STORAGE.md)를 우선합니다. G03은 [전처리 계약](11_PREPROCESSING.md) 범위로 완료했습니다. G04에서는 공식 참조 데이터 확보와 ClinVar 4.1 annotation을 연결합니다.

1. 원본 모델이 보존하는 정보와 추가 보존이 필요한 QUAL/INFO/DP/GQ/PS를 검토합니다. 기존 모델에 없는 값이 이미 저장된다고 가정하지 않습니다.
2. SQLite schema version·migration·foreign key·parameterized SQL을 설계합니다. 아래 표에는 구현된 테이블과 미래 후보가 섞여 있으므로 실제 schema는 10_SQLITE_STORAGE.md를 참고합니다.
3. `VCFReader` 전체 스트림을 저장합니다. `inspect_vcf().preview`는 기본 20건뿐이므로 전수 저장에 사용할 수 없습니다.
4. 여러 샘플·여러 ALT와 GT 인덱스 관계를 보존합니다. 원본 레코드 ID와 정규화된 allele ID를 나누는 방법을 검토합니다.
5. 실행 시작/성공/실패/취소 상태, 원본 식별 해시, build 선언·확인 상태, 파서 버전, 시각을 기록합니다.
6. 중간 오류 시 부분 결과가 성공으로 보이지 않도록 rollback 또는 failed-run 분리 정책을 정합니다. 실패 기록 자체는 보존할 수 있게 합니다.
7. 원본 재입력 중복 정책과 재조회 API를 문서화합니다. 결과를 조용히 덮어쓰지 않습니다.

| 테이블 후보 | 저장 목적 |
| --- | --- |
| samples | 분석 대상 샘플과 입력 provenance |
| variants / sample_variants | 원본 변이·ALT 관계와 샘플별 관찰 |
| analysis_runs | 입력·버전·시각·성공/실패/취소 |
| annotation_sources / annotations | 향후 DB 스냅샷과 변이–질환별 근거 |
| analysis_results / conflicts | 향후 규칙 버전과 분석 결과 |
| classification_history | 향후 과거/현재 변화 이벤트 |
| drug_genomics | MVP 이후 후보, 지금 구현하지 않음 |

현재 SQLite 기본 저장 위치는 %LOCALAPPDATA%/DesktopAgent/Genome/genome.sqlite3로 구현됐습니다. 이번 실행 테스트는 격리 임시 DB만 사용합니다. 사용자 요청으로 프로젝트 내부에 넣은 것은 **공개 원본 데이터**입니다.

G02 필수 테스트: 10,000행 전수 저장, DB 닫고 다시 열기, 20행 이후 데이터 보존, multi-ALT `0/2`·`1|2`, 다중 샘플·결측·sites-only, 후반 잘못된 행 처리, 중복 재실행, DB 잠금/권한 오류. 기존 검사 CLI 호환성도 확인합니다.

## ClinVar 이후 설계 시 지켜야 할 비교 단위

- 좌표만 또는 rsID만으로 개인 변이와 DB 기록을 결합하지 않습니다. build·chrom·position·REF·ALT와 정규화 provenance가 필요합니다.
- 같은 변이여도 질환·유전 방식·평가 맥락이 다르면 서로 다른 근거일 수 있습니다.
- HIGH/REVIEW/LOW는 관심도 분류 초안입니다. 임상 위험 점수나 자동 진단 결과가 아닙니다.
- CONSISTENT/MODERATE/HIGH conflict는 초안이며 VUS↔Likely Pathogenic, Benign↔Pathogenic 예시는 규칙 검증이 필요합니다.
- 여러 도구가 같은 ClinVar를 인용하면 독립 근거 수를 늘리지 않습니다. 필요한 경우 SCV 원천으로 추적합니다.
- 검토 등급 상승·질환명 변경·새 submitter·분류 변경·레코드 삭제는 서로 다른 event입니다. 누락=Benign으로 처리하지 않습니다.
- 합성 과거/현재 fixture로 테스트한 다음 실제 두 스냅샷으로 재현합니다. 실제 시간이 지나기를 기다릴 필요는 없습니다.

## 통합 완료를 주장하기 전 필요한 시나리오

정상 입력→저장→annotation→요약/상세 조회→DB 재열기→새 스냅샷 재분석→차이/근거 이력 조회가 연결되어야 합니다. 정상/오류 VCF 외 Pathogenic, VUS, 충돌, 불명 build, 실패 FILTER, DB 미매칭, 변이 추가·삭제 사례를 포함합니다. WPF 실제 실행·취소·오류 전달은 별도로 확인합니다. 기록이 없는 항목은 완료가 아닙니다.

PharmCAT, PGS, VUS 재분류 ML, LLM 설명은 [MVP 이후 범위](01_PRODUCT_AND_SCOPE.md)를 따릅니다. 현재 구현과 무관한 빈 프로젝트·의존성을 미리 대량 추가하지 않습니다.
