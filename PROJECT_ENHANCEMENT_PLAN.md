# Project Enhancement Plan — 기능 보완·신규 기능 검토

> 2026-12-16 공개 PR·이슈 재점검 및 최신 후속 작업은 [PR·이슈 종합 점검 및 후속 개발 계획](docs/PR-ISSUE-FOLLOWUP-2026-12-16.md)을 참고하세요.

- 작성일: 2026-12-12
- 기준: `main` @ `74b87a8` (v1.7.3 매니페스트 게시 직후, 작업 트리 깨끗함)
- 범위: 분석과 문서 작성만 했다. 제품 코드·설정·테스트는 바꾸지 않았다.
- 표기:
  - **[확인]** 코드나 설정에서 직접 확인한 사실
  - **[추정]** 코드 근거는 있지만 실행·실기로 확인하지 않은 판단
  - **[외부]** 공식 문서나 일반 기술 지식에 근거한 내용. 구현 전에 다시 확인해야 한다

---

## 1. 현재 프로젝트 평가

### 1.1 목적과 개발 방향

기관용(교육·공공기관용) 한글은 `.hwp` 저장을 HWPX로 강제로 바꾼다. 이 런처는 `Hwp.exe`를 CLR 프로파일러 환경변수와 함께 띄우고, 프로파일러가 `ConvertToHwpxPath`를 ReJIT으로 `return false`로 바꿔 그 전환을 막는다. 설치 파일과 시스템은 수정하지 않는다. 보조 기능은 세 가지다. 이미 저장된 HWPX를 HWP로 내보내기, 저장 형식 확인, 한컴 업데이트 대응(빌드별 승인, 변환 감지, 자가 진단, 서명된 검증 목록)이다.

커밋 이력(65개)으로 보면 v1.4 이후의 개발 방향은 일정하다. 기능을 늘리기보다 감사·안정화와 한컴 업데이트 대응을 강화해 왔다. 감사 보고서는 `PROJECT_AUDIT.md`(v1.7.0~1.7.1)와 `PROJECT_AUDIT_4.md`가 있다.

### 1.2 이미 구현된 기능 (중복 제안 제외 대상)

[확인] 아래 기능은 코드에 있으므로 이 문서에서 다시 제안하지 않는다.

| 영역 | 구현된 기능 | 근거 |
|---|---|---|
| 탐지 | 레지스트리·문서 연결·시작 메뉴·실행 중 프로세스·한컴 폴더 탐색, 여러 설치본 선택, 직접 지정 | [HwpInstallations.cs](private/save-hook/core/Discovery/HwpInstallations.cs) |
| 판정 | SHA-256 내장 목록, 서명된 온라인 목록, 구조·IL 지문 판정, 추가 변환 경로 거부, apphost·64비트 구분 | [SaveHookLauncher.cs](private/save-hook/core/Execution/SaveHookLauncher.cs), [HwpBuildInspector.cs](private/save-hook/core/Inspection/HwpBuildInspector.cs) |
| 실행 | 런처 창, 바탕화면 아이콘, 문서 더블클릭(`--open`), 실행 중 한글 상태 판정, 설치본 선택 창 1회화 | [TransparentRunner.cs](private/save-hook/core/Execution/TransparentRunner.cs), [HangulProcesses.cs](private/save-hook/core/Discovery/HangulProcesses.cs) |
| 한컴 업데이트 대응 | 빌드 변경 안내(알림 완료 분리), 빌드별 승인, 실행 중 변환 감지·다음 시작 시 알림, 저장 자가 진단(사본 정리 포함) | [MainWindow.Builds.cs](private/save-hook/gui/MainWindow.Builds.cs), [SaveSelfTest.cs](private/save-hook/core/Execution/SaveSelfTest.cs) |
| 문서 도구 | HWPX → HWP 단일 파일 내보내기(별도 도우미 프로세스, 취소·제한 시간·게시 게이트), 저장 형식 확인 | [HwpxExport.cs](private/save-hook/core/Execution/HwpxExport.cs), [SavedFileInspector.cs](private/save-hook/core/Inspection/SavedFileInspector.cs) |
| 연동 | 바탕화면 아이콘, HKCU 파일 연결과 백업·복원·자동 복구, 다른 위치 런처 감지 | [WindowsIntegration.cs](private/save-hook/core/Platform/WindowsIntegration.cs) |
| 업데이트 | ECDSA 서명 매니페스트, 저널 기반 교체·복구, 쓰기 불가 폴더 수동 안내, 매니페스트 자동 재서명 | [UpdateInstaller.cs](private/save-hook/core/Update/UpdateInstaller.cs), [.github/workflows](.github/workflows) |
| CLI | `plan`·`launch`·`inspect`·`list`·`status`·`mode`·`verify`·`associate`·`self-test`·`builds-*`·`update-*` 등 GUI 대응 명령 | [Program.cs](private/save-hook/launcher/Program.cs) |

### 1.3 강점

- **안전 장치가 촘촘하다.** 후킹하는 네 경로(내장 목록·온라인 목록·빌드 승인·실험 스위치)가 모두 파일에서 직접 읽은 SHA-256·MVID·토큰·IL 지문으로 다시 판정한다. 프로파일러도 같은 판정을 한 번 더 한다.
- **실패하면 안전한 기본값으로 돌아간다.** 오프라인, 손상된 설정, 변조된 캐시는 "고정 없이 + 사용자 확인"이나 내장 목록으로 처리된다.
- **테스트·감사가 꾸준하다.** 직전 감사 기준 자가 테스트는 507건이다. 판정·서명·트랜잭션 같은 순수 로직은 촘촘하게 검증된다.
- **문서가 코드와 잘 맞는다.** 감사 때마다 불일치를 고쳐 왔다.

### 1.4 약점과 개선 여지 (요약)

