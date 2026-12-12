# Project Audit — 신규 기능(E-1·E-2·E-3·E-4·E-5·E-6·E-7·N-1·N-2·L-1) 기능·안정성 감사

- 작성일: 2026-12-12
- 기준: `main` @ `74b87a8` + 작업 트리의 신규 기능 변경분 (커밋 없음, 제품 코드 수정 없이 감사만 수행)
- 범위: 직전 작업에서 추가된 기능 위주로 면밀히 감사. 기존 감사(`PROJECT_AUDIT.md` 구판, `PROJECT_AUDIT_4.md`)가 다룬 영역은 재감사하지 않고, 신규 코드와 닿는 부분만 교차 검증했다.
- 조치 상태(2026-12-12): 지적 7건(ISSUE-001~007)과 문서 불일치 1건을 모두 수정하고 단위 테스트 6건을 추가했다. `Build-Local.ps1` 재실행 결과 539/539 통과(스킵 4, 기존 사유). 단, ISSUE-002의 (a)(b)(c) 실제 PR·푸시 확인은 아직 실행하지 않았다.
- 표기:
  - **[확인]** 코드에서 직접 확인한 사실
  - **[추정]** 코드 근거는 있지만 실행·실기로 확인하지 않은 판단
  - **[외부]** 공식 문서나 일반 기술 지식에 근거한 내용. 구현 전에 다시 확인해야 한다.

---

## 1. Executive Summary — 전체 상태·위험도·중요 문제·데이터 손상 가능성

신규 기능 10건은 판정·후킹 핵심 로직을 건드리지 않고, 기존 순수 함수·원자적 설정·주입식 테스트 구조를 재사용한다. 전체 자가 테스트 533건이 통과하고(4건은 실물 한글 부재로 기존부터 제외), 프로파일러 프로브와 GUI 스모크도 통과했다.

그럼에도 실제 결함으로 분류할 문제는 7건이다. 데이터 손상(Critical)은 없다. 가장 급한 것은 **클립보드 경합 시 런처 크래시 가능(N-1, Medium)** 와 **PR에서 CI가 조용히 건너뛰어질 가능성(E-7, Medium)**, **오프라인에서 매 실행 최대 4초 지연(E-4, Medium)** 이다. 나머지는 Low 4건으로, 복구 가능하거나 좁은 조건에서만 발생한다.

- **데이터 손상 가능성:** 낮음. 변환 출력 덮어쓰기 금지는 유지되고(`HwpxExport.ValidatePaths` + GUI 재확인), 설정 파일은 모두 원자적 교체(`WriteSettingAtomic`)를 거친다. 형제 HWPX 경고는 판정(Kind)과 CLI 종료 코드를 바꾸지 않는다.
- **보안:** 설정 디렉터리(`%LOCALAPPDATA%\HwpSaveHook`)에 쓸 수 있는 로컬 주체가 일반 모드 확인을 무음으로 만들 수 있는 여지(E-5, Low)가 있다. 외부 입력(SQL·subprocess·네트워크 전송)은 신규 기능에 없다.
- **테스트 신뢰도:** 신규 순수 함수와 E-4/E-5 오케스트레이션은 단위 테스트로 덮였다. 부족한 것은 설정파일 왕복·CLI 신규 플래그·클립보드·실물 한글 E2E·CI 자체 검증이다(§8).

## 2. Project Understanding — 목적·구조·실행 흐름·저장·외부 의존성

이 런처는 기관용 한글이 `.hwp` 저장을 HWPX로 강제 전환하는 것을, `Hwp.exe`를 CLR 프로파일러 환경변수와 함께 띄워 `ConvertToHwpxPath`를 ReJIT으로 무력화함으로써 막는다. 설치 파일·시스템은 수정하지 않는다. 신규 기능은 이 핵심을 감싸는 주변 흐름(형식 확인, 변환, 제보, 연동, 확인 창, 목록 갱신, CI·문서)이다.

### 신규 코드 진입점과 흐름

