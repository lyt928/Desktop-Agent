# UI-AUDIT-01 — Impeccable 기술 UI 감사

날짜: 2026-10-21. 판정: **제품 구조·디자인 시스템 일관성은 통과, 접근성과 화면 적응성은 보완 필요**. 흰 오리·유리 테마·탄성 연출은 확정된 제품 기준이므로 다른 디자인으로 교체할 근거로 삼지 않았다.

## 범위와 증거
- Windows WPF + 로컬 WebView2 혼합 앱의 소스 감사. 메뉴·창고·뉴스·채팅·Todo·캘린더 및 공통 테마/창 프레임을 점검했다. 녹음은 UI 스레드 I/O 경로를 표본 확인했다. 모든 기능의 UIA/대비/배율을 전수 인증한 결과가 아니다.
- `impeccable context`는 이번 대화에서 이미 실행했으므로 재실행하지 않았다. PRODUCT.md의 Windows 명시 및 DESIGN.md의 유리/탄성 기준을 따랐다. 모바일 전용 44pt/48dp, iOS/Android 제스처 기준을 Windows 결함으로 판정하지 않았다.
- WebUI detector: `.tools/ui-audit-01-detector.json`, exit0, 경고3개. 소스/최종 CSS를 대조해 아래와 같이 분리했다.
- 직전 같은 구현의 검증 증거 재사용: UI-PERF-01 최종 독립 전체37/37·1,765 PASS 및 전용 성능 로그. 이번 감사에서 빌드·실제 UI·스크린리더·대비 측정을 새로 실행한 것은 아니다. 제품/테스트 코드는 수정하지 않았다.
- 아래 점수는 소스 표본과 기존 증거에 기반한 Impeccable 0~4 루브릭 평가다. WCAG 인증이나 장애 사용자 실사용 결과가 아니다.

## Audit Health Score
| 영역 | 점수 | 근거 |
| --- | --- | --- |
| 접근성 | 2/4 | 웹 버튼/모달/일부 WPF 이름은 있으나 footer 동작과 채팅 입력 이름, 갱신 후 포커스 누락 |
| 성능 | 3/4 | 중복 캡처/배경 예약 제거 실측, 실제 변경의 합성 비용·Todo 전체 생성은 남음 |
| 화면 적응성 | 2/4 | 뉴스/창고 축소 대응 있음; 고정 Todo 창·저높이 작업영역 경계 미대응 |
| 테마 | 3/4 | 공통 역할 토큰·고대비/움직임 줄이기 경로 있음; 모든 조합 대비·배율 미측정 |
| 구현 일관성 | 3/4 | 제품 특화 흐름/상태/신뢰 경계 유지, 포커스·UIA 처리 방식이 화면별로 다름 |
| **총점** | **13/20** | **Acceptable — 주요 보완 필요** |

확인 항목6개: **P0 0 / P1 2 / P2 4 / P3 0**. 확정된 구현 결함과 성능/환경 위험의 증거 수준을 각각 표시한다.

## 상세 결과

### A01 [P1] 창고 작업 상태·조회 취소 진입이 마우스에 의존
- 위치: `src/DesktopAgent/WebUI/storage.html:10`, `storage.js:108`, 작업 버튼 `storage.js:63`.
- 분류/근거: 접근성, 소스 확정. footer는 aria-live만 있고 button/링크/tabindex/키 처리 없이 click에만 operation 명령을 연결한다. 별도 WPF command들은 실제 시각 트리에 붙지 않는다(StorageWindow.Glass.cs:17).
- 영향: 조회 중 키보드 사용자는 footer를 통해 결과/조회 취소 대화상자에 진입할 수 없다. 실패 후 자동으로 열리는 결과창이 존재해 모든 결과 접근이 불가능하다는 뜻은 아니다.
- 기준: 마우스로 가능한 동작에 키보드 진입점과 의미 있는 역할/이름 제공.
- 권장: 상태 알림과 별도의 ‘진행 상황/조회 취소’ 네이티브 button을 두거나 footer 내부에 상태별 활성 버튼을 넣는다. Enter/Space, 완료 후 초점 복구, busy/pending 경계를 검사한다.
- 명령: `$impeccable harden`.

