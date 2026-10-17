---
name: Desktop Agent · 짙은 유리와 탄성
description: UI06 할 일·설정 코드 시안에서 추출한 새 공통 UI 기준
colors:
  primary: "#67E8F9"
  on-primary: "#020617"
  text: "#F8FAFC"
  muted: "#c7c9ce"
  quiet: "#b3b6bc"
  surface: "rgba(2,6,23,0.86)"
  solid: "#041321"
  field: "rgba(10,14,31,0.7)"
  edge: "rgba(248,250,252,0.15)"
  rule: "rgba(248,250,252,0.1)"
  danger: "#ffb4ac"
typography:
  title:
    fontFamily: "Pretendard Variable, Malgun Gothic, Segoe UI, sans-serif"
    fontSize: "21px"
    fontWeight: 650
    letterSpacing: "-0.025em"
    lineHeight: 1.25
  body:
    fontFamily: "Pretendard Variable, Malgun Gothic, Segoe UI, sans-serif"
    fontSize: "15px"
    fontWeight: 450
    lineHeight: 1.6
  label:
    fontSize: "14px"
    fontWeight: 500
  control:
    fontSize: "13px"
    fontWeight: 500
  hint:
    fontSize: "12px"
    fontWeight: 400
    lineHeight: 1.7
rounded:
  window: "23px"
  dialog: "20px"
  field: "13px"
  control: "10px"
spacing:
  xs: "4px"
  sm: "8px"
  md: "12px"
  lg: "16px"
  window-inset: "24px"
components:
  button-primary:
    backgroundColor: "{colors.primary}"
    textColor: "{colors.on-primary}"
    rounded: "{rounded.control}"
    typography: "{typography.control}"
    padding: "10px 15px"
  input:
    backgroundColor: "{colors.field}"
    textColor: "{colors.text}"
    rounded: "{rounded.field}"
  window:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.text}"
    rounded: "{rounded.window}"
---

# Design System: Desktop Agent

## Overview

**Creative North Star: "짙은 유리와 탄성"**

사용자가 2026-10-15 제공한 위젯 참고와 직접 선택한 ‘짙은 반투명·은은한 블러’, ‘쫀득한 확대·눌림·탄성 복귀’를 기준으로 한다. 실제 바탕화면 옆에 놓일 도구가 같은 표면·글자 위계·상태·움직임으로 읽히게 한다.

**적용 상태:** 이 문서는 [UI06 코드 시안](docs/design/ui06-prototype/index.html)에서 구현·확인한 규칙을 기록한다. 운영 앱의 전체 UI가 이 기준으로 전환된 상태는 아니다. 기존 창과의 차이는 후속 적용 대상이며, 기능·저장 계약이나 Windows/WPF + WebView2 구조를 변경하는 권한을 뜻하지 않는다.

**Key Characteristics:**
- 짙고 차가운 반투명 작업면과 은은한 배경 블러.
- 흰 본문·청록색 조작/현재 상태·절제된 경계.
- 같은 탄성으로 반응하는 창·버튼·토글·체크.
- 흰 도트 오리의 기존 정체성과 실제 기능의 의미 보존.

## Colors

테마별 강조색은 주요 조작과 선택/활성 상태에 사용한다. 실패는 따뜻한 위험색과 설명 텍스트를 함께 사용한다. 색만으로 저장/실패를 구별하지 않는다. 배경이 비치는 표면이므로 최종 합성 결과에서 대비를 확인한다. 밝기 전환과 실제 Windows 배경에서의 검증은 구분한다.

8개 테마의 원색/역할/파생색/대비는 [팔레트 표](docs/design/ui06-theme-palettes.md)를 따른다. 기본값은 오로라 시안이다. 설정의 이름/5색 견본/radio로 즉시 시안 전체에 적용하고 체크·이름·초점으로 현재 선택을 표시한다. 새로고침하면 초기값으로 돌아가며 실제 앱 저장은 하지 않는다. 글자/포커스/호버도 같은 역할 토큰을 사용하고 미리보기 배경의 밝기는 테마와 분리한다.

## Typography

2026-10-17 사용자 선택으로 Pretendard Variable v1.3.9를 사용한다. 한국어·영문·숫자를 한 계열로 묶고, 기능창 제목 21px/650, 목록 본문 15px/450, 설정 라벨 14px/500, 조작 13px/500~600, 기능성 안내/상태 12px/400으로 구분한다. 목록 본문 행간은 1.6, 안내는 1.5~1.7이며 380px 이하의 목록 본문은 14px로 조정한다. 앱의 작은 도구창 밀도에 맞춘 값으로 일반 웹 문서의 본문 규칙과 구분한다. 영문 대문자·등폭 글꼴을 장식으로 사용하지 않는다. 긴 항목은 줄바꿈하며 전체 내용은 데이터에서 보존한다.

