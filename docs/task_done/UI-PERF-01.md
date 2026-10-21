# UI-PERF-01 — UI 반응 지연 분석·최적화
- 구현 상태: DONE
- 기획 상태: 확정 — 2026-10-20 사용자 Multi-Agent 방식 및 보강사항 반영 구현 승인.
- 대주제/가치: 캐릭터에서 여는 기능 창의 입력·이동·전환 응답성을 높인다. 기존 캐릭터 이동 품질과 제품 흐름을 보존한다.
- 사용자 문제: 창 열기/닫기·이동·버튼/메뉴 전환 시 버벅임.
- 대표 흐름/기대 결과: 메뉴 → 기능 창 최초 열기 → 연속 버튼 입력/이동 → 닫기/재열기. 기존 결과·외형·연출을 유지하며 중복 UI 작업을 줄인다.
- 포함: WebTheme의 메시지별 테마 재전송/스냅샷 캡처 정책, 공통/창고 배경의 중복 Dispatcher 예약, 관련 측정·회귀 검사.
- 제외: 캐릭터 이동/에셋/행동 로직·GenieMotion 연출 품질 변경, RF-06, 프레임워크/의존성 교체, 무관한 리팩토링.
- 화면 흐름/연출: 기존 유지. reduced motion·사용자 입력 시 연출 취소·테마 갱신·최신 내용 스냅샷·닫기 정리 보존.
- 규칙/예외: 신뢰된 웹 메시지 경계 유지. 닫힌 창 대기 작업 취소, 재열기/테마·DPI 변경 시 무효 캐시 방지. 실자료·실API·실마이크 사용 금지.
- 완료/검증 기준: 같은 환경/하네스의 수정 전후 측정, 최초/반복 실행 구분, Release·관련 실제 UI·전체 회귀·종료 검사, Coordinator의 실제 diff 독립 검토. 측정하지 않은 체감/FPS 향상은 주장하지 않는다.
- 기준선: `.tools/ui-perf-01-baseline/manifest.json` 및 src/tests 사본·git-status.txt. 이전 미커밋 변경과 이번 변경을 구분한다.
- 역할: Coordinator 현재 메인(사용자 앱 설정 Astra Medium), worker_sol 명시 요청 `gpt-6.1-sol` / `high` / 새 컨텍스트, 생성 성공. 메인은 구현 코드를 직접 편집하지 않는다. 에이전트 추가 생성 없음. UI 검사는 순차 실행한다.
- 사용자 직접 검토: 사용자 요청으로 생략.
- 남은 제품 결정: 없음. 실제 병목/측정에 따라 범위 안 기술 선택은 자율 진행.

## 초기 분석
- WebTheme.Connect: 모든 신뢰 메시지에 SafePublish 및 Capture(false)를 실행해 일반 명령에도 테마 전송·PNG 캡처/디코드/RenderTargetBitmap 경로에 진입한다. 비용과 빈도는 작업자가 기준선 측정한다.
- GlassBackdrop 및 StorageWindow.Backdrop: 위치/크기/WM_WINDOWPOSCHANGED마다 Render 우선순위 작업을 개별 예약한다. UpdateBackdrop 내부 위치 비교는 콜백 예약/실행 비용을 제거하지 않는다.
- GenieMotion의 이미지·메시 갱신과 창고 DOM 갱신도 탐색했으나 측정 없는 연출 축소/광범위 변경은 이번 구현에 포함하지 않는다.

## Coordinator 독립 검토 (2026-10-21)
- 기준선 SHA256 대조: 승인한 기존 6개 파일만 변경, 캐릭터/GenieMotion/기존 RF 구현 보존. 새 helper/전용 검사 추가. 이후 창고 native 입력 실패 시 진단만 출력하는 테스트 변경 승인.
- 독립 Release 경고/오류0: `.tools/ui-perf-01-coordinator-build.log`.
- 독립 종료6/6·전용 성능24개/2 suites PASS·exit0: `.tools/ui-perf-01-coordinator-shutdown-only.log`, `-ui-performance-only.log`.
- 독립 측정에서도 일반8메시지→테마/PNG0, 공통/창고1000요청→각update1. Input 대기는35.03/4.34ms로 worker 실행과 편차가 있어 보편적 지연 개선율은 주장하지 않는다. DOM40변경은preview2/유효snapshot1.
- 최초 독립 full은 glass-menu 첫 WPF 비투명 프레임 대기 timeout으로12PASS/1FAIL/24NOT_RUN. worker의 원본4파일 대조 full은37/37·1,765 PASS·exit0. 최적화 복구 full은메뉴PASS, storage 실제drag대상 실패로28PASS/1FAIL/8NOT_RUN; 최적화 warehouse 단독은drag/blur포함PASS. 마지막 full은메뉴timeout 재현. 실패를 통과로 기록하지 않는다.
- Coordinator 판단: 캡처 최적화 비대상 GlassMenu의 기존 테마 전송 시점을 보존하도록 최소 호환 수정 재위임. 기능 창 최적화는 유지. 수정 후 최종 독립 full 예정.

