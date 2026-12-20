# HwpLegacySave 프로젝트 기능 구현 및 런타임 안정성 감사 보고서

- **감사 일자**: 2026-12-19
- **감사 기준 커밋**: `main` @ `a0cc740` (`v1.7.7`, `private/save-hook/Directory.Build.props` `<Version>1.7.7</Version>`)
- **조치 완료 버전**: `v1.7.8` (2026-12-20) — 아래 `ISSUE-001`~`ISSUE-006`, 확인된 기능 공백 1~4, 문서 불일치 4건을 모두 수정하고 회귀 테스트 10건을 추가해 `Build-Local.ps1` **578/578 PASS, 0 FAIL, 4 SKIP** 통과를 확인함.

> [!NOTE]
> **v1.7.8 조치 결과 요약**
> - **P1 결함 수정**: `ISSUE-001`(`TransparentRunner` 카탈로그 갱신 직렬화 및 캐시 재계획, `MainWindow.Builds.cs` 지연 재계획), `ISSUE-002`(`launcher/Program.cs` UTF-8 BOM 없음 고정), `ISSUE-003`(`RepairFileAssociation`/`NeedsAssociationRepair` 임시 폴더 및 `OtherDefaultApp` 차단)
> - **P2 정합화**: `ISSUE-004`(`MainWindow.Scan.cs` 드롭다운 전환 실패 시 `SyncSelectionToPlan` 복원), `ISSUE-005` + 기능 공백 1(`SelfTestCommand.cs` 수동 경로 연동·`Ctrl+C` JSON 출력, GUI 자가 진단 취소 안내), 기능 공백 3(시작 안내 병합 및 `_operationGeneration` 세대 카운터)
> - **P3 개선·문서화**: `ISSUE-006`(`WindowsIntegration.cs` `classesPrefix` 전달 통일), 기능 공백 2(`InstallDiagnostics.cs` 64비트 진단 일관성), 기능 공백 4(`SavedFileInspector.cs` `STG_E_LOCKVIOLATION`, `tools/inspect_format.py` UTF-8 및 손상 컨테이너 분류), 문서 불일치 4건(`docs/BUILD.md`, `docs/UX-REVIEW.md`, `docs/superpowers/specs/*.md`) 동기화
> - 아래 본문은 `v1.7.7` 감사 당시의 원본 기록으로 보존한다.

- **감사 범위**: 저장소 전체 — 네이티브 CLR 프로파일러(`private/save-hook/profiler/`), 공용 코어(`private/save-hook/core/`), WPF GUI 런처(`private/save-hook/gui/`), CLI(`private/save-hook/launcher/`), 자체 테스트 스위트(`private/save-hook/launcher.tests/`), 형식 검사 스크립트(`tools/inspect_format.py`), 로컬 빌드 스크립트(`Build-Local.ps1`), GitHub Actions 워크플로(`.github/workflows/*.yml`), 서명 매니페스트·카탈로그(`updates/*`), 프로젝트 문서(`README.md`, `AGENTS.md`, `THIRD-PARTY-NOTICES.md`, `docs/**`)
- **작업 원칙 준수**: 본 감사는 분석 전용 작업으로 **제품 코드·설정·운영 데이터를 일절 수정하지 않고** 루트 `PROJECT_AUDIT.md`만 갱신하였다. 과거 감사(`v1.7.4`·`v1.7.6` 기준)에서 지적되어 `v1.7.5`~`v1.7.7`(`0b4b2b6`)에서 이미 조치된 사항은 현행 소스와 테스트로 해결 여부를 교차 확인한 뒤 제외하고, **`v1.7.7`(`a0cc740`) 시점에 실제로 남아 있는 문제만** 보고한다.

---

## 1. Executive Summary

### 전체 상태 및 위험도
- **전반적 상태**: **안정적·성숙 단계 (전체 위험도: Low–Medium)**
- 핵심 기능인 **CLR Startup Profiler + ReJIT 기반 HWP 저장 형식 고정**, **서명 기반 자동 업데이트 및 저널·백업·스모크 기반 자동 롤백(`UpdateTransaction`)**, **격리 STA 워커 기반 HWPX → HWP 오토메이션 변환(`HwpxExport`)**, **사용자별(HKCU) 문서 연결 래핑 및 백업 복원(`WindowsIntegration`)**, **삭제 공유(`FileShare.Delete`)·뮤텍스 기반 원자적 설정/카탈로그 관리(`SaveHookSettings`, `SignedBuildCatalog`)**는 다층 방어(fail-safe) 원칙에 따라 견고하게 구현되어 있다.
- 현행 `v1.7.7` 소스에서 `Build-Local.ps1` 전체 파이프라인(MSVC x86/x64 프로파일러 컴파일, `InstantiateProbe` x86/x64 검증, `.NET Framework 4.8` GUI 게시 및 `--smoke`, `.NET 10` CLI 빌드, 자체 테스트 스위트 **568/568 통과, 0 실패, 4 스킵**)이 경고·오류 0건으로 통과함을 확인했다.

### 실제 존재하는 주요 문제 요약
- **Critical / High 심각도 결함은 발견되지 않았다.**
- 확인된 실제 결함은 **총 6건(Medium 3건, Low 3건 — 모두 Confirmed)**이다:
  1. **[ISSUE-001] (Medium / P1, Confirmed)** — 탐색기에서 여러 문서를 동시에 열 때(`--open` 다중 실행) 온라인 검증 목록 즉석 갱신(E-4)이 잠금 바깥에서 실행되고 `if (changed)`에만 재계획을 의존하여, 첫 프로세스를 제외한 형제 프로세스들이 갱신 중이거나 방금 갱신된 온라인 검증 빌드(예: 한글 2020 `11.0.0.9172`)를 미지원으로 오판하고 불필요한 일반 모드 확인 대화상자를 띄운다.
  2. **[ISSUE-002] (Medium / P1, Confirmed)** — CLI(`hwp-save-hook`)가 `UnsafeRelaxedJsonEscaping`으로 원문 한글을 JSON에 출력하면서 `Console.OutputEncoding`을 UTF-8로 고정하지 않아, 파일·파이프 리다이렉션 시 한국어 Windows(`CP949`)에서는 비표준(비UTF-8) 바이트가 출력되어 표준 JSON 파서가 실패하고, 영문 Windows·CI(`CP437`/`CP1252`)에서는 한글 제품명·안내·경로가 `'?'`(`"?? 2020"`)로 비가역 손상된다.
  3. **[ISSUE-003] (Medium / P1, Confirmed)** — 창 시작·활성화 및 `--open`마다 자동 실행되는 파일 연결 복구(`WindowsIntegration.RepairFileAssociation`)가 임시 폴더(`%TEMP%`, ZIP 미리보기 등) 실행 여부와 비한글 `.hwp` 기본 앱(`OtherDefaultApp`) 상태를 확인하지 않아, 풀린 한글 ProgId가 있을 때 `%TEMP%` 런처 경로로 사용자 파일 연결을 무확인 덮어쓰거나 비한글 기본 앱 정책을 우회해 부분 래핑 및 상충 안내를 발생시킨다.
  4. **[ISSUE-004] (Low / P2, Confirmed)** — 다중 설치본 환경의 GUI 드롭다운(`InstallationChoices`)에서 다른 경로 선택 중 시간 초과·I/O 오류가 나면 숨겨진 `HwpPath.Text`와 기존 `_plan.HwpPath`가 어긋나, 기존 유효 설치본이 선택되어 있음에도 `[한글 열기]` 버튼이 화면상 안내(`PathHint` 미노출) 없이 비활성화된다.
  5. **[ISSUE-005] (Low / P2, Confirmed)** — GUI 대응 CLI 명령인 `self-test`(및 `inspect`)가 `--hwp` 생략 시 사용자 설정 폴더의 한글 경로 선호(`hwp-path-preference.txt`)를 읽지 않고 `FindPreferred` 자동 탐지로 직행하여, 사용자가 지정한 한글과 다른 설치본을 자가 진단하거나 누락된 수동 지정 경로의 fail-closed 차단을 우회한다.
  6. **[ISSUE-006] (Low / P3, Confirmed)** — 테스트·자동화용 레지스트리 격리(`HWPSAVEHOOK_CLASSES_PREFIX`) 사용 시 `IsHangulProgId`·`FindHangulProgIds`·`GetFileAssociationStatus`에 격리 접두사가 전달되지 않아, 비한글 기본 앱 환경에서 `status`(`"disabled"`)와 `associate on`(종료 코드 5 실패)의 판정이 어긋난다.

### 데이터 손상 가능성
- **낮음(Low).**
  - 설치된 `Hwp.exe`·한컴 DLL·시스템 파일은 읽기 전용으로만 열며 디스크 바이너리나 디지털 서명을 변경하지 않는다.
  - 사용자 원본 문서는 저장 자가 진단 시 별도 GUID 작업 폴더의 사본(`save-self-test.hwp`)에서만 열리고, HWPX → HWP 내보내기는 원본 읽기 전용 검사 → 임시 파일 HWP 5 구조 검증 → `publish-gate` 원자적 획득 후 `File.Move`(덮어쓰기 금지) 순서를 엄격히 지킨다.
  - 설정 파일은 임시 파일 기록 후 `File.Replace`/`File.Move` 원자적 교체(`WriteSettingAtomic`)를 수행하며, 자동 업데이트는 백업·저널·`MoveFileEx(WRITE_THROUGH)`·설치 후 `--smoke` 검증·실패 시 역순 롤백을 보장한다.
  - 다만 **[ISSUE-002]**로 인해 CLI 파이프라인 소비자가 한글 메타데이터·경로를 손실(`??`)할 수 있고, **[ISSUE-003]**의 특정 조건(연동 켜짐 + 한컴 업데이트 등으로 래핑 해제 + `%TEMP%`에서 런처 실행)에서는 탐색기 한글 문서 연결이 삭제될 임시 경로를 가리켜 수동 재연동 전까지 더블클릭 열기가 실패할 수 있다(문서 파일 자체의 손상은 없음).

---

## 2. Project Understanding

### 프로젝트 목적
일부 교육기관용·공공기관용 한컴오피스 한글 빌드에서 사용자가 `.hwp` 형식으로 저장(`Ctrl+S` 또는 `다른 이름으로 저장`에서 HWP 선택)해도 내부 에디션 분기(`ConvertToHwpxPath`)가 경로와 형식을 `.hwpx`로 강제 전환하는 동작을 해결한다. 설치된 실행 파일을 패치하지 않고, 런처가 기동하는 자식 `Hwp.exe` 프로세스에 한해 CLR v4 Startup Profiler(`HwpSaveHookProfiler.dll`)를 로드하여 대상 메서드를 `ldc.i4.0; ret`(`false` 반환, 일반판 한글의 비전환 분기와 동일)으로 ReJIT 컴파일함으로써 기존 HWP 저장 형식을 유지한다.

### 아키텍처 및 모듈 구조