1. **"런처 없이 바로 열기" 사용자는 갱신에서 소외된다.** [확인] 온라인 검증 목록과 런처 업데이트 확인은 런처 창(`Window_Loaded`)에서만 돈다. 문서 더블클릭만 쓰는 사용자는 둘 다 받지 못한다. 이 런처가 권장하는 사용 방식이 바로 더블클릭이다.
2. **검증 빌드를 늘리는 경로가 일반 사용자에게 막혀 있다.** [확인] README FAQ는 `hwp-save-hook inspect` 결과를 이슈로 보내 달라고 한다. 하지만 배포 ZIP에는 CLI가 없다(§2 D-1). 한컴 업데이트 대응의 핵심인 온라인 목록(`updates/verified-builds.txt`)은 현재 비어 있다.
3. **문서 도구끼리 연결이 약하다.** 형식 확인이 HWPX를 찾아도 변환으로 이어지지 않는다. 고정 없이 저장해 생긴 `X.hwpx` 옆의 원래 `X.hwp`를 확인하면 "HWP 5 형식"이라고만 답해 오히려 안심시킨다(§3 E-1).
4. **배포·설치 위치 안내가 없다.** ZIP을 탐색기 미리보기로 열고 바로 실행하면 런처가 임시 폴더에서 돈다. 그 상태로 연동이나 바로가기를 만들면 나중에 끊긴다(§3 E-3).
5. **GUI 배선과 CI.** 테스트는 로컬 `Build-Local.ps1`과 태그 릴리스에서만 돈다. push·PR 단계의 자동 검증이 없다.

### 1.5 문서와 실제 구현의 차이

| # | 문서 | 내용 | 실제 |
|---|---|---|---|
| D-1 | [README.md:181](README.md) FAQ | "`hwp-save-hook inspect` 결과를 이슈로 알려 주세요" | [확인] 배포 ZIP은 `dist/win-x64`(GUI EXE·config·프로파일러·고지 파일)만 묶는다([Build-Local.ps1](Build-Local.ps1), [release.yml](.github/workflows/release.yml)). CLI는 소스에서 직접 빌드해야 한다. 일반 사용자는 이 안내를 따를 수 없다 |
| D-2 | [README.md:93](README.md) | 바탕화면 아이콘 이름 `한글 2022 (HWP 저장)` | 문서는 사실과 맞다. 다만 2018·2024 사용자에게도 같은 이름이 붙는다. 호환을 위해 유지한다고 문서에 적혀 있다(E-6에서 다룸). **v1.7.9에서 `한글 (HWP 저장)`으로 변경** |

그 밖에 기존 감사가 고친 불일치는 다시 확인하지 않았다.

### 1.6 분석 방법과 한계

- **CodeGraph:** `codegraph_explore`로 `HwpxExport`·`FileIdentity` 주변의 호출 관계와 영향 범위를 확인했다. 나머지는 직접 열람과 `grep`으로 교차 검증했다. 주요 대상은 `MainWindow.*.cs`, `App.xaml.cs`, `TransparentRunner.cs`, `WindowsIntegration.cs`, `HwpInstallations.cs`, `SaveSelfTest.cs`, `InstallDiagnostics.cs`, 프로파일러 이벤트 마스크, 워크플로 3종이다.
- **실행하지 않은 것:** 빌드·테스트(이번 작업은 코드를 바꾸지 않는다), GUI 실화면, 실제 한글 실행. 성능 수치는 측정하지 않았다. 성능 관련 항목은 [추정]으로 표시했다.
- **외부 조사:** 별도 웹 조사는 하지 않았다. 한컴 오토메이션·CLR 프로파일러에 관한 판단은 저장소 문서(`VERSION-COMPATIBILITY.md`)와 일반 기술 지식을 바탕으로 했고 [외부]로 표시했다.

---

## 2. 기존 감사 미결 항목과의 관계

`PROJECT_AUDIT.md` §10이 "미조치"나 "실기 확인 뒤"로 남긴 항목은 아래와 같이 이 계획에 넣었다. 새 근거가 없는 항목은 우선순위만 다시 매겼다.

| 감사 항목 | 이 문서 |
|---|---|
| §7-6 더블클릭 경로의 온라인 목록 갱신 | E-4 (범위를 "미지원 빌드를 만난 순간"으로 좁혀 다시 제안) |
| §7-7 여러 문서 동시 열기 시 일반 모드 확인 창 반복 | E-5 |
| §7-3·§5 가설 1 자가 진단 `compiled`와 저장 시각 | L-2 (실기 확인이 먼저) |
| `PROJECT_AUDIT_4.md` §5 CLI가 저장된 경로 선택을 읽지 않음 | 보류 유지 (H-5) |

---

## 3. 기존 기능 보완점

### E-1. 형식 확인이 "고정 없이 저장돼 생긴 HWPX"를 놓친다

