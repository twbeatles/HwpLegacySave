using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HwpSaveHook.Launcher;
using HwpSaveHook.Launcher.Discovery;
using HwpSaveHook.Launcher.Execution;
using HwpSaveHook.Launcher.Inspection;
using HwpSaveHook.Launcher.Platform;
using HwpSaveHook.Launcher.Update;

// HWP 저장 형식 유지 런처 CLI.
// 사용법:
//   hwp-save-hook plan   [options]            대상 탐지·해시·계획만 JSON으로 출력(프로세스 미실행)
//   hwp-save-hook launch [options] [-- args]  계획대로 자식 Hwp.exe 실행(후킹 가능 시 후킹)
//   hwp-save-hook inspect [--hwp PATH]        새 빌드 지원에 필요한 해시·버전·MVID·대상 토큰 출력
//   hwp-save-hook list                        PC의 한글 설치본 및 오토메이션 등록 목록 출력
//   hwp-save-hook export-hwp INPUT OUTPUT     한글 오토메이션으로 HWPX 문서를 HWP로 내보내기
//   hwp-save-hook status [--launcher EXE]     GUI와 같은 저장 고정·경로·바로가기·연동 상태(JSON)
//   hwp-save-hook mode on|off                 GUI의 'HWP 저장 고정' 스위치
//   hwp-save-hook compatible on|off           GUI 고급 설정의 실험 옵션
//   hwp-save-hook verify FILE                 GUI의 [저장 파일 형식 확인] (0: HWP, 4: HWPX, 3: 판별 불가)
//   hwp-save-hook shortcut create|remove      GUI의 바탕화면 아이콘 [만들기]/[삭제]
//   hwp-save-hook associate on|off            GUI의 '한글 문서 더블클릭에도 적용' 스위치
//   hwp-save-hook approve-build|revoke-build SHA256|--hwp Hwp.exe   빌드별 실험 적용 승인·취소
//   hwp-save-hook self-test --file DOC.hwp [--hwp PATH] [--profiler DLL] [--work-dir DIR] [--json-out FILE] [--allow-compatible]  저장 자가 진단
//   hwp-save-hook builds-sign|builds-verify|builds-refresh          서명된 온라인 검증 빌드 목록 관리
//   (설정 파일 폴더는 HWPSAVEHOOK_SETTINGS_DIR로 바꾼다. associate를 격리하려면 HWPSAVEHOOK_CLASSES_PREFIX도 함께 지정.
//    연동·바로가기는 --launcher로 배포 폴더의 HwpSaveHook.exe를 지정)
//   hwp-save-hook update-keygen --private-key-out FILE   업데이트 서명 키 생성(공개키 출력)
//   hwp-save-hook update-sign --version V --artifact ZIP --url URL --out FILE
//                 [--private-key-env NAME] [--expires-in-days N]   서명된 updates/latest.json 생성
//   hwp-save-hook update-verify --version V --artifact ZIP --manifest FILE  릴리스 매니페스트 검증
// 옵션:
//   --hwp PATH              Hwp.exe 경로(미지정 시 레지스트리/기본 경로 자동 탐지)
//   --profiler DLL          x86 프로파일러 DLL(기본: 런처 옆 profiler/HwpSaveHookProfiler.dll)
//   --expected-sha256 HEX   대상 빌드 해시(기본: 설계 확정값; 직접 지정한 핀과 실제 해시가 다르면 거부)
//   --clr auto|netfx|core   프로파일러 환경변수 패밀리(기본: auto)
//   --force-no-hook         게이트 무시하고 후킹 없이 그냥 실행
//   --allow-compatible      검증되지 않았지만 대상 메서드 구조가 같은 빌드에도 후킹(실험)
//   -- <args...>            이후 인자는 Hwp.exe에 그대로 전달

// 코드페이지(CP949/CP437 등)와 무관하게 리다이렉션·파이프에서도 BOM 없는 유효한 UTF-8 JSON을 출력한다.
try
{
    Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
}
catch (IOException)
{
    // 닫힌 표준 출력 핸들 환경에서도 프로세스 진입을 막지 않는다.
}

if (args.Length > 0 && args[0] == "--export-worker")
{
    string? workRoot;
    try { workRoot = ExportCommand.GetWorkRoot(); }
    catch (Exception error) when (error is ArgumentException or NotSupportedException) { return 2; }
    int result = 1;
    var sta = new Thread(() => result = HwpxExport.RunWorker(args, workRoot));
    sta.SetApartmentState(ApartmentState.STA);
    sta.Start();
    sta.Join();
    return result;
}
return LauncherCli.Run(args);
