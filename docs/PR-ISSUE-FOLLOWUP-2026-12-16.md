# PR·이슈 종합 점검 및 후속 개발 계획 (2026-12-16)

## 1. 범위와 결론

- 기준: `main` @ `0c19f6ea6e4d72cadc9e049d85540f062645075e`, 최신 배포본 `v1.7.5` (태그 대상 `18651b6`).
- GitHub 전체 공개 PR 2건·이슈 1건을 본문, 변경 파일/패치, 댓글, 병합 상태, CI 및 관련 최신 코드·테스트·문서와 대조했다. 모두 병합/종결됐으며, 이번 작업에서 새 기능이나 바이너리를 변경·배포하지 않는다.
- [기존 전면 감사](../PROJECT_AUDIT.md)와 [개선 계획](../PROJECT_ENHANCEMENT_PLAN.md)은 별도 과거 시점의 분석이다. v1.7.5 릴리스 기록상 이미 수정된 감사 ISSUE-001~006 및 v1.7.4 E/N 항목은 이름이 비슷하다고 다시 구현하지 않는다.
- 신규 제품 결함을 실기로 재현한 것은 아니다. **P0 긴급 장애는 이번 점검 범위에서 확인되지 않았다.** 다음 정기 업데이트는 미배포 안정성 수정과 실기·회귀 검증을 우선하고, 한글 2020의 내장 승격은 설치본의 아키텍처와 저장 시나리오 검증 후 결정한다.

## 2. 전체 PR·이슈 추적