- **분류:** 기존 기능 완성도 / 기능 간 연계
- **현재 상태:** [확인] [저장 파일 형식 확인]([MainWindow.Documents.cs:68-89](private/save-hook/gui/MainWindow.Documents.cs#L68-L89))은 고른 파일 하나만 검사한다. 강제 전환된 한글은 원래 `X.hwp`를 그대로 두고 옆에 `X.hwpx`를 만든다. 이것은 문서에 기록된 OFF 대조군 결과다([VERSION-COMPATIBILITY.md](docs/VERSION-COMPATIBILITY.md) 4288 실기 시험의 "원본 `.hwp`의 SHA-256 유지, 별도 `.hwpx` 생성"). 그래서 사용자가 `X.hwp`를 고르면 "HWP 5 형식 구조를 확인했습니다"([SavedFileInspector.cs:117](private/save-hook/core/Inspection/SavedFileInspector.cs#L117))가 나온다. 편집 내용은 `X.hwpx`에 있는데 "문제 없음"으로 읽힌다. HWPX 결과 문구([SavedFileInspector.cs:164](private/save-hook/core/Inspection/SavedFileInspector.cs#L164))도 변환 기능을 안내하지 않는다.
- **개선 필요성:** 이 런처의 목적은 "저장 결과가 HWP인지 확신"하는 것이다. 지금 문구는 가장 흔한 실패(고정 없이 연 한글에서 저장)를 정상으로 보이게 만든다.
- **구현 방향:**
  1. `.hwp`가 HWP 후보이면 같은 폴더에서 이름이 같고 더 최근에 수정된 `.hwpx`를 찾는다. 있으면 "이 문서를 편집한 내용이 `X.hwpx`로 저장됐을 수 있습니다"를 덧붙인다. [추정] 한글이 만드는 파일 이름은 `X.hwpx`다. 자가 진단도 사본 이름에 `.hwpx`만 붙인 `save-self-test.hwpx`를 기대한다([SaveSelfTest.cs:73](private/save-hook/core/Execution/SaveSelfTest.cs#L73)). 이름이 겹칠 때의 규칙(`GetUniqueHwpxPath`)은 실기에서 확인해야 한다.
  2. HWPX 후보이거나 위 경고가 뜨면 상태 상자에 [HWPX → HWP 변환…]을 이어서 실행할 수 있게 한다(변환 원본을 미리 채운 채 시작).
- **관련 파일:** `gui/MainWindow.Documents.cs`, `core/Inspection/SavedFileInspector.cs`(형상은 유지하고 판정 결과를 쓰는 쪽 함수만 추가), `core/Execution/LauncherWindowController.cs`(문구 순수 함수), CLI `verify`(같은 함수를 쓰면 일관성 유지)
- **재사용성:** 높음. `SaveSelfTest.ListHwpx`의 폴더 검색 방식, `Export_Click`의 변환 흐름을 그대로 쓴다.
- **기대 효과:** 고정 없이 저장한 사실을 사용자가 바로 알아채고, 한 번의 클릭으로 HWP를 되찾는다.
- **난이도:** Low
- **유지보수 부담:** 낮음(순수 함수 + 문구)
- **위험·영향:** 같은 이름의 HWPX를 일부러 따로 관리하는 사용자에게는 오경보가 된다. "더 최근에 수정됨" 조건과 "~일 수 있습니다" 표현으로 완화한다. 판정 결과(`SavedFileKind`)와 CLI 종료 코드는 바꾸지 않는다.
- **ROI:** High
- **우선순위:** P1
- **완료 기준·검증:**
  - 단위: `X.hwp`(HWP)와 더 최근의 `X.hwpx`가 있으면 경고, `X.hwpx`가 더 오래됐거나 없으면 경고 없음, HWPX 선택 시 변환 안내가 나온다.
  - 수동: 고정 OFF로 4288에서 `X.hwp`를 편집 저장한 뒤 [저장 파일 형식 확인]으로 `X.hwp`를 고르면 경고와 변환 연결이 보인다. `MANUAL-VERIFICATION.md` §7에 행을 추가한다.

### E-2. HWPX → HWP 변환의 기본 파일 이름이 대부분 충돌한다

- **분류:** 사용성
- **현재 상태:** [확인] 저장 대화상자의 기본 이름은 원본과 같은 `X`이고 `OverwritePrompt = false`다([MainWindow.Documents.cs:36-44](private/save-hook/gui/MainWindow.Documents.cs#L36-L44)). 같은 이름의 `.hwp`가 있으면 도우미 프로세스가 시작된 뒤에야 `ValidatePaths`가 거부한다("같은 이름의 HWP 파일이 있습니다", [HwpxExport.cs:148-149](private/save-hook/core/Execution/HwpxExport.cs#L148-L149)). [추정] 강제 전환으로 생긴 `X.hwpx` 옆에는 거의 항상 원래 `X.hwp`가 있다(E-1). 그러면 기본값을 그대로 받아들이는 가장 흔한 경로가 실패한다.
- **구현 방향:** 기본 이름을 겹치지 않는 이름으로 제안한다(예: `X (HWP 변환).hwp`, 겹치면 번호를 붙임). 대화상자를 닫은 직후 GUI에서 존재 여부를 먼저 확인하고, 겹치면 대화상자를 다시 연다. 덮어쓰기 금지 정책(원본 보존)은 유지한다.
- **관련 파일:** `gui/MainWindow.Documents.cs`. 이름 생성은 `LauncherWindowController`나 `HwpxExport`의 순수 함수로 둔다.
- **재사용성:** 높음
- **기대 효과:** 변환 실패와 재시도 한 번이 사라진다.
- **난이도:** Low / **유지보수:** 낮음
- **위험·영향:** 없음에 가깝다. 도우미 쪽 검사는 그대로 둔다(경합 방어).
- **ROI:** Medium–High / **우선순위:** P1
- **완료 기준:** 이름 생성 함수 단위 테스트(겹침 없음 / 1개 / 여러 개). 수동으로 `X.hwp`와 `X.hwpx`가 함께 있는 폴더에서 기본값으로 바로 변환에 성공한다.

### E-3. 임시 폴더(ZIP 미리보기)에서 실행한 런처로 연동·바로가기를 만들 수 있다

- **분류:** 안정성 / 설정 편의
- **현재 상태:** [확인] 바로가기와 파일 연결은 현재 실행 파일 경로(`GetCurrentLauncherExecutablePath`, [WindowsIntegration.cs:54](private/save-hook/core/Platform/WindowsIntegration.cs#L54))를 그대로 등록한다. 임시 폴더를 검사하는 코드는 저장소 어디에도 없다(`GetTempPath`·`Temp` 경로 검사 없음). [추정] 탐색기에서 ZIP을 연 채 `HwpSaveHook.exe`를 실행하면 Windows는 ZIP을 `%TEMP%` 아래에 풀어 실행한다. 이 상태로 [만들기]나 더블클릭 연동을 켜면, 임시 폴더가 정리된 뒤 문서 더블클릭이 아예 실패한다. 프로파일러 DLL도 같은 폴더에 있어야 하므로, 그 전에도 미리보기 폴더 구성에 따라 고정 적용이 실패할 수 있다.
- **구현 방향:** 실행 폴더가 `Path.GetTempPath()` 아래이거나 쓰기 금지된 ZIP 미리보기 경로이면 상태 상자에 "압축을 푼 폴더(예: `%LOCALAPPDATA%\Programs\HwpSaveHook`)에서 실행하세요"를 보인다. 바로가기 [만들기]와 연동 ON은 확인 창을 거치게 한다. 자동 복사·설치는 하지 않는다(H-6 참고).
- **관련 파일:** `core/Platform/WindowsIntegration.cs`(판정 함수), `gui/MainWindow.Update.cs`·`MainWindow.xaml.cs`(표시), CLI `shortcut`·`associate`(같은 판정으로 경고)
- **재사용성:** 높음. 업데이트의 "쓰기 불가 폴더" 판정과 같은 위치에서 다룬다.
- **기대 효과:** "어제까지 되던 더블클릭이 갑자기 안 됨" 유형의 문의를 막는다.
- **난이도:** Low / **유지보수:** 낮음
- **위험·영향:** 사용자가 일부러 `%TEMP%`에 둔 경우만 오경보가 생기고, 차단이 아니라 확인이므로 영향은 작다.
- **ROI:** Medium–High / **우선순위:** P1
- **완료 기준:** 판정 함수 단위 테스트(임시 폴더 하위 / 아님 / 8.3 짧은 이름). 수동으로 탐색기 ZIP 미리보기에서 실행하면 경고가 뜨고, 압축을 푼 폴더에서는 뜨지 않는다.

### E-4. 문서 더블클릭이 미지원 빌드를 만나면 온라인 목록을 그 자리에서 확인한다

- **분류:** 기능 간 연계 / 자동화 (감사 §7-6 재정의)
- **현재 상태:** [확인] `SignedBuildCatalog.Refresh`를 부르는 곳은 GUI `Window_Loaded`([MainWindow.xaml.cs:96](private/save-hook/gui/MainWindow.xaml.cs#L96) → [MainWindow.Builds.cs:137-156](private/save-hook/gui/MainWindow.Builds.cs#L137-L156))와 CLI `builds-refresh`뿐이다. `--open` 경로([App.xaml.cs](private/save-hook/gui/App.xaml.cs) → `TransparentRunner.RunAsync`)는 목록도 업데이트도 확인하지 않는다. 한컴 업데이트 직후 문서를 더블클릭하면, 온라인 목록에 이미 그 빌드가 있어도 "고정 없이 열까요?"가 뜬다([TransparentRunner.cs:117-139](private/save-hook/core/Execution/TransparentRunner.cs#L117-L139)).
- **구현 방향:** `ShouldAskNormalMode`가 참이고 빌드가 내장·캐시 목록에 없을 때만 `Refresh`를 짧은 제한 시간(예: 4초, 진행 창은 이미 있음)으로 한 번 부른다. 목록이 바뀌면 계획을 다시 만들고, 후킹 가능해지면 확인 창 없이 연다. 실패는 조용히 기존 확인 창으로 이어간다. 정기 갱신(하루 1회 백그라운드)은 목록이 실제로 쓰이기 시작한 뒤(L-1) 고려한다.
- **관련 파일:** `core/Execution/TransparentRunner.cs`(`TransparentOperations`에 갱신 함수 주입), `core/Update/SignedBuildCatalog.cs`(그대로 재사용)
- **재사용성:** 높음. 다운로드 제한·서명·롤백 방지는 그대로 쓴다. 테스트도 `TransparentOperations` 주입 방식이 이미 있다.
- **기대 효과:** 런처 창을 열지 않는 사용자도 새로 검증된 빌드를 바로 쓴다. 네트워크 호출은 "판정이 막힌 순간"에만 생긴다.
- **난이도:** Medium (한 문서당 한 번 갱신, 여러 런처의 동시 갱신 처리)
- **유지보수:** 보통
- **위험·영향:** 오프라인 PC에서 확인 창이 최대 제한 시간만큼 늦게 뜬다. 여러 문서를 동시에 열면 같은 갱신이 여러 번 일어날 수 있다. 이것은 E-5의 잠금과 함께 풀거나, 캐시 파일의 수정 시각으로 "최근 N분 안에 갱신함"을 건너뛰면 된다. 안전성은 기존 판정을 그대로 거치므로 바뀌지 않는다.
- **ROI:** 지금은 Medium(목록이 비어 있음). 목록을 쓰기 시작하면 High.
- **우선순위:** P2 (L-1과 함께 진행하면 P1)
- **완료 기준:** `TransparentRunner` 단위 테스트(갱신으로 후킹 가능해지면 확인 창 없음 / 갱신 실패 시 기존 확인 창 / 내장 목록 빌드는 네트워크 미호출). 수동으로 시험 서명 목록(`HWPSAVEHOOK_*` 테스트 URL)으로 재현한다.

### E-5. 여러 문서 동시 열기에서 "고정 없이 열까요?"를 한 번만 묻는다

- **분류:** 사용성 (감사 §7-7)
- **현재 상태:** [확인] 설치본 선택은 `WithChoiceLock`으로 한 번만 묻는다([TransparentRunner.cs:87-95](private/save-hook/core/Execution/TransparentRunner.cs#L87-L95)). `ConfirmNormalMode`([TransparentRunner.cs:122](private/save-hook/core/Execution/TransparentRunner.cs#L122))는 잠금 밖이라 문서마다 뜬다. 한컴 업데이트 직후, 즉 사용자가 가장 혼란스러운 시점에 같은 질문이 여러 번 나온다.
- **구현 방향:** 같은 잠금 패턴을 쓴다. 답을 짧은 수명의 결정 파일(빌드 SHA + 선택 + 시각, 예: 60초)로 남긴다. 잠금을 기다린 런처는 그 결정을 읽고, "실험 적용"이었으면 승인 상태를 다시 읽어 계획을 재생성한다.
- **관련 파일:** `core/Execution/TransparentRunner.cs`, `core/Platform/SaveHookSettings.cs`(결정 기록)
- **재사용성:** 높음(`WithChoiceLock`·`WriteSettingAtomic`)
- **기대 효과:** 업데이트 직후 문서 5개를 열 때 확인 창 5개가 1개로 준다.
- **난이도:** Medium / **유지보수:** 보통(상태 파일 하나 추가)
- **위험·영향:** 결정을 너무 오래 재사용하면 사용자가 다음에 연 문서에서 묻지 않는 문제가 생긴다. 짧은 수명과 같은 빌드 SHA 조건으로 막는다. "취소" 결정은 공유하지 않는 편이 안전하다(각 문서는 열지 않음으로 끝나므로 다시 묻는 편이 낫다). 이 부분은 설계 때 정한다.
- **ROI:** Medium / **우선순위:** P2
- **완료 기준:** 동시성 테스트(`ConcurrencyTests` 방식). 런처 3개가 같은 계획으로 동시에 들어가면 `ConfirmNormalMode` 호출이 1회다. 60초가 지나면 다시 묻는다. `MANUAL-VERIFICATION.md` §1의 "문서 5개 Enter" 행을 미지원 빌드 조건으로도 추가한다.

### E-6. 시작 메뉴 바로가기 (작업 표시줄 고정 대안)

- **분류:** 사용자 흐름 / 설정 편의
- **현재 상태:** [확인] README가 가장 강하게 경고하는 실패는 "시작 메뉴·작업 표시줄의 한글로 연 창에는 고정이 적용되지 않는다"다([README.md:96](README.md)). 런처는 바탕화면 아이콘만 만든다([WindowsIntegration.cs:74-111](private/save-hook/core/Platform/WindowsIntegration.cs#L74-L111)). 사용자는 바탕화면 아이콘을 작업 표시줄로 끌어 고정해야 한다. Windows 검색에서 "한글"을 치면 원래 한글만 나온다.
- **구현 방향:** "런처 없이 바로 열기" 카드에 시작 메뉴 항목(`%APPDATA%\Microsoft\Windows\Start Menu\Programs\한글 (HWP 저장 고정).lnk`)을 만들고 지우는 기능을 넣는다. 바탕화면 아이콘과 같은 `CreateShortcut`·`GetShortcutStatus`를 쓴다. 관리자 권한은 필요 없다. 시작 메뉴 항목은 검색되고, 우클릭으로 작업 표시줄에 고정할 수 있다. 바로가기 이름의 버전 표기(`한글 2022`)는 새 항목에서만 버전 중립으로 하고, 기존 바탕화면 아이콘 이름은 유지한다.
- **관련 파일:** `core/Platform/WindowsIntegration.cs`, `gui/MainWindow.xaml`·`MainWindow.Update.cs`, CLI `shortcut`(`--start-menu` 같은 옵션)
- **재사용성:** 높음. [확인] 설치 탐지의 시작 메뉴 검색은 대상이 `Hwp.exe`인 바로가기만 후보로 받으므로([HwpInstallations.cs:289-294](private/save-hook/core/Discovery/HwpInstallations.cs#L289-L294)), 런처 바로가기가 탐지를 오염시키지 않는다.
- **기대 효과:** 사용자가 원래 한글 대신 고정 적용 한글을 습관적으로 실행하게 된다. README의 최대 경고 사항이 줄어든다.
- **난이도:** Low–Medium / **유지보수:** 낮음–보통(상태 표시 하나 추가)
- **위험·영향:** 화면에 항목이 하나 늘어난다. 카드 안에서 바탕화면 아이콘과 한 줄로 묶어 복잡도를 제한한다. 작업 표시줄에 직접 고정하는 공식 API는 없으므로 [외부] 자동 고정은 시도하지 않는다.
- **ROI:** Medium / **우선순위:** P2
- **완료 기준:** 상태 판정 단위 테스트(바탕화면과 같은 규칙). 수동으로 만든 뒤 Windows 검색에 나오고, 고정한 아이콘으로 연 한글이 "적용됨"이다. [삭제] 뒤 항목이 남지 않는다.

### E-7. push·PR 자동 검증 워크플로

- **분류:** 유지보수성 / 안정성
- **현재 상태:** [확인] 워크플로는 `release.yml`(태그), `renew-manifest.yml`(정기), `publish-builds.yml`(목록 게시) 셋이다. `main` push나 PR에서는 `Build-Local.ps1`(프로파일러 빌드·프로브, GUI 게시·`--smoke`, 테스트 507건)이 돌지 않는다. 외부 PR 이력이 있다(`93b33dd Merge PR #1`). 회귀는 태그를 올린 뒤에야 드러난다.
- **구현 방향:** `pull_request`와 `push: main`에서 `windows-latest`로 `Build-Local.ps1`만 실행하는 워크플로를 추가한다. 비밀 키가 필요 없는 단계만 쓴다. 매니페스트 게시 커밋(`[skip ci]`)은 건너뛴다.
- **관련 파일:** `.github/workflows/ci.yml`(신규), `Build-Local.ps1`(변경 없음)
- **재사용성:** 높음. `release.yml`의 빌드 단계를 그대로 쓴다.
- **기대 효과:** 태그를 올리기 전에 회귀를 잡는다. 외부 기여를 검토하기 쉬워진다.
- **난이도:** Low / **유지보수:** 낮음(러너 이미지의 MSVC 변화만 신경 쓰면 됨)
- **위험·영향:** 제품 영향 없음. 실물 한글 테스트 4건은 기존처럼 건너뛴다.
- **ROI:** Medium / **우선순위:** P2
- **완료 기준:** PR에서 워크플로가 녹색이다. 일부러 테스트를 하나 깨뜨린 브랜치에서는 실패한다.

### E-8. 고정 적용 실행의 한글 시작 시간 측정과 문서화

- **분류:** 성능 / 문서
- **현재 상태:** [확인] 프로파일러는 `COR_PRF_DISABLE_ALL_NGEN_IMAGES | COR_PRF_DISABLE_INLINING`을 설정한다([HwpSaveHookProfiler.cpp:215-216](private/save-hook/profiler/HwpSaveHookProfiler.cpp#L215-L216)). [외부] 두 플래그는 프로세스 전체(.NET Framework·WPF 어셈블리 포함)에 적용된다. NGEN 이미지를 쓰지 않으면 모든 관리 코드를 JIT한다. [추정] WPF 앱인 한글은 고정 적용 실행에서 시작이 눈에 띄게 늦어질 수 있다. 저장소 어디에도 이 비용을 잰 기록이 없다.
- **구현 방향:** 먼저 잰다. 같은 PC에서 고정 OFF/ON 각각 콜드·웜 시작 시간을 5회씩 재서 `VERSION-COMPATIBILITY.md`나 README FAQ에 적는다. 차이가 크면(예: 수 초) 사용자에게 "처음 열 때 조금 느릴 수 있다"고 안내한다. 플래그를 줄이는 최적화는 변환 감지(`ShowHwpxConvertedMessage` JIT 관찰)와 ReJIT 신뢰성에 직접 걸리므로 이 항목에 넣지 않는다(H-4).
- **관련 파일:** 문서만(`docs/VERSION-COMPATIBILITY.md`, `docs/MANUAL-VERIFICATION.md`)
- **재사용성:** —
- **기대 효과:** "런처로 열면 느리다"는 체감을 근거 있는 안내로 바꾼다. 장래 최적화의 판단 근거가 된다.
- **난이도:** Low (실물 한글 PC 필요) / **유지보수:** 없음
- **위험·영향:** 없음
- **ROI:** Medium / **우선순위:** P2
- **완료 기준:** 측정표(빌드·OFF/ON·콜드/웜)가 문서에 있고, `MANUAL-VERIFICATION.md`에 측정 절차가 있다.

---

## 4. 신규 기능 제안

### N-1. GUI [빌드 정보 복사] — 검증 제보 정보 만들기

- **분류:** 신규 기능 / 프로젝트 발전 (검증 빌드 확장)
- **현재 상태:** [확인] 새 빌드를 검증 목록에 넣는 데 필요한 정보(`sha256`, `fileVersion`, `mvid`, `targetToken`, `reason`, `catalogEntry.source` 등)는 CLI `inspect`만 만든다([InstallDiagnostics.cs:150-208](private/save-hook/launcher/InstallDiagnostics.cs#L150-L208)). CLI는 배포되지 않는다(D-1). 필요한 조립 함수는 이미 코어에 있다(`SignedBuildCatalog.FormatEntry`, `HwpBuildCatalog.FormatCSharpEntry`·`FormatProfilerEntry`, `SaveHookLauncher.EvaluateStructure`·`MatchesDistributed`).
- **개선 필요성:** 이 프로젝트의 지속 가능성은 "한컴 업데이트 → 빠른 검증 → 목록 게시" 주기에 달려 있다. 온라인 목록 인프라는 다 갖췄지만 목록은 비어 있고, 제보 경로가 막혀 있다. 한글 2020과 공공기관용 2022는 실설치본이 없어 미검증으로 남아 있다.
- **구현 방향:**
  1. `InstallDiagnostics.InspectBuild`의 판정 조립을 코어의 순수 함수로 옮긴다. 결과는 키-값 목록이다. net48 GUI에는 `System.Text.Json`이 없으므로 CLI는 그 목록을 JSON으로, GUI는 사람이 읽는 텍스트로 출력한다.
  2. GUI의 고급 설정(또는 빌드 상태 줄)에 [빌드 정보 복사]를 둔다. 설치 경로는 기본으로 빼고 클립보드에 넣는다(README가 이미 "경로는 지우고 보내도 된다"고 안내함).
  3. 자가 진단이 `compatible` 빌드에서 **통과**하면, 결과 문구에 "이 결과를 제보하면 검증 목록에 추가할 수 있습니다 [빌드 정보 복사]"를 붙인다. 이때 판정·자가 진단 결과·런처 버전을 함께 담는다.
  4. README FAQ(D-1)는 "런처의 [빌드 정보 복사]"로 고친다.
- **관련 파일:** `launcher/InstallDiagnostics.cs` → `core/Inspection`(또는 `core/Execution`)의 새 함수, `gui/MainWindow.Builds.cs`·`MainWindow.xaml`, `README.md`, `docs/VERSION-COMPATIBILITY.md`
- **재사용성:** 매우 높음. 새 판정 로직은 없고 기존 함수를 재배치한다.
- **기대 효과:** 일반 사용자가 CLI 없이 검증 제보를 할 수 있다. 유지보수자는 붙여 넣기만으로 `verified-builds.txt`에 한 줄을 더한다.
- **난이도:** Low–Medium
- **유지보수 부담:** 낮음. CLI와 같은 함수를 쓰므로 판정이 어긋날 일이 줄어든다.
- **위험·영향:** 개인정보. 경로 제외를 기본으로 하고, 사용자 이름이 든 경로가 섞이지 않게 테스트한다. 판정 로직은 바뀌지 않는다. CLI 출력 JSON 형상은 유지해야 한다(`CliTests`가 회귀를 막는다).
- **ROI:** High / **우선순위:** P1
- **완료 기준:** CLI `inspect` JSON이 리팩터링 전과 같다(기존 테스트). 새 함수 단위 테스트에서 경로 제외 시 출력에 `hwp` 경로나 사용자 폴더 이름이 없다. GUI `--smoke` 통과. 수동으로 복사한 `source` 줄을 `builds-sign`에 넣으면 검증을 통과한다.

### N-2. HWPX → HWP 여러 파일 변환

- **분류:** 기존 기능 확장
- **현재 상태:** [확인] 변환은 한 번에 한 파일이다. 파일마다 도우미 프로세스·COM 인스턴스를 띄우고 2분 제한 시간을 둔다([HwpxExport.cs:156-236](private/save-hook/core/Execution/HwpxExport.cs#L156-L236)). 문서에 기록된 실측은 한 파일에 약 3초다. [추정] 런처를 쓰기 전에 고정 없이 저장해 HWPX가 여러 개 쌓인 사용자는 파일마다 대화상자 두 개를 거쳐야 한다.
- **구현 방향:** 원본 선택을 다중 선택으로 바꾸고, 출력은 "같은 폴더, E-2의 겹치지 않는 이름" 규칙을 쓴다. 기존 `ExportAsync`를 **순차로 반복 호출**한다. 도우미 안에서 COM 세션을 재사용하는 방식은 택하지 않는다. 취소·제한 시간·게시 게이트·정리 로직을 그대로 쓰기 위해서다. 끝나면 성공/실패/건너뜀 요약을 보여 준다. 첫 실패가 "한글 실행 중"이면 바로 멈춘다.
- **관련 파일:** `gui/MainWindow.Documents.cs`, CLI `export-hwp`(여러 입력은 선택 사항)
- **재사용성:** 높음(`ExportAsync` 무변경)
- **기대 효과:** 이미 생긴 HWPX를 한 번에 되돌린다.
- **난이도:** Medium (진행 표시, 부분 실패 요약, 취소 시점 처리)
- **유지보수 부담:** 보통
- **위험·영향:** [외부·추정] 한글의 파일 접근 승인 창이 파일마다 뜰 수 있다. 실기에서 확인한 뒤 안내 문구를 정한다. 오래 걸리는 작업 동안 다른 버튼은 기존 `_busy` 규칙대로 잠긴다. 원본과 기존 출력은 기존 정책대로 보존된다.
- **ROI:** Medium / **우선순위:** P2–P3 (E-1·E-2 뒤)
- **완료 기준:** 이름 규칙·요약 순수 함수 단위 테스트. 수동으로 HWPX 3개(공백·한글 경로 포함)를 변환해 3개 모두 HWP 5 후보가 되고 원본 해시가 유지된다. 2번째 파일에서 취소하면 1번째 결과는 남고 3번째는 만들지 않는다.

---

## 5. 장기 고도화

### L-1. 검증 빌드 확장 파이프라인 운영

- **분류:** 프로젝트 발전 / 활용 범위 확대
- **현재 상태:** [확인] 서명·게시 워크플로(`publish-builds.yml`)와 런처 쪽 검증은 완성돼 있다. 하지만 `updates/verified-builds.txt`에는 항목이 없다. 한글 2020과 공공기관용 2022는 미검증이다([README.md:107](README.md)).
- **구현 방향:** N-1의 출력 형식에 맞춘 GitHub 이슈 양식(`.github/ISSUE_TEMPLATE/build-report.yml`)을 만든다. 항목은 빌드 정보, OFF 대조군, ON 결과, 자가 진단 결과다. 제보를 받으면 `MANUAL-VERIFICATION.md` 기준의 최소 확인(제보자 2명 이상 또는 유지보수자 실기)을 거쳐 목록에 넣는 운영 규칙을 `VERSION-COMPATIBILITY.md`에 적는다. E-4와 함께 쓰면 더블클릭 사용자도 바로 혜택을 받는다.
- **난이도:** Low(양식·문서) / **유지보수:** 운영 부담(제보 검토)이 생긴다
- **위험:** 제보만 믿고 넣으면 잘못된 빌드가 들어갈 수 있다. 다만 런처가 구조·지문을 다시 판정하고 프로파일러가 토큰·MVID를 대조한다. 그래서 위험은 "적용됐지만 저장 경로가 다른 빌드"로 한정되고, 변환 감지가 안전망이다.
- **ROI:** High (장기) / **우선순위:** P2 (N-1 이후)
- **완료 기준:** 이슈 양식이 있고, 첫 외부 제보 빌드가 목록에 게시된다. 그 빌드에서 더블클릭이 확인 창 없이 열린다.

### L-2. 자가 진단 판정을 저장 시점과 연결하기 (조건부)

- **분류:** 안정성 (감사 §5 가설 1, §7-3)
- **현재 상태:** [확인] 프로파일러는 `compiled`를 대상 메서드가 처음 불릴 때 한 번만 기록한다. 자가 진단은 이 기록이 이번 실행 어딘가에 있으면 인정한다. 문구는 이미 코드에 맞게 "이번 실행에서"로 바뀌었다.
- **구현 방향:** 먼저 실기로 확인한다. 2022·2024에서 문서를 열기만 하고 저장하지 않았을 때 `compiled`가 생기는지 본다. 생기지 않으면 지금 방식으로 충분하므로 종료한다. 생기면 ReJIT 본문에 호출 표식(예: 프로파일러 내보내기 함수 호출 대신 공유 메모리 카운터)을 넣는 방안을 검토한다. 이는 프로파일러 IL 재작성 범위를 넓히므로 High 난이도다.
- **ROI:** 실기 결과에 따라 Low~Medium / **우선순위:** P3
- **완료 기준:** 실기 결과가 `VERSION-COMPATIBILITY.md`에 기록돼 있다. 코드 변경은 필요할 때만 한다.

---

## 6. 구현 가치·우선순위 비교표

| ID | 제안 | 분류 | 난이도 | 유지보수 | 위험 | ROI | 우선순위 | Phase |
|---|---|---|---|---|---|---|---|---|
| E-1 | 형식 확인의 HWPX 형제 파일 경고 + 변환 연결 | 완성도·연계 | Low | 낮음 | 낮음 | **High** | **P1** | 1 |
| N-1 | GUI [빌드 정보 복사]·검증 제보 (README D-1 정정 포함) | 신규·발전 | Low–Med | 낮음 | 낮음(개인정보 주의) | **High** | **P1** | 1 |
| E-2 | 변환 기본 파일 이름 충돌 해소 | 사용성 | Low | 낮음 | 매우 낮음 | Med–High | **P1** | 1 |
| E-3 | 임시 폴더 실행 감지·연동 생성 확인 | 안정성 | Low | 낮음 | 낮음 | Med–High | **P1** | 1 |
| E-7 | push·PR CI | 유지보수 | Low | 낮음 | 없음 | Medium | P2 | 2 |
| E-8 | 고정 실행 시작 시간 측정·문서화 | 성능·문서 | Low | 없음 | 없음 | Medium | P2 | 2 |
| E-6 | 시작 메뉴 바로가기 | 흐름·설정 | Low–Med | 낮음 | 낮음 | Medium | P2 | 2 |
| E-5 | 일반 모드 확인 창 1회화 | 사용성 | Medium | 보통 | 중간(결정 재사용 범위) | Medium | P2 | 2 |
| E-4 | 더블클릭 미지원 빌드 시 온라인 목록 즉석 확인 | 연계·자동화 | Medium | 보통 | 낮음 | Med (→High) | P2 | 3 |
| N-2 | HWPX → HWP 여러 파일 변환 | 기능 확장 | Medium | 보통 | 낮음 | Medium | P2–P3 | 3 |
| L-1 | 검증 빌드 확장 파이프라인 운영 | 발전 | Low | 운영 부담 | 낮음 | High(장기) | P2 | 4 |
| L-2 | 자가 진단의 저장 시점 연결 | 안정성 | (실기) / High | 높음 | 중간 | Low–Med | P3 | 4 |

P0(즉시 막아야 할 결함)은 없다. 이번 분석 범위에서 데이터 손상이나 잘못된 후킹으로 이어지는 결함은 찾지 못했다.

---

## 7. 단계별 로드맵

### Phase 1 — 적은 비용으로 효과가 큰 개선 (각 0.5~1일)

1. **E-1** 형식 확인의 HWPX 형제 파일 경고와 변환 연결
2. **E-2** 변환 기본 파일 이름 충돌 해소 (E-1과 같은 파일을 고치므로 함께)
3. **N-1** [빌드 정보 복사]와 README FAQ 정정 (D-1)
4. **E-3** 임시 폴더 실행 감지

의존성: 서로 독립이다. E-1·E-2는 한 PR로 묶는 것이 효율적이다. 완료하면 패치 버전(v1.7.4)으로 낸다.

### Phase 2 — 기존 기능의 완성도와 사용성 향상

1. **E-7** CI 워크플로 (Phase 2의 다른 작업을 PR로 검증하려면 먼저)
2. **E-8** 시작 시간 측정 (실물 한글 PC 작업, 코드 작업과 병행)
3. **E-6** 시작 메뉴 바로가기
4. **E-5** 일반 모드 확인 창 1회화

### Phase 3 — 실질적인 가치가 높은 신규 기능

1. **E-4** 더블클릭 경로의 온라인 목록 즉석 확인 (L-1과 맞춰서)
2. **N-2** 여러 파일 변환 (E-2의 이름 규칙 재사용)

### Phase 4 — 장기 고도화

1. **L-1** 검증 빌드 제보·게시 운영 (N-1 출력 + 이슈 양식 + 운영 규칙). 한글 2020·공공기관용 2022 검증을 목표로 한다.
2. **L-2** 자가 진단 판정 강화 (실기 결과에 따라 결정)

---

## 8. 보류하거나 구현하지 않는 것이 적절한 제안

| ID | 제안 | 판단 | 이유 |
|---|---|---|---|
| H-1 | IFEO(`Image File Execution Options`) 리디렉션이나 사용자 전역 `COR_ENABLE_PROFILING`으로 모든 한글 실행에 고정 적용 | **하지 않음** | 시작 메뉴·작업 표시줄 문제를 근본적으로 없애는 듯 보이지만, IFEO는 HKLM(관리자)과 시스템 전역 변경이다. 전역 프로파일러 변수는 모든 .NET 앱에 프로파일러를 싣는다. "설치 파일·시스템을 수정하지 않고, 런처로 연 한글만 바꾼다"는 프로젝트 원칙과 정면으로 충돌하고, 보안 제품에 차단될 가능성도 크다. 대안은 E-6 |
| H-2 | 이미 실행 중인(고정 없이 연) 한글에 프로파일러를 붙여 적용 | **하지 않음** | [외부] .NET Framework의 attach 프로파일러는 ReJIT을 켤 수 없다(`COR_PRF_ENABLE_REJIT`는 시작 시 로드한 프로파일러만 설정 가능). 기술적으로 막혀 있고, 돌아가는 방법은 프로세스 메모리 직접 패치뿐이라 위험하다. 재검토하려면 공식 문서로 다시 확인해야 한다 |
| H-3 | 실행 계획(SHA-256·구조 판정) 영구 캐시로 더블클릭 가속 | **하지 않음** | SHA-256이 안전 판정의 기준점이다. 크기·수정 시각 기반 캐시는 그 보증을 약하게 만든다. 이미 15초 제한과 2초 뒤 진행 창이 있다. E-8 측정에서 판정 시간이 병목으로 드러나면 그때 다시 본다 |
| H-4 | 프로파일러의 NGEN·인라이닝 비활성 플래그 축소 | **보류** | 변환 감지(`ShowHwpxConvertedMessage` JIT 관찰)와 ReJIT 신뢰성이 이 플래그에 기대고 있다. E-8 측정에서 체감 비용이 크게 나오고, 대체 감지 방법을 실기로 검증할 수 있을 때만 재검토한다 |
| H-5 | CLI `plan`·`launch`가 GUI 저장 경로를 기본으로 사용 | **보류 유지** | `PROJECT_AUDIT_4.md` 판단과 같다. 자동화 호환이 깨진다. 필요하면 옵트인 플래그로만 한다 |
| H-6 | 런처 자동 설치(자기 복사)·`--open` 경로의 자동 업데이트 설치 | **하지 않음** | 자기 복사는 연동·바로가기·업데이트 저널의 경로 가정을 모두 흔든다. 업데이트 설치는 한글을 닫아야 하므로 문서를 열려던 순간에 끼어들면 흐름을 깬다. E-3은 안내만, E-4는 목록 갱신만 다룬다 |
| H-7 | CLI를 배포 ZIP에 포함 | **하지 않음** | CLI는 .NET 10 런타임이 필요하고 배포 표면이 커진다. 일반 사용자에게 필요한 것은 `inspect` 결과뿐이며 N-1이 그것을 대신한다 |
| H-8 | 변환 결과로 원본 `.hwp`를 자동 덮어쓰기 | **하지 않음** | 원본·기존 출력 보존은 내보내기의 의도된 안전 정책이다. 덮어쓰기는 데이터 손실 경로를 만든다. E-2(겹치지 않는 이름 제안)로 충분하다 |
| H-9 | 상주 트레이 앱·실행 감시 서비스 | **하지 않음** | 고정 없이 실행된 한글을 "감지"해도 바꿀 수 없다(H-2). 감지 경고는 이미 더블클릭 경로에 있다. 상주 프로세스는 유지보수·자원 비용에 비해 얻는 것이 적다 |
| H-10 | 설정 파일(텍스트 12종)을 JSON 하나로 통합, 큰 파일(`WindowsIntegration.cs` 886행 등) 분할, xUnit 전환 | **하지 않음** | 각 파일은 원자적 교체·재시도·하위 호환 규칙이 따로 검증돼 있다(v1.7.3도 이 영역의 간헐 실패를 고쳤다). 통합하면 동시성 의미가 바뀐다. 분할·테스트 프레임워크 교체는 기능 가치 없이 회귀 위험만 만든다. 해당 파일을 다른 이유로 고칠 때 국소적으로 정리한다 |
| H-11 | HWP → HWPX 변환, 일반 문서 일괄 변환기, 64비트·apphost 한글 정식 지원 | **범위 밖 / 수요 확인 전 보류** | 앞의 둘은 목적(HWP 유지)과 반대이거나 별개다. 한컴도 일괄 변환기를 제공한다. 64비트·apphost는 실제 배포된 기관용 빌드가 확인될 때 검토한다(지금은 실험 경로만 있다) |

---

## 9. 최우선 권장 작업

1. **E-1 + E-2 (한 PR):** 형식 확인이 "고정 없이 저장돼 생긴 HWPX"를 알려 주고 변환으로 이어지게 한다. 변환 기본 이름 충돌도 함께 없앤다. 이 런처의 핵심 약속("저장 결과가 HWP인지 확신")에 가장 직접 닿는다. 작업량은 1일 이내다.
2. **N-1:** [빌드 정보 복사]로 검증 제보 경로를 연다. README FAQ의 CLI 안내(D-1)도 고친다. 한컴 업데이트 대응을 위해 만든 온라인 목록 인프라가 실제로 채워지기 시작하는 전제 조건이다.
3. **E-3:** 임시 폴더 실행을 감지해 끊어질 연동·바로가기를 미리 막는다.

세 작업 모두 판정·후킹 로직을 건드리지 않는다. 기존 순수 함수(`LauncherWindowController`, 코어 포맷터)를 재사용하므로 회귀 위험이 낮다. 기존 테스트 체계(단위 + `--smoke` + `MANUAL-VERIFICATION.md` 행 추가)로 검증할 수 있다.
