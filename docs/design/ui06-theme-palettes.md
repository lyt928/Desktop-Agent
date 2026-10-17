# UI06 · 원본 8팔레트와 시안 색상 역할

확인: 2026-10-17. 출처: [dopely.colors의 겨울 팔레트 게시물](https://www.instagram.com/p/DduJMHojbB4/). 표지 다음 원본 01~08 이미지를 직접 열어 40개 HEX 표기를 대조했다. 아래 한국어 테마 이름은 이 시안에서 붙인 이름이며 원본 색 이름은 별도로 보존한다. 사진/원본 디자인 이미지는 제품 에셋으로 복제하지 않는다.

| 번호 | 시안 테마 | 원본 색 1 | 원본 색 2 | 원본 색 3 | 원본 색 4 | 원본 색 5 |
|---|---|---|---|---|---|---|
| 01 | 프로스트 네이비 | Frost Navy `#071629` | Deep Winter Blue `#17345C` | Icy Steel `#9DB7D5` | Frost Mist `#EAF4FF` | Snow White `#FFFFFF` |
| 02 | 스노 파인 | Pine Shadow `#12372A` | Evergreen `#2F6B4F` | Snow Sage `#BFD8C2` | Pine Mist `#F3FAF4` | Dark Wood `#3A2B22` |
| 03 | 윈터 라벤더 | Night Violet `#2B2540` | Winter Lavender `#7C6BAE` | Ice Lilac `#CFC8F8` | Pale Violet `#F1EEFF` | Snow White `#FFFFFF` |
| 04 | 노르딕 우드 | Nordic Charcoal `#1F2933` | Fjord Gray `#6B7280` | Cloud Gray `#D1D5DB` | Snow Cream `#F7F7F2` | Warm Wood `#A68A64` |
| 05 | 크랜베리 | Deep Cranberry `#7F1D1D` | Winter Berry `#BE3A3A` | Berry Snow `#F4D6D6` | Warm Snow `#FFF8F2` | Dark Cocoa `#2A1C1C` |
| 06 | 오로라 시안 | Arctic Night `#020617` | Deep Teal `#0F766E` | Ice Cyan `#67E8F9` | Frozen Blue `#E0F2FE` | Frost White `#F8FAFC` |
| 07 | 캐시미어 | Cashmere Brown `#332821` | Warm Taupe `#8C7562` | Soft Cashmere `#D8C5AD` | Cream Knit `#F8EFE3` | Clean White `#FFFFFF` |
| 08 | 미드나이트 골드 | Midnight Black `#050816` | Deep Navy `#111B3A` | Antique Gold `#C9A84A` | Pale Gold `#E7D39B` | Soft Ivory `#F8F3E6` |

## 역할과 파생값

기본 재질은 86% 불투명도의 짙은 반투명 패널/26px 블러다. 5개 원색은 견본에 그대로 표시한다. 실제 역할은 배경/보조면/본문/보조글자/강조로 배정하고, 테두리·호버·선택·포커스·버튼 글자를 파생한다. 작은 글자와 경계가 보이도록 일부 파생색은 원색보다 밝다. 팔레트의 색을 고정 순번만으로 역할에 넣지 않는다. 오류색은 공통 `#FFB4AC`이며 오류 문구/재시도를 함께 표시한다.

| 테마 | 패널 기본 RGB | 본문 | 강조 면 | 강조 글자/포커스 | 보조 글자 | 최소 글자 대비 | 최소 조작 대비 |
|---|---|---|---|---|---|---|---|
| 프로스트 네이비 | `rgba(7,22,41,0.86)` | `#FFFFFF` | `#9DB7D5` | `#b3c7de` | `#cdd0d4` | 5.11:1 | 3.75:1 |
| 스노 파인 | `rgba(18,55,42,0.86)` | `#F3FAF4` | `#BFD8C2` | `#d4e6d6` | `#d9e4dd` | 4.75:1 | 3.34:1 |
| 윈터 라벤더 | `rgba(43,37,64,0.86)` | `#FFFFFF` | `#CFC8F8` | `#ddd8fa` | `#dddbe0` | 4.85:1 | 3.44:1 |
| 노르딕 우드 | `rgba(31,41,51,0.86)` | `#F7F7F2` | `#c3b197` | `#e0d8c9` | `#d8d9d7` | 4.82:1 | 3.39:1 |
| 크랜베리 | `rgba(66,28,28,0.86)` | `#FFF8F2` | `#F4D6D6` | `#F4D6D6` | `#e0d4cf` | 4.81:1 | 3.38:1 |
| 오로라 시안 | `rgba(2,6,23,0.86)` | `#F8FAFC` | `#67E8F9` | `#67E8F9` | `#c7c9ce` | 5.22:1 | 4.00:1 |
| 캐시미어 | `rgba(51,40,33,0.86)` | `#FFFFFF` | `#D8C5AD` | `#e7dccd` | `#dedddc` | 4.82:1 | 3.43:1 |
| 미드나이트 골드 | `rgba(5,8,22,0.86)` | `#F8F3E6` | `#C9A84A` | `#d0b360` | `#c7c4bc` | 5.10:1 | 3.80:1 |

초기값은 현재 청록 분위기와 가까운 **오로라 시안(06)**이다. 실제 선택은 페이지 메모리에만 적용하며 새로고침/합성 자료 초기화에서 이 값으로 돌아간다. 실제 앱 연결·영속 설정 저장은 제외다.

대비 검사는 [W3C 글자 대비](https://www.w3.org/WAI/WCAG22/Understanding/contrast-minimum.html)의 일반 글자 4.5:1과 [비문자 대비](https://www.w3.org/WAI/WCAG22/Understanding/non-text-contrast.html)의 조작/포커스 3:1을 기준으로 했다. 검정/흰색 및 미리보기 배경 6색에 대한 sRGB 알파 합성과 sheen/hover/selected/field/solid/button 역할을 계산했다. 정의한 역할의 검사이며 전체 접근성 감사나 실제 Windows 배경 합성/임의 OS 배경·고대비·혼합 DPI 검증으로 표현하지 않는다. 브라우저의 기본 날짜 선택 팝업은 별도다.

## 출처 대조 정보

- 01: 게시물 이미지 2, `825325409_18121092640929994_5518855645706002559_n.jpg`.
- 02: 게시물 이미지 3, `825325952_18121092664929994_1801618154558513918_n.jpg`.
- 03: 게시물 이미지 4, `825325497_18121092694929994_8319466099837639468_n.jpg`.
- 04: 게시물 이미지 5, `825325543_18121092718929994_6913911423552825103_n.jpg`.
- 05: 게시물 이미지 6, `825325300_18121092736929994_8277043078347015745_n.jpg`.
- 06: 게시물 이미지 7, `825325330_18121092757929994_5241485244527335358_n.jpg`.
- 07: 게시물 이미지 8, `825325231_18121092793929994_3443902441193140478_n.jpg`.
- 08: 게시물 이미지 9, `825325190_18121092811929994_6461077672266838489_n.jpg`.

원본과 파생값의 실행 원본: [themes.js](ui06-prototype/themes.js). 수치 증거: [theme-contrast.json](../../.impeccable/review/ui06/theme-contrast.json).
