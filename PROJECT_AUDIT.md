# Project Audit

> [!NOTE]
> **UI·UX 점검 (`v1.6.0`, 2026-12-06):** 용어를 "HWP 저장 고정"으로 통일하고, 스위치 문구가 선택한 한글의 실제 적용 여부를 보여 주도록 바꿨으며, 화면을 재배치하고(고급 설정 접힘), GUI 기능에 대응하는 CLI 명령(`status`·`mode`·`compatible`·`verify`·`shortcut`·`associate`)을 추가했습니다. 자세한 내용은 [docs/UX-REVIEW.md](docs/UX-REVIEW.md)를 참고하세요. 자동 테스트 397개 통과(건너뜀 3).
>
> **후속 조치 완료 (`v1.5.2`, 2026-12-06):** 아래 감사에서 식별된 `ISSUE-001`~`ISSUE-007`, 주요 보완점(HTTPS 매 홉 리다이렉트 강제, 열려 있는 `.hwpx` 공유 위반 안내, CI `git pull --rebase`/`push` 종료 코드 검사, `LauncherWindowController` 분리 및 `net48` `--smoke` 불변조건 검증), 문서 불일치 4건이 모두 반영되었으며, `Build-Local.ps1` 기준 **369/369 passed, 0 failed, 3 skipped** 및 `--smoke`/x86 프로파일러 프로브 통과를 확인했습니다.

## 1. Executive Summary

* **프로젝트 전체 상태:** 전반적인 설계와 방어적 구현 수준은 매우 양호하다. 설치 파일을 수정하지 않는 x86 CLR ReJIT 프로파일러, 저널 기반 업데이트 트랜잭션 및 자동 롤백, 격리 워커 기반 HWPX→HWP COM 내보내기, 사용자별 원자적 설정 파일 및 다중 런처 직렬화 등 핵심 런타임 경계가 체계적으로 구현되어 있으며 기존 자동 테스트 343건과 GUI 스모크·x86 프로파일러 프로브도 모두 통과한다.
* **전체 위험도:** **Medium** (핵심 데이터 손상이나 저장 파일 파괴 위험은 낮으나, `.NET Framework 4.8` 배포 런타임 전용 크래시/실행 차단 버그와 프로세스 종료 경합으로 인한 오판이 확인됨)
* **가장 중요한 문제 5개:**
  1. **[ISSUE-001 / High / Confirmed]** `.NET Framework 4.8` 배포 바이너리(`HwpSaveHook.exe`)에서 레지스트리 파일 연결 명령 파싱 중 `WindowsIntegration.CommandExecutable`이 따옴표 포함 문자열을 반환하면 `Path.GetFileName`이 `ArgumentException`을 발생시키며, 호출부에서 이를 처리하지 않아 **문서 더블클릭 전체 실패 및 WPF GUI 크래시**로 이어진다(`.NET 10` 테스트 스위트에서는 BCL 동작 차이로 미검출).
  2. **[ISSUE-002 / High / Confirmed]** `HangulProcesses.GetState` 및 `SaveHookLauncher.IsHangulRunningInSession`이 프로세스 스냅샷 직후 종료된 `Hwp.exe`(예: 다중 문서 열기 시 전달자 프로세스)의 `Win32Exception(87)`/`InvalidOperationException`을 종료로 걸러내지 못하고 `RunningHangulState.Unknown` 또는 실행 중으로 오판한다.
  3. **[ISSUE-003 / Medium / Confirmed]** `UpdateInstaller.Apply`가 헬퍼 파일명을 대소문자 구분(`!=`)으로 `"HwpSaveHook.exe"`와 비교하고 다운로드 전 사전 검사도 없어, 파일명 대소문자가 다르거나 사본 이름으로 실행된 런처는 ZIP 다운로드 및 종료 뒤에야 업데이트가 실패한다.
  4. **[ISSUE-004 / Medium / Confirmed]** x86 프로파일러(`HwpSaveHookProfiler.cpp`)가 `VerifyTarget` 실패 시 `ReJITState: ... state=failed`를 기록하지 않아, 검증 불일치 시 6~12초 타임아웃까지 지연되고 GUI 백그라운드 관찰(`ObserveCompilation`)이 한글 종료 시까지 무한 폴링한다.
  5. **[ISSUE-005 / Medium / Likely]** `UpdateInstaller.CountOtherLauncherProcesses`가 관리자 권한으로 실행 중인 동일 설치본 런처를 감지하지 못해 교체 단계까지 진행 후 롤백되며, `WaitForParent`가 부모 종료 경합 `Win32Exception`을 처리하지 않는다.
* **데이터 손상/유실 가능성 여부:** **낮음(Low).**
  * 한글 설치 파일(`Hwp.exe`)은 읽기 전용으로만 검사하며 디스크·디지털 서명을 변경하지 않는다.
  * HWPX 내보내기는 임시 파일 + HWP5 구조 검사 + `publish-gate`로 기존 출력 파일과 원본을 덮어쓰지 않도록 보호된다.
  * 자동 업데이트는 ECDSA P-256 서명·SHA-256 검증, 내구성 저널(`UpdateTransaction`), 시작 스모크 검사 및 실패 시 자동 롤백으로 설치 손상을 방어한다.
  * 다만 `[ISSUE-001]`·`[ISSUE-002]`로 인해 문서 열기가 실패하거나 잘못된 경고/차단이 발생할 수 있으며, `[ISSUE-007]`의 `File.Replace` 일시 잠금 미재시도 시 설정/연동 백업 갱신이 실패할 수 있다.
* **가장 먼저 수정해야 할 영역:**
  1. `WindowsIntegration.cs`의 명령 파싱·`Path.GetFileName` 방어 및 호출부(`TransparentRunner.cs`, `MainWindow.Update.cs`) 예외 처리 보강 (`ISSUE-001`)
  2. `HangulProcesses.cs`·`SaveHookLauncher.cs`의 종료된 프로세스 vs 접근 거부(`ERROR_ACCESS_DENIED`) 구분 처리 (`ISSUE-002`)
  3. `net48` 런타임 기준 회귀 테스트 체계 추가 및 `UpdateInstaller.cs` 대소문자/파일명 검증 수정 (`ISSUE-003`)

---

## 2. Project Understanding

### 프로젝트 목적
교육기관용·공공기관용 한컴오피스 한글(실기 검증: 2018 `10.0.0.14945`, 2022 `12.0.0.4645`, 2024 `13.0.0.4288`)에서 `.hwp` 저장이 강제로 `.hwpx`로 전환되는 동작을, 설치 파일을 수정하지 않고 **실행 시 x86 CLR 프로파일러(ReJIT)** 를 연결해 `ConvertToHwpxPath`가 `false`를 반환하도록 바꿔 `.hwp` 저장을 유지한다. 추가로 등록된 한글 COM 오토메이션을 이용한 HWPX→HWP 내보내기, 바탕화면 바로가기·파일 연결 연동, 서명된 자동 업데이트를 제공한다.

### 주요 Entrypoint
* **배포 GUI / 투명 래퍼 / 업데이트·내보내기 워커:** [App.xaml.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/App.xaml.cs) (`HwpSaveHook.exe`, `.NET Framework 4.8`, x64 WPF)
  * `--export-worker`: HWPX→HWP COM 내보내기 격리 워커
  * `--smoke`: 배포·업데이트 전 자가 검증
  * `--apply-update` / `--recover-update`: 임시 스테이징 폴더에서 실행되는 업데이트 교체·복구 도우미
  * `--open [ARGS...]`: 바로가기·탐색기 문서 더블클릭용 투명 실행 모드
  * 인자 없음: [MainWindow.xaml.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/MainWindow.xaml.cs) WPF 메인 창 실행
* **CLI 진단·서명·자동화 도구:** [Program.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/launcher/Program.cs) → [LauncherCli.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/launcher/LauncherCli.cs) (`hwp-save-hook.dll`, `.NET 10`, win-x64)
  * `plan`, `launch`, `inspect`, `list`, `export-hwp`, `update-keygen`, `update-sign`, `update-verify`, `--export-worker`
* **네이티브 x86 CLR 프로파일러:** [HwpSaveHookProfiler.cpp](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/profiler/HwpSaveHookProfiler.cpp) (`HwpSaveHookProfiler.dll`, x86 C++17)
  * `DllGetClassObject` → `CProfiler` (`ICorProfilerCallback4`: `Initialize`, `ModuleLoadFinished`, `GetReJITParameters`, `ReJITCompilationFinished`, `ReJITError`, `Shutdown`)
