# 한글 버전별 호환성

자동 저장 유지와 HWPX 내보내기를 포함해 검증 목록(`HwpBuildCatalog.Verified`)에 등록된 빌드는 다음 세 개입니다.

- **한글 2018 `10.0.0.14945` x86** (2026년 12월 4일, 런처 v1.5.0+). [아래 절](#한글-2018-100014945-실설치본-검증)을 참고하세요.
- **한글 2022 교육기관용 `12.0.0.4645` x86** (2026년 11월 29일)
- **한글 2024 기관용 `13.0.0.4288` x86** (2026년 12월 4일, 2026-11 업데이트 빌드). 대상 메서드가 `Hwp.HwpEditorFrame`으로 옮겨진 빌드입니다. [아래 절](#한글-2024-13004288-실설치본-검증)을 참고하세요.

**한글 2020 교육기관용 `11.0.0.9172`**의 제보 빌드도 기존 HWP 편집 저장 유지가 확인되어 온라인 검증 목록 원본에 등록했습니다. 내장 `Verified`와는 별도로, 서명된 목록의 갱신과 파일 식별값·구조 일치가 필요합니다. [제보 검증 기록](#한글-2020-11009172-교육기관용-사용자-실기-제보)을 참고하세요.

같은 PC에서 업데이트 전 **한글 2024 `13.0.0.711`**도 확인했습니다. 이 빌드에는 기관용 HWPX 강제 저장 코드가 없어 런처가 일반 모드로 엽니다. [아래 절](#한글-2024-1300711-실설치본-확인)을 참고하세요.

## 요약

| 상황 | HWP로 저장하는 방법 | 이 런처 필요 여부 |
|---|---|---|
| 일반판(개인·기업) 2014 VP·NEO·2018·2020·2022·2024 | [도구] → [환경 설정] → [파일] → **다음 형식으로 파일 저장**에서 HWP 선택 | 필요 없음 |
| 교육기관용 2022 `12.0.0.4645` | 일반 실행에서 로컬 HWP 저장이 HWPX로 전환됨 | 자동 저장 유지 실기 검증 |
| 공공기관용 2022 | 검증한 교육기관용 바이너리에 공공기관 판정 분기도 있음 | 공공기관용 설치본의 빌드와 실제 저장 결과 확인 필요 |
| 교육기관용 2020 `11.0.0.9172` (제보 빌드) | 기존 HWP 편집 저장에서 ON은 HWP 유지, OFF는 HWPX 전환 | 온라인 목록 등록 · 서명된 목록 및 파일 식별값 일치 시 적용 |
| 미등록 2018·2020·2024 빌드 (2026-11 업데이트 이후) | HWPX가 저장됐다면 **[HWPX → HWP 변환…]** 시도 | 자동 저장 유지는 구조가 맞을 때 실험 모드로 시도 |
| 2024 `13.0.0.711` (업데이트 전) | 기관용 강제 전환 코드 없음. [환경 설정] → [파일]에서 HWP 선택 | 필요 없음(런처는 확인 없이 일반 모드로 엶) |
| 기관용 2024 `13.0.0.4288` (2026-11 업데이트) | 일반 실행에서 로컬 HWP 저장이 HWPX로 전환됨 | 자동 저장 유지 실기 검증 |
| 기관용 2024의 다른 업데이트 빌드 | HWPX가 저장됐다면 **[HWPX → HWP 변환…]** 시도 | 자동 저장 유지는 구조가 맞을 때 실험 모드로 시도 |

공공기관·교육기관에서는 HWPX 사용이 기관·정부 정책일 수 있습니다. 먼저 소속 기관의 문서 정책을 확인하세요.

## 공개 자료로 확인한 사실

- **일반판 설정:** 한컴 FAQ는 [도구] → [환경 설정] → [파일] 탭의 "다음 형식으로 파일 저장"에서 HWP/HWPX를 고를 수 있다고 안내합니다. 새로 설치하면 기본값은 HWPX입니다. 기존 설치본은 업데이트 뒤에도 HWP가 기본이고 HWPX 권고 메시지가 표시됩니다. 자동 변환은 하지 않는다고 설명합니다. [한컴 FAQ 2784](https://www.hancom.com/support/faqCenter/faq/detail/2784)
- **2021년 패치**는 2014 VP·NEO·2018·2020의 신규 설치에서 HWPX를 기본으로 제시했습니다. HWP도 선택할 수 있다고 안내합니다. 2024 도움말에도 HWP/HWPX 기본 형식 선택이 있습니다. [한컴 2021년 정기 패치 공지](https://www.hancom.com/news/notice/detail/10924?type=notice) [한글 2024 파일 환경 설정](https://help.hancom.com/hoffice130/ko-KR/Hwp/file/options/options%28file%29.htm)
- **2026년 11월 공공기관용 전환:** 한컴은 공공기관용 '한글'에 HWPX 기본 저장을 적용한다고 발표했습니다. 2018부터 시작해 2020·2022·2024와 최신 버전까지 2026년 11월 26일까지 순차 업데이트하며, 업데이트 뒤에는 별도 설정 없이 새 문서가 HWPX로 저장됩니다. HWP 문서 일괄 변환기도 함께 공급합니다. 기사들은 HWP 선택이 계속 가능한지, 교육기관용도 대상인지는 다루지 않았습니다. [아이뉴스24](https://m.inews24.com/v/2029648), [테크월드](https://www.epnc.co.kr/news/articleView.html?idxno=410224), [콕스뉴스](https://www.coxnews.co.kr/news/articleView.html?idxno=6918)
- **2024의 구성:** 한컴 오류 FAQ는 2024 설치에 .NET Framework가 필요하다고 안내합니다. `Office 2024\HOffice130\Bin\HncOfficeModule.dll`도 언급합니다. 이 DLL은 2022 `Hwp.exe`가 에디션 판정에 쓰는 어셈블리와 이름이 같습니다. 2024 `13.0.0.711` 설치본에서 확인해 보니 이 DLL에는 에디션 판정 메서드(`IsEducationProduct`·`IsGovernmentProduct`)가 없었습니다. [한컴 FAQ 3285](https://m.hancom.com/support/faqCenter/faq/detail/3285)

한컴의 2026년 11월 업데이트 안내에는 다음 한글 빌드의 HWPX 저장 개선이 명시돼 있습니다. 이 환경에서 한컴 다운로드 센터의 패치 파일 URL은 오류 페이지로 연결됐습니다. 아래 표의 빌드 중 2018·2022·2024는 실설치본 검증을 마쳤고, 2020 교육기관용은 사용자 실기 제보를 바탕으로 온라인 검증 목록에 등록했습니다. 그 밖의 에디션·업데이트 빌드는 실제 저장 동작 확인이 필요합니다.

| 배포일 | 한글 빌드 | 공식 업데이트 안내 |
|---|---|---|
| 11월 17일 | 2018 `10.0.0.14945` | [2018](https://help.hancom.com/updates/hoffice100/ko-KR/HOffice2018_update.htm) |
| 11월 19일 | 2020 `11.0.0.9172` | [2020](https://help.hancom.com/updates/hoffice110/ko-KR/HOffice2020_update.htm) |
| 11월 23일 | 2022 `12.0.0.4645` | [2022](https://help.hancom.com/updates/hoffice120/ko-KR/HOffice2022_update.htm) |
| 11월 25일 | 2024 `13.0.0.4288` | [2024](https://help.hancom.com/updates/hoffice130/ko-KR/HOffice2024_update.htm) |

## 실제 설치 경로 확인

아래는 Windows 기본 설치 경로의 예입니다. 런처는 한컴 설치 레지스트리, HWP·HWPX 파일 연결, 실행 중인 한글, 시작 메뉴 바로가기를 확인합니다. 레지스트리가 알려준 설치 폴더와 고정 드라이브의 한컴 폴더에서는 일정 깊이까지 실행 파일을 찾습니다. 여러 설치본이 나오면 목록에서 선택할 수 있습니다.

직접 지정할 때는 `Hwp.exe`, 한글 바로가기 또는 설치 폴더를 선택하거나 경로를 붙여넣습니다. 지정한 경로가 사라지면 바로가기와 문서 더블클릭은 런처에서 새 경로를 고르도록 안내합니다. 다른 설치본이 이미 실행 중이면 그 창에 문서를 보내기 전에 종료를 안내합니다. 자동 탐지로 돌아가려면 **[자동 선택]**을 누릅니다.

| 버전 | 기본 경로 예 | 확인 근거 |
|---|---|---|
| 2018 | `C:\Program Files (x86)\HNC\Office 2018\HOffice100\Bin\Hwp.exe` | [한글 2018 도움말](https://help.hancom.com/hoffice100/ko-KR/Hwp/table/autofill/table%28autofill_content%29_custom.htm) · [한컴디벨로퍼 포럼](https://forum.developer.hancom.com/t/c/666) |
| 2020 | `C:\Program Files (x86)\HNC\Office 2020\HOffice110\Bin\Hwp.exe` | [한컴디벨로퍼 답변](https://forum.developer.hancom.com/t/c/666) |
| 2022 | `C:\Program Files (x86)\HNC\Office 2022\HOffice120\Bin\Hwp.exe` | 로컬 설치본 확인 |
| 2024 | `C:\Program Files (x86)\HNC\Office 2024\HOffice130\Bin\Hwp.exe` | [한컴디벨로퍼 답변](https://forum.developer.hancom.com/t/topic/3068) · [한컴 지원 FAQ](https://m.hancom.com/support/faqCenter/faq/detail/3285) |

한컴 지원 FAQ는 2024에서 `Office 2024\WindowsDesktopOffice\Bin`의 구성 요소도 언급합니다. 런처는 이 폴더에 실행 가능한 `Hwp.exe`가 있을 때도 목록에 표시합니다. 2018·2020·2024의 경로는 테스트 파일로 각각 재현했고, 2022는 실제 설치본으로 확인했습니다. 2024 체험판 다운로드도 패치 파일과 마찬가지로 이 환경에서 오류 페이지로 연결됐습니다. [한컴 지원 FAQ](https://m.hancom.com/support/faqCenter/faq/detail/3285) · [2024 체험판 안내](https://www.hancom.com/support/faqCenter/faq/detail/3100)

### 2024 오류 제보에 필요한 정보

한컴은 일부 2024 빌드에서 .NET의 interop 어셈블리를 통해 오토메이션을 호출할 때 오류를 확인했고, `HWPFrame.HwpObject.2`의 동적 호출을 안내했습니다. 앱의 내보내기는 등록된 COM 서버를 동적으로 호출하고, 변환에 성공하면 그 서버의 `Version`을 표시합니다. 이 포럼 사례가 이 프로젝트에 접수된 오류와 일치하는지는 제보 빌드와 발생 단계로 대조해야 합니다. [한컴디벨로퍼 2024 오토메이션 오류 답변](https://forum.developer.hancom.com/t/topic/2115)

- **한글 열기 또는 저장 유지**에서 오류가 나면 런처에 표시되는 실행 파일 경로, 빌드 버전, 오류 문구 및 가능하면 실행 로그를 확인하세요. `list`의 `installations[].reason`에는 저장 유지 판정이 나옵니다.
- **HWPX를 HWP로 내보내기**에서 오류가 나면 오류 문구의 단계와 HRESULT, `list`의 `automation` 항목을 확인하세요. 내보내기는 Windows에 등록된 오토메이션을 쓰므로 선택한 실행 파일과 오토메이션 등록 경로가 다를 수 있습니다. [한컴디벨로퍼 오토메이션 경로 안내](https://forum.developer.hancom.com/t/c/666)

## HWPX 파일 내보내기

런처에서 **[HWPX → HWP 변환…]**을 눌러 이미 저장된 HWPX 문서를 새 HWP 파일로 내보낼 수 있습니다. Windows에 등록된 `HWPFrame.HwpObject`가 HWPX를 열고 HWP 바이너리를 반환해야 합니다. 한컴에 따르면 HWPX 필터는 2010 SE+부터 제공되며, 하위 호환성 개선은 2014 VP부터 반영됐습니다. 이 정보는 파일 필터에 관한 것이며 런처의 내보내기 실기 검증 범위는 한글 2022 교육기관용과 한글 2024(`13.0.0.711`, `13.0.0.4288`)입니다. [한컴 HWPX FAQ](https://www.hancom.com/support/faqCenter/faq/detail/2784) [한컴 오토메이션 개발 가이드](https://developer.hancom.com/hwpautomation)

내보내기는 한글을 모두 닫은 상태에서 시작합니다. 한글이 파일 접근 승인을 표시하면 해당 창에서 처리합니다. 여러 한글이 설치된 경우 Windows에 오토메이션으로 등록된 한글이 변환합니다. 런처는 오토메이션이 반환한 데이터에서 HWP 5 서명·버전과 `DocInfo`를 확인한 뒤 새 이름으로 저장합니다. 원본과 같은 이름의 기존 출력 파일은 각각 보존됩니다. [한컴 HWP 5 형식 명세](https://www.hancom.co.kr/support/downloadCenter/hwpOwpml)

## 한글 2022 교육기관용의 실제 동작 (정적 분석)

설치된 `Hwp.exe`(`12.0.0.4645`, SHA-256 `8211F34E…CDD4`)는 x86 전용 .NET Framework 4 WPF 앱입니다. `PresentationFramework`를 참조하고, `HwpAppModule`·`HncOfficeModule`·`HwpEngineWrapper` 어셈블리로 문서 엔진을 부릅니다.

저장 흐름은 `HwpFrame::DoSaveDocument`와 `DoSaveActiveDocument`에서 시작합니다. 한컴 실행 파일은 수정하지 않고 IL을 읽기만 했습니다.

```text
DoSaveDocument
  ├─ ConvertToHwpxPath(ref path, ref format)   ← 이 런처가 false를 돌려주게 하는 메서드
  ├─ HwpFrameProxy.SaveDocument(path, format)
  └─ (전환됐으면) ShowHwpxConvertedMessage → "IDS_HwpxConvertDoneMsg" 메시지 상자
```

`ConvertToHwpxPath`는 아래 조건을 **모두** 만족할 때만 경로를 `GetUniqueHwpxPath`로 바꾸고 형식을 `"HWPX"`로 고친 뒤 `true`를 돌려줍니다.

1. 경로가 비어 있지 않고 `.hwp`로 끝난다.
2. 형식이 `"HWP30"`(한글 3.0 형식)이 아니다.
3. 가상 파일(VFS)이 아니고 로컬 파일 URI다.
4. `HncCertificationProxy.IsGovernmentProduct()` 또는 `IsEducationProduct()`가 참이다.

나머지 경우는 모두 `false`입니다. 따라서 다음 두 가지가 성립합니다.

- 교육기관용·공공기관용에서는 사용자가 [다른 이름으로 저장]에서 HWP를 골라도 `.hwpx`로 저장됩니다. 환경 설정의 기본 형식과 관계없는 별도 분기입니다.
- 이 런처가 `false`를 돌려주는 것은 **일반판에서 이 메서드가 하는 동작과 같습니다.** 저장 엔진·형식 처리 자체는 건드리지 않습니다.

## 다른 버전에 적용하기 위한 조건

1. `Hwp.exe`에 CLR 헤더가 있다(.NET 어셈블리). `Hwp.exe`가 네이티브 실행 파일이고 옆에 `Hwp.runtimeconfig.json`과 `Hwp.dll`이 있으면(.NET apphost) `Hwp.dll`을 분석하지만, 적용하지는 않고 `managed-apphost-unsupported`로 알린다.
2. x86 전용(`32BITREQUIRED`)이다. 64비트 .NET 빌드는 배포 폴더의 `profiler\x64\HwpSaveHookProfiler.dll`이 있을 때 실험 적용(빌드별 승인 또는 고급 설정 스위치)으로만 시도한다.
3. `Hwp.HwpFrame` 또는 `Hwp.HwpEditorFrame`(2024 `13.0.0.4288`) 중 정확히 한 곳에 `instance bool ConvertToHwpxPath(string&, string&)`가 있다. 두 타입 어디에도 없으면 `Hwp` 네임스페이스의 모든 최상위 타입에서 찾는다(`targetFoundByScan`). 어느 경우든 두 곳 이상에서 찾으면 저장 경로를 정할 수 없어 적용하지 않는다.
4. 그 메서드가 위와 같은 의미다(에디션 조건에서만 경로를 HWPX로 바꾼다).
5. `GetUniqueHwpxPath`를 부르는 메서드가 대상 메서드 하나뿐이고, 변환 안내 `ShowHwpxConvertedMessage`를 부르는 메서드는 모두 대상 메서드도 부른다. 다른 메서드가 HWPX 경로를 만들거나, 대상을 거치지 않고 변환 안내를 띄우면 대상만 막아서는 HWPX 저장을 막지 못하므로 `additional-conversion-path`로 적용하지 않는다(`inspect`의 `additionalConversionCallers`).

1~3번과 5번은 런처가 자동으로 확인합니다. 4번은 **IL 지문**으로 정적으로 좁힙니다. 메서드 본문의 호출 대상에 에디션 판정(`IsGovernmentProduct` 또는 `IsEducationProduct`)과 `GetUniqueHwpxPath`가 모두 있어야 합니다. 없으면 `target-semantics-differ`로 적용하지 않습니다. IL 지문이 맞아도 저장 결과는 실기 시험으로 확인해야 합니다. 검증한 세 빌드 중 실설치본으로 확인한 2024 `13.0.0.4288`은 5번 조건을 만족합니다(다른 호출자 없음).

### 버전별 검증 범위

| 버전 | `Hwp.exe` 구조·저장 분기 | 설치 탐지 | 실제 저장·내보내기 |
|---|---|---|---|
| 2018 `10.0.0.14945` | .NET WPF x86, `Hwp.HwpFrame::ConvertToHwpxPath`(`0x060007BA`) 및 IL 지문 일치 확인 | 실설치본(`HOffice100`) 탐지 · `Verified` 등록(v1.5.0+) · 프로파일러 연결 및 실기 동작 확인 | `export-hwp` 대화형 승인 및 복합 서식은 환경별 추가 확인 권장 |
| 2020 교육기관용 `11.0.0.9172` (제보 빌드) | managed · `Hwp.HwpFrame::ConvertToHwpxPath` (`0x06000821`), `compatible: true` 제보 | `HOffice110` 경로 재현 · 온라인 목록 원본 등록 | 기존 HWP 편집 저장 유지 및 자가 진단 통과, OFF 대조군 HWPX 전환(사용자 제보); 내보내기 등 미시험 |
| 2022 교육기관용 `12.0.0.4645` | .NET WPF x86, `ConvertToHwpxPath` 확인 | 실설치본 | 저장 유지 및 내보내기 검증 |
| 2022 공공기관용 및 다른 빌드 | 교육기관용 바이너리에 공공기관 조건이 포함됨 | `HOffice120` 경로 | 에디션별 실설치본 필요 |
| 2024 `13.0.0.711` (초기 배포본) | .NET WPF x86. `ConvertToHwpxPath`·에디션 판정 없음 → `no-forced-hwpx` | 실설치본(2022와 함께 설치) | 내보내기 검증. 저장 유지는 필요 없음 |
| 2024 기관용 `13.0.0.4288` | .NET WPF x86, `Hwp.HwpEditorFrame::ConvertToHwpxPath` 확인. IL 지문 2022와 같음 | 실설치본(2022와 함께 설치) | 저장 유지 및 내보내기 검증 |

2026년 11월 29일에 2022 교육기관용의 실제 편집 저장을 다시 비교했습니다. ON에서는 편집 내용이 기존 HWP 5 파일에 기록됐고 같은 실행의 로그에서 ReJIT 적용과 컴파일 성공이 확인됐습니다. OFF에서는 원래 HWP의 SHA-256이 유지됐고 별도 HWPX가 만들어졌습니다. ON에서 기존 HWPX를 편집해 저장했을 때는 HWPX 형식이 유지됐습니다. 시험 전후 `Hwp.exe`의 SHA-256도 같았습니다. 한글 두 문단과 굵은 글씨가 포함된 HWPX는 내보낸 HWP와 각각 다시 열어 본문과 굵은 서식이 유지되는 것을 확인했습니다.

한컴 업데이트로 `Hwp.exe`의 SHA-256이 바뀌면 런처가 새 바이너리의 구조를 다시 검사합니다. 실험 모드는 위 다섯 조건을 충족한 빌드에서 시도할 수 있습니다. 업데이트 뒤에는 `inspect`로 다시 확인하세요.

## 한글 2024 13.0.0.711 실설치본 확인

2026년 12월 4일에 `C:\Program Files (x86)\HNC\Office 2024\HOffice130\Bin\Hwp.exe`를 읽기 전용으로 확인했습니다. 같은 PC에 한글 2022 교육기관용도 설치되어 있습니다.

| 항목 | 값 |
|---|---|
| 파일 버전 | `13.0.0.711` (파일 날짜 2023-11-06, 2026-11 업데이트 전) |
| SHA-256 | `C4704AF9EDEF6E900691370BE145F9AC5F6A5BB443F32D746EC0159050296CF9` |
| 구조 | .NET Framework 4 (`v4.0.30319`) x86, MVID `66be56ab-4608-48c8-bb43-66a3c4f3b660` |
| `Hwp.HwpFrame::ConvertToHwpxPath` | 없음 |
| `GetUniqueHwpxPath`·`IsEducationProduct`·`IsGovernmentProduct` | `Hwp.exe`, `HncOfficeModule.dll`, 같은 폴더의 다른 실행 파일·DLL 어디에도 없음 |
| `list` 판정 | `no-forced-hwpx`. 자동 선택은 검증 빌드인 2022 |
| 오토메이션 등록 | 2024 설치 후 `HWPFrame.HwpObject`가 2024 `Hwp.exe`를 가리킴 |

정리하면 이 빌드에는 2022 교육기관용처럼 [다른 이름으로 저장]에서 HWP를 골라도 HWPX로 바꾸는 분기가 없습니다. 저장 형식은 한글의 기본 저장 형식 설정을 따릅니다. 한컴 안내대로 새로 설치하면 기본값이 HWPX일 수 있으니 [도구] → [환경 설정] → [파일]에서 HWP를 고르세요.

**오토메이션 내보내기:** 2024 오토메이션으로 두 문단짜리 HWPX를 만든 뒤 `hwp-save-hook export-hwp`로 변환했습니다. 3.1초 걸렸고, 런처의 HWP 5 서명·`DocInfo` 검사를 통과했습니다. 결과 HWP를 다시 열었을 때 두 문단의 본문이 그대로였습니다. 내보내기 뒤 한글 프로세스는 남지 않았습니다.

**확인하지 못한 것:** 한글 2024 창에서 실제로 편집하고 저장한 결과(UI 저장 경로)는 이 빌드에서 확인하지 않았습니다. 같은 설치본을 `13.0.0.4288`로 업데이트한 뒤의 결과는 다음 절에 있습니다.

## 한글 2024 13.0.0.4288 실설치본 검증

2026년 12월 4일에 위 2024 설치본을 한컴 최신 패치로 업데이트한 뒤 다시 확인했습니다. 업데이트 직후 런처(수정 전)는 이 빌드를 `target-not-found`로 판정했습니다. 앞 절의 강제 변환 흔적 검사가 `forcedHwpxCode: true`를 내 일반 실행 확인 창은 유지됐습니다.

| 항목 | 값 |
|---|---|
| 파일 버전 | `13.0.0.4288` |
| SHA-256 | `9F2C3A45081AD3738FF20777D755ABF22EEA1AD2139AB9CC7678516151352E49` |
| 구조 | .NET Framework 4 (`v4.0.30319`) x86, MVID `e2943e61-628f-44f5-ba85-699e36a2a293` |
| 대상 메서드 | `Hwp.HwpEditorFrame::ConvertToHwpxPath`, 토큰 `0x0600008D`, 시그니처 `20 02 02 10 0E 10 0E` (2022와 같음) |
| 호출 순서(IL 지문) | `IsNullOrEmpty` → `EndsWith` → `Equals` → `IsVfsFile` → `Uri.TryCreate` → `get_IsFile` → `HncCertificationProxy` 생성 → `IsGovernmentProduct` → `IsEducationProduct` → `GetUniqueHwpxPath` (2022와 같음) |
| 저장 흐름 | `HwpEditorFrame::DoSaveDocument`·`DoSaveActiveDocument`가 이 메서드를 부르고, 전환되면 `ShowHwpxConvertedMessage`를 띄움 |
| `Hwp.HwpFrame::ConvertToHwpxPath` | 없음 (2022 위치에서 옮겨짐) |

**런처 수정:** 판정기(`HwpBuildInspector.TargetTypeNames`)와 프로파일러(`Target.h`의 `TARGET_TYPE_NAMES`)가 `Hwp.HwpFrame`과 `Hwp.HwpEditorFrame`을 모두 찾습니다. 두 곳 모두에 있으면 적용하지 않습니다. 이 빌드의 SHA-256·MVID·토큰을 `HwpBuildCatalog.Verified`와 `VERIFIED_TARGETS`에 추가해 실험 스위치 없이 verified 모드로 적용합니다.

**실기 시험** (시험 파일은 임시 폴더의 사본, `Hwp.exe` SHA-256은 시험 전후 동일)

| 시험 | 결과 |
|---|---|
| ON(compatible 모드, 카탈로그 추가 전): 기존 HWP 5 문서를 편집하고 Ctrl+S | 로그 `request-accepted` → `il-installed` → `compiled`. 같은 `.hwp`에 저장되고(13,312 → 25,088바이트) CFB·`HWP Document File` 서명 유지. `.hwpx` 생성 없음, 전환 안내 없음 |
| OFF(후킹 없음): 같은 문서 사본을 편집하고 Ctrl+S | "현재 문서(*.hwp)를 개방형 문서 형식(*.hwpx)으로 저장했습니다" 안내. 원본 `.hwp`의 SHA-256 유지, 별도 `.hwpx` 생성 → 이 설치본은 강제 전환 대상 에디션 |
| ON: 기존 HWPX 문서를 편집하고 Ctrl+S | `.hwpx`에 그대로 저장되고 HWPX 구조 유지. 로그 `compiled` |
| ON(verified 모드, 카탈로그 추가 후) | `build-hash-match`, 로그 `mode=verified`, `ModuleLoadFinished: verified target module`, `request-accepted` |
| 오토메이션 내보내기 | `HWPFrame.HwpObject`가 `13.0.0.4288`을 가리킴. `export-hwp` 3초, 다시 열어 두 문단 본문 일치 |

**2026-12-17 재시험** (같은 SHA-256 설치본, 런처 v1.7.6 소스 빌드의 CLI `launch`/`self-test`, verified 모드 `build-hash-match`. 문서는 임시 폴더의 시험 사본이며 저장 조작은 사람이 직접 했고, 판정은 `verify`·SHA-256·ReJIT 로그로 했습니다)

| 시험 | 결과 |
|---|---|
| ON: 새 문서 첫 저장(`Ctrl+S`) | 저장 창의 기본 파일 형식은 `한글 표준 문서 (*.hwpx)`. 그대로 저장하면 HWPX(사용자 선택 존중), `한글 문서 (*.hwp)`를 고르면 HWP 5이고 `.hwpx` 미생성. 저장 시점에 `compiled` |
| ON: 기존 HWP에 굵은 글씨·표·그림을 넣고 `Ctrl+S` | HWP 5 유지, `.hwpx` 미생성, 변환 감지 없음. 다시 열어 굵은 글씨·표·그림 유지 확인(재열기 후 해시 불변) |
| ON: 기존 HWP 편집 후 `Ctrl+S` | HWP 5 유지, `.hwpx` 미생성, `compiled` |
| ON: 기존 HWPX 편집 후 `Ctrl+S` | HWPX 유지, 같은 이름 `.hwp` 미생성 |
| ON: 기존 HWP에서 `Alt+V` | 저장 창 기본 형식이 `한글 문서 (*.hwp)`. 그대로 저장하면 HWP 5, `.hwpx` 미생성 |
| ON: HWPX 문서에서 `Alt+V`로 HWP 선택 | HWP 5 |
| ON: HWP 문서에서 `Alt+V`로 HWPX 명시 선택 | HWPX, 원본 `.hwp` SHA-256 유지 |
| OFF(`--force-no-hook`): 기존 HWP 편집 후 `Ctrl+S` | 원본 `.hwp` SHA-256 유지, 별도 `.hwpx`(HWPX) 생성 → 강제 전환 재현 |
| CLI `self-test` | `passed`(종료 코드 0), 통과한 사본 폴더 삭제. 한글(`HncOfficeEngine.dll`)이 콘솔에 `Unable to open file.`을 수십 줄 써서 CLI 출력의 JSON 앞에 섞임(판정에는 영향 없음) |
| 오토메이션 내보내기 | 이 PC에는 `HWPFrame.HwpObject`가 등록되어 있지 않아 미실시 |

미실시: 탐색기 더블클릭 연동 경로, GUI [저장 자가 진단…] 화면, 오토메이션 내보내기. 서식 문서 시험에서는 `compiled`(10:05:31)와 파일의 마지막 저장 시각(10:06:01)이 약 30초 차이 났습니다. 저장을 두 번 했는지, 대상 메서드가 다른 동작에서 먼저 불렸는지는 구분하지 못했습니다. `compiled`는 대상 메서드가 처음 불릴 때 한 번만 남으므로 저장 시각의 근거로 쓰지 않습니다([후속 계획 F-08](PR-ISSUE-FOLLOWUP-2026-12-16.md#f-08--조건부-실기사용성-개선)).

### 정적 분석으로 확인한 변환 조건과 저장 경로

2026년 12월 10일에 REA(`rea-agents` 7.0.0, `inspect-managed-members`)로 이 빌드의 `Hwp.HwpEditorFrame`·`HwpFrame`·`HwpFrameEngine`·`HwpFrameUtil`과 `HwpEditorFrame`의 중첩 클래스 2개, `HncOfficeModule.dll`의 `HncCertificationProxy`를 IL 단위로 읽었습니다. 실행하지 않은 정적 분석입니다. 어셈블리 전체의 메서드 분석은 분석 도구의 용량 제한으로 하지 못했고, 변환 관련 이름은 `Bin` 폴더의 파일을 바이트 검색해 `Hwp.exe`에만 있음을 확인했습니다.

- **변환 조건.** `ConvertToHwpxPath`는 다음을 모두 만족할 때만 경로를 `.hwpx`로, 형식을 `HWPX`로 바꾸고 true를 돌려줍니다: 경로가 `.hwp`로 끝남(대소문자 무시), 형식이 `HWP30`이 아님, 가상 파일(VFS)이 아님, 로컬 파일(`Uri.IsFile`), 공공기관용 또는 교육기관용 에디션. 에디션 판정은 `HncOfficeModule.dll`을 거쳐 네이티브 코드에서 정해져 정적으로 읽을 수 없습니다.
- **저장 경로.** `SaveExecute`·`SaveAsExecute`·`SaveAsDocument`·`SaveActiveDocument`는 모두 `DoSaveDocument`나 `DoSaveActiveDocument`를 거치고, 이 둘은 맨 앞에서 `ConvertToHwpxPath`를 항상 부릅니다. 그래서 정상적으로 저장하면 대상 메서드가 반드시 실행되고, 로그에 `compiled`가 남습니다. 저장 자가 진단은 이 기록이 없으면 통과로 보지 않습니다.
- **false를 돌려줄 때.** 경로·형식은 참조 인자이므로 원래 값 그대로 `SaveDocument`에 넘어가 HWP로 저장됩니다.
- **변환 안내.** `ShowHwpxConvertedMessage`는 `DoSaveDocument`(저장 성공 && 변환)와 `DoSaveActiveDocument`(변환 분기에서 저장 성공)에서만 불립니다. 사용자가 직접 HWPX로 저장하면 경로가 `.hwpx`라 `ConvertToHwpxPath`가 false를 돌려주므로 안내도, 프로파일러의 변환 감지도 일어나지 않습니다. 프로파일러는 인라이닝과 NGEN 이미지를 끄므로 안내 메서드의 JIT가 빠지지 않습니다.
- **다른 호출자.** `ConvertToHwpxPath`·`GetUniqueHwpxPath`·`ShowHwpxConvertedMessage`는 모두 private이며, `GetUniqueHwpxPath`를 부르는 곳은 `ConvertToHwpxPath`뿐입니다. 중첩 클래스는 이 메서드들을 부르지 않습니다.

- **다른 파일.** 설치 폴더(`HOffice130`)의 실행 파일·DLL 352개를 바이트 검색하면, 에디션 판정(`IsGovernmentProduct`·`IsEducationProduct`)이나 변환 안내를 참조하는 파일은 `Hwp.exe`·`HncOfficeModule.dll`·`HncOfficeEngine.dll`·`Hnc.Foundation.UI.dll` 넷뿐입니다.
  - `HncOfficeEngine.dll`(네이티브)은 `HncOfficeUtil::HncCertification::IsGovernmentProduct`·`IsEducationProduct`를 내보내는 에디션 판정 구현이며, `hwpx` 문자열이 ASCII·UTF-16 모두 없습니다. 내보내기 표는 REA `inspect-native-exports`로 확인했습니다.
  - `HncOfficeModule.dll`의 `HncCertificationProxy`는 그 네이티브 구현을 부르는 얇은 래퍼입니다.
  - `Hnc.Foundation.UI.dll`은 `LauncherManager.GetDataFromOptionInfo`(시작 화면 옵션)에서 리플렉션으로 `IsGovernmentProduct`를 한 번 읽을 뿐 저장과 관계가 없습니다.
  - 따라서 이 빌드에서 에디션에 따라 HWPX로 바꾸는 코드는 `ConvertToHwpxPath` 하나입니다. 다른 파일이 에디션 판정을 서수(ordinal)로만 가져오는 경우는 이 검색으로 찾을 수 없습니다.

에디션 표기(교육기관용·공공기관용)는 바이너리에서 읽지 않았습니다. OFF에서 강제 전환이 일어났으므로 둘 중 하나이며, 카탈로그에는 "한글 2024 기관용"으로 적었습니다. 새 문서 첫 저장(HWP 선택)과 표·그림·굵은 글씨 서식 문서 저장은 2026년 12월 17일 재시험에서 확인했습니다(위 표 참고).

## 한글 2018 10.0.0.14945 실설치본 검증

2026년 12월 4일에 `C:\Program Files (x86)\HNC\Office 2018\HOffice100\Bin\Hwp.exe`를 정적 분석(런처 `inspect`, `rea-agents`, `ilspycmd`) 및 프로파일러 연결 실행으로 확인했습니다.

| 항목 | 값 |
|---|---|
| 파일 버전 | `10.0.0.14945` |
| SHA-256 | `27AEE96D30815EEAE70320BED5EFD399967D502C0E6F7A836948D1F6542DBB63` |
| 구조 | .NET Framework 4 (`v4.0.30319`) x86, MVID `6162895f-bfd6-49f9-8f29-9083891a305e` |
| 대상 메서드 | `Hwp.HwpFrame::ConvertToHwpxPath`, 토큰 `0x060007BA`, 시그니처 `20 02 02 10 0E 10 0E` |
| 호출 순서(IL 지문) | `IsNullOrEmpty` → `EndsWith` → `Equals` → `TryCreate` → `get_IsFile` → `HncCertificationProxy` 생성 → `IsGovernmentProduct` → `IsEducationProduct` → `GetUniqueHwpxPath` (VFS 분기 없이 2022와 동일 의미) |
| 저장 흐름 | `HwpFrame::DoSaveDocument`(`0x060007BC`)·`DoSaveActiveDocument`(`0x060007BD`)가 이 메서드를 부르고, 전환되면 `ShowHwpxConvertedMessage`(`0x060007BB`)를 띄움. `HwpAppModule100.dll`은 C++/CLI 프록시만 담당 |
| 에디션 모듈 | 같은 폴더의 `HncOfficeModule100.dll`(2022/2024의 `HncOfficeModule.dll`에 대응). `HwpBuildInspector.DetectForcedHwpxCode`가 `HncOfficeModule*.dll`도 함께 찾도록 보강함 |
| `list`·`inspect` 판정 | `verified` (`build-hash-match`, 런처 v1.5.0+ 기본 적용). 오토메이션(`HWPFrame.HwpObject`) `Registry32` 등록 확인 |
| 프로파일러 연결 | x86 `HwpSaveHookProfiler.dll` 로드, `ModuleLoadFinished`, `RequestReJIT(hr=0x00000000)`, `ReJITState: token=0x060007BA state=request-accepted` 및 한글 편집기 창 기동 확인 |

사용자 데스크톱 실기 환경에서 한글 2018(`10.0.0.14945`) 동작을 최종 확인해 런처 `v1.5.0`부터 `HwpBuildCatalog.Verified` 및 `profiler/Target.h`(`VERIFIED_TARGETS`)에 정식 검증 빌드로 승격했습니다. 다만 `export-hwp` 파일 접근 승인 응답 및 복합 서식 등은 환경별 추가 확인 대상으로 유지합니다.

## 한글 2020 11.0.0.9172 교육기관용 사용자 실기 제보

2026년 12월 16일 [이슈 #3](https://github.com/twbeatles/HwpLegacySave/issues/3)에서 neulbo27 님이 교육기관용 설치본의 빌드 정보 및 저장 결과를 제공했습니다.

| 항목 | 제보 내용 |
|---|---|
| 파일 버전 | `11.0.0.9172` |
| SHA-256 | `52792738A95F0CCAFF02922BD61EEA31916FB48473EEE5157C4F43C637DF8039` |
| MVID | `912ca112-8d35-4660-b5c9-16d9ae66630a` |
| 대상 메서드 | `Hwp.HwpFrame::ConvertToHwpxPath`, 토큰 `0x06000821` |
| 런처 판정(등록 전) | `managed`, `compatible: true`, `compatible-needs-opt-in` |
| 고정 ON | 기존 HWP 파일을 편집·저장한 뒤 표시 및 저장 파일 형식 확인에 이상 없음 |
| 저장 자가 진단 | 통과 |
| 고정 OFF | 저장 시 HWPX로 전환 |
| 미확인 | 빈 문서 첫 저장, 복합 서식 문서, 기존 HWPX 편집 저장·명시적 형식 선택, HWPX → HWP COM 내보내기 |

제보의 `catalogEntry.source` 값을 [온라인 검증 빌드 목록 원본](../updates/verified-builds.txt)에 반영했습니다. 이번 건은 유지보수자 결정에 따른 개별 등록 예외입니다. 유지보수자가 동일 설치본을 직접 재시험한 것은 아니며, 다른 해시의 한글 2020 빌드나 모든 저장 경로까지 검증된 것으로 간주하지 않습니다. 서명된 온라인 목록을 받은 런처는 SHA-256·MVID·토큰·IL 지문 등 구조 판정을 다시 확인하며, 일치하면 `catalog-hash-match`로 실험 동의 없이 적용합니다. 미확인 항목은 추후 회귀 검증 대상으로 남깁니다. 다음 릴리스의 세부 작업은 [PR·이슈 종합 점검 및 후속 개발 계획](PR-ISSUE-FOLLOWUP-2026-12-16.md)을 참고하세요.

## 런처의 판정 단계

| 판정(`reason`) | 의미 | HWP 모드 |
|---|---|---|
| `build-hash-match` | SHA-256이 검증 목록과 일치 | 적용(verified) |
| `catalog-hash-match` | SHA-256이 서명된 온라인 검증 목록과 일치하고, 파일에서 읽은 MVID·토큰·IL 지문도 목록과 같음 | 적용(compatible, 실험 동의 불필요) |
| `compatible-needs-opt-in` | 검증 목록에 없는 빌드의 시그니처와 IL 지문 일치 | **[이 빌드에 실험 적용]**으로 이 빌드만 승인하거나, **검증되지 않은 한글 버전에도 시도**를 켜야 적용 |
| `compatible-signature` | 위 승인 또는 설정을 켠 상태 | 적용(compatible, 실험) |
| `additional-conversion-path` | 대상 메서드 말고도 `GetUniqueHwpxPath`를 부르는 메서드가 있거나, 대상 메서드를 부르지 않고 `ShowHwpxConvertedMessage`를 부르는 메서드가 있음 | 불가(승인·스위치로도 적용하지 않음) |
| `managed-apphost-unsupported` | `Hwp.exe`가 .NET apphost(`Hwp.dll` 실행) | 불가(CoreCLR 프로파일링 미검증) |
| `unsupported-architecture` | x86이 아닌 .NET 빌드인데 x64 프로파일러가 없거나 ARM64 등 | 불가 |
| `native-build-unsupported` | `Hwp.exe`가 .NET이 아님 | 불가 |
| `no-forced-hwpx` | x86 .NET이고 대상 메서드가 없으며, `Hwp.exe`와 같은 폴더의 `HncOfficeModule*.dll` 어디에도 HWPX 전환·에디션 판정 이름이 없음 | 필요 없음. HWP 저장 유지가 ON이어도 확인 없이 일반 실행 |
| `target-not-found` | .NET이지만 대상 메서드가 없음. HWPX 전환 코드의 흔적이 있거나 에디션 모듈을 읽지 못해 판단할 수 없음 | 불가 |
| `target-semantics-differ` | 이름·시그니처는 같지만 IL 지문(에디션 판정·HWPX 경로 생성)이 다름 | 불가 |

프로파일러도 같은 판정을 한 번 더 합니다. 대상 메서드는 `TARGET_TYPE_NAMES`에서 먼저 찾고, 없으면 런처와 같은 규칙으로 `Hwp` 네임스페이스 전체에서 찾습니다(정확히 한 곳).
- **verified:** MVID·토큰이 `profiler/Target.h`의 `VERIFIED_TARGETS` 한 행과 일치해야 합니다.
- **compatible:** 이름·시그니처로 찾은 토큰이 런처가 넘긴 `HWP_SAVEHOOK_TARGET_TOKEN`과 같아야 하고, `HWP_SAVEHOOK_TARGET_MVID`가 있으면 모듈 MVID도 같아야 합니다(검사한 파일과 로드된 파일이 다르면 적용하지 않음).

불일치하면 아무것도 바꾸지 않고 한글 기본 동작으로 실행됩니다.

## 한컴 업데이트 대응

한컴 자동 업데이트로 `Hwp.exe`가 바뀌어도 HWP 저장이 조용히 깨지지 않도록 다음을 둡니다.

- **빌드 변경 안내.** 설치 경로마다 마지막으로 본 빌드(`%LOCALAPPDATA%\HwpSaveHook\seen-builds.txt`)를 기록합니다. 빌드가 바뀌면 "이전 빌드 → 새 빌드"를 알립니다. 런처 창은 시작할 때 실행 중 한글·업데이트 결과·변환 경고 문구와 함께 보여 주고, 문서 더블클릭은 고정을 적용할 수 없어 묻는 확인 창에 함께 적습니다. 안내는 실제로 보여 준 뒤에만 "알림 완료"로 기록합니다. 확인 창 없이 열린 더블클릭(그대로 고정 적용, HWP 저장 고정 OFF 등)에서는 안내를 남겨 두었다가 다음에 런처 창을 열 때 보여 줍니다. 안내 전에 한 번 더 업데이트되면 처음 이전 빌드 이름을 유지합니다(`seen-builds.txt`의 넷째 칸, v1.7.0의 세 칸 기록은 알림 완료로 읽음).
- **빌드별 실험 적용.** `compatible-needs-opt-in` 빌드는 런처의 **[이 빌드에 실험 적용]**이나 더블클릭 확인 창의 **[예]**로 그 빌드(SHA-256)에만 승인할 수 있습니다(`approved-builds.txt`, 최근 32개). 전역 스위치와 달리 한글이 다시 업데이트되면 새 빌드는 다시 묻습니다. CLI는 `approve-build`/`revoke-build`입니다.
- **일반 모드 확인 1회화.** 미지원 빌드 확인에 답하면 빌드 SHA·선택·시각을 `normal-mode-decision.txt`에 남기고, 60초 안에 같은 빌드를 여는 다른 런처는 확인 창을 다시 띄우지 않습니다. 취소는 공유하지 않으며, 허용값(`open-normal`·`try-build`)이 아니면 기록이 없는 것으로 봅니다. 해당 빌드의 실험 적용을 취소(`RevokeBuild` / `revoke-build`)하면 같은 빌드의 결정 캐시도 함께 지워져 취소 직후 재승인되지 않습니다.
- **실행 중 변환 감지.** 프로파일러는 대상 메서드를 막은 뒤에도 `ShowHwpxConvertedMessage`(HWPX 변환 안내)가 처음 실행(JIT)되는지 지켜봅니다. 실행되면 다른 경로로 HWPX 변환이 일어난 것이므로 로그에 `state=conversion-observed`를 남기고 한글 안에 경고 창을 띄웁니다(`HWP_SAVEHOOK_ALERT=0`이면 창 없이 기록만). 런처는 실행 중이면 바로, 문서 더블클릭처럼 런처가 먼저 끝난 경우에는 다음에 런처를 열 때 알립니다. 변환 안내는 실제로 변환해 저장했을 때만 불리고, 사용자가 직접 HWPX로 저장할 때는 불리지 않습니다(위 13.0.0.4288 정적 분석). `GetUniqueHwpxPath`는 4288에서 대상 메서드 안에서만 불리므로 따로 감시하지 않고, 다른 곳에서 부르면 실행 전에 `additional-conversion-path`로 거릅니다.
- **강제 변환 표지 보강.** 대상 메서드가 없을 때 강제 변환 흔적을 찾는 이름에 `ShowHwpxConvertedMessage`와 리소스 문자열 `IDS_HwpxConvertDoneMsg`를 더했고, ASCII와 UTF-16 모두 찾습니다. `HncCertificationProxy`는 2024 `13.0.0.711`에도 있어 표지로 쓰지 않습니다.
- **저장 자가 진단.** 런처의 **[저장 자가 진단…]**(CLI `self-test --file DOC.hwp`)은 고른 `.hwp`의 복사본을 `%LOCALAPPDATA%\HwpSaveHook\self-test\` 아래에 만들어 HWP 저장 고정으로 엽니다. 사용자가 저장하고 한글을 닫으면 복사본이 HWP 형식인지, 새 `.hwpx`가 생기지 않았는지, 변환 감지 기록이 없는지로 판정합니다. 원본은 바뀌지 않습니다. 이번 실행에서 HWP 저장 고정이 실행된 기록(`compiled`)이 없으면 HWP로 저장됐더라도 통과가 아니라 `hook-not-reached`로 판정합니다. 확인된 저장 경로를 거치지 않았다는 신호이기 때문입니다. `compiled`는 대상 메서드가 처음 불릴 때 한 번 기록되므로 저장 시각과 직접 대조하지는 않습니다(문서를 여는 중에 대상 메서드가 불리는 빌드라면 이 확인이 약해집니다). 한글이 이미 실행 중이거나 고정을 적용할 수 없는 빌드면 사본을 만들지 않고 멈춥니다. 통과하면 사본 폴더를 바로 지우고, 실패 판정의 사본은 확인용으로 남겼다가 14일이 지나면 다음 진단을 준비할 때 지웁니다. 강제 변환은 교육·공공기관용 에디션에서만 일어나므로, 결과 문구에 그 점을 함께 알립니다.
- **서명된 온라인 검증 목록.** 런처 창을 열 때(새 버전 확인 뒤) `updates/verified-builds.json`을 받아 업데이트 매니페스트와 같은 공개키로 서명·만료(180일)를 확인하고, 캐시(`%LOCALAPPDATA%\HwpSaveHook\verified-builds.json`)보다 새로 발급된 것만 저장합니다. 목록에 있는 빌드는 런처를 다시 배포하지 않아도 실험 동의 없이 적용됩니다(`catalog-hash-match`). 이때도 파일에서 읽은 MVID·토큰·IL 지문이 목록과 같아야 하고, 프로파일러는 토큰·MVID를 확인하는 compatible 모드로 동작합니다. 받지 못하면 내장 목록만 씁니다. 문서 더블클릭으로 미지원 빌드를 만나면 목록을 그 자리에서 최대 4초로 한 번 갱신하고, 성공하면 확인 없이 엽니다. 마지막 시도 시각(`catalog-refresh-attempt.txt`, 성공·실패 공통)이 10분 안에 있으면 네트워크 없이 건너뛰어 오프라인에서 매번 기다리지 않습니다.

자가 진단 폴더에 다른 파일이나 하위 폴더가 있으면 그대로 보존합니다. 원본으로 다시 고른 문서가 이전 진단의 작업 폴더에 있으면 그 폴더도 이번 정리에서 건너뜁니다.

## 새 빌드를 검증 목록에 추가하는 방법

1. 해당 한글이 설치된 PC에서 런처의 **[빌드 정보 복사]**를 누릅니다. 실행 파일은 읽기만 하고, 설치 경로는 복사 내용에 포함되지 않습니다. 개발용 CLI도 같은 조립을 씁니다(`hwp-save-hook inspect --hwp Hwp.exe`의 `catalogEntry`; 배포 ZIP에는 CLI가 없습니다).

   `kind`가 `managed`이고 `compatible`이 `true`이면 후보입니다. 다만 이 둘만으로는 x86 실행 파일임이 입증되지 않으므로, `inspect`의 `architecture`·`x86` 값도 함께 확인합니다. `native`이면 지원할 수 없습니다.
2. 일반 실행(OFF)으로 대조군을 먼저 확인합니다. [다른 이름으로 저장]에서 HWP를 골랐을 때 HWPX로 바뀌는지 봅니다. 바뀌지 않으면 그 빌드는 런처가 필요 없습니다.
3. GUI에서 **검증되지 않은 한글 버전에도 시도**를 켜고 [검증 기록](superpowers/specs/2026-11-26-hwp-save-hook-rejit-handoff.md)의 시험을 반복합니다. 빈 문서, 서식 문서, 기존 HWP 편집 저장, 명시적 HWPX 저장, OFF 대조군입니다. 자가 진단 통과 뒤에는 결과 문구의 안내대로 [빌드 정보 복사]를 함께 보내면 목록 추가가 빨라집니다. `tools/inspect_format.py`로 결과 형식을 검사합니다.
4. 통과하면 두 방법 중 하나로 등록합니다. 복사 내용의 `catalogEntry`에 붙여 넣을 줄이 있습니다(구조 판정을 통과한 빌드에만 나옵니다).
   - **런처 배포 없이:** `catalogEntry.source`를 `updates/verified-builds.txt`에 한 줄로 넣고 main에 올립니다. `.github/workflows/publish-builds.yml`이 서명해 `updates/verified-builds.json`을 게시합니다.
   - **다음 릴리스에 내장:** `catalogEntry.csharp`를 `private/save-hook/core/Execution/SaveHookLauncher.cs`의 `HwpBuildCatalog.Verified`에, `catalogEntry.targetH`를 `private/save-hook/profiler/Target.h`의 `VERIFIED_TARGETS`에 넣습니다. 두 곳이 어긋나면 테스트가 실패합니다. 내장 승격은 동일 해시의 실제 x86 CLR 실행 파일에서 `architecture`·MVID·토큰·IL 지문을 직접 확인한 뒤에 진행하고, x64·AnyCPU 빌드는 내장 목록에 추가하지 않습니다. 온라인 목록 원본의 해당 항목은 즉시 삭제하지 않고 유지합니다(기존 릴리스 사용자에게 여전히 필요합니다).
5. 검증 기록 문서에 시험 결과를 남깁니다.

붙여넣기는 [한글 빌드 검증 제보](../.github/ISSUE_TEMPLATE/build-report.yml) 양식을 씁니다. 목록에 들어간 빌드는 문서 더블클릭에서도 온라인 목록 즉석 확인으로 바로 적용되므로, 런처 창을 열지 않는 사용자도 혜택을 받습니다.

### 제보 검토 기준 (L-1 운영 규칙)

- 최소 확인: OFF 대조군 + 자가 진단 통과 + 위 3번의 저장 시험. 자가 진단 결과가 `compatible` 빌드에서 **통과**이고 구조 판정(`compatible: true`)과 `catalogEntry`가 있어야 목록 후보가 됩니다.
- 등록은 제보자 2명 이상의 같은 빌드 보고 또는 유지보수자의 실기 확인 뒤에 합니다. 한 번의 제보만으로 넣지 않습니다.
- 제보만 믿고 넣어도 런처는 구조·지문을 다시 판정하고 프로파일러가 토큰·MVID를 대조하므로, 위험은 "적용됐지만 저장 경로가 다른 빌드"로 한정됩니다. 이때는 실행 중 변환 감지가 안전망이 됩니다.
- 제보 내용에 설치 경로·사용자 이름이 있으면 지우고 등록합니다. [빌드 정보 복사] 출력에는 기본으로 경로가 없습니다.
