<p align="center">
  <img src="art/icon/duck-128.png" width="96" alt="Desktop Agent 오리 아이콘" />
</p>

<h1 align="center">Desktop Agent</h1>

<p align="center">
  바탕화면에 사는 픽셀 오리가 일정·할 일·자료 정리를 도와주는 Windows 데스크톱 펫 비서
</p>

<p align="center">
  <img alt="Windows" src="https://img.shields.io/badge/Windows-10%2B-0078D6?logo=windows&logoColor=white" />
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white" />
  <img alt="WPF + WebView2" src="https://img.shields.io/badge/UI-WPF%20%2B%20WebView2-5C2D91" />
  <img alt="ONNX Runtime" src="https://img.shields.io/badge/On--device%20AI-ONNX%20Runtime-005CED" />
</p>

---

## 어떤 프로젝트인가요?

**Desktop Agent**는 바탕화면 위를 돌아다니는 오리 캐릭터를 통해 하루의 일을 관리하는 Windows 앱입니다.
핵심 아이디어는 **“오리에게 무엇이든 넣어보세요”** 입니다. 공지 PDF, 수업 자료, 사진, 녹음 파일을 오리에게 끌어다 놓으면 앱이 내용을 읽고 “이건 일정으로 등록할까요?”처럼 할 수 있는 일을 추천합니다. 저장은 항상 사용자가 카드에서 확인한 뒤에만 이뤄집니다.

- **로컬 우선**: 문서 판단(추천 모델), 사진 글자 인식(OCR), 실시간 음성 자막은 PC 안에서 처리합니다.
- **외부 AI는 동의할 때만**: 회의록 전사·요약, AI 채팅, PC 오류 분석처럼 OpenAI를 쓰는 기능은 보낼 내용을 먼저 보여 주고, 사용자가 허락한 요청만 전송합니다.
- **대학생의 하루에 맞춤**: 수업 공지에서 마감 찾기, 과제 할 일, 시간표형 일정, 포모도로 타이머, 날씨·뉴스를 한 앱에 모았습니다.

<!-- 스크린샷이나 데모 GIF를 docs/images/에 추가한 뒤 아래 줄의 주석을 풀어 주세요.
<p align="center"><img src="docs/images/demo.gif" width="720" alt="Desktop Agent 데모" /></p>
-->

## 주요 기능

###  오리 캐릭터
- 48×48 픽셀 오리가 화면 밖에서 인사하며 걸어 들어오고, 걷기·졸기·쓰다듬기·찌르기 등에 반응합니다.
- 파일 받기, 등록 성공, 타이머 종료, 일정 알림 같은 상황마다 다른 동작과 짧은 알림음을 냅니다.
- 오리를 클릭하면 기능 메뉴가, 마우스를 올리면 빠른 도구 막대가 나타납니다.

###  오리에게 넣어보세요 (내용 기반 추천)
| 넣는 것 | 앱이 하는 일 |
|---|---|
| PDF · TXT · MD · Word · PowerPoint | 본문을 추출하고, 로컬 모델이 일정·할 일이 있는지 판단해 등록 카드를 보여 줍니다 |
| 사진 | Windows OCR(한국어)로 글자를 찾아 복사하거나 클립보드 서랍에 보관합니다 |
| 음성 파일 | 회의록으로 가져와 요약하거나 펫 창고에 보관합니다 |
| 텍스트 | 클립보드 서랍 · 스티커 메모 · 일정 · 과제 찾기로 연결합니다 |

날짜 해석은 코드(날짜 파서)가, “등록할 만한 내용인가”는 로컬 모델이, 최종 저장은 사용자가 맡습니다.

###  계획 · 생산성
- **계획 창**: 할 일 · 캘린더 · 타임라인(간트) 탭, 수업 공지에서 마감 찾기, 통합 검색
- **한눈에 보기 대시보드**: 지금 가장 중요한 일, 다음 일정, 날씨(강수 시작 시각), PC 상태, 확인 대기 후보, 다음 공휴일, 바로가기, 뉴스
- **타이머**: 포모도로와 카운트다운
- **채팅**: `할 일:` `메모:` `타이머:` `파일 규칙:` 같은 명령으로 빠르게 등록

