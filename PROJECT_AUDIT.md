# HwpLegacySave 프로젝트 기능 구현 및 런타임 안정성 감사 보고서

> 2026-12-16 공개 PR·이슈 재점검 및 최신 후속 작업은 [PR·이슈 종합 점검 및 후속 개발 계획](docs/PR-ISSUE-FOLLOWUP-2026-12-16.md)을 참고하세요.

- **작성일**: 2026-12-13
- **감사 기준 커밋**: `main` @ `9673fc0` (`v1.7.4`, `Directory.Build.props` Version `1.7.4`)
- **감사 범위**: 저장소 전체 — 네이티브 CLR 프로파일러(`profiler/`), 공용 코어(`core/`), WPF GUI 런처(`gui/`), CLI(`launcher/`), 형식 검사 유틸리티(`tools/inspect_format.py`), 테스트 스위트(`launcher.tests/`), 빌드·CI/CD 워크플로(`Build-Local.ps1`, `.github/workflows/*`), 공식 문서
- **조치 상태 (2026-12-13, `v1.7.5` 반영)**: 지적 6건(ISSUE-001~006), 기능 공백(GUI `Activated` 승인/목록 변경 반영·연동 복구 상태 병합·CLI `status` 시작 메뉴 항목·`shortcut create` `.lnk` 검증), 프로파일러 방어 보강(`m_info` 원자적 접근·`m_workerDone` 중복 생성 방지) 및 §6 문서 불일치 8건을 모두 수정하고 회귀·동시성·CLI 테스트 13건을 추가했다. `Build-Local.ps1` 재실행 결과 **551/551 통과, 0 실패, 4 스킵**(미설치 한글 2018·2024 실기 항목), x86/x64 프로파일러 프로브 PASS, GUI `--smoke` PASS. (특히 ISSUE-003 동시성 테스트 중 Windows `ReplaceFileW` 교체 찰나의 일시 `FileNotFoundException`·`UnauthorizedAccessException`을 실증 재현해 `SaveHookSettings.ReadSettingText`와 `SignedBuildCatalog.ReadCatalogText` 모두 보강했다.)

---

## 1. Executive Summary

### 전체 상태 및 위험도
- **전반적 완성도**: **양호 (전반적 위험도: Low–Medium)**
- 핵심 기능인 **HWP 저장 형식 유지(CLR ReJIT 프로파일링)**, **서명된 자동 업데이트 및 롤백 트랜잭션(ECDSA P-256 + SHA-256 + 저널 기반 복구)**, **HWPX→HWP 격리 워커 내보내기(원본·기존 출력 보존 + 게시 게이트)**, **파일 연결 백업/복원(HKCU `assoc-backup.txt`)**은 다중 안전장치와 fail-safe 원칙으로 견고하게 구현되어 있다.
- 기존 자동화 검증도 모두 통과한다:
  - 배포 GUI 스모크(`HwpSaveHook.exe --smoke`): **통과 (exit 0)**
  - 자체 테스트 스위트(`hwp-save-hook-tests`): **538/538 통과, 0 실패, 4 스킵** (스킵은 본 PC에 미설치된 한글 2018·2024 실설치본 대조 4건)
  - x86 / x64 네이티브 프로파일러 프로브(`InstantiateProbe.exe`): **모두 PASS (exit 0)**

### 실제 존재하는 주요 문제 (총 6건: Medium 4건, Low 2건)
- **Critical / High 결함 없음.**
- **Medium 4건 (모두 Confirmed)**:
  1. **[ISSUE-001]** 빌드별 실험 적용을 취소(`RevokeBuild`)해도 60초 결정 캐시(`normal-mode-decision.txt`)가 삭제되지 않아, 60초 내 문서 더블클릭 시 확인 없이 취소가 무력화되고 `approved-builds.txt`에 **영구 재승인**됨.
  2. **[ISSUE-002]** 64비트 관리 한글(`Uses64BitProfiler`) 실행 시 `HangulProcesses`가 로드된 프로파일러를 항상 x86 DLL(`DefaultProfilerPath`)과만 비교해 정상 후킹된 창을 **항상 `Unknown`으로 오판**함.
  3. **[ISSUE-003]** 서명된 온라인 검증 목록 캐시(`verified-builds.json`)가 v1.7.3의 `FileShare.Delete` 수정에서 누락되어 `File.ReadAllText`로 읽음 → 동시 백그라운드 갱신과 경합 시 공유 위반으로 캐시 유실(`null`) 또는 저장 실패 가능.
  4. **[ISSUE-004]** GUI 다중 HWPX→HWP 일괄 변환(`RunBatchExportAsync`)이 `HwpxExportResult.CleanupWarning`을 버려 백그라운드 한글 오토메이션 잔존 경고가 누락되고, 실패 시 진행 순번 표시(`done + 1`)가 어긋남.
- **Low 2건 (모두 Confirmed)**:
  5. **[ISSUE-005]** 진단·제보(`list`, `inspect`, `[빌드 정보 복사]`)가 `EvaluateStructure`에 `x64ProfilerAvailable`을 넘기지 않아 64비트 관리 빌드에서 모순된 `reason`을 출력하며, 자동 선택(`ChooseCandidate`)이 `additional-conversion-path` 빌드 및 온라인 검증 목록 우선순위를 반영하지 않음.
  6. **[ISSUE-006]** CLI `builds-*` 명령의 예외→종료 코드 매핑이 문서 계약과 어긋나고, CLI `self-test`가 배포 폴더가 아닌 CLI 출력 폴더에 `.hwpsavehook-update.lock`을 생성함.

### 데이터 손상 가능성
- **낮음(Low).**
  - 설치된 `Hwp.exe`와 시스템 파일은 읽기 전용으로만 접근하며 수정하지 않는다.
  - HWPX→HWP 변환은 임시 파일에 기록·구조 검증 후 `File.Move`로 게시하고 기존 출력 파일 덮어쓰기를 금지한다.
  - 설정 파일은 임시 파일 후 원자적 교체(`WriteSettingAtomic`)를, 업데이트는 백업·저널·스모크 검증·롤백 트랜잭션(`UpdateTransaction`)을 거친다.
  - 다만 **[ISSUE-001]**은 사용자가 취소한 실험 후킹을 60초 창 안에서 재활성화하므로 의도치 않은 실험 모드 실행 위험이 있고, **[ISSUE-004]**는 일괄 변환 후 잔존한 한글 오토메이션을 사용자가 인지하지 못하게 해 후속 작업 차단을 유발할 수 있다.

---

## 2. Project Understanding

### 목적
기관용(교육·공공기관용) 한컴오피스 한글(2018·2022·2024 등 .NET 기반 `Hwp.exe`)이 `.hwp` 문서 저장 시 강제로 `.hwpx`로 전환하는 동작을, 실행 파일·디스크 수정 없이 런처가 시작하는 `Hwp.exe` 자식 프로세스에만 CLR Startup Profiler를 연결해 `ConvertToHwpxPath`를 ReJIT(`ldc.i4.0; ret`)으로 무력화함으로써 `.hwp` 저장을 유지한다. 보조 기능으로 HWPX→HWP COM 오토메이션 변환, 저장 파일 형식 후보 확인, 저장 자가 진단, 바탕화면·시작 메뉴·문서 더블클릭 연동, 서명된 자동 업데이트 및 온라인 검증 빌드 목록을 제공한다.

