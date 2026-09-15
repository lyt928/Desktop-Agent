# Personal Genome Agent 인수인계 — 여기부터 읽으세요

**기준일: 2026-09-15 / 작업 브랜치: `wan` / 상태: 파서·데이터·SQLite·전처리 지원 범위 완료, 전체 MVP 미완성**

이 폴더는 팀원과 다른 챗봇이 이전 대화 없이 이어서 개발할 수 있도록 만든 공유용 기록입니다. 구현 사실은 실제 코드·실행 결과에, 제품 방향은 사용자 요청과 후속 논의에 근거합니다. 완료된 기능과 제안을 혼동하지 마세요.

## 1분 요약

- 팀 앱은 **Windows .NET 10/WPF 캐릭터 앱**입니다. Genome 부분은 `modules/genome_agent`의 독립 **Python 3.11+** 모듈입니다.
- 지금 가능한 것: `.vcf`/`.vcf.gz` 일부 규격 읽기·검증, genotype 구조화, JSON 통계, 공개 데이터 다운로드·검증, SQLite 전수 저장·조회·실행/실패 기록.
- 아직 불가능한 것: ClinVar annotation, 질환별 결과, 중요도·충돌 판단, 변경 이력, 자동 업데이트, WPF에서 Genome 실행.
- 테스트 48개 통과, 공개 원본 13개 **532,309,505바이트(약 532.3 MB)** 확보 및 로컬 무결성 재검증 통과.
- **ClinVar 원본은 VCF 4.1입니다. 현 사용자 파서(4.2/4.3)에 넣으면 거부됩니다.** DB 전용 reader가 필요합니다.
- **Genome 코드·문서는 아직 로컬 미커밋 상태입니다.** GitHub 링크만 전달하면 이 작업을 볼 수 없습니다. [공유 절차](05_RUNBOOK.md)를 참고하세요.
- G01-FIX와 G02 저장 기능은 완료했습니다. G03 전처리도 지원 범위 내 완료했습니다. 바로 다음은 **G04: 공식 참조 확보·ClinVar annotation**입니다. 최신 저장 계약은 [10_SQLITE_STORAGE.md](10_SQLITE_STORAGE.md)에 있습니다.

## 문서 읽는 순서

| 문서 | 목적 |
| --- | --- |
| [01_PRODUCT_AND_SCOPE.md](01_PRODUCT_AND_SCOPE.md) | 무엇을 만들며 사용자가 무엇을 얻는지, 범위와 비목표 |
| [02_IMPLEMENTATION.md](02_IMPLEMENTATION.md) | 실제 파일 구조, 완료 기능, Python/CLI 계약 |
| [03_DATA_GUIDE.md](03_DATA_GUIDE.md) | 확보한 파일, 역할·버전·위치, 다시 받기와 보존 방법 |
| [04_ROADMAP.md](04_ROADMAP.md) | 남은 일 전체와 단계별 완료 기준, G02 착수 명세 |
| [05_RUNBOOK.md](05_RUNBOOK.md) | 실행·테스트·문제 해결·Git·공유 절차 |
| [06_DECISIONS_AND_RISKS.md](06_DECISIONS_AND_RISKS.md) | 사용자 결정 / 구현 선택 / 미확정 제안, 주의할 제한 |
| [07_HANDOFF.md](07_HANDOFF.md) | 다음 개발자·챗봇에게 전달할 재개 프롬프트 |
| [08_CHANGELOG.md](08_CHANGELOG.md) | 진행 내역과 문서 갱신 규칙 |
| [11_PREPROCESSING.md](11_PREPROCESSING.md) | 참조 확인·build 충돌·정규화·차단 결과와 제한 |
| [10_SQLITE_STORAGE.md](10_SQLITE_STORAGE.md) | 새로 구현한 SQLite 저장·조회·오류/취소·원문 보존 |
| [09_ORIGINAL_REQUEST.md](09_ORIGINAL_REQUEST.md) | 최초 요청 보존본. 변경된 결정은 현재 문서를 우선 |
| [evidence/validation.md](evidence/validation.md) | 검증 명령·결과·미검증 범위 |
| [evidence/current_status.json](evidence/current_status.json) | 기계가 읽을 현재 상태·환경·Git 기준점 |
| [evidence/source_inventory.json](evidence/source_inventory.json) | 소스 파일별 크기·SHA-256 |
| [evidence/data_inventory.json](evidence/data_inventory.json) | 공개 파일 13개의 URL·버전·SHA-256·영수증 정보 |
| [evidence/synthetic_result.json](evidence/synthetic_result.json) | 실제 합성 샘플 실행 결과, 질환 분석 결과 아님 |

## 이 기록의 경계

원본 코드는 [Genome 모듈](../modules/genome_agent/README.md)에 있습니다. `report/`에 코드를 복제하지 않아 두 버전이 어긋나는 것을 피합니다. 파일별 해시로 당시 상태를 남깁니다. 이 폴더와 모듈 소스는 함께 전달해야 합니다.

개인 유전체는 이 보고서에 포함하지 않습니다. 공개 원본은 사용자 요청에 따라 저장소 내부 `modules/genome_agent/data/public/`에 있지만 Git에서 제외됩니다. 새로 clone한 사람은 별도로 다운로드해야 합니다. `report/`의 목록과 영수증만으로 532MB 원본이 복원되는 것은 아닙니다.

루트의 `AGENTS.md`, `docs/ENGINEERING.md`도 읽으세요. Git 제외된 `TASKS.md`, `docs/STATUS.md`, `docs/tasks/`는 이 PC의 작업 카드이며 다른 clone에 없을 수 있습니다. 이 보고서가 공유 가능한 보완 자료입니다. 오래된 `START_HERE.md`의 “앱 구현은 시작하지 않음”은 현재 실제 WPF 코드와 다릅니다.
