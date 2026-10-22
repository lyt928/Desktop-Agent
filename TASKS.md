# 공동개발 작업 목록
갱신: 2026-10-19. **T20 최소 복구 완료 / 전체 DOING**: 모델 없는 준비 검사·경로/파일 참조·명시 시작·닫기/중지/Esc·실패 복구·단일 창을 구현했다. 전체1,703 PASS·전용56 PASS·Release 경고/오류0. 모델 다운로드/생성/변경·실제 마이크·추가 API0. 실제 모델 호환성·인식/번역/시간축은 미완료다.

직전 T25 DONE: 기존9지역·최신 발표 기준3일 예보·오류/캐시·선택 일일 안내. 전체1,617 PASS·전용70 PASS·서울 실API1회 성공/같은 회차 추가 호출0. 전국 검색·기상특보는 후속. T24는 T13의 개발용 실제 합성 결과를 재사용했으며 물리 마이크 품질/영문 자동 해석까지 완료한 것으로 확대하지 않는다. T13 DOING·T33 WAITING·T12 REVIEW 유지.

현재 진행 요약과 다음 행동은 [STATUS](docs/STATUS.md), 상세 합의와 검증 증거는 각 작업 카드를 확인합니다. 이전 단계별 보고는 [아카이브](docs/archive/2026-10-11/README.md)에 보관했습니다.

직전 T24 DONE: 기존 실제 전사/요약 결과의 선택·로컬 초안·확인/수정·출처 저장·재시작/T18 연결, 저장 결과 교체/삭제/만료 차단. 당시 전체1,648 PASS·추가 API0회. T20의 진단 당시 고정 경로/닫기/실패 상태 결함은 이번 최소 복구로 보완했고, 실제 모델은 사용자 준비 후 검증한다.

T06~T09의 확정 범위는 원본 유지형 [펫 창고](docs/features/file-organization.md)입니다. 문서 정리로 기획·구현 상태를 변경하지 않습니다.

문서·구조 정리: [CLEAN-01](docs/task_done/CLEAN-01.md) DONE — 미사용 자료 보관·중복 삭제·날씨 화면 이동, Release 경고/오류 0·848 PASS·WPF 검사 완료. 기존 제품 작업 상태는 유지합니다.

## 실행 방식과 상태
진행·대기 카드는 `docs/tasks/`, DONE·CLOSED 카드는 [docs/task_done](docs/task_done/README.md)에 보관합니다. 아래 표의 카드 링크를 기준으로 읽으며, 폴더 이동은 작업 상태를 변경하지 않습니다.

표 순서는 전체 직렬 실행 순서가 아니다. 기능별로 상세 기획을 합의하고 필요한 계약을 공유해 병행한다. 메뉴 연결 T22와 실제 기능 엔진의 선행 조건을 구분한다. READY는 기술 기반 존재를 뜻하며 기획 승인/구현 시작을 뜻하지 않는다.

READY=의존성 충족, TODO=미착수/선행 대기, DOING=진행, REVIEW=필수 기술/UI 검증·검토 남음, WAITING=외부 입력/환경 필요, DONE=필수 기준과 증거 충족, CLOSED=사용자 요청으로 종료하되 미완료·미검증 기록 보존. 카드 메타데이터가 원본이다. 기획 상태는 카드에 별도 기록한다.

신규 [T34](docs/tasks/T34.md) 캠퍼스 공지 문장 붙여넣기 등록은 `mandoo`에서 구현 중이며, Windows 실제 화면 검증 전까지 REVIEW입니다.

2026-10-09 사용자 결정: 앞으로 수행/재개하는 task에서 사용자 직접 조작·시각 검토는 생략하며 완료를 막는 조건으로 삼지 않는다. 카드에는 ‘사용자 요청으로 생략’으로 기록하고, 구현·빌드·자동 검사·가능한 실제 UI 검증과 기술적 미검증 기록은 유지한다. 기존 카드의 사용자 검토 필수 문구보다 이 정책을 우선한다. 기존 상태는 일괄 변경하지 않고 작업 수행/재개 시 나머지 필수 조건으로 판정한다.