폰트는 로컬 WOFF2 1개(2,057,688 bytes)로 포함하고 `font-display:swap`과 시스템 대체 글꼴을 둔다. 최초 지니 연출은 글꼴 준비 뒤에 시작하되 먼저 조작한 사용자의 입력을 덮어쓰지 않는다. 저작권 고지/OFL 1.1은 `docs/design/ui06-prototype/assets/fonts/LICENSE-Pretendard.txt`에 원문으로 포함한다. 앱 내 포함·상업 배포가 허용되며, 실제 WPF 적용 시의 글꼴 형식/배포 검증은 별도다. [폰트 출처](docs/design/ui06-prototype/assets/fonts/README.md).

## Layout

제목과 닫기는 같은 헤더, 목록/설정은 스크롤되는 본문, 입력/주 조작/현재 상태는 하단에 둔다. 기능별 내용 구조를 유지한다. 두 창의 나란한 배치는 시안의 비교용 구성이며 새 앱 시작 화면이 아니다. 코드 시안은 760px 이하에서 한 화면씩 전환하고, 아주 좁은 창에서는 바깥 여백을 줄인다.

## Elevation & Depth

실제 CSS backdrop-filter의 정적 블러와 어두운 반투명 면을 함께 사용한다. 얇은 경계가 표면을 나누며, 중립적인 아래쪽 그림자가 창의 높이를 만든다. 그림자·블러 값은 `.impeccable/design.json`에 기록한다. 실제 Windows 바탕화면의 재질 구현과 OS 투명 효과/고대비 대체는 앱 통합 단계에서 별도로 검증한다.

## Shapes

창·대화상자는 같은 부드러운 모서리 계열, 입력은 작게 둥근 작업 영역, 버튼은 그보다 작은 조작 영역으로 구분한다. 스위치 손잡이와 도크의 동작 점은 원형이다. 픽셀 오리를 벡터나 새 캐릭터로 대체하지 않는다.

## Components

### Windows

같은 헤더·제목 아이콘·닫기·본문 스크롤·하단 상태 구조를 공유한다. 열림은 도크 아이콘에서 위쪽이 먼저 넓어지고 아래쪽은 좁은 목으로 이어지다가 창으로 풀리는 지니 효과(700ms)다. 숨김은 같은 곡선을 거꾸로 지나 아이콘으로 수납한다(520ms). 테두리와 내용 모두 28개 가로 조각의 원근 변환으로 휘며, 최종 창과 아이콘의 실제 좌표를 사용한다. 연출용 복제물은 비상호작용/접근성 숨김/ID 제거 상태이며 완료·중단 때 제거한다. 실제 창은 열림 중 접근성 구조를 유지하고 연출 후 원래 조작 상태로 돌아온다. 재열기는 현재 진행 위치에서 이어지고 마지막 입력이 우선한다. 화면 크기/스크롤/문서 숨김·축소 모션 변경은 연출을 정리한다. 실제 WPF 창 사이의 좌표/DPI 통합은 후속 범위다.

### Buttons and inputs

주 조작은 청록 면, 보조 조작은 낮은 대비의 표면, 아이콘 조작은 투명 면을 사용한다. 호버의 작은 확대·눌림·탄성 복귀와 선명한 포커스 링을 공유한다. 입력창은 이름을 연결하고, 저장 실패 시 입력과 원래 항목을 유지하며 재시도를 제공한다.

### Lists and navigation

기존 목록/보관함/휴지통 구분을 유지한다. 작업 메뉴는 방향키·Escape로 조작하고 닫을 때 원래 항목으로 포커스를 돌린다. 팝업 적용·취소도 같은 복원 규칙을 사용한다. 실제 처리 성공 전 완료 체크를 바꾸지 않는다.

### Switches and motion

스위치는 이름과 현재 켜짐 상태를 노출하며 손잡이가 탄성 있게 이동한다. 창 열림·항목 순차 등장·체크·토글이 같은 리듬을 사용한다. 사용자/OS 움직임 줄이기에서는 위치/크기 애니메이션을 즉시 종료하고 현재 상태와 포커스는 유지한다. 구체적인 감속/시간은 sidecar의 실제 구현 값을 따른다.

## Do's and Don'ts

### Do:
- **Do** 같은 재질·헤더·조작·상태·모션 규칙을 여러 기능에 적용한다.
- **Do** 실제 처리 성공과 시안/진행/실패의 의미를 구분한다.
- **Do** 사용자 입력과 포커스를 보존하고 긴 한국어·좁은 창을 확인한다.
- **Do** 탄성의 생동감을 유지하며 움직임 줄이기의 즉시 상태 피드백도 제공한다.

### Don't:
- **Don't** 시안의 배경과 두 창의 비교 구성을 앱의 시작 대시보드로 옮기지 않는다.
- **Don't** 참고 이미지의 음악·CPU 등 미구현 위젯을 현재 제공 기능처럼 추가하지 않는다.
- **Don't** 코드 시안 검증을 Windows 배경 재질·운영 저장·전체 앱 통합 검증으로 표현하지 않는다.
