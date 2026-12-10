// 대상 식별 상수. 설계 §3·§6.
// 이 프로파일러는 오직 아래 대상에만 작용한다. 식별 불일치면 아무 것도 하지 않는다(fail-safe).
#pragma once

#include <windows.h>

// 프로파일러 COM 클래스 식별자. 런처의 SaveHookLauncher.ProfilerClsid와 반드시 일치.
// {E72ECB74-8EC7-43AE-B9F1-C03CAC1CACD3}
// clang-format off
const CLSID CLSID_HwpSaveHookProfiler =
    { 0xE72ECB74, 0x8EC7, 0x43AE, { 0xB9, 0xF1, 0xC0, 0x3C, 0xAC, 0x1C, 0xAC, 0xD3 } };
// clang-format on

// 대상 메서드: instance bool <대상 타입>::ConvertToHwpxPath(ref string, ref string)
// 토큰은 빌드마다 달라질 수 있어 이름과 시그니처로 찾는다.
// 한글 2022는 Hwp.HwpFrame에, 한글 2024 13.0.0.4288은 Hwp.HwpEditorFrame에 같은 메서드가 있다.
// 런처의 HwpBuildInspector.TargetTypeNames와 같은 목록을 유지한다. 두 타입 이상에서 찾으면 모호하므로 적용하지 않는다.
// 이 목록에서 찾지 못하면 Hwp 네임스페이스(TARGET_TYPE_NAMESPACE_PREFIX)의 모든 최상위 타입을 훑는다.
// 이때도 정확히 한 타입에서만 찾아야 하고, 적용 여부는 런처가 넘긴 토큰·MVID로 다시 확인한다.
#define TARGET_MODULE_BASENAME L"Hwp.exe"
constexpr const WCHAR* TARGET_TYPE_NAMES[] = { L"Hwp.HwpFrame", L"Hwp.HwpEditorFrame" };
#define TARGET_TYPE_NAMESPACE_PREFIX L"Hwp."

// 변환 감지(카나리아). 대상 메서드를 막았는데도 이 메서드가 처음 실행(JIT)되면
// 다른 경로로 HWPX 변환이 일어났다는 뜻이다. 런처의 HwpBuildInspector.ConversionNoticeMethodName과 같다.
#define CONVERSION_NOTICE_METHOD_NAME L"ShowHwpxConvertedMessage"
#define TARGET_METHOD_NAME L"ConvertToHwpxPath"
constexpr BYTE TARGET_METHOD_SIGNATURE[] = {
    IMAGE_CEE_CS_CALLCONV_HASTHIS, 2, ELEMENT_TYPE_BOOLEAN,
    ELEMENT_TYPE_BYREF, ELEMENT_TYPE_STRING, ELEMENT_TYPE_BYREF, ELEMENT_TYPE_STRING
};

// 실기 검증한 빌드. 런처의 HwpBuildCatalog.Verified와 같은 값을 유지한다.
// verified 모드에서는 모듈 MVID와 찾은 토큰이 이 표의 한 행과 모두 일치해야 한다.
struct VerifiedTarget
{
    GUID mvid;
    mdMethodDef token;
};

// clang-format off
constexpr VerifiedTarget VERIFIED_TARGETS[] = {
    // 한글 2018 10.0.0.14945 x86 (Hwp.HwpFrame::ConvertToHwpxPath)
    { { 0x6162895F, 0xBFD6, 0x49F9, { 0x8F, 0x29, 0x90, 0x83, 0x89, 0x1A, 0x30, 0x5E } }, 0x060007BA },
    // 한글 2022 교육기관용 12.0.0.4645 x86
    { { 0x065AAA74, 0x990A, 0x4F2E, { 0xAF, 0x36, 0x49, 0x53, 0xDE, 0xF7, 0x47, 0xEE } }, 0x06000244 },
    // 한글 2024 기관용 13.0.0.4288 x86 (Hwp.HwpEditorFrame::ConvertToHwpxPath)
    { { 0xE2943E61, 0x628F, 0x44F5, { 0xBA, 0x85, 0x69, 0x9E, 0x36, 0xA2, 0xA2, 0x93 } }, 0x0600008D },
};
// clang-format on
