# 리소스 예측 자료 분석·FastTree 학습

기존 SQLite 기록을 읽기 전용으로 분석하는 개발용 도구입니다. 수집 앱·캐릭터를 실행하지 않습니다.
앱의 `MemoryForecastEngine.cs`와 측정 모델을 공유 소스로 컴파일하므로 비교 대상은 현재 앱의 실제 추세 예측입니다.
준비 자료를 이용한 FastTree 학습·평가와 명시적 모델 설치도 지원합니다. 분석/학습 명령은 앱 설정을 변경하지 않으며, `--install-change`만 앱의 AI 사용 설정을 켭니다.

## 실행

저장소 루트의 PowerShell에서:

```powershell
./scripts/analyze-resources.ps1
```

기본 입력은 `%LOCALAPPDATA%/DesktopAgent/resource-monitor.db`입니다.
결과는 `%TEMP%/DesktopAgent/ResourceAnalysis/날짜-고유번호/`에 새로 생성합니다.
실제 측정 결과는 로컬에 보관하고 저장소/OneDrive에 커밋하지 마세요. 임시 폴더는 OS 정리로 삭제될 수 있습니다.
보관하려면 동기화되지 않는 로컬 폴더를 명시하세요.

```powershell
./scripts/analyze-resources.ps1 -Database 'C:\data\measurements.db' -OutputDirectory 'C:\data\analysis-new'
```

기존 결과 폴더를 덮어쓰지 않습니다. DB가 없으면 만들지 않고 실패합니다.
원본은 `ReadOnly`, `query_only`, 지연 읽기 트랜잭션으로 조회합니다.
앱의 DB 초기화/보존 기간 정리는 호출하지 않습니다. 실행 중인 수집 앱의 이후 기록은 다음 분석에 반영됩니다.

## 결과

| 파일 | 용도 |
|---|---|
| `report.md` | 한국어 데이터 점검·예측 오차·남은 검증 보고서 |
| `report.json` | 분석 정책, 입력 필드 목록, 수치 결과 |
| `dataset.csv` | 모든 유효 입력/정답 쌍과 train/test/purged 구분 |
| `train.csv` | 향후 모델 학습에 사용할 행 |
| `test.csv` | 시간상 나중의 최종 평가용 행 |

CSV 시각은 UTC, 보고서 표시 시각은 한국 시간입니다. 단위는 GiB입니다.
`label_available_gib_5m`가 첫 예측 모델의 정답입니다. report.json의 `policy.featureColumns`만 입력에 사용하세요.
정답·정답 시각·정답 지연·baseline 열 등을 통째로 입력에 넣으면 미래 정보가 섞일 수 있습니다.

- 입력: 최근 5분(최소 4분·20개)의 현재값·평균·최소/최대·표준편차·변화율.
- 30초 초과 공백이나 전체 메모리 변경으로 구간을 나눕니다.
- 정답: 같은 구간에서 5분 이후 첫 표본, 지연 최대 15초. 정답을 찾지 못하면 행을 제외합니다.
- 시각별 위험 정답: 다음 5분 안에 관측된 최저 여유량이 `max(1GiB, 전체의 10%)` 이하인지.
- 마지막 20%의 유효 시점을 평가로 보관하며, 학습의 정답 시각이 평가의 입력 구간과 겹치는 행은 `purged`로 제외합니다.
- 전체 수치는 설명용입니다. 향후 모델 채택 판단에는 `testOnly`의 같은 자료를 사용하고, 평가 자료로 모델을 반복 튜닝하지 마세요.
- 시점별 위험 판정은 실제 알림 횟수와 다릅니다. 연속 3회/중복 억제/방해 금지/선행 시간 검증은 별도입니다.
- 위험 사례가 없으면 재현율은 `null`/미평가입니다. 0 오경보만으로 위험 예측이 검증되지는 않습니다.
- 미래에 실행할 앱이나 측정 사이의 순간적인 부족을 관측 기록만으로 확정할 수 없습니다.

## FastTree 첫 학습 실험

준비한 분석 폴더를 지정하면 기존 `train.csv`만 학습하고 `test.csv`로 성능을 비교합니다.
실행 중인 앱의 DB에서 자료를 다시 뽑지 않으므로 기존 기준 성능과 같은 자료로 비교할 수 있습니다.