### 프로젝트 구조
| 구성 요소 | 경로 | 대상 런타임 | 역할 |
|---|---|---|---|
| 공용 코어 | `private/save-hook/core/` | `net10.0-windows;net48` | `Inspection`(PE/IL·파일 형식·식별·제보), `Discovery`(설치 탐색·프로세스 감시), `Execution`(실행 계획·투명 실행·창 컨트롤러·COM 내보내기·ReJIT 로그·자가 진단), `Platform`(설정·Windows 연동), `Update`(서명·매니페스트·트랜잭션·온라인 빌드 목록) |
| WPF GUI 런처 | `private/save-hook/gui/` | `net48` (x64, 단일 관리 EXE) | `HwpSaveHook.exe`. `core/**/*.cs`를 직접 컴파일해 포함(복구 도우미가 별도 Core DLL 없이 동작). 일반 창, `--open` 투명 실행, `--export-worker`, `--apply-update`, `--recover-update`, `--smoke` 엔트리포인트 포함 |
| CLI | `private/save-hook/launcher/` | `net10.0-windows` | `hwp-save-hook`. 개발·자동화·릴리스 서명용(`plan`, `launch`, `inspect`, `list`, `export-hwp`, `status`, `mode`, `compatible`, `verify`, `shortcut`, `associate`, `approve-build`, `revoke-build`, `self-test`, `builds-*`, `update-*`) |
| 네이티브 프로파일러 | `private/save-hook/profiler/` | MSVC C++17 (x86 / x64 DLL) | `ICorProfilerCallback4` 구현. 대상 프로세스(`Hwp.exe`)·MVID·토큰·시그니처 재검증 후 워커 스레드에서 `RequestReJIT` 호출 및 `ShowHwpxConvertedMessage` 카나리아 감시 |
| 테스트 스위트 | `private/save-hook/launcher.tests/` | `net10.0-windows` | 외부 프레임워크 없는 자체 콘솔 테스트(`TestHarness`, 18개 테스트 파일) |
| 유틸리티·워크플로 | `tools/inspect_format.py`, `Build-Local.ps1`, `.github/workflows/*` | Python 3 / PowerShell / GitHub Actions | 오프라인 형식 검사, 로컬 빌드·프로브·스모크·테스트, CI/릴리스 서명/만료 갱신/카탈로그 게시 |