| 흐름 | 진입점 | 검증 → 핵심 로직 → 상태 변경 → 결과 |
|---|---|---|
| 형식 확인(E-1) | `MainWindow.Documents.cs:72 Verify_Click` → `SavedFileInspector.Inspect` → `LauncherWindowController.AppendVerifyHints(:372)` → 상태 문구만 변경. 판정·종료 코드 불변. CLI `verify`(`SettingsCommands.cs:265`)도 같은 함수 사용 |
| 단일 변환(E-2) | `Export_Click(:26)` → `SuggestExportPath(:310)` 제안 → `SaveFileDialog` + 존재 재확인 루프(`PromptExportDestination(:51)`) → 기존 `HwpxExport.ExportAsync` (도우미·COM·게시 게이트 무변경) |
| 다중 변환(N-2) | `Export_Click` 다중 선택(`Multiselect`, `:33`) → `SuggestBatchExportPaths` 예약 → `RunSingleExportAsync`/`RunBatchExportAsync(:100)`에서 순차 `ExportAsync` + 요약 |
| 빌드 정보 복사(N-1) | `CopyBuildInfo_Click`(`MainWindow.Builds.cs`, `[빌드 정보 복사]` 버튼) → `HwpInstallations.InspectWithTimeoutAsync` 안에서 해시·정적 분석·`BuildReport.BuildCatalogEntry/BuildFields/FormatHumanReadable`(`core/Inspection/BuildReport.cs`) → `Clipboard.SetText`. 경로는 제외. CLI `inspect`는 기존 JSON 형상 유지, 카탈로그 조립만 `BuildReport` 공유 |
| 임시 폴더(E-3) | `WindowsIntegration.IsTemporaryInstallPath` → `LauncherWindowController.IsTemporaryLaunchLocation(:386)`(실행 경로가 `Path.GetTempPath()` 아래인지). GUI 바로가기·연동 생성 전 확인 창, CLI는 JSON 경고 |
| 시작 메뉴(E-6) | `WindowsIntegration.GetStartMenuShortcutPath` + 기존 `CreateShortcut`/`GetShortcutStatus` 재사용. GUI 카드 행·상태 문구(`DescribeStartMenuShortcut`), CLI `shortcut --start-menu` |
| 확인 1회화(E-5) | `TransparentRunner.RunAsync` 확인 블록(`:135-176`)을 `WithNormalModeLock`+`normal-mode-decision.txt`(`SaveHookSettings`, `SHA|choice|UTC` 형식)로 감쌈. 60초·같은 SHA·취소 제외 |
| 즉석 갱신(E-4) | `RunAsync` 확인 전(`:117-131`): 내장·캐시 목록에 없는 미지원 빌드면 `TryRefreshCatalog`(4초 제한, 10분 이내 갱신분은 생략) → 바뀌면 `ReplanAfterRefresh` 후킹 가능 시 확인 생략. 실패는 기존 확인 창으로 폴백 |
| CI·운영(E-7·L-1) | `.github/workflows/ci.yml`(push·PR에서 `Build-Local.ps1`), `.github/ISSUE_TEMPLATE/build-report.yml`, `VERSION-COMPATIBILITY.md` 제보·등록 규칙, README·MANUAL 행 추가 |

### 저장 방식과 외부 의존성

