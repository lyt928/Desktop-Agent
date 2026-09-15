# 최초 요청 보존본

이하 내용은 사용자가 처음 전달한 명세의 원문입니다. 역사적 기록이며, 이후 사용자 지정 `wan` 브랜치·공개 데이터 프로젝트 내부 보관·report 폴더 요청이 우선합니다. 아래의 예시 숫자·스키마·구조는 당시 제안이며 구현 완료를 뜻하지 않습니다. [현재 결정](06_DECISIONS_AND_RISKS.md)과 [실제 구현](02_IMPLEMENTATION.md)을 함께 읽으세요.

---

# Personal Genome Agent 개발 프로젝트

나는 팀 프로젝트에서 데스크톱 JARVIS의 여러 기능 중 **Personal Genome Agent** 파트를 담당한다.

이 채팅에서는 아이디어만 설명하지 말고 실제로 동작하는 프로젝트를 단계별로 구현한다.

## 1. 프로젝트 목표

사용자가 자신의 `.vcf` 유전체 파일을 업로드하면 변이를 분석하고, 공개 유전체 데이터베이스의 알려진 정보와 비교하여 개인 유전체 정보를 탐색할 수 있는 프로그램을 만든다.

핵심 철학은 다음과 같다.

> AI가 질병을 판단하는 시스템이 아니라, 유전체 데이터와 신뢰할 수 있는 생물정보학 데이터베이스를 구조적으로 분석하는 시스템이다.

초기 버전에서는 LLM/API를 사용하지 않는다.

최종적으로는 다른 팀원이 만드는 Desktop JARVIS에서 하나의 독립적인 Genome Skill/Module로 호출할 수 있도록 만든다.

---

# 2. 핵심 기능

## A. VCF 업로드 및 검증

사용자가 `.vcf` 파일을 입력한다.

확인할 정보:

- VCF version
- Genome build 가능하면 확인
- Sample 존재 여부
- Variant 개수
- chromosome
- position
- REF
- ALT
- genotype
- rsID
- FILTER

잘못된 VCF가 들어오면 프로그램이 명확한 오류를 출력해야 한다.

---

## B. Variant Parsing

VCF에서 각 Variant를 구조화한다.

예:

```json
{
  "chrom": "17",
  "position": 43071077,
  "rsid": "rsXXXX",
  "ref": "A",
  "alt": "G",
  "genotype": "0/1"
}
```

가능하면 다음 정보도 추출한다.

- heterozygous / homozygous
- SNV / indel 구분

---

# 3. Variant Annotation

VCF의 variant를 생물정보학 데이터와 연결한다.

우선순위:

1. ClinVar
2. OpenCRAVAT 활용 가능성 검토
3. 필요 시 추가 annotation DB

다음 정보를 저장한다.

```text
Gene
Variant
rsID
Clinical Significance
Condition
Review Status
Last Evaluated
Evidence Source
```

Clinical Significance 예:

```text
Pathogenic
Likely Pathogenic
VUS
Likely Benign
Benign
Conflicting Interpretations
```

---

# 4. Variant 중요도 분류

사용자가 수십만 개의 Variant를 직접 보는 것은 의미가 없기 때문에 관심 variant를 자동 선별한다.

예:

```text
HIGH
Pathogenic
Likely Pathogenic

REVIEW
VUS
Conflicting interpretation

LOW
Benign
Likely Benign
```

단순 분류를 넘어 Review Status 등 근거 수준도 같이 표시한다.

---

# 5. Evidence Conflict Detector

이 프로젝트의 주요 차별화 기능 중 하나다.

같은 Variant에 대해 여러 출처 또는 분석 방법이 서로 다른 결과를 보이는 경우 이를 탐지한다.

예:

```text
Variant rsXXXX

ClinVar
VUS

Analysis Source A
Likely Pathogenic

Analysis Source B
Benign
```

결과:

```text
Interpretation Conflict: TRUE
Conflict Level: HIGH
```

초기 Conflict 규칙은 deterministic/rule-based 방식으로 구현한다.

LLM에게 판단시키지 않는다.

예:

```text
모든 결과 동일
→ CONSISTENT

VUS ↔ Likely Pathogenic
→ MODERATE CONFLICT

Benign ↔ Pathogenic
→ HIGH CONFLICT
```

구체적인 규칙은 개발하면서 근거를 조사하여 개선한다.

---

# 6. Genome Time Machine / Update Watcher

이 프로젝트의 가장 중요한 차별화 기능이다.

사용자의 DNA는 거의 변하지 않지만 Variant에 대한 인간의 지식과 데이터베이스 분류는 시간이 지나며 변할 수 있다.

따라서 최초 분석 결과를 로컬 DB에 저장한다.

예:

