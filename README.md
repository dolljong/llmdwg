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
src/LlmDwg.Core/     스크립트 엔진 + 에이전트 (netstandard2.0, 의존성 0 → 어디서든 테스트 가능)
  Script/            Expression, ScriptParser, EntityDef, MetaHeader
  Templates/         TemplateStore, ParameterValues
  Llm/               ApiKey, ScriptSpec(프롬프트), Agent, IChatClient
src/LlmDwg/          AutoCAD 애드인 (net48, NETLOAD 대상)
  Cad/               CadGenerator — EntityDef → AutoCAD 엔티티
  Llm/               OpenRouterClient, ModelCatalog
  Ui/                WPF 팔레트 (XAML 없이 코드로 구성)
tests/LlmDwg.Core.Tests/   엔진·에이전트 단위 테스트 (net9.0, AutoCAD 불필요)
tests/LlmDwg.Tests/        애드인 단위 테스트 (net48, OpenRouter 응답 처리)
tools/smoke.ps1      accoreconsole 기반 헤드리스 통합 검증
tools/verify-dxf.py  작도 결과를 DXF로 되읽어 기하 구조 검증
tools/hooks/         비밀 스캔 pre-commit 훅
templates/           메타스크립트 라이브러리
```

`LlmDwg.Core`에는 **AutoCAD 참조를 넣지 않는다.** 이 경계 덕분에 파서는 AutoCAD를 띄우지
않고 `dotnet test`로 검증되고, 애드인은 얇게 유지된다.

## 클론 후 1회 설정

```powershell
git config core.hooksPath tools/hooks
```

`.git/hooks/`는 푸시되지 않으므로 훅을 복사하는 대신 경로를 지정한다. 훅이
버전 관리·리뷰 대상이 된다는 이점도 있다.

## OpenRouter API 키

**키는 저장소에 절대 두지 않는다.** 이 순서로 찾는다:

1. 환경변수 `OPENROUTER_API_KEY`
2. `%APPDATA%\llmdwg\secrets.dat` — **DPAPI 암호화**. 팔레트의 [API 키] 버튼이 여기 쓴다
3. `%APPDATA%\llmdwg\secrets.txt` — 평문. esc_dwg의 `chat.php`와 같은 대체 경로

**세 경로 모두 작업트리 밖**이라 커밋될 수 있는 대상 자체가 없다. 이것이 실질적인
보장이고, 아래 둘은 실수로 붙여넣었을 때를 위한 그물이다.

| 층 | 위치 | 막는 것 |
|---|---|---|
| 1 | `ApiKey` 리졸버 | 키가 저장소에 들어올 이유 자체를 없앰 |
| 2 | `.gitignore` | `secrets.*`, `.env*` 등 **파일명** |
| 3 | `tools/hooks/pre-commit` | 스테이지된 **내용** — 소스·README·로그 어디에 붙여넣었든 |

3층 훅은 커밋을 거부하며, 진단에 키를 그대로 찍지 않고 `<REDACTED>`로 가린다.
패턴 자체의 회귀 테스트는 별도로 있다:

```sh
sh tools/hooks/selftest.sh                              # Git Bash
```
```powershell
& "$env:ProgramFiles\Git\bin\sh.exe" tools/hooks/selftest.sh   # PowerShell
```

21개 어서션이 돌고 git은 필요 없다. 훅 자체가 sh 스크립트라 PowerShell에는 `sh`가
없다 — git이 실행할 때는 번들된 sh를 쓰므로 훅 동작에는 영향이 없다.

> 로컬 훅은 `git commit --no-verify`로 우회된다. 원격 쪽 백스톱이 필요하면 GitHub의
> Push Protection(secret scanning)을 켜 두는 편이 좋다.

키가 이미 유출됐다면 파일을 지우는 것으로는 부족하다 — **OpenRouter에서 키를 폐기하고
재발급**한 다음 히스토리를 정리한다.

## 요구 사항

- AutoCAD 2024 (관리 API가 .NETFramework 4.7 대상이라 애드인은 `net48`로 빌드된다.
  AutoCAD 2025부터는 .NET 8이므로 그때는 `LlmDwg.csproj`의 TFM을 바꿔야 한다)
- .NET SDK 8 이상 (net48 참조 어셈블리는 NuGet에서 받으므로 Developer Pack 불필요)
- .NET Framework 4.8 런타임

## 빌드 · 테스트

```powershell
dotnet build                       # 전체
dotnet test                        # 스크립트 엔진 단위 테스트 (AutoCAD 불필요)
pwsh tools/smoke.ps1               # AutoCAD에 NETLOAD → 파싱 → 작도 → 기하 검증 (헤드리스)
```

`smoke.ps1`은 세 단계를 확인한다.

1. 애드인이 AutoCAD에 로드되고 `LlmDwg.Core`(netstandard2.0)가 .NET Framework
   AppDomain에서 실행되는가
2. `AllEntities.txt`를 작도했을 때 모델공간 엔티티가 정확히 14개 늘어나는가
3. 내보낸 DXF의 그룹 코드가 기대한 기하와 맞는가 (`verify-dxf.py`, python 없으면 생략)

3단계가 없으면 개수만 맞고 형상은 틀린 회귀를 잡을 수 없다. SOLID의 정점을 외곽
순서대로 넣으면 나비넥타이가 되지만 엔티티 개수는 그대로 1개다.

### 자동으로 검증되지 않는 것

- **실제 OpenRouter 왕복.** 키가 필요하고 사용자 계정에 과금되므로, `smoke.ps1`은 키가
  설정돼 있으면 그 검사를 건너뛴다. 키를 넣고 `LLMDWG` 팔레트에서 한 번 요청해 봐야 한다.
- **AutoCAD 안에서의 팔레트 동작.** `accoreconsole`에는 GUI가 없다. WPF 트리가 예외 없이
  구성되는지는 `LlmDwg.Tests`가 STA 스레드에서 확인하지만, 도킹·비동기·취소가 실제로
  도는지는 AutoCAD를 띄워 봐야 안다.
- **번들 자동 로드.** `accoreconsole`은 ApplicationPlugins를 **아예 읽지 않는다** (이미
  잘 동작하는 다른 번들로 확인함). `package.ps1`이 매니페스트 구조를 자체 검증하는 게
  헤드리스로 가능한 전부다.
- **삽입점 Jig.** 커서가 없으면 잡을 수 없다. 헤드리스 실행에서는 `LLMDWGPLACE Off`로
  꺼 둔다.

AutoCAD 설치 경로가 다르면:

```powershell
dotnet build src/LlmDwg/LlmDwg.csproj -p:AcadDir="C:\Program Files\Autodesk\AutoCAD 2025\"
pwsh tools/smoke.ps1 -AcadDir "C:\Program Files\Autodesk\AutoCAD 2025\"
```

## AutoCAD에서 사용

### 설치

```powershell
pwsh tools/package.ps1 -Install     # %APPDATA%\Autodesk\ApplicationPlugins 에 설치
pwsh tools/package.ps1 -Uninstall   # 제거
```

AutoCAD를 다시 시작하면 자동으로 로드된다. 관리자 권한이 필요 없고 현재 사용자에게만
영향을 준다. 개발 중에는 `NETLOAD` → `src/LlmDwg/bin/Debug/net48/LlmDwg.dll` 로 붙여도
되지만, `NETLOAD`는 AutoCAD를 재시작하면 풀린다.

그다음 **`LLMDWG`**.

### 팔레트 (권장)

```
┌─────────────────────────────────────┐
│ 모델 deepseek/…  ·  키: 환경변수     │
├─────────────────────────────────────┤
│ > 내폭 2500 박스암거                 │
│   등록된 템플릿 확인 중…             │
│   박스암거 (헌치 포함) — B=2500      │
│   작도 완료: 6개                     │
├─────────────────────────────────────┤
│ 스크립트 (직접 고친 뒤 작도 가능)     │
│ #meta name: 박스암거 (헌치 포함)     │
│ #param B = 2000 : 내폭               │
│ ...                                 │
├─────────────────────────────────────┤
│ [요청 입력…                        ] │
│ [보내기] [취소] [작도] [라이브러리에 저장] │
└─────────────────────────────────────┘
```

- **스크립트 편집기가 가운데 있고 편집 가능합니다.** 모델은 대체로 거의 맞게
  내놓으므로 숫자 하나 손으로 고치는 편이 왕복 한 번보다 빠릅니다. 스크립트를 읽을 수
  있으면 무엇이 그려질지 작도 전에 정확히 볼 수 있습니다.
- **요청은 화면의 스크립트에 대한 수정으로 해석됩니다.** 후속 요청에서는 라우터를
  거치지 않습니다 — 다른 객체를 찾는 게 아니라 이 도면을 고치는 중이니까요.
- **[취소]가 실제로 동작합니다.** 팔레트는 모달리스라 요청 중에도 AutoCAD를 쓸 수
  있습니다 (`LLMDWGASK` 명령은 응답까지 UI를 막습니다).
- **[라이브러리에 저장]** 은 `#param` 헤더가 없으면 모델에 제원 추출을 시키고, 결과를
  편집기에 띄워 **검토한 뒤** 등록합니다. 잘못 매개변수화된 템플릿은 없느니만 못합니다 —
  계속 재사용되니까요.
