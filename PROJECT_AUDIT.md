# Project Audit — v1.7.0 기능·런타임 안정성 감사

- 감사일: 2026-12-10
- 기준 커밋: `fbb22a8` (v1.7.0 매니페스트 게시 직후, 작업 트리 깨끗함)
- 방식: 제품 코드는 수정하지 않았다. 읽기, 호출 추적, 기존 자가 테스트 실행만 했다. (§1~§9는 감사 당시 기록이다. 같은 날 조치한 결과는 §10에 있다.)
- 이전 감사(v1.6.0, ISSUE-001~003)와 그 조치 기록(v1.6.1)은 이 파일의 이전 판에 있다. `git show 3fc9adf:PROJECT_AUDIT.md`로 볼 수 있다. 이번 감사는 v1.7.0에서 새로 들어온 기능을 중심으로 본다. v1.7.0은 38개 파일, 약 3,000줄을 바꿨다. 기존 핵심 흐름은 v1.7.0이 건드린 지점만 다시 확인했다.

---

## 1. Executive Summary

**전체 상태: 양호. 위험도: 낮음.** 새로 확인한 결함은 Low 2건이다. Critical·High·Medium은 없다.

| ID | 제목 | 심각도 | 우선순위 | 신뢰도 |
|---|---|---|---|---|
| ISSUE-001 | 런처 시작 시 "한글이 업데이트됐습니다" 안내가 바로 덮이고, 안내했다고 기록돼 다시 나오지 않는다 | Low | P2 | Confirmed(실행 경로) |
| ISSUE-002 | 저장 자가 진단이 사용자 문서 복사본을 지우지 않는다. 진단을 시작하지 못한 경우에도 남는다 | Low | P2 | Confirmed(실행 경로) |