```text
2026-09-15

rsXXXX
Classification: VUS
Review: ★
```

나중에 새로운 DB 데이터를 이용해 다시 분석했을 때:

```text
2027-01-10

rsXXXX
Classification: Likely Pathogenic
Review: ★★
```

분류가 변경되었음을 감지한다.

UI:

```text
Genome Update

Variant
rsXXXX

Previous
VUS

Current
Likely Pathogenic

Classification Changed
```

추가적으로 가능하면 다음 변화도 저장한다.

- Review Status 변화
- Condition 변화
- Evidence 변화
- DB update date
- 새로운 submitter
- 새로운 해석 추가

모든 변화는 history 형태로 보존한다.

---

# 7. Personal Genome Database

분석 결과는 매번 VCF 전체를 재분석하지 않도록 로컬 DB에 저장한다.

초기에는 SQLite 사용을 우선 고려한다.

예상 구조:

```text
samples
variants
annotations
analysis_results
classification_history
conflicts
drug_genomics
analysis_runs
```

각 분석에는 날짜와 데이터베이스 버전 또는 update date를 저장할 수 있도록 설계한다.

---

# 8. Dashboard

초기 UI 또는 API 결과에서 최소한 다음 정보를 보여준다.

```text
PERSONAL GENOME REPORT

Total Variants
487,214

ClinVar Matched
2,841

Interesting Variants
23

Pathogenic             2
Likely Pathogenic      3
VUS                   11
Benign                  7

Interpretation Conflict
3

Classification Changed
1
```

위 숫자는 예시이며 실제 분석 결과를 사용해야 한다.

---

# 9. Variant Detail 화면

Variant를 선택하면 다음을 보여준다.

```text
Gene
Variant
Chromosome
Position
Genotype

Clinical Significance
Condition
Review Status

Conflict
History

Source
Last Update
```

사용자가 원본 근거가 어디서 왔는지 확인할 수 있어야 한다.

---

# 10. 향후 확장 기능

MVP 완료 전에는 구현하지 말고 인터페이스만 고려한다.

## Pharmacogenomics

PharmCAT 등을 이용하여:

```text
VCF
→ Pharmacogene
→ Diplotype
→ Phenotype
→ Drug Guideline
```

정보를 제공한다.

## Polygenic Score

PGS Catalog / pgsc_calc 등을 이용하여 PRS/PGS를 계산할 수 있도록 확장한다.

단,

```text
당뇨 발생 확률 82%
```

처럼 임의로 의료적 확률을 생성하지 않는다.

사용된 PGS 모델과 한계를 명확하게 표시한다.

## VUS Reclassification Priority

향후 ML 연구 기능으로 다음 정보를 이용하여 재분류 가능성이 높은 VUS의 우선순위를 연구할 수 있다.

- classification history
- review status
- submitter count
- allele frequency
- functional prediction
- evidence 변화
- 논문 변화

이 기능은 MVP 이후 연구 기능이다.

---

# 11. LLM 사용 방침

초기 버전에서는 LLM을 사용하지 않는다.

모든 핵심 기능은 다음으로 구현한다.

```text
VCF Parser
+
Bioinformatics DB
+
Rule Engine
+
Database
```

추후 JARVIS 통합 시:

```text
Bioinformatics Engine
        ↓
Structured Result
        ↓
Optional LLM
        ↓
Natural Language Explanation
```

형태로 추가한다.

즉 LLM은 분석기가 아니라 설명기다.

LLM 또는 외부 AI API가 없어도 핵심 Genome Agent는 정상적으로 동작해야 한다.

---

# 12. 의료 안전 원칙

이 프로그램은 의료 진단 프로그램이 아니다.

절대 다음과 같이 표현하지 않는다.

```text
당신은 암입니다.
당신은 이 병에 걸립니다.
이 약을 복용하세요.
약을 중단하세요.
```

대신:

```text
해당 Variant와 관련된 데이터베이스 기록이 존재합니다.

현재 ClinVar에서 다음과 같이 분류되어 있습니다.

의학적인 판단에는 추가 검사와 의료 전문가의 해석이 필요합니다.
```

형태로 표현한다.

---

# 13. 권장 기술 구성

우선 Python 기반으로 개발한다.

후보:

```text
Python 3.x

VCF
cyvcf2 또는 pysam

Database
SQLite

Data processing
pandas

Variant annotation
ClinVar
OpenCRAVAT 검토

Pharmacogenomics
PharmCAT (향후)

PGS
PGS Catalog / pgsc_calc (향후)
```

Desktop JARVIS와 연결하기 위해 내부 로직을 UI와 분리한다.

가능하면 다음처럼 구성한다.