```powershell
./scripts/analyze-resources.ps1 -Action train -DatasetDirectory 'C:\data\prepared-analysis'
```

`-OutputDirectory`를 생략하면 `%TEMP%/DesktopAgent/ResourceAnalysis/날짜-고유번호`에 저장합니다.
모델·예측 결과에 로컬 사용 기록이 포함되므로 결과 폴더는 OneDrive 저장소 밖에 두세요.
기존 폴더를 덮어쓰지 않고 원본 CSV/DB도 변경하지 않습니다.

| 파일 | 용도 |
|---|---|
| `model.zip` | 학습한 ML.NET 모델. 출력 `Score`는 GiB이며 사용 시 0~전체 메모리로 제한 |
| `report.md` | 한국어 비교 결과·해석·한계 |
| `experiment.json` | 고정 설정, 입력/모델 SHA-256, 평가 수치, 재로드 일치 확인 |
| `predictions.csv` | 평가 시점별 실제값·AI 예측·기존 두 기준선·오차 |

- 입력은 위 `policy.featureColumns`의 11개 특징만 사용합니다. 정답/미래 시각/기준선은 모델 입력에 넣지 않습니다.
- Microsoft.ML / Microsoft.ML.FastTree 5.0.0, seed20261020, 나무100, 잎8, 잎당 최소20행, 학습률0.05, 스레드1로 고정합니다.
- 학습 최소40행은 실행 조건이며 데이터 충분성/품질 보장은 아닙니다. 설정 탐색이나 평가 자료를 이용한 학습은 수행하지 않습니다.
- 모델 저장 후 다시 불러온 예측으로 평가합니다. MAE·RMSE가 **기존 추세와 현재값 유지 둘 다** 개선됐는지 보고합니다.
- 실제 부족 정답이 없으면 위험 재현율은 미평가입니다. 5분 뒤 수치 예측과 그 사이 발생한 부족 위험/실제 알림 품질은 구분합니다.
- 앱에는 자동 적용하지 않습니다. 이후 모델 변경 평가에는 새 기간 자료나 학습 구간 안의 시간순 검증이 필요합니다.

