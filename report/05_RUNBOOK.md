# 실행·검증·공유 절차

## 이 PC에서 시작

PowerShell:

```powershell
cd C:\Users\leej1\Documents\GitHub\Desktop-Agent
git status --short --branch
cd modules\genome_agent
py -3.11 -m genome_agent sample_data/synthetic.vcf
py -3.11 -m unittest discover -s tests -v
py -3.11 scripts/manage_public_data.py verify
```

다른 PC에서는 첫 경로를 실제 clone 위치로 바꿉니다. Python 3.11이 현재 검증 환경이며 명세상 3.11+입니다. 다른 Python 버전의 테스트는 별도로 확인합니다. 외부 Python 패키지를 설치할 필요는 없습니다. requirements.txt는 현재 주석뿐입니다.

정상 샘플 기대값: total_records 4, variant_records 4, alternate_alleles 5, PASS 2, unfiltered 1, failed filter 1, SNV 4, indel 1. `--preview-limit 0`이어도 파일 검사는 끝까지 수행합니다.

```powershell
py -3.11 -m genome_agent sample_data/invalid.vcf
$LASTEXITCODE
```

잘못된 POS의 stderr JSON과 종료 코드 2가 정상 동작입니다. 기존 손상 deflate 예외도 G01-FIX로 해결됐습니다. [해결 이슈](06_DECISIONS_AND_RISKS.md)를 참고하세요.

## Python import가 안 될 때

현재 패키지는 pip 설치용 pyproject.toml/setup.py가 없습니다. `modules/genome_agent`에서 실행하거나 Python 검색 경로에 해당 디렉터리를 명시해야 합니다. 저장소 루트에서 곧바로 `python -m genome_agent`가 된다고 가정하지 않습니다.

## 데이터가 없는 새 clone

```powershell
cd modules\genome_agent
py -3.11 scripts/manage_public_data.py fetch
py -3.11 scripts/manage_public_data.py verify
```

약 532MB의 다운로드와 별도 여유 공간, 네트워크가 필요합니다. 기존 파일은 검증만 합니다. ClinGen 동적 URL은 나중에 내용이 달라질 수 있으므로 이전 실행과 정확히 같은 데이터라고 보장하지 않습니다. [데이터 관리](03_DATA_GUIDE.md)에 따라 버전을 구분합니다. VCF header 버전 숫자만 고쳐 파서에 넣지 마세요.

## WPF 앱은 별도 실행 단위

저장소 루트에서 `./scripts/dev.ps1 build`, `./scripts/dev.ps1 run`, `./scripts/dev.ps1 test`. SDK 10.0.401과 Windows 환경이 필요합니다. 정확한 설치·기존 smoke test 범위는 [팀 README](../README.md)를 확인하세요. Genome 인수인계 작업에서는 WPF 빌드/실제 UI 검증을 수행하지 않았습니다. WPF 실행으로 Genome 기능이 보이지 않는 것은 현재 미연결 상태와 일치합니다.

## Git 상태와 공유

기준 HEAD는 `e0af8cd8b9b543040e483cb2b8e1054619124c6b`, 현재 브랜치는 `wan`입니다. 로컬에 저장된 origin/main과 wan은 같은 커밋입니다. **원격 fetch를 수행한 최신 상태 보장은 아닙니다.** 최초 Genome 구현 이후 `.gitignore` 수정과 `modules/`, 이번 `report/` 추가는 아직 커밋하지 않았습니다.

이전 git add/commit은 `.git/index.lock: Permission denied`로 실패했습니다. G02 마무리에서 git add를 재시도했으나 같은 index.lock 권한 오류로 실패했습니다. 커밋·push는 미완료입니다. 코드 파일 쓰기 성공과 Git 내부 메타데이터 쓰기 권한은 다를 수 있습니다.

팀원이 GitHub에서 볼 수 있게 하려면 GitHub Desktop에서:

1. Current repository가 Desktop-Agent, Current branch가 **wan**인지 확인합니다.
2. 변경 목록에서 Genome 모듈·report·`.gitignore`를 검토합니다. 개인 파일·DB·532MB 원본이 포함되지 않는지 확인합니다.
3. 구현/데이터 관리/문서를 적절한 기능 단위로 커밋합니다.
4. `Push origin`으로 wan에 올립니다. **main/develop 병합은 별도 승인 없는 상태입니다.**

`TASKS.md`, `docs/STATUS.md`, `docs/tasks/`는 의도적으로 Git에서 제외된 로컬 기록입니다. 공유하려고 강제로 추가하지 않습니다. 핵심 인계 정보는 report에 있습니다. main 업데이트를 가져오려면 먼저 현재 변경을 안전하게 커밋하고 fetch 후 wan에 병합하는 흐름을 검토하며, 미커밋 파일을 reset/clean으로 지우지 않습니다.

## 다른 사람·챗봇에게 무엇을 전달할까

- 같은 PC의 개발 도구: 저장소를 작업 폴더로 열고 [07_HANDOFF.md](07_HANDOFF.md)의 재개 프롬프트를 사용합니다.
- GitHub 접근이 있는 팀원: 커밋·push 후 **wan의 report/README.md**와 모듈을 보도록 전달합니다. 원본 공개 데이터는 별도 fetch 필요.
- 저장소 접근이 없는 챗봇: report 폴더 또는 종합 문서를 첨부하고, 코드 작업까지 맡길 때에는 Genome 모듈 소스도 첨부합니다. 링크만으로 비공개 저장소를 읽을 수 있다고 가정하지 않습니다.
- 정확히 같은 ClinGen 스냅샷을 재현할 팀원: 허용된 전달 방법으로 공개 원본과 영수증을 함께 전달하고 해시를 검증합니다. 개인 유전체는 섞지 않습니다.

원본 데이터를 Git 제외했다는 사실은 백업을 뜻하지 않습니다. 필요한 원본·영수증은 사용자가 관리하는 적절한 백업 위치에 따로 보관해야 합니다. 이번 작업은 외부 업로드·자동 백업·예약 실행을 만들지 않았습니다.

## 새 저장·조회 명령

`py -3.11 -m genome_agent.database import sample_data/synthetic.vcf`로 저장하고 `runs`, `show RUN_ID`, `variants RUN_ID`로 조회합니다. `--db`로 DB 경로를 선택할 수 있습니다. 상세 예제·오류·취소·임시 파일 정책은 [10_SQLITE_STORAGE.md](10_SQLITE_STORAGE.md)에 있습니다.
