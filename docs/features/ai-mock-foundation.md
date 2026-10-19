# T12 AI 요청·사용량 모형 기반

2026-10-10. [T11 정책](service-boundaries.md)의 1단계 구현. 실제 공급자 연결·품질·청구·보관 검증이 아니다.

2026-10-19 재개: 아래는 1단계 모형의 경계다. 별도 프로세스의 [2단계 로컬 합성 중계](ai-local-relay.md)가 추가됐으며 현재 증거/미검증은 [T12 카드](../tasks/T12.md)를 확인한다. 모형의 기본 경로와 실제 호출은 계속 분리한다.

## 사용 경계

`Common/Services`는 앱 시작에 연결하지 않은 라이브러리다. 키·SDK·HTTP·외부 호출 경로가 없고, `live` 요청은 거부한다. 기존 로컬 기능은 서비스를 생성하거나 기다리지 않는다. 단가는 `simulation-v1` 계산 시험값이며 실API 가격표로 사용하지 않는다. 실제 연결은 별도 프로세스에서 호스트 인증·키 보관·공식 API 어댑터·토큰 계산·청구 대조를 구현/검증한 뒤 활성화해야 한다.

호스트가 `MockAccess`, `MockPolicy`, `MockUsageLedger`, `IMockAiProvider`를 구성한다. `MockAccess`는 접근 정책 **모형**이며 인증 토큰 검증을 구현한 것이 아니다. 기본 정책은 요청 $0.25 / 일 $1 / 월 $10이고 상한을 넘기는 설정은 거부한다. 하나의 전용 DB를 공유하는 모든 인스턴스와 팀 표기가 동일 예산을 사용한다. 서로 다른 DB로 실제 팀 예산을 보장하지 않으며 실서버는 하나의 권위 있는 원장을 소유해야 한다.

```csharp
// Paths must be client/service-owned LocalAppData paths (tests use isolated temp paths).
var ledger = new MockUsageLedger(serviceLedgerPath);
var service = new MockAiService(ledger, new FixedMockAiProvider());
var now = DateTimeOffset.UtcNow;
var request = new AiRequest(AiRequestIds.Create(now), "chat.answer", 1,
    "합성 입력", now, "Asia/Seoul", now.AddMinutes(1));
var result = await service.SendAsync(new MockAccess("development-team"), request, cancellationToken);
```

허용 operation은 `chat.answer`/`schedule.draft`다. 고정 일정 fixture만 정확한 후보를 반환하고 다른 일정 입력에는 누락 필드를 반환한다. 자연어 이해 성능을 시험하는 공급자가 아니다. `ScheduleDraft`는 T24에서 사용자 확인·스키마 검증 후 저장해야 한다. `IsExecutionSuccess`는 언제나 false이며 원문/모델 지시로 명령 실행하지 않는다.

## 요청과 비용 상태

- 계약 버전·모드·합성 텍스트 동의 범위·시간대·입력/출력 상한·2분 이하 마감 검증 후에만 예약한다. 최대 입력 8,000/출력 1,000 모형 단위. 입력 UTF-8 바이트+256을 보수적으로 제한하며 실모델 tokenizer 검증을 대신하지 않는다.
- `AiRequestIds.Create`의 발급 시각+GUID를 사용한다. 같은 ID의 요청 전체 지문/입력 버전/팀이 다르면 충돌이다. 클라이언트는 타임아웃 후 ID를 새로 만들어 자동 재전송하지 않는다. 90일 이상 지난 ID는 원장 정리 후에도 거부한다.
- SQLite 즉시 쓰기 트랜잭션에서 확정 비용+미정산 예약+새 최대비를 대조한다. 정책이 같은 DB의 기존 설정과 다르거나 원장을 읽거나 쓸 수 없으면 호출을 차단한다. 일/월 한도 80%에 snapshot 경고를 제공한다.
- 송신 전 예약이 영속화된다. 동시 중복은 `PendingSettlement`, 정산된 중복은 `ResultUnavailable`과 본문 없는 사용량을 반환한다. 서버가 본문을 저장하지 않으므로 소비 기능은 로컬 저장 결과를 먼저 확인하고, 없으면 결과 유실을 표시해야 한다. 몰래 재호출하지 않는다.
- 일반 실패/시간 초과는 미청구가 아니다. 예약을 유지하고 자동 재시도하지 않는다. `AiNotSentException`으로 미송신을 확정한 경우만 예약 0 정산·동일 요청 명시 재시도 1회를 허용한다. 안전 재시도에도 원래 마감이 적용된다.
- 취소는 대기를 종료하고 공급자 취소 토큰에 전파한다. 이미 송신된 비용을 0으로 만들지 않는다. 늦은 사용량은 원래 기간에 정산하고 취소 결과의 본문은 표시하지 않는다. 무응답 공급자는 종료 시 기다릴 필요가 없고 재시작 후 예약이 남는다.
- 정산 쓰기 실패는 성공 본문을 내보내지 않으며 예약을 유지한다. 잘못된/범위 밖 사용량도 예약 유지, 잘못된 답변/후보는 유효 사용량 정산 후 출력 거부다. 검색/전사/스트리밍 비용 종류는 타입으로 구분하지만 현재 실행·정산은 텍스트만 허용한다.

## 보관

원장은 ID·팀·요청 지문(SHA-256)·operation·발급/예약 UTC 시각·Seoul 기간·단가/정책 버전·예약/정산·사용량·공급자 요청 ID만 보관한다. 입력·답변·후보·파일명·경로·예외 원문은 쓰지 않는다. 완료된 작업의 본문 캐시는 서비스에 남기지 않는다. 아직 실행 중인 공급자의 메모리 참조 강제 삭제나 프로세스 덤프/OS 백업의 삭제는 보장하지 않는다.

원장 메타데이터는 예약 생성 후 90일에 정리한다. 로컬 결과는 별도 `LocalAiResultStore`에 명시적으로 저장한다. 이 단계의 보수적인 만료 기준은 요청 발급+30일이며 중복 저장/읽기로 연장되지 않는다. `Delete`는 결과만 지운다. `Read`/`Prune`은 만료 결과만 지우며, 확정 일정/녹음/내보내기를 건드리지 않는다. SQLite secure_delete를 켜지만 OS/외부 백업까지의 영구 삭제 증거로 확대하지 않는다.

저장소 작업은 동기 I/O다. UI 소비자는 thread pool에서 호출하고 시작/일일 정리 때 `Prune`과 원장 `Read`를 호출해야 한다. **아직 소비 화면·앱 수명 주기에 연결하지 않았으므로 앱 전체 30/90일 자동 삭제가 완성된 것은 아니다.** 로컬 전사/요약 원본 관리도 해당 후속 기능의 범위다.

## 검증 재현

- `./scripts/dev.ps1 test`: Release 빌드와 전체 격리 모형/WPF 회귀 검사.
- 빌드 후 검사 EXE의 `--ai-only`: T12 전용 검사. SDK/런타임 경로는 기존 개발 스크립트 환경 사용.
- 검사 입력/DB/녹음·확정 데이터 sentinel은 임시 폴더에만 생성한다. 실제 사용자 자료·키·API·과금 호출은 없다.
- 실제 인증·서버·모델·청구·공급자 보관·네트워크 장애·OS 절전 검증은 미수행이다. `T12 DOING`이며 다음 작업도 T12 실연동 조건 확인이다.