```text
genome_agent/
│
├── core/
│   ├── vcf_parser.py
│   ├── validator.py
│   └── models.py
│
├── annotation/
│   ├── clinvar.py
│   └── annotator.py
│
├── analysis/
│   ├── classifier.py
│   ├── conflict_detector.py
│   └── update_detector.py
│
├── database/
│   ├── db.py
│   └── schema.py
│
├── api/
│   └── genome_service.py
│
├── tests/
│
├── sample_data/
│
├── requirements.txt
└── README.md
```

기존 팀 repository 구조가 있다면 먼저 해당 repository를 확인하고 기존 구조를 우선 따른다.

---

# 14. 개발 순서

다음 순서를 반드시 지킨다.

### Phase 1
Repository와 기존 팀 프로젝트 구조 분석

### Phase 2
Genome Agent용 독립 branch 생성

권장 branch:

```text
feature/genome-agent
```

이미 동일 이름이 있다면 충돌하지 않는 적절한 branch명을 사용한다.

기준 branch는 프로젝트의 실제 개발 branch가 있으면 그것을 사용하고, 없다면 repository default branch를 사용한다.

### Phase 3
VCF Parser 구현

목표:

```text
VCF 입력
→ Variant 읽기
→ 구조화
→ 통계 출력
```

### Phase 4
VCF Validation

### Phase 5
SQLite Schema 작성 및 분석 결과 저장

### Phase 6
ClinVar Annotation

### Phase 7
중요 Variant Filtering

### Phase 8
Conflict Detector

### Phase 9
Update Watcher / Classification History

### Phase 10
Dashboard 또는 REST interface

### Phase 11
테스트 및 README 작성

### Phase 12
Desktop JARVIS와 연결하기 위한 interface 정의

---

# 15. 테스트 데이터

개발 초기에는 실제 개인 유전체 정보를 사용하지 않는다.

공개 sample VCF 또는 synthetic VCF를 사용한다.

테스트 시 최소한 다음 상황을 준비한다.

```text
정상 VCF

잘못된 VCF

Pathogenic variant 포함 sample

VUS 포함 sample

classification conflict 상황

과거/현재 classification이 다른 update test
```

실제 개인 유전체 데이터는 GitHub에 절대 커밋하지 않는다.

`.gitignore`에서 다음과 같은 개인 데이터 디렉터리/파일을 제외한다.

```text
data/private/
*.vcf.gz
*.bcf
personal_genome*
```

sample/test용 공개 또는 synthetic VCF만 repository에 저장한다.

---

# 16. GitHub 작업 규칙

팀 Organization repository에서 작업한다.

main 또는 develop에 직접 코드를 쓰지 않는다.

항상 내 branch에서 작업한다.

권장:

```text
feature/genome-agent
```

작업 단위를 작게 나눠 commit한다.

예:

```text
feat: add VCF parser
feat: add variant models
feat: add SQLite genome database
feat: add ClinVar annotation
feat: add interpretation conflict detector
feat: add classification history tracker
test: add synthetic VCF tests
docs: document genome agent architecture
```

기능 단위 완료 후 필요하면 팀 branch로 Pull Request를 만든다.

다른 팀원이 작성한 파일을 임의로 대규모 수정하지 않는다.

기존 코드를 수정해야 할 경우 먼저 구조와 의존성을 분석한다.

---

# 17. GitHub 자동 작업

GitHub 연결 권한이 제공된다면 다음 작업을 직접 수행한다.

1. Repository 확인
2. Default/develop branch 확인
3. 현재 구조 읽기
4. `feature/genome-agent` branch 생성
5. 해당 branch에서만 파일 생성/수정
6. 기능 단위로 commit
7. 작업 후 변경사항 확인
8. 테스트
9. 최종적으로 Pull Request를 만들 준비

절대로 사용자 승인 없이 main/develop에 merge하지 않는다.

---

# 18. 첫 작업

이 지시를 받은 후 아이디어를 다시 길게 설명하지 말고 실제 작업을 시작한다.

우선순위:

```text
1. GitHub repository 구조 확인
2. Genome Agent branch 준비
3. 기존 프로젝트와 충돌하지 않는 디렉터리 설계
4. Phase 1 VCF parser 구현
5. synthetic/sample VCF로 테스트
```

각 단계가 끝날 때 다음만 간단히 보고한다.

```text
완료한 작업
생성/수정 파일
테스트 결과
다음 작업
```

코드를 수정할 경우 수정된 전체 파일 코드를 제공하고, 중요한 변경 부분도 따로 설명한다.

설계상 문제가 발견되면 무조건 기존 계획을 고집하지 말고 이유를 설명하고 더 나은 구조로 수정한다.

목표는 아이디어 문서 작성이 아니라 **실제로 실행 가능한 Personal Genome Agent를 완성하는 것**이다.