| 계층 / 모듈 | 주요 파일 | 타깃 런타임 | 핵심 책임 |
|---|---|---|---|
| **네이티브 프로파일러** (`private/save-hook/profiler/`) | `HwpSaveHookProfiler.cpp`, `Target.h`, `HwpSaveHookProfiler.def`, `build.ps1`, `tools/InstantiateProbe.cpp` | MSVC C++17 (`x86` 기본, `x64` 실험 대비, `/MT` 정적 CRT) | `ICorProfilerCallback4` 구현. 프로세스명(`Hwp.exe`), 주 모듈 경로, ECMA-335 메타데이터(`MVID`, 타입·메서드 이름, 시그니처 바이트), `VERIFIED_TARGETS` 또는 `compatible` 환경변수(`TOKEN`·`MVID`) 대조 후 워커 스레드에서 `RequestReJIT` 호출 및 `ShowHwpxConvertedMessage` 카나리아 JIT 감시 |
| **공용 코어** (`private/save-hook/core/`) | `Inspection/*`(4), `Discovery/*`(2), `Execution/*`(6), `Platform/*`(2), `Update/*`(4) — 총 18개 `.cs` | `net10.0-windows;net48` (멀티타깃) | PE/ECMA-335 메타데이터·IL 지문·추가 변환 경로 정적 분석, CFB(HWP 5)/ZIP(HWPX) 구조 판정, 레지스트리·디스크·프로세스 기반 한글 탐지, 실행 계획 및 투명 실행 오케스트레이션, STA 워커 COM 내보내기, 자가 진단, HKCU 파일 연결·바로가기, ECDSA P-256 업데이트·온라인 카탈로그 검증 및 파일 교체 트랜잭션 |
| **WPF GUI 런처** (`private/save-hook/gui/`) | `App.xaml(.cs)`, `MainWindow*.cs`(6), `MainWindow.xaml`, `InstallationChoiceWindow.cs`, `TransparentProgress.cs` | `net48` (`WinExe`, `x64`, `core/**/*.cs` 소스 직접 포함) | 배포 단일 관리 실행 파일(`HwpSaveHook.exe`). 대화형 설정·실행 창과 `--open`(바로가기/더블클릭 투명 래퍼), `--export-worker`, `--apply-update`, `--recover-update`, `--smoke` 모드 제공 |
| **CLI 도구** (`private/save-hook/launcher/`) | `Program.cs`, `LauncherCli.cs`, `InstallDiagnostics.cs`, `ExportCommand.cs`, `SelfTestCommand.cs`, `SettingsCommands.cs`, `BuildCatalogCommands.cs`, `UpdateCommands.cs` | `net10.0-windows` | 개발 진단(`plan`, `launch`, `inspect`, `list`), GUI 설정/도구 대응(`status`, `mode`, `compatible`, `verify`, `shortcut`, `associate`, `approve-build`, `revoke-build`, `self-test`, `export-hwp`), 릴리스·카탈로그 서명 및 검증(`update-*`, `builds-*`) |
| **자체 테스트** (`private/save-hook/launcher.tests/`) | `Program.cs`, `TestHarness.cs`, `Fixtures.cs` 외 18개 `*Tests.cs` | `net10.0-windows` | 외부 테스트 프레임워크 의존성 없는 오프라인 단위·통합·동시성·합성 PE·CLI 프로세스 테스트 스위트 |
| **보조 도구·배포 파이프라인** | `tools/inspect_format.py`, `Build-Local.ps1`, `.github/workflows/{ci,release,publish-builds,renew-manifest}.yml`, `updates/*` | Python 3, Windows PowerShell 5.1 / PowerShell 7 | 오프라인 파일 형식 검사, 로컬 통합 빌드·검증, CI 테스트, 태그 릴리스 서명·게시, 온라인 검증 빌드 카탈로그 서명·만료 자동 갱신 |

### 핵심 사용자 실행 흐름 추적

1. **GUI 대화형 실행 (`MainWindow` → `SaveHookLauncher.Launch` → `HwpSaveHookProfiler.dll`)**
   - **입력·검증**: `App_Startup`이 설치 폴더의 미완료 업데이트 저널(`UpdateInstaller.CanRelaunch`)을 먼저 확인하고(필요 시 `LaunchRecoveryHelper` 분기), `MainWindow`가 사용자 설정(`save-mode.txt`, `compatible-mode.txt`, `approved-builds.txt`, `hwp-path-preference.txt`)과 서명된 카탈로그 캐시(`verified-builds.json`)를 읽는다.
   - **핵심 로직**: `ScanCore`가 수동 지정 경로 검증 또는 전체 탐색(`HwpInstallations.FindAll` → `ChoosePreferred`) 후 `SaveHookLauncher.CreateUserPlan`을 호출한다. `TryReadImage`(512MB 상한 단일 읽기) → SHA-256 계산 → 내장 `HwpBuildCatalog.Verified` 일치 시 `TargetMode.Verified`, 미일치 시 `HwpBuildInspector.InspectResolved`로 PE/CLR 헤더·MVID·대상 메서드 시그니처·IL 호출 순서(`MatchesSemantics`)·우회 호출자(`FindOtherCallers`)·apphost 여부를 분석해 온라인 카탈로그(`catalog-hash-match`) 또는 실험 승인(`compatible-signature`) 여부를 결정한다.
   - **상태 변경·실행·오류 처리**: `[한글 열기]` 클릭 시 `EvaluateLaunchPrecheck`로 외부 설정·경로·파일 변경을 재확인하고, `UpdateTransaction.UseRuntimeFiles`(`.hwpsavehook-update.lock` 공유 읽기 잠금) 및 `Local\HwpSaveHook.Launch` 뮤텍스 안에서 세션 내 실행 중 한글(`IsHangulRunningInSession`)이 없을 때만 자식 `Hwp.exe`에 `COR_*` 및 `HWP_SAVEHOOK_*` 환경변수를 주입해 기동한다. 이후 `RejitLog.WaitAsync`(6초)로 `request-accepted` 이상을 확인하고 백그라운드 `ObserveCompilation`으로 `compiled` 및 `conversion-observed`를 한글 종료 시까지 추적한다.

2. **투명 실행 (`HwpSaveHook.exe --open [문서...]`)**
   - **입력·검증**: 바탕화면·시작 메뉴 바로가기 또는 탐색기 파일 연결(`"%1"`)로부터 진입한다. 2초 지연 진행 창(`TransparentProgress`)을 준비하고 `RepairFileAssociation`을 시도한 뒤 15초 제한(`ResolveTimeout`) 안에 경로와 실행 계획을 결정한다(다중 설치본 미선택 시 `Local\HwpSaveHook.InstallChoice` 뮤텍스로 선택 창 직렬화).
   - **핵심 로직·상태 변경**: `ObserveBuild`로 빌드 변경을 기록하고, 미지원 빌드면 E-4 온라인 카탈로그 즉석 갱신(4초 제한, 10분 쿨다운)을 시도한 뒤 여전히 후킹 불가면 `normal-mode-decision.txt`(60초 캐시, 취소 미공유) 및 확인 창으로 사용자 결정을 받는다. 이후 막 시작된 한글이 있으면 최대 8초(`WaitForSettledState`) 대기 후 `LaunchTransparent`로 기동하며(`HangulStartingException` 시 최대 2회 재시도), 새 프로세스가 기존 창으로 문서를 전달하고 종료한 경우(`IsForwarded`) 임시 로그를 즉시 삭제한다.

3. **HWPX → HWP 변환 (`HwpxExport.ExportAsync` / `RunWorker`)**
   - **입력·검증**: 기존 파일을 덮어쓰지 않는 출력 경로(`SuggestExportPath`)를 확정하고 `%LOCALAPPDATA%\HwpSaveHook\exports\<guid>` 작업 폴더와 `lease` 잠금을 생성한 뒤 자기 자신을 `--export-worker` STA 자식 프로세스로 실행한다.
   - **핵심 로직·파일 게시·복구**: 워커는 경로·리파스 포인트·`SavedFileInspector.Inspect`(HWPX 여부) 검증 후 `StartSingleInstance` 안에서 `HWPFrame.HwpObject`(폴백 `.2`) COM 서버로 `Open("HWPX", "lock:false")` → `GetTextFile("HWP", "")` → `Clear(1)` → `Quit()` + `FinalReleaseComObject`를 수행한다. 반환된 Base64를 스트리밍 디코딩하고 임시 출력 파일(`.hwp-export-<guid>.tmp`)의 HWP 5 구조를 검증한 뒤 `publish-gate` 파일을 `FileMode.CreateNew`로 선점한 쪽만 최종 경로로 `File.Move`한다. 전체 2분 타임아웃(워커 내부 2.1분 강제 종료 워치독) 또는 사용자 취소 시 부모가 먼저 `publish-gate`를 선점해 지연된 워커의 사후 게시를 차단한다.

4. **저장 자가 진단 (`SaveSelfTest`)**
   - 후킹 가능 빌드이고 한글이 미실행 중인지 사전 확인(`CheckCanStart`)한 뒤 원본 HWP 5 문서를 `%LOCALAPPDATA%\HwpSaveHook\self-test\<guid>\save-self-test.hwp`로 복사하고 `ReadOnly` 속성을 해제한 뒤 수정 시각을 1분 과거로 조정한다(`Prepare`). 한글 종료(또는 `conversion-observed` 즉시 감지) 후 변환 감지 로그, 신규 `.hwpx` 생성 여부, 파일 수정 여부, HWP 5 구조, ReJIT `compiled` 도달 여부를 종합해 `Evaluate`로 판정하며 통과 시 사본 폴더(`save-self-test.bak`, `~$save-self-test.hwp` 포함)와 로그를 정리한다.

5. **서명 업데이트 및 중단 복구 (`UpdateInstaller` / `UpdateTransaction`)**
   - HTTPS 매 홉 스킴 강제(`AllowAutoRedirect = false` + `ResolveHttpsRedirect`) 및 일시 오류 1회 재시도로 매니페스트(`latest.json`, 30초 제한)와 배포 ZIP(2분 제한)을 내려받고 ECDSA P-256 서명·만료·버전·크기·SHA-256을 검증한다. 임시 폴더로 복사된 도우미(`--apply-update`)가 부모 종료 대기 → `.hwpsavehook-update.lock` 배타 잠금 → 타 런처·한글 미실행 확인 → 동일 `FileStream` 핸들에서 해시 재검증 및 ZIP 추출(경로 탈출·크기·필수 파일 검사) → 추출본 `--smoke` → 기존 파일 `backup` 복사 및 `journal` 기록 → `MoveFileEx(WRITE_THROUGH)` 교체(`HwpSaveHook.exe` 마지막) → 설치본 `--smoke` → `committed` 기록 순으로 커밋한다. 중단 시 다음 실행에서 `--recover-update` 도우미가 `journal` 역순(분리 배포 호환을 위해 EXE·Core DLL 후순위)으로 자동 롤백한다.

