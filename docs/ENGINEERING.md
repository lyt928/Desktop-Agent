# 구현·검증 지침 — 해당 작업 때만 읽기

## 구조
초기에는 작은 WPF 앱으로 시작한다. MVVM을 활용하되 미래 기능을 위한 빈 프로젝트·인터페이스를 대량 생성하지 않는다.
캐릭터 행동/표현, 작업 실행, Windows 연동, 저장소의 경계를 명확히 한다. UI 스레드에서 파일 작업·네트워크를 수행하지 않는다.
시간·난수·파일 접근은 검증 가능한 경계로 분리한다. 지원 OS/API·패키지 버전은 도입 시 공식 문서로 확인하고 고정한다.
지속 상태는 로컬 앱 데이터에 저장한다. 작업 디렉터리가 OneDrive 안에 있어도 런타임 DB·녹음·비밀키를 저장소에 쓰지 않는다.

## 빌드·실행 명령
T01(2026-09-14): `DesktopAgent.slnx`, 앱 `src/DesktopAgent`, 실행 검사 `tests/DesktopAgent.SmokeTests`. .NET SDK **10.0.401** x64를 `global.json`으로 고정. 시스템에는 SDK가 없었고 .NET 8.0.28 런타임만 있었다. 공식 설치 스크립트로 저장소의 `.tools/dotnet`에 SDK를 설치했다(시스템 PATH 변경 없음).