- **[삽입점 지정]** 을 켜면 커서로 위치를 잡습니다(엔터 = 원점). 스크립트는 자기 원점을
  기준으로 그리는데, 그건 재사용 가능한 템플릿에는 맞고 이미 도면을 열어 둔 사람에게는
  틀립니다. 치수는 DB에 들어가기 전에는 렌더링할 블록이 없어 미리보기에서 빠지고,
  확정하는 순간 제자리에 나타납니다.
- **[API 키]** 는 키를 Windows 사용자 계정으로 암호화(DPAPI)해 저장합니다. 다른 계정이나
  다른 PC로 파일을 옮겨도 읽을 수 없습니다.

### 명령

| 명령 | 하는 일 |
|---|---|
| `LLMDWG` | **팔레트 열기** |
| `LLMDWGCLOSE` | 팔레트 닫기 |
| `LLMDWGASK` | 명령행에서 말로 요청해 작도 (응답까지 UI 멈춤) |
| `LLMDWGREVISE` | 방금 만든 스크립트를 이어서 수정 |
| `LLMDWGMODEL` | 사용할 모델 확인·변경 |
| `LLMDWGTEMPLATES` | 등록된 템플릿과 각 제원 목록 |
| `LLMDWGDRAWT` | 템플릿을 제원만 바꿔 작도 (id `box-culvert`, 제원 `B=2500 H=2200`) |
| `LLMDWGPARSE` | 스크립트 파일을 파싱해 결과만 보고 (작도하지 않음) |
| `LLMDWGDRAW` | 스크립트 파일을 작도 |
| `LLMDWGPLACE` | 삽입점 지정 On/Off |
| `LLMDWGINFO` | 버전과 명령 목록 |

