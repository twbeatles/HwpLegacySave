# Project Audit

감사 기준은 2026-12-05(KST) GitHub `main`과 일치하는 `6446dd5`, v1.5.0이다. 이 보고서는 해당 체크아웃에서 확인한 기능 구현과 런타임 동작을 다룬다.

## 1. Executive Summary

**전체 위험도는 Medium이다.** Windows 런처, 투명 실행, 내보내기, 업데이트에 각각 오류 처리와 복구 경계가 있다. 최신 체크아웃에서 런처 자체 검사 295개, 별도 읽기 전용 CLI 검사 4개, WPF 시작 검사와 x86 프로파일러 로드 검사가 통과했다. 한글 실설치본이 필요한 검사는 이번 실행에서 건너뛰었다.

1. **ISSUE-001** — GUI의 이전 실행 계획이 시작 직전 재판정을 제약한다. 한글 빌드가 지원 상태로 바뀌어도 이전 창에서 일반 모드로 시작할 수 있다.
2. **ISSUE-002** — [자동 선택]과 직접 지정이 두 설정 파일에 걸쳐 갱신된다. 런처 두 개의 정상적인 저장이 겹치면 두 선택이 모두 사라질 수 있다.
3. **ISSUE-003** — 문서 연동을 켰다가 끄면 환경변수 기반의 기존 사용자 열기 명령을 고정 경로로 복원한다. 현재 버전의 별도 테스트 레지스트리에서 재현했다.

원본 HWP/HWPX가 덮어써지거나 유실되는 경로는 확인하지 못했다. 내보내기는 기존 출력도 덮어쓰지 않는다. 확인된 데이터 무결성 문제는 사용자 경로 선택과 레지스트리 복구 정보에 있다. 가장 먼저 GUI가 최신 실행 계획을 기준으로 저장 모드를 결정하도록 수정할 필요가 있다. 강제 전환이 있는 빌드에서 HWP 유지가 빠지면 사용자는 저장 뒤 HWPX 출력을 발견할 수 있다.

## 2. Project Understanding

프로젝트는 한글의 설치 파일을 유지하면서 지원되는 한글 프로세스에서 HWP 저장 형식을 유지한다. 별도 기능으로 설치된 한글의 COM 오토메이션을 사용해 HWPX를 새 HWP 파일로 내보낸다. v1.5.0의 검증 목록은 한글 2018 `10.0.0.14945`, 한글 2022 `12.0.0.4645`, 한글 2024 `13.0.0.4288`을 포함한다. 목록 밖 빌드의 적용은 구조 검사와 실험 모드 동의에 따른다.

| 진입점 | 입력부터 결과까지 |
| --- | --- |
| `HwpSaveHook.exe` → `App_Startup` → `MainWindow` | 자동 탐지·경로 입력 → `HwpInstallations`의 실행 파일 검증 → `HwpBuildInspector`와 `SaveHookLauncher.CreatePlan`의 해시·아키텍처·대상 메서드 판정 → 설정 기록 또는 실행 계획 갱신 → 설치 폴더 잠금과 세션 뮤텍스 → 자식 `Hwp.exe` → x86 CLR 프로파일러의 ReJIT 요청·IL 설치·컴파일 → PID·시작 시각·토큰을 대조한 상태 표시 |
| 탐색기·바탕화면 바로가기 → `--open` → `TransparentRunner.RunAsync` | 인자 전달 → 저장 경로 또는 자동 탐지 → 다중 후보 선택과 필요 시 일반 모드 확인 → 기존 한글 상태 재검증 → 자식 실행 또는 기존 한글 창으로 전달 → 실행 결과·경고 |
| GUI 내보내기 또는 CLI `export-hwp` | 원본·새 출력 경로 → STA `--export-worker` → HWPX 형식 후보·출력 경로 검사 → 세션 뮤텍스와 한글 COM 호출 → HWP 데이터 디코딩 → 같은 출력 폴더의 임시 파일 검사 → 게시 권한 획득과 덮어쓰기 없는 이름 변경 → 완료·취소·확정 여부 불명 표시 |
| GUI 파일 연결·바로가기 | WPF 토글·버튼 → `WindowsIntegration`이 ProgID·열기 명령·바로가기 확인 → 연결 백업 저장과 HKCU 명령 교체, 또는 바탕화면 `.lnk` 변경 → 탐색기와 UI 상태 반영 |
| GUI 업데이트 확인·설치·시작 시 복구 | HTTPS 매니페스트 확인 → 서명·기한·버전 검사 → ZIP 다운로드와 해시 검증 → 복제한 도우미가 부모 종료 대기 → 설치 폴더 배타 잠금 → 서명·동일 ZIP 핸들의 해시 재검증 → 저널·백업·파일 교체와 시작 검사 → 확정 또는 롤백 → 재시작 및 문서 인자 전달 |
| `hwp-save-hook` CLI | `LauncherCli.Run` → 옵션 해석 → `list`·`inspect`·`plan`·`launch`·내보내기·릴리스 서명 명령으로 분기 → JSON·진단 메시지·종료 코드 |