| 항목 | 제기 내용 및 기여 | 현재 상태/반영 | 근거와 남은 확인 |
|---|---|---|---|
| [PR #1](https://github.com/twbeatles/HwpLegacySave/pull/1) (@lawcroach-afk) | 한글 2024 `13.0.0.4288` x86의 대상 메서드가 HwpEditorFrame에 있어 기존 버전이 발견하지 못함 | 병합 `93b33dd`; 런처·프로파일러 대상 타입 탐색과 테스트 반영. 일치하는 내장 해시는 verified 모드 | 제출자 기존 HWP/HWPX Ctrl+S 및 탐색기→Alt+V HWP 저장/재열기 확인. 댓글상 병합본 자동 검사 344개 통과, 설치본은 미설치로 스킵. 새 문서·복합 서식은 미검증 |
| [PR #2](https://github.com/twbeatles/HwpLegacySave/pull/2) (@lawcroach-afk) | Ctrl+S와 다른 이름으로 저장을 구분하고 원본·재열기 검증 추가 | 병합 `0f3580d`; README·MANUAL-VERIFICATION 변경, [PR CI](https://github.com/twbeatles/HwpLegacySave/actions/runs/49054626552) 및 [main CI](https://github.com/twbeatles/HwpLegacySave/actions/runs/49790264451) 성공 | 문서 PR 자체는 한글 실기 재시험을 수행하지 않았다. #1 결과와 향후 시험 항목을 구분해야 한다 |
| [이슈 #3](https://github.com/twbeatles/HwpLegacySave/issues/3) (@neulbo27) | 한글 2020 교육기관용 `11.0.0.9172` 빌드 등록 요청 | `4a8a98a` 원본 등록·문서화, `0c19f6e` 서명 목록 게시, completed로 종료. [카탈로그 게시](https://github.com/twbeatles/HwpLegacySave/actions/runs/49790797549), [main CI](https://github.com/twbeatles/HwpLegacySave/actions/runs/49790797523) 성공 | 제보자가 기존 HWP 편집 저장·자가 진단 통과, OFF HWPX 전환 확인. 유지보수자 독립 실기는 미수행. 온라인 `catalog-hash-match`(compatible)이며 내장 verified와 다르다 |

검증 범위와 식별값은 [버전별 호환성](VERSION-COMPATIBILITY.md)에 기록되어 있다. 기존 PR/이슈를 자동으로 다시 열지 않는다. 재현된 별개 결함이 있으면 최소 재현 절차와 함께 별도 이슈를 검토한다.

## 3. 우선순위별 작업 목록

| ID | 순위 | 작업 | 상태 | 영향/범위 |
|---|---|---|---|---|
| F-01 | P1 | 릴리스 이후 main의 설정·온라인 목록 읽기 안정성 수정 포함 및 회귀 확인 | 미배포 | 기존 사용자·전체 |
| F-02 | P1 | 한글 2020 실제 등록 빌드의 온라인 목록 수신·자동 적용과 아키텍처 재확인 | 대기(실기) | #3 직접 후속 |
| F-03 | P1 | 2020/2024 실기 저장 매트릭스 채우기 및 근거 기록 | 대기(실기) | #1~3 직접 후속 |
| F-04 | P1 (조건 충족 시) | 한글 2020 내장 verified 승격 및 기존 온라인 지원 유지 | F-02·03 선행 | 오프라인/신규 배포 |
| F-05 | P2 | 대상 탐색·온라인 목록 부정 사례의 회귀 검증 보강 | 코드/테스트 검토 | #1·3 안전망 |
| F-06 | P2 | 빌드 제보 양식·복사 출력·검증 기록 정합화 | 개선 | #3 이후 제보 운영 |
| F-07 | P2 | 사용자 안내·호환성·온라인/내장 상태 및 릴리스 기록 동기화 | 개선 | #2·3 문서 |
| F-08 | P3 | 실기에서 자가 진단 시점/COM 버전·다중 설치 환경 확인 | 조건부 | 기존 L-2, COM 제약 |

P1은 다음 정기 릴리스에서 우선 처리한다는 뜻으로, 현재 긴급 릴리스를 강제하지 않는다. 실기 장비를 확보하지 못하면 F-04를 제외한 안정성·문서 개선 릴리스는 별도로 가능하며, 온라인 지원을 유지한다.

### F-01 — 미배포 커밋 및 릴리스 검증

**확인 사실:** [v1.7.5와 main 비교](https://github.com/twbeatles/HwpLegacySave/compare/v1.7.5...0c19f6e)에서 기준 시점 main은 태그보다 6커밋 앞선다. 특히 [b6aae86](https://github.com/twbeatles/HwpLegacySave/commit/b6aae86252d3fb083baa2da4c6843f2d81e7464c)은 v1.7.5 태그 뒤 변경으로 배포 ZIP에 포함되지 않았다. `SaveHookSettings.ReadSettingText`, `IsSettingReplacementInProgress`, `SignedBuildCatalog.ReadCatalogText`의 재시도 횟수와 교체 감지 TOCTOU를 보강한다. 이번 온라인 목록에는 첫 실제 항목이 게시됐으므로 동시 읽기·갱신의 신뢰성 가치가 높다.

- [ ] 새 릴리스 대상 커밋이 b6aae86 및 #2, #3 문서/목록을 포함하는지 비교한다.
- [ ] `AuditHardeningTests.cs`, `UpdateResilienceTests.cs`, `ConcurrencyTests.cs`의 동시성 검사를 기존 조건 그대로 실행하고, 필요 시 교체 직후 파일 존재 반전과 반복 읽기·교체 경합을 결정적으로 재현하는 뒷받침 테스트 추가.
- [ ] 기존 앱/GUI의 백그라운드 갱신과 더블클릭 즉석 갱신을 겹쳐서 카탈로그 항목 오판(일시적으로 미등록 표시/불필요한 확인 창) 여부를 확인한다. 변조·만료 서명 허용이나 재시도 무한화 금지.
- [ ] Windows 빌드/스모크/프로파일러 프로브/전체 자동 검사 통과 후 정기 릴리스 노트에 이 변경을 명시한다.

### F-02 — 한글 2020 온라인 적용 실기 및 승격 전제

| 항목 | 제보값 |
|---|---|
| 제품/버전 | 한글 2020 교육기관용 / `11.0.0.9172` |
| SHA-256 | `52792738A95F0CCAFF02922BD61EEA31916FB48473EEE5157C4F43C637DF8039` |
| MVID | `912ca112-8d35-4660-b5c9-16d9ae66630a` |
| 대상 | `Hwp.HwpFrame::ConvertToHwpxPath` / `0x06000821` |
| 등록 방식 | [온라인 목록 원본](../updates/verified-builds.txt), [실제 서명 목록](../updates/verified-builds.json) |

**중요:** #3의 `kind: managed`, `compatible: true`만으로 x86임을 입증하지 못한다. [BuildReport.BuildFields](../private/save-hook/core/Inspection/BuildReport.cs)는 아키텍처를 출력하지 않으며, [HwpBuildInspector](../private/save-hook/core/Inspection/HwpBuildInspector.cs)의 `HasCompatibleTarget`은 x86뿐 아니라 64비트 관리 빌드도 포함한다. [SaveHookLauncher.CreatePlan](../private/save-hook/core/Execution/SaveHookLauncher.cs)은 내장 해시가 일치하면 구조 재검사를 생략하고 현재 verified 경로는 x86 프로파일러를 전제로 한다. 반면 온라인 경로는 해당 파일의 구조·MVID·토큰·추가 변환 경로 및 x64 프로파일러 유무를 확인한다. 따라서 내장 승격은 **동일 해시의 실제 x86 CLR 실행 파일을 확인한 후** 진행한다. x64/AnyCPU라면 현재 구조를 무리하게 내장 목록에 추가하지 말고 별도 설계를 검토한다.

- [ ] 동일 해시의 설치본에서 개발 CLI `inspect`로 architecture, MVID, token, targetMethod, IL 지문, additionalConversionCallers 및 appHost 여부를 확인한다.
- [ ] 등록 당시와 달라진 해시/버전은 새 빌드로 처리한다. 버전명만 같다는 이유로 승격하지 않는다.
- [ ] 실험 스위치 OFF, 빌드별 승인 없음, 한글 미실행/시험 계정 상태로 v1.7.5 런처를 열어 목록 갱신 후 온라인 등록 문구 및 `catalog-hash-match` 확인. compatible 프로파일러 모드와 실제 HWP 저장 결과도 확인한다.
- [ ] 새 캐시·유효 캐시·오프라인(유효 캐시 있음/없음)·만료/서명 오류의 동작 차이 확인. 캐시와 연동 설정은 격리된 시험 계정/VM에서 다루고, 사용자 실제 설정을 임의 삭제하지 않는다.
- [ ] 시험한 런처 버전과 빌드 식별값, 각 결과 및 실패 시 원인을 기록한다. 테스트 자료·로그에는 개인/업무 문서, 설치 절대 경로, 사용자 이름을 공개하지 않는다.

### F-03 — 저장 동작 및 내보내기 실기 매트릭스

표의 "제보"는 실제 기여자 보고, "기존"은 기존 검증 문서의 결과이며 금번 재시험이 아니다. 공란을 통과로 간주하지 않는다.

| 시나리오 | 2020 11.0.0.9172 (#3) | 2024 13.0.0.4288 (#1·2) | 확인 기준 |
|---|---|---|---|
| 기존 HWP 편집 후 Ctrl+S (ON) | 제보 통과 | 제보/기존 통과 | 기존 경로 HWP5 유지, 재열기 본문 일치, HWPX 미생성 |
| 동일 HWP 저장 (OFF) | HWPX 전환 제보 | 기존 HWPX 전환 확인 | 별도 사본으로 비교, 실제 생성 형식·원본 상태 기록 |
| 저장 자가 진단 | 제보 통과 | 재시험 기록 필요 | 성공 판정+이번 실행 적용 기록, 사본 정리 |
| 빈 문서 첫 저장 | 미확인 | 미확인 | HWP 선택/기본값 확인, 실제 파일 내용 재열기 |
| 표·그림·굵은 글씨 등 서식 문서 | 미확인 | 미확인 | HWP5 유지, 서식·내용 보존 |
| 기존 HWPX Ctrl+S | 미확인 | 제보/기존 통과 | HWPX 유지, 본문 수정 반영 |
| 탐색기에서 HWP 열고 Alt+V로 HWP 선택 | 미확인 | 제보 통과 | 새 HWP5, 기존 원본 해시 유지, 동명 HWPX 미생성 |
| Alt+V에서 HWPX를 명시 선택 | 미확인 | 명시 선택 재시험 필요 | HWPX 형식 유지, 재열기 및 원본 보존 |
| Alt+V HWP 선택 (OFF) | 미확인 | #1 제보상 전환 확인 | 실제 강제 전환 대조, 저장 절차 기록 |
| HWPX → HWP 내보내기 | 미확인 | 기존 통과 | COM 실제 사용 버전, 형식, 본문·서식, 원본 보존 |
| 고정 OFF 또는 미등록 빌드/다른 해시 | 미확인 | 기존 거부/옵션 경로 자동 검사 | 묵시적 verified 승격 금지, 명확한 안내 |

- [ ] [MANUAL-VERIFICATION.md](MANUAL-VERIFICATION.md)의 #2 추가 행을 기준으로 동일 시나리오를 2020에도 추가한다.
- [ ] 빈 문서/서식/기존 HWP/HWPX는 테스트 문서 사본을 사용하고 기존 문서를 덮어쓰지 않는다. 형식 판별(`tools/inspect_format.py` 또는 GUI)은 후보 형식 검사이므로 한글에서 다시 열어 내용까지 확인한다.
- [ ] 회귀 대조: 한글 2018·2022 내장 빌드 및 2024 초기 `13.0.0.711`(no-forced-hwpx)을 가능한 실설치 환경에서 재검증한다.
- [ ] 테스트 항목마다 날짜·런처 버전·해시·ON/OFF·결과·로그 식별자(개인정보 제거)를 기록한다. 자동 CI 성공과 실기 통과를 구분한다.

### F-04 — 내장 verified 승격 (F-02·F-03 선행)

- [ ] 동일 x86 설치본에서 직접 확인된 `catalogEntry.csharp`와 `catalogEntry.targetH`를 사용한다.
- [ ] [SaveHookLauncher.cs](../private/save-hook/core/Execution/SaveHookLauncher.cs)의 `HwpBuildCatalog.Verified`와 [Target.h](../private/save-hook/profiler/Target.h)의 `VERIFIED_TARGETS`에 반드시 함께 추가한다. 현재 제보값과 대조할 예시는 아래와 같다(실기 확인 전 구현 금지).

```csharp
new("52792738A95F0CCAFF02922BD61EEA31916FB48473EEE5157C4F43C637DF8039",
    "한글 2020", "11.0.0.9172",
    new Guid("912ca112-8d35-4660-b5c9-16d9ae66630a"), 0x06000821),
```

```cpp
{ { 0x912CA112, 0x8D35, 0x4660, { 0xB5, 0xC9, 0x16, 0xD9, 0xAE, 0x66, 0x63, 0x0A } }, 0x06000821 },
```

- [ ] [BuildInspectionTests.cs](../private/save-hook/launcher.tests/BuildInspectionTests.cs)의 2018/2024 검사를 참고해 카탈로그 상수 일치 검사, 설치본 존재+해시 일치 시 대상 타입/의미/토큰/MVID 및 `build-hash-match`, `TargetMode.Verified`, x86 프로파일러 환경 검사를 추가한다. 설치본 없으면 실기 검사를 스킵으로 기록한다.
- [ ] 온라인 목록 원본에서 2020 항목을 즉시 삭제하지 않는다. 기존 v1.7.x 사용자에게는 해당 항목이 여전히 필요하다. 새 내장 빌드는 `known` 우선 분기로 온라인 중복이 무해하다. 구버전 지원 종료 정책이 확정되거나 문제가 확인될 때만 제거/재서명 검토.
- [ ] 온라인 캐시 없이 오프라인에서도 같은 해시만 자동 적용되고 다른 해시는 기존 호환/거부 규칙을 따른다. 새 릴리스로 업데이트 후에도 HWP/HWPX 저장 회귀가 없는지 확인한다.
- [ ] README의 내장·온라인 구분, VERSION-COMPATIBILITY 및 릴리스 노트에 완료 날짜/검증 범위 반영. 내포된 검증 빌드와 지원 범위를 부풀리지 않는다.

### F-05 — 대상 탐색 및 온라인 목록 회귀

PR #1의 HwpFrame/HwpEditorFrame 동시 지원은 현재 [HwpBuildInspector.cs](../private/save-hook/core/Inspection/HwpBuildInspector.cs) 및 [HwpSaveHookProfiler.cpp](../private/save-hook/profiler/HwpSaveHookProfiler.cpp)에 반영돼 있다. `UpdateResilienceTests`에 알려진 타입, 새 타입 스캔, 스캔 모호성, 추가 변환 경로, 온라인 토큰 불일치 테스트가 존재하므로 중복 작성보다 부정 사례를 먼저 점검한다.

- [ ] 알려진 두 타입 모두 존재할 때 적용 거부, 대상 없음, 알려진 타입과 별도 신규 타입이 동시에 있는 경우의 탐색 우선순위·추가 경로 검사 및 런처/프로파일러 결정 일치를 합성 fixture 또는 기존 테스트로 검증. 기존 알고리즘을 변경한다면 실기 근거를 먼저 확보.
- [ ] 온라인 목록의 SHA-256·MVID·토큰 불일치, 변조·만료·추가 변환 경로, x64 DLL 미존재, 캐시 없음에서 불필요한 자동 적용이 일어나지 않는지 확인. 기존 테스트가 있으면 재사용하고 빠진 경계만 추가.
- [ ] 공개되는 `verified-builds.json` 항목이 원본과 일치하는지 서명 워크플로 완료 뒤 대조한다. 서명 게시 절차를 개선하는 경우 원본 동시 변경 후 오래된 목록이 마지막으로 게시되지 않게 재확인하고, JSON 수동 수정/개인키 공개 금지.

### F-06 — 제보 운영 및 개인정보 없는 진단 개선

- [ ] `.github/ISSUE_TEMPLATE/build-report.yml`의 실기란은 현재 자유 기재+optional이며, 운영 규칙의 저장 시험 항목보다 정보가 적다. 빈 문서·서식·기존 HWP·기존 HWPX·명시적 HWP/HWPX 저장·OFF 대조군에 대해 결과(통과/실패/미실시)를 구조화한다. 모든 항목 통과를 제보 제출 조건으로 강제하지 않는다.
- [ ] `BuildReport.BuildFields`에 런처 버전, architecture(및 가능하면 IsX86), 구조 판정/추가 변환 경로 유무 등 최소 진단값을 추가하는 방안 검토. 에디션 정보는 확인 가능한 경우만 표시; 경로, 사용자명, 문서 원문·개인키는 계속 제외한다. GUI/CLI 공유 데이터 및 출력 계약을 테스트한다.
- [ ] #3의 단일 제보 예외를 일반 정책의 자동 완화로 해석하지 않는다. 향후 단일 제보 등록 예외 여부는 별도 유지보수자 결정과 근거를 남긴다.
- [ ] 필요 시 라벨/검증 상태(후보, 온라인 등록, 내장 등록, 추가 실기)를 일관되게 정리한다. 게시 성공 후 댓글로 처리 결과 공유; 부족한 정보가 있어도 기여자에게 불필요한 실제 업무 문서를 요구하지 않는다.

### F-07 — 문서·지원 설명의 일관성

**확인 불일치/보완:** README 최상단 요약 및 FAQ의 "실기 검증 빌드" 목록은 내장 2018·2022·2024에 집중되어 있고 2020 온라인 등록은 본문 표에만 있다. README PR #2의 Alt+V 설명은 포괄적인 동작 기대치인 반면 실제 확인 범위는 빌드·시나리오별로 다르다. 일반 요구사항의 x86 설명은 실험적 x64 경로와 구별해 읽어야 한다. VERSION-COMPATIBILITY의 2020 온라인 기록은 현재 유지하되 제품 전체 검증/COM 내보내기까지 의미하지 않도록 한다.

- [ ] README 요약·FAQ·지원 표에 온라인 등록과 내장 검증을 명확히 구분해 2020을 안내한다. x64/apphost 일반 지원처럼 오해할 문구는 정리한다.
- [ ] `Ctrl+S`, 새 문서 첫 저장, Alt+V, HWPX→HWP 내보내기를 서로 다른 경로로 설명하고 실제 확인/예상/미확인을 분리한다.
- [ ] [VERSION-COMPATIBILITY.md](VERSION-COMPATIBILITY.md), [MANUAL-VERIFICATION.md](MANUAL-VERIFICATION.md), [BUILD.md](BUILD.md), 릴리스 노트를 동일한 검증 매트릭스에 맞춘다.
- [ ] 과거 감사/개선 문서는 당시 기준의 기록으로 보존하되, 주요 항목의 완료 여부는 최신 커밋/릴리스에 연결한다. v1.7.5에서 수정된 ISSUE-001~006, v1.7.4에서 완료된 E-1~7·N-1~2·L-1에 대해 중복 구현하지 않는다. L-1 첫 외부 제보의 게시 성공은 확인됐으나 실제 더블클릭 수신 실기는 F-02로 남아 있다.

### F-08 — 조건부 실기/사용성 개선

- [ ] 과거 개선 계획의 L-2: 문서 열기만 하거나 저장하지 않는 대조군 및 실제 저장에서 ReJIT `compiled` 기록과 저장 시각이 어떻게 연결되는지 2020/2024에서 확인. `SaveSelfTest`는 해당 실행의 적용 기록을 보지만 실제 호출 시각과 직접 대조하지 않는다. 거짓 통과가 재현될 때만 호출 시점 감지 강화 방안을 검토한다.
- [ ] 한글 2020 COM 내보내기는 다중 한글 설치 환경에서 실제 등록된 COM 서버의 버전이 선택한 GUI 버전과 다를 수 있다. 결과 버전을 남기고 2020 COM 서버가 실제 변환한 시험인지 확인한다. 선택 기능을 추가하기 전 기술 제약·필요성을 검증한다.
- [ ] 공공기관용 2022 및 다른 해시의 2018/2020/2024는 별도 제보/실설치 확인 대상으로 유지. 버전명만으로 일괄 허용하지 않는다.

## 4. 실행 및 인수인계 기준

Windows 개발·시험 환경에서, [로컬 빌드 가이드](BUILD.md)를 따라 작업한다.

```powershell
# 작업 환경의 실제 Hwp.exe 경로로 교체 (경로는 공개 로그에 붙여 넣지 않음)
dotnet run --project private/save-hook/launcher -- inspect --hwp "<테스트용 Hwp.exe 경로>"
powershell.exe -NoProfile -File .\Build-Local.ps1
dotnet private/save-hook/launcher/bin/Release/net10.0-windows/win-x64/hwp-save-hook.dll builds-verify --catalog updates/verified-builds.json
```

- `Build-Local.ps1`은 x86/x64 프로파일러 빌드·로드 프로브, GUI `--smoke`, 런처 자동 테스트를 실행한다. Windows CI가 성공하더라도 특정 버전의 한글이 설치되지 않은 실기 항목까지 모두 실행했다는 뜻은 아니다.
- 저장 시험은 시험용 사본/격리된 계정에서 진행한다. 해시, 아키텍처·MVID·토큰, 실제 출력 형식 및 내용, 실행 모드, 오류/스킵을 기록한다. `Hwp.exe` 또는 사용자 문서를 수정·교체하지 않는다.
- 변경은 최소 범위 PR/커밋으로 나누고, 코드 변경 후 CI 및 실기 결과를 기록한다. 새 릴리스 태그 및 공개 배포는 별도 승인된 릴리스 절차에 따라 진행한다.
- 승인된 정기 릴리스에서 `v1.7.5...main` 차이, 서명 목록과 내장 목록 상태, 신규 Windows ZIP, 업데이트 매니페스트 서명, 업데이트/롤백·GUI와 CLI 계약 호환성을 점검한다.

### 완료 기록 템플릿

| 작업 | 담당/날짜 | 커밋/PR | 자동 검사 결과 | 실기 결과/환경 | 남은 항목 |
|---|---|---|---|---|---|
| F-01~08 | 미정 | — | — | — | — |

이번 분석은 공개 GitHub 이력, 저장소 소스·테스트·문서, 기존 CI 및 서명 목록을 바탕으로 했다. 실행한 새로운 Windows 빌드나 한글 실기 시험은 없고, 계획 문서 작성만 수행했다. 추가 검증이 완료되기 전에는 #3의 온라인 지원을 현재 상태로 유지한다.