###  그 밖의 도구
- **회의록**: 녹음 → 전사 → 요약, 전사 문장을 골라 일정으로 등록 (OpenAI, 동의 후 전송)
- **음성 자막**: 로컬 Whisper 모델로 PC 소리를 실시간 자막·영어 번역 자막으로 표시
- **펫 창고**: 확장자·사용자 규칙에 따라 파일 분류
- **AI 문서 관리**: 저장해 둔 서식(글꼴·여백·상자 색)을 Word 문서에 한 번에 적용
- **PC 문제 진단**: 최근 7일의 주요 Windows 오류(앱 충돌, 디스크, 비정상 종료)를 감지해 오리가 알려 주고, 원하면 AI로 원인 후보를 분석
- **날씨 · 뉴스**: 기상청 단기예보, GNews 헤드라인

## 동작 방식

```
파일 드롭 ─▶ 형식 판단 ─▶ 본문 추출 / OCR / 전사
                              │
                              ▼
                 800자 조각별 로컬 모델 판정
          (EmbeddingGemma 300M q8 + 로지스틱 회귀, ONNX)
                              │  0.5 이상
                              ▼
                 날짜 파서: 할 일 / 기한 있는 할 일 / 일정
                              │
                              ▼
                 확인 카드 ─▶ 사용자가 저장 (자동 저장 없음)
```

추천 모델은 사전 학습된 임베딩 모델을 고정하고 그 위에 작은 분류기만 학습한 구조입니다. C# 추론 결과를 Python 학습 코드와 맞춰 검증했고(`tools/RecommenderParity`), 날짜 파서는 `tools/ParserEval`로 평가합니다. 설계와 실험 기록은 [docs/features/content-recommendation.md](docs/features/content-recommendation.md)에 있습니다.

## 시작하기