경로는 직접 입력하거나 `~`를 치면 파일 대화상자가 열린다. 파일 대화상자 대신 문자열
프롬프트를 쓰는 이유는 `accoreconsole`에서 `.scr`로도 호출할 수 있게 하기 위해서다 —
`tools/smoke.ps1`이 이걸 이용한다.

작도는 **전부 아니면 전무**다. 스크립트에 파싱 오류가 하나라도 있으면 아무것도 그리지
않고 오류만 보고한다. 절반만 그려진 도면은 어느 명령이 빠졌는지 알 수 없고, 정리하려면
되돌리기 한 번이 아니라 엔티티를 찾아다녀야 해서 가장 나쁜 결과다.
성공한 작도는 트랜잭션 하나이므로 **Ctrl+Z 한 번**으로 전부 되돌아간다.

> `NETLOAD`가 보안 경고를 내면 `SECURELOAD` 시스템 변수를 확인한다. 신뢰 경로에
> 빌드 출력 폴더를 등록하는 편이 매번 낮추는 것보다 낫다.

## 스크립트 언어

esc_dwg 문법을 그대로 따른다 — 변수, 점, 산술식, 그리고
`line` `circle` `arc` `rect` `polyline` `donut` `solid` `text` `hdim` `ldim` `adim`.
문법의 단일 출처는 esc_dwg의 `web/src/llm/script-spec.js`이며, LLM 계층을 붙이는
Phase 4에서 이 저장소로 옮겨온다.

