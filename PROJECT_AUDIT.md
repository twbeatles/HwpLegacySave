# HwpLegacySave 프로젝트 기능 구현 및 런타임 안정성 감사 보고서

- **작성일**: 2026-12-18
- **감사 기준 커밋**: `main` @ `663d253` (`v1.7.6`, `private/save-hook/Directory.Build.props` Version `1.7.6`, `git pull --ff-only` 최신화 확인)
- **감사 범위**: 저장소 전체 — 네이티브 CLR 프로파일러(`profiler/`), 공용 코어(`core/`), WPF GUI 런처(`gui/`), CLI(`launcher/`), 형식 검사 유틸리티(`tools/inspect_format.py`), 테스트 스위트(`launcher.tests/`), 빌드·CI/CD 워크플로(`Build-Local.ps1`, `.github/workflows/*`), 서명 배포 메타데이터(`updates/*`), 공식 문서(`README.md`, `docs/*`)
- **작업 범위 제약**: 1차 감사 시점에는 제품 코드 무변경으로 분석 보고서를 작성했고, 이후 후속 요청에 따라 본 보고서의 지적 사항과 개선안을 일괄 반영·검증함.
- **조치 상태 (2026-12-18, `v1.7.7` 반영 완료)**: 지적 6건(ISSUE-001~006), 확인된 기능 공백 4건(GUI `[빌드 정보 복사]` `Unreadable` 오류 안내·`BuildReport` `error` 필드, `MainWindow` `Activated` 비동기화 및 `RefreshIntegrationStatus` 중복 병합, 일괄 변환 취소 `cleanupWarning` 보존, 온라인 검증 빌드 자가 진단 제보 문구 구분) 및 §6 문서 불일치 4건을 모두 수정하고 회귀·동시성·CLI 테스트 13건을 추가했다. `Build-Local.ps1` 재실행 결과 **565/565 통과, 0 실패, 4 스킵**(미설치 한글 2018·2022·2024-711 3건 및 비한글 `.hwp` 기본 앱 1건), 경고 0개·오류 0개, x86/x64 프로파일러 프로브 PASS, GUI `--smoke` PASS.
- **직전 감사 이력 참고**: 2026-12-13(`v1.7.4`) 감사에서 지적된 6건(`RevokeBuild` 결정 캐시 잔존, 64비트 프로파일러 모듈 일치 판정, `verified-builds.json` `FileShare.Delete` 누락, 일괄 변환 `CleanupWarning`·진행 순번, 진단 `x64ProfilerAvailable`·자동 선택 우선순위, CLI `builds-*` 종료 코드 및 `self-test` 잠금 폴더)은 모두 `v1.7.5`~`v1.7.6` 코드 및 `AuditHardeningTests.cs`에 반영·수정 완료되었음을 소스·테스트 실행으로 확인했다. 본 보고서는 `v1.7.6`(`663d253`) 시점의 코드와 문서를 처음부터 다시 전수 감사한 결과다.

---

## 1. Executive Summary

### 전체 상태 및 위험도
- **전반적 완성도**: **양호 (전반적 위험도: Low–Medium)**
- 핵심 기능인 **HWP 저장 형식 유지(CLR Startup Profiler + ReJIT)**, **서명된 자동 업데이트·롤백 트랜잭션(ECDSA P-256 + SHA-256 + 저널 기반 복구 + 단일 핸들 ZIP 추출)**, **HWPX→HWP 격리 워커 내보내기(원본·기존 출력 보존 + 게시 게이트)**, **파일 연결 백업/복원(HKCU `assoc-backup.txt`, `REG_EXPAND_SZ` 보존)**, **원자적 설정·온라인 카탈로그 동시 읽기/교체(`FileShare.Delete` + `IsSettingReplacementInProgress`)**는 방어적 설계와 fail-safe 원칙으로 견고하게 구현되어 있다.
- 기존 자동화 검증도 모두 통과한다:
  - 자체 테스트 스위트(`hwp-save-hook-tests`, CLI 포함): **552/552 PASS, 0 FAIL, 4 SKIP** (exit 0)
  - 배포 GUI 스모크(`private/save-hook/dist/win-x64/HwpSaveHook.exe --smoke`): **PASS** (exit 0)
  - x86 / x64 네이티브 프로파일러 프로브(`InstantiateProbe.exe`): **모두 PASS** (exit 0)
  - 온라인 검증 목록 서명 검증(`hwp-save-hook builds-verify --catalog updates/verified-builds.json`): **PASS** (exit 0, 만료 `2027-06-14`)

### 실제 존재하는 주요 문제 (총 6건: Medium 3건, Low 3건)
- **Critical / High 결함 없음.**
- **Medium 3건 (모두 Confirmed)**:
  1. **[ISSUE-001]** 읽기 전용(`ReadOnly`) 속성이 붙은 `.hwp` 원본으로 **저장 자가 진단**을 실행하면 `SaveSelfTest.Prepare`가 사본에 복사된 `ReadOnly` 속성 때문에 `SetLastWriteTimeUtc`에서 `UnauthorizedAccessException`으로 즉시 실패하고, 생성된 작업 폴더·ReadOnly 사본이 고아로 남아 14일 보관 정리(`Prune`)에서도 **영구적으로 삭제되지 않음**.
  2. **[ISSUE-002]** **시작 메뉴 바로가기**(`WindowsIntegration.GetStartMenuShortcutPath`)가 Windows 10/11 표준 앱 폴더(`SpecialFolder.Programs`, `%APPDATA%\Microsoft\Windows\Start Menu\Programs`)가 아닌 `Start Menu` 루트(`SpecialFolder.StartMenu`)에 `.lnk`를 생성해 시작 메뉴 "모든 앱" 목록에 표시되지 않고 Windows 검색 색인에서도 누락될 수 있음.
  3. **[ISSUE-003]** CLI `list`·`plan`·`launch`·`inspect`·`self-test`의 자동 선택(`HwpInstallations.FindPreferred` / `ChoosePreferred`)이 `HWPSAVEHOOK_SETTINGS_DIR` 격리 설정을 전달받지 않고 실제 사용자 폴더(`%LOCALAPPDATA%\HwpSaveHook\verified-builds.json`)를 읽어, 격리 환경에서 **같은 `list` JSON 응답 내부의 `selected`와 `distributedCatalog`/`reason`이 서로 모순**되거나 오선택이 발생함.
- **Low 3건 (모두 Confirmed)**:
  4. **[ISSUE-004]** 한글의 "백업 파일 만들기(`.bak`)" 옵션 등으로 자가 진단 작업 폴더에 `save-self-test.bak`이 생성되면, 자가 진단 통과 직후 `Discard`가 실패하고 14일 후 `Prune`에서도 영구적으로 정리되지 않아 사용자 문서 사본이 디스크에 계속 잔류함.
  5. **[ISSUE-005]** 다중 레코드 설정 파일(`approved-builds.txt`, `seen-builds.txt`)에 프로세스 간 락 없는 Read-Modify-Write 경합(Lost Update)이 존재하며, 60초 일반 모드 결정 캐시(`ShouldReuseNormalModeDecision`) 및 10분 카탈로그 갱신 쿨다운(`ShouldSkipCatalogRefresh`)이 음수 경과 시간(시계 역행·미래 타임스탬프)을 검사하지 않아 무기한 고정될 수 있음.
  6. **[ISSUE-006]** CLI `self-test` 실행 시 자식 `Hwp.exe`(`HncOfficeEngine.dll`)의 콘솔 출력(`Unable to open file.`)이 CLI stdout JSON 앞에 혼입되어 기계 파싱(`ConvertFrom-Json` 등)이 실패함(2026-12-17 한글 2024 실기 재현 확인).

