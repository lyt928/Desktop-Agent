# jiheon/dev 충돌 해결 · PR #12

- 기준: jiheon `7ebf1ba`, dev `4324504`. 충돌 10개 파일을 통합했다.
- 코드: 앱 시작/종료에서 창고와 캘린더/알림을 연결하고 공통 메뉴의 창고·날씨·Todo·메모·캘린더를 보존했다. SQLite 패키지와 Git 제외된 날씨 설정 복사를 함께 유지했다.
- 자동 검사: `./scripts/dev.ps1 test` Release 경고 0·오류 0, **470 PASS**, 앱 정상 종료. 로그는 `.tools/jiheon-merge-test.log`(로컬 Git 제외).
- 안전성: 검사 App에 격리 SQLite provider와 펫 창고 세션을 주입했다. 개발 테스트는 사용자 DB를 열지 않는다. Todo 검사는 기존 임시 경로를 사용하며 실제 날씨 API를 호출하지 않는다.
- 추가 검사: `CalendarMergeTests`에서 원형/세로/트레이 연결과 일/주/월 조회, SQLite v1→v2 이관·기존 일정 보존, 알림 보류 해제·중복 키 재열기·WPF 표시/닫기/방해 금지를 검증했다. 기존 원본 변경 0건 검사도 통과했다.
- UI: 실제 WPF 창·Dispatcher·버튼 이벤트·렌더 이미지를 확인했다. 사용자의 OS 마우스/키보드 조작 검토와 실제 절전/복귀 검증은 미수행이다.
- 남은 범위: 알림 RRULE·스누즈·표시 실패/종료 시 재전달은 기존 미완료다. Todo는 JSON, 스티커 메모는 세션 전용으로 유지하며 SQLite 이관 및 Todo 알림 연결은 후속이다. T18·T32·T17·T30은 DOING 유지, T23은 기존 사용자 검토 완료 이력을 보존한다.
- 문서: 양쪽 진행 상태를 보존하고, 충돌한 결정 ID 중 Google 선택 기록을 D32로 재식별했다. 펫 창고 D25와 일정 D26~D31을 함께 유지한다.

![격리 캘린더 WPF 렌더](calendar.png)

![격리 알림 WPF 렌더](notification.png)