### 데이터 저장 방식 및 외부 의존성
- **로컬 파일 저장소(DB 미사용)**: `%LOCALAPPDATA%\HwpSaveHook\` 아래 단일/소형 텍스트·JSON 설정 파일(`save-mode.txt`, `compatible-mode.txt`, `hwp-path-preference.txt`, `hwp-path-detected.txt`, `approved-builds.txt`, `seen-builds.txt`, `conversion-alert-ack.txt`, `catalog-refresh-attempt.txt`, `normal-mode-decision.txt`, `assoc-backup.txt`, `verified-builds.json`)과 하위 작업 디렉터리(`logs/`, `exports/`, `updates/`, `self-test/`), 그리고 설치 폴더 내 트랜잭션 디렉터리(`.hwpsavehook-update/`, `.hwpsavehook-update.lock`)를 사용한다.
- **레지스트리 및 바로가기**: 관리자 권한 없이 현재 사용자 범위(`HKCU\Software\Classes\<ProgId>\shell\open\command`, 필요 시 `HKCU\Software\Classes\.hwp`, 바탕화면 및 `%APPDATA%\Microsoft\Windows\Start Menu\Programs` `.lnk`)만 사용한다.
- **외부 의존성**: 런타임 서드파티 NuGet 패키지가 전혀 없다(`.NET Framework 4.8` / `.NET 10` 기본 BCL + Win32 `kernel32.dll`·`ole32.dll`·`shell32.dll` P/Invoke 및 ShellLink/HWPFrame COM). 네이티브 프로파일러는 `private/save-hook/profiler/inc/`에 벤더링된 MIT 라이선스 `dotnet/runtime v8.0.11` CLR 헤더만 사용한다. 네트워크 통신은 GitHub HTTPS(`raw.githubusercontent.com`, `github.com`) GET 요청에만 한정된다.

---

## 3. Audit Coverage & Limitations

### 확인한 모듈 및 분석 도구
- **문서·설정 확인**: `AGENTS.md`, `README.md`, `THIRD-PARTY-NOTICES.md`, `Build-Local.ps1`, `.gitignore`, `private/save-hook/Directory.Build.props`, `HwpSaveHook.slnx`, 4개 `.csproj`, `.github/workflows/*.yml` 4개, `updates/*` 4개, `docs/**` 7개 문서를 전수 확인했다. (`CLAUDE.md`, `GEMINI.md`는 저장소에 존재하지 않음을 확인함.)
- **CodeGraph MCP 우선 활용 및 전수 직접 열람 교차 검증**: 루트 `.codegraph/codegraph.db`(HEAD `a0cc740` 기준 최신 상태)에서 `codegraph_explore`로 엔트리포인트, 핵심 심볼, caller/callee 및 변경 영향 범위를 조회하고, 프로파일러 C++ 3개 파일·빌드 스크립트 2개·공용 코어 18개 `.cs`·GUI 10개 `.cs`/`.xaml`·CLI 8개 `.cs`·`tools/inspect_format.py` **전체를 라인 단위로 직접 열람**해 교차 검증했다.
- **반증 실험을 통한 오탐 제거**:
  1. *Windows 11 ARM64에서의 `AnyCPU` `.NET Framework` 대상 판정 오탐 검증*: Windows 11 ARM64에 `FrameworkArm64`가 존재하므로 `HwpBuildInspector.Is64BitManaged`가 `AnyCpu` 어셈블리에 `x64` 프로파일러를 연결할 때 아키텍처 불일치가 날 수 있다는 가설을 세우고 본 감사 환경(Windows 11 ARM64)에서 `csc.exe /platform:anycpu`로 테스트 EXE를 컴파일해 실측한 결과, `.NET Framework 4.8.1`은 `PE32` `AnyCPU` 이미지를 `X64`(64비트 에뮬레이션) 프로세스로 기동하며 `x64` 프로파일러가 정상 로드됨을 확인하여 결함에서 제외했다.
  2. *`.NET Framework 4.8` `Path.GetFileName`의 `\\?\` 장경로 예외 가설 검증*: `HangulProcesses.LookupModule`의 `Path.GetFileName(entry.ExePath)`에 `\\?\` 접두사가 들어올 때 `net48`에서 `ArgumentException`이 발생할 수 있다는 가설을 `net48` 런타임에서 직접 호출해 정상 반환(`HwpSaveHookProfiler.dll`)됨을 확인하고 제외했다.
  3. *PowerShell 7(`pwsh`) `ConvertFrom-Json` 자동 날짜 변환과 워크플로 만료 계산 검증*: `publish-builds.yml`·`renew-manifest.yml`에서 `ConvertFrom-Json`이 ISO-8601 문자열을 `[DateTime]`으로 자동 변환하더라도 GitHub Actions UTC 러너에서 `[DateTimeOffset]::Parse(..., InvariantCulture, AssumeUniversal)`로 정확히 UTC 만료 시각이 복원됨을 확인하고 제외했다.

### 수행한 테스트 및 실증 검증 결과

| 검증 항목 | 실행 명령 / 방법 | 결과 |
|---|---|---|
| 전체 로컬 빌드·프로브·스모크·자동 테스트 | `powershell.exe -NoProfile -File .\Build-Local.ps1` (Windows 11 ARM64 호스트, MSVC `14.44.35207`, `.NET SDK 10.0.404`) | **성공 (exit 0)** — 경고 0, 오류 0, x86/x64 `InstantiateProbe` PASS, `HwpSaveHook.exe --smoke` PASS, 테스트 **568/568 PASS, 0 FAIL, 4 SKIP** |
| `.NET Framework 4.8` 서명 검증 호환성 | `net48` 어셈블리에서 `UpdateManifestVerifier.Verify`(`updates/latest.json` `v1.7.7`) 및 `SignedBuildCatalog.Verify`(`updates/verified-builds.json`) 직접 실행 | **성공** — `v1.7.7` 매니페스트 및 온라인 카탈로그 1건(`11.0.0.9172`) 정상 검증 |
| `[ISSUE-001]` 동시 카탈로그 갱신 경합 실증 | 격리 임시 폴더에서 `SignedBuildCatalog.Store` 동시 시나리오 및 `WriteCatalogRefreshAttempt` 선기록 후 `ShouldSkipCatalogRefresh` 판정 실측 | **재현 확인** — 첫 호출만 `True`, 두 번째 호출은 `False` 반환 및 5ms 후 `ShouldSkipCatalogRefresh == True` 확인 |
| `[ISSUE-002]` CLI 코드페이지 인코딩 손상 실증 | `chcp 949` 및 `chcp 437` 환경에서 `hwp-save-hook builds-verify --catalog updates\verified-builds.json > out.json` 실행 후 바이트 검사 | **재현 확인** — `CP949` 출력은 UTF-8 디코딩 실패(`0xC7` invalid byte), `CP437` 출력은 `"product": "?? 2020"` 손상 확인 |
| `[ISSUE-005]` CLI `self-test`/`inspect` 경로 설정 무시 실증 | 격리 `HWPSAVEHOOK_SETTINGS_DIR`에 `WriteSelectedPath`로 수동 경로 저장 후 `--hwp` 없이 `inspect` 및 `self-test` 실행 | **재현 확인** — 저장된 수동 경로를 무시하고 시스템의 `Office 2022\HOffice120\bin\hwp.exe`를 선택함 |
| `[ISSUE-006]` 격리 레지스트리 `status` 판정 확인 | `HWPSAVEHOOK_CLASSES_PREFIX` 유무별 `status` 및 `WindowsIntegration` 코드 경로 대조 | **확인 완료** |
| 작업 트리 무변경 확인 | `git status --short` | 제품 코드·설정·운영 데이터 변경 없음 (`PROJECT_AUDIT.md` 단일 파일만 갱신) |

- 자동 테스트 중 스킵된 4건은 본 PC에 설치되지 않은 한글 빌드(`2024 13.0.0.711`, `2024 13.0.0.4288` 2건, `2018 10.0.0.14945`) 실물 대조 항목이며, 본 PC에 실제 설치된 **한글 2022 `12.0.0.4645`** 실물 정적 검사 및 격리 `CLI associate` 테스트는 모두 실행되어 통과했다.

### 미확인 영역 및 한계
- 실제 한글 GUI 편집기 창을 띄워 사람이 조작하는 대화형 저장(`Ctrl+S`, `Alt+V`), 탐색기 다중 선택 Enter 실기 실행, COM 오토메이션 파일 접근 승인 팝업 응답은 비대화형 감사 제약 및 운영 환경 보호 원칙에 따라 수행하지 않았다.
- 본 PC에 설치되지 않은 한글 2018(`10.0.0.14945`), 한글 2020(`11.0.0.9172`), 한글 2024(`13.0.0.711`, `13.0.0.4288`) 및 2026년 출시 최신 한컴오피스 바이너리의 실기 ReJIT 동작은 코드·합성 PE 테스트·기존 실기 기록으로만 교차 확인했다.
- GitHub Actions 원격 러너에서의 Secret(`HWPSAVEHOOK_UPDATE_PRIVATE_KEY`) 기반 실제 서명·릴리스 푸시는 로컬 `update-sign`/`update-verify`/`builds-sign`/`builds-verify` 테스트와 워크플로 YAML 정적 검토로 대체했다.

---

## 4. Findings

### [ISSUE-001] 다중 문서 동시 열기(`--open`) 시 온라인 검증 목록 즉석 갱신(E-4) 경합으로 형제 프로세스가 갱신된 빌드를 미지원으로 오판함
- **위치**:
  - `private/save-hook/core/Execution/TransparentRunner.cs:119-128` (`TransparentRunner.RunAsync`)
  - `private/save-hook/core/Execution/TransparentRunner.cs:444-472` (`TransparentOperations.TryRefreshCatalogDefault`)
  - `private/save-hook/core/Update/SignedBuildCatalog.cs:156-165` (`SignedBuildCatalog.Store`)
  - (동일 패턴 GUI 경로) `private/save-hook/gui/MainWindow.Builds.cs:139-158` (`MainWindow.RefreshBuildCatalogAsync`)
- **심각도 및 우선순위**: **Medium / P1**
- **신뢰도**: **Confirmed**
- **문제 및 발생 조건**:
  - 온라인 검증 목록(`updates/verified-builds.json`)으로 지원되는 한글 빌드(예: 현재 등록된 한글 2020 교육기관용 `11.0.0.9172`, 또는 향후 무배포 추가되는 신규 한컴 업데이트 빌드) 환경에서 로컬 `verified-builds.json` 캐시가 아직 없거나 이전 목록인 상태로 사용자가 탐색기에서 문서 2개 이상을 선택해 동시에 열 때(`HwpSaveHook.exe --open` 다중 프로세스 동시 기동) 발생한다.
  - `TransparentRunner.RunAsync`는 잠금 없이 `ops.TryRefreshCatalog`를 호출하고 반환값 `changed == true`일 때만 `ops.ReplanAfterRefresh`를 호출한다(`TransparentRunner.cs:122-127`). 이때 동시 실행된 형제 프로세스들 사이에서 다음 두 경합 중 하나가 **항상** 발생한다:
    1. **쿨다운 타임스탬프 선기록 경합**: 첫 프로세스가 네트워크 다운로드 시작 전에 `SaveHookSettings.WriteCatalogRefreshAttempt(now)`(`TransparentRunner.cs:460`)를 먼저 기록하므로, 수 ms 뒤 진입한 나머지 프로세스들은 첫 프로세스의 다운로드·캐시 저장이 끝나기도 전에 `ShouldSkipCatalogRefresh`가 `true`가 되어 `changed = false`를 받고 즉시 빠져나간다.
    2. **`SignedBuildCatalog.Store` 중복 저장 `false` 반환 경합**: 두 프로세스가 동시에 `ShouldSkipCatalogRefresh`를 통과해 각각 다운로드하더라도, 먼저 완료한 프로세스가 `Store`로 캐시를 기록(`true`)하면 직후 완료한 프로세스는 `incoming.IssuedAt <= cached.IssuedAt`(`SignedBuildCatalog.cs:162`) 조건 때문에 `Store`에서 `false`를 반환받아 `changed = false`가 된다.
  - GUI의 `MainWindow.RefreshBuildCatalogAsync`(`MainWindow.Builds.cs:153`)도 `if (!changed || _busy || ...) return;`으로 구현되어 있어, `Window_Loaded`의 초기 `Scan()` 직후 다른 프로세스(`--open` 또는 CLI `builds-refresh`)가 먼저 같은 `issued_at`의 카탈로그를 저장했거나 갱신 완료 시점에 사용자가 다른 버튼 작업 중(`_busy == true`)이면 화면의 미지원 계획을 갱신하지 못한다.
- **실제 영향**:
  - 탐색기에서 여러 문서를 한꺼번에 열 때 첫 프로세스만 `catalog-hash-match`로 조용히 후킹 실행되고, 나머지 프로세스는 이미 온라인 검증 목록에 등록된 정상 빌드임에도 `ShouldAskNormalMode`에 진입하여 `"선택한 한글에는 지금 HWP 저장 고정을 적용할 수 없습니다... [예] 이 빌드에 실험 적용 / [아니요] 고정 없이 열기"` 경고 창을 띄운다.
  - 사용자가 당황해 `[아니요] 고정 없이 열기`를 누르면 `normal-mode-decision.txt`에 `open-normal`이 60초간 기록되고 해당 실행이 고정 없이 열리며, `[예]`를 누르면 불필요하게 `approved-builds.txt` 실험 승인 목록이 오염된다.
- **코드·테스트 근거**:
  - `TransparentRunner.cs:122-127`: `bool changed = await Task.Run(() => ops.TryRefreshCatalog(...)); if (changed) { plan = await Task.Run(() => ops.ReplanAfterRefresh(beforeRefresh)); }`
  - `TransparentRunner.cs:456-464`: 잠금 없이 `ShouldSkipCatalogRefresh` 검사 직후 `WriteCatalogRefreshAttempt(now)` 기록 후 `SignedBuildCatalog.Refresh` 호출.
  - 격리 환경 실증에서 동일 `updates/verified-builds.json`에 대한 연속 `SignedBuildCatalog.Store` 호출이 `Process1=True | Process2=False`를 반환하고, `WriteCatalogRefreshAttempt(now)` 직후 5ms 시점의 `ShouldSkipCatalogRefresh`가 `True`를 반환함을 확인했다. 기존 `TransparentRunnerTests.cs:210-246`은 단일 인스턴스 모의 호출만 검증하여 다중 프로세스 경합을 포착하지 못했다.
- **반증 검토 및 보호 장치**:
  - 아래쪽 `WithNormalModeLock`(`TransparentRunner.cs:136`)이 확인 대화상자 자체는 직렬화하지만, 그 안에서 읽는 캐시는 `normal-mode-decision.txt`뿐이고 `verified-builds.json`이나 `ReplanAfterRefresh`는 다시 확인하지 않는다. 따라서 프로세스 1이 확인 창 없이 곧바로 실행(`ShouldAskNormalMode == false`)해 `normal-mode-decision.txt`를 남기지 않으므로, 프로세스 2가 `WithNormalModeLock`에 진입할 때 확인 창을 막아 주는 보호 장치가 작동하지 않는다.
- **호출 관계 및 영향 범위**:
  - `App.RunTransparentAsync` → `TransparentRunner.RunAsync` → `TransparentOperations.TryRefreshCatalogDefault` → `SignedBuildCatalog.Refresh` → `SignedBuildCatalog.Store`.
  - `MainWindow.Window_Loaded` → `MainWindow.RefreshBuildCatalogAsync` → `SignedBuildCatalog.Refresh`.
- **권장 수정 방향**:
  1. `TransparentRunner.RunAsync`의 E-4 블록을 `WithNormalModeLock`(또는 별도 `Local\HwpSaveHook.CatalogRefresh` 뮤텍스) 안에서 직렬화하고, 잠금 획득 직후 먼저 `ops.ReplanAfterRefresh(plan)`(로컬 캐시 재조회)를 실행해 선행 프로세스가 이미 캐시를 채웠다면 네트워크 호출 없이 즉시 `Hooked = true` 계획으로 전환한다.
  2. `TryRefreshCatalog`가 `false`를 반환하더라도 초기 계획 생성 이후 `verified-builds.json` 캐시가 새로 생겼거나 `IssuedAt`이 달라졌다면 `ReplanAfterRefresh`를 수행한다.
  3. `MainWindow.RefreshBuildCatalogAsync`에서도 `changed` 값만 보지 않고 현재 `_plan`이 미후킹 상태이면서 `SignedBuildCatalog.LoadCachedBuilds()`에 현재 `_plan.ActualSha256`이 존재하면 계획을 재계산하도록 보강한다(`_busy`일 때는 `_planInputFingerprint` 무효화 또는 작업 종료 후 갱신).
- **회귀 테스트**:
  - 입력 조건: 미등록 호환 빌드 `Hwp.exe`(온라인 카탈로그에 등록된 SHA-256)와 빈 캐시 상태에서 2개 이상의 `TransparentRunner.RunAsync` 작업을 동시에 실행하되, 첫 작업의 `TryRefreshCatalog`가 200ms 지연 후 캐시를 기록하고 두 번째 작업은 쿨다운 또는 `Store() == false`를 만나도록 구성.
  - 기대 결과: 모든 동시 `RunAsync` 호출이 `ConfirmNormalMode` 대화상자를 **0회** 호출하고 전부 `catalog-hash-match`(`Hooked == true`) 계획으로 실행됨.

---

### [ISSUE-002] CLI(`hwp-save-hook`) 표준 출력 UTF-8 미설정으로 리다이렉션·파이프 JSON이 비UTF-8로 출력되거나 비한국어 코드페이지에서 한글이 `'?'`로 손상됨
- **위치**:
  - `private/save-hook/launcher/Program.cs:54-66`
  - `private/save-hook/launcher/LauncherCli.cs:37-62` (`LauncherCli.Run`)
  - `private/save-hook/launcher/InstallDiagnostics.cs:219-220` (`InstallDiagnostics.WriteJson`)
  - `private/save-hook/launcher/SelfTestCommand.cs:138-153` (`SelfTestCommand.EmitJson`)
- **심각도 및 우선순위**: **Medium / P1**
- **신뢰도**: **Confirmed**
- **문제 및 발생 조건**:
  - CLI의 모든 JSON 출력은 `InstallDiagnostics.WriteJson`을 통해 `JavaScriptEncoder.UnsafeRelaxedJsonEscaping` 옵션으로 직렬화되어 한글 문자열(`product`, `build`, `note`, `modeNote`, `associationNote`, `error`, 한글 경로 등)을 이스케이프하지 않고 `Console.WriteLine`으로 내보낸다.
  - 그러나 `Program.cs` 및 `LauncherCli.Run`에 `Console.OutputEncoding = new UTF8Encoding(false)` 설정이 없어, 파이프·파일 리다이렉션 시 .NET이 현재 Windows 콘솔 코드페이지(한국어 Windows `CP949`, 영문 Windows/GitHub Actions `CP437` 등)로 인코딩한다.
- **실제 영향**:
  - **표준 UTF-8 JSON 호환성 깨짐(`CP949`)**: 한국어 Windows에서 `hwp-save-hook status > status.json`, `list > list.json`, `builds-verify --catalog ... > out.json` 실행 시 파일이 CP949 바이트로 저장되어 RFC 8259(UTF-8 필수) 기반 파서(`System.Text.Json`, Python `json.loads`, `jq`, Node.js)에서 디코딩 오류로 파싱에 실패한다. 또한 CP949로 표현할 수 없는 유니코드 문자가 든 문서·폴더 경로가 `'?'`로 변조된다.
  - **영문 OS·CI 환경 한글 데이터 유실(`CP437`/`CP1252`)**: 영문 Windows 또는 GitHub Actions `windows-latest` 러너에서 CLI JSON 출력의 모든 한글이 `"product": "?? 2020"`처럼 `'?'`로 대체되어 복구 불가능하게 손실된다.
- **코드·테스트 근거**:
  - `InstallDiagnostics.cs:220`: `Console.WriteLine(node.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));`
  - 반면 `SelfTestCommand.cs:150`의 `--json-out` 파일 저장만 `new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)`를 명시하고, 바로 다음 줄 `InstallDiagnostics.WriteJson(node)`(라인 152)는 콘솔 기본 인코딩을 그대로 쓴다.
  - 현행 `v1.7.7` 바이너리 실증 결과:
    - `chcp 949` 리다이렉션 출력에 `UTF8Encoding(false, throwOnInvalidBytes: true)` 적용 시 `Unable to translate bytes [C7] at index 288 from specified code page to Unicode` 예외 발생 확인.
    - `chcp 437` 리다이렉션 출력에서 `"product": "?? 2020"` 치환 확인.
  - `CliTests.cs:30-35`는 `RedirectStandardOutput = true`에 `StandardOutputEncoding`을 지정하지 않고 ASCII 키만 검증해 이 문제를 놓쳤다.
- **반증 검토 및 보호 장치**:
  - 대화형 터미널 화면에 직접 출력할 때는 Windows 콘솔 유니코드 API(`WriteConsoleW`)가 쓰여 화면에는 한글이 보일 수 있으나, CLI의 핵심 용도인 스크립트 파이프라인·파일 리다이렉션(`GetFileType != FILE_TYPE_CHAR`)에서는 바이트 스트림 인코딩(`Console.OutputEncoding`)이 그대로 적용되어 보호 장치가 없다.
- **호출 관계 및 영향 범위**:
  - `Program.cs` → `LauncherCli.Run` 하위 전체 JSON/텍스트 출력 명령(`plan`, `launch`, `inspect`, `list`, `status`, `mode`, `compatible`, `verify`, `shortcut`, `associate`, `approve-build`, `revoke-build`, `self-test`, `builds-verify`, `builds-refresh`, `export-hwp`).
- **권장 수정 방향**:
  - CLI 진입점(`Program.cs` 최상단)에서 `var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false); Console.OutputEncoding = utf8NoBom;`을 설정하여(또는 `WriteJson`이 `Console.OpenStandardOutput()`에 BOM 없는 UTF-8 바이트를 직접 기록하여) 코드페이지와 무관하게 항상 유효한 UTF-8(BOM 없음) JSON을 출력하게 한다. `CliTests.cs`의 `ProcessStartInfo`에도 `StandardOutputEncoding = Encoding.UTF8`, `StandardErrorEncoding = Encoding.UTF8`을 명시한다.
- **회귀 테스트**:
  - 입력 조건: `cmd.exe /c "chcp 437 >nul & dotnet hwp-save-hook.dll builds-verify --catalog updates/verified-builds.json"`(또는 한글 경로에 대한 `verify`)의 표준 출력을 바이트 배열로 수집.
  - 기대 결과: BOM이 없고, `new UTF8Encoding(false, true)` 디코딩 및 `JsonNode.Parse`가 성공하며, `"product"` 값이 `"?? 2020"`이 아닌 `"한글 2020"`과 정확히 일치함.

---

### [ISSUE-003] 파일 연결 자동 복구(`RepairFileAssociation`)가 임시 폴더(`%TEMP%`) 실행 및 비한글 기본 앱(`OtherDefaultApp`) 상태를 차단하지 않음
- **위치**:
  - `private/save-hook/core/Platform/WindowsIntegration.cs:458-464` (`WindowsIntegration.NeedsAssociationRepair`)
  - `private/save-hook/core/Platform/WindowsIntegration.cs:479-496` (`WindowsIntegration.RepairFileAssociation`, `RepairAssociationCommands`)
  - `private/save-hook/core/Platform/WindowsIntegration.cs:510-544` (`ShouldRejectAssociationForNonHangulDefault`, `EnableAssociationCore`)
  - `private/save-hook/gui/MainWindow.Update.cs:141-189` (`MainWindow.RefreshIntegrationStatus`, `RefreshIntegrationControls`)
  - `private/save-hook/core/Execution/TransparentRunner.cs:290-301` (`TransparentRunner.RepairAssociation`)
- **심각도 및 우선순위**: **Medium / P1**
- **신뢰도**: **Confirmed**
- **문제 및 발생 조건**:
  - `RepairFileAssociation`은 GUI 시작(`new MainWindow()`), 창 활성화(`Activated`), 투명 실행(`--open`) 때마다 사용자 조작 없이 자동 호출된다.
  - 수동 연동 켜기(`AssocChanged` → `ConfirmTemporaryLaunch` + `EnableFileAssociation`)에는 (1) 임시 폴더 실행 경고·확인(`IsTemporaryInstallPath`)과 (2) `.hwp` 기본 앱이 비한글일 때 부분 래핑을 거부하는 정책(`ShouldRejectAssociationForNonHangulDefault`)이 모두 적용되어 있다.
  - 그러나 `NeedsAssociationRepair`와 `RepairFileAssociation`은 `IsFileAssociationOptedIn(settingsDirectory)`(`assoc-backup.txt` 존재) 확인 후 `GetFileAssociationStatus(launcherExePath) == IntegrationStatus.PointsElsewhere`만 제외하고 `RepairAssociationCommands` → `EnableAssociationCore(..., repairTargets: targets)`를 호출한다. `EnableAssociationCore` 역시 `repairTargets is not null` 분기(`WindowsIntegration.cs:523-526`)에서 `ShouldRejectAssociationForNonHangulDefault` 검사를 건너뛴다.
- **실제 영향**:
  1. **임시 폴더(`%TEMP%`) 경로로의 무확인 연결 탈취**: 기존에 더블클릭 연동을 켜 둔(`assoc-backup.txt` 존재) PC에서 한컴 업데이트나 추가 한글 설치로 `.hwp` 등 한글 ProgId의 래핑이 풀려 `GetFileAssociationStatus`가 `Disabled`가 된 상태일 때, 사용자가 새 릴리스 ZIP을 탐색기 미리보기(`%TEMP%\Temp1_...\HwpSaveHook.exe`)에서 열기만 해도 `MainWindow` 생성자가 확인 창 없이 `HKCU\Software\Classes`의 한글 문서 열기 명령을 `%TEMP%` 아래 실행 파일로 덮어쓴다. ZIP 창을 닫아 임시 폴더가 삭제되면 탐색기 한글 문서 더블클릭이 실패한다.
  2. **비한글 기본 앱 환경의 부분 래핑 및 모순된 상태 문구**: 연동을 켜 둔 뒤 사용자가 Windows `.hwp` 기본 앱을 비한글 앱으로 바꾼 상태(`GetFileAssociationStatus == OtherDefaultApp`)에서 감싸지지 않은 한글 ProgId(`.hwpx` 등)가 있으면 자동 복구가 이를 부분 래핑하고 `repaired = true`를 반환한다. 그 결과 `MainWindow.Update.cs:185-188`이 `ActivityStatus`에 `"한컴 업데이트 등으로 풀려 있던 문서 더블클릭 연동을 다시 연결했습니다."`를 띄우는 동시에 `AssocStatus`에는 `"켜 두었지만 지금은 동작하지 않습니다..."` 경고를 표시한다.
- **코드·테스트 근거**:
  - `WindowsIntegration.cs:482-484`:
    `if (!IsFileAssociationOptedIn(settingsDirectory) || GetFileAssociationStatus(launcherExePath) == IntegrationStatus.PointsElsewhere) return false;`
  - `WindowsIntegration.cs:510-512` 주석은 `".hwp 기본 앱이 한글이 아닌 다른 앱으로 매핑돼 있으면 부분 래핑(.hwpx 등)을 막고 연동을 거부한다"`고 명시하지만 라인 523 `if (repairTargets is not null)` 분기가 라인 533 검사를 우회한다.
  - `IntegrationTests.cs:171-209`는 `RepairAssociationCommands`의 개별 ProgId 복구만 시험하고 `%TEMP%` 런처 경로 및 `OtherDefaultApp` 상태에서의 `RepairFileAssociation` 차단 여부는 시험하지 않았다.
- **반증 검토 및 보호 장치**:
  - 기존 고정 폴더의 래핑이 온전히 유지된 상태라면 `%TEMP%` 런처에서 `GetFileAssociationStatus`가 `PointsElsewhere`를 반환해 복구가 막히지만, 자동 복구가 본래 겨냥하는 **한컴 업데이트 직후(`.hwp` ProgId가 `Hwp.exe`로 초기화된 상태, 즉 `Disabled`)**에는 `PointsElsewhere`가 아니므로 보호되지 않는다.
- **호출 관계 및 영향 범위**:
  - `MainWindow..ctor` / `MainWindow.Activated` → `RefreshIntegrationStatus` → `WindowsIntegration.RepairFileAssociation`.
  - `TransparentRunner.RunAsync` → `TransparentRunner.RepairAssociation` → `WindowsIntegration.RepairFileAssociation`.
- **권장 수정 방향**:
  - `NeedsAssociationRepair`와 `RepairFileAssociation`에서 (1) `IsTemporaryInstallPath(launcherExePath)`이면 자동 복구를 수행하지 않고 즉시 `false`를 반환하며, (2) `GetFileAssociationStatus(launcherExePath) is IntegrationStatus.PointsElsewhere or IntegrationStatus.OtherDefaultApp`일 때도 `false`를 반환하도록 차단 조건을 보강한다.
- **회귀 테스트**:
  - 입력 조건: (1) `assoc-backup.txt`가 존재하고 미래핑 한글 ProgId가 있을 때 `%TEMP%\sub\HwpSaveHook.exe` 경로로 `NeedsAssociationRepair`/`RepairFileAssociation` 호출, (2) `.hwp` 기본 ProgId가 비한글 앱(`OtherDefaultApp`)이고 `.hwpx` 한글 ProgId가 미래핑인 상태에서 호출.
  - 기대 결과: 두 경우 모두 `false`를 반환하고 레지스트리 열기 명령이 변경되지 않음.

---

### [ISSUE-004] GUI 설치본 드롭다운(`InstallationChoices`) 전환 실패 시 숨겨진 `HwpPath` 불일치로 `[한글 열기]` 버튼이 안내 없이 잠김
- **위치**:
  - `private/save-hook/gui/MainWindow.Scan.cs:52-65` (`InstallationChoices_SelectionChanged`, `InstallationChoices_DropDownClosed`)
  - `private/save-hook/gui/MainWindow.Scan.cs:93-121` (`SelectPath`)
  - `private/save-hook/gui/MainWindow.xaml.cs:192, 220-233` (`UpdateButtons`, `RefreshPathEditor`)
  - `private/save-hook/gui/MainWindow.xaml:136-153` (`PathEditor`, `HwpPath`, `PathHint`)
- **심각도 및 우선순위**: **Low / P2**
- **신뢰도**: **Confirmed**
- **문제 및 발생 조건**:
  - 2개 이상의 한글이 탐지되어 `InstallationChoices` 콤보박스가 노출된 상태(기본 `_pathEditorOpen == false`, `PathEditor.Visibility == Collapsed`)에서 설치본 `A`(`_plan.HwpPath == A`)가 선택되어 있을 때, 사용자가 드롭다운에서 다른 설치본 `B`를 선택하면 `InstallationChoices_SelectionChanged`(라인 55)가 `SelectPath(B)` 실행 전에 `HwpPath.Text = B`를 먼저 대입한다.
  - 이어진 `SelectPath(B)`에서 `InspectWithTimeoutAsync`(8초)가 `TimeoutException`이나 `IOException`/`UnauthorizedAccessException`으로 실패하면 `RunOperation`이 예외만 처리하고 종료하므로 `_plan`은 `A`로 남는 반면 `HwpPath.Text`와 `InstallationChoices.SelectedItem`은 `B`로 남는다. 또한 `B`가 그사이 삭제되어 `matches.Count == 0`으로 분기한 경우에도 라인 107이 `HwpPath.Text`만 `A`로 되돌리고 `InstallationChoices.SelectedItem`은 `B`로 남긴다.
- **실제 영향**:
  - `LauncherWindowController.ShouldEnableLaunch`(`LauncherWindowController.cs:44-46`)는 `string.Equals(currentPathText, plan.HwpPath, OrdinalIgnoreCase)`를 검사하므로, 유효한 기존 계획 `_plan`(`A`)이 있음에도 숨겨진 `HwpPath.Text`(`B`)와의 불일치 때문에 `[한글 열기]` 버튼이 잠긴다.
  - 이때 잠금 이유를 안내하는 `PathHint`는 접혀 있는 `PathEditor` 내부에 배치되어 있어(`MainWindow.xaml:136, 150`) 화면에 표시되지 않으며, 드롭다운에는 `B`가, 하단 빌드 상태(`BuildStatus`)에는 `A`가 표시되는 UI 불일치가 발생한다.
- **코드·테스트 근거**:
  - `MainWindow.Scan.cs:53-57`: `HwpPath.Text = path; if (InstallationChoices.IsDropDownOpen) return; await SelectPath(path);`
  - `MainWindow.xaml.cs:223-231`: `PathEditor.Visibility`가 `Collapsed`일 때 자식인 `PathHint.Visibility = Visible`은 렌더링되지 않는다. `UxFlowTests.cs:75-83`은 `NeedsPathConfirmation`과 `ShouldEnableLaunch`의 논리 일치만 검증하고 `PathEditor` 접힘 상태의 드롭다운 실패 복구는 검증하지 않았다.
- **반증 검토 및 보호 장치**:
  - 사용자가 `[바꾸기]`를 두 번 눌러 접거나 `[새로 고침]`을 누르면 복구할 수 있으므로 영구 장애는 아니나(`Low`), 기본 접힘 화면에서는 `[바꾸기]` 안에 미반영 텍스트가 있다는 사실 자체가 보이지 않는다.
- **호출 관계 및 영향 범위**:
  - `InstallationChoices` (`SelectionChanged` / `DropDownClosed`) → `SelectPath` → `RunOperation` → `UpdateButtons` / `RefreshPathEditor`.
- **권장 수정 방향**:
  - 경로 편집 창이 접혀 있을 때(`!_pathEditorOpen`)는 드롭다운 탐색 중 `HwpPath.Text`를 미리 바꾸지 않거나, `SelectPath`가 새 `_plan`을 확정하지 못하고 종료(예외 또는 `plan is null`에서 기존 `_plan` 유지)될 때 `finally`에서 `HwpPath.Text`와 `InstallationChoices.SelectedItem`을 현재 `_plan?.HwpPath`로 동기화한다.
- **회귀 테스트**:
  - 입력 조건: 기존 유효 계획 `A`가 설정된 상태에서 후보 `B` 선택 시 경로 검사가 실패(시간 초과/파일 없음)하는 시나리오.
  - 기대 결과: 실패 안내 문구가 표시된 뒤에도 선택 표시(`SelectedItem`), `HwpPath.Text`, `_plan.HwpPath`가 모두 기존 `A`로 일치하고 `[한글 열기]` 버튼이 활성 상태를 유지함.

---

### [ISSUE-005] CLI `self-test`(및 `inspect`)가 `--hwp` 생략 시 저장된 사용자 한글 경로 설정(`hwp-path-preference.txt`)을 무시함
- **위치**:
  - `private/save-hook/launcher/SelfTestCommand.cs:58-66` (`SelfTestCommand.Run`)
  - `private/save-hook/launcher/InstallDiagnostics.cs:124-129` (`InstallDiagnostics.Inspect`)
  - `private/save-hook/core/Discovery/HwpInstallations.cs:67-80, 130-154` (`FindPreferred` vs `ResolveLaunchPath`)
- **심각도 및 우선순위**: **Low / P2**
- **신뢰도**: **Confirmed**
- **문제 및 발생 조건**:
  - `SelfTestCommand`는 GUI `[저장 자가 진단…]`에 대응하는 CLI 명령(`docs/BUILD.md:118-128`, `SelfTestCommand.cs:13`)으로, 같은 설정 디렉터리(`HWPSAVEHOOK_SETTINGS_DIR` 또는 `%LOCALAPPDATA%\HwpSaveHook`)에서 `compatible-mode.txt`, `approved-builds.txt`, `verified-builds.json`을 읽는다.
  - 그러나 `--hwp` 옵션이 생략됐을 때 `SaveHookSettings.ReadPathPreference(settings)`/`HwpInstallations.ResolveLaunchPath` 대신 `HwpInstallations.FindPreferred(null, token, settings, profiler)`를 호출하여 사용자가 GUI에서 지정해 저장한 경로(`hwp-path-preference.txt`의 `manual:<경로>`)를 무시하고 전체 자동 탐지(`Discover` → `ChoosePreferred`)를 수행한다.
- **실제 영향**:
  - 한글이 2개 이상 설치된 PC에서 사용자가 런처에 특정 한글(예: 한글 2024 또는 2020)을 지정해 두고 `hwp-save-hook self-test --file sample.hwp`를 실행하면, 실제 런처·더블클릭이 실행하는 한글이 아닌 다른 설치본(예: 내장 검증 우선순위가 높은 한글 2022)으로 자가 진단을 수행해 결과를 오판할 수 있다.
  - 또한 지정해 둔 한글 실행 파일이 이동·삭제된 상태나 `hwp-path-preference.txt`가 손상된 상태에서도 GUI/`--open`의 fail-closed 차단 규칙(`docs/BUILD.md:67`)과 달리 다른 설치본으로 조용히 폴백한다.
- **코드·테스트 근거**:
  - `SelfTestCommand.cs:62`: `string? path = HwpInstallations.FindPreferred(hwp, token, settings, profiler);`
  - 격리 `HWPSAVEHOOK_SETTINGS_DIR`에 `SaveHookSettings.WriteSelectedPath(customHwp, settings)`를 기록한 뒤 `--hwp` 없이 `hwp-save-hook self-test`와 `inspect`를 실행한 결과, 두 명령 모두 저장된 `customHwp` 대신 시스템에 설치된 `C:\Program Files (x86)\HNC\Office 2022\HOffice120\bin\hwp.exe`를 선택함을 실증 확인했다.
- **반증 검토 및 보호 장치**:
  - `plan`과 `launch`에 대해서는 `docs/BUILD.md:92`에 `"--hwp가 없으면 CLI의 자동 탐지를 사용합니다"`라고 명시되어 있으나, `self-test`는 `"GUI 설정과 같은 명령"` 표(`docs/BUILD.md:118-128`)에 속하며 다른 설정 파일은 모두 읽으면서 경로 설정만 읽지 않는 비일관성이 있다. 사용자가 `--hwp`를 항상 명시하면 우회 가능하다(`Low`).
- **호출 관계 및 영향 범위**:
  - `LauncherCli.Run("self-test")` → `SelfTestCommand.Run` → `HwpInstallations.FindPreferred`.
  - (`inspect`도 동일하게 `FindPreferred`를 사용하므로 문서에 명시하거나 경로 선택 규칙을 맞출 필요가 있음.)
- **권장 수정 방향**:
  - `SelfTestCommand.Run`에서 `hwp is null`일 때 `SaveHookSettings.ReadPathPreference(settings)`(또는 `HwpInstallations.ResolveLaunchPath`)를 우선 확인하여, 수동 지정 경로가 있으면 그 경로를 검증해 사용하고(누락·손상 시 종료 코드 5 실패, 미선택 다중 설치본이면 `--hwp` 지정 안내), 수동 지정이 없을 때만 자동 선택을 수행하도록 정합화한다.
- **회귀 테스트**:
  - 입력 조건: 격리 `HWPSAVEHOOK_SETTINGS_DIR`에 유효한 수동 경로 `A`와 누락된 수동 경로 `B`를 각각 저장한 상태에서 `--hwp` 없이 `self-test` 실행.
  - 기대 결과: `A`가 저장된 경우 시스템의 다른 설치본 대신 `A`를 대상으로 계획·진단하고, `B`가 저장된 경우 자동 폴백 없이 실패(종료 코드 5)를 반환함.

---

### [ISSUE-006] 레지스트리 격리(`HWPSAVEHOOK_CLASSES_PREFIX`) 시 `IsHangulProgId`·`GetFileAssociationStatus`의 접두사 미전달로 `status`와 `associate` 판정이 불일치함
- **위치**:
  - `private/save-hook/core/Platform/WindowsIntegration.cs:292-314` (`FindHangulProgIds`, `IsHangulProgId`)
  - `private/save-hook/core/Platform/WindowsIntegration.cs:418-439` (`GetFileAssociationStatus`)
  - `private/save-hook/core/Platform/WindowsIntegration.cs:533, 667` (`EnableAssociationCore`, `DisableAssociationCore`)
  - `private/save-hook/launcher/SettingsCommands.cs:218, 404-410` (`Status`, `Associate`)
- **심각도 및 우선순위**: **Low / P3**
- **신뢰도**: **Confirmed**
- **문제 및 발생 조건**:
  - `WindowsIntegration.IsHangulProgId(string progId, string classesPrefix = DefaultClassesPrefix)`(라인 307)는 격리 레지스트리 접두사를 받을 수 있도록 설계되어 있으나, 실제로 이를 호출하는 `FindHangulProgIds()`(라인 300), `GetFileAssociationStatus`(라인 434), `EnableAssociationCore`(라인 533), `DisableAssociationCore`(라인 667) 어디에서도 `classesSubKeyPrefix`를 넘기지 않는다.
  - 특히 `GetFileAssociationStatus`(라인 434)는 `if (customProgId is null && classesSubKeyPrefix is null && mapped && !IsHangulProgId(progId)) return IntegrationStatus.OtherDefaultApp;`으로 작성되어 `classesSubKeyPrefix`가 지정되면 `OtherDefaultApp` 판정을 생략하고 `Disabled`를 반환하는 반면, `EnableAssociationCore`(라인 533)는 `classesSubKeyPrefix`가 지정되어 있어도 비한글 기본 앱이면 `InvalidOperationException`을 던진다.
- **실제 영향**:
  - `.hwp` 기본 앱이 한글이 아닌 PC에서 `HWPSAVEHOOK_SETTINGS_DIR`와 `HWPSAVEHOOK_CLASSES_PREFIX`를 설정하고 `hwp-save-hook status`를 호출하면 `"association": "disabled"`로 출력되나, 이어서 `hwp-save-hook associate on`을 실행하면 비한글 기본 앱 사유로 실패(종료 코드 5)하여 상태 조회와 실행 명령의 결과가 모순된다.
  - 또한 격리 레지스트리 하위(`HKCU\<prefix>\<ProgId>\shell\open\command`)에만 명령이 존재하는 테스트 시나리오에서 `FindHangulProgIds` 및 `DisableFileAssociation`의 누락 백업 정리 루프(라인 667)가 격리 키가 아닌 실제 `HKCU\Software\Classes`를 조회한다.
- **코드·테스트 근거**:
  - `WindowsIntegration.cs:307`: `internal static bool IsHangulProgId(string progId, string classesPrefix = DefaultClassesPrefix)` — `classesPrefix` 인자를 받는 호출자가 저장소 전체에 0곳임을 CodeGraph 및 전문 검색으로 확인했다.
  - `CliTests.cs:393-397`에서 비한글 기본 앱 PC일 때 `assocOn.Code == 5`로 스킵 처리되는 바로 그 경로에서 `status`는 `disabled`를 반환한다.
- **반증 검토 및 보호 장치**:
  - `HWPSAVEHOOK_CLASSES_PREFIX`는 일반 사용자 GUI 경로가 아니라 CLI 테스트·자동화 격리 전용 환경변수(`docs/BUILD.md:141`)이며, 실제 사용자 레지스트리(`Software\Classes`)를 오염시키지는 않으므로 영향 범위는 제한적이다(`Low`).
- **호출 관계 및 영향 범위**:
  - `SettingsCommands.Status` / `SettingsCommands.Associate` → `WindowsIntegration.{GetFileAssociationStatus, EnableFileAssociation, DisableFileAssociation}`.
- **권장 수정 방향**:
  - `FindHangulProgIds(string classesPrefix = DefaultClassesPrefix)` 오버로드를 두고 `EnableAssociationCore`, `DisableAssociationCore`, `GetFileAssociationStatus`가 모두 `prefix`를 `IsHangulProgId(progId, prefix)`에 일관되게 전달하며, `GetFileAssociationStatus`에서도 `customProgId is null && mapped && !IsHangulProgId(progId, prefix)`일 때 `OtherDefaultApp`을 반환하도록 통일한다.
- **회귀 테스트**:
  - 입력 조건: 격리 `classesPrefix` 아래에만 한글 래퍼 명령이 등록된 ProgId에 대한 `IsHangulProgIds`/`DisableFileAssociation` 호출 및 비한글 `.hwp` 기본 앱 상태에서의 격리 `status` 조회.
  - 기대 결과: 격리 접두사 기준으로 ProgId 소유권과 `other-default-app` 상태가 `status`와 `associate` 양쪽에서 동일하게 판정됨.

---

## 5. Potential Functional Gaps

### 확인된 기능 공백 (Confirmed)
1. **자가 진단 중 작업 취소(GUI `[작업 취소]` / CLI `Ctrl+C`) 시 열린 한글 안내 및 출력 계약 부재**
   - 근거: `MainWindow.Builds.cs:181-202`, `MainWindow.xaml.cs:148-151`, `SelfTestCommand.cs:86-92`, `SaveSelfTest.cs:248-252`.
   - GUI에서 자가 진단으로 `Hwp.exe`가 임시 사본(`%LOCALAPPDATA%\HwpSaveHook\self-test\<guid>\save-self-test.hwp`)을 연 상태에서 `[작업 취소]`를 누르면 한글 창은 열린 채로 남는데 상태 문구는 `"작업을 취소했습니다."`만 표시된다(`HwpxExport`의 종료 확인 안내와 대조적). 사용자가 열린 창이 임시 진단 사본임을 모르고 편집하거나 닫지 않은 채 재실행을 시도할 수 있다. 또한 CLI `self-test`는 `ExportCommand`와 달리 `Console.CancelKeyPress`를 처리하지 않아 `Ctrl+C` 시 `--json-out` 및 stdout JSON 출력 없이 종료된다.
2. **CLI `inspect`·`list`의 64비트 관리 빌드 `reason` 판정과 배포 GUI `[빌드 정보 복사]` 간 불일치**
   - 근거: `InstallDiagnostics.cs:57, 87, 202` vs `MainWindow.Builds.cs:257`.
   - `InstallDiagnostics`는 `SaveHookLauncher.HasX64Profiler()`를 인자 없이 호출해 CLI 빌드 출력 폴더(`launcher/bin/...`, 프로파일러 미포함)에서 `profiler\x64\HwpSaveHookProfiler.dll` 존재 여부를 검사하므로 항상 `false`가 된다(`inspect`는 `--profiler` 옵션도 받지 않음). 그 결과 64비트 관리 `Hwp.exe`를 검사하면 배포 GUI `[빌드 정보 복사]`는 `reason: compatible-needs-opt-in`을 출력하는 반면 CLI `inspect`/`list`는 `"compatible": true`이면서도 `"reason": "unsupported-architecture"`를 출력한다.
3. **`MainWindow` 초기 로드 시 상태 문구(`ActivityStatus.Text`) 덮어쓰기 경합**
   - 근거: `MainWindow.xaml.cs:100-110`, `MainWindow.Builds.cs:126`, `MainWindow.Update.cs:60-64, 74`.
   - `Window_Loaded`에서 `UpdateInstaller.ConsumeResult`로 일회성 업데이트 결과 파일(성공·롤백·복구 필요 안내)을 읽어 소비·삭제한 직후 지난 실행의 HWPX 변환 감지 경고(`ShowConversionAlertsAsync`)가 함께 존재하면 `ActivityStatus.Text`가 변환 경고와 빌드 변경 안내만으로 덮어써져 업데이트 결과 문구가 유실된다. 또한 시작 시 백그라운드 `CheckForUpdate(userInitiated: false)`가 느린 네트워크에서 최대 30초 대기하는 동안 사용자가 빠른 작업(`[저장 파일 형식 확인]` 등)을 마쳐 `_busy`가 다시 `false`가 되면, 뒤늦게 완료된 자동 업데이트 확인이 새 버전 또는 매니페스트 만료 문구로 직전 사용자 작업 결과를 덮어쓸 수 있다.
4. **열려 있는 `.hwp` 검사 시 `STG_E_LOCKVIOLATION` 미분류 및 구버전 Python에서의 `tools/inspect_format.py` 예외 처리**
   - 근거: `SavedFileInspector.cs:82-87`, `tools/inspect_format.py:21, 33, 58, 60`.
   - `SavedFileInspector.InspectCompoundFile`은 `STG_E_SHAREVIOLATION`(`0x80030020`)만 `"문서가 열려 있습니다..."`로 안내하고 `STG_E_LOCKVIOLATION`(`0x80030021`)은 일반 `"복합 문서 컨테이너를 열 수 없습니다."`로 처리한다. 보조 스크립트 `tools/inspect_format.py`는 (a) 손상된 CFB/ZIP 매직 파일에서 `cfb_candidate`/`zip_candidate`(종료 코드 6) 대신 `error`(종료 코드 5)로 빠지고, (b) `sys.stdout.reconfigure(encoding='utf-8')`가 없어 UTF-8 기본 모드가 도입된 Python 3.15 미만 Windows 환경(`PYTHONUTF8` 미설정, `cp949`)에서는 비CP949 유니코드 경로 출력 시 `UnicodeEncodeError`가 발생할 수 있다.

### 가능성 높은 기능 공백 (Likely)
1. **다중 한글 설치 환경에서 HWPX → HWP 변환 시 실제 실행될 COM 오토메이션 서버 사전 안내 부재**
   - 근거: `HwpxExport.cs:415`, `MainWindow.Documents.cs:77-96`, `README.md:56`.
   - `HwpxExport`는 Windows에 전역 등록된 `HWPFrame.HwpObject` COM 서버를 호출하므로 런처에서 선택한 한글과 다른 버전의 한글이 변환을 수행할 수 있다. 현재 성공 후에는 오토메이션 버전을 표시하고 `CLI list`에서도 `automation` 경로를 보여 주지만, GUI에서 변환을 시작하기 전이나 실패 시 어느 경로의 COM 서버가 등록되어 있는지(`HwpInstallations.GetAutomationServers()`) 안내하지 않는다.
2. **`MAX_PATH`(260자) 이상 깊은 폴더에 런처를 압축 해제한 경우의 모듈 경로 판별 한계**
   - 근거: `HangulProcesses.cs:147, 334, 392` (`ModuleEntry32.ExePath`, `SizeConst = 260`).
   - Win32 `CreateToolhelp32Snapshot`/`MODULEENTRY32W` API 자체의 `szExePath[260]` 길이 제한과 CLR v4 네이티브 프로파일러 로더 특성상, 런처 폴더 경로가 지나치게 길어 `HwpSaveHookProfiler.dll` 전체 경로가 260자를 넘으면 프로파일러 로드가 실패하거나 `ExePath`가 잘려 `MatchesExpectedProfiler`가 `Unknown`으로 판정할 가능성이 높다(임시 폴더 경고 `IsTemporaryInstallPath`는 있으나 긴 설치 경로 경고는 없음).

### 검증 필요 가설 (Speculative — 확인된 결함과 분리)
1. **한글 2020 교육기관용(`11.0.0.9172`)의 미검증 저장 경로 및 내장 `Verified` 승격 가능 여부**
   - 현재 사용자 제보(#3)를 바탕으로 온라인 검증 목록에 등록되어 기존 HWP `Ctrl+S` 및 자가 진단 통과는 확인됐으나, 새 문서 첫 저장·복합 서식(표/그림)·기존 HWPX `Ctrl+S`·`Alt+V` 형식 선택·COM 내보내기 및 x86 PE 아키텍처의 유지보수자 직접 실기 확인(`docs/PR-ISSUE-FOLLOWUP-2026-12-16.md` F-02~F-04)이 남아 있다.
2. **자가 진단(`SaveSelfTest`)에서 문서 열기 단계의 조기 JIT 컴파일에 따른 `compiled` 판정 약화 가능성**
   - 한글 2022·2024 정적 분석에서는 `ConvertToHwpxPath`가 저장 실행(`DoSaveDocument`/`DoSaveActiveDocument`)에서만 호출되어 `compiled`가 곧 저장 경로 도달을 뜻하지만, 향후 다른 빌드에서 문서를 여는 중에 해당 메서드가 선행 호출될 수 있는지는 추가 실기 관찰(`F-08`)이 필요하다.
3. **2026년 출시 최신 한컴오피스 및 차세대 빌드 구조 호환성**
   - 연도 표기 없는 최신 한컴오피스 설치본이 기존 `.NET Framework 4.x` x86 구조를 유지하는지, 혹은 64비트 관리 코드·`.NET` apphost(`Hwp.dll`)·네이티브 구조로 전환되었는지 실물 바이너리 확보 후 확인이 필요하다.

---

## 6. Documentation Mismatches

현행 코드(`v1.7.7`, `a0cc740`)와 저장소 문서를 대조한 결과 다음 4건의 문서 불일치가 확인되었다.

1. **`docs/superpowers/specs/2026-11-26-hwp-save-hook-design.md` (`README.md:161`에서 "시스템 설계 및 동작 원리"로 직접 링크됨)**
   - **불일치 내용**:
     - 라인 3, 10: 지원·실험 범위를 내장 x86 3개 빌드(`2018`, `2022`, `2024`)와 x86 실험 빌드로만 기술하고 있어, 현재 운영 중인 서명된 온라인 검증 목록(`updates/verified-builds.json`, 한글 2020 `11.0.0.9172`)과 조건부 x64 프로파일러(`profiler\x64\HwpSaveHookProfiler.dll`) 구성을 반영하지 못함.
     - 라인 21: `"3. ON이면 x86 프로파일러 경로와 CLSID를 자식 한글 프로세스에 전달합니다."`라고만 적혀 있으나, 실제 `SaveHookLauncher.BuildProfilerEnvironment`(`SaveHookLauncher.cs:233-260`)는 `COR_PROFILER_PATH_32`와(존재 시) `COR_PROFILER_PATH_64`를 함께 설정하고 64비트 대상일 때는 기본 `COR_PROFILER_PATH`도 x64 DLL로 지정함.
     - 라인 22: 프로파일러가 `HwpFrame` 또는 `HwpEditorFrame`만 찾고 `compatible` 모드에서 토큰만 대조한다고 기술되어 있으나, 실제 코드(`HwpBuildInspector.cs:641-663`, `HwpSaveHookProfiler.cpp:515-558`)는 `Hwp` 네임스페이스 최상위 타입 전체 폴백 스캔(`targetFoundByScan`)과 `HWP_SAVEHOOK_TARGET_MVID` 모듈 MVID 대조까지 수행함.

2. **`docs/superpowers/specs/2026-11-26-hwp-save-hook-rejit-handoff.md` (`README.md:164` 및 `private/save-hook/README.md:9`에서 링크됨)**
   - **불일치 내용**:
     - 라인 37: 한글 2024 `13.0.0.4288`에 대해 `"시험하지 않은 것: 새 문서의 첫 저장, 표·그림이 있는 서식 문서"`로 남아 있어, 2026-12-17 재시험 결과를 반영한 `README.md:68` 및 `docs/VERSION-COMPATIBILITY.md:168-182`와 상충함.
     - 라인 7, 50, 54: 현재 CLI에 존재하지 않는 옛 명령어 `check-save`(`expected-output`, 현행 명령어는 `verify`)와 초기 빌드 수치(`실행 파일 40,448바이트`, `런처 테스트 24개`)가 현행 안내와의 구분 표시 없이 적혀 있음.

3. **`docs/UX-REVIEW.md` (`README.md:163`, `docs/BUILD.md:68`에서 링크됨)**
   - **불일치 내용**:
     - 라인 54(§2.3 화면 구성)에는 `[저장 자가 진단…]`, `[빌드 정보 복사]`, 시작 메뉴 항목이 반영되어 있는 반면, 바로 아래 라인 59-70(§2.4 `UI와 CLI 연결` 표)에는 `self-test`, `approve-build`/`revoke-build`, `builds-refresh`, `shortcut --start-menu` 대응 관계가 누락되어 있음.

4. **`docs/BUILD.md`의 CLI `self-test` 경로 선택 설명 공백**
   - **불일치 내용**:
     - `docs/BUILD.md:92`는 `plan`과 `launch`에 대해서만 `--hwp` 생략 시 GUI 저장 경로 대신 CLI 자동 탐지를 쓴다고 명시하고, 라인 116-129(`GUI 설정과 같은 명령` 표)에서는 같은 설정 파일을 공유한다고 설명하면서 `self-test`(라인 128)를 포함하고 있으나, 실제로는 `self-test`도 `--hwp` 생략 시 `hwp-path-preference.txt`를 무시함([ISSUE-005] 참조).

---

## 7. Recommended Fix Plan

제품 안정성과 영향도를 기준으로 다음과 같은 3단계 수정 순서(의존 순서 반영)를 권장한다.

### 1단계: 즉시 수정 (P1 — 동시성·데이터/출력 무결성·연결 보호)
1. **CLI 표준 출력 UTF-8 고정 (`[ISSUE-002]`, 난이도: 하)**
   - `private/save-hook/launcher/Program.cs` 진입 시 `Console.OutputEncoding = new UTF8Encoding(false)`(필요 시 `Console.Error` 포함)를 설정하고 `CliTests.cs`의 프로세스 실행 헬퍼가 UTF-8로 표준 출력을 읽어 한글 원문 보존 여부를 검증하게 한다. 다른 CLI 테스트의 기반이 되므로 가장 먼저 적용한다.
2. **파일 연결 자동 복구 가드 보강 (`[ISSUE-003]`, 난이도: 하)**
   - `WindowsIntegration.NeedsAssociationRepair` 및 `RepairFileAssociation` 초입에서 `IsTemporaryInstallPath(launcherExePath)`와 `GetFileAssociationStatus(launcherExePath) is IntegrationStatus.PointsElsewhere or IntegrationStatus.OtherDefaultApp`을 차단한다.
3. **온라인 검증 목록 즉석 갱신 직렬화 및 캐시 재계획 보강 (`[ISSUE-001]`, 난이도: 중)**
   - `TransparentRunner.RunAsync`의 E-4 온라인 카탈로그 갱신·재계획을 `WithNormalModeLock`(또는 전용 카탈로그 잠금) 내부로 통합하여, 잠금 획득 직후 로컬 캐시 재계획(`ReplanAfterRefresh`)으로 선행 프로세스 갱신 여부를 먼저 확인한 뒤 미해결일 때만 갱신을 시도하도록 고친다. `MainWindow.RefreshBuildCatalogAsync`도 `changed` 플래그와 무관하게 캐시에 현재 빌드 해시가 존재하면 계획을 재평가하도록 맞춘다.

### 2단계: 안정성 및 사용성 정합화 (P2 — UI/CLI 상태 일치 및 중단 안내)
4. **GUI `InstallationChoices` 선택 실패 시 경로·선택 복원 (`[ISSUE-004]`, 난이도: 하)**
   - `SelectPath`가 새 `_plan`으로 전환되지 않고 종료(예외·시간 초과·후보 0개)될 때 `HwpPath.Text`와 `InstallationChoices.SelectedItem`을 기존 `_plan?.HwpPath`로 되돌려 접힌 `PathEditor` 때문에 `[한글 열기]`가 잠기지 않게 한다.
5. **CLI `self-test`의 저장 경로 설정 연동 및 취소 처리 보강 (`[ISSUE-005]` + 기능 공백 1, 난이도: 중)**
   - `SelfTestCommand`가 `--hwp` 미지정 시 `SaveHookSettings.ReadPathPreference(settings)`를 존중(누락 수동 경로는 fail-closed 오류 반환, 미선택 다중 설치본은 `--hwp` 요구)하도록 맞추고, GUI 자가 진단 취소 시 열린 임시 사본 창 닫기 안내와 CLI `Ctrl+C` 시 JSON 결과 기록을 보강한다.
6. **`MainWindow` 초기 상태 문구 병합 및 백그라운드 덮어쓰기 방지 (기능 공백 3, 난이도: 하)**
   - `Window_Loaded`에서 `ConsumeResult`와 `ShowConversionAlertsAsync` 문구를 `JoinStatus`로 함께 유지하고, 초기 `Scan()` 이후 사용자가 다른 작업을 실행해 상태 문구가 바뀐 경우 비동기 자동 `CheckForUpdate`가 `ActivityStatus.Text`를 덮어쓰지 않게(버튼 텍스트만 갱신) 세대 카운터로 보호한다.

### 3단계: 구조·진단·문서 개선 (P3 — 격리 일관성 및 문서 동기화)
7. **레지스트리 격리 접두사 전달 통일 및 CLI 진단 보완 (`[ISSUE-006]` + 기능 공백 2·4, 난이도: 하)**
   - `FindHangulProgIds`/`IsHangulProgId`/`GetFileAssociationStatus`에 `classesPrefix` 전달을 일관화하고, `SavedFileInspector`에 `STG_E_LOCKVIOLATION`(`0x80030021`) 안내를 추가하며, `tools/inspect_format.py`의 UTF-8 출력 재설정 및 손상 컨테이너 예외 분류를 정리한다.
8. **설계·검증·UX 문서 최신화 (§6 문서 불일치 4건, 난이도: 하)**
   - `docs/superpowers/specs/*.md`(또는 상단 역사적 문서 고지 추가), `docs/UX-REVIEW.md` CLI 매핑 표, `docs/BUILD.md` `self-test` 설명을 `v1.7.7+` 실제 동작에 맞게 업데이트한다.

---

## 8. Test Recommendations

기존 568개 테스트가 핵심 단위 로직과 파일 트랜잭션을 매우 촘촘히 검증하고 있으므로, 이번 감사에서 드러난 경계 조건 위주로 다음 테스트 추가를 권장한다.

1. **동시성 테스트 (`TransparentRunnerTests.cs` / `AuditHardeningTests.cs`)**
   - **다중 `--open` 온라인 카탈로그 갱신 경합**: 2~5개의 `TransparentRunner.RunAsync`를 동시 실행하고 첫 호출만 `TryRefreshCatalog`가 지연 후 캐시를 채우며 나머지 호출은 `false`(쿨다운 또는 `Store() == false`)를 받는 조건에서, 모든 호출이 확인 창(`ConfirmNormalMode`) 없이 후킹 실행되는지 검증.
2. **인코딩·플랫폼별 CLI 통합 테스트 (`CliTests.cs`)**
   - **비유니코드 코드페이지(`CP437`·`CP949`) 파이프/리다이렉션 테스트**: 자식 프로세스를 `cmd.exe /c "chcp 437 >nul & ..."`로 기동해 `status`, `builds-verify`, 한글 파일명 `verify` 출력 바이트가 BOM 없는 유효한 UTF-8 JSON이며 한글(`"한글"`, 한글 경로)이 `'?'` 없이 원문 그대로 파싱되는지 검증.
3. **권한·격리·레지스트리 통합 테스트 (`IntegrationTests.cs` / `CliTests.cs`)**
   - **`RepairFileAssociation` 가드 테스트**: `%TEMP%` 하위 런처 경로와 `OtherDefaultApp` 상태에서 각각 `NeedsAssociationRepair` 및 `RepairFileAssociation`이 `false`를 반환하고 격리 테스트 레지스트리를 수정하지 않는지 검증.
   - **`HWPSAVEHOOK_CLASSES_PREFIX` 일관성 테스트**: 격리 접두사 환경에서 `status`의 `association` 값과 `associate on/off` 동작이 비한글 기본 앱 조건을 포함해 일치하는지 검증.
4. **GUI 상태 전이 단위 테스트 (`UxFlowTests.cs` / `AuditHardeningTests.cs`)**
   - 다중 설치본 드롭다운 전환 실패(타임아웃·경로 소실) 후 상태 복원 헬퍼 검증 및 `Window_Loaded`의 업데이트 결과 + 변환 경고 동시 존재 시 문구 병합 검증.
5. **실기 E2E 수동 검증 (`docs/MANUAL-VERIFICATION.md` 보완)**
   - 한글 2020 교육기관용(`11.0.0.9172`) 실설치 PC에서의 온라인 카탈로그 자동 수신, 탐색기 다중 문서 동시 열기, 새 문서/복합 서식/HWPX/COM 내보내기 매트릭스(`F-02`·`F-03`) 완수.

---

## 9. Final Assessment

| 평가 영역 | 등급 | 근거 요약 |
|---|---|---|
| **기능 정확성** | **우수** | ECMA-335 메타데이터·시그니처·순서 기반 IL 지문·우회 경로(`GetUniqueHwpxPath`/`ShowHwpxConvertedMessage`) 이중 검증과 네이티브 프로파일러 재검증이 일치하며, 내장 3종 빌드 및 합성 PE 변이 테스트를 모두 통과함. 다만 온라인 목록 빌드의 다중 문서 동시 열기 경합(`[ISSUE-001]`)과 CLI `self-test` 경로 설정 미반영(`[ISSUE-005]`) 보완이 필요함. |
| **런타임 안정성** | **우수** | 모든 외부 파일·프로세스·네트워크 작업에 명시적 타임아웃(4초~2분), 워커 프로세스 격리(2.1분 워치독), 뮤텍스 직렬화(`AbandonedMutexException`·승격 ACL 충돌 방어 포함), UI `DispatcherUnhandledException` 안전망이 갖춰져 있음. 드롭다운 전환 실패 시 버튼 잠금(`[ISSUE-004]`) 등 국소 UI 상태 불일치만 존재함. |
| **데이터 무결성** | **매우 우수** | 원본 바이너리 무수정, 자가 진단 사본 격리·`ReadOnly` 해제 정리, 내보내기 덮어쓰기 금지 및 `publish-gate` 원자적 게시, `FileShare.Delete` + `WriteSettingAtomic` 설정 교체, 단일 핸들 해시 검증 후 ZIP 추출 및 `MoveFileEx(WRITE_THROUGH)` 저널 트랜잭션으로 데이터 파괴 위험이 극히 낮음. |
| **오류 복구** | **우수** | 중단된 업데이트 자동 감지·복구 도우미 재시도·열려던 문서 인수 전달, 1일 경과 고아 내보내기 정리, 14일/200개 실행 중인 한글 보존 로그 정리 등 복구 경로가 충실함. 다만 `%TEMP%` 실행 시 자동 연결 복구 차단(`[ISSUE-003]`)이 보강되어야 함. |
| **호환성 및 인코딩** | **보통–양호** | Windows 10/11 x64 및 Windows 11 ARM64 에뮬레이션에서 GUI(`net48`), x86/x64 프로파일러, CLI(`net10.0-windows`) 모두 정상 동작함을 실측 확인했으나, CLI 표준 출력 UTF-8 미고정(`[ISSUE-002]`)으로 코드페이지(`CP949`/`CP437`)에 따라 파이프 JSON 호환성이 깨지는 문제가 있음. |
| **테스트 신뢰도** | **우수** | 568개 자동 테스트(64회 바이트 변이 퍼징, 프로세스 강제 종료 업데이트 복구, 동시 읽기/교체 스트레스, `net48` `--smoke` 런타임 불변조건 포함)가 결정적으로 통과함. 다중 프로세스 카탈로그 갱신, 비ASCII CLI 코드페이지 출력, 자동 연결 복구 부정 사례 테스트만 보강하면 됨. |

### 가장 먼저 수정할 문제 (Top 3)
1. **`[ISSUE-001]` 다중 문서 동시 열기(`--open`) 시 온라인 검증 목록 즉석 갱신 경합 수정** — 온라인 검증 목록 등록 빌드 사용자가 탐색기에서 여러 문서를 열 때 거짓 미지원 경고를 겪지 않도록 직렬화 및 캐시 재계획을 적용해야 한다.
2. **`[ISSUE-002]` CLI(`hwp-save-hook`) 표준 출력 UTF-8 인코딩 고정** — 한국어 Windows(`CP949`) 파이프/파일 리다이렉션의 비표준 JSON 출력과 영문 환경(`CP437`)에서의 한글 `'?'` 손상을 즉시 차단해야 한다.
3. **`[ISSUE-003]` 파일 연결 자동 복구(`RepairFileAssociation`)의 임시 폴더(`%TEMP%`) 및 비한글 기본 앱(`OtherDefaultApp`) 차단** — ZIP 미리보기 등 임시 경로 실행 시 사용자 레지스트리 연결이 임시 파일로 덮어써지거나 비한글 기본 앱 상태에서 부분 래핑·모순 안내가 발생하는 문제를 막아야 한다.
