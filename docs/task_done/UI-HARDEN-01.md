# UI-HARDEN-01 — 키보드·접근성·동적 포커스 보강
- 구현 상태: DONE
- 기획 상태: 확정 — 사용자 impeccable harden 요청, 감사 A01~A03 후속.
- 목표: 키보드로 창고 작업 상태/취소 접근, 채팅 입력 목적 안내, 비동기 갱신 후 현재 조작 위치 보존.
- 포함: 창고 상태 버튼, 채팅 UIA 이름/HelpText, 창고 분류/파일/팝업/문맥메뉴와 뉴스 탭/기사의 focus 복원 및 삭제 시 인접 대체.
- 제외: 감사 A04~A06(adapt/optimize), 캐릭터/연출/저장 정책, RF-06, 새 서비스/의존성.
- 대표 흐름: Tab으로 진행 상황 → Enter/Space → 취소/결과 → 닫기; 입력란 안내; 갱신 뒤 같은 ID 또는 가까운 유효 항목으로 초점 복구.
- 규칙/예외: disabled/숨김 항목으로 복원하지 않음, 모달/설정 입력 중 배경 갱신이 초점을 빼앗지 않음. 삭제 시 대체 대상 제공. 기존 디자인 유지.
- 완료 기준: 실제 WebView DOM/키보드 이벤트·WPF AutomationPeer 검사, 관련 회귀·Release, 기존 UI 성능 경계 확인.
- 사용자 직접 검토: 사용자 요청으로 생략. 실제 Narrator 음성·혼합DPI는 미검증으로 구분.
- 기준선: .tools/ui-harden-01-baseline. 기존 사용자 변경 및 RF-06 카드 삭제 상태 보존.

## 구현·검증 기록 (2026-10-21)
- 창고 footer에 실제 button/aria-haspopup과 상태 live region 분리. 진행/대기 결과가 있을 때만 활성화.
- ChatWindow 입력에 UIA Name/HelpText 부여. 창고·뉴스는 안정적인 항목 ID로 포커스 복원, 삭제 시 인접 유효 항목으로 대체. 팝업 입력/설정 입력 보호 및 정렬 Escape 복원.
- Release 경고/오류0 (`.tools/ui-harden-01-build-final.log`).
- 실제 WebView2 창고 신규8개 PASS (`.tools/ui-harden-01-storage-final.log`). 상태 모델은 합성 busy/pending으로 주입하고 버튼 키 입력→실제 C# bridge→팝업 표시까지 검사. 실제 진행 중 작업 취소 완료를 이 검사만으로 주장하지 않음.
- 최초 전체 검사에서 새 Enter 검사 시간 초과: 테스트의 WebView 포커스와 CDP Enter 문자 전달을 보완한 뒤 신규8개 통과. 제품 우회 클릭으로 대체하지 않음.
- 전용 창고의 기존 네이티브 드래그 검사 실패: WindowFromPoint가 동일 프로세스 StorageBackdrop을 반환. `.tools/ui-harden-01-storage*.log` 보존. 검사 기준은 변경하지 않음.
- 최종 전체 `.tools/ui-harden-01-full-final.log`: 37/37 모음·1,778 assertion PASS·exit0. 신규13개 포함. 네이티브 드래그/블러/자료 추가·연결·최소 창 검사도 이 실행에서 통과. 전용 실행 간헐 실패는 별도 이력으로 유지.
- 성능 전용 `.tools/ui-harden-01-performance.log`: 2/2 모음·28 assertion PASS·exit0. 창고1000요청→native 갱신1회, 기존 캡처 억제/메뉴 호환 경계 유지. 이번 harden의 FPS/속도 향상 수치는 측정하지 않음.
- 실제 WebView 캡처 `.tools/ui-harden-01-narrow.png`, `-narrow-popup.png`: 520 DIP 창에서 footer 버튼·팝업·포커스 윤곽 확인. 사용자 직접 검토: 사용자 요청으로 생략.
- Git diff 검토/공백 검사 완료. 기존 변경 보존, 커밋/스테이징 없음. 이번 재개는 메인 에이전트가 검증·테스트 이벤트 보완·문서 정리를 수행했으며 추가 하위 에이전트는 실행하지 않음.
- 미검증: 실제 Narrator 음성, 혼합 DPI·고대비 전수, 장시간 실행. 다음 작업 ID 미지정; 추천은 감사 A04(adapt), A05~A06(optimize)는 별도 범위.