### 핵심 사용자 실행 흐름 (End-to-End)
1. **GUI 한글 실행**: `App_Startup` → `MainWindow` → `Scan` (`SaveHookSettings.ReadPathPreference` → `HwpInstallations.FindAll`/`ChoosePreferred` → `SaveHookLauncher.CreateUserPlan`) → 사용자 `[한글 열기]` 클릭 → `LauncherWindowController.EvaluateLaunchPrecheck` (외부 설정·바이너리 변경 재검사) → `UpdateTransaction.UseRuntimeFiles` (설치 폴더 공유 읽기 잠금 + 미완료 복구 차단) → `SaveHookLauncher.Launch` (`Local\HwpSaveHook.Launch` 뮤텍스 + `IsHangulRunningInSession`) → `Hwp.exe` 기동 + CLR 환경변수 주입 → `HwpSaveHookProfiler.dll` 로드/검증/`RequestReJIT` → `RejitLog.WaitAsync` / `ObserveCompilation` / `WaitForConversionAsync` 관찰.
2. **투명 실행(`--open`, 바로가기·문서 더블클릭)**: `App_Startup` (복구 대기 확인 → 필요 시 `LaunchRecoveryHelper`) → `TransparentRunner.RunAsync` → `RepairAssociation` → `ResolveLaunchAsync` (다중 설치본 시 `Local\HwpSaveHook.InstallChoice` 뮤텍스로 1회 선택) → `ObserveBuild` → 미지원 시 4초 제한 E-4 온라인 카탈로그 즉석 갱신(10분 쿨다운) → 필요 시 `WithNormalModeLock` + `normal-mode-decision.txt`(60초 재사용) 확인 창 → `ReadSettledStateAsync`(시작 중인 한글 최대 8초 대기) → `LaunchTransparent` → `WaitRejitAsync` 및 전달(`IsForwarded`) 판정.
3. **HWPX→HWP 내보내기**: `MainWindow.Documents` 또는 `ExportCommand` → `HwpxExport.ExportAsync` → `%LOCALAPPDATA%\HwpSaveHook\exports\<job>` 생성 + `lease` 잠금 → 자기 자신을 `--export-worker` STA 프로세스로 기동 → 워커 내부에서 `ValidatePaths` → `StartSingleInstance` → COM `HWPFrame.HwpObject(.2)` `Open`/`GetTextFile("HWP","")`/`Clear(1)`/`Quit()` → Base64 디코딩 → 임시 파일에 HWP 5 구조 재검증 → `publish-gate` 획득 후 `File.Move` 게시 → 응답 파일 원자적 기록.
4. **자동 업데이트 및 복구**: `UpdateInstaller.Check` (HTTPS 매 홉 검증 + ECDSA P-256 서명·만료·버전 비교) → `ValidateUpdatePreflight` → `Stage` (HTTPS ZIP 다운로드 + SHA-256·크기 검증) → `LaunchHelper` (현재 EXE를 `updates\update-*\helper\`로 복사 후 실행, 부모 종료) → `UpdateInstaller.Apply` (부모 종료 대기 + 설치 폴더 배타 잠금 + 설치 EXE 해시 재확인 + 타 런처 프로세스 차단 + 서명·ZIP 재검증 + 단일 핸들 추출 + 버전 일치·`--smoke` 검증) → `UpdateTransaction.Replace` (백업 → 저널 → `MoveFileEx` 교체 → 설치본 `--smoke` → 커밋 표식 → 정리; 실패 시 `Recover` 롤백).

### 저장 방식 및 외부 의존성
- **로컬 상태 저장**: `%LOCALAPPDATA%\HwpSaveHook\` 아래 평문/JSON 설정 파일(`save-mode.txt`, `compatible-mode.txt`, `hwp-path-preference.txt`, `hwp-path-detected.txt`, `approved-builds.txt`, `seen-builds.txt`, `conversion-alert-ack.txt`, `catalog-refresh-attempt.txt`, `normal-mode-decision.txt`, `assoc-backup.txt`, `verified-builds.json`) 및 하위 작업 폴더(`logs/`, `exports/`, `updates/`, `self-test/`).
- **레지스트리**: 현재 사용자 `HKCU\Software\Classes\<ProgId>\shell\open\command` 및 필요 시 `HKCU\Software\Classes\.hwp`만 수정.
- **외부 의존성**: 런타임 외부 NuGet 패키지 없음(.NET Framework 4.8 기본 어셈블리 + Win32/COM P/Invoke). 네트워크 대상은 GitHub(`raw.githubusercontent.com`, `github.com`) HTTPS 엔드포인트만 사용. 프로파일러는 `profiler/inc/`에 벤더링된 CLR 프로파일링 헤더와 MSVC CRT 정적 링크(`/MT`) 사용.

---

## 3. Audit Coverage & Limitations

### 분석 도구 및 방법
- **CodeGraph MCP 활용**: 저장소 루트 `.codegraph/codegraph.db` 인덱스가 최신(`v1.7.4` 심볼 반영) 상태임을 확인하고, `codegraph_explore`를 5회 호출해 엔트리포인트·핵심 클래스·blast radius·호출 관계를 매핑함.
- **전수 소스 교차 열람**: 프로파일러(`HwpSaveHookProfiler.cpp`, `Target.h`, `HwpSaveHookProfiler.def`, `build.ps1`), 코어 전체(18개 `.cs`), GUI 전체(10개 `.cs` + `MainWindow.xaml`), CLI 전체(8개 `.cs`), `tools/inspect_format.py`, GitHub Actions 4개 워크플로, 주요 테스트 파일 및 문서를 직접 열람해 CodeGraph 결과와 교차 검증함.

### 수행한 검증 (제품 코드 무변경)
| 검증 항목 | 실행 명령 / 대상 | 결과 |
|---|---|---|
| GUI 배포 스모크 | `private/save-hook/dist/win-x64/HwpSaveHook.exe --smoke` | **PASS** (exit 0) |
| 전체 자동 테스트(CLI 포함) | `dotnet.exe hwp-save-hook-tests.dll --cli dotnet.exe hwp-save-hook.dll` | **538/538 PASS, 0 FAIL, 4 SKIP** (exit 0, 39초) |
| x86 프로파일러 프로브 | `InstantiateProbe.exe dist/win-x64/profiler/HwpSaveHookProfiler.dll` | **PASS** (exit 0, `ICorProfilerCallback1..4` QI 및 비대상 `CANCEL_ACTIVATION` 확인) |
| x64 프로파일러 프로브 | `x64/InstantiateProbe.exe dist/win-x64/profiler/x64/HwpSaveHookProfiler.dll` | **PASS** (exit 0) |

- 스킵된 테스트 4건은 본 PC에 미설치된 실기 바이너리 대조 항목임: `Hangul 2024 13.0.0.711`, `Hangul 2024 13.0.0.4288` (2건), `Hangul 2018 10.0.0.14945`. (한글 2022 `12.0.0.4645` 실설치본 정적 검사 4건은 실행되어 통과함.)

### 미확인 영역 (제약사항)
- 실제 한글 편집기 창을 띄워 수행하는 대화형 E2E 저장(Ctrl+S, 다른 이름으로 저장), 다중 문서 탐색기 더블클릭, COM 오토메이션 파일 접근 승인 대화상자, 실제 64비트 관리 `Hwp.exe` 바이너리에서의 프로파일러 로드·ReJIT.
- 실제 GitHub Actions 러너 환경에서의 `ci.yml` / `release.yml` / `publish-builds.yml` / `renew-manifest.yml` 트리거 실행.
- ARM64 Windows 에뮬레이션 및 권한 제한(`Program Files`) 설치 환경 실측.
- `Build-Local.ps1` 전체 재빌드는 기존 빌드 산출물(`dist/`, `bin/`)을 덮어쓰므로 제품 무변경 원칙에 따라 실행하지 않고, 현재 빌드된 바이너리와 최신 소스를 대조 검증함.

---

## 4. Findings

### [ISSUE-001] 빌드별 실험 적용 취소 후 60초 내 더블클릭 시 캐시된 결정이 취소를 무력화하고 영구 재승인함

- **위치**:
  - `private/save-hook/core/Platform/SaveHookSettings.cs:147-155` (`RevokeBuild`)
  - `private/save-hook/core/Execution/TransparentRunner.cs:136-173` (`RunAsync`)
  - `private/save-hook/core/Execution/LauncherWindowController.cs:431-440` (`ShouldReuseNormalModeDecision`)
- **심각도 및 우선순위**: **Medium / 수정 우선순위 1위**
- **신뢰도**: **Confirmed**
- **문제 및 발생 조건**:
  1. `compatible-needs-opt-in` 빌드에서 사용자가 문서 더블클릭(`--open`) 시 일반 모드 확인 창의 **[예] 이 빌드에 실험 적용**(`NormalModeChoice.TryThisBuild`)을 선택한다.
  2. `TransparentRunner.RunAsync:151-152`는 `normal-mode-decision.txt`에 `<SHA>|try-build|<UTC>`를 저장하고(유효 기간 60초), `:167`에서 `approved-builds.txt`에 `<SHA>`를 영구 기록한다.
  3. 60초 이내에 사용자가 런처 GUI의 **[이 빌드의 실험 적용 취소]**(`MainWindow.Builds.cs:56`) 또는 CLI `revoke-build`(`SettingsCommands.cs:253`)로 승인을 취소한다. 그러나 `SaveHookSettings.RevokeBuild`는 `approved-builds.txt`에서만 항목을 지우고 `normal-mode-decision.txt`를 지우지 않는다.
  4. 남은 60초 안에 문서를 다시 더블클릭하면 `ShouldAskNormalMode`가 `true`가 되고, `WithNormalModeLock` 내부(`:141-145`)가 남아 있는 `try-build` 결정을 재사용해 **확인 창 없이 `NormalModeChoice.TryThisBuild`를 반환**한다.
  5. 직후 `:167`의 `ops.ApproveBuild(approvedPlan)`가 호출되어 **`approved-builds.txt`에 `<SHA>`를 다시 영구 기록**하고 실험 후킹으로 한글을 실행한다.
- **실제 영향**: 사용자가 명시적으로 취소한 실험 적용이 60초 내 문서 열기 한 번으로 확인 없이 되살아나며, `approved-builds.txt`에 재기록되므로 60초 이후에도 취소가 영구 무효화된다.
- **코드·테스트 근거**:
  - `SaveHookSettings.cs:147-155`: `RevokeBuild`는 `approved-builds.txt`만 갱신하고 `GetNormalModeDecisionFilePath`를 참조하지 않음.
  - `MainWindow.Builds.cs:56`, `SettingsCommands.cs:253`: 두 호출자 모두 `SaveHookSettings.RevokeBuild`만 호출.
  - `TransparentRunner.cs:141-145, 164-167`: `stored.Choice == "try-build"`이면 `CanTryThisBuild(plan)` 재검사도 없이 `TryThisBuild`로 분기하고 `ops.ApproveBuild`를 실행.
  - `TransparentRunnerTests.cs:248-280`, `UxFlowTests.cs:194-216`: `open-normal` 재사용과 문자열 허용값만 검증하며 `try-build` 저장 후 `RevokeBuild` → 재실행 시나리오는 테스트가 없음.
- **반증 검토 및 보호 장치**:
  - 60초가 경과한 뒤 더블클릭하거나 GUI `[한글 열기]`만 사용하면 발생하지 않는다.
  - 만약 그사이 `Hwp.exe` 자체가 다른 빌드로 바뀌면 SHA-256이 달라져 재사용되지 않고, 구조가 지원 불가로 바뀌었더라도 `:168`에서 `!plan.Hooked`를 검사해 후킹을 중단한다. 그러나 동일 빌드에서 취소 직후 60초 이내 재실행에 대한 보호 장치는 전무하다.
- **호출 관계 및 영향 범위**: `MainWindow.Builds.cs:ApproveBuild_Click` / `SettingsCommands.cs:BuildApproval` → `SaveHookSettings.RevokeBuild` ↔ `TransparentRunner.RunAsync` (`--open` 전체 경로).
- **권장 수정 방향**:
  1. `SaveHookSettings.RevokeBuild`가 승인을 취소할 때 `normal-mode-decision.txt`의 `BuildSha`가 해당 SHA와 일치하면 결정 파일을 삭제(또는 무효화)한다.
  2. `TransparentRunner.cs:144`에서 `stored.Choice == "try-build"`를 재사용할 때도 `CanTryThisBuild(plan)`이 참일 때만 허용하도록 방어 조건을 추가한다.
- **회귀 테스트**:
  - **입력 조건**: 격리된 설정 폴더에서 `compatible-needs-opt-in` 합성 빌드에 대해 `WriteNormalModeDecision(sha, "try-build", UtcNow)` 및 `ApproveBuild(sha)` 실행 → `RevokeBuild(sha)` 호출 → 5초 뒤 `TransparentRunner.RunAsync` 실행.
  - **기대 결과**: `ReadNormalModeDecision`이 `null`(또는 재사용 불가)을 반환해 확인 창(`ConfirmNormalMode`)이 다시 1회 호출되고, 사용자가 취소하면 `IsBuildApproved(sha) == false`를 유지한다.

---

### [ISSUE-002] 64비트 관리 한글 실행 시 `HangulProcesses`가 x86 프로파일러 경로와만 비교해 항상 `Unknown`으로 오판함

- **위치**:
  - `private/save-hook/core/Discovery/HangulProcesses.cs:71-76` (`GetState`, `GetStateForPath`), `:130-131`
- **심각도 및 우선순위**: **Medium / 수정 우선순위 2위**
- **신뢰도**: **Confirmed**
- **문제 및 발생 조건**:
  - `SaveHookLauncher.CreatePlan:342-350`은 64비트 관리 한글(`build.Is64BitManaged == true`)에 `profiler\x64\HwpSaveHookProfiler.dll`을 주입해 후킹한다(`plan.Uses64BitProfiler == true`).
  - 그러나 실행 중인 한글의 상태를 검사하는 `HangulProcesses.GetState()`와 `GetStateForPath(path, targetToken)`는 `expectedProfilerPath`로 항상 x86 DLL 경로인 `SaveHookLauncher.DefaultProfilerPath`(`profiler\HwpSaveHookProfiler.dll`)만 전달한다.
  - `HangulProcesses.cs:130-131`에서 로드된 모듈(`profiler\x64\HwpSaveHookProfiler.dll`)과 `expectedProfilerPath`(x86 DLL)를 `FileIdentity.SameFileOrContents`로 비교하면 파일 식별자와 SHA-256 모두 불일치하므로 **항상 `false`가 반환되어 `instanceUnknown = true`로 설정**된다.
  - 결과적으로 ReJIT 로그에서 `RejitStatus.Applied`를 확인했더라도 `:152`의 `if (unknown) return RunningHangulState.Unknown;`에 의해 무조건 `Unknown`을 반환한다.
- **실제 영향**:
  - 64비트 관리 한글이 정상 후킹된 상태에서 문서를 더블클릭(`--open`)하면 `WaitForSettledStateForPath`가 매번 8초(`SettleTimeout`) 대기한 뒤 "이미 실행 중인 한글 창에 HWP 저장 고정이 적용됐는지 확인할 수 없습니다. 그래도 지금 열까요?" 경고를 띄운다.
  - 기존 창으로 문서를 넘긴 뒤 `IsForwarded` 판정에서도 `final == Unknown`이 되어 승인 없이는 실패(exit 5)로 처리된다.
  - GUI에서도 실행 중인 고정 한글을 `Unknown`으로 오표시한다.
- **코드·테스트 근거**:
  - `HangulProcesses.cs:71-76`: 두 공개/내부 진입점 모두 `expectedProfilerPath: SaveHookLauncher.DefaultProfilerPath` 고정.
  - `SaveHookLauncher.cs:170-175`: `DefaultProfilerPath`는 `profiler\HwpSaveHookProfiler.dll`, x64 경로는 `GetX64ProfilerPath(...)`로 별도 존재.
  - `UpdateResilienceTests.cs:360-367`: 64비트 빌드의 `CreatePlan` 환경변수 설정은 테스트하지만, 실행 중 프로세스 상태 조회(`HangulProcesses`)에 x64 프로파일러 경로가 로드된 경우는 테스트하지 않음.
- **반증 검토 및 보호 장치**:
  - 현재 실기 검증된 3개 빌드(한글 2018·2022·2024)는 모두 x86(`32BITREQUIRED`)이므로 기존 검증 빌드 사용자에게는 발생하지 않는다.
  - GUI에서 한글을 방금 띄운 직후의 `RejitLog.WaitAsync`는 모듈 경로가 아닌 로그 파일만 보므로 첫 실행 직후 상태 표시는 정상 동작한다. 오판은 실행 중 프로세스를 조회하는 모든 후속 흐름(`--open`, GUI `Scan`/`ModeChanged`/`RunOperation`)에서 발생한다.
- **호출 관계 및 영향 범위**: `HangulProcesses.GetState` / `GetStateForPath` ← `SaveHookLauncher.LaunchTransparent(:495)`, `TransparentRunner.Default(:393,396)`, `MainWindow.Scan.cs(:200)`, `MainWindow.Launch.cs(:102)`, `MainWindow.xaml.cs(:158)`.
- **권장 수정 방향**:
  - `HangulProcesses.GetState`가 `expectedProfilerPaths` 컬렉션(기본 `[DefaultProfilerPath, GetX64ProfilerPath(DefaultProfilerPath)]`, 존재하는 파일만) 중 하나와 `FileIdentity.SameFileOrContents`가 일치하면 자사 프로파일러로 인정하도록 확장한다. (더 엄격히 하려면 `path`가 있으면 `HwpBuildInspector` 또는 프로세스 WoW64 여부로 기대 아키텍처를 좁힐 수 있음.)
- **회귀 테스트**:
  - **입력 조건**: 서로 다른 바이트 내용의 x86 DLL과 `x64\HwpSaveHookProfiler.dll`을 임시 폴더에 두고, 로드된 모듈 경로로 x64 DLL 경로를 넘겨 프로파일러 일치 판정 함수를 호출.
  - **기대 결과**: x86 DLL, x64 DLL 각각 일치로 판정되고, 내용이 다른 제3의 DLL은 불일치(`Unknown`)로 판정된다.

---

### [ISSUE-003] 온라인 검증 목록 캐시(`verified-builds.json`) 읽기 시 `FileShare.Delete` 미허용으로 동시 갱신과 공유 위반 경합 가능

- **위치**:
  - `private/save-hook/core/Update/SignedBuildCatalog.cs:144` (`LoadCached`), `:175` (`LoadCachedIgnoringExpiry`), `:164` (`Store`)
- **심각도 및 우선순위**: **Medium / 수정 우선순위 3위**
- **신뢰도**: **Confirmed**
- **문제 및 발생 조건**:
  - `SignedBuildCatalog.Store:164`는 `%LOCALAPPDATA%\HwpSaveHook\verified-builds.json`을 `SaveHookSettings.WriteSettingAtomic`(`File.Replace` / Win32 `ReplaceFileW`)으로 교체한다.
  - 반면 `LoadCached:144`와 `LoadCachedIgnoringExpiry:175`는 `File.ReadAllText(path, Encoding.UTF8)`를 호출한다. `SaveHookSettings.cs:51-55`가 v1.7.3에서 문서화하고 수정했듯, `File.ReadAllText`는 `FileShare.Delete`를 열지 않아 읽는 동안 `ReplaceFileW`가 공유 위반(32)·1175로 막히며, 반대로 교체 순간 읽는 쪽에서 `IOException`이 발생한다.
  - `LoadCached`는 재시도 없이 `IOException`을 catch하고 즉시 `null`을 반환한다.
  - GUI 시작 직후 백그라운드 `RefreshBuildCatalogAsync`가 `Store`를 수행하는 중 사용자가 `[한글 열기]`/`[새로 고침]` 또는 탐색기 문서 더블클릭(`CreateUserPlan` → `LoadCachedBuilds`)을 실행하거나, 다중 문서 동시 더블클릭 시 E-4 즉석 갱신과 다른 런처의 `CreateUserPlan`이 겹치면 경합이 발생한다.
- **실제 영향**:
  - 읽는 쪽이 일시적으로 `null`(빈 목록)을 받아 **서명된 온라인 검증 빌드를 미검증(`compatible-needs-opt-in`)으로 오판**하고 확인 창을 띄울 수 있다.
  - 쓰는 쪽(`Store`)이 재시도 소진으로 캐시 저장에 실패할 수 있다.
- **코드·테스트 근거**:
  - `SaveHookSettings.cs:51-75`: 일반 설정 파일은 `OpenSettingForRead`(`FileShare.ReadWrite | FileShare.Delete`) + 4회 재시도로 수정되었고, `AuditHardeningTests.cs:134-187`에 동시 읽기·쓰기 회귀 테스트가 있음.
  - `SignedBuildCatalog.cs:144, 175`: `File.ReadAllText`를 그대로 사용하며 재시도 없음. `UpdateResilienceTests.cs:552-569`는 단일 스레드 순차 테스트만 수행.
- **반증 검토 및 보호 장치**:
  - 내장 검증 목록(`HwpBuildCatalog.Verified`) 빌드는 온라인 캐시를 참조하지 않으므로 영향이 없다.
  - `LoadCached` 실패 시 `null` 반환은 fail-safe 방향(확인 창 표시)이므로 조용한 HWPX 전환으로 이어지지는 않는다.
  - `WriteSettingAtomic` 자체의 4회 재시도(최대 400ms)가 단발성 경합을 일부 완화하지만, `LoadCached` 쪽에는 재시도가 없고 `FileShare.Delete` 미허용으로 인해 교체가 읽기에 의해 차단되는 구조적 원인이 그대로 남아 있다.
- **호출 관계 및 영향 범위**: `SignedBuildCatalog.LoadCached` / `LoadCachedBuilds` / `Store` ← `SaveHookLauncher.CreateUserPlan`, `LauncherCli.Run`, `InstallDiagnostics`, `MainWindow.Builds.cs`, `TransparentRunner.TryRefreshCatalogDefault`, `BuildCatalogCommands`.
- **권장 수정 방향**:
  - `SignedBuildCatalog`의 파일 읽기를 `SaveHookSettings.OpenSettingForRead` 기반 헬퍼(크기 `MaxCatalogBytes` 초과 검사를 열린 스트림 길이로 수행 + 일시 `IOException` 재시도)로 교체한다.
- **회귀 테스트**:
  - **입력 조건**: `AuditHardeningTests.cs:135-187`과 동일하게 (a) `verified-builds.json`을 읽는 스트림이 열린 상태에서 `SignedBuildCatalog.Store`로 더 최신 `issued_at` 카탈로그를 교체, (b) 다중 리더(`LoadCached`)와 라이터(`Store`)를 병렬 40회 이상 실행.
  - **기대 결과**: 교체 실패·예외가 0건이고, 리더는 `null`을 반환하지 않으며 항상 유효한 이전 또는 최신 카탈로그를 읽는다.

---

### [ISSUE-004] GUI 다중 HWPX→HWP 일괄 변환이 `CleanupWarning`을 누락하고 실패 시 진행 순번이 어긋남

- **위치**:
  - `private/save-hook/gui/MainWindow.Documents.cs:109-147` (`RunBatchExportAsync`)
- **심각도 및 우선순위**: **Medium / 수정 우선순위 4위**
- **신뢰도**: **Confirmed**
- **문제 및 발생 조건**:
  - 단일 변환(`MainWindow.Documents.cs:82, 96`)과 CLI(`ExportCommand.cs:66, 68`)는 `HwpxExport.ExportAsync`가 반환하는 `HwpxExportResult.CleanupWarning`을 사용자에게 표시한다.
  - 그러나 다중 파일 일괄 변환 `RunBatchExportAsync:116`은 `await HwpxExport.ExportAsync(src, dst, worker, token);`의 반환값을 무시한다.
  - 또한 `:112`가 `({done + 1}/{plan.Count})`로 표기되어 있어 앞선 항목이 실패(`failures.Add`)하면 `done`이 증가하지 않아 다음 파일 변환 시에도 같은 순번이 표시된다.
- **실제 영향**:
  - 일괄 변환 중(특히 마지막 파일에서) 한글 COM 오토메이션의 `Quit()`가 실패해 백그라운드 `Hwp.exe`가 남아 있어도 `"변환 완료: 성공 N건"`만 표시되고 `CleanupNotice` 경고가 완전히 누락된다.
  - 사용자는 숨은 한글 프로세스가 남아 있음을 알지 못한 채 이후 `[한글 열기]`나 재변환이 차단되는 상황을 겪게 된다.
- **코드·테스트 근거**:
  - `MainWindow.Documents.cs:96`: 단일 변환에는 `if (result.CleanupWarning is not null) ActivityStatus.Text += $"\n{result.CleanupWarning}";` 존재.
  - `MainWindow.Documents.cs:116`: 일괄 변환은 반환값을 폐기함.
  - `MainWindow.Documents.cs:112`: `done + 1` 사용 (`failures.Count` 미반영).
  - 테스트 스위트에 `RunBatchExportAsync`의 `CleanupWarning`·진행률 집계 테스트 없음.
- **반증 검토 및 보호 장치**:
  - 마지막 파일이 아닌 중간 파일에서 `Quit()`가 실패해 한글이 살아남으면, 다음 파일 변환 시 워커의 `StartSingleInstance`가 `HangulAlreadyRunningException`을 던져 `:123`에서 "한글을 모두 닫은 뒤 변환을 다시 시도하세요" 안내가 뜨긴 한다. 그러나 마지막 파일에서 발생하면 아무 경고도 표시되지 않는다.
- **호출 관계 및 영향 범위**: `MainWindow.Documents.cs:Export_Click` → `RunBatchExportAsync` (GUI에서 2개 이상의 `.hwpx` 선택 시).
- **권장 수정 방향**:
  - `HwpxExportResult result = await HwpxExport.ExportAsync(...)`를 받아 `result.CleanupWarning`이 하나라도 있으면 플래그(또는 문구)를 보관해 최종 요약 문자열 끝에 덧붙인다.
  - 진행 표시는 `for (int i = 0; i < plan.Count; i++)`의 `i + 1`을 사용한다.
  - 일괄 요약 조립 로직을 `LauncherWindowController` 순수 함수로 추출해 단위 테스트로 고정한다.
- **회귀 테스트**:
  - **입력 조건**: 2건 중 1건 실패·1건 성공(마지막 항목 `CleanupWarning` 포함) 시나리오를 요약 조립 함수에 전달.
  - **기대 결과**: 진행 순번이 `1/2`, `2/2`로 증가하고 최종 요약에 실패 목록과 `HwpxExport.CleanupNotice`가 모두 포함된다.

---

### [ISSUE-005] 진단·제보의 `x64ProfilerAvailable` 누락 및 자동 선택(`ChooseCandidate`)의 판정 불일치

- **위치**:
  - `private/save-hook/launcher/InstallDiagnostics.cs:86, 200` (`ListInstallations`, `InspectBuild`)
  - `private/save-hook/gui/MainWindow.Builds.cs:254` (`CopyBuildInfo_Click`)
  - `private/save-hook/core/Discovery/HwpInstallations.cs:164-185` (`ChooseCandidate`)
- **심각도 및 우선순위**: **Low / 수정 우선순위 5위**
- **신뢰도**: **Confirmed**
- **문제 및 발생 조건**:
  1. `InstallDiagnostics.cs:86, 200`과 `MainWindow.Builds.cs:254`가 `SaveHookLauncher.EvaluateStructure(build, hash, allowCompatible: false)`를 호출하면서 4번째 인자 `x64ProfilerAvailable`을 생략(`false`)한다. 64비트 관리 `Hwp.exe` + `profiler\x64\HwpSaveHookProfiler.dll`이 있는 환경에서 `CreatePlan`은 `compatible-needs-opt-in`으로 판정하지만, `list`·`inspect`·`[빌드 정보 복사]`는 **`compatible: true`와 `catalogEntry`를 출력하면서도 `reason: "unsupported-architecture"`**를 출력한다.
  2. `HwpInstallations.ChooseCandidate:179`는 다중 설치본의 자동 선택 시 `HwpBuildInspector.Inspect(path).HasCompatibleTarget`만 보고 `AdditionalConversionCallers.Count == 0`을 확인하지 않으며, 서명된 온라인 검증 목록(`SignedBuildCatalog`) 일치 여부도 우선순위에 반영하지 않는다.
- **실제 영향**:
  - 64비트 관리 한글 제보 텍스트(`BuildReport`)에 모순된 `reason`이 들어가 제보 검토에 혼선을 준다.
  - `[자동 선택]` 사용 시, `additional-conversion-path`로 실제 적용이 불가능한 빌드가 정상 `compatible` 빌드보다 앞에 있으면 적용 불가능한 빌드가 선택될 수 있고, 온라인 검증 빌드가 미검증 호환 빌드보다 뒤로 밀릴 수 있다.
- **코드·테스트 근거**:
  - `HwpBuildInspector.cs:72`: `HasCompatibleTarget => HasTargetMethod && TargetSemanticsMatch;` (`AdditionalConversionCallers` 미포함).
  - `HwpInstallations.cs:175-182`: `HwpBuildCatalog.Find(hash)`만 확인하고 `SignedBuildCatalog` 미확인, `Inspect(path).HasCompatibleTarget`만 확인.
  - `MainWindow.Builds.cs:254`, `InstallDiagnostics.cs:86, 200`: `EvaluateStructure(build, hash, allowCompatible: false)` 호출.
- **반증 검토 및 보호 장치**:
  - `additional-conversion-path` 빌드가 자동 선택되더라도 실행 단계(`EvaluateStructure:422`)에서 후킹을 거부하므로 오후킹은 발생하지 않는다.
  - 선택 이력이 없는 다중 설치본은 자동 선택하지 않고 사용자에게 직접 선택 창을 띄운다.
- **호출 관계 및 영향 범위**: `HwpInstallations.ChoosePreferred` / `ChooseCandidate` ← `FindPreferred`, `ResolveLaunchPath`, `MainWindow.Scan.cs`, `InstallDiagnostics.cs`.
- **권장 수정 방향**:
  - `MainWindow.Builds.cs:254`와 `InstallDiagnostics.cs:86, 200`에서 실제 `File.Exists(SaveHookLauncher.GetX64ProfilerPath(SaveHookLauncher.DefaultProfilerPath))`를 반영(또는 진단/제보 정책에 맞게 통일)한다.
  - `ChooseCandidate`의 우선순위를 `내장 검증 목록 → 서명된 온라인 검증 목록(MatchesDistributed) → 적용 가능한 호환 빌드(HasCompatibleTarget && AdditionalConversionCallers.Count == 0) → 첫 실행 파일`로 정렬한다.
- **회귀 테스트**:
  - **입력 조건**: (a) 64비트 합성 `Hwp.exe` + `profiler\x64` 존재 환경에서 `BuildReport`/`inspect` 호출, (b) `[extraCallerBuild, cleanCompatibleBuild]` 순서의 후보 목록으로 `ChooseCandidate` 호출.
  - **기대 결과**: (a) `reason == "compatible-needs-opt-in"`, (b) `ChooseCandidate`가 `cleanCompatibleBuild`를 선택.

---

### [ISSUE-006] CLI `builds-*` 종료 코드 불일치 및 `self-test`의 잘못된 잠금 경로 지정

- **위치**:
  - `private/save-hook/launcher/BuildCatalogCommands.cs:66-72` (`Run`)
  - `private/save-hook/launcher/SelfTestCommand.cs:86` (`Run`)
- **심각도 및 우선순위**: **Low / 수정 우선순위 6위**
- **신뢰도**: **Confirmed**
- **문제 및 발생 조건**:
  1. `BuildCatalogCommands.cs:71`:
     `return error is IOException or InvalidOperationException ? 5 : 2;`
     - `builds-refresh`가 원격 서버에서 만료된 목록(`ManifestExpiredException` : `FormatException`), 변조된 서명(`CryptographicException`), 크기 초과(`InvalidDataException`)를 받으면 실행/네트워크 오류(5)가 아닌 **입력 오류(2)**를 반환한다(`docs/BUILD.md:113`과 불일치).
     - 반대로 `builds-sign`/`builds-verify`에서 잘못된 `--source`/`--catalog` 파일 경로로 `FileNotFoundException`(`IOException`)이 나면 `update-sign`/`update-verify`(`UpdateCommands.cs:69`, 모두 2)와 달리 **5**를 반환한다.
  2. `SelfTestCommand.cs:86`:
     `SaveSelfTest.RunAsync(plan, snapshot, AppContext.BaseDirectory)`
     - CLI의 `AppContext.BaseDirectory`는 GUI 배포 폴더가 아니라 CLI 빌드 출력 폴더다. `UpdateTransaction.UseRuntimeFiles`가 CLI 출력 폴더에 `.hwpsavehook-update.lock`을 생성하고, 정작 `--profiler`로 지정한 배포 폴더의 업데이트 잠금은 잡지 않는다.
- **실제 영향**:
  - 스크립트/CI가 CLI 종료 코드로 입력 오류(2)와 원격·실행 실패(5)를 구분할 때 오분류가 발생한다.
  - CLI `self-test` 실행 시 CLI 디렉터리에 불필요한 `.hwpsavehook-update.lock` 파일이 남고, 배포 폴더의 업데이트 트랜잭션과 상호 배제되지 않는다.
- **코드·테스트 근거**:
  - `BuildCatalogCommands.cs:66-72` vs `UpdateCommands.cs:65-70` vs `docs/BUILD.md:110, 113`.
  - `SelfTestCommand.cs:86` vs `MainWindow.Builds.cs:200`.
- **반증 검토 및 보호 장치**:
  - GUI 경로에는 영향이 없으며, CLI 출력 폴더가 읽기 전용이면 `AcquireRuntimeLock`이 `null`을 반환해 실행이 막히지는 않는다.
- **호출 관계 및 영향 범위**: `LauncherCli.Run` → `BuildCatalogCommands.Run`, `SelfTestCommand.Run`.
- **권장 수정 방향**:
  - `BuildCatalogCommands.Run`에서 `command == "builds-refresh"`의 경우 `GetSettingsDirectory()`의 `ArgumentException`과 옵션 오류만 2를 반환하고, `Refresh()` 내부 실패(네트워크·서명·만료·형식)는 일관되게 5를 반환하도록 분리한다. `builds-sign`/`builds-verify`는 `UpdateCommands`와 동일하게 2로 통일한다.
  - `SelfTestCommand`는 `plan.ProfilerPath`가 `profiler\HwpSaveHookProfiler.dll` 형태일 때 그 상위 배포 폴더에 `HwpSaveHook.exe`가 있는 경우에만 `installDirectory`로 넘기고, 아니면 `null`을 전달한다.
- **회귀 테스트**:
  - **입력 조건**: (a) `HWPSAVEHOOK_BUILDS_URL`에 만료·서명 오류 응답을 주는 로컬 테스트 또는 `builds-sign --source missing.txt` 실행, (b) CLI `self-test`에서 배포 폴더 외 경로로 실행.
  - **기대 결과**: (a) `builds-refresh` 서명/만료 실패는 exit 5, `builds-sign` 파일 누락은 exit 2, (b) CLI 출력 폴더에 `.hwpsavehook-update.lock`이 생성되지 않음.

---

## 5. Potential Functional Gaps

### 확인된 공백 (Confirmed Gaps)
1. **GUI `Activated` 이벤트에서 빌드별 승인(`approved-builds.txt`) 및 온라인 목록 캐시(`verified-builds.json`) 변경 미반영**
   - `MainWindow.xaml.cs:66-75`는 창이 다시 활성화될 때 `save-mode.txt`와 `compatible-mode.txt` 변경만 감지해 `RefreshPlanAsync`를 호출한다.
   - GUI 창을 열어 둔 채 문서 더블클릭(`TryThisBuild`)이나 CLI(`approve-build` / `revoke-build` / `builds-refresh`)로 빌드 승인·목록을 바꾼 뒤 GUI 창으로 돌아오면 화면의 빌드 상태와 `[이 빌드에 실험 적용]`/`[취소]` 버튼이 이전 상태 그대로 남는다. (단, `[한글 열기]` 클릭 시 `EvaluateLaunchPrecheck`가 최신 계획을 다시 생성해 `NeedsReview`로 안전하게 차단하므로 오실행은 없다.)
2. **CLI `status` 명령에 시작 메뉴 바로가기 상태 누락**
   - `MainWindow`와 `SettingsCommands.Shortcut`은 v1.7.4에서 시작 메뉴 항목(`--start-menu`)을 지원하지만, `SettingsCommands.Status` (`:167-227`)는 바탕화면 `shortcut` 상태만 출력하고 `startMenuShortcut` 상태를 출력하지 않아 GUI 상태와 CLI `status` 간 1:1 대응이 깨졌다.
3. **일괄 변환 중 `shortcut create --shortcut` 확장자 미검증**
   - `SettingsCommands.Shortcut:323`은 `remove`에서는 `.lnk` 확장자를 검사하지만 `create`에서는 검사하지 않아 `.lnk`가 아닌 경로에도 바로가기 파일 생성을 시도할 수 있다.

### 가능성 높은 공백 (Likely Gaps)
4. **자가 진단 실패 폴더 내 한글 자동 백업/임시 파일 잔존 시 `Prune` 영구 미정리**
   - `SaveSelfTest.GetDiagnosticFiles:309-324`는 폴더 안에 `save-self-test.hwp`·`save-self-test.hwpx` 외 파일이 하나라도 있으면 안전을 위해 정리를 건너뛴다. 한글이 저장 시 `.bak` 또는 `save-self-test (1).hwpx` 같은 부가 파일을 생성해 남긴 경우 14일이 지나도 `%LOCALAPPDATA%\HwpSaveHook\self-test\<guid>` 폴더가 영구 잔존할 수 있다.
5. **오토메이션 등록 버전과 사용자 선택 한글 버전 불일치 시 GUI 내보내기 사전 안내 부재**
   - `HwpxExport.ReadHwpData:415`는 Windows COM에 등록된 기본 `HWPFrame.HwpObject`를 사용하므로 다중 설치 PC에서 사용자가 런처에 지정한 한글과 다른 버전이 변환을 수행할 수 있다(변환 성공 후 버전 문자열은 표시되나, 변환 전 안내나 선택 기능은 없음 — COM 구조상 제약).

### 검증 필요 가설 (Speculative)
6. **프로파일러 `Shutdown()`과 동시 JIT 콜백 간 `m_info` 수명 경합 (`HwpSaveHookProfiler.cpp:253-256, 312-313, 666-667`)**
   - `Shutdown()`이 `m_info = nullptr; info->Release();`를 수행하는 시점에 다른 스레드의 `JITCompilationStarted` / `ReJITCompilationFinished`가 비원자적 포인터 `m_info`를 역참조할 이론적 가능성이 있다. 통상 CLR은 종료 직전 다른 콜백과 동기화해 `Shutdown()`을 호출하므로 실제 크래시로 이어질 가능성은 낮으나, `m_shuttingDown` 확인 및 `m_info` 접근 보호를 검토할 가치가 있다.
7. **프로파일러 `ModuleUnloadStarted` 후 동일 모듈 재로드 시 `m_workerDone` 핸들 누수 (`HwpSaveHookProfiler.cpp:274`)**
   - `m_workerState`가 이미 `WorkerFinished`인 상태에서 `ModuleLoadFinished`가 다시 진입하면 `CreateEventW`로 기존 `m_workerDone` 핸들을 덮어쓸 수 있다. 메인 실행 파일 `Hwp.exe`는 언로드 후 재로드되지 않으므로 실환경 발생 가능성은 사실상 없으나, 방어적으로 `m_workerDone == nullptr`일 때만 생성하는 것이 안전하다.
8. **GUI 시작 직후 `RefreshIntegrationStatus` 비동기 완료가 `ActivityStatus`를 덮어쓸 가능성 (`MainWindow.Update.cs:163`)**
   - `MainWindow` 생성자에서 시작한 백그라운드 `RepairFileAssociation`이 `Window_Loaded`의 `Scan()` 종료 직후 도착하면 `repaired == true && !_busy` 조건으로 직전 `UpdateResult`/`ConversionAlert`/`buildNotice` 문구를 덮어쓸 수 있다.

---

## 6. Documentation Mismatches

| 위치 | 문서 기술 | 실제 코드 / 저장소 상태 |
|---|---|---|
| `README.md:208` | `[후속 감사: UI·배포 파이프라인·테스트 체질](PROJECT_AUDIT_4.md)` 링크 존재 | 작업 트리에서 `PROJECT_AUDIT_4.md`가 삭제됨(`git status`: `D PROJECT_AUDIT_4.md`), 깨진 링크 |
| `README.md:187-191` (FAQ "인터넷에 무엇을 보내나요?") | `updates/latest.json` 요청만 설명 | 실제로는 런처 시작 시(`MainWindow.xaml.cs:97`)와 미지원 빌드 더블클릭 시(`TransparentRunner.cs:122`) `updates/verified-builds.json`도 요청함 |
| `docs/BUILD.md:113` | `builds-refresh` 실패 종료 코드를 `5`로 기재 | `BuildCatalogCommands.cs:71`은 `FormatException`(만료)·`CryptographicException`·`InvalidDataException`에 `2`를 반환하고, 반대로 `builds-sign`/`builds-verify`의 `IOException`에 `5`를 반환함([ISSUE-006]) |
| `docs/BUILD.md:120-129` (GUI↔CLI 대응 표) | `shortcut create\|remove [--launcher HwpSaveHook.exe] [--shortcut FILE.lnk]`만 기재, 시작 메뉴 항목 누락 | `SettingsCommands.cs:40`은 `--start-menu` 옵션을 지원함 |
| `docs/UX-REVIEW.md:53-54` | "런처 없이 바로 열기"에 바탕화면·더블클릭 2개, "도구"에 4개 버튼만 기재 | `MainWindow.xaml:215-245`에는 "시작 메뉴 항목"과 `[빌드 정보 복사]` 버튼이 추가되어 있음 |
| `docs/MANUAL-VERIFICATION.md:92` | `13.0.0.711` 화면 문구로 `"기관용 HWPX 강제 저장 코드가 없어…"` 기재 | 실제 문구(`SaveHookLauncher.cs:453`)는 `"이 빌드는 HWPX로 강제 저장하지 않아 고정이 필요 없습니다."` |
| `docs/MANUAL-VERIFICATION.md:119` | `"64비트 또는 미지원 한글을 지정한다(스위치 ON)"` → 무조건 적용 불가로 서술 | 64비트 관리 한글 + `profiler\x64` 존재 시 `compatible-needs-opt-in`으로 실험 적용 가능(`SaveHookLauncher.cs:404`) |
| `core/Inspection/HwpBuildInspector.cs:93, 286` XML 주석 | `"대상 메서드가 없는 x86 관리 빌드에만"` | 실제 구현(`:290`)은 `(build.IsX86 || build.Is64BitManaged)`로 64비트 관리 빌드도 포함 |

---

## 7. Recommended Fix Plan

### Phase 1: 즉시 수정 (안전·정확성 직결, 저난이도)
1. **[ISSUE-001] `RevokeBuild` 시 `normal-mode-decision.txt` 무효화 + `try-build` 재사용 가드**
   - 대상: `SaveHookSettings.cs`, `TransparentRunner.cs`
   - 예상 난이도: **낮음** (의존성 없음)
2. **[ISSUE-003] `SignedBuildCatalog` 읽기에 `OpenSettingForRead` + 재시도 적용**
   - 대상: `SignedBuildCatalog.cs` (`SaveHookSettings.OpenSettingForRead` 재사용)
   - 예상 난이도: **낮음** (의존성 없음)
3. **[ISSUE-004] `RunBatchExportAsync`의 `CleanupWarning` 보존 및 진행 순번 수정**
   - 대상: `MainWindow.Documents.cs`, `LauncherWindowController.cs`
   - 예상 난이도: **낮음** (의존성 없음)

### Phase 2: 안정성·일관성 개선 (64비트 지원 경로 및 CLI 계약 정리, 중난이도)
4. **[ISSUE-002] `HangulProcesses`가 x64 프로파일러 경로도 유효 자사 프로파일러로 인정하도록 보완**
   - 대상: `HangulProcesses.cs`, `SaveHookLauncher.cs`
   - 예상 난이도: **낮음–중간** (Phase 2의 ISSUE-005와 함께 64비트 경로를 일괄 검증)
5. **[ISSUE-005] 진단·제보(`InstallDiagnostics`, `MainWindow.Builds`)의 `x64ProfilerAvailable` 반영 및 `ChooseCandidate` 우선순위 정합화**
   - 대상: `InstallDiagnostics.cs`, `MainWindow.Builds.cs`, `HwpInstallations.cs`
   - 예상 난이도: **낮음–중간** (ISSUE-003 완료 후 `ChooseCandidate`가 안전한 `LoadCachedBuilds`를 참조하도록 순서 배치)
6. **[ISSUE-006] `BuildCatalogCommands` 종료 코드 분리 및 `SelfTestCommand` 잠금 경로 수정**
   - 대상: `BuildCatalogCommands.cs`, `SelfTestCommand.cs`
   - 예상 난이도: **낮음**

### Phase 3: 구조·UX·문서 개선 (낮은 긴급도)
7. `MainWindow.Activated`에서 `approved-builds.txt`·`verified-builds.json` 변경 감지, CLI `status`에 시작 메뉴 상태 추가, `shortcut create` `.lnk` 검사 추가.
8. §6의 문서 불일치 8건 일괄 정리(`README.md`, `docs/BUILD.md`, `docs/UX-REVIEW.md`, `docs/MANUAL-VERIFICATION.md`, 주석).
9. 방어적 보강(선택): `HwpSaveHookProfiler.cpp`의 `m_workerDone` 중복 생성 방지 및 `Shutdown()` 시 `m_info` 동기화 검토.

---

## 8. Test Recommendations

| 구분 | 필요한 테스트 항목 | 검증 목표 |
|---|---|---|
| **단위 테스트** | `RevokeBuild` → 60초 이내 `TransparentRunner.RunAsync` 재실행 | [ISSUE-001] 취소된 빌드의 `try-build` 결정이 재사용·재승인되지 않음을 보장 |
| **단위 테스트** | `HangulProcesses` 프로파일러 일치 판정에 x86/x64/타사 DLL 3종 비교 | [ISSUE-002] 64비트 프로파일러가 `Unknown`으로 오판되지 않음을 보장 |
| **단위 테스트** | `ChooseCandidate`에 `additional-conversion-path` 빌드·온라인 검증 빌드·호환 빌드 혼합 입력 | [ISSUE-005] 실제 후킹 가능한 빌드가 우선 선택됨을 보장 |
| **단위 테스트** | `BuildReport`/`InstallDiagnostics`에 64비트 합성 `Hwp.exe` + `profiler\x64` 존재 조건 | [ISSUE-005] `compatible: true`와 `reason`이 모순되지 않음을 보장 |
| **단위 테스트** | `LauncherWindowController` 일괄 변환 요약 함수(성공+실패+`CleanupWarning`) | [ISSUE-004] 마지막 항목 `CleanupWarning` 누락 방지 및 진행 번호 검증 |
| **동시성 테스트** | `SignedBuildCatalog.LoadCached`와 `Store` 병렬 실행 + 열린 읽기 핸들 중 교체 | [ISSUE-003] `AuditHardeningTests`의 `SaveHookSettings` 동시성 테스트와 동등 수준 보장 |
| **CLI 통합 테스트** | `builds-refresh`(만료/서명 오류 → exit 5), `builds-sign`(파일 없음 → exit 2), `self-test`(CLI 폴더 잠금 미생성), `shortcut --start-menu` + `status` | [ISSUE-006] 및 CLI 계약 회귀 방지 |
| **플랫폼·실기 E2E** | (a) 한글 2024 `13.0.0.4288` 새 문서 첫 저장 및 복합 서식 저장(미검증 항목), (b) 다중 HWPX 변환 중 마지막 항목 강제 지연/취소, (c) GitHub Actions 실제 PR 이벤트에서 `ci.yml` 동작 확인 | 정적/단위 테스트가 덮지 못하는 실기·CI 경로 검증 |

---

## 9. Final Assessment

| 평가 항목 | 등급 | 근거 |
|---|---|---|
| **기능 정확성** | **상 (4.2/5)** | x86 검증·호환 빌드 판정, IL 지문 및 추가 변환 경로 검사, 카나리아 감시, 파일 형식 판별은 매우 정교하다. 다만 64비트 관리 한글의 실행 중 상태 조회([ISSUE-002])와 취소 직후 결정 캐시 무효화([ISSUE-001])에 빈틈이 있다. |
| **런타임 안정성** | **상 (4.3/5)** | `InspectWithTimeoutAsync`, `DispatcherUnhandledException` 마지막 방어선, COM 워커 격리·워치독, 클립보드 예외 처리, GUI `--smoke`의 net48 런타임 불변조건 검증 등 방어 수준이 높다. `verified-builds.json` 동시 읽기·쓰기 경합([ISSUE-003])만 보강하면 일관성이 완성된다. |
| **데이터 무결성** | **최상 (4.7/5)** | 대상 `Hwp.exe` 무변경, 내보내기 덮어쓰기 금지 + 임시 파일 검증 후 `File.Move`, `WriteSettingAtomic`, `assoc-backup.txt` 원본 타입(`REG_EXPAND_SZ`) 보존이 철저하다. |
| **오류 복구** | **최상 (4.6/5)** | 업데이트 저널·백업·스모크 실패 롤백·재실행 복구 도우미·문서 인자 복구 재전달이 잘 설계되고 프로세스 중단 테스트까지 검증돼 있다. 일괄 변환의 `CleanupWarning` 누락([ISSUE-004])만 보완하면 된다. |
| **호환성** | **상 (4.0/5)** | 한글 2018·2022·2024 실기 검증과 미등록 빌드 대응(네임스페이스 스캔·온라인 서명 목록·자가 진단)이 체계적이다. 다만 64비트 관리 한글 경로는 프로파일러는 준비됐으나 `HangulProcesses`·진단 판정([ISSUE-002], [ISSUE-005])이 아직 완전히 맞물리지 않았다. |
| **테스트 신뢰도** | **상 (4.4/5)** | 538건의 자체 테스트가 경계 조건·실제 프로세스 중단·동시성·CLI·net48 스모크·네이티브 프로브까지 폭넓게 검증한다. 다만 신규/보조 경로(`RevokeBuild`+`normal-mode-decision`, `SignedBuildCatalog` 동시성, 64비트 `HangulProcesses`, 일괄 변환 UI 로직)에 커버리지 공백이 확인됐다. |

### 가장 먼저 수정할 문제 Top 3
1. **[ISSUE-001] `RevokeBuild` 시 `normal-mode-decision.txt` 미삭제** — 사용자가 취소한 실험 적용이 60초 내 문서 더블클릭으로 사용자 동의 없이 영구 재승인되는 명확한 상태 버그.
2. **[ISSUE-003] `SignedBuildCatalog`의 `File.ReadAllText` 동시성 경합** — v1.7.3에서 이미 확인·수정한 `ReplaceFileW` 공유 위반 패턴이 온라인 검증 목록 캐시에 그대로 남아 있어, 즉석/백그라운드 갱신 시 일시적 오판 또는 저장 실패를 유발.
3. **[ISSUE-002] 64비트 관리 한글의 `HangulProcesses` `Unknown` 오판** — 공식 동봉한 x64 프로파일러 경로에서 실행 중 상태 확인과 문서 더블클릭이 매번 8초 지연·경고로 깨지는 기능 결함.
