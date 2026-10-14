# BUILD-01 · 가져온 코드의 exe 최신화와 기능 확인
- 날짜: 2026-10-12
- 기획 상태: 확정. 사용자 요청은 현재 코드의 실행본 재생성과 기능 확인이며 새 기능 구현·화면 변경은 제외한다. 새 화면 흐름/규칙/연출 결정은 해당 없음.
- 구현 상태: REVIEW (실행본 생성 완료, 메뉴 위치 검사 실패 미해결)
- 기준: main a256b08. 이전 로컬 exe는 2026-10-07 빌드.
- 결과: .NET SDK 10.0.401을 .tools/dotnet에 설치. Release 빌드 경고 0·오류 0. 런타임 포함 win-x64 실행본은 .tools/latest-release/DesktopAgent.exe. 폴더 전체를 함께 유지해야 함.
- 검증: scripts/dev.ps1 test → 350 PASS 후 GlassMenuTests.cs:149의 real duck stays at ring center with original position and size 실패(exit 1). 원인 확정 전이며 DPI 등 환경 차이를 통과로 간주하지 않음. 로그: .tools/latest-build-test.log. publish 성공(exit 0), 로그: .tools/latest-publish.log.
- 포함 기능(코드 확인): 캐릭터 배회/드래그/숨김·집중/동반 모드, 유리 링 및 가장자리 선형 메뉴, 원본 유지 펫 창고, Todo/캘린더/로컬 알림, 임시 메모, 포모도로/타이머, 로컬 녹음/WAV/휴지통, 모형 채팅 및 확인 후 일정 등록, 키 설정형 날씨.
- 미완료: 실제 AI 채팅/전사/요약, 데일리 뉴스, 실시간 번역, 리소스 모니터링. 날씨 실API·마이크·전체 물리 UI는 이번 작업 미검증.
- 사용자 직접 검토: 사용자 요청으로 생략.
- 다음 행동: BUILD-01 메뉴 위치 검사 실패 원인 분석. 기존 T15 기획 작업 및 다른 기능 상태는 유지.

- 추가 검증: 채팅/일정 후보 46 PASS, Todo/메모 97 PASS, 녹음 89 PASS 각각 exit 0·정상 종료. 로그 .tools/latest-chat-test.log / latest-todo-test.log / latest-recording-test.log. 최종 런타임 포함 exe 직접 시작 후 5초 시점 프로세스 생존 확인(PID 803812), 사용자 사용을 위해 실행 상태 유지. 실제 표시/입력 통과를 뜻하지 않음.