| ID | 작업 | 담당 | 상태 | 선행 조건 |
|---|---|---|---|---|
| [UI-COPY-01](docs/tasks/UI-COPY-01.md) | 전체 화면 부연설명 정리 | Codex | REVIEW | 구현·Release·주요 화면 확인 완료 · 물리 입력/블러 검사 일부 미통과 |
| [RF-01](docs/task_done/RF-01.md) | 테스트 실행 범위·종료 경계 검증 | Codex | DONE | 검증 기반 완료 · 기본37/37·실행기3/3 PASS · 종료 진단2 PASS/1 FAIL은 RF-02 인계 |
| [UI-MOTION-01](docs/task_done/UI-MOTION-01.md) | 첫 노출·그림자·지니 재질 보정 | Codex | DONE | 전체37/37·1,782 PASS·성능30·지니57 PASS |
| [UI-HARDEN-01](docs/task_done/UI-HARDEN-01.md) | 키보드·접근성·동적 포커스 보강 | Codex | DONE | 감사 A01~A03·전체37/37·1,778 PASS·성능28 PASS |
| [UI-AUDIT-01](docs/task_done/UI-AUDIT-01.md) | 기술 UI 감사 | Codex | DONE | 보고서13/20·P1 2/P2 4·코드 수정 없음 |
| [UI-PERF-01](docs/task_done/UI-PERF-01.md) | UI 반응 지연 분석·최적화 | Coordinator + worker_sol | DONE | 중복 캡처·갱신 병합·최종 독립 전체37/37·1,765 PASS |
| [RF-06](docs/tasks/RF-06.md) | 앱/탐색·AI 공유 경계 | Codex | TODO | 2026-10-20 사용자 요청으로 건너뜀 |
| [RF-07](docs/task_done/RF-07.md) | WebView·일정 검증·진단 정리 | Codex | DONE | Release·실제 WebView·종료6/6·전체37/37 통과 |
| [RF-08](docs/task_done/RF-08.md) | 구형 코드·네이밍·조회 비용 | Codex | DONE | 격리 대용량 측정·기간 조회 개선·전체1,765 PASS |
| [RF-05](docs/task_done/RF-05.md) | 채팅 작업 상태와 화면 분리 | Codex | DONE | 채팅 전용3묶음·종료6/6·전체37/37·1,738 assertion PASS |
| [RF-04](docs/task_done/RF-04.md) | Todo 편집·저장 조정자 분리 | Codex | DONE | Todo5/5·종료6/6·최종 전체37/37·1,725 assertion PASS |
| [RF-03](docs/task_done/RF-03.md) | 창고 작업 상태와 수명주기 분리 | Codex | DONE | 창고6/6·종료6/6·전체37/37·1,711 assertion PASS |
| [RF-02](docs/task_done/RF-02.md) | 비동기 종료 조정자 | Codex | DONE | 종료6/6·전체37/37·1,704 assertion PASS · Release 경고/오류0 |
| [UI06](docs/task_done/UI06.md) | 전체 UI 통일·실제 앱 연결 | Codex | DONE | 구형 UI/테스트 제거 · 실제 메뉴 기점/현재 캐릭터 수납 · 전체1,123 PASS |
| [AUD-01](docs/task_done/AUD-01.md) | Impeccable UI 기술 품질 감사 | Codex | DONE | 사용자 audit 선택 · 결함 4건/전체 1,076 PASS · 수정 미착수 |
| [CTX-01](docs/task_done/CTX-01.md) | Impeccable 제품 맥락 초기화 | Codex | DONE | 주 사용자 확인·기존 제품 합의 기록, 코드 우선 제작 기본값 저장 |
| [UI01](docs/task_done/UI01.md) | 연결형 유리 링 웹 메뉴 통합 | Codex | DONE | 사용자 구조·메뉴 방향 확정 |
| [UI02](docs/task_done/UI02.md) | 메뉴 준비·캐릭터 연속성·전환 모션 개선 | Codex | DONE | UI01·가장자리 선형 메뉴 사용자 확정 |
| [UI03](docs/task_done/UI03.md) | 채팅·펫 창고 바로 열기 | Codex | DONE | UI02·두 항목 직접 진입 사용자 확정 |
| [UI04](docs/task_done/UI04.md) | 느리고 선명한 메뉴 펼침 모션 | Codex | DONE | UI03·부드러운 탄성 사용자 확정 |
| [UI05](docs/task_done/UI05.md) | 펫 창고 UI 개선 | Codex | DONE | 광원 제거·실제 블러·제목 겹침 정정 완료 |
| [T01](docs/task_done/T01.md) | 기술 검증과 앱 골격 | Codex | DONE | 없음 |
| [T02](docs/task_done/T02.md) | 캐릭터 에셋과 표시 크기 | Codex | DONE | T01 |
| [T03](docs/task_done/T03.md) | 배회와 직접 상호작용 | Codex | DONE | T02 DONE — D11에 따라 임시 캐릭터로 계속 개발 승인 |
| [T04](docs/task_done/T04.md) | 우클릭 메뉴와 사용자 통제 | Codex | DONE | T03 |
| [T05](docs/task_done/T05.md) | 함께 보기·집중과 M0 검증 | Codex | DONE | T04 |
| [T21](docs/task_done/T21.md) | 구현 범위 UI 디자인 | — | DONE | T05 |
| [T32](docs/task_done/T32.md) | 공통 이벤트 SQLite 저장소 | 미배정 · 공통 기반 | DONE | LocalAppData 격리 재실행·DB 보존/이관·동시 초기화 검증, 전체1,209 PASS·신규22 PASS |
| [T22](docs/task_done/T22.md) | 공동개발 작업 재편·공통 메뉴 구조 | 임연택 | DONE | T05·T21 |
| [T06](docs/task_done/T06.md) | 펫 창고 입력과 탐색 | 임연택 | DONE | T05·T22 |
| [T07](docs/task_done/T07.md) | 펫 창고 저장과 분류 | 임연택 | DONE | T06 |
| [T08](docs/task_done/T08.md) | 펫 창고 상태 연출 | 임연택 | DONE | T07 |
| [T09](docs/task_done/T09.md) | 펫 창고 갱신과 연결 관리 | 임연택 | DONE | T07; T08 연출은 선택 연결 |
| [T13](docs/tasks/T13.md) | 녹음·전사·요약 | 임연택 | DOING | 10/21 진단: 최초 키 설정 시 로컬 인증 토큰 미생성·송신 전 연결 차단 확인, 수정 미착수·추가API0. 기존 전사/근거 요약·30일 결과·T24 전달 검증 유지(전체1,555·전용73 PASS·합성2회/$0.001424). 실마이크·업로드 재개·본문 관리/청구 대조 남음 |
| [T29](docs/tasks/T29.md) | 캐릭터 상호작용 추가 | 임연택 | READY | T05·T21 |
| [T17](docs/task_done/T17.md) | Todo 목록 | 조정현진 | DONE | T05·T22; T32 저장·T18 알림 연결; 재전달/스누즈는 T18 완료 범위 |
| [T30](docs/task_done/T30.md) | 스티커 메모 | 조정현진 | DONE · 임시 메모 | T05·T22 충족; 명시적 Todo 전환만 저장; 색상은 메모 전체 바탕에 적용 |
| [T23](docs/task_done/T23.md) | 캘린더 기반·일정 저장 | 미배정 · 일정 기반 담당 | DONE | T05; T32 공통 저장소; 메뉴 통합 T22 |
| [T33](docs/tasks/T33.md) | Todo 기한과 로컬 캘린더 연결 | mandoo | WAITING | T17·T23·T32; 사용자 요청으로 보류, Windows 실제 흐름 검증 미완료 |
| [T35](docs/tasks/T35.md) | 캘린더 일정과 할 일의 양방향 편집 | mandoo | REVIEW | T17·T23·T34; Windows 실제 UI 검증 대기 |
| [T36](docs/tasks/T36.md) | 오리 드롭 퀵 액션 첫 단계 | mandoo | REVIEW | T06·T30·T34; Windows 실제 드롭 UI 검증 대기 |
| [T37](docs/tasks/T37.md) | 선택해서 보관하는 클립보드 서랍 | mandoo | REVIEW | T36·T24; Windows 실제 UI 검증 대기 |
| [T38](docs/tasks/T38.md) | 통합 검색과 공지 원문 연결 | mandoo | REVIEW | T17·T23·T34·T37; Windows 실제 UI 검증 대기 |
| [T39](docs/tasks/T39.md) | 캘린더 일요일 시작과 한국 공휴일 | mandoo | REVIEW | T23·T35; Windows 실제 UI 검증 대기 |
| [T40](docs/tasks/T40.md) | 캘린더와 연결한 간트 차트 | mandoo | REVIEW | T23·T33·T34·T35; Windows 실제 UI 검증 대기 |
| [T24](docs/task_done/T24.md) | 일정 등록 자동화 | 이지헌 | DONE | 채팅·명시 붙여넣기·전사/요약 선택 → 로컬 초안·명시 확인·출처 저장·T18. 기존 실제 결과 전체 전달·교체/만료 차단·전체1,648 PASS·추가 API0회 |
| [T28](docs/tasks/T28.md) | 같이보기 기능 확장 | 이재완 | TODO | 입력·세션 계약 합의; 외부/모델 처리 시 T11·T12; 기존 T05 보존 |
| [T15](docs/tasks/T15.md) | 데일리 신문 · GNews | 이재완 | REVIEW | PR #25 구현 통합; 실API 상세 검증은 별도, AI 제외 |
| [T26](docs/task_done/T26.md) | 포모도로 & 타이머 | 이재완 | DONE | T05·T22 충족; 기존 종료 알림 유지, T18에서 타이머 흐름 교체 제외 |
| [T20](docs/tasks/T20.md) | 실시간 음성 번역 자막 | 채륜 | DOING | 최소 복구 확정/완료: 모델 준비·명시 시작·닫기/중지/Esc·실패/재시도·단일 창. 전체1,703 PASS·전용56 PASS. 실제 모델/인식/번역·시간축/장치/한도 미완료 |
| [T25](docs/task_done/T25.md) | 날씨 안내 | 채륜 | DONE | 기존9지역·발표/조회 시각·강수/기온·원자적 캐시/한도·선택 일일 안내/복귀 로직·실API/UI 검증. 전체1,617 PASS·전용70 PASS. 전국 검색/기상특보는 후속 |
| [T27](docs/tasks/T27.md) | 리소스 모니터링 | 이지헌 | READY | T05; 메뉴 통합 T22 |
| [T14](docs/task_done/T14.md) | 채팅과 구조화된 작업 요청 | 미배정 | DONE | T22 메뉴·T12 기술 중계 소비. 사용자 승인 현재 문장/공유 시험 예산 한정; T12 계정 확인은 별도 REVIEW |
| [T18](docs/task_done/T18.md) | 공통 로컬 알림·안전한 예약 동작 | 미배정 · 공통 알림 담당 | DONE | v3 대기/표시 확인·재전달/10분 스누즈/매일·매주 반복; 전체1,270 PASS·최종 전용69 PASS |
| [T11](docs/task_done/T11.md) | 유료 기능 선택과 데이터·비용 설계 | 미배정 · 공통 서비스 담당 | DONE | T05; 정책 설계 완료, 실제 연동·기술 검증은 T12 |
| [T12](docs/tasks/T12.md) | AI 연결과 사용량 기반 | 미배정 · 공통 서비스 담당 | REVIEW | T11 DONE; T12 129 PASS·전체 1,187 PASS·정상 실API 3건+취소/유실 2건 검증·$0.008 예약 보존; 사업단 청구/계정 보관 대조 남음 |
| [T10](docs/task_done/T10.md) | M1 통합 품질과 사용자 검토 | 미배정 · 통합 담당 | CLOSED | T08·T09·T17·T18·T23·T26·T30 (미완료 상태 보존) |
| [T31](docs/tasks/T31.md) | 공동개발 로드맵 통합 검증 | 미배정 · 통합 담당 | TODO | T22 및 로드맵 해당 기능 카드 완료; T10 로컬 통합 포함 |
| [T19](docs/tasks/T19.md) | 녹음 자료 근거형 질의응답 | 미배정 · 후속 기능 | TODO | T13; 현재 로드맵의 같이보기와 별개 |
| [T16](docs/tasks/T16.md) | 외부 연결·제안·고급 기능 세분화 | 미배정 | TODO | 후속 선택 시; 일정 등록 자동화는 T24로 분리 |