여기서 추가한 것은 **`polygon`** 하나다 — 나열한 점을 지나는 닫힌 폴리라인.
(AutoCAD의 POLYGON 명령과 다르다. 그건 중심과 반지름으로 정다각형을 그린다.)
구조 단면은 대부분 닫힌 외곽으로 이루어지는데, esc_dwg 문법에서 닫힌 도형은 축정렬
`rect`뿐이라 헌치 있는 암거 내공 같은 형상이 낱개 선으로 흩어졌다. 하나의 닫힌
폴리라인이면 해치·면적·선택이 한 번에 된다.

포팅하면서 의도적으로 바꾼 지점은 세 곳뿐이고, 모두 *조용한 실패를 진단 메시지로*
바꾸는 방향이다 (`ScriptParser` 클래스 주석 참조). 나머지는 오류 문구까지 원문과
동일하게 유지했다 — 그 문구가 LLM 수리 루프의 입력이기 때문이다.

## LLM 계층

`LLMDWGASK` 한 번이 거치는 경로.

```
요청 ─→ 라우터 ─── 등록된 객체? ──예──→ 제원만 추출 → 템플릿에 바인딩 → 작도
                        │                (모델 호출 1회, 기하는 결정론적)
                        └─아니오─→ 스크립트 생성 → 파서로 검증 ──실패──┐
                                        ↑                              │
                                        └──── 오류를 줄 번호와 함께 되먹임 (최대 2회)
```

**등록된 객체 경로에서 모델은 기하를 쓰지 않습니다.** id 하나와 숫자 몇 개만 돌려주므로
도면은 언제나 템플릿이 그리는 그 모양이고, 숫자가 틀려도 최악이 "유효한 도면, 틀린 치수"입니다.
호출도 1회로 끝나 빠르고 쌉니다.

**새 객체 경로에서는 파서가 검증기입니다.** 이미 줄 번호가 붙은 진단을 내놓으므로 실패한
생성을 그대로 되먹일 수 있습니다. 작고 싼 모델을 쓸 수 있게 만드는 건 이 루프입니다
(esc_dwg의 `agent.js`에서 가져왔습니다).

라우터 응답은 JSON이 아니라 줄 기반입니다.

```
template: box-culvert
params: B=2500 H=2200
```

작은 모델은 망가진 JSON보다 망가진 줄을 훨씬 덜 만들고, 파서가 문자열 연산 몇 줄이면
끝나 **`LlmDwg.Core`가 의존성 0을 유지**합니다. 라우터 전체가 네트워크도 JSON 라이브러리도
없이 테스트됩니다.

### 모델

기본값은 `deepseek/deepseek-v4-flash`. esc_dwg에서 비용 기준으로 고른 것으로, 이 앱이
보내는 크기(프롬프트 ~1,200 + 출력 ~350 토큰)면 1,000요청당 약 $0.27입니다. 템플릿
라우팅은 응답이 두 줄이라 더 쌉니다.

