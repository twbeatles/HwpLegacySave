# Project Audit — v1.6.0 기능·런타임 안정성 감사

- **기준:** `main` @ `04eda04` (v1.6.0 매니페스트 게시 커밋), 작업 트리 변경 없음
- **감사일:** 2026-12-07
- **방식:** 제품 코드 무수정. 읽기·호출 추적·기존 테스트 실행·임시 폴더 재현만 수행했다.
- **조치 상태:** 이 보고서의 발견 사항은 같은 날 조치했다. 결과와 검증 내역은 [§10](#10-조치-결과-2026-12-07)에 있고, §1~§9는 감사 시점 기준의 원문이다.
- **이전 보고서:** v1.5.2 기준 감사(`ISSUE-001`~`ISSUE-007`)는 이 파일의 이전 버전이다. `git show 04eda04:PROJECT_AUDIT.md`로 볼 수 있다. 그 항목들이 현재 코드에 반영돼 있는지는 §4.2에서 코드로 대조했다.

---

## 1. Executive Summary

**전체 상태: 양호.** 배포 GUI(`HwpSaveHook.exe`)의 핵심 흐름은 방어가 촘촘하다. 대상 흐름은 한글 실행, 문서 더블클릭 투명 실행, HWPX→HWP 내보내기, 서명 업데이트·롤백이다. 이번 감사에서 이 흐름에 새 결함을 찾지 못했다. 이전 감사의 7건과 후속 감사(`PROJECT_AUDIT_4.md`)의 F-001도 코드에 반영돼 있다.

**전체 위험도: Low.** Critical·High 등급 문제는 없다.

**확인된 문제 3건.** 모두 v1.6.0에서 추가된 CLI 설정 명령(`launcher/SettingsCommands.cs`)에 있다. 이 CLI는 릴리스 ZIP에 들어가지 않는다. 따라서 소스를 빌드해 쓰는 개발자와 자동화 사용자만 영향을 받는다.

| ID | 제목 | 심각도 | 신뢰도 |
|---|---|---|---|
| ISSUE-001 | `HWPSAVEHOOK_SETTINGS_DIR`을 지정한 `associate`가 실제 HKCU는 바꾸고 되돌리기 정보만 다른 폴더에 둔다. 이후 GUI 자동 복구가 해제를 되돌리고 원래 열기 명령 백업을 지운다 | Medium | Confirmed(실행 경로) |
| ISSUE-002 | `shortcut remove`가 대상의 형식·소유를 확인하지 않고 지정한 파일을 지운다 | Low | Confirmed(재현) |
| ISSUE-003 | `shortcut create`·`associate on`이 `--launcher`를 파일 이름과 존재 여부로만 검증한다 | Low | Confirmed(실행 경로·기존 테스트) |

**데이터 손상 가능성**

- **문서 파일:** 손상·덮어쓰기 경로를 찾지 못했다. 내보내기는 임시 파일, HWP5 구조 검사, 게시 게이트, 덮어쓰지 않는 `File.Move`를 거친다. 설치 파일 교체는 저널·백업·스모크 검사·롤백으로 보호된다.
- **레지스트리 연결 백업:** ISSUE-001 조건에서 사용자의 원래 HKCU 열기 명령(되돌리기 정보)이 `null`로 덮어써질 수 있다. 연결이 망가지지는 않는다. 다만 연동 해제 시 원래 사용자 명령 대신 시스템(HKLM) 기본값으로 돌아간다.
- **임의 사용자 파일:** ISSUE-002 조건에서 잘못 지정한 경로의 파일이 삭제된다. `--shortcut` 인자를 잘못 줘야 발생한다.

---

## 2. Project Understanding

### 목적

기관용(교육·공공) 한컴오피스 한글은 `.hwp` 저장을 HWPX로 강제 전환한다. 이 프로젝트는 설치 파일을 수정하지 않고 이 전환을 막아 HWP 저장을 유지하는 런처다. 방법은 이렇다. 런처가 띄우는 `Hwp.exe`(x86 .NET Framework)에 CLR 프로파일러를 환경변수로 연결한다. 프로파일러는 ReJIT으로 `ConvertToHwpxPath`의 IL을 `ldc.i4.0; ret`(false 반환)으로 바꾼다. 부가 기능은 다음과 같다.

- 설치 한글 HWPX→HWP 내보내기(설치된 한글 COM 오토메이션 사용)
- 바탕화면 바로가기와 문서 더블클릭 연동(HKCU)
- ECDSA 서명 자동 업데이트

### 구성

| 구성 요소 | 경로 | 런타임 | 역할 |
|---|---|---|---|
| 배포 GUI | `private/save-hook/gui/` | .NET Framework 4.8, **x64 전용** WPF | 메인 창, `--open` 투명 실행, `--export-worker`, `--apply-update`/`--recover-update`, `--smoke` |
| 공용 코어 | `private/save-hook/core/` | GUI에 소스 포함(net48), CLI·테스트는 net10 | 탐색·판정·실행·내보내기·업데이트·연동 |
| CLI | `private/save-hook/launcher/` | .NET 10 win-x64 | 진단(`plan`·`inspect`·`list`), `export-hwp`, 서명 도구, v1.6.0 설정 명령(`status`·`mode`·`compatible`·`verify`·`shortcut`·`associate`) |
| 프로파일러 | `private/save-hook/profiler/` | x86 C++ | `ICorProfilerCallback4`, 대상 검증·ReJIT·상태 로그 |
| 테스트 | `private/save-hook/launcher.tests/` | .NET 10 | 자체 하니스, 영역별 400여 개 검사 |
| CI | `.github/workflows/` | GitHub Actions | 태그 릴리스·서명 게시, 매니페스트 만료 갱신 |

### 핵심 실행 흐름(입력 → 검증 → 로직 → 상태 → 저장소 → 결과)

1. **GUI [한글 열기]**
   - `Launch_Click` → `Start`([MainWindow.Launch.cs:125](private/save-hook/gui/MainWindow.Launch.cs#L125))
   - `EvaluateLaunchPrecheck`: 저장된 경로·모드를 화면 표시 시점과 비교하고 계획을 다시 만든다.
   - `RejitLog.NewPath`(로그 정리 포함) → `UpdateTransaction.UseRuntimeFiles`(설치 폴더 공유 잠금, 미복구 업데이트 차단)
   - `SaveHookLauncher.Launch` → `StartSingleInstance`(`Local\HwpSaveHook.Launch` 뮤텍스 + 실행 중 한글 차단) → `COR_*` 환경변수로 `Hwp.exe` 시작
   - 프로파일러가 MVID·토큰을 검증하고 `request-accepted`를 기록한다. 첫 저장 시 `il-installed`·`compiled`를 기록한다.
   - `RejitLog.WaitAsync`/`ObserveCompilation`이 상태를 표시한다.
2. **문서 더블클릭(`--open`)**
   - `App_Startup` → `CanRelaunch`(미복구 업데이트면 복구 도우미)
   - `TransparentRunner.RunAsync`([TransparentRunner.cs:52](private/save-hook/core/Execution/TransparentRunner.cs#L52))
   - 연결 복구 → 경로 해석(15초 제한, 다중 설치면 `InstallChoice` 뮤텍스 아래 선택 창)
   - 실행 중 한글 상태가 안정될 때까지 대기. 필요하면 일반 모드나 미확인 창을 확인받는다.
   - `LaunchTransparent`(뮤텍스 안에서 상태 재검증, 시작 중이면 최대 2회 재시도)
   - ReJIT 확인(12초) → 기존 창으로 전달됐는지 판정
3. **HWPX→HWP 내보내기**
   - `HwpxExport.Export`: 작업 폴더와 lease를 만들고 자식 `--export-worker`를 실행한다.
   - 워커(STA): 입력 HWPX 검사 → `StartSingleInstance` 아래 COM `Open`/`GetTextFile("HWP")`/`Quit`
   - Base64 디코딩 → 임시 파일 HWP5 검사 → `publish-gate` 획득 → `File.Move`(덮어쓰지 않음) → `response` 원자 게시
4. **자동 업데이트**
   - `UpdateInstaller.Check`: HTTPS(매 홉), ECDSA P-256 서명, 만료, 다운그레이드 거부
   - `Stage`: 크기·SHA-256 검사 → 도우미 복사·실행 → 부모 종료
   - `Apply`: 부모 종료 대기 → 설치 폴더 배타 잠금 → 설치본과 도우미 동일성, 다른 런처 부재, 매니페스트·ZIP을 다시 검증
   - `UpdateTransaction.Replace`: 백업 → 저널 → `MoveFileEx(WRITE_THROUGH)` → 새 EXE `--smoke` → 커밋, 실패 시 롤백
5. **v1.6.0 CLI 설정 명령**([SettingsCommands.cs:33](private/save-hook/launcher/SettingsCommands.cs#L33))
   - `HWPSAVEHOOK_SETTINGS_DIR`(절대 경로)로 설정 폴더를 바꿀 수 있다.
   - `mode`·`compatible`은 설정 파일만 쓴다.
   - `associate`는 **실제 HKCU `Software\Classes`**와 설정 폴더의 `assoc-backup.txt`를 쓴다.
   - `shortcut`은 지정 경로나 실제 바탕화면에 `.lnk`를 쓰거나 지운다.

### 저장 방식

| 위치 | 내용 | 쓰기 방식 |
|---|---|---|
| `%LOCALAPPDATA%\HwpSaveHook\` | `save-mode.txt`, `compatible-mode.txt`, `hwp-path-preference.txt`, `hwp-path-detected.txt`, `assoc-backup.txt`(format=3) | 임시 파일 + `File.Replace`/`File.Move`, 일시 오류 재시도 |
| `…\logs\hwp-*.log` | 프로파일러 상태 로그(로컬 시각, 공유 쓰기) | 14일·200개 상한, 실행 중 프로세스 로그 보존 |
| `…\exports\<guid>\` | 내보내기 작업(lease, document, destination, publish-gate, response) | 1일 지난 작업 정리 |
| `…\updates\` | 스테이징·결과 파일 | 7일 지난 작업 정리, 결과는 1회 소비 |
| `HKCU\Software\Classes\<ProgId>\shell\open\command` | 더블클릭 연동 | `Global\HwpSaveHook.Association.<SID>` 뮤텍스 |
| 설치 폴더 `.hwpsavehook-update*` | 업데이트 잠금·저널·백업 | 내구 쓰기 + 재시작 복구 |

### 외부 의존성

- 관리 코드: NuGet 패키지 없음(BCL, P/Invoke, COM).
- 대상 PC: .NET Framework 4.8, 64비트 Windows(GUI가 x64), 한컴오피스 한글(x86 .NET), COM 서버 `HWPFrame.HwpObject`
- 네트워크: `raw.githubusercontent.com`(매니페스트), `github.com` 릴리스 ZIP(HTTPS 전용, 요청 20초, 전체 30초·2분, 일시 오류 1회 재시도)

---

## 3. Audit Coverage & Limitations

### 확인한 모듈

- **문서·설정:** `README.md`, `AGENTS.md`, `docs/BUILD.md`, `docs/UX-REVIEW.md`, `PROJECT_AUDIT_4.md`, `Build-Local.ps1`, `Directory.Build.props`, `HwpSaveHook.Gui.csproj`, `.gitignore`, `updates/latest.json`, `.github/workflows/release.yml`, `renew-manifest.yml`
  - 저장소에는 `CLAUDE.md`·`GEMINI.md`가 없다.
- **전문 열람:**
  - CLI·설정: `SettingsCommands.cs`, `SaveHookSettings.cs`, `LauncherCli.cs`, `ExportCommand.cs`, `UpdateCommands.cs`, `Program.cs`(CLI)
  - 실행·판정: `SaveHookLauncher.cs`(130~566행), `TransparentRunner.cs`, `HangulProcesses.cs`, `RejitStatus.cs`
  - 내보내기·업데이트: `HwpxExport.cs`, `UpdateInstaller.cs`, `UpdateTransaction.cs`, `UpdateManifest.cs`
  - 연동·검사: `WindowsIntegration.cs`(36~860행), `SavedFileInspector.cs`(80~197행)
  - 프로파일러: `HwpSaveHookProfiler.cpp`
  - GUI: `App.xaml.cs`, `MainWindow.xaml.cs`, `MainWindow.Launch.cs`, `MainWindow.Scan.cs`, `MainWindow.Update.cs`, `MainWindow.Documents.cs`
- **부분 열람:** `HwpInstallations.cs`(탐색·경로 해석·프로세스 경로), `HwpBuildInspector.cs`(예외 경계), `LauncherWindowController.cs`(130~222행), 테스트(`CliTests.cs`, `MaintenanceTests.cs`, `ConcurrencyTests.cs`, `TransparentRunnerTests.cs`, `BuildInspectionTests.cs` 일부, `IntegrationTests.cs` 레지스트리 격리 방식)
- **v1.6.0 변경분:** `git show b1be969`로 코어·GUI·CLI diff 전체를 확인했다. 코어 로직 변경은 문구·표시 함수 추가가 대부분이다. 새 로직은 `SettingsCommands.cs`에 몰려 있다.

### 분석 도구

- **CodeGraph MCP(`codegraph_explore`):** 다음 심볼의 소스, 호출자, 영향 범위를 확인했다.
  - `SettingsCommands`, `SaveHookSettings`, `LauncherCli`
  - `HwpInstallations.ResolveLaunchPath`, `InspectWithTimeoutAsync`
  - `Discover`, `ChooseCandidate`, `FixedDriveRoots`
  - 예: `SettingsCommands` 호출자 1(LauncherCli), 테스트 3홉 내 없음(프로세스 실행형 CLI 테스트라 그래프에는 잡히지 않음). `SaveHookLauncher` 호출자 24.
- 이후 근거가 되는 파일은 직접 읽어 교차 검증했다. XAML 이벤트 배선 같은 동적 진입점은 그래프에 잡히지 않아 코드비하인드를 직접 확인했다.

### 수행한 테스트·재현

1. **현재 소스 기준 빌드·테스트.** 저장소의 로컬 SDK(`private/toolchain/dotnet-10.0.404`)를 썼다. `dotnet`이 PATH에 없고 기존 `bin/` 산출물은 12-04 빌드(v1.6.0 이전)라서 새로 빌드했다.
   - `dotnet build private/save-hook/launcher -c Release -r win-x64` → 경고 0, 오류 0
   - `dotnet run --project private/save-hook/launcher.tests -c Release -- --cli <dotnet> <hwp-save-hook.dll>` → **400/400 passed, 0 failed, 2 skipped**
   - 건너뜀 2건: 이 PC에 한글 2024 `13.0.0.711`, 한글 2018 `10.0.0.14945`가 없다.
   - 산출물은 gitignore 대상인 `bin/`·`obj/`에만 생겼고 `git status`는 깨끗하다.
   - 테스트는 테스트 전용 레지스트리 경로와 임시 설정 폴더를 쓴다(`IntegrationTests.cs`, `CliTests.cs` 확인).
2. **ISSUE-002 재현.** 세션 임시 폴더에서 빌드한 CLI로 실행했다. `.docx` 파일과 다른 런처 사본을 가리키는 `.lnk`가 모두 `shortcut remove`로 삭제됐다. 결과는 §4 참조.
3. **설정 파일 손상 시 `status` 동작 확인.** 임시 설정 폴더로 확인했다. `mode: unreadable`로 보고하고 종료 코드 0을 반환한다.

### 실행하지 않은 것(사실로 표현하지 않음)

- **`Build-Local.ps1` 전체 실행(배포 폴더 재생성), 현재 소스 기준 GUI `--smoke`, x86 프로파일러 빌드·프로브.** 배포 산출물(`dist/`)은 12-04 빌드이므로 v1.6.0 GUI 바이너리를 이번에 실행 검증하지 않았다.
- **실제 한글 실행·저장·COM 내보내기 실기.**
- **`associate on|off` 실제 실행.** 사용자의 실제 HKCU 연결을 바꾸므로 실행하지 않았다. ISSUE-001은 코드 실행 경로로 확인했다.
- **GitHub Actions 실제 실행, 원격 업데이트 다운로드.**

### 한계

- 테스트 스위트는 코어를 .NET 10으로 실행한다. 배포 GUI는 같은 소스를 .NET Framework 4.8로 컴파일한다. `#if NETFRAMEWORK` 분기와 net48 BCL 차이는 GUI `--smoke` 불변조건으로만 확인되는데, 이번에는 실행하지 못했다.
- WPF UI 상호작용과 실제 ReJIT 저장 결과는 자동 테스트 범위 밖이다. `docs/MANUAL-VERIFICATION.md` 수동 검증에 의존한다.

---

## 4. Findings

### 4.1 확인된 문제

#### [ISSUE-001] `HWPSAVEHOOK_SETTINGS_DIR`을 지정한 `associate`가 실제 HKCU는 바꾸고 되돌리기 정보만 다른 폴더에 둔다. 이후 GUI 자동 복구가 해제를 되돌리고 원래 열기 명령 백업을 지운다

- **위치**
  - [SettingsCommands.cs:36](private/save-hook/launcher/SettingsCommands.cs#L36) `Run`(설정 폴더 결정), [SettingsCommands.cs:231-256](private/save-hook/launcher/SettingsCommands.cs#L231-L256) `Associate`
  - [WindowsIntegration.cs:392-393](private/save-hook/core/Platform/WindowsIntegration.cs#L392-L393) `IsFileAssociationOptedIn`, [WindowsIntegration.cs:420-426](private/save-hook/core/Platform/WindowsIntegration.cs#L420-L426) `RepairFileAssociation`
  - [WindowsIntegration.cs:483-534](private/save-hook/core/Platform/WindowsIntegration.cs#L483-L534) `EnableAssociationCore`(백업 갱신), [WindowsIntegration.cs:588-640](private/save-hook/core/Platform/WindowsIntegration.cs#L588-L640) `DisableAssociationCore`
- **심각도 및 우선순위:** Medium / P2. 조건부로 발생하는 상태 불일치와 되돌리기 정보 유실이다. 수정은 작다.
- **신뢰도:** Confirmed(구체적 실행 경로). 실제 HKCU를 바꾸게 되므로 실행 재현은 하지 않았다.
- **문제 및 발생 조건**
  - `Associate`는 `settings`(환경변수 폴더)를 `EnableFileAssociation(launcher, settings)`/`DisableFileAssociation(settings)`에 넘긴다. 레지스트리 접두사(`classesSubKeyPrefix`)는 넘기지 않는다.
  - 그래서 레지스트리는 항상 실제 `HKCU\Software\Classes`가 바뀐다. 되돌리기 정보와 연동 표식(`assoc-backup.txt`)만 환경변수 폴더에 기록된다.
  - GUI와 `--open`은 항상 기본 폴더(`%LOCALAPPDATA%\HwpSaveHook`)의 표식으로 "사용자가 연동을 켰는지"를 판단한다.
  - 발생 조건: 문서([BUILD.md:126](docs/BUILD.md#L126), [UX-REVIEW.md:71](docs/UX-REVIEW.md#L71))가 테스트·자동화에서 사용자 설정을 건드리지 않는 방법으로 안내한 대로 `HWPSAVEHOOK_SETTINGS_DIR`을 설정한 채 `associate on|off`를 실행한 경우
- **실제 영향**
  - **시나리오 A: GUI로 켠 뒤 환경변수를 두고 CLI로 끈다.**
    1. `DisableAssociationCore`가 빈 백업(환경변수 폴더)을 읽는다.
    2. 감싸진 한글 ProgId를 "백업 없음(PreviousCommand=null)"으로 보고 HKCU 명령 키를 지운다(603~609, 627~630행).
    3. 기본 폴더의 `assoc-backup.txt`는 그대로 남는다.
    4. 다음에 GUI를 열거나 창이 활성화되면 `RefreshIntegrationStatus` → `RepairFileAssociation`이 "켜 둔 사용자"로 판단해 다시 감싼다. 사용자의 해제가 조용히 무효가 된다.
    5. 이 재감싸기는 `EnableAssociationCore` 529~533행을 거친다. 현재 명령(`null`)이 백업의 원래 명령과 다르므로 **백업의 원래 HKCU 열기 명령을 `null`로 덮어쓴다.**
    6. 이후 정상적으로 해제해도 원래 사용자 명령이 아니라 시스템(HKLM) 기본값으로 돌아간다.
  - **시나리오 B: 환경변수를 두고 CLI로 켠다.**
    1. 실제 연결은 감싸지지만 기본 폴더에는 표식이 없다.
    2. GUI는 스위치를 ON으로 보여 준다(`Enabled`). 하지만 한컴 업데이트 등으로 연결이 풀려도 자동 복구하지 않는다(423행).
    3. 원래 HKCU 명령은 환경변수 폴더에만 있다. GUI에서 끄면 복원하지 못하고 키를 지운다.
- **코드·테스트 근거**
  - `SettingsCommands.Associate`는 `WindowsIntegration.EnableFileAssociation(launcher, settings)`만 호출한다(241행). 접두사 인자는 기본값 `null`이고 `DefaultClassesPrefix`가 쓰인다(455행).
  - `RepairFileAssociation`의 판정은 `IsFileAssociationOptedIn(settingsDirectory)` 하나다. GUI([MainWindow.Update.cs:152](private/save-hook/gui/MainWindow.Update.cs#L152))와 `--open`([TransparentRunner.cs:213](private/save-hook/core/Execution/TransparentRunner.cs#L213))은 인자 없이 기본 폴더로 호출한다.
  - `CliTests`는 `associate`의 입력 오류 경로(종료 코드 2)만 검사한다([CliTests.cs:274-278](private/save-hook/launcher.tests/CliTests.cs#L274-L278)). 성공 경로와 환경변수 조합은 테스트가 없다.
- **반증 검토 및 보호 장치**
  - 연동 쓰기는 전역 뮤텍스로 직렬화돼 동시 쓰기로 인한 손상은 없다.
  - 레지스트리 값이 깨지거나 문서가 열리지 않는 상태는 만들지 않는다. 시스템 기본값으로 되돌아간다.
  - 환경변수 없이 쓰면 GUI와 같은 폴더를 공유하므로 문제가 없다.
  - CLI는 릴리스 ZIP에 없다. 영향은 소스 빌드·자동화 사용자로 한정된다.
  - 이 보호 장치들 때문에 Critical·High가 아니라 Medium으로 판단했다.
- **호출 관계 및 영향 범위:** `LauncherCli.Run` → `SettingsCommands.Run` → `Associate` → `WindowsIntegration.Enable/DisableFileAssociation` → `WithAssociationLock` → `Enable/DisableAssociationCore`. 이후 GUI `MainWindow`(생성자·`Activated`·`ModeChanged`·`Shortcut_Click`·`AssocChanged`)와 `TransparentRunner.RepairAssociation`이 기본 폴더 기준으로 복구한다.
- **권장 수정 방향(하나 선택)**
  1. 환경변수 폴더를 쓸 때는 레지스트리도 격리한다. 예: 테스트용 `HWPSAVEHOOK_CLASSES_PREFIX`를 `classesSubKeyPrefix`로 전달한다.
  2. 또는 `HWPSAVEHOOK_SETTINGS_DIR`이 설정된 상태의 `associate`를 입력 오류(2)로 거부하고 이유를 출력한다.
  3. 어느 쪽이든 BUILD.md·UX-REVIEW.md의 "사용자 설정을 건드리지 않습니다" 문장을 실제 범위(설정 파일만)에 맞게 고친다.
- **회귀 테스트**
  - 입력: `HWPSAVEHOOK_SETTINGS_DIR=<임시>`와 테스트 접두사로 `associate on` → `associate off`
  - 기대: 실제 `HKCU\Software\Classes` 무변경, 백업·표식은 임시 폴더에만 존재, 해제 후 테스트 접두사 키 복원
  - 거부 방식으로 고치면: 환경변수가 있을 때 종료 코드 2, 레지스트리 무변경

#### [ISSUE-002] `shortcut remove`가 대상의 형식·소유를 확인하지 않고 지정한 파일을 지운다

- **위치:** [SettingsCommands.cs:204-229](private/save-hook/launcher/SettingsCommands.cs#L204-L229) `Shortcut`(214행 `RemoveShortcut`), [WindowsIntegration.cs:157-163](private/save-hook/core/Platform/WindowsIntegration.cs#L157-L163) `RemoveShortcut`
- **심각도 및 우선순위:** Low / P2. 사용자가 경로를 직접 지정해야 발생하고 CLI 전용이다. 다만 삭제는 되돌릴 수 없고 수정 비용이 낮다.
- **신뢰도:** Confirmed(재현)
- **문제 및 발생 조건**
  - `RemoveShortcut`은 `File.Exists`이면 `File.Delete`만 한다.
  - CLI는 확장자(`.lnk`)도, 이 런처의 `--open` 바로가기인지(`GetShortcutStatus == Enabled`)도 확인하지 않는다.
  - 반면 GUI는 상태가 `Enabled`일 때만 [삭제]를 수행한다([MainWindow.Update.cs:200-204](private/save-hook/gui/MainWindow.Update.cs#L200-L204)). 다른 위치 런처의 바로가기는 "다시 만들기"로만 다룬다.
- **실제 영향**
  - `--shortcut`에 잘못된 경로를 넘기면 그 파일(문서 등)이 지워진다.
  - `--shortcut`을 생략하면 바탕화면의 `한글 2022 (HWP 저장).lnk`를 지운다. 이 바로가기가 다른 런처 사본을 가리키거나 사용자가 같은 이름으로 만든 것이어도 마찬가지다.
  - BUILD.md:115의 "GUI 스위치·버튼과 1:1 대응"과 동작이 다르다.
- **코드·테스트 근거(재현 결과, 세션 임시 폴더)**

  ```text
  shortcut remove --shortcut <tmp>\victim.docx
    → {"status":"removed"} exit=0, victim.docx 삭제됨
  shortcut create --launcher <tmp>\b\HwpSaveHook.exe --shortcut <tmp>\other.lnk
  shortcut remove --launcher <tmp>\a\HwpSaveHook.exe --shortcut <tmp>\other.lnk
    → {"status":"removed"} exit=0, 다른 사본(b)을 가리키던 other.lnk 삭제됨
  ```

  기존 테스트([CliTests.cs:271-272](private/save-hook/launcher.tests/CliTests.cs#L271-L272))는 직접 만든 바로가기의 삭제만 확인한다.
- **반증 검토 및 보호 장치**
  - 권한 상승은 없다. 현재 사용자가 지울 수 있는 파일만 지워진다.
  - 실행 전 확인 프롬프트, 확장자 검사, 휴지통 이동은 모두 없다.
  - GUI 경로는 영향이 없다.
- **호출 관계 및 영향 범위:** `LauncherCli.Run` → `SettingsCommands.Shortcut` → `WindowsIntegration.RemoveShortcut`. 이 함수의 다른 호출자는 GUI `Shortcut_Click`(상태 확인 후 호출)과 테스트뿐이다.
- **권장 수정 방향**
  - `remove`에서 확장자가 `.lnk`인지, `GetShortcutStatus(shortcut, launcher)`가 `Enabled`인지 확인한다.
  - 둘 중 하나라도 아니면 삭제하지 않는다. 대신 `{"status":"not-owned"}`와 종료 코드 2(또는 5)를 반환한다.
  - `--launcher` 없이 다른 사본의 바로가기를 지워야 하는 경우가 필요하면 `IsWrapperCommand`와 같은 기준(`HwpSaveHook.exe --open`)으로 판정한다.
- **회귀 테스트**
  - `.docx` 경로를 넘기면 종료 코드 2이고 파일이 보존된다.
  - 다른 런처를 가리키는 `.lnk`이면 삭제하지 않고 `not-owned`를 반환한다.
  - 이 런처의 바로가기이면 삭제하고 종료 코드 0을 반환한다(기존 테스트 유지).

#### [ISSUE-003] `shortcut create`·`associate on`이 `--launcher`를 파일 이름과 존재 여부로만 검증한다

- **위치:** [SettingsCommands.cs:259-273](private/save-hook/launcher/SettingsCommands.cs#L259-L273) `IsLauncherExecutable`(218·240행에서 사용)
- **심각도 및 우선순위:** Low / P3
- **신뢰도:** Confirmed(실행 경로). 기존 테스트가 2바이트 가짜 `HwpSaveHook.exe`로 `shortcut create` 성공을 확인한다([CliTests.cs:246-270](private/save-hook/launcher.tests/CliTests.cs#L246-L270)). `associate on`도 같은 검증 함수를 거친다.
- **문제 및 발생 조건**
  - 파일 이름이 `HwpSaveHook.exe`이고 존재하기만 하면 통과한다. 실행 가능한 런처인지는 보지 않는다.
  - 예: 다른 프로그램, 손상된 파일, 압축만 풀다 만 폴더의 EXE
- **실제 영향**
  - 그런 파일로 `associate on`을 하면 6개 한글 문서 확장자의 더블클릭이 모두 그 파일을 실행하려다 실패한다.
  - 이 상태는 GUI 자동 복구로도 고쳐지지 않는다. 정상 GUI에서 보면 `PointsElsewhere`라서 복구 대상에서 빠진다(402·424행). 사용자가 스위치를 직접 다시 켜야 한다.
- **반증 검토 및 보호 장치**
  - 사용자가 직접 경로를 지정해야 발생한다.
  - GUI는 항상 자기 자신의 경로를 쓰므로 해당되지 않는다.
  - CLI 이름 오지정(`hwp-save-hook.exe`)은 이미 거부한다.
- **호출 관계 및 영향 범위:** `Shortcut`·`Associate` → `IsLauncherExecutable` → `CreateShortcut`/`EnableFileAssociation`
- **권장 수정 방향:** 업데이트 스모크가 이미 쓰는 `UpdateInstaller.CheckRuntimeFiles(Path.GetDirectoryName(launcher))`를 재사용한다. 이 함수는 관리 EXE, x86 프로파일러, `.config` XML을 확인한다. 실패하면 입력 오류(2)로 거부한다.
- **회귀 테스트**
  - 2바이트 가짜 `HwpSaveHook.exe`로 `shortcut create`·`associate on`을 실행하면 종료 코드 2이고 바로가기·레지스트리가 바뀌지 않는다.
  - 기존 테스트의 가짜 런처는 실제 배포 레이아웃(EXE, config, `profiler\*.dll`)의 임시 사본으로 바꾼다.

### 4.2 검토했으나 결함으로 분류하지 않은 항목(반증·보호 장치 확인)

| 의심 지점 | 확인 결과 |
|---|---|
| 이전 감사 ISSUE-001(net48 `Path.GetFileName` 예외) | `TryGetFileName`으로 감쌌다([WindowsIntegration.cs:294-299](private/save-hook/core/Platform/WindowsIntegration.cs#L294-L299)). 따옴표 앞부분만 검사하고, `--smoke`에 net48 불변조건이 있다([App.xaml.cs:104-145](private/save-hook/gui/App.xaml.cs#L104-L145)). **해소** |
| 이전 ISSUE-002(종료 경합 `Win32Exception(87)`) | `HangulProcesses.GetState`와 `IsHangulRunningInSession`이 접근 거부와 나머지 오류를 구분한다. `LookupModule`은 87을 `ProcessExited`로 분류한다. **해소** |
| 이전 ISSUE-003(도우미 파일명 대소문자·사전 검사) | `IsExpectedLauncherExecutable`이 `OrdinalIgnoreCase`로 비교하고, `ValidateUpdatePreflight`가 다운로드 전에 검사한다. **해소** |
| 이전 ISSUE-004(검증 실패 시 `failed` 미기록) | `ReportVerifyFailure`가 기대 토큰으로 `failed`를 기록한다([HwpSaveHookProfiler.cpp:506-512](private/save-hook/profiler/HwpSaveHookProfiler.cpp#L506-L512)). 런처는 항상 `HWP_SAVEHOOK_TARGET_TOKEN`을 넘긴다. **해소** |
| 이전 ISSUE-005·006·007 | 다른 런처의 접근 거부를 실행 중으로 계산하고, `WaitForParent`가 87을 처리한다. `WriteSettingAtomic`은 일시 오류·접근 거부를 재시도한다. `RunOperation`은 `FormatBusyLaunchMessage`로 원래 사유를 보존한다. **해소** |
| `PROJECT_AUDIT_4.md` F-001(UI 스레드 뮤텍스 대기) | 연결 복구를 `Task.Run`으로 옮기고 컨트롤 갱신만 디스패처에서 한다([MainWindow.Update.cs:141-159](private/save-hook/gui/MainWindow.Update.cs#L141-L159)). **해소** |
| 설치 선택 루프(`TransparentRunner` 62~89행) 무한 반복 | 설정을 읽지 못하면 `ResolveLaunchPath`가 예외를 던져 바깥 `catch`(종료 코드 1)로 빠진다. 선택을 저장하면 다음 반복에서 경로가 확정된다. **반증** |
| 프로파일러 로그 시각과 `Process.StartTime` 기준 불일치 | 프로파일러는 `GetLocalTime`, 런처는 로컬 `StartTime`을 쓴다([HwpSaveHookProfiler.cpp:68-72](private/save-hook/profiler/HwpSaveHookProfiler.cpp#L68-L72)). 기준이 같다. **반증** |
| GUI 전역 예외 처리기(`DispatcherUnhandledException`) 부재로 인한 크래시 | 모든 `async void` 처리기를 확인했다(`Launch_Click`, `CompatChanged`, `Scan`·`SelectPath` 계열, `Update_Click`, `AssocChanged`, `Export_Click`, `Verify_Click`, `Activated`, `Window_Loaded`). 모두 `RunOperation`의 예외 필터나 자체 `catch` 안에 있다. 디스패처 콜백(`RefreshIntegrationControls`)이 호출하는 함수들도 내부에서 예외를 흡수한다. 현재 경로에서는 **크래시 경로를 찾지 못함**. 방어선이 없다는 점은 §7 구조 개선에 기록했다 |
| 내보내기 취소와 게시 경쟁 | 부모와 워커가 같은 `publish-gate`를 `CreateNew`로 경쟁한다. 진 쪽은 게시나 취소를 포기한다. `File.Move`는 덮어쓰지 않는다. 결과를 확인하지 못하면 `PublishUncertain`으로 안내한다. **보호됨** |
| 업데이트 중 문서 열기·한글 실행 | 런타임은 설치 폴더 잠금을 공유 읽기로, 업데이트는 배타로 잡는다. 미복구 저널이 있으면 실행을 막고 복구 도우미로 보낸다. `--smoke`는 `CanRelaunch` 검사보다 먼저 처리돼 교체 중 스모크가 막히지 않는다. **보호됨** |
| 업데이트 ZIP 경로 탈출·과대 항목 | 항목 수(64), 이름(`..`, 끝 공백·점, 금지 문자), 루트 접두, 누적 크기를 검사한다. 교체 경로마다 재분석 지점(reparse point)을 거부한다. **보호됨** |
| 매니페스트 재전송·다운그레이드 | 서명 대상에 버전·URL·해시·크기·만료가 포함된다. 현재 버전 이하이면 거부하고, 만료되면 거부한다. 릴리스 워크플로도 다운그레이드 게시를 거부한다. **보호됨** |
| 프로파일러 환경변수가 `Hwp.exe` 자식 프로세스로 상속 | x86 .NET 자식은 `Initialize`에서 실행 파일명이 다르면 `CORPROF_E_PROFILER_CANCEL_ACTIVATION`을 반환한다. 64비트 .NET Framework 자식은 x86 DLL 로드에 실패하고 프로파일러 없이 계속 실행된다(CLR의 일반 동작, 이벤트 로그 경고 가능, **실기 미확인**). 기능 결함으로 보지 않는다 |

---

## 5. Potential Functional Gaps

### 확인된 공백

- **CLI 설정 명령의 기본 `--launcher`가 실제 배포 형태와 맞지 않는다.** 기본값은 "CLI 옆의 `HwpSaveHook.exe`"다([SettingsCommands.cs:98-99](private/save-hook/launcher/SettingsCommands.cs#L98-L99)). 그러나 CLI 빌드 출력(`launcher/bin/...`)과 GUI 배포 폴더(`dist/win-x64`)는 다른 곳이고, 릴리스 ZIP에는 CLI가 없다([release.yml:65](.github/workflows/release.yml#L65)). 그래서 `status`·`shortcut`·`associate`는 사실상 항상 `--launcher`를 지정해야 한다. 기능 결함은 아니다. 다만 자동화 사용자가 `associate on`을 기본값으로 실행하면 "Launcher not found"로 실패한다.
- **사용자 문서에 실행 요건이 없다.** GUI는 `PlatformTarget x64`([HwpSaveHook.Gui.csproj:8](private/save-hook/gui/HwpSaveHook.Gui.csproj#L8))와 .NET Framework 4.8을 요구한다. README에는 운영체제·런타임 요건이 없다. BUILD.md에 개발자용으로만 있다.

### 가능성 높은 공백(Likely)

- **32비트 Windows에서 런처가 실행되지 않는다.** 대상 한글은 x86이라 32비트 Windows 10에서도 동작할 수 있다. 그러나 x64 전용 GUI는 그 환경에서 시작되지 않는다. 지원 대상이 아니라면 README에 명시해야 한다. 실제 32비트 OS 실행은 확인하지 않았다.

### 검증이 필요한 가설(Speculative)

- **설치 경로가 매우 길면 프로파일러 로드 판정이 Unknown이 될 수 있다.** `ModuleEntry32.ExePath`는 260자(`MAX_PATH`)로 잘린다([HangulProcesses.cs:375](private/save-hook/core/Discovery/HangulProcesses.cs#L375)). 경로가 260자를 넘으면 `SameFileOrContents(modulePath, expected)`가 실패한다. 그러면 프로파일러가 적용된 한글도 `Unknown`으로 보고되고, 더블클릭 시 "확인할 수 없음" 확인 창이 뜰 수 있다. 일반 설치 경로에서는 발생하지 않는다.
- **내보내기 중 다른 런처 창의 안내 문구가 실제 상황과 다를 수 있다.** 내보내기 중에는 COM `Hwp.exe`가 프로파일러 없이 떠 있다. 이때 다른 런처 창에서 [한글 열기]를 누르면 `FormatBusyLaunchMessage`가 실행 중 상태(`SomeUnhooked`)를 우선해 "HWP 저장 고정 없이 열린 한글이 있습니다"라고 안내할 수 있다. 실제 사유는 "내보내기 진행 중"이다. 안내 정확도의 문제이며 데이터 영향은 없다.

---

## 6. Documentation Mismatches

| # | 문서 | 문서 내용 | 실제 코드 | 영향 |
|---|---|---|---|---|
| 1 | [BUILD.md:126](docs/BUILD.md#L126), [UX-REVIEW.md:71](docs/UX-REVIEW.md#L71) | `HWPSAVEHOOK_SETTINGS_DIR`로 "테스트·자동화에서 사용자 설정을 건드리지 않습니다" | 설정 파일만 격리된다. `associate`는 실제 HKCU를 바꾸고, `shortcut`(기본 경로)은 실제 바탕화면을 바꾼다 | ISSUE-001의 직접 원인 |
| 2 | [BUILD.md:115](docs/BUILD.md#L115) | GUI 스위치·버튼과 CLI가 "1:1로 대응" | `shortcut remove`는 GUI와 달리 소유를 확인하지 않는다(ISSUE-002). `shortcut create`는 GUI가 `Hwp.exe` 아이콘을, CLI가 런처 아이콘을 쓴다 | 동작 차이 |
| 3 | [PROJECT_AUDIT_4.md:4](PROJECT_AUDIT_4.md#L4) | 2차·3차 보고서(`PROJECT_AUDIT_2.md`, `PROJECT_AUDIT_3.md`) 참조 | 저장소에 두 파일이 없다 | 추적성 |
| 4 | README.md | 실행 요건 없음 | GUI는 64비트 Windows와 .NET Framework 4.8 필요 | §5 공백 |
| 5 | 이전 `PROJECT_AUDIT.md` | 링크가 `file:///c:/twbeatles-repos/HwpLegacySave/...` 절대 경로(51개) | 저장소·GitHub에서 열리지 않는다 | 이번 개정에서 저장소 상대 링크로 바꿨다 |
| 6 | 이전 `PROJECT_AUDIT.md` 머리말, v1.6.0 커밋 메시지 | 자동 테스트 "397개 통과(건너뜀 3)" | 이번 실행은 400 통과·2 건너뜀이다. 설치된 한글 빌드에 따라 실행되는 검사 수가 달라진다 | 수치는 환경 의존임을 명시하는 편이 좋다 |

---

## 7. Recommended Fix Plan

### 즉시 수정(P2, 각 1시간 안팎)

1. **ISSUE-001**
   - 환경변수 폴더를 쓸 때 `associate`를 거부하거나, 레지스트리 접두사도 함께 격리한다.
   - 문서 #1을 함께 수정한다.
   - 난이도: 낮음. 의존 없음.
2. **ISSUE-002**
   - `shortcut remove`에 `.lnk` 확장자와 소유(`Enabled`) 확인을 추가한다.
   - 난이도: 낮음. 의존 없음.

### 안정성 개선(P3)

3. **ISSUE-003**
   - `IsLauncherExecutable`에 `CheckRuntimeFiles`를 재사용한다.
   - 테스트의 가짜 런처를 배포 레이아웃 사본으로 바꾼다.
   - 난이도: 낮음. ISSUE-002와 같은 파일이라 함께 처리하면 효율적이다.
4. **문서 정리**
   - README에 실행 요건(64비트 Windows, .NET Framework 4.8)을 적는다.
   - BUILD.md의 "1:1 대응"을 차이점 표기로 고친다.
   - `PROJECT_AUDIT_4.md`의 존재하지 않는 참조를 정리한다.
   - 난이도: 낮음.

### 구조 개선(선택)

5. **CLI 레지스트리 접두사 seam:** `associate` 성공 경로를 실제 HKCU 없이 테스트할 수 있게 한다. ISSUE-001 회귀 테스트의 전제다. 난이도: 중간.
6. **GUI `DispatcherUnhandledException` 로깅·안내 처리기 추가:** 현재 크래시 경로는 없다. 다만 이후 수정에서 예외 필터 누락이 곧 프로세스 종료로 이어지지 않도록 하는 마지막 방어선이다. 난이도: 낮음.
7. **net48 경로의 자동 회귀:** `--smoke` 불변조건을 넘어 코어의 일부 테스트를 net48로도 실행한다. 예: 테스트 하니스를 net48로 멀티타깃. 난이도: 중간~높음.

**의존 순서:** 1·2 → 3(같은 파일) → 4. 5는 1의 회귀 테스트를 자동화하려면 먼저 필요하다.

---

## 8. Test Recommendations

### 단위·CLI 통합

- **ISSUE-001**
  - 환경변수 + `associate on/off`를 테스트 접두사로 실행한다.
  - 실제 `HKCU\Software\Classes`가 바뀌지 않는지(전후 값 스냅샷 비교) 확인한다.
  - 수정 방식이 거부라면 종료 코드 2를 확인한다.
- **ISSUE-002:** `shortcut remove`에 `.docx`·다른 런처 `.lnk`·자기 `.lnk` 3가지를 주고 보존·보존·삭제를 확인한다.
- **ISSUE-003:** 가짜 EXE로 `create`/`associate on` → 종료 코드 2를 확인한다.
- **`status`:** `save-mode.txt` 손상 시 `mode: unreadable`·종료 코드 0이 유지되는지 확인한다. 현재 동작이며 테스트가 없다.

### 통합(GUI·CLI 상호작용)

- **GUI 백업 보존:** GUI 백업이 있는 상태에서 CLI `associate off`(환경변수 없음)를 실행한 뒤 `RepairFileAssociation`을 호출한다. 다시 감싸지 않는지 확인한다. 이 시나리오는 이미 정상 동작하지만 회귀 방지용이다.
- **백업 원래 명령 보존:** `EnableAssociationCore` 529~533행 경로에서 원래 명령이 `null`로 바뀌는 조건을 고정하는 테스트를 추가한다. ISSUE-001 수정 후 기대 동작을 명시한다.

### 동시성

- 기존 `ConcurrencyTests`·`AuditHardeningTests`의 설정 동시 쓰기와 시작 직렬화는 양호하다.
- **약한 타이밍 의존이 1건 있다.** [MaintenanceTests.cs:121-122](private/save-hook/launcher.tests/MaintenanceTests.cs#L121-L122)는 잠금을 60ms 뒤 스레드풀에서 해제한다. 판독 재시도 상한은 약 400ms다. 부하가 큰 CI에서 드물게 실패할 수 있다(Speculative, 이번 실행은 통과). 잠금 해제를 재시도 첫 시도 이후로 동기화하면 결정적으로 만들 수 있다. 예: 첫 공유 위반을 관찰한 뒤 해제한다.

### 플랫폼·E2E(수동 또는 별도 환경)

- 현재 소스로 `Build-Local.ps1`을 실행한다. GUI `--smoke`(net48)와 x86 프로파일러 프로브를 v1.6.0 바이너리 기준으로 재확인한다. 이번 감사에서 실행하지 못했다.
- `docs/MANUAL-VERIFICATION.md` 실기 항목을 수행한다.
  - 한글 2018·2022·2024의 HWP 저장 유지, OFF 대조군, 더블클릭 다중 문서, 내보내기 승인 흐름
  - 쓰기 제한 폴더에서의 업데이트 안내
- 32비트 Windows 지원 여부를 결정하고 문서화한다(§5).

---

## 9. Final Assessment

| 항목 | 평가 | 근거 |
|---|---|---|
| 기능 정확성 | **양호** | 빌드 판정(카탈로그 → 구조·IL 지문 → 사용자 동의), 프로파일러 이중 검증(MVID·토큰), 상태 로그 판정이 일관된다. 확인된 결함 3건은 모두 비배포 CLI의 설정 명령에 있다 |
| 런타임 안정성 | **양호** | 뮤텍스(실행·선택·연동), 설치 폴더 공유·배타 잠금, 시간 제한 래퍼, 종료 경합·접근 거부 구분, 재시도 상한이 갖춰져 있다. GUI 비동기 처리기는 모두 예외 필터 안에 있다 |
| 데이터 무결성 | **양호(조건부 주의)** | 문서 파일은 덮어쓰지 않는 게시와 구조 검사로, 설치 파일은 내구 저널·롤백으로 보호된다. ISSUE-001 조건에서 연결 되돌리기 정보가 유실될 수 있고, ISSUE-002 조건에서 지정 파일이 삭제될 수 있다 |
| 오류 복구 | **우수** | 업데이트 중단 → 다음 시작 시 복구 도우미가 이어서 처리하고 열려던 문서를 이어서 연다. 내보내기 중단 → 1일 뒤 작업·임시 출력 정리. 설정 임시 파일 정리 |
| 호환성 | **보통** | 지원 대상(64비트 Windows + .NET Framework 4.8 + x86 한글)에는 맞는다. 다만 사용자 문서에 요건이 없고 32비트 OS는 지원하지 않는다. net48 전용 동작은 `--smoke`로만 검증된다 |
| 테스트 신뢰도 | **양호** | 400개 검사가 현재 소스에서 모두 통과한다. 레지스트리·설정은 테스트 전용 경로로 격리된다. 공백: CLI `associate` 성공 경로와 `shortcut remove` 소유 검사가 없고, GUI·실기 ReJIT은 수동 검증에 의존한다. 약한 타이밍 의존 1건이 있다 |

### 가장 먼저 수정할 문제

1. **ISSUE-001:** 환경변수 + `associate` 분리 저장. 문서가 권장하는 사용법에서 발생하고, GUI의 연결 되돌리기 정보를 덮어쓴다.
2. **ISSUE-002:** `shortcut remove` 소유·형식 확인. 되돌릴 수 없는 삭제이며 수정 비용이 가장 낮다.
3. **ISSUE-003:** `--launcher` 실행 파일 검증. 같은 파일·같은 함수라 2번과 함께 처리하기 좋다.

---

## 10. 조치 결과 (2026-12-07)

### 조치 내역

| 항목 | 상태 | 변경 |
|---|---|---|
| ISSUE-001 | 해결 | [SettingsCommands.cs](private/save-hook/launcher/SettingsCommands.cs)에 `HWPSAVEHOOK_CLASSES_PREFIX`(HKCU 기준 상대 키) 추가. `associate`는 설정 폴더와 레지스트리 접두사를 **둘 다 지정하거나 둘 다 생략**해야 하며, 한쪽만 지정하면 입력 오류(2)로 거부한다. 접두사가 `Software\Classes`나 그 하위이거나 `..`·빈 구간·드라이브 표기를 포함하면 거부한다. `status`도 같은 접두사로 연동 상태를 읽는다 |
| ISSUE-002 | 해결 | `shortcut remove`는 `.lnk`가 아니면 입력 오류(2), `--launcher`를 `--open`으로 여는 바로가기가 아니면 `{"status":"not-owned"}`·종료 코드 2로 보존, 파일이 없으면 `{"status":"absent"}`·0. GUI [삭제]와 같은 기준(`GetShortcutStatus == Enabled`) |
| ISSUE-003 | 해결 | `IsLauncherExecutable`이 `UpdateInstaller.CheckRuntimeFiles`(관리 EXE, `.config` XML, x86 프로파일러)를 재사용한다. 불완전한 배치는 입력 오류(2) |
| §7-5 레지스트리 seam | 해결 | ISSUE-001의 접두사가 그대로 `associate` 성공 경로의 격리 테스트 seam이 된다 |
| §7-6 GUI 마지막 방어선 | 해결 | [App.xaml.cs](private/save-hook/gui/App.xaml.cs)의 일반 창·문서 열기 모드에 `DispatcherUnhandledException` 처리기를 추가했다. 오류를 안내하고 계속 실행하며, 안내 창이 떠 있는 동안 반복되는 예외는 창을 더 띄우지 않는다. `--smoke`·`--export-worker`·업데이트 도우미는 기존 자체 처리를 유지한다 |
| §7-7 net48 테스트 멀티타깃 | 보류 | 테스트 하니스가 .NET 10 전용 API를 넓게 쓰므로 범위가 크다. 대신 이번 변경은 GUI를 net48로 빌드해 `--smoke`로 확인했다(아래) |
| §8 타이밍 의존 테스트 | 완화 | [MaintenanceTests.cs](private/save-hook/launcher.tests/MaintenanceTests.cs)의 잠금 해제를 스레드풀 `Task.Delay` 대신 전용 스레드에서 수행해 스레드풀 포화 영향을 없앴다. 60ms 대기 자체는 남아 있어 완전히 결정적이지는 않다 |
| 문서 #1·#2 | 해결 | [BUILD.md](docs/BUILD.md)·[UX-REVIEW.md](docs/UX-REVIEW.md): 환경변수 격리 범위, 두 변수 동시 지정 규칙, `--launcher` 확인 기준, `shortcut remove` 동작, GUI와 다른 점(아이콘, 기본 바탕화면 경로)을 기술. "1:1 대응" 표현 정정 |
| 문서 #3 | 해결 | [PROJECT_AUDIT_4.md](PROJECT_AUDIT_4.md)에 2·3차 보고서가 v1.4.6(`6f61876`)에서 제거됐고 git 이력으로 볼 수 있다는 주석 추가 |
| 문서 #4·§5 실행 요건 | 해결 | [README.md](README.md)에 "실행 환경" 절 추가(64비트 Windows 10/11, .NET Framework 4.8, x86 .NET 한글, 배포 폴더 구성) |
| §5 32비트 Windows | 문서화 | 지원 대상이 아님을 README에 명시. 32비트 빌드는 추가하지 않았다 |
| §5 Speculative 2건 | 미조치 | 긴 경로(`MAX_PATH`) 판정·내보내기 중 안내 문구는 재현 근거가 없어 코드 변경하지 않았다 |

### 추가된 회귀 테스트([CliTests.cs](private/save-hook/launcher.tests/CliTests.cs))

- 2바이트 가짜 `HwpSaveHook.exe` → `shortcut create` 거부(2), 바로가기 미생성
- 실제 배치(관리 EXE, `.config`, 합성 x86 PE 프로파일러)로 만든 런처 → `shortcut create` 성공
- `shortcut remove`: `.docx` 거부·보존, 다른 사본을 가리키는 `.lnk` `not-owned`·보존, 자기 `.lnk` 삭제, 없는 파일 `absent`
- `associate`: 설정 폴더만 지정 → 2(되돌리기 정보 미생성), 접두사만 지정 → 2, `Software\Classes\Sub` 접두사 → 2
- `associate on/off`(두 변수 지정, 테스트 접두사): 테스트 키 감싸기·`status` 반영·해제 후 원복·되돌리기 정보 삭제
- 실제 HKCU 한글 열기 명령 스냅샷과 기본 폴더 `assoc-backup.txt` 존재 여부가 테스트 전후로 같음

### 검증

| 명령 | 결과 |
|---|---|
| `dotnet build private/save-hook/launcher -c Release -r win-x64` (로컬 SDK 10.0.404) | 경고 0, 오류 0 |
| `dotnet run --project private/save-hook/launcher.tests -c Release -- --cli <dotnet> <hwp-save-hook.dll>` | **411/411 passed, 0 failed, 2 skipped**(한글 2024 `13.0.0.711`·2018 `10.0.0.14945` 미설치). 격리 `associate on/off`는 이 PC에서 건너뛰지 않고 실행됨 |
| `dotnet publish private/save-hook/gui -c Release -o <세션 임시 폴더>` + 기존 x86 프로파일러 복사 후 `HwpSaveHook.exe --smoke` | 종료 코드 0(net48 런타임 불변조건 포함) |
| `Build-Local.ps1` 전체(v1.6.1, `dist/win-x64` 재생성) | x86 프로파일러 빌드와 프로브 exit 0, GUI `--smoke` 통과, CLI 빌드, 테스트 **411/411 passed, 2 skipped**. 산출물 `HwpSaveHook.exe` 파일 버전 `1.6.1.0` |

### 릴리스

- 이 조치는 **v1.6.1**로 배포한다(`Directory.Build.props` Version 1.6.1, 태그 `v1.6.1`). 배포 ZIP 빌드, 매니페스트 서명, GitHub Release, `updates/latest.json` 게시는 `.github/workflows/release.yml`이 수행한다.
- 사용자 화면에 보이는 변화는 GUI의 예기치 못한 오류 안내뿐이다. 나머지는 배포 ZIP에 없는 CLI와 문서·테스트 변경이다.

### 실행하지 않은 것

- 실제 HKCU에서 `associate` 실행, 실제 한글 실행·저장(실기 항목은 [MANUAL-VERIFICATION.md](docs/MANUAL-VERIFICATION.md)에 CLI 확인 2건을 추가했다).

### 남은 사항

| 항목 | 상태 | 비고 |
|---|---|---|
| 이전 테스트가 남긴 `HKCU\Software\HwpSaveHookTest-*` 키 18개와 빈 `HwpSaveHookTest` 키 | 사용자 정리 필요 | 테스트 전용 키다. 값을 확인한 키들은 이미 없는 임시 폴더를 가리킨다. 현재 테스트는 키를 남기지 않는다(조치 후 전체 테스트를 두 번 실행해도 개수가 늘지 않음). 자동 작업 환경의 권한 정책상 삭제하지 않았다. 정리 명령: `Get-ChildItem HKCU:\Software \| Where-Object { $_.PSChildName -match '^HwpSaveHookTest(-[0-9a-f]{32})?$' } \| Remove-Item -Recurse` |
| §7-7 테스트 하니스 net48 멀티타깃 | 보류 | 하니스가 .NET 10 전용 API를 넓게 쓴다. 지금은 net48 경로를 GUI `--smoke` 불변조건으로 확인한다 |
| §5 Speculative 2건(긴 설치 경로의 `MAX_PATH` 판정, 내보내기 중 다른 창의 안내 문구) | 관찰 대상 | 재현 근거가 생기면 별도 이슈로 다룬다 |
| `MaintenanceTests` 60ms 잠금 해제 | 완화됨 | 전용 스레드로 바꿨으며, 완전히 결정적으로 만들려면 설정 판독에 재시도 관찰 hook이 필요하다 |
| 실기 확인 | 수동 | [MANUAL-VERIFICATION.md](docs/MANUAL-VERIFICATION.md) §UI·UX 표의 CLI 2건 |