### 필요한 것
- Windows 10 (19041) 이상
- [.NET SDK 10.0.401](https://dotnet.microsoft.com/download) (`global.json`으로 고정)
- [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) (Windows 11에는 기본 포함)

### 빌드와 실행
저장소 루트의 PowerShell에서 실행합니다.

```powershell
git clone https://github.com/lyt928/Desktop-Agent.git
cd Desktop-Agent

./scripts/dev.ps1 build   # Release 빌드
./scripts/dev.ps1 run     # 빌드 후 실행
./scripts/dev.ps1 start   # 이미 빌드된 실행본만 시작
```

### 선택 설정
아래 항목이 없어도 앱은 실행되며, 해당 기능만 비활성 상태로 표시됩니다.

| 기능 | 설정 방법 |
|---|---|
| 날씨 | 공공데이터포털 기상청 단기예보 일반 인증키(Decoding)를 `weather-api.local.json`의 `ApiKey`에 넣거나 `DESKTOP_AGENT_WEATHER_API_KEY` 환경 변수로 지정 |
| 뉴스 | GNews API 키를 `%LOCALAPPDATA%\DesktopAgent\news-api.local.json`의 `ApiKey`에 저장 |
| OpenAI 기능 | `./scripts/set-ai-key.ps1` 실행 → 키는 Windows 사용자 암호화 저장소(DPAPI)에 보관 |
| 내용 기반 추천 | 모델 묶음을 `%LOCALAPPDATA%\DesktopAgent\models\workitem-v1\`에 배치 (저장소에 포함하지 않음) |
| 음성 자막 | Whisper `ggml-base.bin`을 `%LOCALAPPDATA%\DesktopAgent\Models\`에 배치 |

```json
// weather-api.local.json · news-api.local.json
{ "ApiKey": "발급받은 키" }
```

API 키 파일과 암호화된 키는 `.gitignore`로 제외되어 있습니다. 커밋하지 마세요.

## 프로젝트 구조

```
src/
  DesktopAgent/            WPF 앱 (오리 캐릭터, 창, 기능)
    Features/              기능별 폴더: Intake, Planner, Calendar, Todos, Recording,
                           Dashboard, Timer, Chat, ClipboardShelf, FileOrganization ...
    WebUI/                 WebView2로 띄우는 대시보드·메뉴·뉴스 화면 (HTML/CSS/JS)
    Assets/                캐릭터 시트, 글꼴, 아이콘
  DesktopAgent.AiRelay/    OpenAI 요청을 중계하는 로컬 프로세스 (키 보관, 사용량 한도)
tests/DesktopAgent.Tests/  핵심 판단 로직 테스트
tools/                     RecommenderParity(모델 일치 검증), ParserEval(날짜 파서 평가)
scripts/                   빌드·실행, API 키 설정, 오리 그림·소리·아이콘 생성
art/                       오리 원본(Aseprite)과 앱 아이콘
docs/features/             기능별 설계·진행 문서
```

## 문서

| 문서 | 내용 |
|---|---|
| [content-recommendation.md](docs/features/content-recommendation.md) | 오리에게 넣어보세요 — 추천 모델, 날짜 파서, 데이터와 평가 |
| [glance-dashboard.md](docs/features/glance-dashboard.md) | 한눈에 보기 대시보드 |
| [menu-redesign.md](docs/features/menu-redesign.md) | 메뉴 개편과 앱 전체 디자인 규칙 |
| [duck-motion.md](docs/features/duck-motion.md) | 오리 동작·상호작용, 그림 파이프라인 |
| [pc-diagnostics.md](docs/features/pc-diagnostics.md) | PC 문제 진단 |

## 개발 참여

- 큰 기능 하나당 `docs/features/`의 문서 하나에서 설계·진행 상태·검증을 관리합니다. 작업 규칙은 [AGENTS.md](AGENTS.md)에 있습니다.
- 테스트는 핵심 판단 로직이나 중요한 버그 재발 방지처럼 가치가 큰 곳에만 추가합니다. 기능과 화면은 개발자가 직접 확인하며, 빌드 성공은 기능 검증 통과를 뜻하지 않습니다.
- 오리 그림 원본은 `art/character/duck.aseprite`입니다. `./scripts/export-duck.ps1`이 Aseprite(`ASEPRITE` 환경 변수)로 앱 시트를 다시 만들며, 일반 빌드에는 Aseprite가 필요 없습니다.
- 사용자 데이터는 `%LOCALAPPDATA%\DesktopAgent\`에 저장됩니다.

## 현재 상태와 한계

- 개발 중인 프로젝트이며, 설치 파일은 아직 제공하지 않습니다.
- 추천 모델은 소량의 합성 데이터로 학습한 1차 버전입니다. 긴 문서 속 한 문장이나 인용·예시 문구는 놓치거나 잘못 추천할 수 있습니다.
- HWP, 스캔 PDF, 클립보드 이미지 OCR은 아직 지원하지 않습니다.
- 반복 일정(“매주 월·수”)은 첫 회차만 등록됩니다.

## 팀과 사용한 자료

팀 **라스트 댄스** — [기여자 목록](https://github.com/lyt928/Desktop-Agent/graphs/contributors)

- 글꼴: [Hada Sans](src/DesktopAgent/Assets/Fonts/LICENSE-HadaSans.txt), [갈무리](src/DesktopAgent/Assets/Fonts/LICENSE-Galmuri.txt), [Pretendard](src/DesktopAgent/Assets/Fonts/LICENSE-Pretendard.txt) (모두 OFL)
- 아이콘: [Lucide](src/DesktopAgent/Assets/Icons/LICENSE-Lucide.txt)
- 모델: [EmbeddingGemma](https://ai.google.dev/gemma/terms) (Gemma 이용약관), [Whisper](https://github.com/openai/whisper)
- 라이브러리: ONNX Runtime, Microsoft.ML.Tokenizers, PdfPig, Open XML SDK, NAudio, Whisper.net, WebView2, Microsoft.Data.Sqlite