- **데이터 손상 가능성:** 이번 감사 범위에서는 찾지 못했다. ISSUE-002는 문서 사본이 사용자 프로필 폴더에 남는 문제다. 원본을 바꾸거나 잃지 않는다.
- **핵심 안전 장치는 v1.7.0에서도 유지된다.** 후킹하는 경로는 네 가지다. 내장 검증 목록, 서명된 온라인 목록, 빌드별 승인, 전역 실험 스위치다. 모두 파일에서 직접 읽은 SHA-256·MVID·토큰·IL 지문으로 다시 판정한다. 추가 변환 경로가 있는 빌드는 승인이나 목록이 있어도 후킹하지 않는다([SaveHookLauncher.cs:326-337](private/save-hook/core/Execution/SaveHookLauncher.cs#L326-L337), [SaveHookLauncher.cs:375-378](private/save-hook/core/Execution/SaveHookLauncher.cs#L375-L378)). 프로파일러도 compatible 모드에서 토큰과 MVID를 다시 대조한다.
- **테스트:** 자가 스위트 **493/493 통과, 4건 건너뜀**. 건너뛴 4건은 이 PC에 없는 한글 빌드(2024 `13.0.0.711`·`13.0.0.4288`, 2018 `10.0.0.14945`)의 실물 검사다. v1.7.0 기능에는 단위 테스트 약 70건이 있다. 그러나 두 결함은 GUI 배선과 실행 순서에 있어 현재 테스트가 닿지 않는다.

---

## 2. Project Understanding

### 목적

기관용 한글(교육·공공기관용)은 `.hwp` 저장을 HWPX로 강제 전환한다. 이 런처는 그 전환을 막는다. 한글(`Hwp.exe`, x86 .NET Framework)을 CLR 프로파일러 환경변수와 함께 띄운다. 프로파일러가 `ConvertToHwpxPath`를 ReJIT으로 `return false`로 바꾼다. 디스크의 한글 파일은 수정하지 않는다.

### 구성

| 영역 | 역할 |
|---|---|
| `private/save-hook/gui` | WPF 런처(`HwpSaveHook.exe`, net48, x64). 일반 창, `--open`(문서 더블클릭·바탕화면 아이콘), 업데이트 도우미, 내보내기 워커 |
| `private/save-hook/core` | 탐색(`HwpInstallations`, `HangulProcesses`), 판정(`HwpBuildInspector`, `SavedFileInspector`), 실행(`SaveHookLauncher`, `TransparentRunner`, `RejitStatus`, `SaveSelfTest`, `HwpxExport`), 설정·연동(`SaveHookSettings`, `WindowsIntegration`), 업데이트(`UpdateInstaller`, `UpdateTransaction`, `UpdateManifest`, `SignedBuildCatalog`) |
| `private/save-hook/launcher` | 개발·자동화용 CLI(`hwp-save-hook`, net10). 릴리스 ZIP에는 들어가지 않는다 |
| `private/save-hook/profiler` | C++ CLR 프로파일러(x86, x64) |
| `private/save-hook/launcher.tests` | 자체 하니스 테스트(xUnit 아님) |
| `.github/workflows` | `release.yml`, `renew-manifest.yml`, `publish-builds.yml`(v1.7.0 신규) |

### v1.7.0에서 추가된 흐름

```text
[실행 계획] CreateUserPlan(path) ─ 파일 SHA-256 ─┬ 내장 검증 목록 일치 → verified 후킹
                                                 ├ 서명된 온라인 목록(캐시) 일치 + MVID·토큰·IL 지문 일치 → compatible 후킹
                                                 ├ 구조 판정 compatible + (전역 스위치 ON 또는 이 SHA 승인) → compatible 후킹
                                                 └ 그 밖 → 고정 없이(사유 표시)
[빌드별 승인] GUI [이 빌드에 실험 적용] / 더블클릭 확인 창 [예] / CLI approve-build
              → approved-builds.txt(SHA 최대 32개) → 계획 재생성
[빌드 변경 안내] 계획 표시(GUI ShowPlan)·더블클릭 → seen-builds.txt에 경로별 SHA 기록 → 바뀌었으면 이전 이름 반환
[변환 감지] 프로파일러: ShowHwpxConvertedMessage JIT → 로그 "state=conversion-observed" + 한글 안 경고 창
            GUI: 실행 중 감시, 다음 시작 시 로그 검색(conversion-alert-ack.txt 이후)
[자가 진단] 원본 .hwp → %LOCALAPPDATA%\HwpSaveHook\self-test\<시각>\save-self-test.hwp 복사
            → 후킹해 열기 → 사용자가 저장·종료 → 형식·새 .hwpx·로그(compiled/conversion-observed)로 판정
[온라인 목록] GUI 시작 시 verified-builds.json 다운로드(HTTPS, 30초, 재시도)
              → ECDSA 확인(도메인 분리) → 만료 확인 → 캐시보다 새 발급분만 저장
```

### 저장 방식

`%LOCALAPPDATA%\HwpSaveHook\`의 작은 텍스트 파일을 쓴다. 쓰기는 모두 `WriteSettingAtomic`(임시 파일 → `File.Replace`, 일시 오류 시 최대 5회 재시도)을 거친다. v1.7.0에서 `approved-builds.txt`, `seen-builds.txt`, `conversion-alert-ack.txt`, `verified-builds.json`(캐시), `self-test\` 폴더가 추가됐다. 실행 로그는 `logs\hwp-*.log`이며, 14일 또는 200개를 넘으면 정리한다. DB는 없다.

### 외부 의존성

GitHub raw(`latest.json`, `verified-builds.json`), GitHub Releases(ZIP), 설치된 한글(실행·COM 오토메이션), Windows 레지스트리(HKCU 파일 연결). NuGet 런타임 의존성은 없다.

---

## 3. Audit Coverage & Limitations

### 확인한 모듈

- **전문 열람:** `SaveHookLauncher.cs`, `SaveSelfTest.cs`, `SignedBuildCatalog.cs`, `RejitStatus.cs`, `MainWindow.Builds.cs`, `SelfTestCommand.cs`, `publish-builds.yml`, `updates/verified-builds.txt`·`.json`
- **v1.7.0 diff 전체:** `TransparentRunner.cs`, `App.xaml.cs`, `MainWindow.Launch/Scan/xaml.cs`, `LauncherWindowController.cs`, `SaveHookSettings.cs`, `HangulProcesses.cs`, `UpdateInstaller.cs`, `InstallDiagnostics.cs`
- **부분 열람:** `HwpBuildInspector.cs`(추가 변환 경로 탐지 640-760행), 프로파일러(`Initialize`의 환경변수·이벤트 마스크, `ModuleLoadFinished`, ReJIT 콜백, 변환 감지), `LauncherCli.cs`(plan/launch), `SettingsCommands.cs`(approve/revoke), `MainWindow.Update.cs`(`CheckForUpdate`), `UpdateInstaller.Download`
- 이전 감사 문서(`PROJECT_AUDIT.md` v1.6.0판, `PROJECT_AUDIT_4.md`)의 "결함 아님" 판정은 다시 심사하지 않았다. v1.7.0이 바꾼 지점만 대조했다.

### 분석 도구

- **CodeGraph:** 세션 시작 시 훅이 넣어 준 `codegraph_explore` 컨텍스트(`UpdateResilienceTests.RunPlanTests`, `FileIdentity` 등)를 참고했다. 호출 관계는 `grep`(호출 지점 전수)과 직접 열람으로 확인했다. 예: `CreatePlan`/`CreateUserPlan`의 모든 호출자(GUI 6곳, `TransparentRunner` 2곳, CLI 2곳), `SignedBuildCatalog.Refresh` 호출자(GUI 1곳, CLI 1곳), `SaveSelfTest` 사용처, `ObserveBuild` 호출 순서.
- `git diff d3808b0 a69202b`로 v1.7.0 변경 범위를 확정했다.

### 수행한 테스트

| 명령 | 결과 |
|---|---|
| `private/toolchain/dotnet-10.0.404/dotnet.exe build private/save-hook/launcher -c Release -r win-x64` | 성공 |
| `dotnet run --project private/save-hook/launcher.tests -c Release -- --cli <dotnet> <hwp-save-hook.dll>` | **493/493 passed, 0 failed, 4 skipped** |
| 실행 뒤 `git status --short` | 변경 없음 |

### 실행하지 않은 것

- GUI 실행, 실제 한글 실행·저장, 자가 진단 실기, 온라인 목록 실다운로드는 하지 않았다. ISSUE-001·002는 코드의 실행 순서로 확정했다. 화면 관찰로 재현하지는 않았다.
- `Build-Local.ps1` 전체(프로파일러 빌드, GUI 게시, `--smoke`)는 실행하지 않았다. 이번 감사는 제품 코드를 바꾸지 않아 기존 산출물과 차이가 없다.
- `%LOCALAPPDATA%\HwpSaveHook`의 실제 사용자 데이터(자가 진단 사본 등)는 열람하지 않았다.

### 한계

이 PC에는 한글 2022 `12.0.0.4645`만 있다. 2024 `13.0.0.4288`의 저장 경로 정적 분석(`VERSION-COMPATIBILITY.md`)은 재현하지 않았다. 변환 감지(`ShowHwpxConvertedMessage` JIT)가 실제 강제 변환 때만 발생하는지는 실기 확인이 필요하다(§5 가설).

---

## 4. Findings

### [ISSUE-001] 런처 시작 시 "한글이 업데이트됐습니다" 안내가 바로 덮이고, 안내했다고 기록돼 다시 나오지 않는다

- **위치:**
  - [MainWindow.Scan.cs:192](private/save-hook/gui/MainWindow.Scan.cs#L192) `ShowPlan` → `NotifyBuildChange`
  - [MainWindow.Scan.cs:154-164](private/save-hook/gui/MainWindow.Scan.cs#L154-L164) `Scan`이 `ShowPlan` 직후 `ActivityStatus`를 덮어씀
  - [MainWindow.Builds.cs:72-82](private/save-hook/gui/MainWindow.Builds.cs#L72-L82) `NotifyBuildChange`
  - [SaveHookSettings.cs:161-193](private/save-hook/core/Platform/SaveHookSettings.cs#L161-L193) `ObserveBuild`
  - [TransparentRunner.cs:114-120](private/save-hook/core/Execution/TransparentRunner.cs#L114-L120)
- **심각도 및 우선순위:** Low / P2. 안내만 사라진다. 저장 형식 판정과 후킹 여부에는 영향이 없다. 다만 v1.7.0이 내세운 "한컴 업데이트 대응" 안내가 주 경로에서 사실상 동작하지 않고, 고치기도 쉽다.
- **신뢰도:** Confirmed. 실행 순서로 확인했다. GUI를 띄워 관찰하지는 않았다.
- **문제 및 발생 조건:** 한컴 업데이트로 `Hwp.exe`의 SHA-256이 바뀐 뒤의 흐름이다.
  1. **런처 창:** `Window_Loaded` → `Scan` → `ShowPlan(plan)`([154행](private/save-hook/gui/MainWindow.Scan.cs#L154))이 실행된다. `NotifyBuildChange`가 `ObserveBuild`를 부른다. `ObserveBuild`는 새 SHA를 `seen-builds.txt`에 **먼저 기록**하고 이전 이름을 돌려준다. 그러면 `ActivityStatus`에 "한글이 업데이트됐습니다(이전 → 새). … [저장 자가 진단…]으로 확인해 보세요"가 들어간다.
  2. 같은 `Scan`이 바로 [162-164행](private/save-hook/gui/MainWindow.Scan.cs#L162-L164)에서 `ActivityStatus`를 "한글을 열 수 있습니다." 또는 실행 중 한글 안내로 바꾼다. 경로를 골라야 하는 경우에는 [158행](private/save-hook/gui/MainWindow.Scan.cs#L158)이 바꾼다. 둘 사이에는 `GetState` 대기 하나뿐이어서 사용자는 안내를 거의 볼 수 없다.
  3. 다음 시작부터는 `ObserveBuild`가 같은 SHA로 보고 `null`을 돌려준다. 안내는 다시 나오지 않는다.
  4. **문서 더블클릭:** `TransparentRunner`도 [114행](private/save-hook/core/Execution/TransparentRunner.cs#L114)에서 항상 `ObserveBuild`를 불러 기록한다. 그러나 결과는 일반 모드 확인 창([120행](private/save-hook/core/Execution/TransparentRunner.cs#L120))에서만 쓴다. 새 빌드가 그대로 후킹되면 확인 창이 뜨지 않는다(온라인 목록에 있거나, 전역 실험 스위치가 ON이거나, 이미 승인된 경우). 스위치가 OFF이거나 강제 변환이 없는 빌드여도 확인 창이 뜨지 않는다. 이런 경우에는 아무것도 보여 주지 않은 채 "안내함"으로 기록된다.
- **실제 영향:** 사용자는 한글이 바뀐 사실과 "처음 한 번은 자가 진단으로 확인"하라는 권고를 받지 못한다. 특히 전역 실험 스위치를 켠 사용자가 문제다. 새 compatible 빌드가 확인 창 없이 실험 후킹되는데 자가 진단 권고도 없다. 한글 안 경고 창과 다음 시작 시 알림 같은 변환 감지 안전망은 따로 동작하므로 데이터 영향은 제한적이다.
- **코드·테스트 근거:** `UpdateResilienceTests`의 "build change: …" 5건은 `ObserveBuild`의 기록·반환 의미와 문구만 검증한다. "transparent: the normal-mode dialog leads with the build change"는 확인 창이 뜨는 경우만 다룬다. GUI 배선(표시 직후 덮어쓰기)과 "확인 창 없이 기록만 하는 경로"를 검증하는 테스트는 없다.
- **반증 검토 및 보호 장치:**
  - `CheckForUpdate(userInitiated: false)`는 새 버전이 있을 때만 문구를 쓴다. 문제는 `Scan` 자체의 덮어쓰기다. 업데이트 확인과는 관계없다.
  - `RefreshPlanAsync`·경로 선택 등 다른 `ShowPlan` 경로에서는 안내가 남을 수 있다. 하지만 같은 SHA는 이미 시작 시 기록됐으므로 안내가 나오지 않는다.
  - 빌드 상태 줄(`BuildStatus`)과 [이 빌드에 실험 적용] 버튼은 새 빌드의 판정을 계속 보여 준다. 승인이 필요한 빌드는 사용자가 결국 알아챈다. 그래서 Low로 분류했다.
- **호출 관계 및 영향 범위:** `Window_Loaded` → `Scan` → `ShowPlan` → `NotifyBuildChange` → `SaveHookSettings.ObserveBuild`. `TransparentRunner.RunAsync` → `TransparentOperations.ObserveBuildDefault` → `ObserveBuild`. CLI는 `ObserveBuild`를 부르지 않는다. 쓰는 파일은 `seen-builds.txt` 하나다.
- **권장 수정 방향:**
  1. "관찰"과 "안내 완료"를 나눈다. 예를 들어 `seen-builds.txt`에 SHA와 함께 "안내 미완료" 표시를 남긴다. 사용자가 실제로 본 시점(GUI에 표시가 유지된 뒤, 또는 확인 창 표시 뒤)에 지운다.
  2. GUI에서는 `Scan`이 끝난 뒤 한 번만 빌드 변경 안내를 표시한다. 실행 중 한글 안내와 함께 보여 주거나 우선한다. 업데이트 결과·변환 경고와의 우선순위는 `Window_Loaded`에서 정한다.
  3. 더블클릭 경로는 확인 창을 띄우지 않는 경우 기록하지 않는다. 그러면 다음에 런처를 열 때 안내할 수 있다.
- **회귀 테스트:**
  - 입력: `seen-builds.txt`에 경로 P의 이전 SHA A가 있다. 계획 SHA는 B이고 후킹 가능(온라인 목록 일치)이다. 더블클릭 경로를 실행한다.
  - 기대: 확인 창 없이 연다. 이후 GUI 시작 경로의 안내 조회는 "A → B"를 돌려준다.
  - GUI 배선은 `ActivityStatus` 결정 로직을 `LauncherWindowController`의 순수 함수로 빼서 검사한다. 입력은 빌드 변경, 실행 중 한글 상태, 변환 알림, 업데이트 결과의 조합이다. 기대는 빌드 변경 문구가 결과에 남는 것이다.

### [ISSUE-002] 저장 자가 진단이 사용자 문서 복사본을 지우지 않는다. 진단을 시작하지 못한 경우에도 남는다

- **위치:**
  - [SaveSelfTest.cs:73-90](private/save-hook/core/Execution/SaveSelfTest.cs#L73-L90) `Prepare`
  - [SaveSelfTest.cs:172-196](private/save-hook/core/Execution/SaveSelfTest.cs#L172-L196) `RunAsync`
  - [MainWindow.Builds.cs:156-169](private/save-hook/gui/MainWindow.Builds.cs#L156-L169) `SelfTest_Click`
  - [SelfTestCommand.cs:72-75](private/save-hook/launcher/SelfTestCommand.cs#L72-L75)
- **심각도 및 우선순위:** Low / P2.
- **신뢰도:** Confirmed. 실행 경로로 확인했고, 삭제 코드가 없음을 전수 검색으로 확인했다.
- **문제 및 발생 조건:**
  1. `Prepare`는 고른 `.hwp`를 `%LOCALAPPDATA%\HwpSaveHook\self-test\<yyyyMMdd-HHmmss-fff>\save-self-test.hwp`로 복사한다.
  2. 이 폴더를 지우는 코드는 저장소 어디에도 없다(`SaveSelfTest`·`DefaultRoot` 사용처 전수 확인). `RunAsync`는 통과해도 로그만 지운다([194행](private/save-hook/core/Execution/SaveSelfTest.cs#L194)).
  3. 순서도 문제다. GUI와 CLI는 `Prepare`를 **먼저** 부르고 `RunAsync`를 그다음에 부른다. 그래서 다음 경우에도 사본이 남는다.
     - 후킹할 수 없는 빌드: `RunAsync`가 `NotHooked`로 바로 돌아온다.
     - 한글이 이미 실행 중: `Launch` → `StartSingleInstance`가 `HangulAlreadyRunningException`을 던진다.
     - 작업 취소: 이 경우는 한글이 사본을 연 상태일 수 있어 보존이 맞다.
- **실제 영향:** 진단할 때마다 사용자가 고른 문서 전체가 사본으로 쌓인다. 기관 문서일 수 있다. 사본은 사용자 프로필 안에 있어 다른 사용자에게 노출되지는 않는다. 그러나 사용자는 원본을 지우거나 옮겨도 사본이 남는다는 사실을 모른다. 대용량 문서라면 디스크도 계속 쓴다. 원본은 바뀌지 않는다.
- **코드·테스트 근거:** "self-test: the copy lives in its own folder and the original is untouched", "self-test: an unhooked plan is not launched"는 사본 생성과 비실행만 확인한다. 정리 여부는 검증하지 않는다. 문서([VERSION-COMPATIBILITY.md:231](docs/VERSION-COMPATIBILITY.md#L231))는 사본을 만드는 위치는 적지만 남는다는 사실은 적지 않았다.
- **반증 검토 및 보호 장치:**
  - 실패 판정(`ConvertedToHwpx`, `HookNotReached` 등)에서는 사본이 증거 파일(`EvidencePath`)로 쓰이므로 보존하는 것이 맞다.
  - 한글이 아직 사본을 열고 있으면 삭제가 실패할 수 있다. 그래서 통과 직후 정리할 때와 오래된 폴더를 정리할 때 모두 실패를 허용해야 한다.
  - 로그(`RejitLog.Prune`)·업데이트 작업 폴더·내보내기 임시 파일에는 정리 경로가 있다. 이 폴더에만 없다.
- **호출 관계 및 영향 범위:** GUI [저장 자가 진단…] 또는 CLI `self-test` → `SaveSelfTest.Prepare` → `RunAsync`. 다른 기능은 이 폴더를 쓰지 않는다.
- **권장 수정 방향:**
  1. `plan.Hooked`와 실행 중 한글 여부를 `Prepare` **전에** 확인한다(GUI·CLI 공통).
  2. 통과(`Passed`)와 미실행(`NotHooked`, 실행 중 거부)이면 작업 폴더를 지운다.
  3. 실패 판정이면 보존하고, 결과 문구에 사본 위치와 "확인 후 지워도 된다"를 적는다.
  4. 시작 시 `RejitLog.Prune`처럼 14일이 지난 `self-test\*` 폴더를 정리한다(사용 중인 파일은 건너뜀).
  5. 문서에 보존 정책을 적는다.
- **회귀 테스트:**
  - 입력: `Hooked=false` 계획과 HWP 원본. 기대: `NotHooked`이고, 작업 루트에 새 폴더가 없다.
  - 입력: 통과 조건(로그 `il-installed`·`compiled`, 사본이 HWP로 변경됨). 기대: `Passed`이고 사본 폴더가 삭제된다.
  - 입력: `ConvertedToHwpx`. 기대: 사본이 보존되고 `EvidencePath`가 존재한다.
  - 입력: 작업 루트에 수정 시각이 15일 전인 폴더와 1일 전인 폴더. 기대: 정리 후 15일 전 폴더만 지워진다.

### 4.1 검토했으나 결함으로 분류하지 않은 항목

| 의심 지점 | 확인 결과 |
|---|---|
| 온라인 목록만으로 아무 빌드나 후킹될 위험 | 목록 항목도 파일에서 읽은 MVID·토큰이 같아야 한다. `HasCompatibleTarget`(대상 메서드+IL 지문), 추가 변환 경로 없음, apphost 아님도 필요하다([SaveHookLauncher.cs:375-378](private/save-hook/core/Execution/SaveHookLauncher.cs#L375-L378)). 프로파일러는 compatible 모드로 토큰·MVID를 다시 대조한다. 서명은 업데이트 매니페스트와 도메인 문자열로 분리된다(테스트 "an update manifest signature is not accepted as a catalog"). **보호됨** |
| 온라인 목록 롤백·변조 | 캐시보다 발급 시각이 같거나 이른 목록은 저장하지 않는다(만료된 캐시도 비교). 변조·만료 캐시는 빈 목록으로 처리해 내장 목록만 쓴다. 다운로드는 HTTPS 전용, 64KB 제한, 30초 제한, 재시도한다. **보호됨** |
| 두 런처가 동시에 목록을 갱신할 때 이전 목록이 덮어쓸 수 있음 | 두 프로세스가 서로 다른 시점의 목록을 받고, 각자 비교한 뒤 늦게 쓰는 쪽이 이길 수 있다. 그러나 둘 다 유효하게 서명된 미만료 목록이고, 다음 갱신 때 바로잡힌다. 게시 직후 몇 초 안에만 생기는 창이다. **영향 무시 가능** |
| `approved-builds.txt`·`seen-builds.txt` 읽고-고치고-쓰기 경합 | 잠금 없이 읽고 고쳐 쓴다. 여러 문서를 동시에 열면 같은 SHA를 같은 값으로 쓰므로 결과가 같다. 서로 다른 설치본을 동시에 승인해야만 한 줄을 잃을 수 있는데, 현실적인 사용 경로가 아니다. **결함 아님** |
| `CreateStartInfo`가 상속 환경의 `HWP_SAVEHOOK_TARGET_MVID`·`HWP_SAVEHOOK_ALERT`를 지우지 않음([SaveHookLauncher.cs:579-582](private/save-hook/core/Execution/SaveHookLauncher.cs#L579-L582)) | 후킹하지 않는 실행에서는 프로파일러가 로드되지 않는다. verified 모드의 프로파일러는 MVID 변수를 읽지 않는다. compatible 모드는 MVID를 읽은 빌드에서 항상 새 값으로 덮어쓴다. 런처 자신의 환경에 이 변수가 있을 때만 의미가 있다. 사용자가 직접 설정하지 않는 한 그런 일은 없다. **위생 수준**이다. 다른 `HWP_SAVEHOOK_*` 변수와 맞춰 함께 지우는 것을 권장한다 |
| 변환 감지가 NGEN 이미지 때문에 누락될 가능성 | 프로파일러가 `COR_PRF_DISABLE_ALL_NGEN_IMAGES`를 설정한다. 모든 메서드가 JIT되므로 `JITCompilationStarted`가 첫 호출에서 발생한다. **보호됨** |
| 변환이 감지된 한글 창에 문서가 들어감 | `HangulProcesses`가 `ConversionObserved`를 미적용(`instanceUnhooked`)으로 분류한다. 더블클릭하면 확인 창이나 거부로 이어진다. **보호됨** |
| 자가 진단 중 한글이 이미 실행 중 | `SaveHookLauncher.Launch`의 `StartSingleInstance`가 거부하고, GUI·CLI가 각각 안내한다(사본 잔존은 ISSUE-002). **동작 정상** |
| CLI·GUI·더블클릭의 판정 불일치 | GUI(`CreatePlan` → `CreateUserPlan`), 더블클릭(`CreateUserPlan`), CLI(`CreatePlan`에 승인 함수·캐시 목록 전달)가 같은 입력을 쓴다. **일치** |
| 승인한 빌드가 다른 경로로 HWPX를 만드는 경우 | 추가 변환 경로가 있으면 `EvaluateStructure`가 승인 여부보다 먼저 거부한다(테스트 "neither approval nor the catalog hooks a build with another conversion path"). **보호됨** |

---

## 5. Potential Functional Gaps

### 확인된 공백

- **자가 진단 사본의 보존 정책이 없다** (ISSUE-002).
- **빌드 변경 안내가 주 경로에서 보이지 않는다** (ISSUE-001).

### 가능성 높은 공백(Likely)

- **온라인 검증 목록은 런처 창을 열 때만 갱신된다.** 호출자는 GUI `Window_Loaded`와 CLI `builds-refresh` 둘뿐이다. 문서 더블클릭·바탕화면 아이콘만 쓰는 사용자에게는 세 가지가 생긴다.
  1. 새로 검증된 빌드가 전달되지 않는다.
  2. 캐시가 최대 180일 뒤 만료되면 그 목록으로 후킹하던 빌드가 확인 창 경로로 바뀐다.
  3. 목록에서 빌드를 **빼도**(철회) 기존 캐시가 만료될 때까지 계속 후킹된다.

  문서([VERSION-COMPATIBILITY.md:232](docs/VERSION-COMPATIBILITY.md#L232))는 "런처 창을 열 때"라고 정확히 적었다. 따라서 문서 불일치가 아니라 설계상 공백이다. 현재 목록이 비어 있어(`"builds": ""`) 지금 당장의 영향은 없다. 철회 수단이 필요해지는 시점에 대비해, 더블클릭 경로에서도 백그라운드로 갱신하는 방안을 검토할 만하다. 예: 하루 한 번, 실패는 무시.
- **여러 문서를 한꺼번에 열면 일반 모드 확인 창이 문서마다 뜬다.** 설치본 선택 창은 `WithChoiceLock`으로 한 번만 뜬다. 그러나 `ConfirmNormalMode`는 잠금 밖에서 각 런처 프로세스가 띄운다([TransparentRunner.cs:116-130](private/save-hook/core/Execution/TransparentRunner.cs#L116-L130)). 한컴 업데이트 직후 문서 여러 개를 열면 같은 질문이 여러 번 뜬다. 답을 섞으면 이렇게 된다. 먼저 [고정 없이 열기]로 연 한글이 뜬 뒤 다른 창에서 [실험 적용]을 고르면, 고정 없는 창이 실행 중이라는 확인이 한 번 더 뜬다. 안전 장치(확인 창)는 동작하므로 데이터 위험보다는 사용성 문제다. 이 동작은 v1.7.0 전부터 있었다. v1.7.0이 선택지를 셋으로 늘려 순서의 영향이 커졌다.

### 검증이 필요한 가설(Speculative)

- **자가 진단의 "저장 중 고정 실행" 판정은 저장 시점과 연결돼 있지 않다.** `compiled`는 ReJIT 요청 뒤 대상 메서드가 **처음 호출될 때** 한 번 기록된다. `Evaluate`는 이 기록이 프로세스 수명 중 어디에 있든 `Applied`로 본다([RejitStatus.cs:212-242](private/save-hook/core/Execution/RejitStatus.cs#L212-L242)).
  - 문서는 4288의 저장 경로가 모두 `ConvertToHwpxPath`를 거친다고 분석했다.
  - 만약 문서 열기·자동 저장(백업) 같은 다른 경로도 이 메서드를 부르는 빌드가 있다고 하자. 그러면 사용자 저장이 확인된 경로 밖으로 가더라도 `hook-not-reached` 대신 통과할 수 있다.
  - 확인 방법: 실기에서 문서를 열기만 하고 저장하지 않은 채 로그에 `compiled`가 생기는지 본다. 자동 저장 간격을 짧게 두고도 확인한다.
- **`ShowHwpxConvertedMessage`가 강제 변환 외 상황에서 호출되는지.** 사용자가 [다른 이름으로 저장]에서 HWPX를 직접 고를 때 이 안내가 호출된다면 오경보(한글 안 경고 창, 다음 시작 시 알림, 실행 중 창을 미적용으로 분류)가 생긴다. 정적 분석상 안내는 대상 메서드가 true를 반환할 때만 호출된다고 기록돼 있다. 실기 확인이 필요하다.
- 이전 감사에서 이어진 가설 2건(260자를 넘는 설치 경로에서 모듈 경로 판정, 내보내기 중 다른 창의 안내 문구)은 새 근거가 없어 그대로 둔다.

---

## 6. Documentation Mismatches

| # | 문서 | 내용 | 실제 코드 |
|---|---|---|---|
| 1 | [VERSION-COMPATIBILITY.md:227](docs/VERSION-COMPATIBILITY.md#L227) | "빌드가 바뀌면 런처 화면과 … 확인 창에 '이전 빌드 → 새 빌드'를 알립니다" | 런처 시작 시 바로 덮이고, 확인 창이 없는 더블클릭에서는 표시 없이 기록된다(ISSUE-001) |
| 2 | [VERSION-COMPATIBILITY.md:231](docs/VERSION-COMPATIBILITY.md#L231), [SaveSelfTest.cs:16](private/save-hook/core/Execution/SaveSelfTest.cs#L16)·통과 문구 | "저장하는 동안 HWP 저장 고정이 실행된 기록(`compiled`)" | 코드는 실행 이후 어느 시점이든 `compiled`가 한 번 있으면 인정한다. 저장 시각과 대조하지 않는다(§5 가설). 문구를 "이번 실행에서 HWP 저장 고정이 실행된 기록"으로 고치거나 코드를 보강해야 한다 |
| 3 | [VERSION-COMPATIBILITY.md:231](docs/VERSION-COMPATIBILITY.md#L231) | 사본 위치만 기재 | 사본이 영구히 남는다는 사실과 정리 방법이 없다(ISSUE-002) |
| 4 | [README.md](README.md) "실행 환경" | 배포 폴더 구성을 `HwpSaveHook.exe`, `.config`, `profiler\HwpSaveHookProfiler.dll`로 안내 | v1.7.0부터 `profiler\x64\HwpSaveHookProfiler.dll`도 배포한다(`Build-Local.ps1`, [BUILD.md:16](docs/BUILD.md#L16)). 64비트 한글에만 필요하다. 빠뜨려도 32비트 한글에는 영향이 없지만 목록은 실제 배포와 맞추는 것이 좋다 |

---

## 7. Recommended Fix Plan

### 즉시 수정(P2, 각 1~3시간)

1. **ISSUE-002**: 자가 진단 사전 확인 순서(후킹 가능·실행 중 한글을 `Prepare` 전에 확인), 통과·미실행 시 폴더 삭제, 오래된 폴더 정리, 문서 #3. 다른 항목에 의존하지 않는다. 난이도 낮음.
2. **ISSUE-001**: `ObserveBuild`를 "관찰"과 "안내 완료"로 분리. GUI 시작 문구의 우선순위 정리. 더블클릭 경로에서 표시하지 않으면 기록하지 않기. 문서 #1. `seen-builds.txt` 형식이 바뀐다. 기존 3열 형식은 "안내 완료"로 읽으면 하위 호환이 된다. 난이도 낮음~중간.

### 안정성 개선(P3)

3. 자가 진단 판정과 저장 시각의 관계를 정한다. 현재 `compiled`는 대상 메서드의 첫 호출 때 한 번만 기록되므로 저장 시각과 대조할 수 없다. 방법은 둘이다. 프로파일러가 대상 메서드 호출을 저장마다 기록하도록 보강하거나, 문구를 "이번 실행에서 실행된 기록"으로 낮춘다(문서 #2). 실기 확인(§5 가설 1) 결과에 따라 고른다.
4. `CreateStartInfo`의 환경 정리 목록에 `HWP_SAVEHOOK_TARGET_MVID`·`HWP_SAVEHOOK_ALERT`를 추가한다(§4.1, 위생). 난이도 매우 낮음.
5. README 배포 구성에 `profiler\x64` 추가(문서 #4).

### 구조 개선(선택)

6. 더블클릭 경로의 온라인 목록 백그라운드 갱신(하루 1회, 실패 무시). 목록 철회가 필요해지기 전에 마련한다.
7. 여러 문서 동시 열기에서 일반 모드 확인 창도 설치본 선택처럼 잠금 안에서 한 번만 묻기. 기다리는 쪽은 잠금 해제 뒤 승인 여부를 다시 읽어 계획을 재생성한다.

의존 순서: 1·2는 독립. 3은 실기 확인 뒤. 6·7은 1·2 이후 언제든.

---

## 8. Test Recommendations

### 단위

- `SaveSelfTest`: 미실행·통과·실패별 작업 폴더 보존/삭제(ISSUE-002 회귀 테스트 4건). 오래된 폴더 정리에서 사용 중 파일을 건너뛰는지.
- `ObserveBuild` 분리 후: "관찰만 함" 상태에서 GUI 조회가 이전 빌드를 돌려주고, "안내 완료" 뒤에는 `null`인지. 기존 3열 파일을 읽을 때의 호환성.
- `CreateStartInfo`: 부모 환경에 `HWP_SAVEHOOK_TARGET_MVID`가 있어도 후킹 없는 실행의 자식 환경에 남지 않는지.

### 통합(GUI 배선)

- 시작 시 `ActivityStatus` 결정을 순수 함수로 분리해 조합을 검사한다. 조합 요소는 빌드 변경, 실행 중 한글, 변환 알림, 직전 업데이트 결과, 새 버전이다(ISSUE-001).
- `TransparentRunner`: 후킹 가능한 새 빌드(온라인 목록 일치)를 확인 창 없이 연 뒤에도 빌드 변경 안내가 소비되지 않는지(가짜 `ObserveBuild` 대신 실제 설정 폴더 격리로).

### 동시성

- 두 프로세스가 동시에 `approve-build`·`revoke-build`를 실행하는 스트레스(현재는 결함 아님 판정, 회귀 방지용).
- 여러 문서 동시 열기에서 일반 모드 확인 창 횟수(구조 개선 7 적용 시).

### 플랫폼·E2E(한글 설치 PC에서 수동)

- 문서를 열기만 하고 저장하지 않은 채 로그에 `compiled`가 생기는지(§5 가설 1). 대상은 2022 `12.0.0.4645`와 2024 `13.0.0.4288`.
- [다른 이름으로 저장]에서 HWPX를 직접 골랐을 때 `conversion-observed`가 기록되지 않는지(§5 가설 2).
- 한컴 업데이트 모사: `seen-builds.txt`의 SHA를 다른 값으로 바꾼 뒤 런처를 열어 안내가 남는지(ISSUE-001 수정 확인).
- [MANUAL-VERIFICATION.md](docs/MANUAL-VERIFICATION.md)의 자가 진단 항목에 "통과 후 사본 폴더가 정리됨"을 추가한다.

---

## 9. Final Assessment

| 항목 | 평가 | 근거 |
|---|---|---|
| 기능 정확성 | 양호 | 후킹 판정 네 경로가 모두 파일 직접 분석으로 재검증된다. 이 판정은 GUI·CLI·더블클릭이 같은 함수를 쓴다. 결함은 안내 표시(ISSUE-001)와 정리(ISSUE-002)에 한정된다 |
| 안정성 | 양호 | 새 네트워크 호출(온라인 목록)은 기존 다운로드 경로의 제한 시간·재시도·HTTPS 검사를 재사용한다. 실패는 모두 내장 목록 동작으로 돌아간다. 새 설정 쓰기는 원자적 교체와 재시도를 쓴다 |
| 데이터 무결성 | 양호 | 원본 문서를 바꾸는 경로가 없다. 자가 진단은 사본만 연다. 사용자 데이터 손상 경로를 찾지 못했다 |
| 오류 복구 | 양호 | 설정·캐시를 읽지 못하면 안전한 기본값(승인 없음, 내장 목록만)으로 돌아간다. 변조·만료 캐시는 무시한다 |
| 호환성 | 양호(실기 범위 제한) | net48 GUI와 net10 CLI가 같은 코어를 쓴다. 실물 검사는 이 PC의 2022 빌드만 실행됐고, 3개 빌드는 건너뛰었다 |
| 테스트 신뢰도 | 양호 | 493건이 모두 통과했다. v1.7.0의 판정·서명·캐시·자가 진단 판정 로직은 단위 테스트가 촘촘하다. GUI 배선과 실행 순서는 비어 있어 이번 두 결함이 그 틈에 있다 |

### 가장 먼저 수정할 문제

1. **ISSUE-001**: 빌드 변경 안내의 소비·덮어쓰기. v1.7.0 기능이 주 경로에서 동작하지 않는다. 실험 스위치 사용자에게는 자가 진단 권고가 사라진다.
2. **ISSUE-002**: 자가 진단 사본 정리와 사전 확인 순서. 사용자 문서 사본이 계속 쌓인다.
3. **문서 #2와 §5 가설 1**: 자가 진단의 "저장 중 실행" 표현을 코드에 맞추고, 실기에서 `compiled` 발생 시점을 확인한다.


---

## 10. 조치 결과 (2026-12-10)

### 조치 내역

| 항목 | 상태 | 변경 |
|---|---|---|
| ISSUE-001 | 해결 | [SaveHookSettings.cs](private/save-hook/core/Platform/SaveHookSettings.cs): `ObserveBuild`는 빌드를 기록하되 알릴 변경을 `seen-builds.txt` 넷째 칸에 남긴다. 새 `AcknowledgeBuildChange`를 부를 때까지 같은 안내를 계속 돌려준다. 안내 전에 한 번 더 바뀌면 처음 이전 빌드 이름을 유지한다. v1.7.0의 세 칸 기록은 알림 완료로 읽는다(하위 호환). GUI([MainWindow.Builds.cs](private/save-hook/gui/MainWindow.Builds.cs), [MainWindow.Scan.cs](private/save-hook/gui/MainWindow.Scan.cs), [MainWindow.xaml.cs](private/save-hook/gui/MainWindow.xaml.cs)): `ShowPlan`은 안내를 준비만 하고, `Scan`의 마지막 상태 문구 앞에 붙여 보여 준 뒤 알림 완료로 기록한다. 시작할 때는 이어지는 업데이트 결과·변환 경고 문구에도 함께 붙이고, 새 버전 확인이 문구를 덮지 않게 한다. 더블클릭([TransparentRunner.cs](private/save-hook/core/Execution/TransparentRunner.cs)): 확인 창에 안내를 실었을 때만 알림 완료로 기록한다. 확인 창 없이 열리면 안내를 남겨 두어 다음에 런처 창을 열 때 보인다. 문구 결합은 `LauncherWindowController.JoinStatus`로 분리했다 |
| ISSUE-002 | 해결 | [SaveSelfTest.cs](private/save-hook/core/Execution/SaveSelfTest.cs): `CheckCanStart`가 사본을 만들기 **전에** 후킹 가능 여부와 실행 중 한글을 확인한다(GUI·CLI 모두 먼저 호출). `RunAsync`는 미후킹이거나 한글을 띄우지 못하면 작업 폴더를 지우고, 통과하면 지운다(`EvidencePath`는 null). 실패 판정은 확인용으로 남긴다. `Prepare`는 14일(`Retention`)이 지난 작업 폴더를 먼저 정리한다. 정리와 삭제는 `save-self-test.hwp`가 든 폴더만 대상으로 한다. GUI 실패 창에 보관 기간을 알린다. CLI JSON의 `copy`는 사본이 남은 경우에만 경로다 |
| 문서 #1~#4 | 해결 | [VERSION-COMPATIBILITY.md](docs/VERSION-COMPATIBILITY.md)(빌드 변경 안내 동작, 자가 진단 판정 표현·사전 확인·보관 정책), [README.md](README.md)(배포 구성에 `profiler\x64`), [BUILD.md](docs/BUILD.md)(`self-test` 사본 정책·`copy`), [MANUAL-VERIFICATION.md](docs/MANUAL-VERIFICATION.md)(통과 문구, 사본 삭제, 한글 실행 중 시작, 빌드 변경 안내 확인 2행 추가). 자가 진단 문구는 "저장하는 동안" 대신 "이번 실행에서"로 바꿨다 |
| §7-4 환경 정리 | 일부 반영 | [SaveHookLauncher.cs](private/save-hook/core/Execution/SaveHookLauncher.cs) `CreateStartInfo`가 상속된 `HWP_SAVEHOOK_TARGET_MVID`를 지운다. **`HWP_SAVEHOOK_ALERT`는 지우지 않는다.** 이 변수는 [VERSION-COMPATIBILITY.md](docs/VERSION-COMPATIBILITY.md)에 사용자 옵션(경고 창 끄기)으로 문서화돼 있어, 런처를 거쳐 한글에 전달돼야 한다. §4.1·§7의 권고는 이 범위로 정정한다 |
| §7-3 자가 진단 판정과 저장 시각 | 문구만 반영 | 판정 코드는 그대로 두고, 문구와 문서를 코드가 실제로 확인하는 범위("이번 실행에서")로 맞췄다. 프로파일러 보강 여부는 §5 가설 1의 실기 확인 뒤 정한다 |
| §7-6·7 (더블클릭 경로 목록 갱신, 일반 모드 확인 창 1회화) | 미조치 | 구조 개선 항목으로 남긴다. 현재 온라인 목록이 비어 있어 즉시 영향은 없다 |

푸시 전 검토에서 자가 진단 폴더의 재귀 삭제를 없앴다. 정리는 런처가 만드는 이름의 작업 폴더와 진단 산출물로 제한한다. 다른 파일·하위 폴더가 있거나 이번에 원본으로 고른 파일이 들어 있으면 보존한다. 새 진단은 고유한 작업 폴더를 사용하며 기존 타임스탬프 폴더도 정리 대상으로 인식한다. 런처에서 직접 한글 경로를 지정할 때도 빌드 변경을 상태 문구에 함께 표시한 뒤 기록한다.

### 추가·변경된 회귀 테스트([UpdateResilienceTests.cs](private/save-hook/launcher.tests/UpdateResilienceTests.cs))

- 빌드 변경: 확인 전까지 반복 안내, 다른 해시 확인은 안내 유지, 확인 뒤 사라짐, 두 번 업데이트 시 처음 이전 빌드 유지, v1.7.0 세 칸 기록 호환(기존 "once" 테스트는 새 의미로 교체)
- 상태 문구 결합(`JoinStatus`)
- 환경: 상속된 대상 MVID 제거, `HWP_SAVEHOOK_ALERT` 유지
- 자가 진단: 미후킹 계획의 사본 제거, 사본을 만들기 전 미후킹·실행 중 상태 확인, 통과 사본 정리, 실패 사본 보존, 보관 기간 경과 시 정리, 같은 이름의 외부 파일과 다른 파일이 든 작업 폴더 및 선택한 원본 폴더 보존
- 더블클릭: 확인 창에 안내를 실으면 알림 완료, 확인 창 없이 후킹해 열면 안내가 남음

### 검증

| 명령 | 결과 |
|---|---|
| `powershell.exe -NoProfile -File .\Build-Local.ps1` | 종료 코드 0. x86·x64 프로파일러 빌드·로드 검사, GUI 게시·`--smoke`, CLI 빌드 통과 |
| 빌드 스크립트의 런처 테스트 | **506/506 passed, 0 failed, 4 skipped**(미설치 한글 빌드 4건) |
| `git diff --check` | 공백 오류 없음 |

### 실행하지 않은 것

- GUI 실화면 확인, 실제 한글로 자가 진단·더블클릭 실행. [MANUAL-VERIFICATION.md](docs/MANUAL-VERIFICATION.md)에 추가한 행으로 수동 확인한다.
- 버전 올림과 릴리스 게시.

---

## 11. 후속 감사 및 `v1.7.1` 조치 (2026-12-11)

`origin/main` @ `f58e848` 기준으로 런타임 안정성·CLI 일관성·문서 정합성을 추가 점검해 아래 항목을 확인하고 `v1.7.1`에 반영했다.

### 추가 확인 및 조치 내역

| 항목 | 심각도·신뢰도 | 내용 및 조치 |
|---|---|---|
| `associate on` 비한글 기본 앱 부분 래핑 및 격리 테스트 실패 | High / Confirmed | PC의 `.hwp` 기본 앱(`UserChoice`/`UserChoiceLatest`)이 타 앱(예: `hop-desktop.exe`)이지만 `.hwpx` 등에 한글 ProgId가 남아 있을 때, [WindowsIntegration.cs](private/save-hook/core/Platform/WindowsIntegration.cs) `EnableAssociationCore`가 거부하지 않고 `.hwpx` 등만 감싸 `assoc-backup.txt`를 만들던 반면 `GetFileAssociationStatus`는 `.hwp`만 조회해 `OtherDefaultApp`/`Disabled`를 반환해 모순되었다(타 앱 PC에서 `CliTests` 격리 연동 2건 실패). `ShouldRejectAssociationForNonHangulDefault` 가드를 추가해 `.hwp` 기본 앱이 한글이 아니면 일관되게 거부하도록 수정했다. |
| CLI `self-test` `--profiler` 옵션 부재 | Medium / Confirmed | [SelfTestCommand.cs](private/save-hook/launcher/SelfTestCommand.cs)에 `--profiler DLL` 옵션이 없고 CLI 빌드 출력 폴더에는 `profiler\HwpSaveHookProfiler.dll`이 없어 CLI 단독 자가 진단이 항상 `profiler-missing`(`not-hooked`, 종료 코드 5)으로 실패했다. `--profiler` 옵션을 추가해 `CreateUserPlan`에 전달하도록 수정했다. |
| CLI `list`·`inspect` 온라인 목록 및 설정 경로 미반영 | Low / Confirmed | [InstallDiagnostics.cs](private/save-hook/launcher/InstallDiagnostics.cs)의 `list`와 `inspect`가 `HWPSAVEHOOK_SETTINGS_DIR`과 서명된 온라인 검증 빌드 목록(`SignedBuildCatalog`)을 반영하지 않아 `plan`과 `reason`이 달라질 수 있었다. 두 명령 모두 격리 설정 경로와 온라인 검증 목록(`distributedCatalog`)을 반영하도록 보강했다. |
| 문서·주석 동기화 | Low / Confirmed | [docs/BUILD.md](docs/BUILD.md)(`list`·`self-test --profiler`·`associate` 비한글 기본 앱 거부 안내), [docs/VERSION-COMPATIBILITY.md](docs/VERSION-COMPATIBILITY.md)(`[HWPX → HWP 변환…]` 버튼명 일치), [README.md](README.md) 및 [private/save-hook/README.md](private/save-hook/README.md)(`SaveSelfTest`·`SignedBuildCatalog`·x64 프로파일러 표기), [Program.cs](private/save-hook/launcher/Program.cs) 상단 사용법 주석을 코드와 일치시켰다. |
| 버전 올림 및 회귀 테스트 | — | [Directory.Build.props](private/save-hook/Directory.Build.props) 버전을 `1.7.1`로 올리고, [AuditHardeningTests.cs](private/save-hook/launcher.tests/AuditHardeningTests.cs)(비한글 기본 앱 거부 판정)와 [CliTests.cs](private/save-hook/launcher.tests/CliTests.cs)(`self-test --profiler` 파싱·사전 거부, `list`의 `HWPSAVEHOOK_SETTINGS_DIR` 반영)에 회귀 테스트 4건을 추가했다. |

### `v1.7.1` 검증

| 명령 | 결과 |
|---|---|
| `powershell.exe -NoProfile -File .\Build-Local.ps1` | 종료 코드 0 (x86·x64 프로파일러 빌드·프로브, `HwpSaveHook.exe` `1.7.1` 게시·`--smoke`, CLI 빌드 0경고·0오류 통과) |
| 빌드 스크립트의 런처 테스트 | **507/507 passed, 0 failed, 4 skipped** (미설치 한글 3건 + 비한글 기본 앱 PC 격리 연동 on/off 1건) |
