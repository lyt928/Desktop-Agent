# 제품 목표와 범위

## 목적

Desktop JARVIS의 한 기능으로 사용자의 VCF를 구조화하고, 공개 유전체 DB의 변이·질환·근거 기록을 연결하여 탐색할 수 있게 합니다. 핵심은 재현 가능한 bioinformatics 분석입니다. 초기 버전에는 LLM이나 외부 AI API가 필요하지 않습니다.

첫 요청의 큰 차별점은 Evidence Conflict Detector와 Genome Time Machine / Update Watcher입니다. 후속 대화에서 사용자는 “업데이트를 기다려야 하는 기능만으로는 부족하다”, “어떤 병 관련 정보를 확인해야 하는지 명확한 결과가 필요하다”고 강조했습니다. 그래서 **현재 질환별 근거 탐색 결과를 먼저 제공하고 변경 추적으로 관리하는 방향을 제안**했습니다. 정확한 경고 기준·화면 문구·자동 갱신 주기는 아직 확정하지 않았습니다.

## 최종 목표 사용자 흐름 — 아직 미구현

1. JARVIS에서 Genome 기능을 선택하고 보유한 VCF를 불러옵니다.
2. 파일·build·샘플·품질 상태를 확인합니다. 다중 샘플이면 분석 대상을 선택합니다.
3. 해당 샘플의 ALT 보유 여부를 고려하고 동일 build/allele의 공개 DB 기록을 연결합니다.
4. 관련 기록·불확실성·출처가 포함된 요약과 변이 상세를 확인합니다.
5. 결과를 로컬에 저장하고 나중에 다시 엽니다.
6. 명시적인 재분석 또는 향후 동의 기반 자동 갱신으로 DB 변화가 있을 때 이력을 비교합니다.

현재 실제 흐름은 `로컬 VCF 경로 → Python CLI → 구조·통계 JSON` 및 별도의 `SQLite import → runs/show/variants 조회`입니다. 파일 선택 UI, 업로드 서버, 샘플 선택 UI, 질환 보고서 화면은 없습니다. 원시 시퀀싱 데이터(FASTQ/BAM)를 VCF로 만드는 파이프라인도 범위 밖입니다.

## 사용자에게 보여줄 정보

| 정보 | 목표 내용 | 현재 |
| --- | --- | --- |
| 입력 구조 | VCF 버전, 헤더 build, 샘플 목록, 레코드·ALT 개수 | 부분 지원 |
| 변이 구조 | chrom, 1-based position, REF/ALT, ID/rsID, GT, FILTER | 지원 범위 내 구현 |
| 질환 관련 기록 | Gene, Clinical Significance, Condition | 미구현 |
| 근거 | Review Status, Last Evaluated, Evidence Source, DB 버전 | 미구현 |
| 탐색 우선순위 | HIGH / REVIEW / LOW, 분류 이유와 근거 수준 | 미구현 |
| 충돌 | 동일한 비교 조건에서 서로 다른 해석과 충돌 수준 | 미구현 |
| 이력 | 과거/현재 분류·검토·질환·근거 변화 | 미구현 |
| 질환별 보고서 | 발견 사항, 근거, 무엇을 더 확인할지 | 제안·미구현 |

## 결과 표현의 기준

확정적인 “질병 예측” 대신 **발견 사실과 DB 근거를 구체적으로** 보여줍니다. 유전자 이름만으로 질환 경고를 만들지 않습니다. 특정 변이·질환·유전 방식·genotype·검토 수준·품질을 함께 해석하는 규칙이 필요합니다. ClinVar는 개인별 진단이 아닌 변이 수준 분류입니다. [공식 분류 설명](https://www.ncbi.nlm.nih.gov/clinvar/docs/clinsig/)

허용할 목표 예: “이 파일에서 특정 변이가 관찰됐고, 질환 A 관련 병원성 분류 기록이 있습니다. 원문과 검토 상태를 확인할 수 있습니다.” 그 결과를 개인에게 어떻게 적용할지는 전문가 확인 대상으로 구분합니다.

금지할 표현: “당신은 암입니다”, “반드시 이 병에 걸립니다”, 근거 없는 개인 확률, “이 약을 복용/중단하세요”. VUS를 위험 증가 확정으로 표시하거나 DB 미일치를 건강 보증으로 표시하지 않습니다. [유전검사 결과 해석](https://medlineplus.gov/genetics/understanding/testing/interpretingresults/)

이전 대화의 12,000건·120건·질환 A/B·GENE_A/B는 **가상 화면 예시**였습니다. 실제 결과·벤치마크 수치·특정 환자의 소견으로 복사하지 마세요. 현재 합성 VCF의 실제 통계는 [실행 증거](evidence/synthetic_result.json)에 있습니다.

## MVP 이후로 유보된 범위

- PharmCAT 기반 pharmacogene/diplotype/phenotype/약물 가이드라인: 인터페이스만 고려.
- PGS Catalog / pgsc_calc: 모델·대상 집단·한계를 표시하는 점수 연구, 임의 발병 확률 금지.
- VUS 재분류 우선순위 ML 연구: history, review, submitter, 빈도·기능 예측·근거 변화 등.
- LLM 자연어 설명: 검증된 구조화 결과 뒤에 선택적으로 추가. 핵심 엔진은 LLM 없이 동작.

ClinGen 자료를 받았다는 이유로 위 기능이나 임상적 개인 권고가 구현된 것은 아닙니다.
