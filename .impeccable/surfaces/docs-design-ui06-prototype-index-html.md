---
version: 1
slug: "docs-design-ui06-prototype-index-html"
primary_target: "docs/design/ui06-prototype/index.html"
related_targets: ["docs/design/ui06-prototype/styles.css","docs/design/ui06-prototype/app.js"]
---

# UI06 · 할 일과 설정 코드 시안

Mode: Operate. Windows 앱의 두 기능창을 합성 자료로 비교하는 독립 브라우저 시안. 실제 앱/운영 저장/OS 동작과 연결하지 않는다. 기존 흰 오리와 기능 의미를 보존한다.

## Direction contract

THESIS: 같은 재질·정렬·조작 반응을 가진 두 도구창으로, 기능마다 달라지던 UI를 하나의 제품으로 읽게 한다.

OWN-WORLD: 사용자 참고의 짙은 청회색 반투명 면, 은은한 배경 블러, 흰 본문, 청록 강조. 같은 둥근 경계·얇은 선·한국어 시스템 UI 글꼴·컨트롤 크기를 공유한다.

STORY: 할 일을 추가하고 기한을 고치며 저장 성공/실패를 확인한다. 설정에서는 기존 두 토글과 기능 준비 상태를 읽는다. 메모리의 합성 시안임을 화면 밖 안내에 명시한다.

FIRST VIEWPORT: 두 기능창을 나란히 배치한다. 할 일은 헤더/탭/목록/하단 입력, 설정은 헤더/기존 설정 행/기능 준비 상태/하단 종료다. 좁은 화면은 한 창씩 전환한다. 주 조작은 할 일 추가다.

FORM: 사용자 이미지와 2026-10-15 재질/모션 선택이 기존 후보 배정을 대체한다. 기존 seed 44eec76e, user-pinned reference. 코드 우선. Signature: 사용자 확인한 지니 효과. 아이콘에서 창의 위쪽이 먼저 넓어지고 아래쪽은 좁은 목으로 이어지며 내용/가장자리가 곡선으로 풀린다(700ms). 숨김은 같은 경로를 역방향 수납한다(520ms). 실제 좌표/28개 원근 조각으로 표현하고 완료 뒤 원래 창을 표시한다. 조작들의 눌림/복귀 리듬·체크·토글·축소 모션은 유지한다. 시안 도구의 천천히 보기는 연출 확인용이다.

FINISH: unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance

증거 범위: 코드 시안의 화면과 동작, 실제 Windows 배경 재질/운영 저장/전체 앱 통합의 증거는 아니다. 남은 결정: 전체 앱에 적용할 후속 범위.

TYPE · 2026-10-17 사용자 선택: Pretendard Variable v1.3.9를 로컬 포함한다. 기능창 제목 21px/650, 목록 본문 15px/450, 설정 라벨 14px/500, 조작 13px/500~600, 메타/상태 12px/400. 긴 한국어/영문/숫자의 줄바꿈과 스크롤, 작은 화면의 입력/닫기/포커스를 유지한다. 기존 색/재질/지니 연출은 유지한다. 8개 팔레트 선택은 확정된 후속 방향이며 이번 폰트 구현에서 선택기를 추가하지 않는다.

COLOR · 2026-10-17 후속 1~3번 구현: 사용자 원본의8팔레트/40색을 확인하고 설정의 이름/5색 견본/radio로 선택한다. 같은 짙은 유리 재질/86% 표면/26px 블러/Pretendard/지니를 유지하며 역할별 색만 바꾼다. 기본은 오로라 시안, 선택은 페이지 메모리만 사용한다. 창/입력/상태/팝업/도크에 즉시 반영하고 선택 체크·초점·상태문구를 유지한다. bright preview의 창 밖 안내는 어두운 글자로 별도 대비를 유지한다. 실제 메뉴 배치·앱 설정 저장은 바꾸지 않는다. 원본표/역할은 `docs/design/ui06-theme-palettes.md`.