- 설정·결정 파일은 `%LOCALAPPDATA%\HwpSaveHook\`의 텍스트 파일이며, 쓰기는 `WriteSettingAtomic`(임시 파일 후 교체, 일시 오류 재시도), 읽기는 삭제 공유(`FileShare.Delete`)로 경합에 강하다. 신규 `normal-mode-decision.txt`도 같은 경로를 따른다.
- 외부 의존성 추가는 없다. 온라인 목록 갱신은 기존 `SignedBuildCatalog.Refresh` 재사용이며, 다운로드는 `UpdateInstaller.Download` 계열이 모든 네트워크 오류를 `IOException`/`InvalidDataException`/`InvalidOperationException`/`OperationCanceledException`으로 감싼다(경계 케이스는 §4 ISSUE-003에서 확인).

## 3. Audit Coverage & Limitations — 확인 모듈, 도구, 테스트, 미확인 영역

### CodeGraph 사용 여부

저장소 루트에 `.codegraph/` 인덱스가 있으나, 이 세션에는 CodeGraph 조회 도구(`codegraph_explore` MCP·`codegraph` CLI 모두)가 없다. `Get-Command codegraph`로 CLI 부재를 확인했다. 따라서 호출 관계·영향 범위는 `Select-String` 기반 전수 검색과 파일 직접 열람으로 교차 검증했다. 아래 호출자 목록은 전수 검색 결과이며, 테스트 스위트(`Build-Local.ps1`, 533건)로 회귀를 확인했다.

### 확인한 모듈 (신규·변경분 전수)

- `core/Execution/LauncherWindowController.cs` 신규 순수 함수 8종(`SuggestExportPath`, `SuggestBatchExportPaths`, `FindNewerSiblingHwpx`, `AppendVerifyHints`, `FormatSiblingHwpxWarning`, `HwpxConvertHint`, `IsTemporaryLaunchLocation`, `DescribeStartMenuShortcut`, `NormalModeDecision`, `ShouldReuseNormalModeDecision`)
- `core/Execution/TransparentRunner.cs` E-4/E-5 블록·`TransparentOperations` 신규 주입점 4종·`TryRefreshCatalogDefault`·`ReplanAfterRefreshDefault`·`RunWithChoiceLockResult`
- `core/Platform/SaveHookSettings.cs` 결정 파일 읽기/쓰기, `core/Platform/WindowsIntegration.cs` 시작 메뉴·임시 경로
- `core/Inspection/BuildReport.cs` (신규), `launcher/InstallDiagnostics.cs` 리팩터링 동등성
- `gui/MainWindow.Documents.cs`(내보내기·형식 확인), `gui/MainWindow.Builds.cs`(복사·자가 진단 문구), `gui/MainWindow.Update.cs`(바로가기·연동·시작 메뉴), `gui/MainWindow.xaml(.cs)`
- `launcher/SettingsCommands.cs`(`verify` 문구, `shortcut --start-menu`, 임시 경고), `launcher/ExportCommand.cs`(단일 유지 확인)
- `.github/workflows/ci.yml`, `.github/ISSUE_TEMPLATE/build-report.yml`, `README.md`, `docs/VERSION-COMPATIBILITY.md`, `docs/MANUAL-VERIFICATION.md`
- `launcher.tests/UxFlowTests.cs`·`TransparentRunnerTests.cs`·`MaintenanceTests.cs` 신규 19건 포함 전체 스위트 실행

### 수행한 테스트

- `powershell.exe -NoProfile -File ./Build-Local.ps1` 2회 실행. 최종 결과 **539/539 passed, 0 failed, 4 skipped**(감사 지적 수정 뒤 재실행)(스킵은 실물 한글 미설치로 기존부터 제외: 2024 `13.0.0.4288`·2018 관련 4건). 프로파일러 x86/x64 프로브 PASS, GUI `--smoke` PASS.
- 첫 실행에서 신규 테스트 2건 실패를 재현했고, 원인 분석 뒤 테스트를 고쳐(제품 코드의 테스트하기 쉬운 구조 덕분) 통과시켰다. 실패 원인은 제품 결함이 아니라 테스트의 후킹-계획 종료 상태 가정 오류와 지문 입력 부족이었다(§4 해당 항목에 기록).

### 미확인 영역 (실행하지 않음)

- 실물 한글에서의 E2E(다중 변환, 형제 HWPX 실기, 더블클릭 확인 1회화, 시작 메뉴 고정, 자가 진단+복사 연계).
- 오프라인·프록시 환경에서의 E-4 지연 실측, 클립보드 경합 재현, GitHub Actions 실제 실행(PR 이벤트 조건식).
- 운영 데이터 수정·외부 전송·패키지 설치는 하지 않았다.

---

## 4. Findings

### [ISSUE-001] [빌드 정보 복사] 중 클립보드 경합이 런처를 종료시킨다

- 위치: `private/save-hook/gui/MainWindow.Builds.cs:260`(`Clipboard.SetText`), 처리기 `MainWindow.xaml.cs:149 RunOperation`(`:164-165`)
- 심각도 및 우선순위: **Medium / 수정 우선순위 1위**
- 신뢰도: **Likely** (경로는 코드로 확정, 경합 재현은 미실시)
- 문제 및 발생 조건: 다른 앱이 클립보드를 열고 있는 동안(RDP·대형 복사 등) [빌드 정보 복사]를 누르면 `Clipboard.SetText`가 `ExternalException`(`CLIPBRD_E_CANT_OPEN`)을 던진다. **[외부]** 이는 문서화된 실패이며 재시도 없이도 흔히 발생한다. `CopyBuildInfo_Click`은 `TimeoutException`만 잡고, `RunOperation`의 필터(`ArgumentException`·`IOException`·`UnauthorizedAccessException`·`Win32Exception`·`InvalidOperationException`·`InvalidDataException`·`NotSupportedException`·`SecurityException`)에 `ExternalException`이 없다. `ExternalException`은 `SystemException` 계열이라 필터를 통과한다. 핸들러가 `async void`이므로 프로세스가 종료된다.
- 실제 영향: 런처 강제 종료. 설정 파일은 원자적 쓰기라 깨지지 않고 문서 손상은 없으나, 작업 중이던 상태·진행은 사라진다. N-1의 핵심 경로(제보 복사)가 가장 바쁜 순간에 터질 수 있다.
- 코드·테스트 근거: [확인] `MainWindow.Builds.cs:255-282`에 `Clipboard` 호출 1건이 이 파일 유일이며, `catch (TimeoutException)`만 있다. [확인] `MainWindow.xaml.cs:164-165` 필터에 `ExternalException` 없음. 테스트 스위트에 클립보드 경로 테스트 없음(§8).
- 반증 검토 및 보호 장치: 호출이 UI STA 스레드에서 일어남은 확인했다(`InspectWithTimeoutAsync`가 내부는 `ConfigureAwait(false)`지만, 호출 지점 `await`는 문맥을 캡처해 UI 스레드로 복귀한다. `ActivityStatus.Text` 대입도 같은 스레드라 안전). `ThreadStateException` 경로는 없다. 문제는 오직 외부 경합(`ExternalException`)뿐이며, 이를 막는 보호 장치가 없다.
- 호출 관계 및 영향 범위: 호출자는 버튼 1개. 크래시는 프로세스 전체에 영향을 주지만, 진행 중인 한글·문서·설정에는 닿지 않는다.
- 권장 수정 방향: `Clipboard.SetText`를 `try`로 감싸 `ExternalException`(및 `COMException`)을 잡고 "클립보드를 지금 사용하지 못했습니다. 다른 프로그램의 복사가 끝나면 다시 누르세요."를 상태 문구로 보인다. 100ms 간격 3회 재시도도 고려한다. 같은 함수에 `_busy` 가드(`if (_busy) return;`)를 추가한다. `UpdateButtons`(`MainWindow.xaml.cs:176-199`)가 `StartMenuButton`·`CopyBuildInfoButton`을 비활성화하지 않는데, `CopyBuildInfo_Click`은 자체 가드도 없어 작업 중 클릭이 무응답이 된다(사소한 2차 문제).
- 회귀 테스트: 단위 불가(클립보드는 UI). 수동: 클립보드를 잠근 상태(예: 다른 앱에서 큰 복사 진행 중)에 버튼을 눌러 상태 문구만 바뀌고 런처가 살아있는지 확인한다. `MANUAL-VERIFICATION.md` §7에 행을 추가한다.

### [ISSUE-002] CI가 PR에서는 조용히 건너뛰어질 수 있다

- 위치: `.github/workflows/ci.yml`(`if: "!contains(github.event.head_commit.message, '[skip ci]')"`)
- 심각도 및 우선순위: **Medium / 수정 우선순위 2위**
- 신뢰도: **Likely** (Actions 미실행, 조건식 의미로 판단)
- 문제 및 발생 조건: `push`에는 `head_commit`이 있지만 **`pull_request` 이벤트에는 `github.event.head_commit`이 없다**. **[외부]** 존재하지 않는 속성은 null이 되고, `contains(null, ...)`는 조건식 오류를 일으켜 해당 잡을 건너뛰게 한다. E-7의 목적이 "PR에서 회귀를 먼저 잡는 것"인데, 정작 PR에서 잡이 돌지 않을 수 있다. `push: main`에서는 `[skip ci]` 판정이 정상 동작한다.
- 실제 영향: 제품 장애가 아니라 안전망 무력화. 외부 기여 PR이 검증 없이 들어간다. 실패가 아니라 스킵이라 눈에 띄지 않는다.
- 코드·테스트 근거: [확인] `ci.yml`의 `on: push/PR` + 단일 `if`. [확인] 매니페스트 게시 커밋(`[skip ci]`)은 `push` 경로에서만 생긴다(`release.yml:103`). Actions 자체는 이 세션에서 실행하지 않았다.
- 반증 검토 및 보호 장치: `contains()`가 null을 빈 문자열로 취급한다면 PR에서도 정상 동작한다. 그러나 **[외부]** 통상적인 동작은 오류·스킵이며, 어느 쪽이든 "PR에서 돌았는지"를 눈으로 확인하기 전까지는 E-7의 효력을 주장할 수 없다. `release.yml`의 태그 트리거에는 이 문제가 없다.
- 호출 관계 및 영향 범위: 워크플로 1개. 제품 코드·런타임 영향 없음.
- 권장 수정 방향: 조건을 `if: github.event_name == 'pull_request' || !contains(github.event.head_commit.message, '[skip ci]')` 형태로 바꿔 PR에서는 항상 실행한다. 적용 뒤에는 (a) 일반 PR에서 녹색, (b) `[skip ci]` 푸시에서 스킵, (c) 일부러 깨뜨린 테스트 브랜치에서 빨강을 각 1회씩 확인한다(E-7 완료 기준 그대로).
- 회귀 테스트: 위 (a)(b)(c) 3건을 실제 PR·푸시로 확인한다. 로컬 재현은 불가하다.

### [ISSUE-003] 오프라인에서 매 더블클릭마다 최대 4초 지연이 생긴다

- 위치: `private/save-hook/core/Execution/TransparentRunner.cs:117-131`(E-4 블록), `:443-463`(`TryRefreshCatalogDefault`)
- 심각도 및 우선순위: **Medium / 수정 우선순위 3위**
- 신뢰도: **Likely** (경로는 코드로 확정, 오프라인 실측은 미실시)
- 문제 및 발생 조건: 미지원 빌드 + 내장·캐시 목록 부재 + `ActualSha256` 존재이면 **매 실행마다** 온라인 갱신을 시도한다. 성공·실패 여부와 관계없이 시도 자체가 반복된다. 캐시 파일이 10분 이내일 때만 생략하므로, 캐시가 없거나 만료된 오프라인 PC에서는 문서 더블클릭 때마다 DNS·프록시 타임아웃을 최대 4초(`CancelAfter(4초)`)까지 기다린 뒤에야 기존 확인 창이 뜬다. 계획서도 이 위험을 예고했지만(§E-4 "확인 창이 최대 제한 시간만큼 늦게 뜬다"), 실패 시도에 대한 네거티브 캐시가 없어 완화되지 않았다. E-5 결정 재사용(60초)이 일부 가리지만, 60초가 지나면 다시 4초를 낸다.
- 실제 영향: 한컴 업데이트 직후·오프라인 환경에서 더블클릭 체감이 나빠진다. 기능 실패는 아니다(4초 뒤 확인 창은 뜬다).
- 코드·테스트 근거: [확인] `:119` 조건에 "최근 시도" 검사가 없고, `:443`의 10분 검사는 캐시 파일 **성공 기록**에만 의존한다. [확인] 다운로드는 `UpdateInstaller.Download`→`WithDownloadDeadline`→`RetryDownload`로 감싸져 4초 취소가 `IOException`/`OperationCanceledException`으로 정리되고, `TryRefreshCatalogDefault` 필터가 이를 모두 잡아 `false`로 돌린다(`UpdateInstaller.cs:774-815` 확인). 즉 지연은 생겨도 크래시·오동작은 없다. [확인] 테스트 `a failed refresh still asks once`가 폴백을 보장한다.
- 반증 검토 및 보호 장치: 내장 목록 빌드는 네트워크 없이 건너뛴다(`HwpBuildCatalog.Find`). 캐시가 10분 이내면 생략한다. 여러 런처 동시 갱신은 `WriteSettingAtomic`+`Store`의 `issuedAt` 가드(`SignedBuildCatalog.cs:162-164`)로 안전하다. 문제는 "실패 시도 반복"에만 있다.
- 호출 관계 및 영향 범위: `--open` 전 경로(더블클릭·바로가기). 목록이 비어 있는 현재(`verified-builds.txt` 0건)는 조건 해당 빈도가 높다가, 목록이 채워질수록 줄어든다.
- 권장 수정 방향: 마지막 **시도** 시각 파일(예: `catalog-refresh-attempt.txt`, 성공·실패 공통)을 남기고 10분 이내면 갱신을 생략한다. 실패 기록은 만료·서명 검증과 무관한 별도 파일이어야 한다. E-5 결정(60초)과 합치면 오프라인 체감 지연이 사실상 사라진다.
- 회귀 테스트: (a) 캐시·시도 기록 없이 오프라인 상태(루프백 차단)에서 실행 → 확인 창이 뜨고 시도 시각이 기록됨, (b) 10분 이내 재실행 → 네트워크 호출 없이 즉시 확인 창(호출 횟수를 셈), (c) 갱신 성공 시뮬레이션 → 후킹 가능해지면 확인 없이 실행(이미 존재).

### [ISSUE-004] 형식 확인의 파일 메타데이터 읽기가 UI 스레드에서 논다

- 위치: `private/save-hook/gui/MainWindow.Documents.cs:157`(`AppendVerifyHints(..., File.Exists, File.GetLastWriteTimeUtc)`), `LauncherWindowController.cs:339-358`
- 심각도 및 우선순위: **Low / 우선순위 4위**
- 신뢰도: **Likely** (스레드 경로는 코드로 확정, 멈춘 공유 폴더 재현은 미실시)
- 문제 및 발생 조건: `Verify_Click`은 `await InspectWithTimeoutAsync(...)` 뒤 문맥을 캡처해 UI 스레드로 복귀한다. 그 뒤 `FindNewerSiblingHwpx`가 `File.Exists`+`GetLastWriteTimeUtc` 최대 2회를 **UI 스레드에서, 타임아웃 없이** 실행한다. 이전에는 모든 파일 I/O가 8초 타임아웃의 풀 스레드에서 돌았다. 고른 파일이 응답 없는 네트워크 공유에 있으면 UI가 멈춘다.
- 실제 영향: 멈춘 공유 폴더의 파일을 고른 드문 경우에 UI 일시 정지. 크래시·오판정은 없다(Kind·종료 코드 불변은 테스트로 보장).
- 코드·테스트 근거: [확인] `HwpInstallations.cs:43-47`의 `ConfigureAwait(false)`는 callee 내부에만 영향을 주고, 호출 지점 `await`는 UI 문맥을 유지한다. [확인] `AppendVerifyHints`는 `Kind == HwpCandidate`일 때만 I/O를 하므로 HWPX·Unknown 선택은 영향 없음. [확인] 테스트(`an older sibling HWPX stays quiet` 등)는 순수 함수만 검증한다.
- 반증 검토 및 보호 장치: `GetFullPath`의 `ArgumentException`은 GUI 경로(파일 대화상자 산출)에서는 나올 수 없다. CLI 경로는 UI 스레드가 없어 해당 없다. `exists`→시간 조회 사이 TOCTOU는 `catch (IOException|UnauthorizedAccessException)`→`null`로 흡수된다.
- 권장 수정 방향: `AppendVerifyHints` 호출을 `InspectWithTimeoutAsync`의 `inspect` 람다 안으로 옮겨 풀 스레드·8초 타임아웃 안에서 끝나게 하고, `SavedFileCheck` 레코드 `with { Note = ... }`로 문구만 덧씌운다.
- 회귀 테스트: 기존 `verify:` 2건 + 응답 없는 공유 폴더 수동 확인(`MANUAL-VERIFICATION.md` §7에 "네트워크 지연 시 창 응답 유지" 행이 이미 있음).

### [ISSUE-005] 일반 모드 결정 파일이 임의 문자열을 유효한 답변으로 재사용한다

- 위치: `LauncherWindowController.cs:422-431`(`ShouldReuseNormalModeDecision`), `SaveHookSettings.cs` 결정 파일 읽기, `TransparentRunner.cs:136-160`
- 심각도 및 우선순위: **Low / 우선순위 5위**
- 신뢰도: **Confirmed**(코드 판독으로 확정)
- 문제 및 발생 조건: 재사용 조건은 "같은 SHA + 비어 있지 않음 + `cancel` 아님 + 60초 이내"뿐이다. 결정 파일(`%LOCALAPPDATA%\HwpSaveHook\normal-mode-decision.txt`)이 손상되거나 조작돼 `choice`가 `open-normal`·`try-build`가 아닌 값이면, `TryThisBuild`가 아닌 쪽(`OpenNormal`)으로 **무음 재사용**된다(`stored.Choice == "try-build" ? ... : OpenNormal`, `:153`). 즉 설정 디렉터리에 쓸 수 있는 주체가 확인 창을 우회할 수 있다.
- 실제 영향: 확인 없이 고정-미적용 실행 → HWPX 무음 전환(바로 그 실패를 막으려는 대화상자다). 다만 설정 디렉터리에 쓰는 로컬 주체는 이미 `approved-builds.txt` 등 더 강력한 조작이 가능하므로, 실질 위험은 낮다. 손상된 파일에 대한 견고성 문제에 가깝다.
- 코드·테스트 근거: [확인] 테스트가 `cancel` 제외·만료·다른 SHA는 검증하지만, 허용 외 문자열은 검증하지 않는다. [확인] 읽기는 `SHA|choice|UTC` 3칸과 날짜만 검사한다.
- 반증 검토 및 보호 장치: 60초 수명·SHA 일치가 범위를 좁힌다. `cancel`은 기록 자체를 안 한다. 손상 시 최악도 "확인 생략"이지 후킹 오적용이 아니다(후킹은 별도 판정).
- 권장 수정 방향: 읽기 지점에서 `choice`를 `open-normal`·`try-build` 화이트리스트로 검증하고, 그 외는 파일 없음과 같이 취급한다. 테스트에 손상 파일 1건을 추가한다.
- 회귀 테스트: `SHA|weird|현재시각` 기록 → 확인 창이 다시 뜸, 재사용 안 됨.

### [ISSUE-006] CLI `inspect` 카탈로그 문구의 제품명 우선순위가 달라졌다 + 제보 조립 중복

- 위치: `private/save-hook/launcher/InstallDiagnostics.cs:164-165`, `core/Inspection/BuildReport.cs:18-26`
- 심각도 및 우선순위: **Low / 우선순위 6위**
- 신뢰도: **Confirmed**(변경 전후 코드 대조로 확정)
- 문제 및 발생 조건: 리팩터링 전 카탈로그 항목 제품명은 `known?.Product ?? build.ProductName ?? "한글"`이었다. 리팩터링 후는 `known?.Product ?? (distributedMatch ? distributed.Product : null) ?? build.ProductName`이다. `known == null`이면서 온라인 목록과 일치하고, 목록 제품명과 로컬 `ProductName`이 다르면 `catalogEntry.source/csharp` 줄의 제품명 필드가 이전과 달라진다(서명 대상 바이트가 바뀌므로 게시물과 달라질 수 있다). 기존 테스트는 통과하지만 해당 조합의 기대값을 고정하지 않는다.
- 실제 영향: 서명 줄 1필드의 표기 차이. 파서(`ParseEntries`)는 제품명을 자유 문자열로 받으므로 검증 실패는 없다. `verified-builds.txt`에 손으로 붙여 넣을 때의 일관성 문제에 가깝다.
- 코드·테스트 근거: [확인] 구 블록(삭제된 코드)과 신 블록 대조. [확인] `FormatEntry` 형식 `SHA|MVID|0x토큰|제품|버전`(`SignedBuildCatalog.cs:54-55`).
- 반증 검토 및 보호 장치: `MatchesDistributed`가 구조 동등을 보증하므로, 달라지는 것은 제품명 표기뿐이다. 3곳 등록(`source`·`csharp`·`targetH`) 중 서명에 들어가는 것은 `source`뿐이다.
- 호출 관계 및 영향 범위: `inspect` 출력 + GUI [빌드 정보 복사]. GUI `CopyBuildInfo_Click`(`MainWindow.Builds.cs:225-258`)은 `InspectBuild`와 같은 판정을 **복사 구현**으로 갖고 있어, 한쪽이 바뀌면 어긋날 수 있다(현재는 일치함을 대조 확인).
- 권장 수정 방향: 제품명 결정을 `BuildReport`의 한 함수(예: `ResolveProductName(known, distributedMatch, distributed, build)`)로 묶어 CLI·GUI가 공유하고, 우선순위를 변경 전(`known → 로컬 → "한글"`)으로 되돌리거나 의도적 변경임을 주석에 남긴다. 아울러 N-1 계획 문구("compatible 빌드에서 통과하면")와 달리 자가 진단 통과 **전체**에 제보 안내가 붙는데(`MainWindow.Builds.cs:207`), 검증 빌드 사용자에게는 불필요하므로 `compatible` 통과로 범위를 좁힌다.
- 회귀 테스트: `known == null`·`distributedMatch`·제품명 상이 조합의 `catalogEntry.source` 기대값 고정 1건.

### [ISSUE-007] 다중 변환의 취소·실행 중 한글이 진행 요약을 덮는다

- 위치: `private/save-hook/gui/MainWindow.Documents.cs:100-140`(`RunBatchExportAsync`)
- 심각도 및 우선순위: **Low / 우선순위 7위**
- 신뢰도: **Confirmed**(코드 판독으로 확정)
- 문제 및 발생 조건: (a) 배치 도중 취소하면 `OperationCanceledException`이 `RunCancellableOperation`(`MainWindow.xaml.cs:135`)까지 올라가 "작업을 취소했습니다."가 방금 만든 "성공 N건/실패 M건" 요약을 **덮어쓴다**. `skipped` 계산(`:128`)은 있으나 사용자에게 보이지 않는다. (b) 첫 파일에서 `HangulAlreadyRunningException`이 나면 그대로 종료돼 이미 끝난 파일 수(`done`)가 버려진다.
- 실제 영향: 완료된 출력물 자체는 보존된다(도우미·원자적 게시 그대로). 잃는 것은 진행 보고뿐이다. 사용자가 "몇 개 됐는지"를 알 수 없어 재실행 범위를 정하기 어렵다.
- 코드·테스트 근거: [확인] 취소 경로는 `HwpxExportCanceledException : OperationCanceledException`이라 `:124` 분기로 `skipped`을 세지만, 곧바로 바깥 `catch`가 문구를 덮는다. [확인] `HangulAlreadyRunning` 분기(`:118-122`)는 `done`을 버린다. [확인] 개별 실패 수집·예약 이름·순차 실행은 의도대로 동작한다(테스트 `batch export` + 기존 export 테스트군).
- 반증 검토 및 보호 장치: 출력·원본 보존 정책은 그대로다. `_busy` 잠금으로 중복 실행은 막힌다.
- 권장 수정 방향: 취소·한글 실행 중에도 `ActivityStatus`에 "완료 N건, 실패 M건(목록), 중단" 요약을 남기고, 바깥 취소 문구보다 요약이 우선되게 한다(예: 요약 설정 뒤 `token.ThrowIfCancellationRequested`를 피하고 정상 복귀). 테스트는 `ExportAsync` 주입이 없어 단위 불가이므로 수동 절차(HWPX 3개, 2번째에서 취소)를 `MANUAL-VERIFICATION.md`에 둔다(계획서 완료 기준과 동일).
- 회귀 테스트: 수동 1건(위). 단위는 `SuggestBatchExportPaths` 예약 규칙 기존 테스트로 충분하다.

---

## 5. Potential Functional Gaps — 확인된 공백, 가능성 높은 공백, 검증 필요 가설

- **확인된 공백 (Confirmed):**
  - `SaveHookSettings` 결정 파일(`normal-mode-decision.txt`) 왕복 테스트가 없다. 형식 변경·구분자 충돌 시 E-5가 조용히 비활성화된다(실패는 `null`→매번 묻기로 폴백하므로 안전 방향).
  - CLI 신규 동작 테스트가 없다: `shortcut --start-menu`, `temporaryLauncher` 경고 필드, `verify`의 형제 HWPX 문구. 기존 `CliTests`는 구 형상만 고정한다.
  - `UpdateButtons`가 `StartMenuButton`을 비활성화하지 않는다. `StartMenu_Click` 자체 가드(`if (_busy) return;`)로 오동작은 없으나, 작업 중 클릭 피드백이 없다(ISSUE-001 2차 문제와 동형).
- **가능성 높은 공백 (Likely):**
  - CI 자체 검증 부재: `ci.yml`이 의도대로 PR에서 도는지, `[skip ci]`가 먹는지, 일부러 깨뜨린 테스트를 빨강으로 잡는지 한 번도 돌려보지 않았다(ISSUE-002의 (a)(b)(c)).
  - 다중 변환 E2E(공백·한글 경로 3개, 2번째 취소)는 실물 한글에서만 검증 가능하다(계획서 완료 기준). 현재는 이름·요약 순수 함수까지만 테스트된다.
- **검증 필요 가설 (Speculative, 결함 아님):**
  - 시작 메뉴 바로가기가 실제 Windows 검색에 노출되는지, 작업 표시줄 고정이 기대대로 되는지는 환경(Windows 빌드·검색 인덱스)에 따라 다르다. 구조상 오염은 없다(`HwpInstallations`가 런처 바로가기를 탐지 후보에서 제외함을 계획서가 확인).
  - 이슈 템플릿의 `labels: [build-report]`는 해당 라벨이 없으면 적용되지 않을 수 있다. 라벨 사전 생성을 운영 체크리스트에 넣을지 확인할 것. **[외부]**-product 동작이므로 확정하지 않는다.

## 6. Documentation Mismatches

- **[확인] README "두 가지 연동" 표현이 구식이 됐다.** `README.md` "더 편하게 쓰기"는 "다음 두 가지 연동을 원클릭으로 켜고 끌 수 있습니다" 뒤에 바탕화면·더블클릭 2개만 든다. E-6으로 카드에 시작 메뉴 행이 셋째로 늘었으므로 "세 가지"로 고치고 시작 메뉴 불릿(별도 추가됨)을 이 목록에 편입해야 한다. 현재 시작 메뉴 불릿은 기능 목록(§"주요 기능")에만 있고, "더 편하게 쓰기" 목록에는 없다.
- **[확인] 그 외는 일치한다.** 변환 다중 선택·기본 이름 규칙, 형식 확인 경고·변환 연결, 임시 폴더 안내, FAQ의 [빌드 정보 복사] 교체, `VERSION-COMPATIBILITY.md`의 CLI 표현("개발용 CLI도 같은 조립")과 H-7(배포 ZIP에 CLI 없음)은 서로 모순되지 않는다. `MANUAL-VERIFICATION.md` 신규 2행(E-1 경고, 미지원 빌드 5개 문서 1회 확인)은 코드 동작과 일치한다. `docs/BUILD.md`의 CLI 안내는 소스 빌드 기준이라 H-7과 충돌하지 않는다.

## 7. Recommended Fix Plan — 즉시 수정 / 안정성 개선 / 구조 개선

### 즉시 수정 (반나절 이내, 런타임·CI 안전망)

1. ISSUE-001 클립보드 예외 처리 + `_busy` 가드 (Low 난이도, GUI만 변경).
2. ISSUE-002 CI 조건식 수정 + 실제 PR·푸시 3건 확인 (Low 난이도, 제품 영향 없음).
3. README "두 가지" → "세 가지" + 시작 메뉴 불릿 편입 (문서만).

### 안정성 개선 (1-2일, 테스트 포함)

4. ISSUE-003 시도 시각 네거티브 캐시 + 단위 테스트(호출 횟수) (Medium 난이도).
5. ISSUE-005 결정 choice 화이트리스트 + 손상 파일 테스트 (Low 난이도).
6. ISSUE-004 확인 문구 조립을 풀 스레드로 이동 (Low 난이도).

### 구조 개선 (여유 있을 때)

7. ISSUE-006 제품명 결정 공유 함수 + `CopyBuildInfo` 중복 제거, 자가 진단 제보 안내를 compatible 통과로 한정 (Low 난이도).
8. ISSUE-007 배치 요약 보존 (Low 난이도, 수동 검증).
9. E-8 실측·L-2 실기 확인은 실물 한글 PC에서 (계획서 Phase 2/4 잔여).

의존 순서: 1·2·3은 서로 독립. 4는 E-4 동작을 바꾸므로 2(CI) 뒤에 PR로 검증. 5·6은 독립. 7·8은 4와 독립.

## 8. Test Recommendations — 단위·통합·E2E·동시성·플랫폼별

- **단위(즉시):** 결정 파일 왕복(`Write→Read`, 손상 입력 3종: 칸 수·날짜·choice), 시도 시각 캐시(10분 경계 양쪽), `catalogEntry` 제품명 3조합 고정, `shortcut --start-menu` JSON 형상, `verify` 종료 코드 불변(Kind별 0/4/3) + 형제 문구 포함.
- **통합:** `TryRefreshCatalog` 실패 주입 시 확인 창 폴백(이미 존재) + 재시도 미발생(호출 1회)까지 확장. `ReplanAfterRefresh` 예외 주입 시 에러 결과가 아닌 확인 창 폴백으로 바꿀지 결정 뒤 테스트.
- **E2E(실물 한글 필요):** 다중 변환 3건+2번째 취소, 형제 HWPX 경고→변환 연결 클릭, 미지원 빌드 5문서 1회 확인, 시작 메뉴 검색·고정, 자가 진단 통과→복사→붙여넣기 왕복.
- **동시성:** 결정 파일 동시 쓰기(기존 `WriteSettingAtomic` 패턴 재사용이므로 기존 동시성 테스트로 충분), 이중 갱신 `Store` 가드(이미 `catalog cache` 테스트군 존재). 신규 뮤텍스(`WithNormalModeLock`)는 기존 choice-lock 테스트 패턴으로 1건 추가 권장.
- **플랫폼별:** CI 수정 뒤 `windows-latest`에서 (a)(b)(c) 확인. 8.3 짧은 이름·이동 프로필의 임시 경로 판정은 수동 1건(계획서 E-3 완료 기준과 동일).
- **수동:** 클립보드 잠금 중 복사(ISSUE-001), 오프라인 4초 상한 체감(ISSUE-003), 멈춘 공유 폴더 형식 확인(ISSUE-004).

## 9. Final Assessment — 기능·안정성·무결성·복구·호환·테스트 신뢰도 평가와 최우선 3건

- **기능 정확성:** 신규 10건은 계획서 완료 기준에 부합한다. 단위 테스트 19건이 핵심 분기(충돌 없음/1개/여러 개, 형제新旧, 임시内外, 결정 재사용 4조건, 경로 제외 보고, 갱신 성공/실패, 답변 기록)를 고정한다. 어긋난 것은 자가 진단 제보 안내 범위(compatible→전체, 무해)와 `inspect` 제품명 1필드(표기만)뿐이다.
- **안정성:** 크래시 경로는 ISSUE-001(클립보드) 1건뿐이며, 그 외 신규 경로는 기존 `RunOperation`·외부 `catch`·폴백으로 닫혀 있다. UI 스레드 차단은 ISSUE-004 1건(좁은 조건).
- **데이터 무결성:** 출력 덮어쓰기 금지·원본 보존·원자적 설정이 모두 유지된다. 결정 파일은 단일 덮어쓰기라 누적 오염이 없다.
- **오류 복구:** 갱신 실패→확인 창, 취소→취소 문구, 손상 결정→매번 묻기로 모두 안전 방향이다. 배치 취소 시 요약 유실(ISSUE-007)은 보고 문제이지 복구 문제가 아니다.
- **호환성:** net48 GUI·net10 CLI·x86/x64 프로파일러 빌드 구성이 그대로이며, 스위트·프로브·스모크가 모두 통과한다. OS 의존 신규 코드는 `SpecialFolder.StartMenu`·`GetTempPath`·표준 파일 시간뿐이다.
- **테스트 신뢰도:** 539/539(스킵 4, 기존 사유). 신규 로직의 자동 검증률은 높으나, UI·실물·CI 자체는 수동·실행 확인이 남았다.

**가장 먼저 수정할 문제 3개:** **ISSUE-001**(유일한 크래시 경로), **ISSUE-002**(안전망이 조용히 꺼져 있음), **ISSUE-003**(오프라인 체감 지연, 보고 빈도가 높은 경로).

