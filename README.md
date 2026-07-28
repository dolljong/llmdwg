# llmdwg

AutoCAD 2024 애드인. 자연어 요청을 **메타스크립트**로 바꾸고, 그 스크립트를 실행해
AutoCAD 도면 객체를 직접 생성한다.

[esc_dwg](../esc_dwg)의 스크립트 언어와 LLM 파이프라인을 이어받되, 출력이 DXF 파일이
아니라 **사용자가 열어둔 도면 안의 AutoCAD 엔티티**라는 점이 다르다.

```
사용자 요청 ─→ LLM ─→ 메타스크립트 ─→ ScriptParser ─→ EntityDef[] ─→ CadGenerator ─→ AutoCAD 엔티티
                                          └── 파서가 곧 검증기: 오류를 LLM에 되먹여 자가 수정
```

LLM은 두 가지 방식으로 동작한다.

- **등록된 객체** — 라이브러리에 이미 있는 메타스크립트를 쓴다. LLM은 사용자 지시에서
  *제원만* 뽑아 파라미터로 넘기고, 작도부는 손대지 않는다. 기하는 결정론적이다.
- **새로운 객체** — 제원부터 작도까지 메타스크립트 전체를 LLM이 작성한다. 결과가
  쓸 만하면 사용자가 라이브러리에 저장할 수 있다.

## 프로젝트 구조

```
src/LlmDwg.Core/     스크립트 엔진 (netstandard2.0, AutoCAD 비의존 → 어디서든 테스트 가능)
  Script/            Expression, ScriptParser, EntityDef
src/LlmDwg/          AutoCAD 애드인 (net48, NETLOAD 대상)
tests/               xunit 단위 테스트 + esc_dwg 샘플 회귀 픽스처
tools/smoke.ps1      accoreconsole 기반 헤드리스 통합 검증
templates/           메타스크립트 라이브러리
```

`LlmDwg.Core`에는 **AutoCAD 참조를 넣지 않는다.** 이 경계 덕분에 파서는 AutoCAD를 띄우지
않고 `dotnet test`로 검증되고, 애드인은 얇게 유지된다.

## 요구 사항

- AutoCAD 2024 (관리 API가 .NETFramework 4.7 대상이라 애드인은 `net48`로 빌드된다.
  AutoCAD 2025부터는 .NET 8이므로 그때는 `LlmDwg.csproj`의 TFM을 바꿔야 한다)
- .NET SDK 8 이상 (net48 참조 어셈블리는 NuGet에서 받으므로 Developer Pack 불필요)
- .NET Framework 4.8 런타임

## 빌드 · 테스트

```powershell
dotnet build                       # 전체
dotnet test                        # 스크립트 엔진 단위 테스트 (AutoCAD 불필요)
pwsh tools/smoke.ps1               # AutoCAD에 실제 NETLOAD해서 파싱까지 확인 (헤드리스)
```

AutoCAD 설치 경로가 다르면:

```powershell
dotnet build src/LlmDwg/LlmDwg.csproj -p:AcadDir="C:\Program Files\Autodesk\AutoCAD 2025\"
pwsh tools/smoke.ps1 -AcadDir "C:\Program Files\Autodesk\AutoCAD 2025\"
```

## AutoCAD에서 사용

1. AutoCAD에서 `NETLOAD` → `src/LlmDwg/bin/Debug/net48/LlmDwg.dll`
2. `LLMDWG` — 버전 확인
3. `LLMDWGPARSE` — 스크립트 파일을 파싱해 무엇이 그려질지 보고 (아직 작도는 하지 않음).
   경로를 직접 입력하거나 `~`로 파일 대화상자를 연다.

> `NETLOAD`가 보안 경고를 내면 `SECURELOAD` 시스템 변수를 확인한다. 신뢰 경로에
> 빌드 출력 폴더를 등록하는 편이 매번 낮추는 것보다 낫다.

## 스크립트 언어

esc_dwg 문법을 그대로 따른다 — 변수, 점, 산술식, 그리고
`line` `circle` `arc` `rect` `polyline` `donut` `solid` `text` `hdim` `ldim` `adim`.
문법의 단일 출처는 esc_dwg의 `web/src/llm/script-spec.js`이며, LLM 계층을 붙이는
Phase 4에서 이 저장소로 옮겨온다.

포팅하면서 의도적으로 바꾼 지점은 세 곳뿐이고, 모두 *조용한 실패를 진단 메시지로*
바꾸는 방향이다 (`ScriptParser` 클래스 주석 참조). 나머지는 오류 문구까지 원문과
동일하게 유지했다 — 그 문구가 LLM 수리 루프의 입력이기 때문이다.

## 진행 상황

| Phase | 내용 | 상태 |
|---|---|---|
| 0 | 프로젝트 스캐폴딩, net48 애드인 로드 확인 | ✅ |
| 1 | 스크립트 엔진 포팅 (Expression, ScriptParser) + 테스트 | ✅ |
| 2 | `CadGenerator` — EntityDef → AutoCAD 엔티티 작도 | |
| 3 | `#meta`/`#param` 헤더, 템플릿 라이브러리 (암거부터) | |
| 4 | OpenRouter 클라이언트 + 생성-검증-수리 에이전트 | |
| 5 | 팔레트 UI | |
| 6 | 삽입점 지정, 키 저장, 모델 선택, 패키징 | |
"# llmdwg" 