## 분할·병합 규칙
- T17의 일정 기반은 T23, 스티커 메모는 T30으로 이관. T32는 세 기능과 T24가 공유하는 로컬 저장 계약만 담당한다.
- T18의 타이머는 T26으로, T15의 날씨는 T25로 이관했다. 기존 안전·검증 조건을 각 카드에 보존한다.
- T28 영상 같이보기와 T19 자료 Q&A는 별개다. T19·T16·예약 OS 동작은 후속 선택 범위다.
- T10은 기존 로컬 기능 통합, T31은 전체 공동개발 로드맵 통합이다. 공통 기반의 미배정은 임의 담당으로 채우지 않는다.
- 매 작업은 사용자 문제 → 입출력 → 화면 흐름 → 규칙/예외 → 연출 → 구현 카드 순서로 합의 후 구현한다.
- 기능별 브랜치·폴더와 공통 파일 단일 통합을 제안한다. 폴더/프로젝트를 실제 이동하거나 브랜치/PR을 생성한 상태가 아니다.
- 각 카드에 변경·명령/결과·환경·미검증·다음 행동을 기록하고 통합 시 TASKS/STATUS를 맞춘다. 사용자 직접 검토는 요청으로 생략하며, 필수 기술 검증이 남으면 REVIEW다.
- 현재 체크아웃의 작업 문서는 Git 추적 중이다. 기존 지침의 Git 제외 설명과 불일치를 기록하며 이번에 추적 정책을 바꾸지 않는다.

T34 후속(2026-10-19): 공지 본문 자동 추출과 시험·과제 후보 일괄 등록 추가. Windows 런타임 확인 전 REVIEW 유지.

T34 합의 후속: 텍스트 전용·시험/과제 펼친 카드·시작일/마감일의 월 달력 기간 막대. Windows UI 검증 전 REVIEW.

T34 기간 막대 후속: 월 달력 기본선 맨 아래, 겹침 위쪽 추가 및 다른 색. 실제 Windows 화면 재검증 전 REVIEW.