`LLMDWGMODEL`로 바꾸고, 목록은 `%APPDATA%\llmdwg\models.txt`에 `id | 이름` 한 줄씩 적어
재빌드 없이 늘릴 수 있습니다.

추론(reasoning)은 꺼 둡니다. esc_dwg 측정치로, 상세한 H형강 요청에서 추론이 출력 토큰
2,052개 중 1,288개와 35.7초를 소모했는데 끄니 같은 도면이 7.9초·비용 40%에 나왔습니다.
`effort: low`는 도움이 안 되고 끄는 것만 효과가 있었습니다. 이 DSL은 작고 완전히
명세돼 있어 추론할 것이 없습니다.

## 템플릿 라이브러리

등록된 객체는 `#meta` / `#param` 헤더를 가진 `.dsl` 스크립트다.

```
#meta name: 박스암거 (헌치 포함)
#meta tags: 암거, 박스암거, culvert
#param B  = 2000 : 내폭 (mm)
#param Tw = 350  : 측벽 두께

# ── 작도부 ──
W = B + 2*Tw
rect (0, 0) (W, ...)
```

모든 지시자가 `#`로 시작하므로 기존 문법에서는 주석이다. 템플릿도 여전히 평범한
스크립트이고, 이 기능이 생기기 전에 쓴 스크립트도 그대로 파싱된다.

**제원 변경은 문자열 편집이 아니라 변수 바인딩이다.** `B`에 다른 숫자를 묶을 뿐
작도 명령은 손대지 않는다. 그래서 등록된 객체는 제원을 잘못 줘도 형상이 깨지지
않는다 — 최악이 "유효한 도면, 틀린 치수"다. 선언되지 않은 이름을 주면 조용히
무시하지 않고 거부한다. 무시하면 멀쩡해 보이는데 치수만 틀린 도면이 나오고, 그건
눈으로 봐서는 아무도 못 잡는다.

검색 경로는 두 곳이며 뒤가 앞을 덮는다.

| 경로 | 용도 |
|---|---|
| `<애드인 폴더>\templates` | 기본 제공. 빌드 시 복사된다 |
| `%APPDATA%\llmdwg\templates` | 사용자 라이브러리. 업데이트에도 남고, 저장소 밖이라 커밋될 수 없다 |

같은 파일명을 사용자 라이브러리에 두면 기본 제공 템플릿을 자기 표준에 맞게 덮어쓸
수 있다 — 다음 빌드가 지워버릴 파일을 고치지 않고도.

### 기본 제공: `box-culvert`

1련 철근콘크리트 박스암거 횡단면, 내공 네 모서리 헌치. 제원 7개
(`B` `H` `Tw` `Tt` `Tb` `Ht` `Hb`).

헌치가 내공의 절반을 넘으면 마주보는 헌치끼리 교차해 자기교차 도형이 된다.
스크립트 언어에 조건문이 없어 거부할 방법이 없으므로 `min`으로 잘라 둔다 —
요청보다 작게 그려질 수는 있어도 형상이 깨지지는 않는다. 이 성질은 테스트로
고정돼 있다 (음수, 0, 정확히 절반, 터무니없는 값 모두).

## 진행 상황

| Phase | 내용 | 상태 |
|---|---|---|
| 0 | 프로젝트 스캐폴딩, net48 애드인 로드 확인 | ✅ |
| 1 | 스크립트 엔진 포팅 (Expression, ScriptParser) + 테스트 | ✅ |
| 2 | `CadGenerator` — EntityDef → AutoCAD 엔티티 작도 | ✅ |
| 3 | `#meta`/`#param` 헤더, 템플릿 라이브러리 (암거부터) | ✅ |
| 4 | OpenRouter 클라이언트 + 생성-검증-수리 에이전트 | ✅ |
| 5 | 팔레트 UI (비동기·취소·템플릿 등록) | ✅ |
| 6 | 삽입점 지정, 키 암호화 저장, 자동로드 패키징 | ✅ |
"# llmdwg" 
