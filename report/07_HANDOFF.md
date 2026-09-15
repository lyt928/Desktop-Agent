# 다음 개발자·챗봇에게 전달할 인수인계

## 바로 전달할 프롬프트

아래를 복사하되 새 환경의 저장소 경로만 바꿉니다. 이 문서는 작업 재개용 설명이지 자동으로 merge·upload·예약 작업을 승인하는 명령이 아닙니다.

```text
Personal Genome Agent 개발을 이어가세요.

저장소: lyt928/Desktop-Agent
로컬 경로: C:\Users\leej1\Documents\GitHub\Desktop-Agent
작업 브랜치: wan. 새 feature 브랜치나 main으로 임의 전환하지 마세요.

먼저 AGENTS.md, report/README.md, report/02_IMPLEMENTATION.md,
report/04_ROADMAP.md, report/06_DECISIONS_AND_RISKS.md를 읽고 실제 코드와
git status를 대조하세요. docs/STATUS.md, TASKS.md, docs/tasks는 로컬 전용이며
다른 clone에 없을 수 있습니다. 없다고 작업을 막거나 강제로 Git 추가하지 마세요.

현재는 Python VCF 검사/JSON 통계, 공개 데이터 관리, SQLite 전수 저장/조회가 구현됐습니다.
ClinVar annotation, 중요도/충돌/변경 이력, 질환 보고서,
자동 업데이트, WPF 연결은 아직 없습니다. G03 완료 시 테스트 48개와
공개 데이터 13개 검증이 통과했습니다. 현재 환경에서도 필요한 범위만 확인하세요.

이번에 이어서 할 구현은 G04 공식 참조 확보·ClinVar annotation입니다. report/10_SQLITE_STORAGE.md를
및 report/11_PREPROCESSING.md를 읽고 완료된 G01-FIX/G02/G03을 다시 만들지 마세요.
실제 사람 참조 FASTA를 공식 출처·build·hash와 함께 확보하고 ClinVar 4.1 전용 reader를
구현하세요. 현재까지 합성 reference로 정규화만 검증했고 실제 annotation은 없습니다.
DB에는 raw header/record가 보존되지만 INFO/QUAL/GT 외 FORMAT의 의미 해석은 없습니다.
기존 SQLite 전수 저장/실패 기록/조회와 검사 CLI의 호환성을 유지하세요.

공개 원본은 modules/genome_agent/data/public에 있고 Git 제외됩니다.
ClinVar 원본은 VCF 4.1이라 현 4.2/4.3 입력 파서와 별도 reader가 필요합니다.
개인 데이터는 개발 테스트나 커밋에 사용하지 마세요. 초기 LLM/외부 AI API 없이
작동하도록 유지하고, 질환 이름만으로 진단·임의 확률·복약 안내를 만들지 마세요.

기존 팀 WPF 캐릭터/트레이 구조는 보존하세요. 구현 사실·가상 예시·설계 제안을
구분하세요. 기능 단위로 구현·테스트하고 관련 report와 로컬 작업 카드를
갱신하세요. 기존 미커밋 변경을 보존하세요. 커밋/업로드/병합 상태를 별도로
보고하며, main/develop에는 사용자 승인 없이 병합하지 마세요.

마지막에 완료 작업, 변경 파일, 검증 결과, 미해결 항목, 다음 작업을 짧게
한국어로 보고하고 실제 수정 파일 전체 내용을 접근 가능하게 제공하세요.
```

## 착수 체크리스트

- [ ] 실제 브랜치와 기존 변경 파일 확인. 과거 커밋 실패 상태가 그대로인지 재확인.
- [ ] 현재 구현의 공개 API와 자료 위치 확인. 데이터 파일 없으면 바로 분석 실패로 오인하지 않기.
- [ ] 합성 테스트와 필요한 검증 실행. 원본 파일에 개발 실험을 하지 않기.
- [ ] 최신 사용자 추가 지시 확인. 이 프롬프트가 미래 사용자 요청을 덮어쓰지 않기.
- [ ] 이번에 수행할 작업을 한 단위로 정하고 독립적인 완료 기준을 확인.
- [ ] 완료/부분/미검증 상태와 재개할 지점을 남기기.

## 설명만 필요한 사람에게

[README](README.md) → [제품 범위](01_PRODUCT_AND_SCOPE.md) → [로드맵](04_ROADMAP.md)만 먼저 읽으면 됩니다. 데이터 연결 담당자는 [데이터 안내](03_DATA_GUIDE.md), WPF 담당자는 [구현 계약](02_IMPLEMENTATION.md), QA 담당자는 [검증 기록](evidence/validation.md)을 추가로 읽습니다.
