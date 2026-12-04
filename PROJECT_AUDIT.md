# Project Audit

감사 일시: 2026-12-04 / 기준 커밋: `93940e2` (v1.4.6)
감사 방식: 코드는 수정하지 않았다. 코드를 읽고 호출을 추적한 뒤 자체 테스트를 실행했다. 이전 보고서(`PROJECT_AUDIT.md` 구판, `PROJECT_AUDIT_4.md`)의 결론은 그대로 옮기지 않았고, 현재 코드에서 다시 확인했다.

## 1. Executive Summary

**프로젝트 전체 상태:** 양호하다. 핵심 경로인 실행 게이트, 업데이트 교체, 내보내기, 설정 저장, 연동 레지스트리에는 보호 장치(fail-safe, 원자 쓰기, 잠금)가 들어 있다. 자체 테스트 301개도 모두 통과했다(이번 감사에서 다시 빌드한 뒤 직접 실행).

**전체 위험도:** 낮음. 데이터 파괴나 광범위한 장애로 이어지는 결함은 찾지 못했다. 남은 이슈 2건은 모두 특정 조건에서만 나타난다.

**가장 중요한 문제:**

1. **[ISSUE-001] HWP 저장 모드를 꺼도 '다른 설치본 실행 중'이면 더블클릭한 문서가 열리지 않는다** (Medium / Confirmed). 이 차단은 후킹 안전장치인데, 후킹하지 않는 계획에도 똑같이 걸린다. 한글 2개 버전을 설치한 PC에서 선택하지 않은 쪽을 시작 메뉴로 띄워 두면, OFF 상태에서도 문서가 열리지 않고 안내 문구만 나온다. README FAQ의 "OFF면 더블클릭도 원래 한글 동작" 설명과 다르다.
2. **[ISSUE-002] 연결 백업을 재생성하는 경로에서 연동을 끄면, 시스템(HKLM) 열기 명령의 사본이 HKCU에 영구히 남는다** (Low / Likely). v1.4.6에서 들어간 백업 유실 대응 때문에 생긴 부작용이다. 해제 직후에는 동작이 같다. 하지만 나중에 한글을 다른 경로로 재설치하면 이 사본이 옛 경로를 가리켜 더블클릭이 실패할 수 있다. 테스트는 HKLM 명령이 없는 가짜 ProgId로만 이 분기를 확인한다.
3. **검증된 빌드가 하나뿐이다** (Confirmed Gap). 한글 2022 교육기관용 `12.0.0.4645` x86 하나다. 이전 감사에서 지적된 뒤로 바뀐 것이 없다.

**데이터 손상/유실 가능성:** 낮다. 사용자 문서를 건드리는 경로는 내보내기 하나뿐이다. 내보내기는 기존 파일 덮어쓰기를 거부하고(`File.Exists` 사전 검사, `FileMode.CreateNew` 임시 파일, 덮어쓰지 않는 `File.Move`), HWP 구조를 확인한 뒤에만 이름을 확정한다. 설치 폴더 교체는 journal·백업·commit/rollback 트랜잭션으로 보호된다. ISSUE-002는 레지스트리 설정이 낡는 문제이고, 문서 데이터와는 관계없다.

**가장 먼저 수정할 영역:** 투명 실행(`--open`)의 OFF 모드 동작(ISSUE-001), 연동 해제의 복원 규칙(ISSUE-002).

## 2. Project Understanding

### 목적

한글 2022 교육기관용·공공기관용은 `.hwp` 저장을 HWPX로 강제로 바꾼다. 이 프로젝트는 그 동작을 우회한다. 설치 파일은 건드리지 않고, 런처가 띄운 `Hwp.exe` 자식 프로세스에만 환경변수로 CLR 프로파일러를 붙인다. 프로파일러는 `Hwp.HwpFrame::ConvertToHwpxPath` 본문을 ReJIT으로 `return false`로 바꾼다. 부가 기능은 다음과 같다.

- HWPX→HWP 내보내기(한글 COM 오토메이션, 격리 워커)
- 바탕화면 바로가기와 HKCU 파일 연결 래핑
- 서명된 자동 업데이트

### 주요 entrypoint

| 진입점 | 위치 | 역할 |
|---|---|---|
| WPF GUI | `gui/App.xaml.cs` `App_Startup` → `MainWindow` | 일반 실행·설정·연동·업데이트·내보내기 UI |
| 투명 실행 | `--open` → `App.RunTransparentAsync` → `TransparentRunner.RunAsync` | 바로가기·문서 더블클릭 |
| 업데이트 도우미 | `--apply-update` / `--recover-update` → `App.ApplyUpdate` → `UpdateInstaller.Apply` / `RecoverAfterParentExit` | 부모 런처가 종료된 뒤 설치 폴더 교체·복구 |
| 내보내기 워커 | `--export-worker` → `HwpxExport.RunWorker` | STA COM 변환 격리 |
| 스모크 | `--smoke` → `CheckRuntimeFiles` + `new MainWindow(smoke: true)` | 설치·업데이트 검증 (생성자가 조기 반환해 부작용 없음을 확인) |
| CLI(개발용) | `launcher/Program.cs` → `LauncherCli.Run` | `plan`·`launch`·`inspect`·`list`·`export-hwp`·`update-*` |
| 프로파일러 | `profiler/HwpSaveHookProfiler.cpp` | `Initialize`(실행 파일명 확인) → `ModuleLoadFinished`(MVID·토큰 확인) → 워커 스레드 `RequestReJIT` → `GetReJITParameters`(IL 교체) |

### 핵심 모듈