### A02 [P1] 채팅 본문 입력에 명시적인 접근성 이름이 없음
- 위치: `src/DesktopAgent/Features/Chat/ChatWindow.cs:35`, `:156`, `:175`.
- 분류/근거: 접근성, 소스 확정. Input은 TextBox로 생성되어 Border에 들어가며 AutomationProperties.Name/LabeledBy 설정이 없다. 예시/Enter 안내 TextBlock도 입력과 연결되지 않는다. 공통 ThemeElements는 이름을 보충하지 않는다. 다른 AI/작업 버튼에 붙인 이름은 이 입력의 이름이 아니다.
- 영향: 보조기술 사용자가 편집란 목적과 줄바꿈/전송 규칙을 파악하기 어렵다. 실제 Narrator 발화 문구는 미검증이다.
- 기준: 입력 목적을 프로그램적으로 식별할 수 있어야 함.
- 권장: ‘메시지 입력’ 이름, 안내를 HelpText 또는 라벨로 연결. TextBoxAutomationPeer.GetName 및 Narrator/키보드 확인을 추가한다.
- 명령: `$impeccable harden`.

### A03 [P2] 웹 상태 갱신이 포커스된 노드를 제거함
- 위치: `src/DesktopAgent/WebUI/storage.js:16`, `:19`, `:42`, `:95`; `news.js:10`, `:33`, `:60`.
- 분류/근거: 접근성·구현 일관성, 소스 확정. 창고는 모든 model에서 분류 탭 innerHTML을 교체하고 슬롯 초점만 복원한다. 뉴스는 model 수신 시 탭/기사 버튼을 replaceChildren하고 일반 model 갱신에는 초점 복원이 없다. 뉴스 탭의 직접 클릭 경로에는 복원 코드가 있어 그 경우는 제외한다. 창고 context 메뉴 Esc도 opener 복원 없이 숨긴다.
- 영향: 분류 이동·백그라운드 갱신 또는 메뉴 닫기 후 키보드 사용자가 현재 위치를 잃고 다시 탐색해야 한다.
- 권장: 안정적인 ID를 가진 요소 유지/부분 갱신; 교체가 필요하면 초점의 종류+ID를 저장해 존재할 때 복구하고 삭제 시 인접 항목으로 이동. 비동기 model 수신 시나리오를 검사한다.
- 명령: `$impeccable harden`.

### A04 [P2] Todo 고정 600 DIP 창이 작은 작업 영역에 맞춰지지 않음
- 위치: `src/DesktopAgent/Features/PersonalOrganizerWindow.cs:47`, `:50`, `:54`; `src/DesktopAgent/Appearance/ProductWindow.cs:45`.
- 분류/근거: 화면 적응성. 고정높이600·NoResize·Headerless이며 공통 작업영역 clamp는 hadTitlebar일 때만 실행된다. 조건부 경계는 소스로 확인, 실제 작은 화면/고배율 재현은 미수행.
- 영향: 사용 가능한 논리 높이가600 미만인 작업영역에서는 창 전체를 화면에 담기 어렵고 사용자가 직접 줄일 수도 없다. 내부 목록 스크롤은 외부 창 크기를 해결하지 않는다.
- 권장: Headerless도 현재 모니터의 작업영역에 맞춰 초기 높이/최소높이를 제한하고 내용 스크롤 및 필수 조작부 접근을 유지한다. DPI 변경·작업표시줄·작은 작업영역에서 검사한다.
- 명령: `$impeccable adapt`.

### A05 [P2] Todo 목록 전체 컨트롤 재생성
- 위치: `src/DesktopAgent/Features/PersonalOrganizerWindow.cs:82`, `:106`, `:107`.
- 분류/근거: 성능 위험. ScrollViewer+StackPanel 구조에서 Render마다 rows.Clear 후 필터 결과 전부에 AddRow를 호출한다. 각 행은 편집/일정/동작 컨트롤을 함께 생성한다. 가상화·페이지 제한이 없다는 것은 확정, 사용자 데이터 규모에서 지연이 발생한다는 것은 아직 미측정이다.
- 영향: 항목이 많을 때 보관/복원/보기 전환의 UI 생성·레이아웃 비용이 항목 수에 비례한다.
- 권장: 합성100/1,000/5,000건의 전환·입력 지연을 먼저 측정하고, 편집/저장 중 상태 보존을 유지하는 가상화 ItemsControl 또는 부분 갱신을 적용한다. 기존 RF-04 저장/동시편집 경계를 회귀 검사한다.
- 명령: `$impeccable optimize`.