* **보조 스크립트:** [inspect_format.py](file:///c:/twbeatles-repos/HwpLegacySave/tools/inspect_format.py) (저장 파일 형식 후보 판별), [Build-Local.ps1](file:///c:/twbeatles-repos/HwpLegacySave/Build-Local.ps1) (로컬 통합 빌드·프로브·테스트)

### 핵심 모듈
* **`core/Inspection/`**: [HwpBuildInspector.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Inspection/HwpBuildInspector.cs) (PE/ECMA-335 메타데이터·IL 호출 지문·강제 HWPX 코드 흔적 분석), [SavedFileInspector.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Inspection/SavedFileInspector.cs) (CFB/ZIP 기반 HWP5·HWPX 후보 판별), [FileIdentity.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Inspection/FileIdentity.cs) (`GetFileInformationByHandle` 및 SHA-256 동일 파일 판별)
* **`core/Discovery/`**: [HwpInstallations.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Discovery/HwpInstallations.cs) (레지스트리·COM·파일연결·실행 프로세스·시작 메뉴·고정 드라이브 탐색 및 제한 시간 래퍼), [HangulProcesses.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Discovery/HangulProcesses.cs) (실행 중 `Hwp.exe` 모듈 스냅샷 및 ReJIT 로그 기반 상태 판별)
* **`core/Execution/`**: [SaveHookLauncher.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Execution/SaveHookLauncher.cs) (검증 카탈로그·실행 계획 생성·단일 인스턴스/투명 실행), [TransparentRunner.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Execution/TransparentRunner.cs) (`--open` 흐름 오케스트레이터), [RejitStatus.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Execution/RejitStatus.cs) (프로파일러 로그 파싱·대기·정리), [HwpxExport.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Execution/HwpxExport.cs) (격리 워커 기반 COM 변환 및 게시 게이트)
* **`core/Platform/`**: [SaveHookSettings.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Platform/SaveHookSettings.cs) (사용자 설정 원자적 읽기/쓰기), [WindowsIntegration.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Platform/WindowsIntegration.cs) (`IShellLinkW` 바로가기 및 `HKCU\Software\Classes` 파일 연결 관리)
* **`core/Update/`**: [UpdateManifest.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Update/UpdateManifest.cs) (평면 JSON 파서·ECDSA P-256 서명 검증), [UpdateInstaller.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Update/UpdateInstaller.cs) (HTTPS 다운로드·재시도·스테이징·도우미 실행·결과 소비), [UpdateTransaction.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Update/UpdateTransaction.cs) (설치 폴더 잠금·저널 교체·스모크 검증·복구)
* **`gui/`**: `MainWindow` 분할 파일([MainWindow.xaml.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/MainWindow.xaml.cs), [MainWindow.Launch.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/MainWindow.Launch.cs), [MainWindow.Scan.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/MainWindow.Scan.cs), [MainWindow.Update.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/MainWindow.Update.cs), [MainWindow.Documents.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/MainWindow.Documents.cs)), [InstallationChoiceWindow.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/InstallationChoiceWindow.cs), [TransparentProgress.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/TransparentProgress.cs)

### 데이터 저장 방식
* **사용자 설정·상태 (`%LOCALAPPDATA%\HwpSaveHook\`):**
  * `save-mode.txt` (`on`/`off`), `compatible-mode.txt` (`on`/`off`), `hwp-path-preference.txt` (`auto`/`unset`/`manual:<path>`, 레거시 `hwp-path.txt`·`hwp-path-auto.txt` 폴백), `hwp-path-detected.txt` (자동 선택 캐시), `assoc-backup.txt` (`format=3`, 탭 구분 + Base64 원문 및 레지스트리 값 타입)
  * `logs\hwp-<guid>.log`: 프로파일러 실행 로그 (14일 / 200개 상한, 실행 중 프로세스 로그 보존)
  * `exports\<job-guid>\`: HWPX 내보내기 작업 디렉토리 (`lease`, `document`, `destination`, `publish-gate`, `response`)
  * `updates\`: 스테이징(`update-*`, `recovery-*`) 및 설치 경로 해시별 결과 파일(`result-<sha256>.txt`)
* **Windows 레지스트리 (`HKCU`):** `HKCU\Software\Classes\<ProgId>\shell\open\command` 및 필요 시 `HKCU\Software\Classes\.hwp`
* **설치 폴더 트랜잭션 (`.hwpsavehook-update` / `.hwpsavehook-update.lock`):** 백업·저널·커밋/복구 마커·잠금 파일

### 외부 의존성
* 관리 코드 외부 NuGet 패키지 없음(순수 BCL + Win32 P/Invoke + COM Interop).
* 배포 GUI는 대상 PC의 `.NET Framework 4.8` 런타임 사용, CLI·테스트는 `.NET 10` 사용.
* 네이티브 프로파일러는 MSVC x86 + 벤더링된 CLR 프로파일링 헤더(`profiler/inc/corprof.h` 등) + `ole32.lib`/`oleaut32.lib`/`uuid.lib`.
* 외부 네트워크: `raw.githubusercontent.com` (`updates/latest.json`) 및 `github.com` 릴리스 ZIP (HTTPS 전용).
* 외부 런타임 대상: 한컴오피스 한글(`Hwp.exe` x86 .NET Framework 4 WPF) 및 COM 서버(`HWPFrame.HwpObject` / `HWPFrame.HwpObject.2`).

### 핵심 실행 흐름
1. **GUI 한글 실행:** `App_Startup` → `MainWindow.Window_Loaded` → `Scan` (`HwpInstallations.FindAll` + `SaveHookLauncher.CreatePlan`) → `Launch_Click` → `Start` (설정·경로·계획 재검증) → `UpdateTransaction.UseRuntimeFiles` (공유 읽기 잠금 + 미복구 검사) → `SaveHookLauncher.Launch` (`Local\HwpSaveHook.Launch` 뮤텍스 + `IsHangulRunningInSession` + `COR_PROFILER*` 환경변수 설정) → `Hwp.exe` 기동 → `HwpSaveHookProfiler.dll` (`VerifyTarget` → 워커 `RequestReJIT` → 저장 시 `GetReJITParameters`가 `ldc.i4.0; ret` 주입) → `RejitLog.WaitAsync` / `ObserveCompilation` 상태 표시
2. **문서 더블클릭/바로가기 (`--open`):** `App_Startup` → `CanRelaunch` 검사(미복구 시 `LaunchRecoveryHelper`) → `RunTransparentAsync` → `TransparentRunner.RunAsync` → `RepairAssociation` → `ResolveLaunchAsync` (다중 설치 시 `Local\HwpSaveHook.InstallChoice` 뮤텍스 + `InstallationChoiceWindow`) → `ReadSettledStateAsync` (10초 내 시작 중 한글 대기) → 필요 시 일반 모드/미검증 창 사용자 확인 → `UpdateTransaction.UseRuntimeFiles` + `SaveHookLauncher.LaunchTransparent` (최대 2회 `HangulStartingException` 재시도) → `RejitLog.WaitAsync` → 전달 종료 시 기존 창 재확인 및 임시 로그 삭제
3. **HWPX → HWP 내보내기:** `Export_Click` / `export-hwp` → `HwpxExport.ExportAsync` (작업 폴더·lease 생성) → 자식 `--export-worker` 프로세스 실행 → `RunWorkerCore` (`ValidatePaths` → `StartSingleInstance` 하에 `HWPFrame.HwpObject` COM `Open`/`GetTextFile("HWP")`/`Clear`/`Quit` → Base64 디코딩 → HWP5 검사 → `TryClaimPublishGate` → `File.Move` 원자 게시) → `response` 반환
4. **자동 업데이트 및 복구:** `CheckForUpdate` (`HTTPS` + ECDSA P-256 + 만료 검증) → `InstallUpdate` (`CanWrite`, `CountOtherLauncherProcesses`, `IsHangulRunningInSession`) → `UpdateInstaller.Stage` (ZIP 다운로드 + SHA-256) → `LaunchHelper` + 부모 종료 → 헬퍼 `Apply` (부모 종료 대기 → 설치 폴더 배타 잠금 → 설치본 해시 일치·다른 런처 부재 재확인 → 매니페스트·ZIP 재검증 → `StartSingleInstance` 하에 `UpdateTransaction.Replace` [백업→저널→교체→`--smoke`→커밋/롤백]) → `WriteResult` → 새 런처 재실행

---

## 3. Audit Coverage & Limitations

* **실제 확인한 주요 모듈:**
  * 문서 및 워크플로: `README.md`, `docs/BUILD.md`, `docs/VERSION-COMPATIBILITY.md`, `docs/MANUAL-VERIFICATION.md`, `docs/superpowers/specs/2026-11-26-hwp-save-hook-design.md`, `updates/README.md`, `updates/latest.json`, `private/save-hook/README.md`, `private/save-hook/Directory.Build.props`, `Build-Local.ps1`, `.github/workflows/release.yml`, `.github/workflows/renew-manifest.yml`
  * 프로파일러(C++): `HwpSaveHookProfiler.cpp`, `Target.h`, `profiler/build.ps1`, `profiler/tools/InstantiateProbe.cpp`
  * 공용 코어(C#): `core/Inspection/*`, `core/Discovery/*`, `core/Execution/*`, `core/Platform/*`, `core/Update/*` 전체 파일 완독
  * GUI(WPF): `App.xaml.cs`, `MainWindow.xaml`, `MainWindow.xaml.cs`, `MainWindow.Launch.cs`, `MainWindow.Scan.cs`, `MainWindow.Update.cs`, `MainWindow.Documents.cs`, `InstallationChoiceWindow.cs`, `TransparentProgress.cs`, `HwpSaveHook.Gui.csproj` 전체 완독
  * CLI 및 도구: `launcher/Program.cs`, `LauncherCli.cs`, `InstallDiagnostics.cs`, `ExportCommand.cs`, `UpdateCommands.cs`, `tools/inspect_format.py` 전체 완독
  * 테스트 일부: `launcher.tests/Program.cs`, `IntegrationTests.cs`, `CliTests.cs`, `TransparentRunnerTests.cs`, `RegressionTests.cs`, `ConcurrencyTests.cs`
* **CodeGraph로 분석한 호출 관계:**
  * `codegraph_explore` MCP 도구를 5회 호출하여 `SaveHookLauncher` (18 callers), `RejitStatus` (17 callers), `UpdateManifest` (9 callers), `UpdateInstaller` (7 callers), `HangulProcesses`, `HwpBuildInspector`, `TransparentRunner`, `HwpxExport`, `WindowsIntegration`, `SaveHookSettings`, `ApplyUpdate → RecoverAfterParentExit → RecoverPendingUpdate` 호출 경로 및 `HwpSaveHookProfiler.cpp`/`Target.h` 구조를 우선 확인했다.
* **실행한 테스트:**
  * 기존 빌드된 통합 테스트 스위트 실행: `hwp-save-hook-tests.dll --cli dotnet.exe hwp-save-hook.dll` → **343/343 passed, 0 failed, 3 skipped** (`exit 0`; 스킵 3건은 로컬 PC 미설치 한글 2024 `13.0.0.711`, 2024 `13.0.0.4288`, 2018 `10.0.0.14945` 검사)
  * 배포 GUI 스모크 테스트 실행: `private/save-hook/dist/win-x64/HwpSaveHook.exe --smoke` → **PASS (`exit 0`)**
  * 배포 x86 프로파일러 프로브 실행: `InstantiateProbe.exe private/save-hook/dist/win-x64/profiler/HwpSaveHookProfiler.dll` → **PASS (`exit 0`)**
  * `.NET Framework 4.8` (PowerShell 5.1, CLR `4.0.30319.42000`)에서 `[System.IO.Path]::GetFileName('cmd /c "C:\Program Files\SomeApp\app.exe')` 직접 실행 → `ArgumentException: Illegal characters in path.` 재현 확인
* **확인하지 못한 환경/외부 서비스:**
  * 실제 한컴오피스 한글(2018/2020/2022/2024) 실설치본 기동, 실제 ReJIT 저장 결과, 실제 한글 COM 오토메이션(`HWPFrame.HwpObject`) 대화형 파일 접근 승인 흐름은 이 감사에서 실행하지 않았다.
  * GitHub Actions 실실행(`release.yml`, `renew-manifest.yml`) 및 실제 원격 HTTPS 서버 업데이트 다운로드는 실행하지 않았다.
  * `Build-Local.ps1` 전체 재빌드(배포 디렉토리 덮어쓰기 수반)는 코드·산출물 무변경 원칙에 따라 실행하지 않았다.
* **CodeGraph 또는 분석상의 한계:**
  * 프로젝트의 `.codegraph/` 인덱스가 `CodeGraph v1.6.4 (extraction 29)`로 생성되어 실행 중인 엔진(`v1.6.7`, extraction 30)보다 구버전이라는 경고가 출력되었고, 일부 심볼(`OnStartup` 등 XAML 이벤트 기반 진입점)이나 3-hop 초과 테스트 참조가 누락될 수 있었다. 이를 보완하기 위해 운영 소스 파일 전체를 직접 읽어 교차 검증했다.

---

## 4. High-Risk Issues

### [ISSUE-001] `.NET Framework 4.8` 배포 런타임에서 비표준 파일 연결 명령 파싱 시 `Path.GetFileName` 미처리 `ArgumentException`으로 GUI 크래시 및 문서 더블클릭 전체 실패

* **위치:**
  * [WindowsIntegration.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Platform/WindowsIntegration.cs#L257-L287) (`IsHangulCommand`, `IsWrapperCommand`, `CommandExecutable`)
  * [WindowsIntegration.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Platform/WindowsIntegration.cs#L371-L378) (`DescribeDefaultHwpApp`), [WindowsIntegration.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Platform/WindowsIntegration.cs#L637-L677) (`ClassifyWrapperCommand`)
  * [TransparentRunner.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Execution/TransparentRunner.cs#L209-L220) (`RepairAssociation`)
  * [MainWindow.Update.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/MainWindow.Update.cs#L145-L206) (`RefreshIntegrationStatus`, `RefreshIntegrationControls`), [MainWindow.Update.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/MainWindow.Update.cs#L235-L262) (`AssocChanged`)
* **우선순위:** High
* **신뢰도:** Confirmed
* **문제:** `WindowsIntegration.CommandExecutable`이 큰따옴표로 시작하지 않는 레지스트리 `shell\open\command` 값에서 첫 번째 `.exe`까지를 추출할 때, 앞선 토큰에 `.exe`가 없고 뒤 인자에 따옴표와 `.exe`가 포함돼 있으면 **큰따옴표(`"`)가 포함된 문자열**을 그대로 반환한다(예: `cmd /c "C:\Program Files\App\viewer.exe" "%1"` → `cmd /c "C:\Program Files\App\viewer.exe`). 이 값(또는 레지스트리의 불법 경로 문자 `<`, `>`, `|` 포함 문자열)이 보호 없이 `Path.GetFileName(...)`에 전달된다. 실제 배포 GUI(`HwpSaveHook.exe`)는 `.NET Framework 4.8`(`net48`)으로 컴파일되므로 `Path.GetFileName`이 `ArgumentException`을 던진다.
* **발생 조건:**
  * 한글 문서 확장자 6종(`.hwp`, `.hwpx`, `.hwt`, `.hwtx`, `.hml`, `.owpml`) 중 하나의 `UserChoice`/`UserChoiceLatest`, `HKCR\<ext>`, `OpenWithProgids`에 등록된 임의의 ProgId의 `shell\open\command`가 `cmd /c "C:\...\app.exe" "%1"`, `pwsh -File "..."` 등 따옴표가 중간에 포함된 비표준 명령이거나 손상된 문자를 포함하고 있는 환경.
  * 사용자가 더블클릭 연동을 켠 상태(`assoc-backup.txt` 존재)에서 문서를 더블클릭(`--open`)하거나, 런처 GUI를 열거나 활성화할 때 즉시 발생한다.
* **영향:**
  * **문서 더블클릭·바로가기 실행 전체 실패:** `TransparentRunner.RepairAssociation()`의 `catch` 필터(L215-216)에 `ArgumentException`이 누락돼 있어, 부가 기능인 연결 복구 실패가 `TransparentRunner.RunAsync`의 최외곽 `catch (Exception)`으로 전파되어 한글 자체를 실행하지 못하고 오류(exit 1)로 종료된다.
  * **WPF GUI 크래시 또는 연동 UI 마비:** `MainWindow.RefreshIntegrationStatus` 백그라운드 스레드(L158)도 `ArgumentException`을 잡지 못해 `RefreshIntegrationControls` 호출이 누락된다. 또한 UI 스레드의 `RefreshIntegrationControls`(L170, L202)가 `GetFileAssociationStatus`/`DescribeDefaultHwpApp`을 호출할 때 `ArgumentException`이 전혀 잡히지 않아 **앱 전체가 미처리 예외로 종료**된다.
* **근거:**
  * [HwpSaveHook.Gui.csproj](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/HwpSaveHook.Gui.csproj#L4): `<TargetFramework>net48</TargetFramework>`.
  * [WindowsIntegration.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Platform/WindowsIntegration.cs#L283-L284): `int exe = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); if (exe > 0) return trimmed.Substring(0, exe + 4);`
  * [WindowsIntegration.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Platform/WindowsIntegration.cs#L261): `Path.GetFileName(executable)`에 대한 예외 처리 없음(L269, L377, L669 동일).
  * PowerShell 5.1(CLR `4.0.30319.42000`, `.NET Framework 4.8`)에서 `[System.IO.Path]::GetFileName('cmd /c "C:\Program Files\SomeApp\app.exe')` 실행 시 `ArgumentException("Illegal characters in path.")` 직접 재현 확인.
* **반증 확인:**
  * `.NET 10` 자동 테스트(`launcher.tests`)에서 왜 통과했는가? → `.NET Core`/`.NET 10`의 `Path.GetFileName`은 불법 경로 문자에 대해 예외를 던지지 않도록 BCL 동작이 변경되었기 때문에, `net10.0-windows` 테스트만으로는 `net48` 배포 바이너리의 크래시를 탐지할 수 없다.
  * 상위 caller가 예외를 막아주는가? → `TransparentRunner.RepairAssociation`(L215)과 `MainWindow.RefreshIntegrationStatus`(L158) 모두 `ArgumentException`을 catch하지 않으며, `MainWindow.RefreshIntegrationControls`에는 `try/catch`가 없다.
* **호출/영향 범위:** `WindowsIntegration.CommandExecutable` ← `IsHangulCommand` / `IsWrapperCommand` / `DescribeDefaultHwpApp` ← `IsHangulProgId` ← `FindHangulProgIds` / `GetFileAssociationStatus` ← `RepairFileAssociation` / `EnableFileAssociation` / `DisableFileAssociation` ← `TransparentRunner.RepairAssociation`, `MainWindow.RefreshIntegrationStatus`, `MainWindow.RefreshIntegrationControls`, `MainWindow.AssocChanged`.
* **권장 수정 방향:**
  * `CommandExecutable`에서 따옴표로 시작하지 않는 경우 첫 번째 따옴표 이전 범위에서만 `.exe`를 찾거나 공백/따옴표 토큰 경계를 존중하도록 수정한다.
  * `WindowsIntegration` 내부에 `TryGetFileName(string path)` 헬퍼를 두어 `Path.GetFileName`의 `ArgumentException`을 안전하게 `null`로 변환하고, `TransparentRunner.RepairAssociation`과 `MainWindow.RefreshIntegrationStatus`의 `catch` 필터에도 `ArgumentException`을 포함한다.
* **필요한 회귀 테스트:** `.NET Framework 4.8` 실행 환경(또는 `--smoke`/전용 `net48` 테스트)에서 `cmd /c "C:\Program Files\App\tool.exe" "%1"`, `foo|bar.exe`, `a<b.exe` 같은 레지스트리 명령에 대해 `IsHangulCommand`, `IsWrapperCommand`, `ClassifyWrapperCommand`, `DescribeDefaultHwpApp`, `FindHangulProgIds`가 예외 없이 `false`/`Disabled`를 반환함을 검증.

---

### [ISSUE-002] 프로세스 종료 경합(race) 시 `HangulProcesses.GetState` 및 `SaveHookLauncher.IsHangulRunningInSession`의 예외 처리 오류로 인한 허위 `Unknown` 경고 및 실행 차단

* **위치:**
  * [HangulProcesses.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Discovery/HangulProcesses.cs#L82-L136) (`GetState`), [HangulProcesses.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Discovery/HangulProcesses.cs#L240-L280) (`HasModule`)
  * [SaveHookLauncher.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Execution/SaveHookLauncher.cs#L502-L532) (`IsHangulRunningInSession`)
* **우선순위:** High
* **신뢰도:** Confirmed
* **문제:**
  1. `HangulProcesses.GetState`는 `Process.GetProcessesByName("Hwp")` 직후 대상 프로세스가 종료되어 `SessionId` 또는 `HasExited` 접근 시 `InvalidOperationException`이나 `Win32Exception(ERROR_INVALID_PARAMETER=87)`이 발생하면, `catch` 블록에서 `continue`하지 않고 그대로 `any = true;`로 진행한다. 주석(L107)은 *"종료됐거나 핸들 조회가 거부된 프로세스는 아래 모듈 조회에서 다시 판정한다"*고 적혀 있으나, 실제 `HasModule`은 종료된 프로세스(`ERROR_INVALID_PARAMETER=87`)와 접근 거부(`ERROR_ACCESS_DENIED=5`)를 구분하지 않고 모두 `null`을 반환해 최종적으로 `RunningHangulState.Unknown`을 반환한다.
  2. `SaveHookLauncher.IsHangulRunningInSession` (L519-524) 역시 `catch (Win32Exception)`이 `ERROR_ACCESS_DENIED(5)`뿐 아니라 프로세스 종료로 인한 `ERROR_INVALID_PARAMETER(87)`까지 무조건 `return true`("한글 실행 중")로 처리하며, `catch (InvalidOperationException) when (instance.HasExited)`는 `HasExited` 자체가 실패해 예외를 던진 경우 `when` 필터가 실패해 예외가 밖으로 전파된다.
* **발생 조건:**
  * 이미 HWP 저장 모드로 실행 중인(시작 후 10초 이상 경과) 한글 창이 열려 있는 상태에서, 사용자가 탐색기에서 `.hwp` 문서를 2개 이상 빠르게 연속 더블클릭하거나 동시 열기할 때(먼저 실행된 전달자 `Hwp.exe`가 문서를 기존 창으로 넘기고 0.3초 만에 종료하는 시점과 다음 런처의 `GetStateForPath`가 겹칠 때).
  * 사용자가 한글을 닫은 직후 `[한글 열기]` 또는 `.hwp` 더블클릭을 실행할 때.
* **영향:**
  * 정상적으로 HWP 저장 모드가 적용된 한글 창이 떠 있음에도 허위로 `RunningHangulState.Unknown`이 반환되어 **"이미 실행 중인 한글에 HWP 저장 모드가 적용됐는지 확인할 수 없습니다"** 확인 창이 뜨거나, `ValidateTransparentState`가 **`HangulAlreadyRunningException`으로 문서 열기를 차단**한다.
  * 한글 종료 직후 `[한글 열기]`나 `export-hwp`가 허위로 `"실행 중인 한글이 있습니다"`로 거부되거나 `InvalidOperationException`이 발생할 수 있다.
* **근거:**
  * [HangulProcesses.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Discovery/HangulProcesses.cs#L95-L113): `try` 블록 예외 후 `continue` 없이 `any = true;` → `HasModule` 호출 → `hooked is null` → `unknown = true;`.
  * [HangulProcesses.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Discovery/HangulProcesses.cs#L246-L256): `CreateToolhelp32Snapshot` 실패 시 `ERROR_BAD_LENGTH(24)`·`ERROR_PARTIAL_COPY(299)`만 재시도하고 `ERROR_INVALID_PARAMETER(87)`(종료됨)와 `ERROR_ACCESS_DENIED(5)`(권한 거부)를 구분하지 않고 `null` 반환.
  * [SaveHookLauncher.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Execution/SaveHookLauncher.cs#L519-L524): `catch (Win32Exception)`이 모든 Win32 오류를 `return true`로 처리.
* **반증 확인:**
  * `HangulProcesses.WaitForSettledStateForPath`가 8초간 재폴링하여 일시 상태를 흡수하는가? → `WaitForSettledState`는 `HasStartingInstance(StartupWindow)`가 `true`일 때만 재시도한다. 종료된 전달자 프로세스는 `HasStartingInstance`에서 제외되고, 기존 한글 창은 10초 전에 시작되었으므로 `HasStartingInstance`는 `false`다. 따라서 재시도 없이 즉시 `Unknown`이 반환된다.
  * 다른 Windows 세션의 살아 있는 한글은 L97의 `instance.SessionId != session` 단락 평가로 먼저 걸러지므로 정상 제외되나, 같은 세션의 방금 종료된 프로세스는 걸러지지 않는다.
* **호출/영향 범위:** `HangulProcesses.GetState` ← `GetStateForPath` / `WaitForSettledStateForPath` ← `TransparentRunner.RunAsync`, `SaveHookLauncher.LaunchTransparent`, `MainWindow.Scan`, `MainWindow.RunOperation`; `SaveHookLauncher.IsHangulRunningInSession` ← `Launch`, `HwpxExport.RunWorkerCore`, `UpdateInstaller.Apply`, `RecoverAfterParentExit`, `MainWindow.InstallUpdate`.
* **권장 수정 방향:**
  * `Win32Exception.NativeErrorCode`를 확인해 `ERROR_ACCESS_DENIED (5)`인 경우에만 보수적으로 실행 중/`Unknown`으로 간주하고, `ERROR_INVALID_PARAMETER (87)` 또는 종료된 프로세스(`InvalidOperationException`)는 `continue`로 건너뛴다.
  * `HasModule`도 `ERROR_INVALID_PARAMETER (87)`을 "프로세스 종료"로 구분하는 반환값(예: 3상태가 아닌 `ModuleLookupResult`: `Found`, `NotFound`, `Exited`, `AccessDenied`)을 돌려주도록 개선한다.
* **필요한 회귀 테스트:** 스냅샷 직후 종료되는 단명 자식 프로세스를 반복 생성하면서 `GetState`와 `IsHangulRunningInSession`을 병렬 호출했을 때, 종료 경합으로 인해 `Unknown`이나 허위 `true`가 반환되지 않음을 검증.

---

### [ISSUE-003] 업데이트 도우미 실행 파일명 대소문자 구분 검증 및 사전 검사 누락으로 인한 업데이트 실패

* **위치:**
  * [UpdateInstaller.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Update/UpdateInstaller.cs#L211-L242) (`LaunchHelper`), [UpdateInstaller.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Update/UpdateInstaller.cs#L253-L259) (`Apply`)
  * [MainWindow.Update.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/MainWindow.Update.cs#L94-L131) (`InstallUpdate`)
* **우선순위:** Medium
* **신뢰도:** Confirmed
* **문제:**
  * `LaunchHelper` (L222)는 `Path.GetFileName(launcherExecutable)`을 그대로 헬퍼 파일명으로 복사한다.
  * 반면 `Apply` (L258)는 `Path.GetFileName(helperDirectory) != "helper" || Path.GetFileName(helper) != RequiredFiles[0]`처럼 **대소문자를 구분하는 문자열 비교(`!=`)** 를 사용한다(같은 파일 L256, L264, L370은 모두 `StringComparison.OrdinalIgnoreCase` 사용).
  * 또한 `MainWindow.InstallUpdate`는 다운로드(`Stage`) 전에 현재 실행 파일명이 `HwpSaveHook.exe`인지 검사하지 않는다.
* **발생 조건:**
  * 파일 시스템이나 명령줄/바로가기 호출에서 실행 파일 이름이 `hwpsavehook.exe`, `HWPSAVEHOOK.EXE` 등 대소문자가 다르게 기록·실행된 경우.
  * 또는 사용자가 릴리스 실행 파일을 `HwpSaveHook (1).exe` 등으로 이름 변경해 실행한 상태에서 자동 업데이트 설치를 누른 경우.
* **영향:**
  * 매니페스트 확인과 ZIP 전체 다운로드를 완료하고 현재 런처 창까지 종료한 뒤에야 헬퍼가 `"업데이트 도우미 실행 경로가 올바르지 않습니다."`로 실패한다.
  * 대소문자만 다른 정상 설치본(`hwpsavehook.exe`)에서는 자동 업데이트가 영구적으로 실패한다.
* **근거:**
  * [UpdateInstaller.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Update/UpdateInstaller.cs#L222): `string helper = Path.Combine(helperDir, Path.GetFileName(launcherExecutable));`
  * [UpdateInstaller.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Update/UpdateInstaller.cs#L258-L259): `if (Path.GetFileName(helperDirectory) != "helper" || Path.GetFileName(helper) != RequiredFiles[0]) throw new InvalidDataException(...);`
  * 반면 복구 도우미([UpdateInstaller.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Update/UpdateInstaller.cs#L406))는 `RequiredFiles[0]`을 고정 사용해 비대칭이다.
* **반증 확인:**
  * `WindowsIntegration.GetCurrentLauncherExecutablePath()`는 `Assembly.GetEntryAssembly()?.Location` 또는 `MainModule.FileName`을 반환하며, Windows에서 파일 자체가 소문자로 저장되어 있거나 소문자 경로로 기동된 경우 대소문자가 보존될 수 있다.
  * `UpdateTransaction` 롤백 경로는 아직 진입 전이므로 파일 손상은 없으나, 정상 Windows 환경에서 대소문자 차이만으로 업데이트 기능이 실패한다.
* **호출/영향 범위:** `MainWindow.InstallUpdate` → `UpdateInstaller.LaunchHelper` → `App.ApplyUpdate` → `UpdateInstaller.Apply`.
* **권장 수정 방향:**
  * `Apply` L258의 디렉토리·파일명 비교를 `StringComparison.OrdinalIgnoreCase`로 변경하고, `LaunchHelper`에서도 `Path.GetFileName(launcherExecutable)`이 `RequiredFiles[0]`(`OrdinalIgnoreCase`)과 다르면 `InstallUpdate` 단계에서 다운로드 전에 명확한 안내("실행 파일 이름이 HwpSaveHook.exe여야 자동 업데이트할 수 있습니다")를 표시한다.
* **필요한 회귀 테스트:** `hwpsavehook.exe` 소문자 경로로 실행한 헬퍼가 `UpdateInstaller.Apply`의 경로 검증을 통과하는지, 그리고 `HwpSaveHook (1).exe`는 `LaunchHelper` 이전에 명확한 오류로 거부되는지 검증.

---

### [ISSUE-004] 프로파일러 대상 검증 실패 시 `ReJITState: ... state=failed` 미기록으로 인한 6~12초 지연 및 GUI 무한 백그라운드 폴링

* **위치:**
  * [HwpSaveHookProfiler.cpp](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/profiler/HwpSaveHookProfiler.cpp#L229-L268) (`ModuleLoadFinished`), [HwpSaveHookProfiler.cpp](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/profiler/HwpSaveHookProfiler.cpp#L426-L501) (`VerifyTarget`)
  * [MainWindow.Launch.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/MainWindow.Launch.cs#L200-L205) (`Start`), [MainWindow.Launch.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/MainWindow.Launch.cs#L219-L233) (`ObserveCompilation`)
  * [TransparentRunner.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Execution/TransparentRunner.cs#L147-L156) (`RunAsync`)
* **우선순위:** Medium
* **신뢰도:** Confirmed
* **문제:** 프로파일러가 `Hwp.exe` 메인 모듈을 로드한 뒤 `VerifyTarget(moduleId)`에서 검증에 실패한 경우(메타데이터 로드 실패, 대상 메서드 미발견/2개 이상 모호함, `compatible` 모드 토큰 불일치, `verified` 모드 MVID·토큰 미등록), 진단 텍스트만 로그에 남기고 **`LogRejitState(..., "failed")`를 기록하지 않는다**. 이로 인해 런처의 `RejitLog.WaitAsync`는 실패가 이미 확정됐음에도 6초(GUI·CLI) 또는 12초(투명 실행) 제한 시간까지 대기한 뒤 `RejitStatus.NotObserved`를 반환한다. 특히 GUI `Start()`는 `status is RejitStatus.RequestAccepted or RejitStatus.NotObserved`이면 `ObserveCompilation(..., timeout: null)`을 시작해 **한글이 종료될 때까지 500ms마다 로그를 무한히 재읽기**하며 `"적용에 실패했습니다"` 대신 `"아직 확인되지 않았습니다"` 상태로 남는다.
* **발생 조건:**
  * `HwpBuildCatalog.Verified`와 `profiler/Target.h`의 `VERIFIED_TARGETS`가 어긋난 빌드(또는 구버전 프로파일러 DLL이 혼재된 배포).
  * 런처의 `CreatePlan` 직후와 `Hwp.exe` 실행 사이에 바이너리가 변경되거나, 개발자 `--expected-sha256` 핀으로 대상 메서드가 다른 빌드를 실행한 경우.
  * CLR 메타데이터 읽기 실패(`GetModuleMetaData` 오류) 발생 시.
* **영향:**
  * fail-safe 실패가 즉각적으로 `RejitStatus.Failed`로 전파되지 않아 사용자 대기 시간이 6~12초 늘어나고, GUI에서 명확한 실패 안내 대신 미확인 상태가 유지되며 백그라운드 I/O 폴링이 계속된다.
* **근거:**
  * [HwpSaveHookProfiler.cpp](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/profiler/HwpSaveHookProfiler.cpp#L443-L498): `VerifyTarget`의 모든 실패 분기에서 `Log(...)`만 호출하고 `LogRejitState(..., "failed")` 호출 없음.
  * [MainWindow.Launch.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/MainWindow.Launch.cs#L203-L204): `continueObserving = status is RejitStatus.RequestAccepted or RejitStatus.NotObserved; if (continueObserving) _ = ObserveCompilation(...);`
  * [RejitStatus.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Execution/RejitStatus.cs#L223-L227): `waitForCompilation: true, timeout: null` 시 프로세스 종료 전까지 500ms 간격 무한 루프.
* **반증 확인:**
  * `Hwp.exe` 외의 다른 모듈 로드 시 `VerifyTarget` L436(`_wcsicmp(path, m_executable) != 0`)에서 빠르게 반환되므로, `m_executable`과 일치하는 메인 모듈에 대한 L443 이후의 실패 분기에서만 `LogRejitState(m_expectedToken, "failed")`를 기록하면 오탐이 없다.
  * `SaveHookLauncher.CreatePlan`이 `HWP_SAVEHOOK_TARGET_TOKEN`을 항상 환경변수로 전달하므로 `m_expectedToken`은 프로파일러 `Initialize` 시점에 이미 확보되어 있다.
* **호출/영향 범위:** `HwpSaveHookProfiler.cpp` (`ModuleLoadFinished` → `VerifyTarget`) → 로그 파일 → `RejitLog.ReadStatus` / `WaitAsync` / `ReadRunning` → `MainWindow.Launch`, `TransparentRunner`, `LauncherCli`, `HangulProcesses`.
* **권장 수정 방향:**
  * `VerifyTarget`에서 메인 모듈 경로(`_wcsicmp(path, m_executable) == 0`)가 일치한 뒤 메타데이터/시그니처/토큰/MVID 검증에 실패하면 `if (m_expectedToken != mdTokenNil) LogRejitState(m_expectedToken, "failed");`를 기록한다.
* **필요한 회귀 테스트:** `RejitLog.ReadStatus`에 `VerifyTarget` 실패 로그 시퀀스를 주입해 타임아웃 없이 즉시 `RejitStatus.Failed`를 반환하는지 검증(및 프로파일러 통합 테스트에서 불일치 토큰 시 즉시 `failed` 기록 확인).

---

### [ISSUE-005] `UpdateInstaller.CountOtherLauncherProcesses`의 권한 거부(`Access Denied`) 누락 및 `WaitForParent`의 종료 경합 `Win32Exception` 미처리

* **위치:**
  * [UpdateInstaller.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Update/UpdateInstaller.cs#L435-L457) (`CountOtherLauncherProcesses`)
  * [UpdateInstaller.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Update/UpdateInstaller.cs#L556-L574) (`WaitForParent`)
* **우선순위:** Medium
* **신뢰도:** Likely
* **문제:**
  1. `CountOtherLauncherProcesses`는 같은 프로세스 이름(`HwpSaveHook`)의 다른 프로세스를 검사할 때 `process.HasExited`에서 `Win32Exception(ERROR_ACCESS_DENIED)`이 나면 `catch`에서 삼키고 건너뛰며, `HwpInstallations.TryGetProcessPath(process.Id)`가 권한 부족으로 `null`을 반환해도 `count`를 올리지 않는다. 따라서 **관리자 권한(elevated)으로 실행 중인 같은 설치 폴더의 다른 `HwpSaveHook.exe` 창**을 감지하지 못한다.
  2. `WaitForParent` (L563-568)는 `Process.GetProcessById(processId)`로 객체를 얻은 뒤 `parent.HasExited`·`parent.StartTime` 접근 시 `InvalidOperationException`만 잡는다. 부모 런처가 `GetProcessById` 직후 완전히 종료되어 `OpenProcess`가 `Win32Exception(ERROR_INVALID_PARAMETER=87)`을 던지면 `Apply` 전체가 `"failed"`로 중단된다.
* **발생 조건:**
  * 같은 폴더의 `HwpSaveHook.exe` 하나를 관리자 권한으로 열어 둔 채, 일반 권한의 다른 `HwpSaveHook.exe` 창에서 업데이트 설치를 진행할 때.
  * 업데이트/복구 도우미가 부모 프로세스 종료와 정확히 맞물려 `WaitForParent`에 진입할 때.
* **영향:**
  * 사전 경고 없이 ZIP을 내려받고 부모 창을 닫은 뒤 파일 교체 단계에서 `MoveFileEx` 실패로 롤백된다(설치 파일은 롤백으로 보존되나 불필요한 다운로드·재시작 발생).
  * `WaitForParent` 경합 시 정상적으로 부모가 종료됐음에도 업데이트가 실패 처리된다.
* **근거:**
  * [UpdateInstaller.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Update/UpdateInstaller.cs#L449-L453): `TryGetProcessPath`가 `null`이거나 `HasExited`가 `Win32Exception`을 던지면 `count` 미증가.
  * [UpdateInstaller.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Update/UpdateInstaller.cs#L563-L567): `catch (InvalidOperationException) when (parent.HasExited)`만 존재하고 `Win32Exception` 처리 없음.
* **반증 확인:**
  * `UpdateTransaction.Replace`가 파일 교체 실패 시 자동 롤백하므로 설치 폴더 손상은 발생하지 않는다. 그러나 `docs/BUILD.md` L75가 보장하려는 "내려받기 전과 교체 직전 다른 런처 차단"이 elevated 창에 대해 무력화되며, `WaitForParent`의 종료 경합 예외는 `Apply`의 외부 `catch`로 빠져 `"failed"`가 된다.
* **호출/영향 범위:** `MainWindow.InstallUpdate`, `UpdateInstaller.Apply`, `UpdateInstaller.RecoverPendingUpdate`, `UpdateInstaller.RecoverAfterParentExit`.
* **권장 수정 방향:**
  * `CountOtherLauncherProcesses`에서 같은 세션(`SessionId == current.SessionId`)의 `HwpSaveHook` 프로세스에 대해 `ERROR_ACCESS_DENIED (5)` 또는 경로 조회 불가(`TryGetProcessPath == null`이면서 `HasExited == false`)인 경우 보수적으로 `count++` 처리한다.
  * `WaitForParent`에서 `Win32Exception` 중 `NativeErrorCode == 87` (`ERROR_INVALID_PARAMETER`)을 부모 종료로 간주해 정상 반환하도록 보강한다.
* **필요한 회귀 테스트:** `WaitForParent`에 이미 종료 직전인 PID를 넘겼을 때 `TimeoutException`/`Win32Exception` 없이 반환되는지, 그리고 `CountOtherLauncherProcesses`에 접근 불가 프로세스 시뮬레이션 시 보수적으로 감지하는지 검증.

---

### [ISSUE-006] `SaveHookSettings.WriteSettingAtomic`의 `File.Replace`(`ReplaceFileW`) 일시 잠금 오류 미재시도

* **위치:**
  * [SaveHookSettings.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Platform/SaveHookSettings.cs#L231-L260) (`WriteSettingAtomic`)
* **우선순위:** Medium
* **신뢰도:** Likely
* **문제:** `WriteSettingAtomic`은 기존 설정 파일을 `File.Replace(temporaryFile, path, null)`로 원자적 교체하며, `IOException` 중 Win32 코드 `2, 32, 80, 183`에 대해서만 최대 4회 재시도한다. 그러나 Windows의 `ReplaceFileW` API는 백신 실시간 스캔(Windows Defender 등)이나 다른 런처 프로세스의 동시 읽기/교체와 겹칠 때 `ERROR_ACCESS_DENIED (5)`(`.NET`에서 `UnauthorizedAccessException`) 또는 `ERROR_UNABLE_TO_REMOVE_REPLACED (1175)`, `ERROR_UNABLE_TO_MOVE_REPLACEMENT (1176)`, `ERROR_UNABLE_TO_MOVE_REPLACEMENT_2 (1177)`(`IOException`)을 빈번히 반환한다. 이 코드들은 재시도 조건에 빠져 있어 첫 충돌 시 즉시 예외가 전파된다.
* **발생 조건:**
  * 여러 런처 창이나 다중 문서 더블클릭이 동시에 설정 파일을 읽고 쓰거나, 백신·인덱서가 `%LOCALAPPDATA%\HwpSaveHook\*.txt` 파일을 짧은 순간 점유할 때.
* **영향:**
  * `WriteHookEnabled`, `WriteCompatibleEnabled`, `WriteSelectedPath`, `WriteAutomaticPath`, `WindowsIntegration.WriteAssociationBackup`이 일시적 잠금으로 실패한다. 특히 `EnableAssociationCore` 도중 `assoc-backup.txt` 쓰기가 실패하면 레지스트리 연동 변경이 중단된다.
* **근거:**
  * [SaveHookSettings.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Platform/SaveHookSettings.cs#L243-L250): `catch (IOException error) when (attempt < 4 && ((error.HResult & 0xffff) is 2 or 32 or 80 or 183))`.
* **반증 확인:**
  * `WriteAssociationBackup`은 `WithAssociationLock` 전역 뮤텍스 안에서 호출되어 다른 런처의 동시 쓰기와는 직렬화되지만, 백신 스캐너나 뮤텍스 밖 읽기(`IsFileAssociationOptedIn` 등)와의 충돌은 막지 못한다.
  * `WriteHookEnabled`/`WriteSelectedPath`/`WriteAutomaticPath`는 별도 쓰기 뮤텍스가 없어 동시 쓰기 시 `ReplaceFileW` 충돌이 실제로 발생할 수 있다.
* **호출/영향 범위:** `SaveHookSettings.WriteSettingAtomic` ← `WriteHookEnabled`, `WriteCompatibleEnabled`, `WriteSelectedPath`, `WriteAutomaticPath`, `TryWriteDetectedPath`, `WindowsIntegration.WriteAssociationBackup`, `UpdateInstaller.WriteResult`.
* **권장 수정 방향:**
  * `WriteSettingAtomic` 재시도 조건에 `IOException`의 Win32 오류 `1175, 1176, 1177`과 `UnauthorizedAccessException`(파일이 읽기 전용이 아닌 경우 한정)을 추가하거나, `UpdateTransaction`처럼 `MoveFileExW(MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)`를 사용한다.
* **필요한 회귀 테스트:** 다수 스레드/프로세스가 동일 설정 파일에 동시에 `WriteSelectedPath`/`WriteHookEnabled`와 `ReadPathPreference`/`ReadHookEnabled`를 수백 회 반복 호출해도 `UnauthorizedAccessException`이나 `IOException(1175~1177)` 없이 일관된 값을 유지하는 스트레스 테스트.

---

### [ISSUE-007] `MainWindow.RunOperation`이 뮤텍스 경합 사유(`HangulAlreadyRunningException`)를 "실행 중인 한글 종료" 안내로 덮어씀

* **위치:**
  * [MainWindow.xaml.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/MainWindow.xaml.cs#L150-L175) (`RunOperation`)
  * [SaveHookLauncher.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Execution/SaveHookLauncher.cs#L483-L500) (`StartSingleInstance`)
* **우선순위:** Low
* **신뢰도:** Confirmed
* **문제:** `SaveHookLauncher.StartSingleInstance`는 `Local\HwpSaveHook.Launch` 뮤텍스 획득이 3초 초과 실패할 때 `"한글 시작, HWP 내보내기 또는 업데이트가 진행 중입니다. 작업이 끝난 뒤 다시 시도하세요."` 메시지로 `HangulAlreadyRunningException`을 던진다. 그러나 `MainWindow.RunOperation` (L156-160)은 이 예외의 `error.Message`를 무시하고 `HangulProcesses.GetState()`를 조회한 뒤 실행 중인 한글이 없으면(`None`) 무조건 `"실행 중인 한글을 종료한 뒤 다시 시도하세요."`로 덮어쓴다.
* **발생 조건:** 다른 런처 창이나 CLI가 HWPX 내보내기(`export-hwp`, 최대 2분 뮤텍스 점유) 또는 업데이트를 진행 중이어서 아직 `Hwp.exe` 프로세스가 뜨지 않은 상태에서, GUI 창에서 `[한글 열기]`를 눌렀을 때.
* **영향:** 사용자에게 존재하지 않는 한글 프로세스를 종료하라는 오해를 유발하는 문구가 표시되어 실제 원인(다른 작업 진행 중)을 파악하기 어렵다.
* **근거:**
  * [MainWindow.xaml.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/MainWindow.xaml.cs#L156-L160): `catch (HangulAlreadyRunningException)`이 예외 객체를 바인딩조차 하지 않고 `DescribeRunningHangul(...) ?? "실행 중인 한글을 종료한 뒤 다시 시도하세요."`를 할당.
* **반증 확인:** `MainWindow.Documents.cs`의 `Export_Click`은 내부에서 `HangulAlreadyRunningException`을 별도로 잡으므로 영향받지 않으나, `MainWindow.Launch.cs`의 `Start()`는 `RunOperation`의 catch로 직행하므로 그대로 노출된다.
* **호출/영향 범위:** `MainWindow.Start` → `MainWindow.RunOperation`.
* **권장 수정 방향:** `catch (HangulAlreadyRunningException error)`로 받아 `DescribeRunningHangul(...) ?? error.Message`를 표시한다.
* **필요한 회귀 테스트:** `Local\HwpSaveHook.Launch` 뮤텍스가 외부에서 점유된 상태(한글 프로세스 없음)에서 `StartSingleInstance` 실패 메시지가 보존되는지 확인.

---

## 5. Potential Functional Gaps

* **Confirmed Gap — `.NET Framework 4.8` 런타임 대상 자동 테스트 부재:**
  * 배포 GUI·투명 실행·업데이트 도우미·내보내기 워커(`HwpSaveHook.exe`)는 `net48`이지만, 테스트 스위트(`launcher.tests`)는 `net10.0-windows`에서만 실행된다. 이로 인해 `#if NETFRAMEWORK` 분기 코드(`SaveHookLauncher.QuoteArgument`, `HwpxExport`의 `start.Arguments` 조립, `ServicePointManager.SecurityProtocol`) 및 `net48` 전용 BCL 예외 동작(`[ISSUE-001]`)이 CI에서 검증되지 않는다.
* **Confirmed Gap — GUI(`MainWindow`/`App`) 로직 자동 테스트 부재:**
  * `--smoke`는 `new MainWindow(smoke: true)`(이벤트 구독·초기화 조기 반환)와 `InstallationChoiceWindow` 생성만 검사한다. `MainWindow.Launch`/`Scan`/`Update`/`Documents`의 UI 상태 전이, `OnClosing` 취소 연계, `ApplyUpdate` 재시도 루프에 대한 자동 테스트가 없다.
* **Confirmed Gap — 자동 업데이트 시 구버전 폐기 파일 정리(Stale file removal) 미지원:**
  * `UpdateTransaction.Replace`는 새 ZIP에 포함된 파일만 교체하고 기존 폴더의 나머지 파일을 유지한다. 향후 릴리스에서 DLL·리소스 파일이 제거될 경우 구버전 파일이 설치 폴더에 계속 남는다(`Build-Local.ps1` L28-31에는 구버전 `HwpSaveHook.Core.dll` 수동 삭제가 있으나 자동 업데이터에는 삭제 목록 개념이 없다).
* **Likely Gap — `HKLM`의 `ddeexec` 서브키 간섭 미처리:**
  * `WindowsIntegration.EnableAssociationCore`는 `HKCU\Software\Classes\<ProgId>\shell\open\command`만 덮어쓴다. 만약 특정 한글 버전이나 설치 환경의 `HKLM\Software\Classes\<ProgId>\shell\open\ddeexec`가 등록돼 있다면, Windows Shell이 `HKCR` 병합 뷰를 통해 `HwpSaveHook.exe`에 DDE 연결을 시도해 문서 열기가 지연되거나 실패할 수 있다.
* **Likely Gap — HTTPS 리다이렉트 중간 평문 HTTP 경유 미차단:**
  * `UpdateInstaller.DownloadAttempt`는 `AllowAutoRedirect = true`로 설정한 뒤 최종 `response.ResponseUri.Scheme == "https"`만 확인하므로, `https → http → https` 형태의 중간 홉 다운그레이드를 차단하지 못한다(서명·SHA-256으로 위변조는 차단되나 수동 리다이렉트 검사로 보강 가능).
* **Likely Gap — 실험(compatible) 모드 IL 지문 및 `HncOfficeModule` 탐색 한계:**
  * `HwpBuildInspector.CallsOf`는 IL 명령어 경계를 디코딩하지 않고 1바이트 슬라이딩 스캔을 수행하며, `MatchesSemantics`는 분기 조건·반전 여부 없이 호출 이름 등장 순서만 검사한다. 또한 `DetectForcedHwpxCode`는 같은 폴더에 `HncOfficeModule.dll`이 존재하면 `HncOfficeModule*.dll`을 추가 탐색하지 않는다.
* **Likely Gap — CI 워크플로(`release.yml`, `renew-manifest.yml`)의 `git pull --rebase` 실패 코드 미검사:**
  * 두 워크플로의 마지막 게시 단계에서 `git pull --rebase origin main` 직후 `$LASTEXITCODE`를 확인하지 않고 곧바로 `git push origin HEAD:main`을 실행한다. 동시 푸시 충돌 시 불명확한 오류를 남길 수 있다.
* **추정 — 다중 문서 동시 열기 시 설치 선택 창 취소 연쇄:**
  * 선택 이력이 없는 다중 설치 환경에서 탐색기로 여러 문서를 한꺼번에 열었을 때 첫 번째 선택 창에서 [취소]를 누르면 선호가 저장되지 않으므로, `Local\HwpSaveHook.InstallChoice` 뮤텍스를 기다리던 나머지 런처들이 순차적으로 선택 창을 다시 띄우게 된다.
* **추정 — 한글에 열려 있는 `.hwpx` 파일 형식 검사 시 안내 비대칭:**
  * `SavedFileInspector.InspectCompoundFile`은 공유 위반(`0x80030020`) 시 *"문서가 열려 있습니다. 한글에서 문서를 닫은 뒤 형식을 다시 확인하세요."*라고 안내하지만, `InspectZip`은 `ZipFile.OpenRead`(`FileShare.Read`) 실패 시 일반 `IOException` 메시지만 표시한다.

---

## 6. Documentation Mismatches

1. **[2026-11-26-hwp-save-hook-design.md](file:///c:/twbeatles-repos/HwpLegacySave/docs/superpowers/specs/2026-11-26-hwp-save-hook-design.md#L3-L22) — 검증 빌드 목록 및 대상 타입 구버전 기재:**
   * 문서에는 검증 빌드가 **한글 2022 교육기관용 `12.0.0.4645` 1종**이며 프로파일러가 `Hwp.HwpFrame::ConvertToHwpxPath`만 찾는다고 기술되어 있다.
   * 실제 구현([SaveHookLauncher.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/core/Execution/SaveHookLauncher.cs#L66-L79), [Target.h](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/profiler/Target.h#L19-L42))은 **한글 2018 `10.0.0.14945`**, **한글 2022 `12.0.0.4645`**, **한글 2024 `13.0.0.4288`** 3종을 검증 빌드로 포함하며, `Hwp.HwpFrame`과 `Hwp.HwpEditorFrame` 두 타입을 모두 지원한다.
2. **[VERSION-COMPATIBILITY.md](file:///c:/twbeatles-repos/HwpLegacySave/docs/VERSION-COMPATIBILITY.md#L65) — HWPX 내보내기 검증 범위 문구 충돌:**
   * L65에 *"런처의 내보내기 실기 검증 범위는 2022 교육기관용입니다."*라고 남아 있으나, 같은 문서 L3·L134·L162 및 [README.md](file:///c:/twbeatles-repos/HwpLegacySave/README.md#L51)에서는 한글 2024(`13.0.0.711`, `13.0.0.4288`) 오토메이션 내보내기도 실기 검증했다고 명시한다.
3. **[BUILD.md](file:///c:/twbeatles-repos/HwpLegacySave/docs/BUILD.md#L103-L108) — CLI 종료 코드 표 누락:**
   * CLI 종료 코드 표에 `0, 2, 3, 5`만 기재되어 있으나, [ExportCommand.cs](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/launcher/ExportCommand.cs#L74-L85)는 `export-hwp` 취소 시 `130`, 일반 오류 시 `1`을 반환한다.
4. **[MANUAL-VERIFICATION.md](file:///c:/twbeatles-repos/HwpLegacySave/docs/MANUAL-VERIFICATION.md#L11) — UI 버튼 라벨 오기:**
   * `[저장한 파일 형식 확인]`으로 표기되어 있으나 실제 XAML([MainWindow.xaml](file:///c:/twbeatles-repos/HwpLegacySave/private/save-hook/gui/MainWindow.xaml#L197))과 `README.md` 표기는 `[저장 파일 형식 확인]`이다.

---

## 7. Recommended Fix Plan

### Phase 1 — Immediate
1. **`ISSUE-001` 수정:** `WindowsIntegration.CommandExecutable`의 따옴표/토큰 파싱을 고치고, `WindowsIntegration` 내 `Path.GetFileName` 호출을 `ArgumentException`에 안전한 헬퍼로 감싸며, `TransparentRunner.RepairAssociation`과 `MainWindow.RefreshIntegrationStatus`/`RefreshIntegrationControls`의 예외 경계를 보강한다.
2. **`ISSUE-002` 수정:** `HangulProcesses.GetState`, `HasModule`, `SaveHookLauncher.IsHangulRunningInSession`에서 `ERROR_ACCESS_DENIED (5)`와 프로세스 종료(`ERROR_INVALID_PARAMETER (87)` / `InvalidOperationException`)를 명확히 분리해 종료 경합으로 인한 허위 `Unknown`/실행 중 오판을 제거한다.

### Phase 2 — Stability
1. **`ISSUE-003` 수정:** `UpdateInstaller.Apply` L258의 디렉토리·파일명 비교를 `OrdinalIgnoreCase`로 바꾸고, `InstallUpdate` 및 `LaunchHelper` 진입 시 실행 파일명이 `HwpSaveHook.exe`인지 사전 검증한다.
2. **`ISSUE-004` 수정:** `HwpSaveHookProfiler.cpp`의 `VerifyTarget`에서 메인 모듈 검증 실패 시 `LogRejitState(m_expectedToken, "failed")`를 기록해 런처가 타임아웃 없이 즉시 실패를 인지하도록 한다.
3. **`ISSUE-005` 수정:** `UpdateInstaller.CountOtherLauncherProcesses`가 같은 세션의 접근 거부(`ERROR_ACCESS_DENIED`) 동명 런처를 보수적으로 카운트하도록 수정하고, `WaitForParent`가 `Win32Exception(87)`을 부모 종료로 처리하게 한다.
4. **`ISSUE-006` 수정:** `SaveHookSettings.WriteSettingAtomic`의 재시도 대상에 `ReplaceFileW` 일시 오류(`1175~1177` 및 비-읽기전용 `UnauthorizedAccessException`)를 추가하거나 `MoveFileExW`로 교체한다.
5. **`ISSUE-007` 수정 및 문서 동기화:** `MainWindow.RunOperation`이 실행 중인 한글이 없을 때 `HangulAlreadyRunningException.Message`를 유지하도록 고치고, 6절의 문서 불일치 4건을 갱신한다.

### Phase 3 — Structural
1. **멀티 타겟 테스트 도입:** `HwpSaveHook.Core`와 `launcher.tests`의 순수 코어 테스트를 `net48`과 `net10.0-windows` 양쪽에서 모두 실행(또는 `net48` 전용 회귀 실행기 추가)해 배포 런타임과 테스트 런타임의 BCL 격차를 없앤다.
2. **GUI 상태 머신 분리 및 테스트화:** `TransparentRunner`처럼 `MainWindow`의 스캔·실행·업데이트 상태 전이 로직을 순수 컨트롤러로 분리해 단위 테스트 커버리지를 확보한다.
3. **업데이트·다운로드 방어 심층화:** `UpdateInstaller.DownloadAttempt`에서 수동 리다이렉트 루프로 매 홉 HTTPS를 강제하고, 향후 구버전 파일 정리를 위한 선택적 제거 목록 지원과 CI 워크플로의 `git pull --rebase` 종료 코드 검사를 추가한다.

---

## 8. Test Recommendations

### Unit
* **비표준 명령 파싱 (`ISSUE-001`):** `WindowsIntegration.CommandExecutable`, `IsHangulCommand`, `IsWrapperCommand`, `ClassifyWrapperCommand`, `DescribeDefaultHwpApp`에 아래 입력을 전달해 예외 없이 기대 결과를 반환하는지 검증:
  * 입력: `cmd /c "C:\Program Files\App\viewer.exe" "%1"`, `foo|bar.exe "%1"`, `app<1>.exe`, `"C:\Program Files\HwpSaveHook.exe" --open "%1"`
  * 기대 결과: 비-한글/비-래퍼 명령은 예외 없이 `false`/`Disabled`, 유효 래퍼 명령은 `Enabled`/`PointsElsewhere` 반환.
* **업데이트 파일명 대소문자 및 변경 (`ISSUE-003`):**
  * 입력: 소문자 `hwpsavehook.exe` 헬퍼 경로 및 이름 변경된 `HwpSaveHook (1).exe` 경로
  * 기대 결과: 소문자 경로는 검증 통과, 이름 변경된 실행 파일은 다운로드 전 명확한 오류 반환.
* **프로파일러 검증 실패 로그 판정 (`ISSUE-004`):**
  * 입력: `ModuleLoadFinished: ...` 뒤 `ReJITState: token=0x06000244 state=failed`가 기록된 로그
  * 기대 결과: `RejitLog.WaitAsync`가 타임아웃을 기다리지 않고 첫 폴링에서 즉시 `RejitStatus.Failed` 반환.

### Integration
* **레지스트리 비표준 ProgId 공존 연동 복구 (`ISSUE-001`):**
  * 입력: 격리 `HKCU` 테스트 키의 `OpenWithProgids`에 정상 `Hwp.Document.120`과 함께 `cmd /c "C:\Tools\x.exe" "%1"`를 가진 서드파티 ProgId를 함께 등록한 뒤 `EnableFileAssociation`, `RepairFileAssociation`, `DisableFileAssociation` 실행.
  * 기대 결과: 서드파티 ProgId는 건드리지 않고 예외 없이 한글 ProgId만 정상 래핑·복구·해제.
* **뮤텍스 경합 시 GUI 메시지 보존 (`ISSUE-007`):**
  * 입력: 한글 프로세스가 없는 상태에서 테스트 스레드가 `Local\HwpSaveHook.Launch` 뮤텍스를 점유한 채 `SaveHookLauncher.StartSingleInstance` 호출.
  * 기대 결과: 반환된 `HangulAlreadyRunningException.Message`가 `"한글 시작, HWP 내보내기 또는 업데이트가 진행 중입니다..."`를 포함하며, 상태 문자열 조합 시 이 메시지가 유지됨.

### Concurrency
* **단명 프로세스 종료 경합 (`ISSUE-002`):**
  * 입력: 스레드 A가 즉시 종료되는 짧은 자식 프로세스를 50회 연속 생성하고, 스레드 B가 동시에 프로세스 상태 조회(`GetState` / `IsHangulRunningInSession` 로직)를 반복 실행.
  * 기대 결과: 종료 경합으로 인한 `RunningHangulState.Unknown` 오탐이나 미처리 `InvalidOperationException` 발생 횟수 `0`.
* **설정 파일 동시 읽기·쓰기 스트레스 (`ISSUE-006`):**
  * 입력: 4개 프로세스(또는 8개 스레드)가 동일 임시 설정 디렉토리에서 `WriteHookEnabled`/`WriteSelectedPath`와 `ReadHookEnabled`/`ReadPathPreference`를 각각 200회 동시 호출.
  * 기대 결과: `UnauthorizedAccessException` 및 `IOException(1175~1177)` 실패율 `0%`, 읽은 값은 항상 유효한 `on`/`off` 또는 완전한 경로 문자열.
* **부모 종료 직후 `WaitForParent` 경합 (`ISSUE-005`):**
  * 입력: 0~50ms 후 종료되는 자식 프로세스를 30회 반복 생성하고 종료 타이밍에 맞춰 `WaitForParent` 호출.
  * 기대 결과: 모든 회차에서 `Win32Exception`/`InvalidOperationException` 없이 정상 반환.

### Regression
* **`.NET Framework 4.8` 전용 회귀 스위트:**
  * 입력: `ISSUE-001`의 불법 경로 문자 케이스, `SaveHookLauncher.QuoteArgument`의 공백·따옴표·끝 백슬래시 케이스, `HwpxExport`의 `#if NETFRAMEWORK` 워커 인자 조립 케이스를 실제 `net48` 프로세스(또는 확장된 `--smoke`/별도 `net48` 테스트 실행기)에서 실행.
  * 기대 결과: `net48`과 `net10` 결과가 100% 동일하며 모든 케이스 통과.

### End-to-End & Platform-specific
* **Windows x64 / ARM64 에뮬레이션 다중 문서 연속 열기:**
  * 입력: HWP 모드로 실행 후 15초 이상 지난 한글 창이 열린 상태에서 탐색기로 `.hwp` 5개를 선택해 Enter 입력 후, 1초 간격으로 추가 `.hwp` 3개 연속 더블클릭.
  * 기대 결과: 허위 `Unknown` 경고 없이 모든 문서가 기존 한글 창에서 열리고 HWP5로 저장되며 임시 전달 로그가 남지 않음.
* **권한 혼합(Elevated + Standard) 업데이트 시도 (`ISSUE-005`):**
  * 입력: 동일 폴더의 `HwpSaveHook.exe` 한 창을 관리자 권한으로 열고, 일반 권한 창에서 업데이트 설치 클릭.
  * 기대 결과: ZIP 다운로드 전에 `"같은 위치에서 실행 중인 다른 런처 창..."` 안내를 표시하고 중단.

---

## 9. Final Assessment

* **Functional Correctness:** **Acceptable** — 핵심 ReJIT 후킹·빌드 판별·투명 실행·COM 내보내기·서명 업데이트 로직이 정교하고 대부분 정상 동작하지만, `net48` 레지스트리 파싱 예외(`ISSUE-001`)와 대소문자 업데이트 검증(`ISSUE-003`) 등 실제 기능 실패 지점이 남아 있다.
* **Runtime Stability:** **Needs Work** — `WindowsIntegration`의 미처리 `ArgumentException`으로 인한 WPF 크래시/더블클릭 전면 실패(`ISSUE-001`)와 프로세스 종료 경합 오판(`ISSUE-002`)이 실제 사용자 환경에서 런타임 안정성을 해칠 수 있다.
* **Data Integrity:** **Good** — 대상 한글 파일 무수정 원칙, HWPX 내보내기의 임시 파일+구조 검증+게시 게이트, 업데이트의 ECDSA P-256 서명+SHA-256+내구성 저널·자동 롤백이 데이터 손상/유실을 강하게 방어한다.
* **Error Resilience:** **Acceptable** — 네트워크 타임아웃/재시도, COM 워커 격리/취소, 설정 파일 폴백 등 오류 복구 장치가 잘 갖춰져 있으나, `ISSUE-001`·`ISSUE-004`·`ISSUE-005`·`ISSUE-006`의 예외 경계 누락 보완이 필요하다.
* **Cross-platform Robustness:** **Good** (Windows 전용 제품 범위 내) — Windows x64 + x86 WOW64, 32/64비트 레지스트리 뷰, 8.3/SUBST/정션 파일 식별자, UTF-8/한글·공백 경로 인용 처리가 잘 구현되어 있다. 다만 `net48` 배포본과 `net10` 테스트 간의 런타임 차이가 실제 결함(`ISSUE-001`)을 가렸다.
* **Test Confidence:** **Acceptable** — 343개 자동 테스트와 프로파일러 프로브가 코어·트랜잭션·CLI를 폭넓게 검증하지만, `net48` 배포 런타임 및 GUI 이벤트 계층에 대한 자동 검증 공백이 명확하다.

### 실제로 먼저 수정할 문제 3개
1. **`[ISSUE-001]` `WindowsIntegration.cs`의 `CommandExecutable` / `Path.GetFileName` `net48` `ArgumentException` 크래시 및 더블클릭 실패** — 서드파티 레지스트리 항목 하나로 런처 GUI와 모든 한글 문서 더블클릭이 완전히 마비되는 최고 위험 결함.
2. **`[ISSUE-002]` `HangulProcesses.GetState` 및 `SaveHookLauncher.IsHangulRunningInSession`의 프로세스 종료 경합 오판** — 일상적인 다중 문서 열기·한글 재실행 흐름에서 허위 `Unknown` 경고와 실행 차단을 유발하는 경합 결함.
3. **`[ISSUE-003]` `UpdateInstaller.Apply` 대소문자 구분 파일명 검증 및 사전 검사 누락** — 수정 범위가 매우 작으면서도 정상 Windows 환경의 자동 업데이트 실패를 확실히 예방할 수 있는 결함.