공유 상태는 `%LOCALAPPDATA%/HwpSaveHook`의 텍스트 설정, 레지스트리 연결 백업, ReJIT 로그, 내보내기·업데이트 작업 파일과 설치 폴더의 `.hwpsavehook-update` 저널에 있다. 문서 연결은 HKCU에서 관리한다. DB를 사용하지 않아 스키마, SQL, 마이그레이션 감사 항목은 해당하지 않는다. 파일 및 레지스트리 쓰기가 무결성의 주요 경계다.

배포 GUI는 Windows x64 WPF/.NET Framework 4.8이며 공용 코어 소스를 포함한다. CLI·자체 검사는 .NET 10 Windows를 대상으로 한다. 주요 외부 의존성은 한글 x86 CLR 프로세스, 한글 COM 서버, Windows 셸·레지스트리와 GitHub의 매니페스트·릴리스 ZIP이다. 빌드에는 .NET 10 SDK, MSVC 및 Windows SDK를 사용한다.

## 3. Audit Coverage & Limitations

- **문서와 설정** — [README](README.md), [빌드 문서](docs/BUILD.md), [호환성 문서](docs/VERSION-COMPATIBILITY.md), [실기 체크리스트](docs/MANUAL-VERIFICATION.md), [매니페스트 문서](updates/README.md), 기존 감사, `Build-Local.ps1`, 프로젝트·버전 설정, 릴리스·만료 갱신 워크플로를 대조했다. 체크아웃에 `CLAUDE.md`와 `AGENTS.md` 파일은 없었고, 사용자가 제공한 CodeGraph 및 `main` 작업 지침을 적용했다.
- **CodeGraph MCP** — GUI·CLI 진입점과 `Launch_Click → Start → CreatePlan`, `App_Startup → TransparentRunner.RunAsync`, GUI·CLI의 `ExportAsync` 호출과 도우미의 `RunWorker`, `Apply → Recover/Replace`, `RecoverAfterParentExit → RecoverPendingUpdate`, GUI·투명 실행의 파일 연결 복구, 경로 선택 저장·조회 호출자를 조회했다. 설정, 설치 탐지·프로세스 감시, 파일 형식·파일 식별, ReJIT 로그, 네이티브 프로파일러, 업데이트 스테이징과 트랜잭션을 확인했다. 갱신된 2018 탐지 경로인 `AddHancomRegistry`, 에디션 모듈 후보 판정과 managed/native 검증 목록은 최신 diff와 소스로 대조했다.
- 인덱스 추출 버전은 29이고 실행 엔진은 30이다. CodeGraph가 누락할 수 있는 XAML 이벤트, 엔트리 인자, COM 호출, C++ 콜백과 잠금 범위는 직접 읽어 보완했다. 인덱스를 다시 생성하지 않았다.
- **자동 검사** — 기존 SDK 10.0.404로 CLI Release `win-x64`를 `--no-restore`로 빌드했다(경고·오류 0). 자체 검사 `dotnet run --no-restore --project private/save-hook/launcher.tests -c Release`는 **295/295 통과**했다. 한글 2018 검증 빌드, 2022 검증 빌드, 2024 초기·기관용 실설치본 검사는 각각 SKIP이었다. CLI 전용 스위트는 잘못된 내보내기 입력으로도 기본 사용자 작업 폴더에서 정리를 시작하므로 최신 체크아웃에서는 통째로 실행하지 않았다. 대신 임시 입력으로 CLI의 값 누락, SHA-256 형식 오류, DLL 누락 계획, 다중 설치 경로 거부를 각각 확인했다.
- **실행 검사** — WPF Release `net48` 게시본을 임시 폴더에 만들고 새로 빌드한 x86 프로파일러를 배치했다. `--smoke`는 종료 코드 0이었다. `InstantiateProbe`에서 DLL 로드, CLR 프로파일러 콜백 인터페이스 생성, 비대상 활성화 취소를 확인했다. 최신 코어로 별도 HKCU 테스트 키를 사용한 연동 왕복 검사에서 ISSUE-003을 재현했다.
- **검증 한계** — 호스트는 Windows ARM64이며 배포 x64 GUI와 x86 프로브를 실행했다. 네이티브 x64 호스트, 한글 실설치 저장·COM 변환·탐색기 연결, NAS/SMB, 운영 GitHub 다운로드·릴리스 실행은 직접 검증하지 않았다. Linux/macOS는 Windows 전용 제품의 실행 대상 범위에 포함되지 않는다.