| 영역 | 파일 | 책임 |
|---|---|---|
| 실행 계획·게이트 | `core/Execution/SaveHookLauncher.cs` | SHA-256 카탈로그·구조 판정 → `LaunchPlan`, 세션 뮤텍스 아래에서 자식 실행 |
| 투명 실행 | `core/Execution/TransparentRunner.cs` | 연동 복구 → 경로 확인 → 상태 정착 대기 → 확인 대화상자 → 설치 잠금 + 뮤텍스 아래 재검증 후 실행 → ReJIT 확인 |
| 설치 탐색 | `core/Discovery/HwpInstallations.cs` | 레지스트리·바로가기·고정 드라이브 탐색, 저장 경로 확인 |
| 실행 중 상태 | `core/Discovery/HangulProcesses.cs` | 모듈 스냅샷·ReJIT 로그로 `RunningHangulState` 판정 |
| ReJIT 로그 | `core/Execution/RejitStatus.cs` | PID와 시작 시각으로 로그 판독, 대기, 보존 정리 |
| 빌드 판별 | `core/Inspection/HwpBuildInspector.cs` | PE·메타데이터 직접 파싱, IL 호출 순서 지문 |
| 파일 판별 | `core/Inspection/SavedFileInspector.cs`, `FileIdentity.cs` | HWP5(CFB)·HWPX(ZIP) 후보 판정, 볼륨+파일 인덱스로 동일 파일 판정 |
| 설정 | `core/Platform/SaveHookSettings.cs` | `%LOCALAPPDATA%\HwpSaveHook\*.txt` 원자 쓰기, 공유 위반 시 재시도 읽기 |
| 연동 | `core/Platform/WindowsIntegration.cs` | ProgId 래핑, `assoc-backup.txt`, 전역 뮤텍스 직렬화 |
| 업데이트 | `core/Update/UpdateInstaller.cs`, `UpdateTransaction.cs`, `UpdateManifest.cs` | ECDSA 서명 검증, 다운로드, 스테이징, journal 트랜잭션 |

### 데이터 저장 방식

DB는 없다. 다음과 같이 파일과 레지스트리를 쓴다.

- `%LOCALAPPDATA%\HwpSaveHook\` 아래의 설정 텍스트(`save-mode.txt`, `compatible-mode.txt`, `hwp-path*.txt`, `assoc-backup.txt`), 실행 로그(`logs/`), 업데이트 스테이징(`updates/`), 내보내기 작업(`exports/`)
- 설치 폴더 안의 `.hwpsavehook-update` 트랜잭션 폴더와 `.hwpsavehook-update.lock`
- 레지스트리는 HKCU `Software\Classes\<ProgId>\shell\open\command`만 쓴다. HKLM은 읽기만 한다.

### 외부 의존성

`Hwp.exe`(x86 .NET Framework), 한글 COM(`HWPFrame.HwpObject`), Windows 레지스트리·Toolhelp·Shell, GitHub(`raw.githubusercontent.com` 매니페스트, 릴리스 ZIP), .NET Framework 4.8(GUI), .NET 10(CLI·테스트), MSVC x86(프로파일러).

### 핵심 실행 흐름

```text
[더블클릭] Explorer → HwpSaveHook.exe --open "%1" → App_Startup(CanRelaunch 확인)
  → TransparentRunner.RunAsync
      → RepairAssociation (전역 뮤텍스, HKCU 쓰기)
      → ResolveLaunchAsync (설정 파일 → 탐색 → SaveHookLauncher.CreatePlan: 해시·구조 게이트) [15초 제한]
      → ReadSettledStateAsync (HangulProcesses: 모듈 + ReJIT 로그) → 확인 대화상자
      → UpdateTransaction.UseRuntimeFiles (설치 공유 잠금) → LaunchTransparent (Local 뮤텍스 + 상태 재검증) → Process.Start(Hwp.exe, COR_* 환경변수)
      → RejitLog.WaitAsync [12초] → 전달 확인 → 종료 코드·알림

[GUI 한글 열기] Launch_Click → Start → 설정 재확인 → CreatePlan → UseRuntimeFiles → SaveHookLauncher.Launch(StartSingleInstance)
  → RejitLog.WaitAsync → ObserveCompilation(백그라운드)

[내보내기] Export_Click → HwpxExport.ExportAsync → 워커 프로세스(STA) → ValidatePaths → StartSingleInstance{COM Open/GetTextFile/Clear/Quit}
  → DecodeHwp → PublishHwp(임시 파일 → HWP5 구조 확인 → publish-gate 선점 → 덮어쓰지 않는 Move) → response

[업데이트] Check(서명·만료·버전) → Stage(다운로드·해시) → LaunchHelper → 부모 종료
  → Apply(lease·설치 잠금·EXE 동일성·다른 런처 확인·재검증) → StartSingleInstance{Recover → Replace(백업 → journal → 이동 → smoke → commit / rollback)}
