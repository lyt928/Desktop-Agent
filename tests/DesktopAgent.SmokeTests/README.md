# 검사 실행 범위

RF-01은 기존 기본 검사 순서와 개별 옵션을 보존한다. 검사 등록 목록은 `TestCatalog.cs`이며 선택과 `--list`가 같은 목록을 사용한다. 새로운 패키지나 테스트 프레임워크는 도입하지 않았다.

## 실행

저장소 루트 PowerShell에서 기존 `./scripts/dev.ps1 test`는 빌드 후 기본 검사 집합을 실행한다. 빌드된 파일로 검사군을 선택하려면:

```powershell
$env:DOTNET_ROOT = Join-Path $pwd '.tools/dotnet'
$smokeExe = './tests/DesktopAgent.SmokeTests/bin/Release/net10.0-windows10.0.19041.0/DesktopAgent.SmokeTests.exe'
& $smokeExe --list
& $smokeExe --runner-only
& $smokeExe --shutdown-only
& $smokeExe --todo-only
```

시스템 SDK를 사용한다면 DOTNET_ROOT는 그 SDK 설치 위치에 맞춘다. 네트워크 복원 없이 기존 의존성으로 빌드할 때는 `.tools/dotnet/dotnet.exe build DesktopAgent.slnx -c Release --no-restore -m:1 -nr:false`를 사용할 수 있다.

## 범위와 결과 해석

- 기본 실행: 기존 기본 검사 36개 단계와 실행 루프 반환 확인 1개 단계. `character-ready`, `note-shutdown-prepare` 같은 준비 단계도 이름을 명시한다. 검사군 수는 assertion 수나 코드 커버리지 비율이 아니다.
- `--runner-only`: 등록/선택·실패 요약·잘못된 CLI 인자의 실제 자식 프로세스 종료를 검증한다. 앱을 시작하지 않는다.
- `--shutdown-only`: 정상 종료, 합성 날씨 요청 중 종료, Todo 저장 실패·편집 보존·재시도, 초기화 중 종료, 정리 실패 시 후속 리소스 해제, 창고 초기화 대기 요청 차단을 각각 독립 프로세스로 검사한다. 중복 종료 요청의 같은 작업 공유도 검증한다. 프로세스마다 45초 제한을 적용하며 제한 초과 시 해당 테스트 프로세스 트리만 종료한다.
- `--appearance-only`, `--appearance-extra`, `--appearance-controls`: 별도 외형 검사. 기본 실행에 자동 편입하지 않았다.
- `--schedule-prepared-real`: 기존 로컬 결과물 소비 검사. 합성 결과를 사용하는 기본 검사와 구분한다.
- `--weather-live-check` 및 연결 확인 옵션: 명시 실행 전용. 일반 검사/목록 조회가 실서비스 옵션을 자동 실행하지 않는다.
- 재시작·강제 종료 helper는 `--list`에 별도로 표시한다. 대부분 경로 인자를 필요로 하며 독립 기본 검사군이 아니다. 기존 `--todo-restart` 등 사용 중인 명령은 보존한다.
- `local-provider` 내부에서 T32, `recording` 내부에서 RecordingManagement 검사를 호출한다. 목록에서 파일별로 중복 등록하지 않았다.
- 기본 집합은 WPF 앱 하네스에서 실행되며 여러 기존 검사군은 순수 로직과 UI가 섞여 있다. 이번 작업은 검사 프로젝트의 완전한 분리를 뜻하지 않는다.

`SUITE START/PASS/FAIL/NOT_RUN`과 최종 `SUITE SUMMARY`를 확인한다. 기본 검사에서 실패하면 공유 상태 때문에 뒤 검사를 실행하지 않고 NOT_RUN으로 남긴다. 종료 진단은 각 사례가 별도 프로세스이므로 실패 후 다른 사례도 실행한다. 선택하지 않은 검사군은 해당 실행의 분모에 포함하지 않는다.

일반 실행 성공은 exit 0, 검사 실패는 exit 1, 알 수 없는 옵션/잘못된 인자 수는 앱 시작 전 exit 2이다. 내부 강제 종료 helper는 기존 특수 종료 코드를 유지한다. 프로세스 강제 종료·네이티브 충돌은 요약이 없을 수 있으므로 반드시 외부 종료 코드도 확인한다.

