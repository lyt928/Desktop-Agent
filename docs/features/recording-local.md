# T13 로컬 녹음 및 합성 전사·요약 1단계

2026-10-10 사용자 ‘추천 범위로 진행’ 합의. 전체 T13 완료가 아니다.

## 사용 흐름
공통 메뉴 → 녹음·같이보기 → 회의록 녹음·요약. 장치 선택과 참여자 안내 후 시작/중지한다. 앱 시작에서는 창을 열거나 마이크를 열지 않는다. 로컬 원본 목록에서 선택 재생한다. 패널 X는 숨김이며 녹음 중 장치/경과/중지 버튼이 있는 별도 상태 창을 유지한다. 앱 종료는 저장 마무리를 기다린다. 최대 60분(수신 오디오 길이 기준)에 중지 요청한다.

‘합성 시험 자료 만들기’는 4초 시험음을 만든다. ‘합성 자료 전사’ → ‘합성 전사의 요약’은 고정 예문 모형이며 음성 인식 품질을 의미하지 않는다. 0초/2초 구간과 요약 근거 버튼이 해당 원본 시간으로 재생을 요청한다. 실제 마이크 자료에는 이 모형을 적용할 수 없다. 외부 연결/업로드/키 조회/청구가 없다. T12의 합성 텍스트 동의 범위를 음성으로 확대하지 않는다.

## 구현과 원본 계약
- `Features/Recording`: Store(원본/메타데이터/근거 검증), Session(입력 수명/저장), Window(화면/재생). 공통 App/FeatureCatalog에 최소 메뉴·종료 연결만 추가했다.
- 입력은 NAudio.Wasapi 2.2.1 고정, WASAPI 장치 ID 선택. 자동 장치 대체나 루프백 없음. 관련 기존 코드·T12 변경 보존.
- 런타임 `%LOCALAPPDATA%/DesktopAgent/Recordings/<GUID>/original.wav` 및 `recording.json`. 저장소·OneDrive에 실녹음을 저장하지 않는다. 원본 자동 삭제 없음. 메타데이터는 임시 파일→교체; 녹음은 매 버퍼 WAV 헤더/스트림 Flush 후 종료 시 길이·SHA256 확정.
- 재시작 시 Recording 상태를 Interrupted로 복구하며 불가능하면 RecoveryRequired를 남긴다. 읽을 수 없는 원본을 덮어쓰지 않는다. 강제 전원 차단/디스크 손상 및 마지막 미Flush 구간 보존은 보장하지 않는다.
- `RecordingResult`: recording ID/source hash, `TranscriptSegment`: stable ID/start/end seconds/text, `SummaryItem`: text/segment IDs. 시간은 원본 시작 0 기준. 중복/겹침/음수/NaN/원본 밖/없는 참조/원본 변경을 차단한다. 후속 소비자의 확정 공통 계약으로 선언하지 않는다.
- 모형 전사/요약은 현재 화면 세션에만 존재한다. 30일 본문 저장·삭제 기능은 아직 없음. 원본 해시 검사는 worker에서 실행하며 긴 저장 중 UI 상태 조회 잠금을 피한다.

## 검증 증거
- `./scripts/dev.ps1 test`: Release 경고 0/오류 0, **676 PASS**, exit 0·정상 종료. `.tools/t13-verified.log`. 이전 기준 645에 T13 33 추가, 녹음 메뉴가 활성화되어 준비 중 항목의 무동작 검사 2개가 제외됨.
- 최종 긴 원본 저장 잠금 분리/한국어 상태 표시 이후 Release 경고 0/오류 0 및 `DesktopAgent.SmokeTests.exe --recording-only`: **T13 33 PASS**, exit 0·정상 종료. `.tools/t13-final-build.log`, `.tools/t13-focused.log`. 이 최종 소폭 변경 뒤 전체 검사를 다시 실행한 것으로 기록하지 않는다.
- 합성 WAV 원본 바이트 보존, 시간 2초 연결, 손상·오류 참조 거부, 중복 시작/시작 실패/장치 중단/늦은 버퍼 차단/메타데이터 저장 실패/재시작, 별도 프로세스의 Dispose 없는 종료 후 복구.
- 실제 WPF 버튼의 합성 생성→전사→요약, 근거 버튼 생성, 주입 입력으로 시작→패널 X→상태 창 유지→종료 저장 확인. 렌더 PNG를 직접 확인: `tests/DesktopAgent.SmokeTests/bin/Release/net10.0-windows/recording-preview.png`, `recording-evidence-preview.png`.
- 최초 종료 검사에서 UI 컨텍스트 대기 교착 재현; StopAsync의 dispatcher 의존 제거 후 통과. 초기 검사 코드 이름 충돌도 수정했다. 이전 실패 로그 `.tools/t13-test.log`; 최종 증거는 위 로그를 사용.
- 사용자 실제 자료·실마이크 수집·외부 API 호출 없음. 검사 자료는 생성한 임시 디렉터리만 사용. 실제 마이크 권한/장치 분리·무음·절전·장시간, 스피커 청취 및 MediaPlayer의 실제 장치 재생·seek, 혼합 DPI는 미검증. 근거 시간 계산/버튼 연결과 실제 청취를 구분한다.
- 사용자 직접 검토: 사용자 요청으로 생략.

## 남은 단계
1. T13 로컬 실제 장치/재생 검증, 장시간·절전/권한·디스크 실패 복구 보강. 현재 외부 호출은 없어 실제 중복 청구 검증은 해당하지 않으며 완료로 올리지 않음.
2. T12 실중계/인증/키/실어댑터 준비 및 음성 데이터·범위·분량·보관·비용 승인 후 실제 전사와 실패 구간 업로드 재개/중복 요청 원장 연결.
3. 실제 전사의 요약·근거 품질, 편집·내보내기·삭제/30일 결과 관리. 승인과 구현 전에는 준비 중으로 유지.

기술 근거: [NAudio 2.2.1 WasapiCapture](https://github.com/naudio/NAudio/blob/v2.2.1/NAudio.Wasapi/WasapiCapture.cs), [WaveFileWriter](https://github.com/naudio/NAudio/blob/v2.2.1/NAudio.Core/Wave/WaveOutputs/WaveFileWriter.cs). 해당 버전의 입력 이벤트/종료 및 Flush 동작을 확인했다.