**반증으로 제외한 후보**

- HWP 저장 OFF에서도 다른 설치본 때문에 투명 실행이 차단된다는 이전 지적은 현재 `plan.Hooked` 조건과 회귀 테스트로 해소됐다. GUI의 직접 실행은 중복 방지 정책에 따라 별도로 동작한다.
- 내보내기 중 같은 이름의 출력이 생겨도 `PublishHwp`의 같은 폴더 내 덮어쓰기 없는 이동이 기존 파일을 보호한다. 게시 직전 취소와 경합하면 게이트를 통해 취소 또는 확정 여부 불명으로 알린다.
- 업데이트는 작업 파일을 설치 폴더에 쓰기 전에 서명·크기·해시를 대조하고 상대 경로와 재분석 지점을 검사한다. 설치 트랜잭션의 공유·배타 잠금, 내구성 있는 백업과 저널, 강제 중단 후 복구 테스트가 있다. 특정한 데이터 파괴나 우회 경로를 확인하지 못했다.
- v1.5.0의 번호 있는 에디션 모듈 탐색은 대상 메서드가 없는 빌드의 보조 판정에 쓰인다. 모듈을 못 읽으면 미확인으로 남긴다. 이를 근거로 미검증 빌드에 자동으로 프로파일러가 적용된다고 볼 수 없다.

## 4. High-Risk Issues

### [ISSUE-001] GUI가 이전 실행 계획 때문에 최신 지원 빌드를 일반 모드로 시작한다

