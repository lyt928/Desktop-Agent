# Desktop Agent · Todo + 즉시 메모

이 압축 파일에는 팀 프로젝트에 합칠 기능 소스 4개와 연결 패치 2개만 있습니다. 실행 파일, SDK, 기존 프로젝트 전체 사본은 포함하지 않습니다. `Desktop-Agent-main` 원본은 이 파일을 만드는 동안 수정하지 않았습니다.

## 동작

- **Todo list**: 한 창에서 빈 줄에 바로 입력하면 새 줄이 생깁니다. 항목을 직접 수정·삭제하고 체크하면 취소선이 표시됩니다. 기한은 각 줄의 `기한` 버튼에서 설정합니다. 변경 내용은 `%LOCALAPPDATA%\DesktopAgent\todos.json`에 자동 저장됩니다. 기존 저장 형식을 읽습니다.
- **스티커 메모**: 메뉴에서 새 포스트잇 창을 열어 바로 입력·수정·지우기, 색상 변경, 이동·크기 조절, 항상 위 표시. 메모 자체는 저장하지 않으며 창을 닫거나 앱을 종료하면 사라집니다.
- **할 일로 옮기기**: 메모 내용을 줄바꿈까지 Todo에 저장합니다. 저장에 성공하면 메모 창을 닫고, 실패하면 메모를 그대로 둡니다. 빈 메모는 옮길 수 없습니다.
- 기존 버전의 `sticky-notes.json`은 읽거나 삭제하지 않습니다.

## 팀 프로젝트에 합치기

기준은 `Desktop-Agent-main`의 2026-09-29 코드와 .NET SDK 10.0.401입니다. 저장소 루트에서 먼저 두 패치가 적용 가능한지 확인하세요.

```powershell
git apply --check <압축을 푼 경로>\patches\FeatureCatalog.patch
git apply --check <압축을 푼 경로>\patches\MenuTests.patch
```

`src/DesktopAgent/Features/` 아래의 4개 `.cs` 파일을 압축 파일과 같은 상대 경로로 복사한 뒤 패치를 적용합니다.

```powershell
git apply <압축을 푼 경로>\patches\FeatureCatalog.patch
git apply <압축을 푼 경로>\patches\MenuTests.patch
./scripts/dev.ps1 test
```

`FeatureCatalog.patch`는 두 메뉴 항목의 실행 연결만 변경합니다. `MenuTests.patch`는 기존의 “준비 중” 기대값을 갱신하고 메모·Todo의 직접 입력, 체크 취소선, 자동 저장, 삭제, Todo 이동 검사를 추가합니다. 팀원이 메뉴나 테스트를 이미 수정했다면 패치를 강제로 적용하지 말고 충돌한 부분만 검토해 합쳐야 합니다.

## 검증

원본 프로젝트의 별도 복사본에 이 4개 소스와 2개 패치를 적용해 Release 빌드 경고 0개·오류 0개와 전체 스모크 테스트 통과를 확인했습니다. 검사는 격리된 임시 데이터 폴더를 사용했으며 사용자의 실제 자료를 사용하지 않았습니다.