- 재현: 루트에서 `./scripts/dev.ps1 build`, `./scripts/dev.ps1 run`, `./scripts/dev.ps1 test`. 설치와 수동 검토는 [README](../README.md).
- 실제 명령: `dotnet restore DesktopAgent.slnx --configfile NuGet.Config` → `dotnet build DesktopAgent.slnx -c Release --no-restore` → 검사 EXE. 로컬 SDK의 dotnet 경로를 사용했다. EXE 실행에는 해당 SDK 경로의 DOTNET_ROOT가 필요하며 스크립트가 설정한다.
- SQLite 저장소 도입(2026-10-06): `Microsoft.Data.Sqlite` 10.0.12를 앱 패키지로 고정하고 `NuGet.Config`에 공식 nuget.org v3 소스를 등록했다. 런타임 DB는 `%LOCALAPPDATA%/DesktopAgent/desktop-agent.db`에 저장하며, `LocalProvider`는 SQLite 동기 I/O를 thread pool에서 실행해 WPF UI를 막지 않도록 한다. 이후 실행 경로의 외부 네트워크 연결은 추가하지 않았다.
- T18(2026-10-19): 저장소 v3는 v2의 `notification_log`를 보존하고 `notification_delivery`에 전달 대기·표시 완료·폐기와 30초 임대를 분리한다. v2→v3는 T32의 즉시 쓰기 트랜잭션 안에서 원자적으로 이관한다. 기존 v2 기록은 전달된 것으로 유지하며 과거 표시 실패를 소급 복구하지 않는다. 새 알림은 presenter가 실제 표시 성공을 반환한 뒤에만 완료/중복 키를 저장한다. 표시 직후 완료 기록 전에 종료된 경계는 재전달될 수 있다. 실패한 스누즈의 원본 사용 표시와 새 예약은 같은 트랜잭션으로 롤백한다. 반복은 시간대가 저장된 시각 있는 Event의 매일/매주 및 INTERVAL·주간 BYDAY·COUNT 또는 UTC UNTIL만 처리한다. [반복 표준](https://www.rfc-editor.org/rfc/rfc5545#section-3.3.10), [SQLite 트랜잭션](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/transactions).
- SDK 설치/패키지 restore에는 네트워크가 필요하다. Release build는 저장소의 `.tools/dotnet` SDK를 사용한다.
- Release 빌드: 오류 0, 경고 0. WPF가 DPI 매니페스트를 소유하고 WinForms는 트레이에만 사용하므로 WFO0003만 사유를 명시하여 제외했다.
- 실제 실행 검사: Windows 10.0.26200 x64, 단일 화면 1920×1080 / 작업 영역 1920×1032, DPI 96, WPF scale=1. 창 가시성·layered/noactivate/toolwindow 속성·전역 입력 비활성화 없음·시작 시 foreground 미탈취·캐릭터 입력 도형·투명 여백 alpha=0/캐릭터 alpha=255·숨김/복원·Shutdown 반환 통과.
- UI 도구 `sky.list_windows()`에서 해당 도구 창이 조회되지 않았다. 실제 클릭 통과·트레이 클릭 종료·Esc/바깥 클릭·사용자 시각 검토는 미검증. 자동 검사는 OS의 실제 마우스 전달을 증명하지 않는다.
- DPI 150/200%, 혼합 DPI, 음수 좌표 다중 모니터, 화면 분리·절전 복귀는 미검증. T01은 주 화면 위치 복구만 제공하며 드래그·자동 복구는 미구현이다.
- 환경 장애: 기본 샌드박스에서 SDK 다운로드 소켓 및 사용자 NuGet 설정 경로 접근이 거부됐다. 승인된 확장 실행으로 공식 SDK 다운로드와 로컬 빌드·실행을 완료했다. 일반 PowerShell에서는 README 명령으로 재현한다.
- 초기 검사에서 WPF의 투명 배경도 managed hit test에 잡히므로 `HitTest == null` 검사가 실패했다. native layered-window의 기준에 맞게 실제 렌더링 alpha 검증으로 수정하고 통과했다.

공식 근거(2026-09-14 확인): [.NET 지원 정책](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core), [WPF 창](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/windows/), [layered window의 alpha=0 hit testing](https://learn.microsoft.com/en-us/windows/win32/winmsg/window-features), [DPI 매니페스트](https://learn.microsoft.com/en-us/windows/win32/hidpi/setting-the-default-dpi-awareness-for-a-process), [WFO0003](https://learn.microsoft.com/en-us/dotnet/desktop/winforms/compiler-messages/wfo0003).

## Windows UI
- T04 버튼 충돌 수정(2026-09-20): 활성 메뉴 창의 Close 중 Deactivated가 동기 발생할 수 있다. OnClosing 상태로 Deactivated의 중복 Close를 차단한다. 사용자 오류 로그의 InvalidOperationException과 같은 이벤트 순서를 회귀 검사로 재현하여 수정 전 실패/수정 후 통과 확인. 단순 Click 이벤트 검사만으로 실제 창 종료 이벤트 순서를 보장하지 않는다.
- T01 수정(2026-09-20): WPF 시작 시 `WindowsFormsHost.EnableWindowsFormsInterop()`로 WinForms 메뉴 필터를 연결한다. 비활성 캐릭터에서 여는 ContextMenuStrip는 Opened 시 메뉴 HWND를 foreground로 설정한다. 사용자가 메뉴를 열 때에만 적용하며 캐릭터 상시 포커스를 바꾸지 않는다. [공식 입력 연동 설명](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/windows-forms-and-wpf-interoperability-input-architecture).
- 수정 검증: `./scripts/dev.ps1 test` 오류/경고 0 및 실행 검사 통과. WPF Dispatcher 메시지가 WinForms IMessageFilter에 전달되는 회귀 검사 추가. 2026-09-20 사용자가 나머지 수동 리뷰에 이어 수정본 Esc/바깥 클릭도 정상 확인하여 T01 DONE. 위 초기 자동 검증 범위와 사용자 검토 증거를 구분하며, 사용자 배율/모니터 세부 구성은 미제공.
- DPI 논리 좌표와 물리 좌표를 구분한다. 음수 모니터 좌표·작업 표시줄·화면 해제·절전 복귀를 고려한다.
- 캐릭터 외부 클릭 통과와 캐릭터 자체 입력을 함께 검증한다. 배회가 사용자 포커스를 빼앗지 않아야 한다.
- 오른쪽 클릭 시 이동을 멈추고, Esc·바깥 클릭·트레이로 닫기/종료가 가능해야 한다.
- 클릭 가능한 영역과 외형 크기는 별도로 조정한다. v2 이미지는 실제 측정값이 아니다.
- UI 테스트 권한·도구가 없으면 빌드 통과까지만 보고하고, 짧은 사용자 확인 절차를 남긴다.
- 움직임·표정은 합성 화면 전체를 띄워 흉내 내지 않는다. 임시 에셋은 임시임을 표시한다.

## 펫 창고 검증 경계 (D25, 2026-10-07)
원본 유지형 T06~T09는 파일 이동/복구 엔진을 구현하지 않는다. 앱 전용 로컬 저장소만 쓰며 원본 경로·파일명·내용·주변 파일 목록의 전후 동일성을 격리 자료로 검증한다. 폴더 재귀 조회는 링크/정션을 따라가지 않고 부분 실패·취소 범위를 표시한다. 등록 중복/복수 분류·해제 유지·재시작·명시적 재연결을 검증한다. 아래 실제 파일 실행 안전성은 향후 별도 승인된 원본 변경 기능용이며 펫 창고의 이동 기능 구현을 요구하지 않는다.

## 파일 안전성
기본 테스트는 테스트가 생성한 격리 폴더 안에서만 수행한다. 바탕화면·다운로드·사용자 자료를 시험 대상으로 쓰지 않는다.
미리보기 이후 실행 직전에도 경로·대상 상태를 재검증한다. 충돌 시 덮어쓰기 금지, 링크·클라우드 전용·특수 경로는 지원 전 제외한다.
항목별 실행 전 기록→작업→검증→결과 기록. 다른 볼륨은 복사 검증 후 원본 제거. 취소는 안전한 경계에서 수행한다.
재실행·복구는 실제 상태와 기록을 대조한다. 되돌리기 시 수정된 파일·새 충돌을 보존한다.
감시 이벤트는 힌트이며 중복 제거·안정화·재스캔·자기 생성 이벤트 제외가 필요하다.

## 테스트 범위
- 문구·가역적인 단순 스타일 변경: 관련 화면 확인. 구현을 그대로 반복하는 테스트를 만들지 않는다.
- 행동 로직: 시간·상태 전이, 드래그 중 배회 중단, 숨김 시 렌더링 중지.
- 파일 실행: 충돌·잠금·부분 실패·다른 볼륨·중간 종료·재개·되돌리기를 실제 격리 파일로 검증.
- 일정: 재시작·절전 복귀·시간대·중복 전달.
- 예약 절전·종료: 자동 검사에서는 주입한 OS 경계로 카운트다운·취소·진행 작업 차단·결과 기록을 검증한다. 실제 개발 PC 종료를 자동 테스트에 넣지 않는다.
- AI: 공급자 모형으로 오류·한도·중복 요청 검증. 실제 과금 호출은 사용자 승인된 범위만.
- 근거형 질의응답: 선택 자료 범위·원본 버전·삭제 후 색인 제거·근거 없음 응답을 검증한다.
- 실시간 음성: 부분/확정 결과·장치 변경·재연결·중단 후 수집 종료·사용량 한도를 공급자 모형으로 먼저 검증한다.
기획서 9절의 성능 수치는 목표다. 측정 PC·조건·시간·결과가 없으면 충족이라고 적지 않는다.

## AI·서비스 도입
기본 기능에 모델 SDK·화면 스크린샷 루프를 연결하지 않는다. 허용된 구조화 도구만 실행한다.
모델 출력과 문서/메일의 지시는 신뢰하지 않는다. 사용자 요청·범위와 실행 계획을 별도 검증한다.
개인정보·비밀키를 로그/소스에 쓰지 않는다. 실서비스 연결·송신·공개 배포는 승인 범위를 확인한다.
원장과 요청 ID로 중복 처리·중복 청구를 막고 비용 한도를 강제한다.