- **위치** [MainWindow.Launch.cs](private/save-hook/gui/MainWindow.Launch.cs#L26)의 `Launch_Click`, `RefreshPlanAsync`, `CompatChanged`, `Start`
- **우선순위** High
- **신뢰도** Confirmed — 호출과 분기에서 확인했다. 해당 조건의 한글 저장 실기는 하지 않았다.
- **문제·발생 조건** HWP 저장 유지가 ON인 창에서 이전 `_plan.Hooked`가 false인 상태로 시작할 수 있다. 예를 들어 창을 연 뒤 같은 경로의 한글이 지원 빌드로 교체되거나, 실험 모드를 ON으로 저장한 직후 계획 재검사가 타임아웃된다. 후자는 `RunOperation`이 타임아웃을 처리해 호출자에게 반환하고 `CompatChanged`가 이어서 스위치 변경 완료 문구를 표시할 수 있다.
- **영향** 최신 실행 파일에 저장 모드를 적용할 수 있어도 GUI는 일반 모드로 실행한다. 강제 전환 빌드라면 이후 저장에서 HWPX가 나올 수 있다. 일반 모드 표시를 보고 재탐지하는 우회는 가능하다.
- **근거** `Launch_Click`이 `_useHook && _plan?.Hooked == true`를 계산하고, `Start`는 이를 `forceNormal: !useHook`에 넣는다. 이전 계획의 false 때문에 새 `CreatePlan`도 강제로 일반 모드를 만들고, 프로파일러 로그 없이 실행된다. [클릭·재검사·실행](private/save-hook/gui/MainWindow.Launch.cs#L124)
- **반증 확인** 시작 직전 디스크에서 설정과 경로를 읽고 파일을 재검사한다. 현재 설정과 UI 플래그가 이미 일치하면 이 검사도 통과하며, 이전 계획에서 온 강제 일반 모드 값은 유지된다. 설치 잠금과 세션 뮤텍스는 프로세스 시작을 직렬화한다.
- **호출/영향 범위** CodeGraph에서 확인한 `Launch_Click → Start → GUI CreatePlan → SaveHookLauncher.CreatePlan`이다. GUI 버튼 경로의 문제다. 투명 실행은 자체 계획을 먼저 새로 해석한다.
- **권장 수정 방향** 저장 모드 선호와 명시적인 일반 실행 의사를 분리한다. 클릭 시 최신 계획을 정상 판정한 뒤 표시한 모드와 결과가 달라졌으면 화면을 갱신하고 다시 확인받는다. 갱신 실패 시 이전 계획으로 자동 실행할 수 없도록 한다.
- **필요한 회귀 테스트** 미지원 계획이 표시된 상태에서 동일 경로에 검증 빌드가 나타나는 경우와 실험 모드 변경 직후 검사 타임아웃을 각각 주입한다. 다음 시작에서 이전 계획만으로 일반 프로세스를 띄우지 않고 최신 결과 또는 재검사 오류를 표시해야 한다.

### [ISSUE-002] 자동·수동 경로 선택을 동시에 저장하면 선택이 모두 사라진다

- **위치** [SaveHookSettings.cs](private/save-hook/core/Platform/SaveHookSettings.cs#L113)의 `WriteAutomaticPath`, `WriteSelectedPath`와 [HwpInstallations.ResolveLaunchPath](private/save-hook/core/Discovery/HwpInstallations.cs#L120)
- **우선순위** Medium
- **신뢰도** Confirmed — 허용되는 파일 연산 순서로 확인했다. 실제 두 GUI 창에서 재현하는 검사는 수행하지 않았다.
- **문제·발생 조건** 두 런처에서 자동 선택과 직접 지정을 거의 동시에 적용할 때 다음 순서가 허용된다. ① 직접 지정이 `hwp-path.txt`를 기록 ② 자동 선택이 `hwp-path-auto.txt`를 기록 ③ 직접 지정이 자동 플래그를 삭제 ④ 자동 선택이 직접 지정 파일을 삭제. 두 호출은 성공해도 선택 파일이 둘 다 없다.
- **영향** 다중 설치 환경에서 다음 바로가기·더블클릭이 설치 선택을 다시 요청한다. 단일 후보 환경에서는 자동 탐지 결과로 진행한다. 기록된 선택을 잃고 화면과 실제 디스크 상태도 달라질 수 있다.
- **근거** 각 파일의 `WriteSettingAtomic`과 반대 모드 파일 삭제는 독립 연산이다. `ResolveLaunchPath`는 직접 파일을 우선 확인한 뒤 자동 플래그를 읽으므로 둘 다 사라지면 선택 전 상태로 해석한다.
- **반증 확인** `Local\HwpSaveHook.InstallChoice`는 투명 실행끼리 첫 선택 창을 직렬화한다. `MainWindow.SelectPath`와 `Scan(useAutomatic: true)`는 이 잠금을 사용하지 않고, 각 창의 `_busy`도 창 밖 호출을 조율하지 않는다. 단일 파일의 원자적 교체는 두 파일의 전이를 보호하지 않는다.
- **호출/영향 범위** CodeGraph에서 `MainWindow.Scan/SelectPath` 및 `TransparentRunner.RunAsync → WriteAutomaticPath/WriteSelectedPath`를 확인했다. `HwpInstallations.ResolveLaunchPath`와 GUI 탐지가 결과를 소비한다.
- **권장 수정 방향** 자동·직접 지정 상태를 단일 레코드에 원자적으로 기록하고 기존 두 파일에서 전환할 때 우선순위를 보존한다. 탐지 결과 캐시는 선택 상태와 독립적으로 유지한다.
- **필요한 회귀 테스트** 임시 설정 디렉터리에 대해 별도 프로세스의 자동·직접 쓰기를 배리어로 교차시키고 두 호출을 완료한다. 조회 결과가 기록 순서에 맞는 단일 선택이어야 한다. 이전 형식의 직접 지정과 자동 플래그만 있는 경우도 각각 검증한다.

### [ISSUE-003] 파일 연결 해제 시 환경변수 기반 명령이 고정 경로로 바뀐다

- **위치** [WindowsIntegration.cs](private/save-hook/core/Platform/WindowsIntegration.cs#L477)의 `EnableAssociationCore`, `DisableAssociationCore`, `WriteAssociationBackup`
- **우선순위** Medium
- **신뢰도** Confirmed — 최신 코어와 격리된 HKCU 테스트 키에서 재현했다.
- **문제·발생 조건** 연동 전 사용자 ProgID의 열기 명령이 환경변수가 포함된 `REG_EXPAND_SZ`일 때, 활성화 시점에 확장된 문자열을 백업하고 해제 시 `REG_SZ`로 복원한다.
- **영향** 원래 명령의 내용과 값 타입이 바뀐다. 환경변수로 설치 위치를 전환하는 프로필에서는 해제 뒤 옛 실행 파일을 열거나 해당 파일이 사라졌으면 더블클릭이 실패할 수 있다.
- **근거** `oldCommand.GetValue(null)`에 확장 억제 옵션이 없고 `AssociationBackup`은 원래 타입을 저장하지 않는다. 복원 시 `SetValue(..., RegistryValueKind.String)`을 사용한다. 재현 결과 `"%HWP_AUDIT_INSTALL%\Hwp.exe" "%1"`(ExpandString)이 `"C:\Audit fixture\initial\Hwp.exe" "%1"`(String)으로 바뀌었다. [복원 함수](private/save-hook/core/Platform/WindowsIntegration.cs#L573)
- **반증 확인** SID별 전역 뮤텍스와 현재 명령의 소유권 확인은 앱 간 경합이나 외부 변경 덮어쓰기를 일부 방지한다. 백업에 저장되지 않은 문자열과 타입을 복구할 수는 없다. HKLM 기본값만 있는 사용자에게는 이 조건이 적용되지 않는다.
- **호출/영향 범위** CodeGraph에서 GUI 토글 → `EnableFileAssociation/DisableFileAssociation → EnableAssociationCore/DisableAssociationCore`와 자동 복구가 같은 활성화 루틴을 사용하는 것을 확인했다.
- **권장 수정 방향** 백업에 확장하지 않은 원본 값과 레지스트리 타입을 함께 기록한다. 래퍼 생성에 필요한 명령 해석은 복원 데이터와 분리하고 이전 백업도 읽도록 한다.
- **필요한 회귀 테스트** 임시 HKCU 프로필에서 환경변수 치환 전후에 토글을 왕복한다. 원문과 `REG_EXPAND_SZ`가 동일하게 돌아와야 한다. 기존 `REG_SZ`, HKCU 값 없음, 활성화 후 외부 앱이 쓴 명령도 각각 보존한다.

## 5. Potential Functional Gaps

- **Confirmed Gap — 저장 파일 형식 검사 접근성.** `Verify_Click`은 독립적인 파일 선택·형식 검사 기능이지만 버튼은 초기 XAML에서 숨겨져 있고 `ShowRejitStatus`에서 현재 런처의 로그가 있을 때만 표시된다. 콜드 스타트, OFF, 내보내기 직후에도 형식을 확인하려면 별도 실행 기록이 필요하다. 내보내기 자체는 게시 전에 HWP 후보를 검사한다. [XAML](private/save-hook/gui/MainWindow.xaml#L187) · [검사 핸들러](private/save-hook/gui/MainWindow.Documents.cs#L72)
- **Confirmed Gap — CLI 기본 선택과 GUI 선택의 차이.** `list`는 저장한 선택도 보여 주지만 `plan`·`launch`는 `--hwp`가 없으면 자체 자동 탐지를 사용한다. 개발·진단용 CLI에는 재현 가능한 `--hwp` 옵션이 있으므로 제품 결함으로 분류하지 않았다. [CLI](private/save-hook/launcher/LauncherCli.cs#L113)
- **Likely Gap — 중단 복구 안내의 경합 검증.** 현재 테스트는 파일 교체·복구, 잠금과 실패 롤백을 다룬다. 업데이트 중단 뒤 여러 탐색기 요청이 두 도우미를 만들고 각각 원래 문서를 여는 전체 경로와 실제 한글이 떠 있는 재시도 흐름은 별도 E2E 확인이 필요하다.
- **추정 — 여러 한글 버전이 설치된 환경의 내보내기 엔진 선택.** 내보내기는 Windows에 등록된 COM 서버를 사용하며 그 버전을 결과에 표시한다. 등록 서버를 사용한다는 현재 계약에 부합한다. 한글 설치본 선택을 내보내기에까지 적용하라는 사용자 요구나 버전별 COM 활성화 근거가 생기면 별도 기능으로 검토할 수 있다.

## 6. Documentation Mismatches

- [실기 검증 체크리스트](docs/MANUAL-VERIFICATION.md#L18)는 한글 2018 `10.0.0.14945`에 실험 모드를 켜고, 통과하면 검증 목록에 등록하도록 안내한다. v1.5.0에서는 해당 SHA-256·MVID·토큰이 이미 관리 코드와 네이티브 목록에 들어 있다. 체크리스트에서 실험 모드 OFF 검증과 HWP 저장 유지 OFF 대조군을 구별해야 한다.
- [빌드 문서](docs/BUILD.md#L70)의 저장 파일 형식 검사 안내에는 ReJIT 로그가 있어야 버튼이 나타난다는 조건이 빠져 있다. 또한 같은 문서의 최대 12초 시작 확인은 투명 실행에 해당하며 GUI는 최대 6초 대기 뒤 요청 수락·미확인 상태의 관찰을 백그라운드로 이어 간다. [GUI 관찰](private/save-hook/gui/MainWindow.Launch.cs#L187) · [투명 실행 제한](private/save-hook/core/Execution/TransparentRunner.cs#L42)
- [릴리스 워크플로](.github/workflows/release.yml#L66) 상단 주석은 main에 포함된 태그만 릴리스를 트리거한다고 설명한다. 실제 트리거는 `v*`이며 main 포함 검사보다 GitHub Release 생성이 먼저다. 조건을 충족하지 못한 태그의 릴리스 자산이 게시된 뒤 main 매니페스트 게시만 실패할 수 있다. 운영 릴리스는 실행하지 않았다.

## 7. Recommended Fix Plan

### Phase 1 — Immediate

- **ISSUE-001**에서 GUI 실행 요청을 최신 계획으로 다시 판정하고, 화면의 모드와 계획이 다르면 자식 프로세스 시작 전에 상태를 갱신한다. 지원 빌드와 실험 모드의 재검사 실패를 검증한다.

### Phase 2 — Stability

- **ISSUE-002**의 경로 선호를 한 번에 기록하고 기존 설정을 읽는 경로를 유지한다. **ISSUE-003**은 새 연결 백업에서 원본 값과 타입을 보존한다.
- 형식 검사 버튼의 사용 가능 조건을 독립 기능에 맞춘다. 릴리스 태그 검증을 GitHub Release 게시 전에 적용하고 실기 체크리스트를 v1.5.0 동작과 맞춘다.

### Phase 3 — Structural

- WPF 클릭 단계의 판단과 자식 프로세스 시작, COM 실행, 업데이트 도우미 사이에 교체 가능한 테스트 경계를 둔다. 내보내기 작업 디렉터리를 시험에서 별도로 지정할 수 있게 해 CLI 전체 스위트가 기본 사용자 폴더에 접근하지 않도록 한다.
- 자동 검사 결과에서 자체 검사 수와 실설치 SKIP을 따로 집계해 배포 버전별 수동 확인 범위를 추적한다.

## 8. Test Recommendations

| 유형 | 입력 조건과 기대 결과 |
| --- | --- |
| Unit / Regression | **ISSUE-001**의 이전 미지원 계획과 최신 지원 계획을 제어 가능한 검사기에 넣는다. 모드 변경을 사용자에게 확인하거나 최신 계획으로 후킹한다. 재검사 타임아웃 뒤에는 이전 상태에서 일반 실행을 확정하지 않는다. |
| Concurrency / Regression | **ISSUE-002**의 4단계 교차 쓰기를 강제한다. 두 프로세스가 끝난 뒤 직접 지정 또는 자동 모드가 유효하며 기존 설정 형식에서 전환해도 선택을 잃지 않는다. |
| Integration / Regression | **ISSUE-003**의 환경변수 기반 명령, 일반 문자열, HKLM 상속, 타 앱 교체를 별도 ProgID로 각각 시험한다. 연동 해제 뒤 원본 값의 타입·문자열이 같고 외부 명령은 보존된다. |
| End-to-End / Platform-specific | Windows x64에서 검증 빌드 세 가지를 임시 문서로 시험한다. 기존 HWP 편집, 새 문서의 첫 저장, 표·그림 포함 문서, 명시적 HWPX 선택에 대해 실제 형식과 ReJIT 로그를 확인한다. 2018의 비표준 설치 경로·Registry32 탐지와 실험 모드 OFF도 포함한다. |
| End-to-End / Concurrency | 연동 환경에서 공백·한글 이름 문서 세 개를 동시 실행한다. 설치 선택이 한 번만 나타나고 문서가 모두 올바른 창에 열린다. 미적용 창이 이미 있으면 확인 뒤에만 전달된다. |
| Integration / Platform-specific | 특수문자·한글이 포함된 로컬 경로와 SMB 공유에서 HWPX를 내보낸다. 중간 취소, 이름 경합, 게시 직후 도우미 중단을 구분해 기존 파일 해시가 유지되는지 확인한다. COM 성공 시 출력 파일 재열기, 본문·배치·개체, 도우미 종료도 확인한다. |
| End-to-End / Concurrency | 임시 설치에 업데이트를 적용하면서 저널 기록 후와 런처 교체 직후에 각각 도우미를 중단한다. 동시에 문서를 열어도 미완료 설치로 시작하지 않고, 복구 후 이전 파일 해시와 전달받은 문서 인자가 일치한다. |
| Integration | 테스트 HTTPS 서버에서 첫 응답 503 후 성공, 중간 연결 종료, 제한 시간 초과, 잘못된 서명·해시를 각각 반환한다. 일시 오류만 한 번 재시도하고 무결성 실패·취소 때 설치 파일을 교체하지 않는다. |
| Platform-specific | 깨끗한 Windows x64와 읽기 전용 설치 폴더에서 `--smoke`와 일반 실행을 확인한다. 업데이트 불가 시 수동 설치 안내가 나오고, 설치된 GUI와 문서 열기는 계속 작동해야 한다. |

## 9. Final Assessment

| 평가 항목 | 등급 | 근거 |
| --- | --- | --- |
| Functional Correctness | Needs Work | GUI의 이전 계획이 제품의 핵심인 HWP 저장 모드 판정을 바꿀 수 있다. |
| Runtime Stability | Acceptable | 자식 프로세스·COM 도우미·설치 작업에 시작 경계, 대기 제한과 오류 안내가 있다. 실제 Windows x64에서 복합 사용 흐름은 추가 확인이 필요하다. |
| Data Integrity | Needs Work | 기존 출력 파일과 업데이트 백업에 보호 장치가 있다. 경로 선택 유실과 레지스트리 값의 복원 손실이 남아 있다. |
| Error Resilience | Acceptable | 업데이트 실패·중단과 내보내기 취소를 테스트한다. GUI 계획 재검사 실패 뒤 표시와 실행이 일치하지 않는 경우가 있다. |
| Cross-platform Robustness | Acceptable | Windows 전용 범위에서 x64 GUI와 x86 프로파일러가 실행됐다. 네이티브 x64·공유 폴더·실설치 COM 조합은 직접 확인하지 않았다. |
| Test Confidence | Acceptable | 최신 자체 검사와 시작 검사에 통과했다. GUI 경합과 한글 실설치 저장·내보내기의 전체 검증에는 공백이 있다. |

**실제로 먼저 수정할 문제 3개**

1. GUI의 저장 모드 결정을 최신 계획에 맞춘다(ISSUE-001).
2. 자동 선택과 직접 지정 상태를 하나의 원자적 기록으로 만든다(ISSUE-002).
3. 연동 해제 시 기존 레지스트리 명령의 원문과 값 종류를 복원한다(ISSUE-003).

### 후속 조치 결과

위 평가는 변경 전 GitHub `main` `6446dd5` 스냅샷을 기준으로 한다. 같은 스냅샷에서 시작한 후속 작업에서 아래 변경을 적용했다.

- **ISSUE-001** — 시작 직전에 최신 파일로 실행 계획을 만들고 표시 모드가 달라지면 시작을 보류한다. 재검사 타임아웃 안내를 유지하고, 다시 실행할 때 새 계획을 적용한다.
- **ISSUE-002** — 자동·직접 지정을 단일 파일에 기록한다. 새 파일이 없으면 이전 형식을 읽고, 이전 선택보다 최신 기록을 우선한다.
- **ISSUE-003** — 파일 연결 백업에 원본 명령과 레지스트리 타입을 기록한다. 이전 두 가지 백업 형식도 읽을 수 있다.
- 저장 파일 형식 검사를 실행 로그 밖으로 분리했다. 릴리스 워크플로가 빌드 및 릴리스 게시 전에 태그 커밋의 `main` 포함 여부를 검사한다.
- CLI 내보내기 검사를 별도 작업 폴더로 격리했다. 동시 복구, 실행 모드 변경, 경로 선택 경합과 레지스트리 복원에 자동 회귀 검사를 추가했다. CLI의 기본 경로 선택과 등록된 COM 서버 사용 방식은 빌드 문서에서 설명한다.

전체 자체 검사 `334/334`가 통과했고 한글 실설치 검사 4개는 건너뛰었다. WPF 시작 검사와 x86 프로파일러 로드 검사도 통과했다. 임시 Git 저장소에서 릴리스 가드의 허용·거부를 확인했다. 한글 실설치 저장·COM 변환, 실제 탐색기 창 전달과 운영 업데이트 시험은 [실기 검증 체크리스트](docs/MANUAL-VERIFICATION.md)에 남겼다.

### v1.5.1 GUI·CLI 재검토

- 백그라운드 ReJIT 관찰이 내보내기·업데이트·형식 검사의 진행이나 결과를 덮지 않도록 HWP 적용 상태를 별도 줄에 표시한다. GUI의 연동 토글도 작업 스레드에서 레지스트리 잠금을 기다린다.
- 투명 실행은 다른 한글 때문에 시작을 차단하면 종료 코드 5를 돌려준다. 파일 연결의 손상된 백업은 투명 실행의 문서 열기를 막지 않는다.
- CLI의 list·inspect와 릴리스 서명 명령은 해당 명령에서 쓸 수 없는 옵션을 거부한다. CLI의 자식 프로세스가 시작 직후 종료되면 진단 JSON에 자식 종료 코드를 기록한다.
