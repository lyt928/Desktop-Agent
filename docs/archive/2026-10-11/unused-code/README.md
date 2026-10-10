# 미사용 코드 보관 · CLEAN-01

현재 빌드에서 사용하지 않는 과거 코드입니다. 복사해 제품에 적용하지 마세요.

| 보관 파일 | 이전 위치 | 보관 이유 |
|---|---|---|
| [FeatureCatalog.cs](FeatureCatalog.cs) | 저장소 루트 `FeatureCatalog.cs` | 프로젝트 밖의 이전 메뉴 구현. 현재 구현에는 Todo·캘린더·녹음·채팅·펫 창고·타이머 등록이 추가되어 있음 |
| [MainWindow.cs](MainWindow.cs) | `src/DesktopAgent/MainWindow.cs` | 실행 생성/StartupUri 참조가 없는 날씨 모형 화면 |
| [MainWindow.xaml](MainWindow.xaml) | `src/DesktopAgent/MainWindow.xaml` | 위 모형 화면의 XAML |

이동 전후 SHA-256 동일. 현재 앱의 `Application.MainWindow`는 CharacterWindow를 가리키며 이 보관 클래스와 별개입니다. 복원 시 기존 경로 충돌과 현재 API/리소스 호환성을 먼저 확인합니다.

상세 범위와 검증은 [CLEAN-01](../../../task_done/CLEAN-01.md)을 참조하세요.
