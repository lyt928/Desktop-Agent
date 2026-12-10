$ErrorActionPreference = 'Stop'
$body = @'
3. 기술개발의 연구결과

□ 캐릭터 기반 통합 데스크톱 애플리케이션 구현
○ 오리 캐릭터를 공통 진입점으로 하는 Desktop Agent 개발
－ Windows 데스크톱에 상주하는 캐릭터의 움직임과 반응, 기능 메뉴 및 알림을 개인 업무 도구와 연결함.
● 파일 보관, 계획 관리, 기록, 타이머 및 생활정보 기능을 하나의 애플리케이션에서 이용할 수 있는 실행 기반을 마련함.
○ 사용자 제어를 고려한 상주형 인터페이스 구성
－ 캐릭터 이동, 작업 영역 경계 처리, 드래그 재배치, 직접 조작 및 상태별 애니메이션을 구현함.
● 집중 모드, 숨김 및 동작 줄이기 기능을 적용하여 사용자가 작업 상황에 맞게 캐릭터의 표시와 움직임을 조절할 수 있도록 함.

□ 파일 내용 기반 일정·할 일 추천 기능 구현
○ 문서 및 이미지의 내용 추출 기능 개발
－ 텍스트, PDF, Word 및 PowerPoint 문서의 본문 추출과 Windows OCR 기반 이미지 문자 인식을 구현함.
● 추출한 내용을 일정·할 일 추천에 활용하고, 이미지에서 인식한 글자를 복사하거나 보관할 수 있도록 연결함.
○ 로컬 추천 모델의 애플리케이션 연결
－ EmbeddingGemma 기반 임베딩 모델과 분류기를 ONNX Runtime으로 실행하여 자료에 일정이나 할 일로 등록할 만한 내용이 있는지 판별하도록 구현함.
● 긴 본문을 조각으로 나누어 분석하고, 추천 근거가 되는 내용을 후속 후보 생성 과정에 전달하도록 구성함.
○ 날짜 해석 및 사용자 확인 기반 등록
－ 문서의 날짜, 시각 및 마감 표현을 해석하여 할 일, 기한이 있는 할 일 및 일정으로 구분함.
● 사용자가 후보의 제목, 날짜 및 종류를 확인·수정한 후 캘린더나 할 일 목록에 저장하도록 구현함.
○ 처리 상태 및 오류 구분
－ 내용 미검출, 일부 추출, 모델 미연결 및 처리 실패를 구분하여 표시하도록 구성함.
● 추천 결과와 실제 저장 결과를 분리하여 처리되지 않은 작업을 완료한 것으로 표시하지 않도록 함.

□ 개인 업무 관리 기능 통합
○ 계획 및 시간 관리 기능 구현
－ 캘린더, 할 일 목록, 간트 차트, 일정 알림 및 검색 기능을 구성함.
● 스티커 메모와 포모도로·타이머를 함께 제공하여 간단한 기록과 집중 시간 관리를 지원함.
○ 파일 및 텍스트 보관 기능 구현
－ 펫 창고에서 파일과 폴더의 위치를 등록하고 분류하여 다시 찾을 수 있도록 구현함.
● 글 보관 기능과 이미지에서 추출한 글자의 저장 기능을 연결하여 작업 자료를 함께 관리할 수 있도록 함.
○ 통합 현황 확인 화면 구현
－ 한눈에 보기 화면에서 일정, 할 일, 날씨, 뉴스, PC 상태 및 확인 대기 후보를 확인하도록 구성함.
● 사용자가 필요한 항목을 표시하거나 숨기고 관련 기능 창으로 이동할 수 있도록 구현함.

□ 음성 기록 및 외부 정보 연동 기능 구현
○ 녹음 및 외부 음성 파일 처리
－ 녹음, 음성 파일 가져오기, 기록 관리 및 전사·요약 API 연결 구조를 구현함.
● 음성 파일을 가져오는 단계와 외부 API로 전송하는 단계를 구분하고, 전송 전 내용과 예상 비용을 확인하도록 구성함.
○ 로컬 음성 자막 기능 구현
－ 로컬 음성 인식 모델을 이용하여 마이크 입력을 자막 창에 표시하도록 구성함.
● 모델 설정과 음성 인식 시작·중지 기능을 제공함.
○ 날씨 및 뉴스 API 연동
－ 지역별 날씨와 관심 분야 뉴스를 확인할 수 있는 외부 API 연동 기능을 구현함.
● 관련 정보를 개별 기능 창과 한눈에 보기 화면에서 확인할 수 있도록 연결함.

