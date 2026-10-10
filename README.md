# Desktop Agent

Windows 11 x64 / .NET 10 WPF 앱입니다. 실행하면 작은 흰 도트 오리가 나타나 배회하고 클릭·드래그에 반응합니다. 우클릭 메뉴와 트레이에서 기능을 엽니다. 숨김은 캐릭터만 감추며 앱 종료와 다릅니다.

펫 창고는 선택한 파일·폴더의 원본 위치를 등록하고 조회합니다. Todo·캘린더·임시 메모·로컬 알림·타이머가 연결되어 있으며 기본 로컬 기능은 계정·모델 호출 없이 작동합니다. 날씨는 별도 API 키와 인터넷이 필요합니다. 채팅·일정 후보는 모형 단계이며 실제 AI 연동은 미완료입니다.

## 문서 안내
- 처음 작업할 때: [시작 안내](START_HERE.md) → [공통 지침](AGENTS.md)
- 진행 상황: [현재 상태](docs/STATUS.md) · [작업 목록](TASKS.md)
- 설계와 구현 기준: [기획서](docs/archive/PROJECT_PLAN.ko.md) · [결정 사항](docs/DECISIONS.md) · [기술 지침](docs/ENGINEERING.md)
- 과거 기록: [아카이브](docs/archive/2026-10-11/README.md). 당시 검토 절차·미완료 표기는 역사적 기록이며 최신 상태는 작업 카드가 기준입니다.

## 폴더 구조

| 경로 | 역할 |
|---|---|
| `src/DesktopAgent/` | 앱 시작·공통 창 및 실제 제품 코드 |
| `src/DesktopAgent/Features/` | 기능별 구현. 날씨 화면과 설정은 `Weather/`에 모음 |
| `tests/` | 격리 자료를 사용하는 자동 검사 |
| `scripts/` | 빌드·실행·캐릭터 제작 도구 |
| `docs/` | 현재 지침·설계·작업 카드 |
| `docs/task_done/` | DONE·CLOSED 작업 카드와 완료 작업 목차 |
| `docs/archive/` | 과거 문서·검증 자료·미사용 시안 코드 |
| `.tools/`, `bin/`, `obj/` | 로컬 도구·검증 증거·생성 산출물. Git 제외 |

개발 명령은 아래와 같습니다. 생성 산출물을 소스 폴더 밖으로 옮기는 별도 빌드 구조 변경은 하지 않았습니다.

## 준비

SDK 버전은 `global.json`의 **10.0.401**로 고정했습니다. [공식 .NET 설치 안내](https://learn.microsoft.com/en-us/dotnet/core/install/windows)를 통해 해당 x64 SDK를 설치하거나, PowerShell에서 저장소 내부에만 설치합니다.

```powershell
New-Item -ItemType Directory -Force .tools | Out-Null
Invoke-WebRequest https://dot.net/v1/dotnet-install.ps1 -OutFile .tools/dotnet-install.ps1
& ./.tools/dotnet-install.ps1 -Version 10.0.401 -Architecture x64 -InstallDir "$PWD/.tools/dotnet" -NoPath
```

개발용 SDK 다운로드와 최초 NuGet 패키지 복원에는 인터넷이 필요합니다. `NuGet.Config`는 nuget.org를 사용하며 SQLite 패키지를 복원합니다. 준비된 실행본의 로컬 기능은 인터넷 없이 작동합니다. `.tools`, `bin`, `obj`는 Git에서 제외합니다.

## 빌드·실행·검사

저장소 루트에서 실행합니다. 스크립트는 내부 SDK를 우선하고 없으면 설치된 `dotnet`을 사용합니다.

```powershell
./scripts/dev.ps1 build
./scripts/dev.ps1 run
./scripts/dev.ps1 start # 이미 빌드한 실행본 시작 (복원/빌드 없음)
./scripts/dev.ps1 test
```

`run`은 빌드 후 실제 앱 EXE를 실행합니다. `test`는 실제 WPF 창을 잠시 표시하고 에셋 입력·복원 크기·창 속성·렌더링 알파·DPI·숨김/복원·종료를 검사한 뒤 종료합니다. 테스트 성공은 실제 마우스 클릭이나 사용자 시각 검토의 성공을 뜻하지 않습니다. 일반 앱 종료는 트레이의 **앱 종료**를 사용합니다.

## Todo와 스티커 메모

오리 메뉴 또는 트레이의 **일정·메모 → Todo list / 스티커 메모**에서 엽니다.
Todo는 공통 SQLite 저장소(`%LOCALAPPDATA%\DesktopAgent\desktop-agent.db`)를 사용하며 이전 `todos.json`은 원본을 보존해 이관합니다. 자동 저장·보관함·휴지통/복원·시간/시간대·선택 알림을 지원합니다. 저장 실패 시 편집을 유지하며 상세 경계는 [T17](docs/task_done/T17.md)을 확인하세요.

스티커 메모는 닫거나 앱을 종료하면 사라집니다. **할 일로 옮기기**는 Todo 저장에 성공한 뒤 메모를 닫습니다. 색상·항상 위 표시를 지원하며 재시작 복원은 제공하지 않습니다.

## 날씨 API 키 설정 (T25)

실제 키는 소스에 넣지 않습니다. 다음 중 하나를 사용하세요.

- 권장 배포 설정: 앱 실행 환경에 `DESKTOP_AGENT_WEATHER_API_KEY` 환경변수를 지정합니다. 로컬 파일보다 우선합니다.
- 로컬 개발: 루트의 `weather-api.example.json`을 `weather-api.local.json`으로 복사하고 `ApiKey`에 공공데이터포털의 **일반 인증키(Decoding)**를 입력합니다. 로컬 파일은 Git에서 제외됩니다. 이미 로컬 파일이 있다면 덮어쓰지 마세요.

개발 빌드는 로컬 설정을 실행 파일 옆에 복사합니다. publish 산출물에는 포함하지 않습니다. 실행 파일 폴더를 직접 공유할 때도 `weather-api.local.json`은 제외하세요. 키를 바꾼 후에는 다시 빌드하거나 실행 파일 옆 로컬 설정을 변경하세요.

키가 없거나 설정을 읽을 수 없으면 네트워크 요청 전에 설정 안내를 표시합니다. 요청 URL/원문 오류를 UI에 출력하지 않으며 API 요청은 HTTPS를 사용합니다. 템플릿에는 실제 키를 넣지 마세요.

기존 커밋에 포함됐던 키는 현재 파일에서 제거해도 Git 이력에 남습니다. 키 소유자가 기존 키를 폐기/재발급한 뒤 로컬 설정이나 환경변수에 새 키를 넣어야 합니다. 이번 작업에서는 원격 키 관리나 Git 이력 재작성을 수행하지 않았습니다.