공식 근거: [FastTree 5.0.0](https://www.nuget.org/packages/Microsoft.ML.FastTree/5.0.0),
[모델 저장·불러오기](https://learn.microsoft.com/en-us/dotnet/machine-learning/how-to-guides/save-load-machine-learning-models-ml-net).

## 변화량 모델과 시간순 비교

기존 학습 폴더의 `train.csv` 안에서 직접 용량 예측 AI와 변화량 AI를 비교합니다.
`test.csv`는 읽거나 재평가하지 않습니다.

```powershell
./scripts/analyze-resources.ps1 -Action compare -DatasetDirectory 'C:\data\prepared-analysis'
```

새 수집 기록도 별도로 평가하려면 기존 준비 폴더와 현재 수집 DB를 함께 지정합니다.

```powershell
./scripts/analyze-resources.ps1 -Action compare -DatasetDirectory 'C:\data\prepared-analysis' -FutureDatabase "$env:LOCALAPPDATA\DesktopAgent\resource-monitor.db"
```

- 설정/입력11개는 첫 실험과 같고, 변화량 모델의 학습 정답만 `5분 뒤 용량 − 현재 용량`으로 바뀝니다.
- 기존 train의 앞40%/60%/80%를 학습 후보 구간으로 사용하고 바로 다음20%씩 검증합니다. 학습 정답이 검증 입력 이력과 겹치는 행은 제외합니다.
- 구간마다 최소40개 학습 행과20개 검증 행이 필요합니다. 검증 시점은 구간 간 중복하지 않으며, 이전 구간의 검증 기록은 시간상 과거가 된 이후 학습에 포함될 수 있습니다.
- 세 구간의 합산 MAE가 낮은 AI를 선호 모델로 고르고 동률이면 RMSE로 비교합니다. 기준선보다 우수한지와는 별개입니다. 설정 탐색은 없습니다.
- 이 선택을 `selection.json`에 고정한 뒤 새 DB를 읽기 전용으로 엽니다. 입력 이력 시작이 원본 분석의 `audit.lastUtc`보다 나중인 행만 새 평가에 사용합니다.
- 새 행30개 미만이면 자료 부족으로 미평가를 표시합니다. 각 최소량은 실행 조건이며 통계적 충분성을 보장하지 않습니다.
- 새 결과를 보고 선택을 바꾸지 않습니다. 같은 기간을 반복 평가해 새 최종 성능으로 제시하지 마세요. 새 기간 경계는 입력 폴더 기준이며 다른 실험의 평가 이력까지 추적하지 않습니다.

| 결과 파일 | 내용 |
|---|---|
| `report.md` / `chronological.json` | 구간별·합산 비교, 새 기간 평가/자료 부족, 설정·지표·해시 |
| `selection.json` | 새 DB를 읽기 전에 고정한 선호 모델/설정/검증 결과 |
| `available-model.zip` | 기존 train 전체로 학습한 직접 용량 예측 모델 |
| `change-model.zip` | 기존 train 전체로 학습한 변화량 모델 |
| `validation-predictions.csv` | 구간별 모델로 계산한 검증 예측 |
| `future-evaluation.csv` | DB 지정 시 저장하는 새 기간 특징/정답 스냅샷 |
| `future-predictions.csv` | 새 기간 예측. 미평가면 열 이름만 저장 |

**변화량 모델을 불러올 때는 `Score`를 현재 사용 가능 GiB에 더한 뒤 0~전체 메모리로 제한해야 합니다.**
두 모델 모두 저장/재로드 예측 일치를 확인하며 앱에는 자동 적용하지 않습니다.

## 앱의 실험용 AI 예측에 연결

모니터 창에서 **AI 모델 불러오기**를 누르고 비교 결과의 `change-model.zip`을 선택합니다.
같은 폴더의 `chronological.json`과 `selection.json`으로 해시·변화량 모델·11개 특징 계약을 확인합니다.
검증된 모델은 `%LOCALAPPDATA%/DesktopAgent/ResourceModels`로 복사되어 임시 결과 폴더가 정리되어도 유지됩니다.

개발 도구에서 명시적으로 설치할 수도 있습니다. 이 명령은 앱 모델 저장소와 AI 사용 설정을 변경합니다.

```powershell
./.tools/dotnet/dotnet.exe ./tools/DesktopAgent.ResourceAnalysis/bin/Release/net10.0/DesktopAgent.ResourceAnalysis.dll --install-change 'C:\data\comparison\change-model.zip'
```

- 설치 후 새 빌드의 앱을 실행하면 저장한 AI 사용 설정이 적용됩니다. 수집 켬/끔 설정은 별도로 유지됩니다.
- 화면에 `AI 예측(실험)`을 표시합니다. 과거5분의 동일 특징에서 변화량을 예측하고 현재 용량에 더해5분 뒤 용량을 계산합니다.
- 최소4분/20개 이력, 오래된 기록/공백/전체 메모리 변경을 먼저 확인하며 준비 중에는 예측값을 만들지 않습니다.
- 기존 경고 임계값과 연속3회 위험/안전 복귀/방해 금지 경로를 사용합니다. AI 경고에는 실험 표시가 포함됩니다.
- 모델을 읽거나 예측하지 못하면 `추세 예측(대체)`와 사유를 표시합니다. 모드 변경 때 이전 연속 위험 판정과 보류 알림을 초기화합니다.
- 모니터 창에서 **추세 예측 사용**으로 되돌리거나 **AI 예측 켜기**로 다시 선택할 수 있습니다.
- 학습·추론의 특징 계산 소스를 공유합니다. 실행 중 재학습이나 데이터 외부 전송은 없습니다.
- 가상 경고 미리보기는 합성 추세 예측을 쓰는 기존 알림 경로입니다. AI 부족 감지 품질을 검증한 결과가 아닙니다.
- 성능 평가에서 현재값 유지보다 우수함과 실제 부족 경고 품질은 아직 입증되지 않았습니다.

## 기술 검증

```powershell
./scripts/analyze-resources.ps1 -Action check
```

검증은 별도 임시 폴더에 만든 합성 DB만 사용합니다. 실제 사용자 DB는 개발 테스트에 사용하지 않습니다.
읽기 전용/빈 자료/잘못된 값/시간 공백/정답 연결/학습-평가 겹침/미래 정보 누수/오차 계산/출력 충돌을 확인합니다.