□ 개발 단계의 모델 및 날짜 해석 평가 결과 확보
○ 로컬 추천 모델 평가
－ 기존 개발 문서에 기록된 검증 자료 60건 기준, 양자화 추천 모델의 ROC-AUC는 0.919, F1은 0.929로 나타남.
● 해당 수치는 제한된 개발용 자료와 임시 기준값에 대한 결과이며, 일반 사용자 환경 전체의 성능을 의미하지 않음.
○ 학습 환경과 애플리케이션 환경의 추론 일치성 확인
－ 기존 비교 기록에서 C#과 Python 구현의 본문 220건 및 경계 문자열 14건에 대한 토큰 ID가 일치하였으며, 기준값에 따른 추천 판정 차이는 없었음.
● 모델을 애플리케이션에 연결하는 과정에서 입력 처리와 추론 결과의 일치성을 확인한 기록을 확보함.
○ 날짜 해석 평가
－ 기존 개발 문서의 1차 검증 자료 42줄에서 항목 종류 집합 일치율은 95.2%로 기록됨.
● 날짜·시각 표본 대조에서는 카드 76개 중 73개가 본문과 일치하였으며, 복합 문장과 문맥 해석의 보완 필요성을 확인함.
○ 이미지 처리 연결 확인
－ 합성 공지 이미지에서 문자 인식, 내용 추천 및 기한 후보 생성으로 이어지는 처리 사례가 기록됨.
● 실제 사진의 기울기, 작은 글자 및 표 구조 등에 대한 인식 품질은 추가 확인 대상으로 구분함.

□ 구현 범위 및 후속 보완 과제 정리
○ 신청 계획 대비 실제 구현 범위 구체화
－ 파일 형식별 내용 추출, 로컬 추천 및 일정·할 일 후보 편집을 실제 개발 범위에 포함함.
● 신청서에 기재된 RAG·벡터 DB 기반 회의록 질의응답, 주가 조회 및 LLM 기반 일일 뉴스 요약은 현재 main 브랜치에서 완료 근거를 확보하지 못하여 완료 성과에 포함하지 않음.
○ 배포 및 실사용 검증 과제 도출
－ 추천 모델 배포 방식, 앱 내 최초 로딩 시간과 메모리 사용량 측정, 실제 문서·사진의 처리 품질 확인이 필요함.
● 클립보드 이미지 입력, 스캔 PDF OCR 및 일부 최신 UI 변경에 대한 개발자 확인이 남아 있음.
● 외부 AI 기능은 기존 시험 이용 기간이 종료되어 실제 이용을 위한 정책과 설정 정비가 필요함.
○ 구현과 검증 상태 구분
－ 위 평가 수치는 기존 개발 문서에 기록된 결과이며, 이번 보고서 작성 과정에서 새로 수행한 검증 결과는 아님.
● 코드 구현과 실제 사용자 환경의 동작 확인을 구분하고, 확인되지 않은 기능·화면은 후속 검증 대상으로 관리함.
'@
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$paragraphs = foreach ($line in ($body -split '\r?\n')) {
  if (-not $line.Trim()) { continue }
  $safe = [System.Security.SecurityElement]::Escape($line)
  $size = 24; $bold = ''; $before = 0; $keep = ''; $indent = 0
  if ($line.StartsWith('3.')) { $size = 32; $bold = '<w:b/>'; $before = 0; $keep = '<w:keepNext/>' }
  elseif ($line.StartsWith('□')) { $bold = '<w:b/>'; $before = 240; $keep = '<w:keepNext/>' }
  elseif ($line.StartsWith('○')) { $before = 100; $indent = 180; $keep = '<w:keepNext/>' }
  else { $indent = 360 }
  '<w:p><w:pPr><w:spacing w:before="'+$before+'" w:after="60" w:line="300" w:lineRule="auto"/><w:ind w:left="'+$indent+'"/><w:keepLines/>'+$keep+'</w:pPr><w:r><w:rPr><w:rFonts w:ascii="휴먼명조" w:hAnsi="휴먼명조" w:eastAsia="휴먼명조" w:cs="휴먼명조"/>'+$bold+'<w:sz w:val="'+$size+'"/><w:szCs w:val="'+$size+'"/></w:rPr><w:t xml:space="preserve">'+$safe+'</w:t></w:r></w:p>'
}
$document = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>'+($paragraphs -join '')+'<w:sectPr><w:pgSz w:w="12240" w:h="15840"/><w:pgMar w:top="1440" w:right="1440" w:bottom="1440" w:left="1440" w:header="720" w:footer="720" w:gutter="0"/></w:sectPr></w:body></w:document>'
$parts = @{
'[Content_Types].xml' = '<?xml version="1.0" encoding="UTF-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>'
'_rels/.rels' = '<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>'
'word/document.xml' = $document
}
$output = Join-Path $PSScriptRoot '연구결과_휴먼명조.docx'
$stream = [IO.File]::Open($output, [IO.FileMode]::Create)
$zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
foreach ($name in $parts.Keys) {
  $entry = $zip.CreateEntry($name)
  $writer = [IO.StreamWriter]::new($entry.Open(), [Text.UTF8Encoding]::new($false))
  $writer.Write($parts[$name]); $writer.Dispose()
}
$zip.Dispose(); $stream.Dispose()
$verify = [IO.Compression.ZipFile]::OpenRead($output)
$reader = [IO.StreamReader]::new($verify.GetEntry('word/document.xml').Open())
$xml = [xml]$reader.ReadToEnd(); $reader.Dispose(); $verify.Dispose()
Write-Output "Created: $output"
Write-Output "Paragraphs: $($paragraphs.Count); XML parsed successfully"