### 데이터 손상 가능성
- **낮음(Low).**
  - 설치된 `Hwp.exe`·한컴 모듈·시스템 파일은 읽기 전용으로만 접근하며 수정하지 않는다.
  - HWPX→HWP 내보내기는 격리 STA 워커에서 임시 파일에 기록·HWP 5 구조 검증·`publish-gate` 획득 후 `File.Move`로 게시하며, 기존 출력 파일 덮어쓰기를 금지한다.
  - 설정 파일은 임시 파일 후 원자적 교체(`WriteSettingAtomic`)를, 자동 업데이트는 백업·저널·`MoveFileEx(WRITE_THROUGH)`·스모크 검증·자동 롤백(`UpdateTransaction`)을 거친다.
  - 다만 **[ISSUE-001]**·**[ISSUE-004]**는 사용자 문서의 사본(`save-self-test.hwp`)이 14일 보관 정책을 넘어 `%LOCALAPPDATA%\HwpSaveHook\self-test\`에 영구 잔류하는 개인정보·디스크 관리 문제를 유발할 수 있다.

---

## 2. Project Understanding

### 목적
교육기관용·공공기관용 한컴오피스 한글(2018·2020·2022·2024 등 .NET Framework 기반 `Hwp.exe`)에서 `.hwp` 문서 저장 시 강제로 `.hwpx`로 전환하는 분기(`ConvertToHwpxPath`)를, 설치 파일이나 디지털 서명을 변경하지 않고 런처가 실행하는 `Hwp.exe` 자식 프로세스에 CLR Startup Profiler를 연결해 ReJIT(`ldc.i4.0; ret`)으로 `false`를 반환하게 함으로써 `.hwp` 저장 형식을 유지한다. 보조 기능으로 HWPX→HWP COM 오토메이션 변환, 저장 파일 형식 후보 판정, 저장 자가 진단, 바탕화면·시작 메뉴·문서 더블클릭 연동, 서명된 자동 업데이트 및 온라인 검증 빌드 목록을 제공한다.

### 프로젝트 구조

| 구성 요소 | 경로 | 대상 런타임 | 역할 |
|---|---|---|---|
| 공용 코어 | `private/save-hook/core/` (18 `.cs`) | `net10.0-windows;net48` | `Inspection`(PE/ECMA-335 IL 분석·파일 형식 판정·파일 식별·제보 조립), `Discovery`(설치본 탐색·실행 중 한글 감시), `Execution`(실행 계획·투명 실행·창 컨트롤러·COM 내보내기·ReJIT 로그·자가 진단), `Platform`(원자적 설정·Windows 바로가기/파일 연결), `Update`(ECDSA 서명 검증·매니페스트·트랜잭션·온라인 검증 목록) |
| WPF GUI 런처 | `private/save-hook/gui/` (10 `.cs` + XAML) | `net48` (x64, 단일 관리 EXE) | `HwpSaveHook.exe`. `core/**/*.cs`를 직접 링크 컴파일해 별도 Core DLL 없이 중단된 업데이트 복구 도우미까지 단독 기동. 일반 창, `--open`, `--export-worker`, `--apply-update`, `--recover-update`, `--smoke` 엔트리포인트 제공 |
| CLI | `private/save-hook/launcher/` (8 `.cs`) | `net10.0-windows` | `hwp-save-hook`. 개발·자동화·릴리스 서명용(`plan`, `launch`, `inspect`, `list`, `export-hwp`, `status`, `mode`, `compatible`, `verify`, `shortcut`, `associate`, `approve-build`, `revoke-build`, `self-test`, `builds-*`, `update-*`, `--export-worker`) |
| 네이티브 프로파일러 | `private/save-hook/profiler/` | MSVC C++17 (x86 / x64 DLL, `/MT`) | `ICorProfilerCallback4` 구현. `Hwp.exe` 프로세스명·모듈 경로·MVID·시그니처·토큰 재검증 후 워커 스레드에서 `RequestReJIT` 호출, `ShowHwpxConvertedMessage` 카나리아 JIT 감시 |
| 테스트 스위트 | `private/save-hook/launcher.tests/` (21 `.cs`) | `net10.0-windows` | 외부 테스트 프레임워크 없는 자체 콘솔 테스트(`TestHarness`, 18개 테스트 스위트) |
| 유틸리티·CI/CD | `tools/inspect_format.py`, `Build-Local.ps1`, `.github/workflows/*` | Python 3 / PowerShell / GitHub Actions | 오프라인 형식 검사, 로컬 전체 빌드·프로브·스모크·테스트, CI(`ci.yml`), 태그 릴리스·서명(`release.yml`), 매니페스트 갱신(`renew-manifest.yml`), 온라인 카탈로그 서명 게시(`publish-builds.yml`) |

### 핵심 사용자 실행 흐름 (End-to-End)

1. **GUI 한글 실행 (`MainWindow` → `SaveHookLauncher` → `HwpSaveHookProfiler.dll`)**
   - 입력/초기화: `App.App_Startup` → `UpdateInstaller.CanRelaunch` 확인(미완료 저널 시 `LaunchRecoveryHelper` 실행) → `MainWindow` 생성(`RefreshMode`, `RefreshIntegrationStatus`) → `Window_Loaded`에서 백그라운드 정리(`CleanupAfterStart`, `CleanupAbandonedExports`, `PruneTempFiles`), `Scan()` 실행, 이전 업데이트 결과·변환 감지 경고 표시, 비동기 업데이트 확인(`CheckForUpdate`) 및 온라인 카탈로그 갱신(`RefreshBuildCatalogAsync`).
   - 검증/계획: `SaveHookSettings.ReadPathPreference` → `HwpInstallations.FindAll`/`ChoosePreferred` → `SaveHookLauncher.CreateUserPlan` (`TryReadImage` 단일 읽기 → SHA-256 해시 → 내장 `HwpBuildCatalog.Verified` / 서명 온라인 목록 `SignedBuildCatalog.LoadCachedBuilds` / ECMA-335 PE·IL 지문·추가 변환 경로 검사).
   - 실행/관찰: `[한글 열기]` 클릭 → `LauncherWindowController.EvaluateLaunchPrecheck`(외부 설정·경로·바이너리 변경 재검사) → `UpdateTransaction.UseRuntimeFiles`(설치 폴더 공유 읽기 잠금 `FileShare.Read` + 미완료 복구 차단) → `SaveHookLauncher.Launch`(`Local\HwpSaveHook.Launch` 뮤텍스 + `IsHangulRunningInSession` 차단 + CLR 환경변수 주입) → 자식 `Hwp.exe` 기동 → `HwpSaveHookProfiler.dll` 로드·재검증·`RequestReJIT` → `RejitLog.WaitAsync`(6초) → `ObserveCompilation` / `WaitForConversionAsync` 지속 감시.

2. **투명 실행 (`--open`: 바탕화면/시작 메뉴 바로가기 및 탐색기 문서 더블클릭)**
   - `App_Startup` → `SaveHookSettings.ParseOpenArgs` → `TransparentProgress`(2초 지연 진행 창) + `TransparentRunner.RunAsync`.
   - `RepairAssociation`(연동 자동 복구) → `ResolveLaunchAsync`(15초 타임아웃; 다중 설치본 미선택 시 `Local\HwpSaveHook.InstallChoice` 뮤텍스로 선택 창 1회 표시) → `ObserveBuild`(빌드 변경 추적) → 미지원 빌드 시 E-4 즉석 온라인 카탈로그 갱신(4초 제한, 10분 쿨다운) → 필요 시 `WithNormalModeLock` + `normal-mode-decision.txt`(60초 재사용, 취소 미공유) 확인 창 → `ReadSettledStateAsync`(10초 내 시작 중인 한글 최대 8초 대기) → `UpdateTransaction.UseRuntimeFiles` + `SaveHookLauncher.LaunchTransparent` (`HangulStartingException` 시 최대 2회 재시도) → `WaitRejitAsync`(12초) 및 기존 창 전달(`IsForwarded`) 판정·임시 로그 삭제.

3. **HWPX→HWP 변환 (`MainWindow.Documents` / `ExportCommand` → `HwpxExport`)**
   - 단일/일괄 출력 경로 제안(`SuggestExportPath` / `SuggestBatchExportPaths`, 기존 파일 덮어쓰기 금지) → `%LOCALAPPDATA%\HwpSaveHook\exports\<job>` 생성 + `lease` 잠금 → 자기 자신을 `--export-worker` STA 프로세스로 기동(전체 2분 제한, 워커 내부 2.1분 워치독) → 워커가 `ValidatePaths` → `StartSingleInstance` → COM `HWPFrame.HwpObject` / `.2` 동적 호출(`Open` → `GetTextFile("HWP", "")` → `Clear(1)` → `Quit()`) → Base64 디코딩 → 임시 파일에 HWP 5 구조 재검증(`SavedFileInspector.Inspect`) → `publish-gate` 원자적 획득 후 `File.Move` 게시 → `response.tmp` → `response` 원자적 기록.

4. **저장 자가 진단 (`MainWindow.Builds` / `SelfTestCommand` → `SaveSelfTest`)**
   - `SaveSelfTest.CheckCanStart`(후킹 불가·한글 실행 중이면 사본 생성 전 차단) → `SaveSelfTest.Prepare`(원본 HWP 5 구조 확인, 14일 경과 폴더 `Prune`, `<guid>\save-self-test.hwp` 복사 및 수정 시각 `-1분` 조정) → `SaveSelfTest.RunAsync`(`Launch` + `WaitForConversionAsync`) → 한글 종료 후 `Evaluate`(변환 감지·새 `.hwpx` 생성·파일 변경 여부·HWP 5 구조·ReJIT `compiled` 여부 판정) → 통과 시 로그 및 사본 폴더 `Discard` 시도.

5. **자동 업데이트 및 복구 (`MainWindow.Update` / `App.ApplyUpdate` → `UpdateInstaller` / `UpdateTransaction`)**
   - `UpdateInstaller.Check`(HTTPS 매 홉 검증, 일시 오류 1회 재시도, ECDSA P-256 서명·만료·버전 비교) → `ValidateUpdatePreflight`(파일명·쓰기 권한·타 런처 프로세스 차단) → `Stage`(HTTPS ZIP 다운로드 + SHA-256·크기 검증) → `LaunchHelper`(현재 EXE 복사 후 `--apply-update` 실행, 부모 종료) → `Apply`(부모 PID+시작 시각 종료 대기 + 설치 폴더 배타 잠금 + 설치 EXE 해시 재확인 + 타 런처 재확인 + 매니페스트·ZIP 단일 핸들 재검증·추출 + 버전·`--smoke` 검증) → `UpdateTransaction.Replace`(백업 → 저널 → `MoveFileEx` 교체 → 설치본 `--smoke` → 커밋 표식 → 정리; 실패 시 `Recover` 롤백).

### 저장 방식 및 외부 의존성
- **로컬 상태 파일**: `%LOCALAPPDATA%\HwpSaveHook\` 아래 평문/JSON 설정(`save-mode.txt`, `compatible-mode.txt`, `hwp-path-preference.txt`, `hwp-path-detected.txt`, `approved-builds.txt`, `seen-builds.txt`, `conversion-alert-ack.txt`, `catalog-refresh-attempt.txt`, `normal-mode-decision.txt`, `assoc-backup.txt`, `verified-builds.json`) 및 하위 작업 폴더(`logs/`, `exports/`, `updates/`, `self-test/`).
- **레지스트리**: 현재 사용자 `HKCU\Software\Classes\<ProgId>\shell\open\command` 및 필요 시 `HKCU\Software\Classes\.hwp`만 변경(관리자 권한 불필요).
- **외부 의존성**: 런타임 외부 NuGet 패키지 없음(`.NET Framework 4.8` 기본 어셈블리 + Win32/COM P/Invoke). 네트워크 대상은 GitHub HTTPS(`raw.githubusercontent.com`, `github.com`)만 사용. 프로파일러는 `profiler/inc/` 벤더링 CLR 헤더와 MSVC CRT 정적 링크(`/MT`) 사용. `private/release-keys/`는 `.gitignore`로 정상 제외되며 추적 파일 없음(`git ls-files` 확인).

---

## 3. Audit Coverage & Limitations

### 분석 도구 및 방법
- **CodeGraph MCP 우선 활용**: 저장소 루트 `.codegraph/codegraph.db`(최종 갱신 `2026-12-17 10:36`, `663d253` 기준 최신) 인덱스를 확인하고 `codegraph_explore`로 엔트리포인트, 핵심 클래스, caller/callee 호출 경로, 공유 상태, 영향 범위를 매핑함.
- **전수 소스·문서 교차 열람**: 네이티브 프로파일러(`HwpSaveHookProfiler.cpp`, `Target.h`, `HwpSaveHookProfiler.def`, `build.ps1`, `tools/*`), 코어 전체 18개 `.cs`, GUI 전체 10개 `.cs` 및 `MainWindow.xaml`, CLI 전체 8개 `.cs`, `tools/inspect_format.py`, `Build-Local.ps1`, GitHub Actions 워크플로 4개, `updates/*`, 공식 문서(`README.md`, `docs/*`) 및 주요 테스트 스위트를 직접 열람하여 CodeGraph 결과를 교차 검증함.
- **오탐 검증(반증 실험)**: 의심된 후보 중 `.NET 10` CLI 불법 경로 문자 입력 크래시 가능성과 `.NET Framework 4.8` `HttpWebRequest`의 HTTP 308 리다이렉트 처리 동작은 실제 실행 테스트로 반증 확인하여 오탐을 제외함(실제로 `.NET 10` `Path.GetFullPath`는 `|`/`:`에 예외를 던지지 않았고, `net48` `HttpWebRequest(AllowAutoRedirect=false)`는 HTTP 308을 `WebException` 없이 정상 `HttpWebResponse(308)`로 반환함).

### 수행한 테스트 및 실증 검증 (제품 코드·운영 데이터 무변경)

| 검증 항목 | 실행 명령 / 대상 | 결과 |
|---|---|---|
| 저장소 최신화 확인 | `git pull --ff-only`, `git status` | `Already up to date.` (`663d253`), 워킹 트리 clean |
| 전체 자동 테스트(CLI 포함) | `dotnet.exe run --project private/save-hook/launcher.tests/HwpSaveHook.Launcher.Tests.csproj -c Release -- --cli dotnet.exe hwp-save-hook.dll` | **552/552 PASS, 0 FAIL, 4 SKIP** (exit 0, 48초) |
| 배포 GUI 스모크 | `private/save-hook/dist/win-x64/HwpSaveHook.exe --smoke` | **PASS** (exit 0) |
| x86 프로파일러 프로브 | `InstantiateProbe.exe dist/win-x64/profiler/HwpSaveHookProfiler.dll` | **PASS** (exit 0, `ICorProfilerCallback1..4` QI + `CANCEL_ACTIVATION`) |
| x64 프로파일러 프로브 | `x64/InstantiateProbe.exe dist/win-x64/profiler/x64/HwpSaveHookProfiler.dll` | **PASS** (exit 0) |
| 온라인 카탈로그 서명 검증 | `dotnet.exe hwp-save-hook.dll builds-verify --catalog updates/verified-builds.json` | **PASS** (exit 0, 1건 유효, 만료 `2027-06-14`) |
| ISSUE-001 실증 재현 | 임시 폴더에 HWP 5 CFB 생성 + `ReadOnly` 설정 후 `SaveSelfTest.Prepare` 및 30일 경과 `Prune` 호출 | **재현 확인**: `UnauthorizedAccessException` 실패, 고아 2항목 잔존, `Prune(30d)` `deleted=0` |
| ISSUE-002 경로 실측 | `[Environment]::GetFolderPath('StartMenu')` vs `'Programs'` | `StartMenu`가 `...\Start Menu` 루트 반환 확인 |
| ISSUE-004 실증 재현 | 임시 폴더에서 `SaveSelfTest.Prepare` 후 `save-self-test.bak` 추가 → `Discard`·30일 경과 `Prune` 호출 | **재현 확인**: `Discard=False`, `Prune(30d)` `deleted=0`, `copyExists=True` |

- 스킵된 테스트 4건: `CLI associate: isolated on/off (this PC maps .hwp to a non-Hangul app)` 1건, 본 PC에 미설치된 한글 2022(`12.0.0.4645`)·한글 2024(`13.0.0.711`)·한글 2018(`10.0.0.14945`) 실설치본 대조 3건. (본 PC에 설치된 한글 2024 `13.0.0.4288` 실설치본 정적 검사는 실행되어 통과함.)

### 미확인 영역 (제약사항)
- 실제 한글 편집기 창을 띄워 수행하는 대화형 E2E 저장(`Ctrl+S`, `Alt+V`), 탐색기 다중 문서 더블클릭, COM 오토메이션 파일 접근 승인 대화상자(본 PC는 `HWPFrame.HwpObject` COM 미등록).
- 한글 2020 교육기관용(`11.0.0.9172`, 온라인 등록) 실설치본 및 실제 64비트 관리/.NET apphost `Hwp.exe` 바이너리에서의 프로파일러 로드·ReJIT.
- GitHub Actions 러너에서의 `ci.yml` / `release.yml` / `publish-builds.yml` / `renew-manifest.yml` 실제 워크플로 실행.
- ARM64 Windows 에뮬레이션 및 권한 제한(`Program Files`)·관리자/비관리자 혼용 환경 실측.
- `Build-Local.ps1` 전체 재빌드는 `dist/win-x64` 산출물을 재생성하므로 제품 무변경 원칙에 따라 실행하지 않고, 현행 빌드 산출물과 최신 소스를 대조 검증함.

---

## 4. Findings

### [ISSUE-001] 읽기 전용(`.hwp` ReadOnly) 원본 문서로 저장 자가 진단 시 실패하고 고아 사본이 영구 삭제되지 않음

- **위치**:
  - `private/save-hook/core/Execution/SaveSelfTest.cs:105-123` (`SaveSelfTest.Prepare`)
  - `private/save-hook/core/Execution/SaveSelfTest.cs:251-267` (`SaveSelfTest.Discard`)
  - `private/save-hook/core/Execution/SaveSelfTest.cs:273-330` (`SaveSelfTest.Prune`, `DeleteDiagnosticFiles`)
- **심각도 및 우선순위**: **Medium / 수정 우선순위 1위**
- **신뢰도**: **Confirmed**
- **문제 및 발생 조건**:
  1. 기관·학교 환경에서 공문 서식·보존 원본·공유 폴더 파일 등 `FileAttributes.ReadOnly` 속성이 설정된 `.hwp` 문서를 GUI **[저장 자가 진단…]** 또는 CLI `self-test --file`의 원본으로 선택한다.
  2. `SaveSelfTest.Prepare` (`SaveSelfTest.cs:119`)는 `File.Copy(sourceHwp, copy, overwrite: false)`로 사본을 만든다. Windows의 `File.Copy`는 원본의 `FileAttributes.ReadOnly` 속성을 사본 파일에도 그대로 복사한다.
  3. 바로 다음 줄(`:121`)의 `File.SetLastWriteTimeUtc(copy, DateTime.UtcNow.AddMinutes(-1))`가 읽기 전용 속성이 붙은 사본의 타임스탬프를 쓰려다 **`UnauthorizedAccessException`**을 던지며 즉시 실패한다.
  4. `:116-122`에 실패 시 정리(`try/catch`)가 없어 방금 생성한 `<guid>` 폴더와 `ReadOnly` 속성의 `save-self-test.hwp` 사본이 `%LOCALAPPDATA%\HwpSaveHook\self-test\` 아래에 고아로 남는다.
  5. 14일 보관 기간이 지난 뒤 `SaveSelfTest.Prune` (`:273-307`)가 실행되어도 `DeleteDiagnosticFiles` (`:328`)의 `File.Delete(file)`가 `ReadOnly` 속성을 해제하지 않아 `UnauthorizedAccessException`으로 실패하고 `:302`에서 삼켜지므로, 해당 사본 폴더는 **영구적으로 정리되지 않는다**.
- **실제 영향**:
  - 읽기 전용 `.hwp` 원본을 선택한 사용자는 "사본을 만들어 원본을 건드리지 않는다"는 안내(`README.md:52`, `MainWindow.Builds.cs:171`)와 달리 이유를 알기 어려운 접근 거부 오류로 자가 진단을 시작하지 못한다.
  - 실패할 때마다 사용자 문서의 사본 파일이 `%LOCALAPPDATA%\HwpSaveHook\self-test\`에 영구 잔류하여 14일 자동 정리 정책(`SaveSelfTest.Retention`)이 무력화된다.
- **코드·테스트 근거**:
  - `SaveSelfTest.cs:118-121`: `File.Copy(sourceHwp, copy, overwrite: false);` 직후 `File.SetAttributes(copy, FileAttributes.Normal)` 없이 `File.SetLastWriteTimeUtc(copy, ...)` 호출.
  - `SaveSelfTest.cs:326-330`: `DeleteDiagnosticFiles`가 `File.Delete(file)` 전에 `ReadOnly` 비트를 제거하지 않음.
  - **재현 결과**: 배포 어셈블리(`HwpSaveHook.exe`)의 `SaveSelfTest.Prepare`에 유효한 HWP 5 CFB 읽기 전용 파일을 전달한 결과 `System.UnauthorizedAccessException` 발생, 작업 폴더에 `<guid>` 디렉터리 및 `ReadOnly, Archive` 사본 파일 2항목이 고아로 잔존, 30일 경과 시점으로 `SaveSelfTest.Prune` 호출 시 `deleted=0, remainingItems=2` 확인.
  - `UpdateResilienceTests.cs`: `RunSelfTestTests`에는 일반 쓰기 가능 파일 케이스만 존재하며 `ReadOnly` 원본 테스트는 누락.
- **반증 검토 및 보호 장치**:
  - GUI `MainWindow.xaml.cs:165`와 CLI `SelfTestCommand.cs:116` 모두 `UnauthorizedAccessException`을 catch하므로 프로세스 크래시는 발생하지 않는다.
  - 일반(비-ReadOnly) `.hwp` 문서에서는 발생하지 않는다.
  - 하지만 원본 문서가 읽기 전용인 경우를 사전 차단하거나 복구하는 보호 장치는 코드 어디에도 없다.
- **호출 관계 및 영향 범위**: `MainWindow.Builds.cs:SelfTest_Click` 및 `SelfTestCommand.cs:Run` → `SaveSelfTest.Prepare` / `Discard` / `Prune`.
- **권장 수정 방향**:
  1. `SaveSelfTest.Prepare`에서 `File.Copy` 직후 `File.SetAttributes(copy, FileAttributes.Normal)`(또는 `ReadOnly` 비트 제거)을 호출해 사본을 항상 편집·타임스탬프 변경·삭제 가능한 상태로 만들고, `Prepare` 도중 예외 발생 시 생성한 `folder`를 정리(`catch`에서 `ReadOnly` 해제 후 삭제)한 뒤 재throw한다.
  2. `DeleteDiagnosticFiles`에서도 `File.Delete(file)` 직전에 `ReadOnly` 속성이 있으면 해제해 과거 실패로 남았거나 외부에서 읽기 전용이 된 진단 사본도 `Discard`/`Prune`에서 정상 정리되게 한다.
- **회귀 테스트**:
  - 입력: `FileAttributes.ReadOnly`가 설정된 유효 HWP 5 `.hwp` 파일로 `SaveSelfTest.Prepare(source, workRoot)` 호출 → 기대 결과: 예외 없이 사본 생성, 사본에 `ReadOnly` 속성 없음, 원본의 `ReadOnly` 속성은 보존, `Discard(snapshot)`이 `true`를 반환하고 작업 폴더가 완전 삭제됨.
  - 입력: `ReadOnly` 속성이 붙은 15일 경과 진단 사본에 `SaveSelfTest.Prune` 호출 → 기대 결과: `deleted == 1`이고 작업 폴더 삭제됨.

---

### [ISSUE-002] 시작 메뉴 바로가기가 표준 `Programs` 하위 폴더가 아닌 `Start Menu` 루트에 생성됨

- **위치**:
  - `private/save-hook/core/Platform/WindowsIntegration.cs:77-80` (`WindowsIntegration.GetStartMenuShortcutPath`)
  - 호출처: `private/save-hook/gui/MainWindow.Update.cs:170, 253` (`RefreshIntegrationControls`, `StartMenu_Click`), `private/save-hook/launcher/SettingsCommands.cs:217, 316` (`Status`, `Shortcut`)
- **심각도 및 우선순위**: **Medium / 수정 우선순위 2위**
- **신뢰도**: **Confirmed**
- **문제 및 발생 조건**:
  1. 사용자가 GUI **런처 없이 바로 열기 → 시작 메뉴 항목 [만들기]** 또는 CLI `hwp-save-hook shortcut create --start-menu`를 실행한다.
  2. `WindowsIntegration.GetStartMenuShortcutPath` (`WindowsIntegration.cs:78-80`)는 `Environment.GetFolderPath(Environment.SpecialFolder.StartMenu)`를 사용한다.
  3. Windows에서 `SpecialFolder.StartMenu`는 `%APPDATA%\Microsoft\Windows\Start Menu` 루트이며, Windows 10/11 시작 메뉴의 **"모든 앱(All apps)" 목록 및 표준 검색 색인 경로**는 하위 폴더인 `SpecialFolder.Programs` (`%APPDATA%\Microsoft\Windows\Start Menu\Programs`)이다.
  4. 같은 저장소의 `HwpInstallations.AddStartMenuShortcuts` (`HwpInstallations.cs:289-290`) 역시 시작 메뉴 바로가기를 찾을 때 `SpecialFolder.Programs`와 `SpecialFolder.CommonPrograms`를 사용한다.
- **실제 영향**:
  - `README.md:39`, `LauncherWindowController.cs:426`, `MainWindow.Update.cs:267`은 "시작 메뉴에 '한글 (HWP 저장)'을 만듭니다. Windows 검색에서 찾아 열 수 있고, 우클릭으로 작업 표시줄에 고정할 수 있습니다."라고 안내하지만, `Start Menu` 루트에 생성된 `.lnk`는 Windows 10/11 시작 메뉴의 **모든 앱 목록에 표시되지 않으며** Windows 검색 결과에서도 누락되거나 탐색기 경로로만 노출될 수 있다.
- **코드·테스트 근거**:
  - `WindowsIntegration.cs:78-80`: `Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), shortcutName ?? LauncherWindowController.StartMenuShortcutName)`.
  - `HwpInstallations.cs:289-290`: `SpecialFolder.Programs`, `SpecialFolder.CommonPrograms` 사용.
  - 실측 확인: 본 Windows 환경에서 `SpecialFolder.StartMenu` = `C:\Users\soulb\AppData\Roaming\Microsoft\Windows\Start Menu`, `SpecialFolder.Programs` = `C:\Users\soulb\AppData\Roaming\Microsoft\Windows\Start Menu\Programs`.
  - `UxFlowTests.cs`와 `CliTests.cs`는 `DescribeStartMenuShortcut` 문자열 및 `--shortcut` 임시 경로만 검증하며 `GetStartMenuShortcutPath()`가 `Programs` 하위인지 검증하지 않음.
- **반증 검토 및 보호 장치**:
  - 바로가기 생성/읽기/삭제 자체는 예외 없이 동작하며, CLI `--shortcut FILE.lnk`로 경로를 직접 지정한 경우는 영향 없다.
  - 기존 사용자가 v1.7.4~v1.7.6에서 이미 `Start Menu` 루트에 생성한 `한글 (HWP 저장).lnk`가 남아 있을 수 있으므로, 단순히 `SpecialFolder.Programs`로만 바꾸면 기존 바로가기가 상태 표시에서 누락(`Disabled`)되거나 삭제 버튼으로 지워지지 않는 부작용이 생긴다. 따라서 마이그레이션/이중 정리가 함께 필요하다.
- **호출 관계 및 영향 범위**: `MainWindow.Update.cs:RefreshIntegrationControls`·`StartMenu_Click`, `SettingsCommands.cs:Status`·`Shortcut` → `WindowsIntegration.GetStartMenuShortcutPath`.
- **권장 수정 방향**:
  1. `GetStartMenuShortcutPath`의 생성 대상 기본 폴더를 `Environment.SpecialFolder.Programs` (`Start Menu\Programs`)로 변경한다.
  2. 기존 v1.7.4~v1.7.6 호환을 위해 `GetStartMenuShortcutStatus` / 생성 / 삭제 시 레거시 위치(`SpecialFolder.StartMenu` 루트)에 이 런처를 가리키는 `한글 (HWP 저장).lnk`가 있으면 함께 인식·정리(생성 시 레거시 중복 삭제, 삭제 시 레거시도 소유권 확인 후 삭제)하도록 보강한다.
- **회귀 테스트**:
  - 입력: `WindowsIntegration.GetStartMenuShortcutPath()` 호출 → 기대 결과: 반환 경로의 상위 폴더가 `Environment.GetFolderPath(Environment.SpecialFolder.Programs)`와 대소문자 무시 일치.
  - 입력: 레거시 루트 위치에 소유 바로가기가 있는 상태에서 생성/삭제 호출 → 기대 결과: 새 `Programs` 위치에 생성되고 레거시 중복 바로가기가 정리됨.

---

### [ISSUE-003] CLI의 자동 설치본 선택이 `HWPSAVEHOOK_SETTINGS_DIR` 격리를 무시하고 실제 사용자 온라인 검증 목록을 읽음

- **위치**:
  - `private/save-hook/core/Discovery/HwpInstallations.cs:64-81` (`FindPreferred`, `ChoosePreferred`)
  - `private/save-hook/launcher/InstallDiagnostics.cs:52-58, 124-128` (`ReadInstallations`, `Inspect`)
  - `private/save-hook/launcher/LauncherCli.cs:139-148` (`Run` — `plan` / `launch`)
  - `private/save-hook/launcher/SelfTestCommand.cs:55-63` (`Run` — `self-test`)
- **심각도 및 우선순위**: **Medium / 수정 우선순위 3위**
- **신뢰도**: **Confirmed**
- **문제 및 발생 조건**:
  1. `HwpInstallations.ChoosePreferred(candidates, cancellationToken)` (`HwpInstallations.cs:78-81`)은 `settingsDirectory` 매개변수 없이 `SignedBuildCatalog.LoadCachedBuilds()`(항상 기본 `%LOCALAPPDATA%\HwpSaveHook`)를 호출한다.
  2. `HwpInstallations.FindPreferred(explicitPath, cancellationToken)` (`:64-76`) 역시 `ChoosePreferred`를 호출하므로 `settingsDirectory`를 전달할 수 없다.
  3. 반면 CLI 명령들은 `HWPSAVEHOOK_SETTINGS_DIR` 환경변수로 격리된 설정 폴더(`settings`)를 읽어 사용하는 계약(`docs/BUILD.md:94, 141`)을 갖는다.
  4. 구체적으로 `InstallDiagnostics.ReadInstallations` (`InstallDiagnostics.cs:54-57`)는 `ReadSelectedPathRaw(settings)`와 `SignedBuildCatalog.LoadCachedBuilds(settings)`에 `settings`를 전달해 각 설치본의 `distributedCatalog`·`reason`을 계산하면서도, 바로 아래 `:57`에서는 `HwpInstallations.ChoosePreferred(all, token)`을 호출해 **`selected` 판정만 실제 사용자 폴더의 `verified-builds.json`을 참조**한다.
  5. 마찬가지로 `LauncherCli.cs:142` (`plan`/`launch`), `InstallDiagnostics.cs:126` (`inspect`), `SelfTestCommand.cs:59` (`self-test`)에서 `--hwp`를 생략하고 `HWPSAVEHOOK_SETTINGS_DIR`을 지정하면, 자동 탐지 선택 단계(`FindPreferred`)는 실제 사용자 폴더의 온라인 카탈로그로 설치본을 고르고, 직후 `CreatePlan`/`CreateUserPlan` 단계는 격리 폴더의 온라인 카탈로그로 판정한다.
- **실제 영향**:
  - 다중 한글이 설치된 PC에서 `HWPSAVEHOOK_SETTINGS_DIR`로 격리된 자동화·테스트를 수행할 때:
    - `hwp-save-hook list`가 같은 JSON 안에서 격리 폴더에는 없는 온라인 카탈로그 빌드를 `"distributedCatalog": false, "reason": "compatible-needs-opt-in"`으로 보고하면서 동시에 `"selected": true`로 선택하는 자기 모순 결과를 낸다(또는 반대로 격리 폴더에만 넣은 온라인 카탈로그 빌드를 `selected`로 고르지 않음).
    - `plan`/`launch`/`self-test`도 격리 폴더의 온라인 카탈로그를 반영한 설치본을 고르지 못해 의도한 빌드가 아닌 다른 설치본이 선택된다.
- **코드·테스트 근거**:
  - `HwpInstallations.cs:78-81`: `distributedBuilds: Update.SignedBuildCatalog.LoadCachedBuilds()` (기본값 `null` 고정).
  - 대조: 같은 파일의 `HwpInstallations.ResolveLaunchPath` (`HwpInstallations.cs:143-145`)는 `distributedBuilds: Update.SignedBuildCatalog.LoadCachedBuilds(settingsDirectory)`로 올바르게 격리 경로를 전달함.
  - `InstallDiagnostics.cs:55-57`: `distributedBuilds`를 지역 변수로 읽어 놓고 `ChoosePreferred(all, token)`에 전달하지 않음.
  - 또한 `LauncherCli.cs:142` / `SelfTestCommand.cs:59`에서 `--profiler`로 배포 폴더의 프로파일러를 명시해도 `ChoosePreferred`는 CLI 출력 폴더 기준 `SaveHookLauncher.HasX64Profiler()`(항상 `false`)만 참조한다.
- **반증 검토 및 보호 장치**:
  - 단일 한글만 설치된 PC, `--hwp PATH`를 명시한 CLI 호출, 또는 `HWPSAVEHOOK_SETTINGS_DIR`을 쓰지 않는 일반 GUI 실행에서는 발생하지 않는다.
  - `SaveHookLauncher.CreatePlan` 단계 자체는 `settings`의 `LoadCachedBuilds(settings)`를 정확히 읽으므로, 잘못된 빌드에 후킹이 무단 적용되는 보안 문제는 발생하지 않고 후보 선택·진단 출력 불일치로 국한된다.
- **호출 관계 및 영향 범위**: `InstallDiagnostics.ReadInstallations` / `Inspect`, `LauncherCli.Run` (`plan`/`launch`), `SelfTestCommand.Run` → `HwpInstallations.FindPreferred` / `ChoosePreferred` → `HwpInstallations.ChooseCandidate`.
- **권장 수정 방향**:
  1. `HwpInstallations.ChoosePreferred`와 `FindPreferred`에 선택 매개변수 `string? settingsDirectory = null, string? profilerDllPath = null`(또는 `IReadOnlyList<KnownHwpBuild>? distributedBuilds = null, bool? x64ProfilerAvailable = null`)을 추가한다.
  2. `InstallDiagnostics.ReadInstallations`는 이미 읽은 `distributedBuilds`를 넘기고, `LauncherCli`·`InstallDiagnostics.Inspect`·`SelfTestCommand`는 `settings`와 명시된 `profiler` 경로를 전달한다.
- **회귀 테스트**:
  - 입력: 두 개의 합성 호환 `Hwp.exe`(A: 미등록, B: 격리 폴더 `settingsDir`의 `verified-builds.json`에만 등록)가 있고 기본 `%LOCALAPPDATA%`에는 캐시가 없을 때 `ChoosePreferred([A, B], settingsDirectory: settingsDir)` 호출 → 기대 결과: B가 선택됨.
  - 입력: 반대로 기본 경로에는 B가 있고 빈 격리 폴더 `settingsDir`을 전달 → 기대 결과: 격리 폴더 기준으로 B를 온라인 카탈로그 매치로 우대하지 않고 A(첫 호환 후보)가 선택됨.

---

### [ISSUE-004] 자가 진단 작업 폴더에 한글 백업 파일(`.bak`) 생성 시 통과 후에도 사본 자동 삭제 및 14일 정리가 영구 차단됨

- **위치**:
  - `private/save-hook/core/Execution/SaveSelfTest.cs:251-267` (`SaveSelfTest.Discard`)
  - `private/save-hook/core/Execution/SaveSelfTest.cs:273-330` (`SaveSelfTest.Prune`, `GetDiagnosticFiles`)
- **심각도 및 우선순위**: **Low / 수정 우선순위 4위**
- **신뢰도**: **Confirmed**
- **문제 및 발생 조건**:
  1. 한글의 `[도구] → [환경 설정] → [파일] → 백업 파일 만들기` 옵션이 켜진 PC(많은 기관 사용자 환경에서 활성화됨)에서 **[저장 자가 진단…]**을 실행하고 사본(`save-self-test.hwp`)을 편집·저장(`Ctrl+S`)한 뒤 한글을 닫는다.
  2. 한글이 저장 과정에서 같은 `<guid>` 작업 폴더에 `save-self-test.bak` 파일을 생성한다.
  3. 자가 진단 판정(`Evaluate`)은 정상적으로 `SelfTestVerdict.Passed`를 반환하지만, 직후 `RunAsync` (`:244`)가 호출하는 `Discard(snapshot)` 내부의 `GetDiagnosticFiles` (`:309-324`)는 `save-self-test.hwp`와 `save-self-test.hwpx` 외의 모든 파일이 하나라도 있으면 `null`을 반환하고 삭제를 중단한다.
  4. 14일이 지난 뒤 `SaveSelfTest.Prune` (`:290-291`)도 동일한 `GetDiagnosticFiles`를 호출하므로 해당 작업 폴더를 영구적으로 건너뛴다.
- **실제 영향**:
  - 자가 진단을 통과했음에도 "통과하면 사본 폴더를 바로 지운다"(`docs/VERSION-COMPATIBILITY.md:270`, `docs/BUILD.md:131`)는 동작이 실패하며, CLI JSON의 `"copy"` 필드에 사본 경로가 남고, 사용자 문서 사본과 `.bak` 파일이 `%LOCALAPPDATA%\HwpSaveHook\self-test\`에 영구 잔류한다.
- **코드·테스트 근거**:
  - `SaveSelfTest.cs:316-318`: 허용 파일명이 `CopyFileName` (`"save-self-test.hwp"`)과 `ConvertedCopyFileName` (`"save-self-test.hwpx"`) 두 개뿐임.
  - **재현 결과**: `SaveSelfTest.Prepare`로 생성한 폴더에 `save-self-test.bak`을 추가한 뒤 배포 어셈블리로 호출한 결과 `Discard=False`, 30일 경과 `Prune=0`, `copyExists=True` 확인.
- **반증 검토 및 보호 장치**:
  - 사용자의 다른 파일이나 하위 폴더가 들어 있는 작업 폴더를 실수로 지우지 않으려는 보수적 안전 설계(`docs/VERSION-COMPATIBILITY.md:273`)에서 비롯된 제약이며, 데이터 파괴 방향이 아니라 보존 방향의 실패다.
  - 또한 한글이 `save-self-test.bak`을 생성하지 않는 환경에서는 정상 삭제된다.
  - 다만 `save-self-test.bak`은 진단 대상 사본과 같은 고정 stem(`save-self-test.*`)의 한글 백업 산출물이므로, 임의의 사용자 파일을 지우지 않으면서도 안전하게 허용 목록에 포함할 수 있다.
- **호출 관계 및 영향 범위**: `SaveSelfTest.RunAsync` → `Discard` / `SaveSelfTest.Prepare` → `Prune` → `GetDiagnosticFiles`.
- **권장 수정 방향**:
  - `GetDiagnosticFiles`의 허용 진단 산출물 목록에 `save-self-test.bak`(및 필요 시 `~$save-self-test.hwp` 같은 한글 잠금 잔재 파일명)을 추가하되, 디렉터리·ReparsePoint·임의 파일명 거부 원칙은 그대로 유지한다.
- **회귀 테스트**:
  - 입력: `Prepare`로 만든 폴더에 `save-self-test.bak`을 생성 후 `Discard` 및 15일 경과 `Prune` 호출 → 기대 결과: 둘 다 정상 삭제(`true`, `deleted == 1`).
  - 입력: 같은 폴더에 무관한 사용자 파일 `notes.txt` 추가 후 `Discard`/`Prune` 호출 → 기대 결과: 기존과 동일하게 보존(`false`, `deleted == 0`).

---

### [ISSUE-005] 다중 레코드 설정 파일의 비직렬화 Read-Modify-Write 경합 및 시계 역행 시 TTL 캐시 영구 유지

- **위치**:
  - `private/save-hook/core/Platform/SaveHookSettings.cs:168-190` (`ApproveBuild`, `RevokeBuild`)
  - `private/save-hook/core/Platform/SaveHookSettings.cs:210-253` (`ObserveBuild`, `AcknowledgeBuildChange`)
  - `private/save-hook/core/Execution/LauncherWindowController.cs:433-454` (`ShouldSkipCatalogRefresh`, `ShouldReuseNormalModeDecision`)
- **심각도 및 우선순위**: **Low / 수정 우선순위 5위**
- **신뢰도**: **Confirmed**
- **문제 및 발생 조건**:
  1. **RMW 경합 (Lost Update)**: `ApproveBuild`·`RevokeBuild` (`approved-builds.txt`) 및 `ObserveBuild`·`AcknowledgeBuildChange` (`seen-builds.txt`)는 `WriteSettingAtomic`으로 개별 파일 쓰기의 원자성은 보장하지만, 읽기→수정→쓰기 전체 구간을 감싸는 프로세스 간 뮤텍스가 없다.
     - 탐색기에서 여러 문서를 한꺼번에 열면 다수의 `--open` 런처가 동시에 `ObserveBuild` (`TransparentRunner.cs:115`)와 `AcknowledgeBuildChange` (`:162`)를 실행하고, `TryThisBuild` 선택 시 `WithNormalModeLock`을 해제한 뒤(`:158`) `ApproveBuild` (`:168`)를 병렬 호출한다. 또한 GUI/CLI가 다른 빌드를 동시에 승인·취소하면 한쪽 변경이 덮어써져 유실될 수 있다.
  2. **시계 역행 / 미래 타임스탬프 시 캐시 만료 불가**:
     - `ShouldReuseNormalModeDecision` (`LauncherWindowController.cs:453`): `(nowUtc - stored.DecidedUtc) < (lifetime ?? TimeSpan.FromSeconds(60))`
     - `ShouldSkipCatalogRefresh` (`LauncherWindowController.cs:437-438`): `(cacheWrittenUtc is not null && nowUtc - cacheWrittenUtc < span) || (lastAttemptUtc is not null && nowUtc - lastAttemptUtc < span)`
     - 두 함수 모두 경과 시간의 하한(`>= TimeSpan.Zero`)을 확인하지 않는다. 시스템 시계가 과거로 보정되거나(NTP 동기화·수동 변경) 파일에 미래 시각이 기록되면 `nowUtc - recordedUtc`가 음수가 되어 조건이 항상 `true`로 평가된다.
- **실제 영향**:
  - RMW 경합: 동시 실행 시 빌드 변경 안내 미확인/중복 표시 또는 다른 빌드의 승인·취소 결과 1건 유실(파일 손상은 발생하지 않음).
  - 음수 경과 시간: 미래 시각이 도래할 때까지 60초 일반 모드 결정 캐시가 만료되지 않고 계속 재사용되거나, 10분 온라인 카탈로그 즉석 갱신 쿨다운이 풀리지 않음.
- **코드·테스트 근거**:
  - `SaveHookSettings.cs:172-177, 185-188, 214-228, 245-250`: `Read*`와 `WriteSettingAtomic` 사이에 락 없음.
  - `LauncherWindowController.cs:437-438, 453`: `< span` / `< lifetime` 상한 비교만 존재, `>= TimeSpan.Zero` 하한 비교 누락.
  - `UxFlowTests.cs:194-222`: 양수 경과 시간(0초~61초, 0분~11분)만 테스트하며 음수 경과 시간(시계 역행) 테스트 누락.
- **반증 검토 및 보호 장치**:
  - 단일 문서 열기나 동일 빌드에 대한 중복 `ApproveBuild`는 멱등이므로 정상 동작한다.
  - 일반 PC에서 시계가 크게 역행하는 빈도는 낮으며, `RevokeBuild`는 같은 빌드의 `normal-mode-decision.txt`를 명시 삭제하므로 취소 직후 재승인 문제는 이미 차단되어 있다.
- **호출 관계 및 영향 범위**: `TransparentRunner.RunAsync`, `MainWindow.Builds`, `SettingsCommands.BuildApproval` → `SaveHookSettings` / `LauncherWindowController`.
- **권장 수정 방향**:
  1. `ShouldReuseNormalModeDecision`과 `ShouldSkipCatalogRefresh`에서 경과 시간 `delta = nowUtc - recordedUtc`가 `delta >= TimeSpan.Zero && delta < window`일 때만 `true`를 반환하도록 보강한다(경미한 시계 지터 허용이 필요하면 예: `delta >= TimeSpan.FromSeconds(-5)`로 상한 제한).
  2. `approved-builds.txt`·`seen-builds.txt`의 Read-Modify-Write 구간을 설정 디렉터리 해시 기반의 짧은 로컬 뮤텍스(`Local\HwpSaveHook.Settings.<dirHash>`)로 직렬화한다.
- **회귀 테스트**:
  - 입력: `ShouldReuseNormalModeDecision`에 `decidedUtc = nowUtc.AddMinutes(5)` 전달 → 기대 결과: `false`.
  - 입력: `ShouldSkipCatalogRefresh`에 `lastAttemptUtc = nowUtc.AddHours(1)` 전달 → 기대 결과: `false`.
  - 입력: 두 스레드/프로세스가 서로 다른 SHA-256 두 개로 `ApproveBuild`를 동시 호출 → 기대 결과: 두 SHA-256 모두 `ReadApprovedBuilds`에 보존됨.

---

### [ISSUE-006] CLI `self-test` 실행 시 자식 `Hwp.exe`의 콘솔 출력이 stdout JSON에 혼입되어 기계 파싱이 깨짐

- **위치**:
  - `private/save-hook/launcher/SelfTestCommand.cs:86-109` (`SelfTestCommand.Run`)
  - `private/save-hook/core/Execution/SaveHookLauncher.cs:568-576` (`SaveHookLauncher.CreateStartInfo`)
- **심각도 및 우선순위**: **Low / 수정 우선순위 6위**
- **신뢰도**: **Confirmed**
- **문제 및 발생 조건**:
  1. 개발자·자동화 스크립트가 `hwp-save-hook self-test --file DOC.hwp --profiler ...`를 실행하고 stdout의 JSON 결과를 파싱한다.
  2. `SelfTestCommand.cs:86`은 `SaveSelfTest.RunAsync` → `SaveHookLauncher.Launch`를 호출한다. `CreateStartInfo` (`SaveHookLauncher.cs:571-576`)는 `UseShellExecute = false`로 자식 `Hwp.exe`를 시작하며, `SelfTestCommand`는 `LauncherCli.launch` (`LauncherCli.cs:198-199`)와 달리 표준 핸들 분리나 자식 콘솔 분리를 수행하지 않는다.
  3. 실제 한글 2024(`13.0.0.4288`) 실행 시 `HncOfficeEngine.dll`이 부모 콘솔/stdout에 `Unable to open file.`을 수십 줄 출력하여 CLI가 마지막에 출력하는 JSON 앞에 비-JSON 텍스트가 그대로 섞인다.
  4. `docs/PR-ISSUE-FOLLOWUP-2026-12-16.md:162` 기록에 따르면 단순 표준 핸들 상속 플래그 해제(`SetHandleInformation`)만으로는 차단되지 않았으며, 자식 `Hwp.exe`가 부모 콘솔을 공유하거나 stdout을 직접 쓰는 경로가 남아 있다.
- **실제 영향**:
  - `self-test`의 종료 코드(0/3/4/5)와 판정 자체는 정상 동작하지만, `hwp-save-hook self-test ... | ConvertFrom-Json` 같은 자동화 파이프라인에서 stdout JSON 파싱이 실패한다.
- **코드·테스트 근거**:
  - `SelfTestCommand.cs:84-88`: 안내 문구는 `Console.Error.WriteLine`으로 분리했으나, 자식 `Hwp.exe` 실행 결과와 JSON 출력(`InstallDiagnostics.WriteJson`)이 같은 stdout/콘솔 버퍼를 공유함.
  - 실기 재현 근거: `docs/VERSION-COMPATIBILITY.md:180` ("한글(`HncOfficeEngine.dll`)이 콘솔에 `Unable to open file.`을 수십 줄 써서 CLI 출력의 JSON 앞에 섞임"), `docs/PR-ISSUE-FOLLOWUP-2026-12-16.md:162`.
  - GUI(`[저장 자가 진단…]`)는 콘솔 창이 없는 `WinExe`이므로 영향 없다.
- **반증 검토 및 보호 장치**:
  - CLI `self-test`의 종료 코드 계약(`0/3/4/5`)에는 영향이 없으며, 사람이 터미널에서 읽는 경우에도 마지막 JSON 블록은 확인 가능하다.
  - `CreateStartInfo`에서 `RedirectStandardOutput = true`를 무조건 켜면 버퍼 미소비 시 자식 프로세스 데드락 위험이 있으므로, 반드시 비동기 소비(`BeginOutputReadLine` 또는 `NUL` 리다이렉션)나 `CreateNoWindow` / Win32 `DETACHED_PROCESS`·`--json-out FILE` 옵션을 신중히 적용해야 한다.
- **호출 관계 및 영향 범위**: `SelfTestCommand.Run` → `SaveSelfTest.RunAsync` → `SaveHookLauncher.Launch` → `CreateStartInfo`.
- **권장 수정 방향**:
  - 단기·안전 해법: `SelfTestCommand`에 `--json-out FILE` 옵션을 추가하거나, CLI에서 `Hwp.exe`를 기동할 때 `RedirectStandardOutput = true` + `RedirectStandardError = true`로 설정하고 출력을 비동기 드레인(폐기 또는 `stderr` 전달)하여 `stdout` 파이프가 순수 JSON만 유지하도록 격리한다(파이프 리다이렉션 및 콘솔 직접 실행 모두 실기 확인 필요).
- **회귀 테스트**:
  - 입력: stdout에 잡음 텍스트를 출력하는 스텁 `Hwp.exe`로 CLI `self-test` 또는 `launch`의 출력 파이프 리다이렉션 실행 → 기대 결과: CLI stdout 전체가 `JsonDocument.Parse`로 오류 없이 파싱됨.

---

## 5. Potential Functional Gaps

### 확인된 기능 공백 (Confirmed)
1. **GUI `[빌드 정보 복사]`의 읽기 불가(`Unreadable`) 상태 무경고 복사** (`private/save-hook/gui/MainWindow.Builds.cs:243-274`, `core/Inspection/BuildReport.cs:34-56`):
   - 런처가 `Hwp.exe`를 표시한 뒤 파일이 이동·삭제되거나 잠겨 읽을 수 없게 된 상태에서 `[빌드 정보 복사]`를 누르면, `TryHashFile`이 `null`, `Inspect`가 `HwpBuildKind.Unreadable`을 반환함에도 `BuildReport.BuildFields`는 `build.Error`를 생략하고 빈 `sha256`과 `reason: build-hash-mismatch`를 클립보드에 복사한 뒤 `"빌드 정보를 클립보드에 복사했습니다."`라고 성공 안내를 표시한다. `build.Kind == HwpBuildKind.Unreadable`이면 복사 전 오류 안내를 표시하거나 최소한 `error` 필드를 출력해야 한다.
2. **GUI 창 활성화(`Activated`)마다 UI 스레드 동기 설정/서명 검증 및 중복 복구 태스크** (`MainWindow.xaml.cs:67-76`, `MainWindow.Update.cs:141-159`):
   - `MainWindow`가 포커스를 얻을 때마다 UI 스레드에서 `RefreshMode()`가 동기 호출되어 `save-mode.txt`, `compatible-mode.txt`, `approved-builds.txt`, `verified-builds.json`(ECDSA P-256 검증 포함)을 모두 다시 읽는다. 또한 `RefreshIntegrationStatus()`는 직전 백그라운드 `RepairFileAssociation` 태스크가 끝나기 전에 호출되어도 중복 병합(coalescing) 없이 새 `Task.Run`을 계속 띄운다.
3. **일괄 HWPX→HWP 변환 취소 시 앞선 파일의 `cleanupWarning` 인자 누락** (`MainWindow.Documents.cs:135`):
   - `catch (HwpxExportCanceledException error)` 분기에서 `FormatBatchExportSummary(done, failures, skipped)`에 `cleanupWarning`을 전달하지 않는다(단, `error.Message` 자체에 이미 `CleanupNotice`가 포함되어 있어 실질적인 사용자 정보 손실은 경미함).
4. **자가 진단 통과 후 제보 안내가 온라인 검증 목록 빌드(`catalog-hash-match`)를 구분하지 않음** (`MainWindow.Builds.cs:209`):
   - `if (outcome.Passed && plan.Build?.HasCompatibleTarget == true)`는 내장 `Verified`만 제외하므로, 이미 온라인 검증 목록에 등록된 빌드(`plan.DistributedBuild is not null`)도 미등록 빌드와 동일한 `"이 결과를 제보하면 검증 목록에 추가할 수 있습니다."` 문구를 표시한다.

### 가능성 높은 공백 (Likely)
1. **UAC 관리자 권한(승격)과 일반 사용자(비승격) 프로세스 간 네임드 뮤텍스 ACL 충돌** (`SaveHookLauncher.cs:548, 618`, `TransparentRunner.cs:353, 363`, `WindowsIntegration.cs:582`):
   - `Local\HwpSaveHook.Launch`, `Local\HwpSaveHook.InstallChoice`, `Global\HwpSaveHook.Association.<SID>`가 모두 기본 DACL(`new Mutex(false, name)`)로 생성된다. 만약 승격된 프로세스가 뮤텍스를 점유한 동안 비승격 런처가 같은 뮤텍스를 열면 `UnauthorizedAccessException`이 발생할 수 있다.
2. **다중 한글 설치 PC에서의 HWPX→HWP COM 서버 선택 불가**:
   - `HwpxExport.ReadHwpData`는 Windows에 등록된 `HWPFrame.HwpObject` / `.2` 단일 COM 서버만 호출한다. 현재는 결과에 실제 사용된 오토메이션 버전을 표시하고 문서로 안내하고 있으나, 선택된 한글과 등록된 COM 서버가 다른 환경에서의 명시적 안내·진단 연동 여지가 남아 있다.

### 검증 필요 가설 (Speculative)
1. **한글 2020 교육기관용(`11.0.0.9172`, 온라인 등록) 실기 검증 및 내장 승격 전제**:
   - 사용자 제보(#3)로 기존 HWP 편집 저장·자가 진단·OFF 전환만 확인되었으며, 유지보수자 실물 아키텍처(x86) 확인 및 빈 문서·복합 서식·기존 HWPX·`Alt+V`·COM 내보내기 매트릭스가 미완료 상태다(`docs/PR-ISSUE-FOLLOWUP-2026-12-16.md` F-02·F-03·F-04).
2. **자가 진단 `compiled` 기록 시점과 실제 저장 시점의 괴리(L-2 / F-08)**:
   - `ReJITCompilationFinished`의 `compiled` 로그는 대상 메서드가 처음 호출될 때 1회만 남는다. 2026-12-17 한글 2024 서식 문서 시험에서 `compiled` 시각과 최종 파일 저장 시각이 30초 차이 난 사례가 관찰되었으며(`docs/VERSION-COMPATIBILITY.md:183`), 향후 문서 열기 단계에서 대상 메서드를 선행 호출하는 빌드가 나오면 거짓 통과 가능성이 제기된다.
3. **2026년 신규 출시 한컴오피스 및 64비트 관리/.NET Core apphost 실기 동작**:
   - x64 프로파일러 DLL은 `InstantiateProbe`로 로드·QI까지만 검증되었고 실제 64비트 관리 `Hwp.exe`에서의 ReJIT 실기 검증은 미실시 상태다.
4. **프로파일러 `DllCanUnloadNow()` 무조건 `S_OK` 및 경고 스레드 수명** (`profiler/HwpSaveHookProfiler.cpp:650-651, 797-800`):
   - `ShowConversionAlert` 스레드가 `MessageBoxW`를 띄운 상태에서 DLL이 언로드되면 코드 페이지 해제가 이론상 가능하지만, .NET Framework CLR startup profiler는 프로세스 종료까지 언로드되지 않으므로 실환경 발현 가능성은 매우 낮다.

---

## 6. Documentation Mismatches

| 번호 | 문서 위치 | 문서 기재 내용 | 실제 코드 / 최신 기록 | 권장 조치 |
|---|---|---|---|---|
| DOC-1 | `docs/VERSION-COMPATIBILITY.md:201` | 한글 2024 `13.0.0.4288` 절 말미: `"새 문서 첫 저장과 서식이 많은 문서의 저장은 아직 시험하지 않았습니다(docs/MANUAL-VERIFICATION.md §1)."` | 바로 위 `:168-178`(2026-12-17 재시험 표) 및 `README.md:68`에서 새 문서 첫 저장(HWP 선택)과 굵은 글씨·표·그림 서식 문서 시험을 **완료**했다고 기록함 | `:201`의 구 미시험 문장을 2026-12-17 재시험 결과에 맞게 삭제·정정 |
| DOC-2 | `docs/VERSION-COMPATIBILITY.md:35` | `"2018·2020·2024의 바이너리와 에디션별 실제 저장 동작은 확인이 필요합니다."` | 같은 문서 `:142-238`과 `README.md:64-68`에 2018·2024 실기 검증 및 2020 교육기관용 사용자 제보 결과가 반영되어 있음 | 2026년 11월 당시 미확인 문구를 현재 검증 현황 요약으로 업데이트 |
| DOC-3 | `README.md:39`, `LauncherWindowController.cs:426`, `MainWindow.Update.cs:267` | 시작 메뉴 항목을 만들어 `"Windows 검색에서 찾아 열 수 있고, 우클릭으로 작업 표시줄에 고정할 수 있습니다."` | `WindowsIntegration.cs:78-80`은 `SpecialFolder.Programs`가 아닌 `SpecialFolder.StartMenu` 루트에 `.lnk`를 생성함 ([ISSUE-002]) | [ISSUE-002] 수정으로 코드를 표준 `SpecialFolder.Programs`에 맞추고 레거시 정리 추가 |
| DOC-4 | `docs/PR-ISSUE-FOLLOWUP-2026-12-16.md:54` 및 `:39-128` 체크박스 | `:54`에서 `"BuildReport.BuildFields는 아키텍처를 출력하지 않으며..."`라고 기술하고, F-01·F-05·F-06·F-07 하위 체크박스가 모두 미완료 `[ ]` 상태 | v1.7.6(`f1f36f8`)에서 `BuildReport.cs:51-54`에 `launcherVersion`·`architecture`·`additionalConversionPath`가 이미 반영됐고 `:155-161` 완료 표에도 F-01·F-05·F-06·F-07 완료로 기록됨 | 계획 문서의 완료 체크박스 및 `:54` 시점 주석을 현행 `v1.7.6` 반영 상태와 동기화 |

---

## 7. Recommended Fix Plan

### 1단계: 즉시 수정 (난이도: 낮음, 상호 의존성 없음)
1. **[ISSUE-001] `SaveSelfTest.Prepare` / `DeleteDiagnosticFiles` 읽기 전용 속성 처리**
   - 작업: `File.Copy` 직후 `File.SetAttributes(copy, FileAttributes.Normal)` 및 예외 시 작업 폴더 정리, `DeleteDiagnosticFiles`에서 삭제 전 `ReadOnly` 해제.
   - 예상 난이도: **낮음** (단일 파일 `SaveSelfTest.cs` ~20줄 + 회귀 테스트).
2. **[ISSUE-004] `SaveSelfTest.GetDiagnosticFiles`에 한글 백업 파일(`.bak`) 허용**
   - 작업: [ISSUE-001]과 같은 파일 `SaveSelfTest.cs`에서 `save-self-test.bak`(및 `~$save-self-test.hwp`)을 진단 산출물로 인정.
   - 예상 난이도: **낮음** (ISSUE-001과 일괄 수정 권장).
3. **[ISSUE-002] 시작 메뉴 바로가기 경로 `SpecialFolder.Programs` 전환 + 레거시 정리**
   - 작업: `WindowsIntegration.GetStartMenuShortcutPath`를 `SpecialFolder.Programs`로 변경하고, 기존 `Start Menu` 루트 레거시 바로가기 조회/정리 호환 로직 추가.
   - 예상 난이도: **낮음–중간** (기존 사용자 마이그레이션 호환 검증 포함).
4. **[ISSUE-003] `HwpInstallations.ChoosePreferred` / `FindPreferred`에 `settingsDirectory`·`profilerDllPath` 전달**
   - 작업: `HwpInstallations.cs`, `InstallDiagnostics.cs`, `LauncherCli.cs`, `SelfTestCommand.cs` 연동.
   - 예상 난이도: **낮음**.

### 2단계: 안정성 개선 (난이도: 낮음–중간)
5. **[ISSUE-005] TTL 음수 경과 시간 방어 및 다중 레코드 설정 RMW 직렬화**
   - 작업: `LauncherWindowController.ShouldReuseNormalModeDecision` / `ShouldSkipCatalogRefresh` 하한 검사 추가 + `SaveHookSettings`의 `approved-builds.txt` / `seen-builds.txt` RMW 구간 로컬 뮤텍스 직렬화.
   - 예상 난이도: **낮음–중간**.
6. **[ISSUE-006] CLI `self-test` 자식 프로세스 stdout 혼입 방지**
   - 작업: `SelfTestCommand`에 `--json-out FILE` 지원 또는 자식 `Hwp.exe` 표준 출력 분리/비동기 드레인 적용 후 실기(한글 2024) 검증.
   - 예상 난이도: **중간** (`HncOfficeEngine.dll` 콘솔 출력 경로 실기 재검증 필요).
7. **GUI 소폭 보강 및 문서 동기화 (DOC-1~DOC-4)**
   - 작업: `[빌드 정보 복사]`의 `Unreadable` 오류 안내(`MainWindow.Builds.cs`), `MainWindow.Documents.cs:135` `cleanupWarning` 전달, `docs/VERSION-COMPATIBILITY.md`·`docs/PR-ISSUE-FOLLOWUP-2026-12-16.md` 불일치 정정.
   - 예상 난이도: **낮음**.

### 3단계: 구조 개선 (난이도: 중간, 선택적 장기 과제)
8. **GUI `Activated` / `RefreshIntegrationStatus` 비동기화 및 중복 병합**
   - 작업: `Activated`의 `RefreshMode()` I/O·서명 검증을 백그라운드 `Task.Run`으로 이동하고 `RefreshIntegrationStatus()`의 동시 호출을 단일 직렬 큐 또는 최신 요청 병합으로 전환.
   - 예상 난이도: **중간**.
9. **한글 2020(`11.0.0.9172`) 실기 매트릭스 완결 및 내장 승격 검토 (기존 F-02~F-04)**
   - 작업: 실기 설치본 확보 후 x86 확인, 전체 저장·내보내기 매트릭스 완료 후 `HwpBuildCatalog.Verified` 및 `Target.h` 승격 결정.
   - 예상 난이도: **중간** (외부 실기 환경 의존).

---

## 8. Test Recommendations

| 구분 | 추가 권장 테스트 항목 | 목적 / 연결 이슈 |
|---|---|---|
| 단위 테스트 | `SaveSelfTest.Prepare` / `Discard` / `Prune` — `ReadOnly` 원본 `.hwp`, 사본 폴더 내 `save-self-test.bak` 동반, 무관 파일 보존 | ISSUE-001, ISSUE-004 회귀 고정 |
| 단위 테스트 | `WindowsIntegration.GetStartMenuShortcutPath()`가 `SpecialFolder.Programs` 하위임을 검증 + 레거시 `Start Menu` 루트 `.lnk` 정리 검증 | ISSUE-002 회귀 고정 |
| 단위 테스트 | `LauncherWindowController.ShouldReuseNormalModeDecision`·`ShouldSkipCatalogRefresh`의 음수 경과 시간(미래 타임스탬프 / 시계 역행) 거부 검증 | ISSUE-005 회귀 고정 |
| 단위 / 통합 테스트 | `HwpInstallations.ChoosePreferred`·CLI `list`·`plan`에 `HWPSAVEHOOK_SETTINGS_DIR` 격리 폴더와 실제 기본 폴더의 온라인 카탈로그가 다를 때 격리 폴더만 반영되는지 검증 | ISSUE-003 회귀 고정 |
| 동시성 테스트 | 다중 스레드/프로세스에서 서로 다른 SHA-256으로 `ApproveBuild` / `ObserveBuild`를 동시 호출했을 때 Lost Update 없이 모든 항목이 보존되는지 검증 | ISSUE-005 회귀 고정 |
| 통합 / CLI 테스트 | stdout에 잡음 줄을 출력하는 스텁 `Hwp.exe`로 CLI `self-test` 실행 시 출력 stdout이 유효한 단일 JSON으로 파싱되는지 검증 | ISSUE-006 회귀 고정 |
| 단위 / GUI 테스트 | `MainWindow.Builds` `[빌드 정보 복사]` 경로에 해당하는 `BuildReport`가 `HwpBuildKind.Unreadable`일 때 오류 상태를 명확히 구분하는지 검증 | 기능 공백 1 보강 |
| 플랫폼별 / E2E 실기 | Windows 10/11 시작 메뉴 검색·"모든 앱"·작업 표시줄 고정 실기 확인, 한글 2020(`11.0.0.9172`) 실물 저장 매트릭스, 한글 2024 탐색기 더블클릭·COM 내보내기, UAC 승격/비승격 혼용 테스트 | ISSUE-002, F-02/F-03, OS 호환성 |

---

## 9. Final Assessment

| 평가 영역 | 등급 | 근거 |
|---|---|---|
| **기능 정확성** | **상 (Good)** | PE/ECMA-335 IL 지문·추가 변환 경로 검사·카나리아 감시·내장/온라인 검증 목록이 런처와 C++ 프로파일러 양쪽에서 일관되게 이중 검증된다. 다만 시작 메뉴 경로(`SpecialFolder.StartMenu`), CLI 격리 시 자동 선택 불일치, 읽기 전용 자가 진단 실패가 확인되었다. |
| **런타임 안정성** | **상 (Good)** | 프로세스 경합(`Local\HwpSaveHook.Launch`, `InstallChoice`, `Global\HwpSaveHook.Association`), 타임아웃(`InspectWithTimeoutAsync`), 워커 워치독, `DispatcherUnhandledException` 최후 방어선이 갖춰져 있으며 Critical/High 결함이 없다. |
| **데이터 무결성** | **최상 (Strong)** | `Hwp.exe` 무수정, HWPX→HWP 덮어쓰기 금지 및 `publish-gate` 기반 게시, 설정 원자적 교체(`FileShare.Delete` + `ReplaceFileW` 재시도), 업데이트 백업·저널·`MoveFileEx(WRITE_THROUGH)`·자동 롤백이 견고하다. |
| **오류 복구** | **최상 (Strong)** | 중단된 업데이트의 자동 복구 도우미 재기동·재시도 루프, 단일 EXE 자체 포함 복구, `assoc-backup.txt` `REG_EXPAND_SZ` 복원, ReJIT 실패 시 fail-safe 기본 실행이 체계적이다. 자가 진단 실패 시 고아 `ReadOnly` 사본 정리만 보완하면 된다. |
| **호환성** | **양호 (Good)** | Windows 10/11 x64 및 `.NET Framework 4.8`(GUI) / `.NET 10`(CLI) 공용 코어 호환과 2018·2022·2024 내장 + 2020 온라인 지원이 잘 구성되어 있다. 시작 메뉴 `Programs` 표준 경로 준수([ISSUE-002])와 2020/2026 신규 빌드 실기 확보가 남은 과제다. |
| **테스트 신뢰도** | **상 (Good)** | 외부 프레임워크 없는 552개 자동 테스트(동시성·트랜잭션 중단·서명·CLI·UX 문구 포함), net48 `--smoke` 불변조건 검사, x86/x64 네이티브 프로파일러 프로브가 모두 통과한다. 다만 `ReadOnly`/`.bak` 자가 진단, 시작 메뉴 표준 경로, `HWPSAVEHOOK_SETTINGS_DIR` 자동 선택 격리, 시계 역행 경계 테스트가 빠져 있다. |

### 가장 먼저 수정할 문제 Top 3
1. **[ISSUE-001]** `SaveSelfTest.Prepare` / `DeleteDiagnosticFiles`의 `ReadOnly` 파일 처리 보강 — 기관 환경에서 흔한 읽기 전용 `.hwp` 원본으로 자가 진단 시 즉시 실패하고 고아 문서 사본이 영구 잔류하는 문제를 해소한다(같은 파일의 [ISSUE-004] `.bak` 처리도 함께 수정 권장).
2. **[ISSUE-002]** `WindowsIntegration.GetStartMenuShortcutPath`를 Windows 표준 `SpecialFolder.Programs`로 변경하고 기존 `Start Menu` 루트 레거시 바로가기 호환 정리 추가 — 안내된 Windows 검색·모든 앱·작업 표시줄 고정 기능이 실제 OS 규격대로 동작하게 한다.
3. **[ISSUE-003]** `HwpInstallations.ChoosePreferred` / `FindPreferred`에 `settingsDirectory`(및 `profilerDllPath`) 전달 — `HWPSAVEHOOK_SETTINGS_DIR` 격리 환경에서 CLI `list`·`plan`·`launch`·`inspect`·`self-test`가 실제 사용자 온라인 카탈로그를 참조해 모순된 선택 결과를 내는 문제를 제거한다.