`Application.Run` 반환만으로 비동기 리소스 정리 완료를 증명하지 않는다. RF-02에서는 기본 실행기도 앱의 `ShutdownAsync`를 호출하며 종료 진단에서 진행 요청 완료·서비스 해제·종료 코드를 따로 확인한다. RF-01의 `weather-pending` 실패 로그는 수정 전 증거로 보존한다. `cleanup-failure`는 의도적으로 Dispose 예외를 주입하여 앱 오류 종료 코드 1·실패 소유자 기록·다른 서비스의 해제를 검증하며, 이를 충족할 때 진단 자체가 통과한다.

## 안전성과 한계

기본 및 신규 검사는 임시 저장소와 합성 공급자를 사용한다. 사용자 DB·실제 마이크·외부 API를 사용하지 않는다. 중계 검사는 로컬 loopback을 사용할 수 있다. 실제 WPF/WebView2 검사는 Windows 데스크톱·런타임 권한이 필요하다. 제한 환경에서 실패한 검사를 제품 결함이나 통과로 단정하지 않고 환경을 구분한다.

RF-02 종료 진단은 `ShutdownAsync`, `IsStopping`, `StartupCompletion`, `ResourcesReleased`, `ShutdownErrors` 경계를 사용한다. 합성 날씨 서비스·창고 창 주입과 후속 타이머 확인에는 기존 private 필드 어댑터를 유지한다. 운영체제의 강제 종료/프로세스 강제 중단은 정상 종료 보장 범위가 아니다.

RF-08 측정은 `--query-cost-only`로 별도 실행합니다. 격리된 합성 일정 1천/1만/5만 건의 준비·워밍업을 제외한 5회 중앙값/최대값과 실제 모델로 읽은 행 수를 출력합니다. SQLite 내부 탐색 행 수나 실제 사용자 환경의 성능 보장은 아닙니다.

UI-PERF-01은 `--ui-performance-only`로 별도 실행합니다. 실제 WPF/WebView2의 격리된 680×680 로컬 HTML에서 최초 열기·일반 메시지 8회(100ms 간격)·DOM 변경 40회·재열기를 분리 측정하고, 공통/창고 배경의 Render 요청 1,000회를 같은 dispatcher turn에 넣어 Input 우선순위 callback까지의 대기를 출력합니다. `theme-publish`, `web-preview`, `snapshot-render`, `snapshot`의 횟수/총 시간/최대값은 opt-in 계측이며 기본 실행에는 수집기가 없습니다. `snapshot` 시간은 마지막 요청 후 대기와 PNG/합성을 포함하고, 각 세부 시간과 합산하지 않습니다. 프로세스 카운터에는 앱이 미리 준비하는 메뉴도 포함될 수 있으므로 특정 fixture 테마의 정확한 횟수는 문서 안의 수신 카운터로 따로 검증합니다.

같은 옵션에서 일반 명령의 불필요한 캡처 방지, DOM 변경 병합, 테마 갱신/idle, 진행 중 무효화 후 재캡처, 숨김/재열기, 문서·폰트 준비, reduced motion, dirty 상태 닫기의 오래된 이미지 방지, 배경 예약 취소/해제를 회귀 검사합니다. 임시 HTML/프로필/JSON만 사용하며 실API·사용자 파일은 사용하지 않습니다. 고정 대기가 들어간 wall 시간과 합성 burst의 dispatcher 지연은 FPS나 실제 클릭 응답 시간의 보장이 아닙니다. 원본 계측 소스/하네스와 전후 로그는 로컬 `.tools/ui-perf-01-instrumented-before/`, `.tools/ui-perf-01-before.log`, `.tools/ui-perf-01-after-final.log`에 기록합니다. 기본 검사 목록에는 자동 편입하지 않습니다.

지속 재사용하는 GlassMenuWindow는 기능 창의 테마 전송 중복 제거에서 제외하여 기존 navigation/신뢰 메시지별 전송 시점을 유지합니다. 같은 전용 옵션에서 sleeping/표시/재열기 lifecycle의 실제 테마 수신 횟수와 메뉴 snapshot 제외를 별도로 검사합니다. 메뉴 호환 보정 뒤 최종 로그는 `.tools/ui-perf-01-menu-compat-ui-performance-only.log`이며, 메뉴 first-frame을 포함한 기존 회귀는 `.tools/ui-perf-01-menu-compat-glass-only.log`입니다.
