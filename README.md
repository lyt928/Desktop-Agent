# Desktop Agent

Windows 11 x64 / .NET 10 WPF 앱입니다. 실행하면 작은 흰 도트 오리가 나타나 배회하고 클릭·드래그에 반응합니다. 캐릭터·트레이 우클릭은 같은 WebView2 연결형 링 메뉴를 엽니다. 숨김은 캐릭터만 감추며 앱 종료와 다릅니다.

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

웹 메뉴에는 Microsoft Edge WebView2 Runtime이 필요합니다. 캐릭터를 먼저 표시한 뒤 메뉴를 보이지 않게 준비하고, 닫힌 메뉴는 재사용합니다. 준비 전이나 초기화 실패 시에는 기존 기본 메뉴가 바로 열립니다. 앱이 런타임을 자동 다운로드하지 않습니다. WebView2 패키지는 1.0.4258.31, Windows SDK 대상은 10.0.19041.0으로 고정했습니다.

메뉴를 열어도 실제 오리의 위치와 크기는 유지하며, 공간이 충분하면 링의 투명한 중앙에 실제 오리가 놓입니다. 가장자리에서 링과 하단 버튼이 잘릴 때는 화면 안쪽에 같은 유리 디자인의 한 열 메뉴를 자동으로 표시합니다. 원형의 상세 목록은 오리 옆에, 선형의 상세 목록은 메뉴와 같은 자리에 펼쳐집니다. 좁은 영역에서는 목록 스크롤과 하단 줄바꿈을 사용합니다. 열림·상세·뒤로·닫힘에 짧은 전환을 적용하며 Windows의 움직임 줄이기 설정을 따릅니다.

메뉴 웹 소스는 `src/DesktopAgent/WebUI`에 있습니다. Tailwind 4.3.0으로 생성한 `tailwind.css`를 함께 보관하므로 일반 .NET 빌드·앱 실행에는 Node나 CDN이 필요하지 않습니다. 웹 소스의 Tailwind 클래스 변경 시 해당 폴더에서 `npm ci --ignore-scripts` → `npm run build`를 실행하고 생성 CSS도 함께 반영합니다. 최초 npm 설치에는 인터넷이 필요합니다. 메뉴 색상은 해당 PC의 `%LOCALAPPDATA%/DesktopAgent/MenuWebView` 프로필에 저장됩니다.

## 빌드·실행·검사

저장소 루트에서 실행합니다. 스크립트는 내부 SDK를 우선하고 없으면 설치된 `dotnet`을 사용합니다.

```powershell
./scripts/dev.ps1 build
./scripts/dev.ps1 run
./scripts/dev.ps1 start # 이미 빌드한 실행본 시작 (복원/빌드 없음)
./scripts/dev.ps1 test
```

`run`은 빌드 후 실제 앱 EXE를 실행합니다. `test`는 실제 WPF 창을 잠시 표시하고 에셋 입력·복원 크기·창 속성·렌더링 알파·DPI·숨김/복원·종료를 검사한 뒤 종료합니다. 테스트 성공은 실제 마우스 클릭이나 사용자 시각 검토의 성공을 뜻하지 않습니다. 일반 앱 종료는 링 중앙의 **캐릭터 → 앱 종료** 또는 **설정 → 앱 종료**를 사용합니다.

## 데일리 신문

캐릭터·트레이 메뉴의 **자동화 → 데일리 신문**에서 엽니다. 기존 유리 메뉴의 색상·글꼴·둥근 패널을 사용하며, 관심 분야별 주요 뉴스를 처음 6개, 더보기로 최대 10개 표시합니다. 카드를 누르면 기본 브라우저에서 원문을 엽니다. AI 요약·본문 수집은 하지 않습니다.

- 기본값: 종합·IT/기술·과학, 대한민국/한국어, 앱 시작 시 및 수동 갱신, 알림/썸네일 ON.
- 국가/언어/분야와 표시 설정은 창 안의 **설정**에서 변경합니다. 국내 분류는 선택한 국가 기준입니다.
- 시작/수동·6시간 모드는 캐시 6시간, 매일 모드는 마지막 성공 수집 후 24시간입니다. 유효 캐시는 수동 새로고침에서도 재사용하고 탭/더보기는 API를 호출하지 않습니다. 앱 종료 중에는 갱신하지 않으며 재실행·절전 복귀 후 필요한 갱신을 확인합니다.
- 오류 시 같은 조회 조건의 마지막 정상 결과와 수집 시각을 표시합니다. 일부 분야만 실패해도 성공한 결과를 유지합니다. 새 기사를 실제 확보하면 기존 캐릭터 말풍선으로 알리며 숨김·방해 금지를 존중합니다.

**API 키 등록:** GNews 계정에서 받은 개인 키를 환경변수 `DESKTOP_AGENT_GNEWS_API_KEY`에 설정하고 앱을 다시 실행하거나, [키 설정 예시](news-api.example.json)를 `%LOCALAPPDATA%\DesktopAgent\news-api.local.json`으로 복사해 `ApiKey` 값을 채웁니다. 환경변수가 우선합니다. 키를 채팅·로그·Git에 넣지 마세요. 실행 파일에는 키를 포함하지 않으며 키 미설정 상태에서도 다른 로컬 기능은 작동합니다.

설정·최근 뉴스·일별 요청량은 `%LOCALAPPDATA%\DesktopAgent\news.json`에 저장합니다. 같은 저장소를 사용하는 중복 실행본은 뉴스 요청을 하지 않습니다. API 요청은 1.1초 이상 간격, 로컬 UTC 일별 최대 100회로 제한하며 서버 한도 응답도 처리합니다. 같은 키를 다른 기기/프로그램에서도 쓰면 실제 남은 한도는 GNews 대시보드에서 확인해야 합니다. 이미지 표시를 끄면 이미지 요청도 하지 않습니다.

2026-10-12 [공식 문서](https://docs.gnews.io/) 기준 무료 플랜은 100회/일·요청당 10개·12시간 지연입니다. [이용약관](https://gnews.io/legal/terms-of-service)은 합리적인 캐싱을 허용하지만 상용 사용에는 유료 플랜이 필요하고 이미지 권리는 별도입니다. 외부 배포 시 공유 키를 실행 파일에 넣지 말고 서버 중계 등 보호 구조를 별도 검토해야 합니다.

뉴스 전용 검사는 빌드 후 아래처럼 실행합니다. 모형 API·격리 저장소를 사용하며 개인 키와 실제 기사는 사용하지 않습니다. 실제 GNews 연결은 별도 키로 확인해야 합니다.

```powershell
$env:DOTNET_ROOT = (Resolve-Path .tools/dotnet).Path
./tests/DesktopAgent.SmokeTests/bin/Release/net10.0-windows10.0.19041.0/DesktopAgent.SmokeTests.exe --news-only
```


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