```

## 3. Audit Coverage & Limitations

### 실제 확인한 주요 모듈

전체를 읽은 파일:

- `core/` `SaveHookLauncher.cs`, `TransparentRunner.cs`, `HwpxExport.cs`, `RejitStatus.cs`, `HangulProcesses.cs`, `UpdateInstaller.cs`, `UpdateTransaction.cs`, `UpdateManifest.cs`, `WindowsIntegration.cs`, `SaveHookSettings.cs`, `FileIdentity.cs`, `SavedFileInspector.cs`
- `gui/` `App.xaml.cs`, `MainWindow.xaml.cs`, `MainWindow.Launch.cs`, `MainWindow.Update.cs`, `MainWindow.Scan.cs`, `MainWindow.Documents.cs`
- `launcher/` `LauncherCli.cs`, `Program.cs`, `ExportCommand.cs`
- `profiler/HwpSaveHookProfiler.cpp`
- 빌드·배포: `gui/HwpSaveHook.Gui.csproj`, `Directory.Build.props`, `Build-Local.ps1`

일부만 읽은 파일:

- `HwpInstallations.cs`: 탐색, 경로 확인, 선택 로직
- `HwpBuildInspector.cs`: 이미지 읽기, 의미 지문
- `release.yml`: ZIP 구성
- 테스트: `TransparentRunnerTests.cs`, `IntegrationTests.cs`(연동 부분), `Program.cs`(진입)

문서: `README.md` 전체, `docs/BUILD.md`의 동작 설명 절, 이전 감사 보고서 2건.

`CLAUDE.md`와 `AGENTS.md`는 저장소에 없다. 루트와 `private/save-hook`을 모두 확인했다.

### CodeGraph로 분석한 호출 관계

이번 세션에서는 CodeGraph MCP(`codegraph_explore`)를 쓸 수 있었다. 다만 대부분의 확인은 파일을 직접 열어서 했고, CodeGraph는 다음 호출 관계와 영향 범위(blast radius)를 확인하는 데 썼다.

- `UpdateTransaction.Replace` → (오류 시) `Recover` → `Resolve` → `RejectReparsePoint`. `Replace`의 호출자는 `UpdateInstaller.Apply`와 테스트 전용 `ReplaceFiles`이고, `Recover`의 호출자는 6곳이다.
- `UseRuntimeFiles` 호출자 3곳: `MainWindow.Launch.Start`, `TransparentRunner`, 테스트. CLI `launch`는 이 함수를 호출하지 않는다(grep으로도 확인).
- `ResolveLaunchPath` ← `TransparentOperations.Default`. `FindPreferred` ← GUI `Start`, `LauncherCli`, `InstallDiagnostics`. `InspectWithTimeoutAsync` 호출자는 9곳이다.
- `EnableAssociationCore` ← `EnableFileAssociation`, `RepairAssociationCommands`(← `RepairFileAssociation` ← GUI `RefreshIntegrationStatus`, `TransparentRunner.RepairAssociation`). `DisableAssociationCore` ← `DisableFileAssociation` ← GUI `AssocChanged`.
- `ValidateTransparentState` ← `LaunchTransparent`의 `beforeStart`, 테스트.

### 실행한 테스트

로컬 툴체인 `private/toolchain/dotnet-10.0.404`(오프라인 NuGet 캐시)로 CLI와 테스트 프로젝트를 Release로 다시 빌드했다. 경고와 오류는 모두 0개였다. 그다음 자체 스위트를 실행했다.

```text
hwp-save-hook-tests.exe --cli <toolchain>\dotnet.exe <launcher bin>\win-x64\hwp-save-hook.dll
(DOTNET_ROOT=로컬 툴체인. 시스템에 .NET 10 런타임이 없어 처음 실행은 exit 131로 실패했고, 환경변수를 지정해 다시 실행했다.)
결과: 301/301 passed, 0 failed. exit=0
```

GUI(`HwpSaveHook.Gui`) 게시, x86 프로파일러 빌드, `--smoke`, `Build-Local.ps1`은 이번에 실행하지 않았다. 빌드 산출물(`bin/`)만 갱신됐고 `git status`는 깨끗하다.

### 확인하지 못한 환경·외부 서비스

- 실제 한글(`Hwp.exe`, COM 오토메이션)이 이 PC에 없다. 그래서 저장 형식 실기, 내보내기 실기, ReJIT 실기는 확인하지 못했다.
- GitHub 업데이트 서버 E2E와 릴리스·재서명 워크플로의 실제 실행(서명 키 필요)
- 여러 한글 설치본이 공존하는 실제 PC (ISSUE-001은 코드 흐름으로만 확정했다)

### 분석상의 한계

- `HwpBuildInspector`의 PE·메타데이터 파서 내부와 `HwpInstallations`의 레지스트리 탐색 세부(`AddHancomRegistry`, `AddInstalledProducts`)는 이전 감사 범위로 두고 다시 정독하지 않았다.
- `tools/inspect_format.py`, `UpdateCommands.cs`, `InstallDiagnostics.cs`는 개발용 도구라 프로덕션 위험 판정에서 뺐다.

### 반증으로 제외한 후보

아래 후보는 코드를 확인한 결과 실제 문제가 아니었다.

| 후보 | 반증 근거 |
|---|---|
| CLI `launch`가 설치 잠금(`UseRuntimeFiles`)을 거치지 않는다 | 실제로 거치지 않는다(이전 보고서의 "CLI도 잠금 사용" 기술은 틀렸다). 하지만 CLI는 개발용이고, 업데이트가 교체하는 배포 ZIP(`release.yml`의 `dist`)에 들어 있지 않다. 자기 `bin` 폴더의 프로파일러를 쓰므로 업데이트 교체와 경합하지 않는다. |
| 업데이트 smoke(`--smoke`)가 `incoming` 경로에서 실행되면서 연동 레지스트리를 그 경로로 다시 쓴다 | `MainWindow(smoke: true)`는 `InitializeComponent` 직후 반환해 `RefreshIntegrationStatus`를 부르지 않는다. 창을 띄우지 않으므로 `Window_Loaded`도 발생하지 않는다. |
| v1.4.6에서 백그라운드로 옮긴 연동 복구가 사용자의 OFF 토글과 경합한다 | 복구와 해제 모두 `WithAssociationLock`(전역 뮤텍스) 안에서 opt-in 파일을 다시 읽는다. 해제가 먼저 끝나면 복구는 아무것도 하지 않는다. 컨트롤 갱신은 UI 스레드에서 현재 레지스트리를 다시 읽는다. |
| 업데이트 중 더블클릭이 새 EXE와 옛 EXE를 섞는다 | 새 `--open` 프로세스는 `HasPendingRecovery` 때문에 복구 도우미로 빠진다. 도우미는 `Acquire`(배타 잠금, 10초)로 Apply가 끝날 때까지 기다린다. 실행 중인 EXE를 교체하지 못하면 rollback으로 수렴한다. 설치가 섞이는 상태는 없다. |
| 내보내기 시간 초과와 워커 이름 확정이 경합한다 | 부모가 종료하기 전에 `publish-gate`를 `CreateNew`로 선점하고, 워커는 Move 직전에 같은 게이트를 잡아야 한다. 결과가 불확실하면 사용자에게 대상 파일을 확인하라고 안내한다. |
| ReJIT 로그의 PID 재사용 | `ReadStatusForStart`가 로그 줄 시각을 프로세스 시작 시각 이후로 거른다. 테스트 "reused PID does not inherit an older failed record"가 통과했다. |

## 4. High-Risk Issues

### [ISSUE-001] HWP 저장 모드 OFF(또는 후킹 불가 계획)에서도 '다른 설치본 실행 중'이면 문서를 열지 않는다

- **위치:** `private/save-hook/core/Execution/TransparentRunner.cs` `RunAsync` 97–102행 / `private/save-hook/core/Execution/SaveHookLauncher.cs` `ValidateTransparentState` 371–372행(`LaunchTransparent`의 `beforeStart`에서 호출)
- **우선순위:** Medium
- **신뢰도:** Confirmed (코드 흐름이 결정적이다. 단, 한글 2개가 설치된 실물 PC에서 재현하지는 않았다.)
- **문제:** `OtherInstallation` 판정은 지정 경로가 아닌 다른 한글이 같은 세션에서 실행 중이라는 뜻이다. 이 판정이 나오면 `RunAsync`는 `plan.Hooked`나 `useHook`과 상관없이 문서를 넘기지 않고 끝난다. 반환값은 `TransparentResult(0, ..., "선택한 경로와 다른 한글이 실행 중입니다…")`다. `ValidateTransparentState`도 `hooked`를 보기 전에 `OtherInstallation`이면 예외를 던진다. 이 차단은 "후킹 안 된 창으로 문서가 넘어가 HWPX로 저장되는 것"을 막기 위한 장치다. 그런데 후킹하지 않는 계획에는 지킬 대상이 없으므로, 문서를 못 여는 기능 실패만 남는다.
- **발생 조건:** 아래가 모두 맞을 때 발생한다.
  1. 더블클릭 연동을 켰다.
  2. 다음 중 하나다. (a) **HWP 저장 유지 OFF** (b) 미지원 빌드라 일반 모드 확인에 동의함(`ConfirmNormalMode`)
  3. PC에 한글 설치본이 2개 이상이고, 지정하지 않은 쪽 한글이 실행 중이다(예: 2020 + 2022 공존, 시작 메뉴로 2020을 띄움).
- **영향:** 사용자가 `.hwp`를 더블클릭해도 문서가 열리지 않고 안내 창만 뜬다. 연동을 켠 사용자에게 OFF 스위치는 "원래 한글 동작"으로 돌아가는 수단인데, 이 조건에서는 그 수단이 듣지 않는다. 데이터 손상은 없다.
- **근거:**
  - `TransparentRunner.cs:97-102`: `running == OtherInstallation`이면 무조건 반환한다. 바로 아래의 `ShouldAskNormalMode`·`ShouldAskUnverified`는 `plan.Hooked`를 보지만, 이 분기는 보지 않는다.
  - 상태를 읽는 쪽도 막지 않는다. `ReadSettledStateAsync`는 후킹하지 않는 계획일 때도 `HangulProcesses.GetStateForPath(plan.HwpPath)`를 호출하고, `GetState`는 `selectedPath`와 다른 실행 파일을 만나면 `OtherInstallation`을 반환한다(`HangulProcesses.cs:102-103`).
  - `SaveHookLauncher.cs:371`: `if (current == RunningHangulState.OtherInstallation) throw …`. 이 검사가 `hooked` 조건보다 앞에 있다.
- **반증 확인:**
  - (1) 상위 caller에서 OFF 모드를 따로 처리하는가 → 아니다. `App.RunTransparentAsync`는 결과를 표시하기만 한다.
  - (2) 의도된 설계인가 → README 81행에 "선택한 경로와 다른 한글이 실행 중이면 그 한글을 닫아야 합니다"라는 일반 문구가 있다. 그러나 같은 README의 FAQ(125행)는 "OFF로 바꾸면 … `.hwp` 더블클릭 모두 원래 한글 동작으로 열립니다"라고 한다. 테스트도 후킹 계획(`HookedPlan()`)과 `OtherInstallation` 조합만 확인한다(`TransparentRunnerTests.cs:110-115`). OFF 계획 조합은 테스트되지 않았다.
  - (3) 현실성 → 공공·교육기관에서 여러 버전을 함께 설치하는 경우는 프로젝트 문서(`VERSION-COMPATIBILITY.md`, 설치 선택 UI)가 직접 지원 대상으로 다룬다.
- **호출/영향 범위:** `App_Startup`(`--open`) → `TransparentRunner.RunAsync` → `ops.ReadSettledStateAsync` → `HangulProcesses.WaitForSettledStateForPath` / `GetStateForPath`. 그리고 `UseRuntimeFiles` → `SaveHookLauncher.LaunchTransparent` → `beforeStart` → `ValidateTransparentState`. 영향은 바로가기와 문서 더블클릭(투명 실행)에 한정된다. GUI [한글 열기]는 `StartSingleInstance`로 실행 중인 한글이 있으면 항상 막는데, 이건 문서화된 별개 정책이다.
- **권장 수정 방향:**
  - `OtherInstallation` 차단을 `plan.Hooked`일 때만 적용한다. `RunAsync`의 분기와 `ValidateTransparentState` 첫 줄을 모두 `hooked && current == OtherInstallation`으로 바꾼다.
  - 후킹하지 않는 계획이면 지정한 `Hwp.exe`를 그대로 실행해 한글의 단일 인스턴스 동작에 맡긴다.
  - 그대로 막기로 한다면 README FAQ 125행을 그 정책에 맞게 고친다.
- **필요한 회귀 테스트:**
  - Unit: `RunAsync(UnhookedPlan(), useHook:false, settled=OtherInstallation)`이면 `ExitCode == 0`, `NoticeMessage is null`, 실행 콜백이 1회 호출된다.
  - Unit: `ValidateTransparentState(hooked:false, OtherInstallation, null)`이면 예외가 나지 않는다.
  - Regression: 기존 `HookedPlan` + `OtherInstallation`은 계속 안내와 함께 종료한다.

### [ISSUE-002] 연결 백업 재생성 경로에서 해제하면 HKLM 열기 명령의 사본이 HKCU에 남는다

- **위치:** `private/save-hook/core/Platform/WindowsIntegration.cs` `EnableAssociationCore` 498–506행(재생성), `DisableAssociationCore` 603–614행(복원)
- **우선순위:** Low
- **신뢰도:** Likely (코드 동작은 결정적이다. 실제로 피해가 나려면 이후 한글 재설치·경로 변경이 필요한데, 이 부분은 재현하지 않았다.)
- **문제:**
  - 평소 경로에서는 백업의 `PreviousCommand`가 래핑 직전의 **HKCU** 값이다. 대개 `null`이고, 그러면 해제할 때 HKCU 키를 지워 HKLM 기본값이 다시 보이게 된다.
  - v1.4.6에서 추가된 분기(이미 래핑돼 있는데 백업 항목이 없는 경우)는 `ReadMachineCommand(progId)`, 즉 **HKLM** 명령 문자열을 `PreviousCommand`로 기록한다.
  - 그러면 해제할 때 `SetValue(null, previous)`로 HKLM 문자열이 HKCU에 쓰인다. 이후 HKLM이 바뀌어도(한글 재설치, 다른 경로에 업그레이드) HKCU 사본이 HKCR 병합 뷰에서 우선하므로 옛 실행 파일을 계속 가리킨다.
- **발생 조건:** 다음 둘 중 하나로 재생성 분기에 들어간 뒤 연동을 끈다. 그 뒤 같은 ProgId(`Hwp.Document.96` 등 버전 공통 ProgId 포함)를 쓰는 한글을 다른 경로에 재설치하거나 업그레이드한다.
  - (a) 런처 폴더를 옮기거나 다른 사본에서 실행했고, `%LOCALAPPDATA%\HwpSaveHook`(백업 파일)이 지워진 상태에서 연동을 다시 켰다. 이때 상태가 `PointsElsewhere`·`OtherDefaultApp`이라 스위치가 OFF로 보이므로 ON으로 켜게 된다.
  - (b) 이전 버전이 따옴표 없는 `%1`로 래핑한 ProgId인데 백업 항목이 없고, 자동 복구(`RepairAssociationCommands`)가 그 ProgId를 다시 썼다.
- **영향:** 연동을 끈 뒤 한글을 재설치하면, 해당 ProgId 문서를 더블클릭할 때 "파일을 찾을 수 없음"으로 열리지 않을 수 있다. 사용자는 레지스트리를 직접 고치거나 연동을 다시 켰다 꺼야 한다(다시 켰다 끄면 이번에는 HKCU 값이 `PreviousCommand`로 기록돼 같은 사본이 남는다). 문서 데이터와는 관계없다.
- **근거:**
  - `WindowsIntegration.cs:503`: `backup.Add(new AssociationBackup(progId, ReadMachineCommand(progId), false));`
  - `WindowsIntegration.cs:605-609`: `PreviousCommand`가 문자열이면 HKCU에 그대로 쓴다.
  - `docs/BUILD.md`는 "연동을 끌 때는 이 런처가 만든 기본값을 제거하고 이후 다른 앱이 설정한 값은 보존합니다"라고 설명한다. 재생성 경로는 제거가 아니라 새 값을 고정한다.
- **반증 확인:**
  - (1) 테스트 → `IntegrationTests.cs:228-237`은 이 분기를 확인한다. 하지만 HKLM 명령이 없는 테스트 전용 ProgId를 쓰므로 `ReadMachineCommand`가 `null`이 되고, 결국 키 삭제 경로만 검증된다. HKLM 명령이 있는 실제 분기는 테스트되지 않았다.
  - (2) 해제 직후 동작 → 문자열이 같아서 즉시 고장 나지는 않는다. 그래서 Low로 판정했다.
  - (3) 발생 빈도 → 백업 유실과 연동 재활성화가 겹쳐야 하므로 드물다. 이 판정 때문에 Medium이 아니라 Low로 두었다.
- **호출/영향 범위:** GUI `AssocChanged` → `EnableFileAssociation` → `EnableAssociationCore`. `RefreshIntegrationStatus`(시작·창 활성화) / `TransparentRunner.RepairAssociation`(모든 `--open`) → `RepairFileAssociation` → `RepairAssociationCommands` → `EnableAssociationCore`(repairTargets). 해제는 GUI `AssocChanged` → `DisableFileAssociation` → `DisableAssociationCore`.
- **권장 수정 방향:**
  - 백업 형식에 "원본을 모름(재생성)" 표시를 추가한다. 재생성 항목은 해제할 때 기존처럼 `DeleteKeyAndEmptyParents`로 지워 HKLM으로 되돌린다.
  - 래퍼를 만들 때만 `ReadMachineCommand`를 쓰고, 백업의 `PreviousCommand`에는 HKCU 원래 값(`null`)을 기록한다. HKCU에서 감싸기 전 값을 알 수 없다면 `null`이 HKLM 폴백과 같은 의미다.
- **필요한 회귀 테스트:**
  - Integration: 테스트 루트에 가짜 "machine 명령"을 공급하는 주입점(예: `Func<string, string?> machineCommand`)을 만든다. 래핑 → 백업 삭제 → 재활성화 → 해제 순서로 실행한 뒤 HKCU `command` 키가 **존재하지 않음**을 단언한다.
  - Regression: 백업이 있는 평소 경로에서는 해제 후 HKCU에 원래 사용자 값이 그대로 남는다(기존 테스트 유지).

## 5. Potential Functional Gaps

- **Confirmed Gap: 검증된 빌드가 하나뿐이다.** `HwpBuildCatalog.Verified`와 `profiler/Target.h`의 `VERIFIED_TARGETS`가 한글 2022 교육기관용 `12.0.0.4645` x86 한 줄이다. 다른 빌드는 실험 모드(구조 지문 + 사용자 opt-in)나 일반 실행만 쓸 수 있다. 확대하려면 실물 한글에서 `inspect` 값을 수집해야 한다.
- **Likely Gap: 여러 문서를 동시에 열 때 설치 선택 창이 문서마다 뜬다.** 설치본이 둘 이상이고 아직 선택 이력이 없으면, `TransparentRunner.RunAsync`는 프로세스 간 조정 없이 `interaction.ChooseInstallation`을 호출한다(어떤 뮤텍스보다도 앞이다). 탐색기에서 문서 N개를 한꺼번에 열면 선택 창도 N개 뜬다. 창마다 다른 설치본을 고르면 마지막 선택이 저장되고, 앞서 띄운 한글과 경로가 달라 일부 문서가 ISSUE-001 경로로 거부될 수 있다. 처음 쓸 때 한 번만 생기는 UX 문제라 이슈로 올리지 않았다.
- **추정: 투명 실행에 진행 표시가 없다.** `--open` 경로는 창을 띄우지 않는다. 최악의 경우 경로 확인 15초, 상태 정착 8초, 잠금·뮤텍스 각 5초, ReJIT 12초, 최종 상태 8초가 차례로 걸릴 수 있다. 그동안 아무 표시가 없으면 사용자가 다시 더블클릭할 수 있다. 실제 체감 시간은 실물 환경에서 재지 않았다.
- **추정: 자동 선택 선호가 없으면 더블클릭할 때마다 전체 탐색을 한다.** `ResolveLaunchPath`는 `automatic`일 때만 탐지 경로 캐시(`hwp-path-detected.txt`)를 쓴다. 설치본이 하나뿐이고 아무 설정도 하지 않은 사용자는 매번 레지스트리·고정 드라이브 탐색과 SHA-256 해시를 수행한다. 이 동작은 `BUILD.md`에 적혀 있어 버그는 아니고 성능 관점의 보완점이다.

## 6. Documentation Mismatches

- **README FAQ(125행) vs ISSUE-001:** "OFF로 바꾸면 … `.hwp` 더블클릭 모두 원래 한글 동작으로 열립니다"라고 하지만, 다른 설치본이 실행 중이면 OFF에서도 열리지 않는다.
- **docs/BUILD.md(연동 해제 설명) vs ISSUE-002:** "연동을 끌 때는 이 런처가 만든 기본값을 제거"한다고 하지만, 백업 재생성 경로는 HKLM 사본을 HKCU에 쓴다.
- **이전 `PROJECT_AUDIT.md`(구판, 이 문서로 대체)의 사실 오류:** "`SaveHookLauncher.Launch` 호출자 … `LauncherCli`(launch) — 둘 다 `UpdateTransaction.UseRuntimeFiles` 안에서 호출"이라고 적었으나, CLI는 이 함수를 호출하지 않는다. 실제 위험은 없다(§3 반증 표 참고). 기록을 바로잡기 위해 남긴다.
- **작업 지침 파일 부재:** 감사 절차가 요구한 `CLAUDE.md`·`AGENTS.md`가 저장소에 없다. 기능 문제는 아니다.
- 그 밖에 대조한 항목은 코드와 일치했다: README의 상태 문구 표, 업데이트 흐름과 만료·재서명, 로그 보존(14일·200개), 설정 파일 위치, 타임아웃(8초/15초/12초), 내보내기 취소·무덮어쓰기, BUILD.md의 다중 문서 정착 대기(10초 창·8초 대기).

## 7. Recommended Fix Plan

### Phase 1 — Immediate

해당 없음. 데이터 손상, 핵심 기능 광범위 장애, 심각한 보안·동시성 문제는 찾지 못했다.

### Phase 2 — Stability

1. **ISSUE-001:** `OtherInstallation` 차단을 후킹 계획에만 적용한다(`TransparentRunner.RunAsync`, `ValidateTransparentState`). 정책을 유지하기로 하면 README FAQ를 고친다.
2. **ISSUE-002:** 재생성 백업 항목에 "원본 모름" 표시를 추가하고, 해제할 때 HKCU 키를 지워 HKLM으로 폴백한다. 테스트에 machine 명령 주입점을 만든다.
3. 동시 다중 문서 열기의 설치 선택을 직렬화한다. 예를 들어 선택 창을 띄우기 전에 이름 있는 뮤텍스를 잡고, 잡은 뒤 `hwp-path.txt`를 다시 읽어 이미 선택됐으면 창을 띄우지 않는다.

### Phase 3 — Structural

1. 투명 실행 진행 표시: 일정 시간(예: 2초)이 지나도 결과가 없을 때만 작은 진행 창을 띄운다.
2. 검증 빌드 확대: 2018·2020·2024 실물에서 해시·MVID·토큰을 모아 `HwpBuildCatalog`·`Target.h`에 추가한다(코드 변경 범위가 좁다).
3. 단일 설치 환경의 탐지 캐시: 자동 선택 선호가 없어도, 설치본이 하나뿐이면 탐지 경로 캐시를 쓰도록 검토한다(캐시 경로의 실행 파일 존재·해시를 다시 확인하는 조건으로).

실제 코드는 수정하지 않았다.

## 8. Test Recommendations

- **Unit — ISSUE-001**
  - 입력: `TransparentLaunchResolution(UnhookedPlan(), UseHook:false, …)`, `settled = OtherInstallation`
  - 기대: `ExitCode 0`, `NoticeMessage null`, `LaunchTransparent` 대체 콜백 1회 호출
  - 같은 입력에 `ConfirmNormalMode = true`인 미지원 계획(`UseHook:true`, `Hooked:false`)도 같은 결과
- **Unit — ISSUE-001 회귀:** `HookedPlan()` + `OtherInstallation`이면 기존처럼 "다른 한글" 안내와 함께 종료(현행 테스트 유지). `ValidateTransparentState(true, OtherInstallation, null)`은 계속 `HangulAlreadyRunningException`.
- **Integration — ISSUE-002:** 테스트 레지스트리 루트에서 machine 명령 `"C:\Old\Hwp.exe" "%1"`을 주입한다. 다음 순서로 실행한다.
  1. 래핑(백업 생성)
  2. `assoc-backup.txt` 삭제
  3. `EnableFileAssociation` 재실행
  4. `DisableFileAssociation`

  기대: HKCU `…\<ProgId>\shell\open\command` 기본값이 **없음**(키 삭제), `GetFileAssociationStatus == Disabled`.
- **Integration — 연동 평소 경로 회귀:** HKCU에 사용자 명령 `"D:\User\Hwp.exe" "%1"`이 있는 상태에서 켜고 끄면 그 값이 그대로 복원된다.
- **Concurrency — 다중 문서 선택 창:** 가짜 `ITransparentInteraction` 3개로 `RunAsync`를 동시에 실행하고, 설치 후보는 둘(`Choices.Count == 2`)로 둔다. 기대(수정 후): `ChooseInstallation` 호출 1회, 나머지 2개는 저장된 경로를 재사용한다.
- **End-to-End(수동, 한글 2개 설치 PC)**
  - OFF 모드에서 2020을 시작 메뉴로 띄운 뒤 2022로 지정된 `.hwp`를 더블클릭한다. 기대(수정 후): 문서가 열린다.
  - ON 모드에서 같은 조작을 한다. 기대: 안내 후 열지 않는다.
- **Regression — 업데이트 트랜잭션(현행 통과 유지):** smoke 실패 시 전체 rollback, journal 기록 후 강제 종료 시 다음 시작에서 복구, 분할 런처 Core DLL 복원 순서.
- **Platform-specific:** 지정 경로를 8.3 짧은 이름이나 SUBST 드라이브로 저장한 상태에서 같은 한글이 실행 중이면 `GetStateForPath`가 `OtherInstallation`이 아닌 상태를 돌려준다. `FileIdentity.SameFile`의 볼륨·인덱스 비교로 보장되는지 확인한다(SUBST 실물 1건 추가).

## 9. Final Assessment

| 항목 | 평가 | 근거 |
|---|---|---|
| Functional Correctness | **Good** | 게이트가 실패하면 일반 실행이나 거부로만 빠진다. 301/301 통과. ISSUE-001은 특정 조합(OFF + 다른 설치본 실행 중)에서만 문서가 열리지 않는다. |
| Runtime Stability | **Good** | 잠금 순서(설치 잠금 → 세션 뮤텍스)가 모든 실행 경로에서 같다. 대기마다 상한이 있고, UI 차단 I/O는 백그라운드로 옮겨져 있다. |
| Data Integrity | **Good** | 내보내기는 덮어쓰지 않고, 업데이트는 journal 트랜잭션, 설정은 원자적으로 교체된다. ISSUE-002는 레지스트리 설정이 낡는 문제로, 문서 데이터와는 관계없다. |
| Error Resilience | **Good** | 공유 위반 재시도, 좀비·PID 재사용 방어, 취소·시간 초과 후 결과 불확실 안내, 복구 도우미 재시도 루프를 갖췄다. |
| Cross-platform Robustness | **Acceptable** | Windows 전용 설계라 Linux/macOS는 대상이 아니다. Windows 안에서는 8.3·SUBST·정션·인용 규칙·세션 격리를 처리한다. 다중 설치본 공존 환경(ISSUE-001, 선택 창 중복)은 다듬을 여지가 있다. |
| Test Confidence | **Acceptable** | 자체 스위트는 넓고 안정적이다(301건, 외부 의존 없음). 하지만 이번 두 이슈가 놓인 조합(OFF 계획 + `OtherInstallation`, HKLM 명령이 있는 백업 재생성)은 테스트되지 않았다. 실물 한글 검증은 수동 체크리스트에 의존한다. |

**실제로 먼저 수정할 문제 3개:**

1. **[ISSUE-001]** OFF 모드(후킹하지 않는 계획)에서 '다른 설치본 실행 중' 차단 해제 (또는 README FAQ 정정)
2. **[ISSUE-002]** 백업 재생성 항목을 해제할 때 HKLM 사본 대신 키를 삭제하도록 수정 + machine 명령 주입 테스트
3. **다중 문서 동시 열기의 설치 선택 창 직렬화** (Potential Functional Gaps 2번 항목)

## 10. Follow-up — 감사 이후 조치 결과

이 절은 위 감사가 끝난 뒤 진행한 수정과 검증을 기록한다. 위 1~9절은 감사 시점 상태 그대로 둔다.

### 수정한 항목

| 항목 | 조치 | 위치 |
|---|---|---|
| ISSUE-001 | '다른 설치본 실행 중' 거부를 후킹하는 계획(`plan.Hooked`)에만 적용한다. OFF나 승인된 일반 모드에서는 그대로 연다. | `core/Execution/SaveHookLauncher.cs` `ValidateTransparentState`, `core/Execution/TransparentRunner.cs` |
| ISSUE-002 | 백업을 다시 만들 때 원래 값을 `null`(HKCU 값 없음)로 기록한다. 해제하면 HKCU 키를 지워 HKLM 시스템 기본값으로 돌아간다. | `core/Platform/WindowsIntegration.cs` `EnableAssociationCore` |
| Gap 2 (선택 창 중복) | 설치 선택을 세션 뮤텍스 `Local\HwpSaveHook.InstallChoice` 안에서 한다. 락을 얻은 뒤 다른 런처가 이미 저장한 선택이 있으면 창을 띄우지 않는다. 대기 한도는 5분이다. | `TransparentRunner.cs` (`TransparentOperations.WithChoiceLock`, `HasPathPreference`, `RunWithChoiceLock`) |
| Gap 3 (진행 표시 없음) | 2초가 지나도 끝나지 않으면 작은 진행 창을 띄운다. 확인 창이 떠 있는 동안에는 숨기고, 끝나면 닫는다. | `gui/TransparentProgress.cs`(신규), `gui/App.xaml.cs` |
| 실행 단계 주입 | `Launch`를 `TransparentOperations`에 넣어 OFF·일반 모드 열기 경로를 단위 테스트할 수 있게 했다. | `TransparentRunner.cs` |
| 한글 2024 `13.0.0.711` 판정 | 실설치본에 `ConvertToHwpxPath`도 에디션 판정도 없어 기존에는 `target-not-found`였다. 그래서 ON 상태로 더블클릭하면 매번 "HWPX로 바뀔 수 있습니다" 확인 창이 떴다. 대상 메서드가 없고 `Hwp.exe`·`HncOfficeModule.dll`에 HWPX 전환·에디션 판정 이름이 없으면 `no-forced-hwpx`로 판정해 확인 없이 일반 실행한다. 흔적이 있거나 판단할 수 없으면 기존처럼 `target-not-found`다. `inspect`·`list`에 `forcedHwpxCode`·`reason`을 출력한다. | `core/Inspection/HwpBuildInspector.cs`, `SaveHookLauncher.cs`, `TransparentRunner.cs` `ShouldAskNormalMode`, `launcher/InstallDiagnostics.cs` |
| 한글 2024 `13.0.0.4288` 지원 | 2026-11 업데이트 빌드에서 `ConvertToHwpxPath`가 `Hwp.HwpEditorFrame`으로 옮겨져 판정기·프로파일러가 찾지 못했다(`target-not-found`, 흔적 검사는 `forcedHwpxCode: true`로 확인 창 유지). 판정기와 프로파일러 모두 `HwpFrame`·`HwpEditorFrame` 두 타입을 찾고, 두 곳 모두에 있으면 적용하지 않는다. 실기 시험(ON 저장 HWP 유지, OFF 대조군 HWPX 전환, ON HWPX 유지, verified 모드 적용) 뒤 SHA-256·MVID·토큰을 두 카탈로그에 추가했다. | `HwpBuildInspector.cs` `TargetTypeNames`, `profiler/Target.h` `TARGET_TYPE_NAMES`·`VERIFIED_TARGETS`, `HwpSaveHookProfiler.cpp` `VerifyTarget`, `SaveHookLauncher.cs` `HwpBuildCatalog` |
| 문서 불일치 | README 더블클릭·FAQ, `docs/BUILD.md` 투명 실행과 연동 해제 설명, `docs/MANUAL-VERIFICATION.md` §5·§6 수동 검증 행을 바뀐 동작에 맞췄다. | 각 문서 |

### 추가한 테스트

- `TransparentRunnerTests`: OFF + 다른 설치본에서 열기, 일반 모드 승인 + 다른 설치본에서 열기, 후킹 + 다른 설치본 거부(실행 0회), 선택 락 안에서 선택, 다른 런처가 먼저 저장했을 때 창 생략, `RunWithChoiceLock` 대기·타임아웃·해제.
- `BuildInspectionTests`: `ValidateTransparentState(false, OtherInstallation, null)`가 예외를 던지지 않는다.
- `BuildInspectionTests`(2024): `no-forced-hwpx` 판정과 안내 문구, 흔적·판단 불가 시 `target-not-found` 유지, 에디션 모듈 유무·흔적별 `DetectForcedHwpxCode`, 대상 메서드가 있는 빌드는 검사하지 않음, 실설치본 2024 `13.0.0.711`의 판정과 확인 생략(설치돼 있지 않으면 SKIP). `TransparentRunnerTests`: `no-forced-hwpx` 계획은 일반 모드를 묻지 않는다.
- `BuildInspectionTests`(2024 업데이트): 카탈로그의 `13.0.0.4288` 항목, 실설치본이 `HwpEditorFrame`에서 대상을 찾고 verified 모드로 계획되는지, 타입 후보 목록, 런처 카탈로그와 `profiler/Target.h`의 MVID·토큰·타입 일치.
- `IntegrationTests`: 재생성 백업 항목의 `PreviousCommand`가 `null`이고, 해제 뒤 HKCU 명령 기본값이 남지 않는다.

### 검증 결과 (실제 실행)

- 빌드: launcher, launcher.tests, gui(Release) — 경고 0, 오류 0.
- `hwp-save-hook-tests.exe --cli <dotnet> <hwp-save-hook.dll>`: **321/321 통과**. 설치본이 `13.0.0.4288`로 업데이트되어 `13.0.0.711` 전용 검사 2개는 SKIP한다(기존 301 + 1차 조치 9 + 2024 대응 8 + 4288 대응 5 − SKIP 2). 로컬 툴체인 `private/toolchain/dotnet-10.0.404`를 `DOTNET_ROOT`로 지정해 실행했다. `--cli` 없이 돌리면 CLI 묶음을 빼고 294개다.
- 한글 2024 `13.0.0.4288` 실설치본: 다시 빌드한 x86 프로파일러로 ON 저장(HWP 유지, ReJIT `compiled`), OFF 대조군(HWPX 전환), ON HWPX 유지, verified 모드 적용, 오토메이션 내보내기를 확인했다.
- 한글 2024 `13.0.0.711` 실설치본(업데이트 전): `inspect`·`list`가 `no-forced-hwpx`로 판정했다. 2024 오토메이션으로 만든 HWPX를 `export-hwp`로 변환해 HWP 5 검사와 본문 왕복 확인을 통과했다. 자세한 기록은 `docs/VERSION-COMPATIBILITY.md`에 있다.
- GUI `--smoke`: 임시 배포 레이아웃(net48 exe + config + win-x64 프로파일러 DLL)에서 exit 0. 진행 창 생성·닫기 경로도 포함한다.
- 실물 한글이 필요한 항목(진행 창 실제 표시, 다중 문서 선택 창 1회, 백업 삭제 후 재연동·해제)은 실행하지 않았다. `docs/MANUAL-VERIFICATION.md`에 수동 검증 행으로 추가했다.

### 조치하지 않은 항목과 사유

- **Gap 1 (검증 빌드 1개):** 실물 한글 빌드에서 `inspect` 값을 모아야 한다. 코드만으로는 확대할 수 없다. 한글 2024 `13.0.0.711`은 후킹 대상 메서드가 없어 검증 목록에 넣지 않았다. 업데이트된 한글 2024 기관용 `13.0.0.4288`은 실기 시험을 거쳐 검증 목록에 추가했다(검증 빌드 2개). 새 문서 첫 저장과 서식 문서 저장은 수동 검증 항목으로 남아 있다.
- **Gap 4 (단일 설치 탐지 캐시):** 설정이 없는 사용자에게 캐시를 쓰면 설치본이 늘었을 때 선택 창을 띄우는 시점이 바뀐다. 동작 정책을 정하는 문제라 보류했다.
- **`CLAUDE.md`·`AGENTS.md` 부재:** 저장소 운영 방침의 문제라 만들지 않았다.
- 이 조치분은 v1.4.7로 릴리스한다.
