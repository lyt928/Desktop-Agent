# Claude Code 작업 안내

공통 작업 규칙은 `AGENTS.md`에 있으며 아래에서 그대로 불러온다. 규칙을 바꿀 때는 `AGENTS.md`를 고친다(다른 AI 도구와 공유하는 단일 기준). 이 파일에는 Claude Code에만 해당하는 내용만 둔다.

@AGENTS.md

## 프로젝트 지도

- `src/DesktopAgent/` — WPF 앱(.NET 10, `net10.0-windows10.0.19041.0`, x64). 캐릭터 창·메뉴·설정·트레이.
  - `Features/` 기능별 폴더(Calendar, Chat, Intake, Recording, Todos, Weather 등), `Common/` 공용 서비스·이벤트·알림, `Appearance/` 테마·컨트롤, `Character/` 캐릭터 동작, `Platform/` Win32 연동, `WebUI/` WebView2 화면(HTML/JS/CSS, Tailwind).
- `src/DesktopAgent.AiRelay/` — 로컬 AI 중계 프로세스(ASP.NET Core). 앱 프로젝트를 참조한다.
- `docs/features/` — 큰 기능 하나당 문서 하나. 현재 기준 문서: `docs/features/content-recommendation.md`.
- `scripts/` — 빌드·실행(`dev.ps1`), AI 키 설정(`set-ai-key.ps1`), 캐릭터 에셋 생성.
- `archive/` — 첫 사이클 기록. 로컬 전용·과거 기준. 사용자가 명시적으로 요청할 때만 읽고, 수정하거나 Git에 추가하지 않는다.

## 명령 (Windows)

Claude Code의 Bash 도구는 Git Bash에서 실행되므로 PowerShell 스크립트는 다음처럼 호출한다.

```bash
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/dev.ps1 build   # restore + Release 빌드
```

- 빌드는 컴파일 오류 확인용이다. 성공을 기능 검증 통과로 보고하지 않는다.
- `dev.ps1 run` / `start`는 GUI 앱을 띄우고 종료될 때까지 돌아오지 않으므로 Claude가 실행하지 않는다. 실행·화면 확인은 개발자가 직접 한다.
- 앱이 실행 중이면 `bin/Release`의 EXE/DLL이 잠겨 빌드가 MSB3027/MSB3021로 실패한다. 이때 앱을 임의로 종료하지 말고 사용자에게 종료를 요청한다.
- `scripts/set-ai-key.ps1`은 대화형 키 입력이므로 사용자가 직접 실행한다.
- WebUI의 Tailwind 재생성: `src/DesktopAgent/WebUI`에서 `npm run build` (Node 필요, 일반 빌드에는 불필요).
- SDK는 `global.json`으로 10.0.401에 고정되어 있다. 다른 버전으로 바꾸지 않는다.

## 비밀정보와 런타임 데이터

- `*.dpapi`, `*.local.json`, `.env*`는 읽거나 출력하지 않는다. 예시 파일(`*.example.json`)만 참고한다.
- 런타임 DB·녹음·키는 `%LOCALAPPDATA%/DesktopAgent/`에 있다. 저장소에 런타임 데이터를 쓰지 않는다.
- 실제 과금 API 호출(OpenAI 등)은 사용자 승인 없이 실행하지 않는다.

## Git

- 커밋·푸시는 사용자가 요청할 때만 한다. `main`에서 직접 작업 중이면 먼저 확인한다.
- 원격: `origin` (GitHub `lyt928/Desktop-Agent`). 팀원 브랜치가 따로 있으니 다른 사람 브랜치를 덮어쓰지 않는다.