## 최종 구현·측정 근거
- WebTheme: 기능 창의 일반 명령에 테마 재전송/캡처를 수행하지 않는다. 실제 DOM·폼·스크롤·연출 종료 변경을 관찰하고 조용한 구간 뒤 캡처한다. 진행 중 결과 버전검사, 숨김/닫기/탐색/DPI 무효화, 동일 JS turn 변경 후 닫기, 같은 속성값 재설정 제외를 검증했다.
- GlassMenu는 캡처 비대상이며 기존 준비/표시/재열기 메시지별 테마 전송 주기를 복원했다. 메뉴 렌더링 시간 개선을 주장하지 않는다.
- 공통/창고 배경: Render 예약 하나로 병합, 즉시 갱신 시 대기 예약 취소, Dispose 시 취소. 실제 native 좌표/DPI/topmost/가시성 계산은 유지.
- 원본 일반8메시지: theme8/PNG7/유효snapshot7, PNG 총360.61ms+디코드/합성 총360.69ms → 최적화 theme0/PNG0. 같은 합성 시나리오 반복에서 재현.
- 원본 배경1000요청: 각각callback1000 → 최적화1. Input 지연은 원본75.29/14.38ms, 독립최적화35.03/4.34ms, 최종메뉴보정후worker33.42/2.16ms. 단일 실행·합성burst 편차가 있어 FPS/실제 체감 개선율로 해석하지 않는다.
- 최초열기/재열기 wall에는 고정대기가 포함되며 유의한 개선을 증명하지 못했다. DOM 변경 캡처는 기존0(오래된 캐시)에서 최신snapshot을 만드는 정확성 보강으로 별도 분류.
- 검증 환경: Windows10.0.26200, 8 logical processors, work area1536x912 DIP, 680x680 WPF/WebView2 합성fixture. 초기/재열기 구분. 보고서 `.tools/ui-perf-01-worker-report.md`에 원본/최종 수치·로그·실패 대조 기록.
- 실제 worker: `/root/worker_sol`, spawn에 `gpt-6.1-sol`·`high` 명시, fresh context. Coordinator는 사용자 앱 설정 Astra Medium으로 분석/위임/리뷰/독립검증, 구현 파일 직접 편집 없음. 총 worker1개 재사용.
- 메뉴 보정 후 worker Release 경고/오류0·메뉴3/3·전용28개/2suites PASS. `.tools/ui-perf-01-menu-compat-*.log`.

## 최종 승인·인계 (2026-10-21)
- Coordinator 최종 독립 전체: `.tools/ui-perf-01-coordinator-final-full.log` — 37/37 suite·1,765 assertion PASS·FAIL0·NOT_RUN0·exit0. 메뉴 첫 프레임, 창고 native drag/blur, 타이머4종, 녹음/번역, 메모 종료 모두 포함.
- Coordinator 최종 독립 Release: `.tools/ui-perf-01-coordinator-final-build.log` — 경고/오류0·exit0. 실행기 `.tools/ui-perf-01-coordinator-runner.log` — 3/3 PASS·exit0.
- Coordinator 독립 종료6/6·성능24개 PASS 이후 마지막 메뉴 호환 수정은 worker의 메뉴3/3·성능28개 및 Coordinator 최종 전체로 검증했다. 최종 성능28개를 Coordinator가 독립 실행한 것으로 표시하지 않는다.
- 실제 Git diff 및 원본 manifest 독립 검토 완료: 기존7개 수정(제품4개·테스트/README3개), 새 helper2개·검사1개. 승인한 범위 안이며 캐릭터·GenieMotion·기존 RF 변경 보존. 최종 git diff --check 통과.
- 초기 간헐적 메뉴프레임/창고픽셀/실제마우스 실패 로그와 원본 대조를 보존했다. 테스트 판정 완화 없음. 메뉴 기존 전송 주기 보존 후 최종 전체 통과이며, 간헐성의 유일 원인까지 증명했다고 확대하지 않는다.
- 완료 판단: 이번 구현·전후 측정·필수 기술검증 충족, DONE. 미해결 구현 항목 없음. 혼합DPI·다중화면·장시간 부하·FPS·사용자 체감 성능은 미검증. 사용자 직접 검토: 사용자 요청으로 생략.
- 다음 작업 ID: 미지정. RF-06은 요청대로 TODO/미착수 유지. 커밋·푸시 미수행.
