# Personal Genome Agent — G02 VCF 검사·SQLite 저장

다른 개발자·챗봇의 작업 재개는 [공유 인수인계](../../report/README.md)를 먼저 읽으세요. 최신 미구현 범위와 알려진 문제, 데이터 원본 위치가 정리되어 있습니다.

Python 3.11 이상, 표준 라이브러리만 사용하는 독립 모듈입니다. LLM, 외부 API, 네트워크 호출 및 진단 기능이 없습니다. 실제 개인 데이터 대신 합성 VCF만 포함합니다.

## 실행

저장소 루트에서 PowerShell:

```powershell
cd modules/genome_agent
py -3.11 -m genome_agent sample_data/synthetic.vcf
py -3.11 -m genome_agent sample_data/invalid.vcf
py -3.11 -m unittest discover -s tests -v
```

정상 예제는 4개 레코드, 5개 ALT, SNV 4개·indel 1개를 반환합니다. 잘못된 예제는 stderr의 JSON 오류와 종료 코드 2를 반환합니다. 성공 시 stdout에 단일 JSON, 종료 코드 0입니다. `--preview-limit 0`으로 개별 변이 미리보기를 제외할 수 있습니다. 성공 결과를 반환하기 전에 마지막 행까지 검증합니다. 이 검사 명령은 파일이나 분석 결과를 자동 저장하지 않습니다. 별도의 database import 명령으로 저장합니다.

## 현재 지원 범위

- 탭 구분 VCF 4.2/4.3, `.vcf` 및 순차 압축 읽기 `.vcf.gz`.
- 1-based 양수 POS, SNV/indel/MNV 및 `*`, ALT 없는 레코드.
- 여러 샘플과 여러 ALT를 원형 그대로 보존. GT 인덱스는 원래 ALT 순서를 참조합니다.
- phased/unphased, haploid/polyploid, 전체/부분 결측, GT 없는 샘플.
- `PASS`, 미평가 `.`, 실패 필터를 구분. 필터 실패도 삭제하지 않습니다.
- 메타데이터에 명시된 GRCh37/hg19·GRCh38/hg38 식별. 추정 좌표나 rsID로 build를 결정하지 않으며, 없으면 null과 경고를 반환합니다. 헤더의 선언을 읽는 것이며 참조 FASTA 일치 검증은 아닙니다.
- `total_records`는 ALT 없는 행을 포함합니다. `variant_records`는 ALT 있는 행, `alternate_alleles`는 ALT 개수이며, 개인이 실제 보유한 변이 개수와 동일하지 않습니다. `0/0`을 보유 변이로 판단하지 않습니다.

전체 VCF 규격 검증기는 아닙니다. INFO/FORMAT 선언의 Number/Type, 정렬·중복 위치, contig 길이, REF-FASTA 일치 검증은 아직 수행하지 않습니다. 구조변이·symbolic ALT·gVCF·breakend·telomeric POS·BCF·다른 VCF 버전은 명시적 오류로 거부합니다. indel 정규화·left alignment·liftover는 없습니다. 주석 단계 전에 참조 유전체와 정규화 정책, pysam/cyvcf2 등 전체 백엔드를 도입해야 합니다.

범위 기준: [공식 VCF 4.3 명세](https://samtools.github.io/hts-specs/VCFv4.3.pdf). 4.3은 최신 버전이 아니며, 이 모듈의 지원 범위를 의도적으로 제한했습니다.

## 팀 앱과의 경계

기존 `src/DesktopAgent`는 .NET 10 WPF 캐릭터 앱이며 아직 Skill 실행 인터페이스가 없습니다. 이 폴더는 별도의 Python 실행 단위로, WPF 프로젝트나 기본 화면은 변경하지 않습니다.

Python 호출: `from genome_agent import inspect_vcf` 후 `inspect_vcf(path, preview_limit=20)`.
입력 검증 오류는 `VCFError`, 파일 접근 오류는 `OSError`로 호출자에게 전달됩니다.

향후 WPF는 사용자 선택 파일을 인수로 전달하고 백그라운드에서 Python 프로세스를 실행한 뒤 종료 코드와 `schema_version=1.0` JSON을 읽을 수 있습니다. 실제 연결은 미구현입니다. 셸 명령 문자열 대신 ProcessStartInfo.ArgumentList를 사용하고, UI 스레드 밖에서 실행·취소 및 stderr 처리를 구현해야 합니다. 경로나 genotype이 담긴 JSON을 공개 로그에 남기지 않습니다.

## 다음 단계

G02 SQLite 저장과 분석 실행 기록은 완료됐습니다. G03 전처리는 지원 범위 내 완료됐고, 다음은 공식 참조 확보 및 ClinVar 로컬 스냅샷·build/allele 기반 매칭, 근거와 중요도 분류, deterministic conflict 및 history, 결과 인터페이스 순서로 구현합니다. 현재 ClinVar 매칭·Pathogenic/VUS 분류·질환 정보는 전혀 생성하지 않습니다. 임상적 합성 사례와 업데이트 테스트는 해당 분석 단계에서 추가합니다.

개인 VCF/압축 파일/DB는 Git에서 제외합니다. 공개·합성 파일도 검토 후 정확한 파일명만 허용합니다. SQLite 기본 DB는 저장소 밖의 로컬 앱 데이터에 저장합니다. 이번 테스트는 임시 DB만 사용했습니다.

## SQLite 저장·조회

```powershell
py -3.11 -m genome_agent.database import sample_data/synthetic.vcf
py -3.11 -m genome_agent.database runs
py -3.11 -m genome_agent.database show RUN_ID
py -3.11 -m genome_agent.database variants RUN_ID --limit 20
```

각 명령의 `--db PATH`로 파일 위치를 선택할 수 있습니다. 기본값은 `%LOCALAPPDATA%/DesktopAgent/Genome/genome.sqlite3`. 샘플별 GT와 ALT 순서, raw header/record를 보존합니다. 같은 입력은 새 run_id로 저장하며 실패/취소는 부분 변이를 rollback합니다. 강제 종료 시 RUNNING 및 임시 snapshot이 남을 수 있습니다. [상세 저장 계약과 테스트](../../report/10_SQLITE_STORAGE.md)를 참고하세요.

## 전처리

`py -3.11 -m genome_agent.preprocessing RUN_ID --db DB_PATH`로 참조 없이 차단 사유를 확인할 수 있습니다. 참조 FASTA·build·SHA-256을 명시하면 지원 allele의 REF 확인과 정규화 키를 반환합니다. [실행 방법·지원 범위](../../report/11_PREPROCESSING.md). 실제 사람 참조는 미확보이며 annotation은 다음 단계입니다.