### A06 [P2] 실제 화면 변경 후 스냅샷 합성 한 번의 UI 스레드 비용
- 위치: `src/DesktopAgent/Appearance/WebTheme.cs:50`, `:54`, `:64`.
- 분류/근거: 성능, 이전 실측+소스. CapturePreviewAsync 뒤 WPF Dispatcher로 돌아와 BitmapFrame 디코드와 RenderTargetBitmap 합성을 동기로 수행한다. `.tools/ui-perf-01-coordinator-ui-performance-only.log`에서 snapshot-render는 최초96.92ms, DOM변경87.71ms, 재열기78.73ms. 단일 실행/fixture 결과이며 메뉴 호환 보정 전 측정이나 기능창의 해당 합성 경로는 동일하다.
- 영향: 일반 메시지의 불필요한 캡처는 이미 제거됐으나 실제 변경 후 캡처하는 순간에는 UI 처리 비용이 남는다. 사용자가 느끼는 버벅임/FPS 하락을 별도로 측정한 것은 아니다.
- 권장: 디코드와 WPF 합성 비용을 세분화 측정하고 off-thread 디코드 가능 구간·캡처 경계/필요 시점 개선을 검토한다. WPF 시각 트리 렌더를 무작정 백그라운드로 옮기거나 화질/캐릭터/연출을 낮추지 않는다.
- 명령: `$impeccable optimize`.

## 자동 탐지 결과의 맥락 검증
- appearance.css:8 bounce-easing 1건: DESIGN.md에 명시한 ‘짙은 유리와 탄성’ 및 reduced-motion 대응이 있다. 취향 규칙을 제품 결함으로 집계하지 않음.
- index.html/news.html dark-glow 2건: 탐지의 HTML line0는 정확한 문제 위치가 아니다. 연결된 menu.css의 이전 box-shadow와 최종 override를 대조하면 최종 선형 ring은 box-shadow:none(menu.css:28)이다. 이 경고만으로 현재 화면에 초록 glow가 존재한다고 판정하지 않음.
- detector는 UIA 이름·동적 포커스·WPF 레이아웃을 검사하지 않는다. 경고 수3은 실제 문제 수나 접근성 통과를 뜻하지 않는다.

## 공통 패턴과 보존할 점
- 공통 패턴: 동적 UI에서 이름/초점 처리 규칙이 분산돼 있다. UI state→전체 DOM/컨트롤 재생성 방식은 접근성과 성능 양쪽에 영향을 준다.
- 보존: 로컬 신뢰 URL/CSP, 입력 메시지 DTO, 원본 자료 유지, 업무 성공과 연출 분리, 공통 의미색 토큰, reduced motion/고대비 분기, 모달 focus 복원, 뉴스 설정 focus 복원, 창고 페이지48칸, 뉴스 표시10건 제한.
- 최근 성능 보강도 보존: 일반8메시지 PNG7→0, 배경1000요청 callback1000→1. 최초열기/FPS 개선이 증명된 것으로 확대하지 않는다.

## 후속 구현 (2026-10-21)
- [UI-HARDEN-01](../task_done/UI-HARDEN-01.md)에서 A01~A03 보강 완료. 실제 버튼 키보드 진입, Chat UIA 이름/안내, 동적 포커스 보존/대체 구현.
- Release 경고/오류0·전체37/37(1,778 PASS)·성능28 PASS·520 DIP 캡처 확인. Narrator 음성/혼합DPI는 미검증, 원래 감사 점수는 재감사 없이 올리지 않음.
- A04~A06은 미착수. 원래 감사 당시 발견/평가는 아래 권장 순서와 함께 이력으로 보존.

## 권장 순서
1. **P1→P2 `$impeccable harden`** — A01/A02를 먼저, 이어 A03의 키보드/이름/포커스 회귀 검사.
2. **P2 `$impeccable adapt`** — A04, 저높이 작업영역·고배율 대응.
3. **P2 `$impeccable optimize`** — A05/A06, 데이터 규모와 UI 스레드 비용 측정부터 진행.
4. **`$impeccable polish`** — 위 수정 후 이름·포커스·배치의 최종 일관성 점검.

개별로, 한꺼번에, 또는 원하는 순서로 요청할 수 있다. 수정 후 `$impeccable audit`를 다시 실행해 같은 범위로 비교한다. 이번 감사는 개선 구현을 착수하지 않았다.
