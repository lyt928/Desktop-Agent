# Desktop Agent

첫 개발 사이클의 구현을 바탕으로 새 사이클을 진행하는 저장소입니다. 제품 방향은 **“오리에게 무엇이든 넣어보세요”**입니다. 사용자가 자료를 넣거나 채팅으로 요청하면 입력과 의도에 맞는 기능으로 연결합니다. 이는 개발 방향이며 모든 파일 형식과 요청을 현재 지원한다는 뜻은 아닙니다. 세부 지원 범위는 작은 사용자 흐름부터 정합니다.

현재 기능 설계: [내용 기반 추천 아키텍처](docs/features/content-recommendation.md). 합의한 입력 흐름, 설계 제안, 기존 코드 연결점과 남은 결정을 한 문서에서 관리합니다.

첫 사이클의 문서·기획·작업 카드·디자인 자료는 로컬 `archive/cycle-01-2026-10-27/`에 있습니다. `archive/` 전체는 Git에서 제외하므로 다른 체크아웃에는 없을 수 있습니다. 아카이브의 작업 상태와 지침은 역사적 기록입니다.


파일 형식 변환: **도구 → 문서 변환기**에서 PDF → DOCX/HWP, DOCX ↔ HWP를 지원합니다. 설치 조건과 제한은 [문서 변환기](docs/features/document-conversion.md)를 참고하세요.

## 현재 실행 기반

- Windows / .NET SDK 10.0.401 (`global.json`), WebView2 Runtime
- `src/`: 현재 앱과 로컬 중계 코드
- `scripts/`: 빌드·실행·키 설정 및 캐릭터 에셋 생성 도구
- `.tools/cli-home/`: 로컬 .NET 캐시. Git에 포함하지 않습니다.

저장소 루트 PowerShell에서 실행합니다.

```powershell
./scripts/dev.ps1 build
./scripts/dev.ps1 run
./scripts/dev.ps1 start # 기존 Release 실행본 시작
```

이전 사이클의 자동 테스트 파일과 실행 명령은 제거된 상태입니다. 새 사이클에서는 핵심 로직과 중요한 버그 재발 방지에 필요한 자동 테스트만 선택적으로 추가합니다. 기능·UI는 개발자가 직접 확인하며, 빌드 성공은 컴파일 확인이지 기능 검증 통과가 아닙니다. 작업 규칙은 `AGENTS.md`에 두고, Claude Code 전용 안내(명령·권한·프로젝트 지도)는 `CLAUDE.md`와 `.claude/settings.json`에 둡니다. 큰 기능 하나당 문서 하나에서 설계·진행 상태·검증 요약을 함께 관리하며, 세부 작업 카드나 별도 검증 보고서는 만들지 않습니다.

오리 그림 원본은 `art/character/duck.aseprite`입니다. `./scripts/export-duck.ps1`이 Aseprite(`ASEPRITE` 환경 변수)로 앱 시트(`src/DesktopAgent/Assets/Character/duck.png`·`duck.json`)를 다시 만듭니다. 일반 빌드·실행에는 Aseprite가 필요하지 않습니다. 동작 규칙은 `docs/features/duck-motion.md`에 있습니다.

런타임 데이터는 `%LOCALAPPDATA%/DesktopAgent/`에 있습니다. 이번 아카이브에는 해당 사용자 데이터와 비밀키를 수집하지 않았습니다. 에셋·패키지·라이선스·API 설정 예시와 실행 구성은 기존 위치에 유지합니다.
