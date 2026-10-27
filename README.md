# Desktop Agent

2026-10-27 첫 개발 사이클의 현재 상태를 보존하고 새 사이클을 준비하는 저장소입니다. 새 제품 방향·작업 지침·프로젝트 구조는 아직 정하지 않았습니다.

첫 사이클의 문서·기획·작업 카드·디자인 자료는 로컬 `archive/cycle-01-2026-10-27/`에 있습니다. `archive/` 전체는 Git에서 제외하므로 다른 체크아웃에는 없을 수 있습니다. 아카이브의 작업 상태와 지침은 역사적 기록입니다.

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

기존 자동 테스트 파일과 실행 명령은 제거했습니다. 새 사이클에서 기능·UI 검증은 개발자가 직접 수행합니다. 빌드 성공은 컴파일 확인이며 기능 검증을 대신하지 않습니다.

캐릭터 프레임 생성 원본은 `scripts/character-motion/`에 있습니다. `./scripts/build-character-motion.ps1`은 Node와 Windows WPF를 사용해 에셋을 다시 생성합니다. 일반 앱 실행에는 Node가 필요하지 않습니다.

런타임 데이터는 `%LOCALAPPDATA%/DesktopAgent/`에 있습니다. 이번 아카이브에는 해당 사용자 데이터와 비밀키를 수집하지 않았습니다. 에셋·패키지·라이선스·API 설정 예시와 실행 구성은 기존 위치에 유지합니다.
