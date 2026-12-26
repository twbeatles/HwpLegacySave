using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.Compression;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HwpSaveHook.Launcher.Discovery;
using HwpSaveHook.Launcher.Execution;
using HwpSaveHook.Launcher.Inspection;
using HwpSaveHook.Launcher.Platform;
using HwpSaveHook.Launcher.Update;

namespace HwpSaveHook.Launcher.Tests;

/// <summary>
/// 한컴 업데이트 대응: 구조가 바뀐 빌드 판정, 빌드별 승인, 빌드 변경 기록, 변환 감지,
/// 서명된 온라인 검증 목록, 저장 자가 진단 판정, 64비트·apphost 판정.
/// </summary>
internal static class UpdateResilienceTests
{
    /// <summary>합성 Hwp.exe의 모양.</summary>
    /// <param name="Notice">변환 안내 메서드와 안내를 부르는 저장 메서드. Gated는 대상 결과를 확인한 뒤에만 안내를 띄우고(4288과 같은 모양),
    /// Ungated는 대상을 부르지 않고 안내를 띄우는 저장 경로를 하나 더 둔다.</param>
    private sealed record SyntheticShape(string TargetType = "HwpFrame", bool ExtraCaller = false, bool X86 = true,
        bool TwoTargets = false, bool BothKnownTargets = false, NoticeShape Notice = NoticeShape.None);

    private enum NoticeShape { None, Gated, Ungated }

    /// <summary>
    /// 검사기가 보는 것과 같은 메타데이터를 가진 작은 관리 Hwp.exe를 만든다.
    /// Hwp.{TargetType}::ConvertToHwpxPath(ref string, ref string)는 에디션 판정 뒤 HWPX 경로를 만든다.
    /// </summary>
    private static byte[] BuildSyntheticHwp(SyntheticShape shape)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("Hwp"), typeof(object).Assembly);
        ModuleBuilder module = assembly.DefineDynamicModule("Hwp.exe");

        TypeBuilder edition = module.DefineType("Hwp.Edition",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        MethodBuilder isEducation = edition.DefineMethod("IsEducationProduct",
            MethodAttributes.Public | MethodAttributes.Static, typeof(bool), Type.EmptyTypes);
        ILGenerator il = isEducation.GetILGenerator();
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);
        MethodBuilder unique = edition.DefineMethod("GetUniqueHwpxPath",
            MethodAttributes.Public | MethodAttributes.Static, typeof(string), [typeof(string)]);
        il = unique.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ret);
        MethodBuilder notice = edition.DefineMethod("ShowHwpxConvertedMessage",
            MethodAttributes.Public | MethodAttributes.Static, typeof(void), Type.EmptyTypes);
        il = notice.GetILGenerator();
        il.Emit(OpCodes.Ret);

        void DefineTarget(string typeName)
        {
            TypeBuilder frame = module.DefineType("Hwp." + typeName, TypeAttributes.Public);
            MethodBuilder convert = frame.DefineMethod("ConvertToHwpxPath", MethodAttributes.Public, typeof(bool),
                [typeof(string).MakeByRefType(), typeof(string).MakeByRefType()]);
            ILGenerator body = convert.GetILGenerator();
            Label keep = body.DefineLabel();
            body.Emit(OpCodes.Call, isEducation);
            body.Emit(OpCodes.Brfalse_S, keep);
            body.Emit(OpCodes.Ldarg_1);
            body.Emit(OpCodes.Ldarg_1);
            body.Emit(OpCodes.Ldind_Ref);
            body.Emit(OpCodes.Call, unique);
            body.Emit(OpCodes.Stind_Ref);
            body.Emit(OpCodes.Ldc_I4_1);
            body.Emit(OpCodes.Ret);
            body.MarkLabel(keep);
            body.Emit(OpCodes.Ldc_I4_0);
            body.Emit(OpCodes.Ret);
            if (shape.Notice != NoticeShape.None)
            {
                // 4288의 DoSaveDocument처럼 대상이 true를 돌려줄 때만 안내를 띄운다.
                MethodBuilder save = frame.DefineMethod("DoSaveDocument", MethodAttributes.Public, typeof(void),
                    [typeof(string).MakeByRefType(), typeof(string).MakeByRefType()]);
                ILGenerator saveBody = save.GetILGenerator();
                Label done = saveBody.DefineLabel();
                saveBody.Emit(OpCodes.Ldarg_0);
                saveBody.Emit(OpCodes.Ldarg_1);
                saveBody.Emit(OpCodes.Ldarg_2);
                saveBody.Emit(OpCodes.Call, convert);
                saveBody.Emit(OpCodes.Brfalse_S, done);
                saveBody.Emit(OpCodes.Call, notice);
                saveBody.MarkLabel(done);
                saveBody.Emit(OpCodes.Ret);
            }
            if (shape.Notice == NoticeShape.Ungated)
            {
                // 한컴이 GetUniqueHwpxPath를 쓰지 않는 새 변환 경로를 만들고 같은 안내를 띄우는 경우.
                MethodBuilder export = frame.DefineMethod("DoExportDocument", MethodAttributes.Public, typeof(void),
                    Type.EmptyTypes);
                ILGenerator exportBody = export.GetILGenerator();
                exportBody.Emit(OpCodes.Call, notice);
                exportBody.Emit(OpCodes.Ret);
            }
            frame.CreateType();
        }

        if (shape.BothKnownTargets)
        {
            // 알려진 타입 목록(HwpFrame, HwpEditorFrame) 모두에 대상이 있으면
            // 어느 쪽이 저장 경로인지 정할 수 없어 적용하지 않는다.
            foreach (string known in HwpBuildInspector.TargetTypeNames) DefineTarget(known);
        }
        else
        {
            DefineTarget(shape.TargetType);
            if (shape.TwoTargets) DefineTarget(shape.TargetType + "2");
        }
        if (shape.ExtraCaller)
        {
            // 한컴이 다른 저장 경로(예: 자동 저장)에서도 HWPX 경로를 만들도록 바꾼 경우.
            TypeBuilder saver = module.DefineType("Hwp.AutoSaver",
                TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
            MethodBuilder save = saver.DefineMethod("Save", MethodAttributes.Public | MethodAttributes.Static,
                typeof(string), [typeof(string)]);
            il = save.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, unique);
            il.Emit(OpCodes.Ret);
            saver.CreateType();
        }
        edition.CreateType();

        MetadataBuilder metadata = assembly.GenerateMetadata(out BlobBuilder ilStream, out BlobBuilder fieldData);
        var header = new PEHeaderBuilder(
            machine: shape.X86 ? Machine.I386 : Machine.Amd64,
            imageCharacteristics: Characteristics.ExecutableImage |
                                  (shape.X86 ? Characteristics.Bit32Machine : Characteristics.LargeAddressAware));
        var pe = new ManagedPEBuilder(header, new MetadataRootBuilder(metadata), ilStream, mappedFieldData: fieldData,
            flags: shape.X86 ? CorFlags.ILOnly | CorFlags.Requires32Bit : CorFlags.ILOnly);
        var blob = new BlobBuilder();
        pe.Serialize(blob);
        return blob.ToArray();
    }

    private static string WriteSyntheticHwp(TestHarness h, SyntheticShape shape)
    {
        string path = Path.Combine(h.NewTempDir(), "Hwp.exe");
        File.WriteAllBytes(path, BuildSyntheticHwp(shape));
        return path;
    }

    private static string FakeProfiler(TestHarness h, bool withX64 = false)
    {
        string dir = h.NewTempDir();
        string profiler = Path.Combine(dir, "HwpSaveHookProfiler.dll");
        File.WriteAllBytes(profiler, [0]);
        if (withX64)
        {
            string x64 = SaveHookLauncher.GetX64ProfilerPath(profiler);
            Directory.CreateDirectory(Path.GetDirectoryName(x64)!);
            File.WriteAllBytes(x64, [0]);
        }
        return profiler;
    }

    private static LaunchPlan Plan(string hwp, string profiler, bool allowCompatible = false,
        Func<string, bool>? approved = null, IReadOnlyList<KnownHwpBuild>? distributed = null) =>
        SaveHookLauncher.CreatePlan(hwp, profiler, SaveHookLauncher.ProfilerClsid, ClrKind.NetFramework,
            SaveHookLauncher.DefaultExpectedSha256, allowCompatible: allowCompatible,
            isBuildApproved: approved, distributedBuilds: distributed);

    public static async Task RunAsync(TestHarness h)
    {
        RunStructureTests(h);
        RunPlanTests(h);
        RunSettingsTests(h);
        RunConversionTests(h);
        RunCatalogTests(h);
        await RunSelfTestTests(h);
        await RunTransparentTests(h);
    }

    private static void RunStructureTests(TestHarness h)
    {
        // --- 합성 빌드: 알려진 타입, 옮겨진 타입, 모호한 타입, 추가 변환 경로 ---
        HwpBuildInfo known = HwpBuildInspector.InspectImage(BuildSyntheticHwp(new SyntheticShape()));
        h.Check("synthetic: a known target type is found without the namespace scan",
            known is { Kind: HwpBuildKind.Managed, IsX86: true, TargetFoundByScan: false, TargetType: "Hwp.HwpFrame" } &&
            known.HasCompatibleTarget && known.AdditionalConversionCallers.Count == 0 &&
            known.Architecture == ImageArchitecture.X86);

        HwpBuildInfo moved = HwpBuildInspector.InspectImage(BuildSyntheticHwp(new SyntheticShape("HwpDocumentFrame")));
        h.Check("synthetic: a target moved to a new Hwp type is found by the namespace scan",
            moved is { TargetFoundByScan: true, TargetType: "Hwp.HwpDocumentFrame" } && moved.HasCompatibleTarget &&
            SaveHookLauncher.EvaluateStructure(moved, "AA", allowCompatible: true) is
                { Decision: HookDecision.Hook, Reason: "compatible-signature" });

        HwpBuildInfo ambiguous = HwpBuildInspector.InspectImage(
            BuildSyntheticHwp(new SyntheticShape("HwpDocumentFrame", TwoTargets: true)));
        h.Check("synthetic: the namespace scan refuses a target found in two types",
            ambiguous.TargetToken is null && !ambiguous.HasTargetMethod);

        HwpBuildInfo bothKnown = HwpBuildInspector.InspectImage(
            BuildSyntheticHwp(new SyntheticShape(BothKnownTargets: true)));
        h.Check("synthetic: targets in both known types are refused",
            bothKnown.TargetToken is null && !bothKnown.HasTargetMethod);
        h.Check("structure: two known targets are not hooked even with opt-in",
            SaveHookLauncher.EvaluateStructure(bothKnown, "AA", allowCompatible: true) is
                { Decision: HookDecision.RunWithoutHook, Reason: "target-not-found" });

        HwpBuildInfo extra = HwpBuildInspector.InspectImage(BuildSyntheticHwp(new SyntheticShape(ExtraCaller: true)));
        h.Check("synthetic: another caller of GetUniqueHwpxPath is reported",
            extra.HasCompatibleTarget && extra.AdditionalConversionCallers.SequenceEqual(["Hwp.AutoSaver::Save"]));
        h.Check("structure: an additional conversion path is not hooked even with opt-in",
            SaveHookLauncher.EvaluateStructure(extra, "AA", allowCompatible: true) is
                { Decision: HookDecision.RunWithoutHook, Reason: SaveHookLauncher.AdditionalConversionPathReason } &&
            SaveHookLauncher.DescribePlan(new LaunchPlan("hwp", false, SaveHookLauncher.AdditionalConversionPathReason, null,
                SaveHookLauncher.ProfilerClsid, null, SaveHookLauncher.DefaultExpectedSha256,
                new Dictionary<string, string>())).Length > 0);

        HwpBuildInfo gated = HwpBuildInspector.InspectImage(BuildSyntheticHwp(new SyntheticShape(Notice: NoticeShape.Gated)));
        h.Check("synthetic: a conversion notice shown only after the target is not an extra path",
            gated.HasCompatibleTarget && gated.AdditionalConversionCallers.Count == 0);

        HwpBuildInfo ungated = HwpBuildInspector.InspectImage(BuildSyntheticHwp(new SyntheticShape(Notice: NoticeShape.Ungated)));
        h.Check("synthetic: a conversion notice shown without the target is an extra conversion path",
            ungated.HasCompatibleTarget &&
            ungated.AdditionalConversionCallers.SequenceEqual(["Hwp.HwpFrame::DoExportDocument"]) &&
            SaveHookLauncher.EvaluateStructure(ungated, "AA", allowCompatible: true) is
                { Decision: HookDecision.RunWithoutHook, Reason: SaveHookLauncher.AdditionalConversionPathReason });

        HwpBuildInfo x64 = HwpBuildInspector.InspectImage(BuildSyntheticHwp(new SyntheticShape(X86: false)));
        h.Check("synthetic: a 64-bit managed build is recognised as such",
            x64 is { IsX86: false, Is64BitManaged: true, Architecture: ImageArchitecture.X64 } && x64.HasCompatibleTarget);
        h.Check("structure: a 64-bit build needs the x64 profiler",
            SaveHookLauncher.EvaluateStructure(x64, "AA", allowCompatible: true) is { Reason: "unsupported-architecture" } &&
            SaveHookLauncher.EvaluateStructure(x64, "AA", allowCompatible: true, x64ProfilerAvailable: true) is
                { Decision: HookDecision.Hook } &&
            SaveHookLauncher.EvaluateStructure(x64, "AA", allowCompatible: false, x64ProfilerAvailable: true) is
                { Reason: SaveHookLauncher.CompatibleNeedsOptInReason });

        var appHost = known with { AppHostAssemblyPath = @"C:\HNC\Hwp.dll" };
        h.Check("structure: a .NET apphost build gets its own reason",
            SaveHookLauncher.EvaluateStructure(appHost, "AA", allowCompatible: true) is
                { Decision: HookDecision.RunWithoutHook, Reason: SaveHookLauncher.ManagedAppHostReason });

        // apphost 감지: 네이티브 Hwp.exe 옆에 runtimeconfig와 같은 이름의 관리 DLL이 있으면 그 DLL을 분석한다.
        {
            string dir = h.NewTempDir();
            string exe = Path.Combine(dir, "Hwp.exe");
            File.Copy(Environment.ProcessPath!, exe);
            File.WriteAllText(Path.Combine(dir, "Hwp.runtimeconfig.json"), "{}");
            File.WriteAllBytes(Path.Combine(dir, "Hwp.dll"), BuildSyntheticHwp(new SyntheticShape(X86: false)));
            HwpBuildInfo hosted = HwpBuildInspector.Inspect(exe);
            h.Check("inspect: a native apphost with Hwp.dll is analysed through the managed assembly but stays native",
                hosted.AppHostAssemblyPath is not null && hosted.TargetToken is not null &&
                hosted.Kind == HwpBuildKind.Native && !hosted.HasTargetMethod &&
                SaveHookLauncher.EvaluateStructure(hosted, "AA", allowCompatible: true, x64ProfilerAvailable: true) is
                    { Reason: SaveHookLauncher.ManagedAppHostReason });
            File.Delete(Path.Combine(dir, "Hwp.runtimeconfig.json"));
            h.Check("inspect: without runtimeconfig the same exe stays native",
                HwpBuildInspector.Inspect(exe) is { Kind: HwpBuildKind.Native, AppHostAssemblyPath: null });
        }

        // 강제 변환 표지: 새로 넣은 이름과 UTF-16 리소스 문자열도 찾는다.
        h.Check("forced HWPX: the conversion notice name and UTF-16 resource string are markers",
            HwpBuildInspector.ContainsAnyMarker(Encoding.ASCII.GetBytes("..ShowHwpxConvertedMessage..")) &&
            HwpBuildInspector.ContainsAnyMarker(Encoding.Unicode.GetBytes("..IDS_HwpxConvertDoneMsg..")) &&
            HwpBuildInspector.ContainsAnyMarker(Encoding.Unicode.GetBytes("IsGovernmentProduct")) &&
            !HwpBuildInspector.ContainsAnyMarker(Encoding.Unicode.GetBytes("HncCertificationProxy IsTrialProduct")));

        // 프로파일러 환경: 64비트 프로파일러가 있으면 *_PATH_64를 그 DLL로, 64비트 대상이면 기본 경로도 그 DLL로.
        {
            IReadOnlyDictionary<string, string> both = SaveHookLauncher.BuildProfilerEnvironment(
                @"C:\App\profiler\HwpSaveHookProfiler.dll", SaveHookLauncher.ProfilerClsid, ClrKind.NetFramework,
                @"C:\App\profiler\x64\HwpSaveHookProfiler.dll", target64Bit: true);
            h.Check("environment: the x64 profiler is published as PATH_64 and as the primary path for 64-bit targets",
                both["COR_PROFILER_PATH_32"] == @"C:\App\profiler\HwpSaveHookProfiler.dll" &&
                both["COR_PROFILER_PATH_64"] == @"C:\App\profiler\x64\HwpSaveHookProfiler.dll" &&
                both["COR_PROFILER_PATH"] == @"C:\App\profiler\x64\HwpSaveHookProfiler.dll");
            IReadOnlyDictionary<string, string> x86Only = SaveHookLauncher.BuildProfilerEnvironment(
                @"C:\App\profiler\HwpSaveHookProfiler.dll", SaveHookLauncher.ProfilerClsid, ClrKind.NetFramework);
            h.Check("environment: without an x64 profiler the 32-bit layout is unchanged",
                x86Only["COR_PROFILER_PATH"] == @"C:\App\profiler\HwpSaveHookProfiler.dll" &&
                !x86Only.ContainsKey("COR_PROFILER_PATH_64"));
        }

        // inspect가 만드는 등록 줄: 기존 카탈로그 항목이 Target.h 형식과 C# 형식으로 그대로 나온다.
        KnownHwpBuild verified = HwpBuildCatalog.Verified.Single(build => build.FileVersion == "13.0.0.4288");
        h.Check("catalog snippets: Target.h and C# lines are generated from a catalog entry",
            HwpBuildCatalog.FormatProfilerEntry(verified) ==
                "{ { 0xE2943E61, 0x628F, 0x44F5, { 0xBA, 0x85, 0x69, 0x9E, 0x36, 0xA2, 0xA2, 0x93 } }, 0x0600008D }," &&
            HwpBuildCatalog.FormatCSharpEntry(verified).Contains("new Guid(\"e2943e61-628f-44f5-ba85-699e36a2a293\"), 0x0600008D"));

        // 실설치본에서 새 판정이 오탐하지 않는지(검증 빌드는 다른 변환 경로가 없고 목록 타입에서 찾는다).
        string hwp2024 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "HNC", "Office 2024", "HOffice130", "Bin", "Hwp.exe");
        if (File.Exists(hwp2024) && string.Equals(SaveHookLauncher.TryHashFile(hwp2024), verified.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            HwpBuildInfo real = HwpBuildInspector.Inspect(hwp2024);
            h.Check("inspect: installed Hangul 2024 13.0.0.4288 has no additional conversion path and needs no scan",
                real.AdditionalConversionCallers.Count == 0 && !real.TargetFoundByScan && real.AppHostAssemblyPath is null &&
                real.Architecture == ImageArchitecture.X86);
        }
        else
        {
            h.Skip("inspect: Hangul 2024 13.0.0.4288 is not installed (update-resilience checks)");
        }

        // 프로파일러 소스가 같은 카나리아 이름과 네임스페이스 접두사를 쓰는지.
        string? targetHeader = FindRepoFile("private", "save-hook", "profiler", "Target.h");
        string? profilerSource = FindRepoFile("private", "save-hook", "profiler", "HwpSaveHookProfiler.cpp");
        if (targetHeader is not null && profilerSource is not null)
        {
            string header = File.ReadAllText(targetHeader);
            string source = File.ReadAllText(profilerSource);
            h.Check("profiler: the canary method, namespace prefix and log state match the launcher",
                header.Contains($"L\"{HwpBuildInspector.ConversionNoticeMethodName}\"") &&
                header.Contains($"L\"{HwpBuildInspector.TargetTypeNamespace}.\"") &&
                source.Contains($"\"{RejitLog.ConversionObservedState}\"") &&
                source.Contains($"L\"{SaveHookLauncher.TargetMvidVariable}\""));
        }
        else
        {
            h.Skip("profiler: sources not found next to the test output");
        }
    }

    private static void RunPlanTests(TestHarness h)
    {
        string hwp = WriteSyntheticHwp(h, new SyntheticShape("HwpDocumentFrame"));
        string profiler = FakeProfiler(h);
        string sha = SaveHookLauncher.TryHashFile(hwp)!;
        HwpBuildInfo build = HwpBuildInspector.Inspect(hwp);

        LaunchPlan plain = Plan(hwp, profiler);
        h.Check("plan: an unknown compatible build asks for opt-in",
            !plain.Hooked && plain.Reason == SaveHookLauncher.CompatibleNeedsOptInReason && TransparentRunner.CanTryThisBuild(plain));

        LaunchPlan approved = Plan(hwp, profiler, approved: value => value == sha);
        h.Check("plan: an approved build hooks in compatible mode with token and MVID",
            approved.Hooked && approved.ApprovedBuild && approved.TargetMode == TargetMode.Compatible &&
            approved.ProfilerEnvironment[SaveHookLauncher.TargetModeVariable] == "compatible" &&
            approved.ProfilerEnvironment[SaveHookLauncher.TargetMvidVariable] == build.Mvid!.Value.ToString("D") &&
            !TransparentRunner.CanTryThisBuild(approved));

        LaunchPlan otherApproved = Plan(hwp, profiler, approved: value => value != sha);
        h.Check("plan: approving another build does not hook this one",
            !otherApproved.Hooked && !otherApproved.ApprovedBuild);

        LaunchPlan globalSwitch = Plan(hwp, profiler, allowCompatible: true, approved: _ => true);
        h.Check("plan: the global switch hooks without marking a per-build approval",
            globalSwitch.Hooked && !globalSwitch.ApprovedBuild);

        var entry = new KnownHwpBuild(sha, "한글 테스트", "99.0.0.1", build.Mvid!.Value, build.TargetToken!.Value);
        LaunchPlan distributed = Plan(hwp, profiler, distributed: [entry]);
        h.Check("plan: a signed online catalog entry hooks without opt-in",
            distributed.Hooked && distributed.Reason == SaveHookLauncher.CatalogHashMatchReason &&
            distributed.DistributedBuild == entry && distributed.BuildLabel == "한글 테스트 99.0.0.1" &&
            distributed.TargetMode == TargetMode.Compatible);

        LaunchPlan wrongToken = Plan(hwp, profiler, distributed: [entry with { TargetToken = entry.TargetToken + 1 }]);
        h.Check("plan: a catalog entry whose token differs from the file is ignored",
            !wrongToken.Hooked && wrongToken.Reason == SaveHookLauncher.CompatibleNeedsOptInReason);

        LaunchPlan wrongMvid = Plan(hwp, profiler, distributed: [entry with { Mvid = Guid.NewGuid() }]);
        h.Check("plan: a catalog entry whose MVID differs from the file is ignored",
            !wrongMvid.Hooked && wrongMvid.Reason == SaveHookLauncher.CompatibleNeedsOptInReason);

        string extraHwp = WriteSyntheticHwp(h, new SyntheticShape(ExtraCaller: true));
        HwpBuildInfo extraBuild = HwpBuildInspector.Inspect(extraHwp);
        string extraSha = SaveHookLauncher.TryHashFile(extraHwp)!;
        LaunchPlan extraPlan = Plan(extraHwp, profiler, allowCompatible: true, approved: _ => true,
            distributed: [new KnownHwpBuild(extraSha, "한글 테스트", "99.0.0.2", extraBuild.Mvid!.Value, extraBuild.TargetToken!.Value)]);
        h.Check("plan: neither approval nor the catalog hooks a build with another conversion path",
            !extraPlan.Hooked && extraPlan.Reason == SaveHookLauncher.AdditionalConversionPathReason);

        string x64Hwp = WriteSyntheticHwp(h, new SyntheticShape(X86: false));
        LaunchPlan x64Missing = Plan(x64Hwp, profiler, allowCompatible: true);
        string profilerWithX64 = FakeProfiler(h, withX64: true);
        LaunchPlan x64Ready = Plan(x64Hwp, profilerWithX64, allowCompatible: true);
        h.Check("plan: a 64-bit build hooks only when the x64 profiler ships beside the x86 one",
            !x64Missing.Hooked && x64Missing.Reason == "unsupported-architecture" &&
            x64Ready.Hooked && x64Ready.Uses64BitProfiler &&
            x64Ready.ProfilerEnvironment["COR_PROFILER_PATH"] == SaveHookLauncher.GetX64ProfilerPath(Path.GetFullPath(profilerWithX64)));

        // --- 2026-12-13 감사 ISSUE-005: 자동 선택 우선순위(온라인 검증 목록 > 적용 가능 호환 > 추가 변환 경로 차단 빌드) ---
        {
            string cleanHwp = WriteSyntheticHwp(h, new SyntheticShape("HwpFrame"));
            string distHwp = WriteSyntheticHwp(h, new SyntheticShape("HwpDocumentFrame"));
            string distSha = SaveHookLauncher.TryHashFile(distHwp)!;
            HwpBuildInfo distBuild = HwpBuildInspector.Inspect(distHwp);
            var distEntry = new KnownHwpBuild(distSha, "한글 온라인", "13.0.0.7000", distBuild.Mvid!.Value, distBuild.TargetToken!.Value);

            string? chosenWithoutCatalog = HwpInstallations.ChooseCandidate(
                [extraHwp, cleanHwp], SaveHookLauncher.DefaultExpectedSha256, default,
                distributedBuilds: null, x64ProfilerAvailable: false);
            string? chosenWithCatalog = HwpInstallations.ChooseCandidate(
                [extraHwp, cleanHwp, distHwp], SaveHookLauncher.DefaultExpectedSha256, default,
                distributedBuilds: [distEntry], x64ProfilerAvailable: false);
            h.Check("discovery: ChooseCandidate skips additional-conversion-path builds and prefers signed online catalog entries",
                string.Equals(chosenWithoutCatalog, cleanHwp, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(chosenWithCatalog, distHwp, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static void RunSettingsTests(TestHarness h)
    {
        string settings = h.NewTempDir();
        string a = new('a', 64), b = new('B', 64);
        h.Check("approvals: nothing is approved at first", SaveHookSettings.ReadApprovedBuilds(settings).Count == 0 &&
                                                          !SaveHookSettings.IsBuildApproved(a, settings));
        SaveHookSettings.ApproveBuild(a, settings);
        SaveHookSettings.ApproveBuild(a.ToUpperInvariant(), settings);
        SaveHookSettings.ApproveBuild(b, settings);
        h.Check("approvals: hashes are stored once, upper-case, case-insensitively",
            SaveHookSettings.ReadApprovedBuilds(settings).SequenceEqual([a.ToUpperInvariant(), b]) &&
            SaveHookSettings.IsBuildApproved(a, settings) && SaveHookSettings.IsBuildApproved(b.ToLowerInvariant(), settings));
        h.Check("approvals: revoke removes only that build",
            SaveHookSettings.RevokeBuild(a, settings) && !SaveHookSettings.RevokeBuild(a, settings) &&
            SaveHookSettings.ReadApprovedBuilds(settings).SequenceEqual([b]));
        bool rejected = false;
        try { SaveHookSettings.ApproveBuild("not-a-hash", settings); }
        catch (ArgumentException) { rejected = true; }
        h.Check("approvals: an invalid hash is rejected", rejected);
        for (int i = 0; i < 40; i++) SaveHookSettings.ApproveBuild(i.ToString("X64"), settings);
        h.Check("approvals: only the latest 32 builds are kept",
            SaveHookSettings.ReadApprovedBuilds(settings).Count == 32 &&
            SaveHookSettings.IsBuildApproved(39.ToString("X64"), settings) && !SaveHookSettings.IsBuildApproved(b, settings));
        File.WriteAllText(SaveHookSettings.GetApprovedBuildsFilePath(settings), "garbage\n" + a + "\n");
        h.Check("approvals: unreadable lines are ignored", SaveHookSettings.ReadApprovedBuilds(settings).SequenceEqual([a.ToUpperInvariant()]));

        string seen = h.NewTempDir();
        h.Check("build change: the first sighting is not a change",
            SaveHookSettings.ObserveBuild(@"C:\HNC\Hwp.exe", a, "한글 2024 13.0.0.4288", seen) is null);
        h.Check("build change: the same build again is not a change",
            SaveHookSettings.ObserveBuild(@"c:\hnc\HWP.EXE", a.ToUpperInvariant(), "한글 2024 13.0.0.4288", seen) is null);
        h.Check("build change: a new hash keeps reporting the previous label until it is acknowledged",
            SaveHookSettings.ObserveBuild(@"C:\HNC\Hwp.exe", b, "한글 2024 13.0.0.5000", seen) == "한글 2024 13.0.0.4288" &&
            SaveHookSettings.ObserveBuild(@"C:\HNC\Hwp.exe", b, "한글 2024 13.0.0.5000", seen) == "한글 2024 13.0.0.4288");
        SaveHookSettings.AcknowledgeBuildChange(@"C:\HNC\Hwp.exe", a, seen);
        h.Check("build change: acknowledging another hash keeps the notice",
            SaveHookSettings.ObserveBuild(@"C:\HNC\Hwp.exe", b, "한글 2024 13.0.0.5000", seen) == "한글 2024 13.0.0.4288");
        SaveHookSettings.AcknowledgeBuildChange(@"c:\hnc\hwp.exe", b.ToLowerInvariant(), seen);
        h.Check("build change: after acknowledging, the same build is no longer a change",
            SaveHookSettings.ObserveBuild(@"C:\HNC\Hwp.exe", b, "한글 2024 13.0.0.5000", seen) is null);
        string c = new string('c', 64);
        h.Check("build change: a second update before the notice is seen keeps the first previous build",
            SaveHookSettings.ObserveBuild(@"C:\HNC\Hwp.exe", a, "한글 2024 13.0.0.4288", seen) == "한글 2024 13.0.0.5000" &&
            SaveHookSettings.ObserveBuild(@"C:\HNC\Hwp.exe", c, "한글 2024 13.0.0.6000", seen) == "한글 2024 13.0.0.5000");
        h.Check("build change: other installations are tracked separately",
            SaveHookSettings.ObserveBuild(@"C:\Other\Hwp.exe", a, null, seen) is null &&
            SaveHookSettings.ObserveBuild(@"C:\Other\Hwp.exe", b, null, seen) == "이전 빌드");

        string legacy = h.NewTempDir();
        File.WriteAllText(SaveHookSettings.GetSeenBuildsFilePath(legacy), $"C:\\HNC\\Hwp.exe\t{a.ToUpperInvariant()}\t한글 2024 13.0.0.4288\n");
        h.Check("build change: a v1.7.0 three-column record reads as already announced",
            SaveHookSettings.ObserveBuild(@"C:\HNC\Hwp.exe", a, "한글 2024 13.0.0.4288", legacy) is null &&
            SaveHookSettings.ObserveBuild(@"C:\HNC\Hwp.exe", b, "한글 2024 13.0.0.5000", legacy) == "한글 2024 13.0.0.4288");

        h.Check("status: the build notice is kept beside later status lines, blanks are skipped",
            LauncherWindowController.JoinStatus("업데이트 결과", null, "", "빌드 안내") == "업데이트 결과\n빌드 안내" &&
            LauncherWindowController.JoinStatus("한글을 열 수 있습니다.") == "한글을 열 수 있습니다.");

        // 한글이 연 문서로 런처가 다시 실행되면 그 한글의 환경(대상 MVID 등)을 물려받는다.
        string? inheritedMvid = Environment.GetEnvironmentVariable(SaveHookLauncher.TargetMvidVariable);
        string? inheritedAlert = Environment.GetEnvironmentVariable("HWP_SAVEHOOK_ALERT");
        try
        {
            Environment.SetEnvironmentVariable(SaveHookLauncher.TargetMvidVariable, Guid.NewGuid().ToString("D"));
            Environment.SetEnvironmentVariable("HWP_SAVEHOOK_ALERT", "0");
            var unhookedPlan = new LaunchPlan(@"C:\HNC\Hwp.exe", false, "forced-no-hook", null, SaveHookLauncher.ProfilerClsid,
                null, SaveHookLauncher.DefaultExpectedSha256, new Dictionary<string, string>());
            var start = SaveHookLauncher.CreateStartInfo(unhookedPlan, applyProfiler: false, null, null);
            h.Check("environment: an inherited target MVID is removed, the user's alert option is kept",
                !start.Environment.ContainsKey(SaveHookLauncher.TargetMvidVariable) &&
                start.Environment.TryGetValue("HWP_SAVEHOOK_ALERT", out string? alert) && alert == "0");
        }
        finally
        {
            Environment.SetEnvironmentVariable(SaveHookLauncher.TargetMvidVariable, inheritedMvid);
            Environment.SetEnvironmentVariable("HWP_SAVEHOOK_ALERT", inheritedAlert);
        }

        var plan = new LaunchPlan(@"C:\HNC\Hwp.exe", false, SaveHookLauncher.CompatibleNeedsOptInReason, null,
            SaveHookLauncher.ProfilerClsid, b, SaveHookLauncher.DefaultExpectedSha256, new Dictionary<string, string>())
        { BuildLabel = "한글 2024 13.0.0.5000" };
        h.Check("build change: the notice names both builds and the next step",
            LauncherWindowController.DescribeBuildChange("한글 2024 13.0.0.4288", plan) is var notice &&
            notice.Contains("13.0.0.4288") && notice.Contains("13.0.0.5000") && notice.Contains("적용할 수 없습니다"));

        string ack = h.NewTempDir();
        h.Check("conversion ack: missing ack reads as the beginning of time",
            SaveHookSettings.ReadConversionAlertAck(ack) == DateTime.MinValue);
        var when = new DateTime(2026, 12, 1, 3, 4, 5, DateTimeKind.Utc);
        SaveHookSettings.WriteConversionAlertAck(when, ack);
        h.Check("conversion ack: the acknowledged time round-trips", SaveHookSettings.ReadConversionAlertAck(ack) == when);
    }

    private static void RunConversionTests(TestHarness h)
    {
        const int pid = 4242, token = 0x0600008D;
        string Line(string state, DateTime at) =>
            $"{at:yyyy-MM-dd HH:mm:ss.fff} [pid {pid}] ReJITState: token=0x{token:X8} state={state}";
        DateTime now = DateTime.Now;
        string[] applied = [Line("request-accepted", now), Line("il-installed", now), Line("compiled", now)];
        h.Check("conversion: an applied run reads as applied",
            RejitLog.ReadStatus(applied, pid, token) == RejitStatus.Applied);
        h.Check("conversion: a conversion after applying wins over applied",
            RejitLog.ReadStatus([.. applied, Line("conversion-observed", now)], pid, token) == RejitStatus.ConversionObserved);
        h.Check("conversion: another process's conversion is ignored",
            RejitLog.ReadStatus([.. applied, Line("conversion-observed", now).Replace($"[pid {pid}]", "[pid 1]")], pid, token) ==
            RejitStatus.Applied);
        h.Check("conversion: the GUI message names the HWPX risk",
            LauncherWindowController.FormatRejitStatus(RejitStatus.ConversionObserved).Contains("HWPX"));

        string logs = h.NewTempDir();
        File.WriteAllLines(Path.Combine(logs, "hwp-old.log"), [Line("conversion-observed", now.AddHours(-2))]);
        File.WriteAllLines(Path.Combine(logs, "hwp-new.log"), [.. applied, Line("conversion-observed", now)]);
        File.WriteAllLines(Path.Combine(logs, "hwp-clean.log"), applied);
        File.WriteAllLines(Path.Combine(logs, "other.log"), [Line("conversion-observed", now)]);
        IReadOnlyList<ConversionAlert> recent = RejitLog.FindConversionAlerts(DateTime.UtcNow.AddHours(-1), logs);
        IReadOnlyList<ConversionAlert> all = RejitLog.FindConversionAlerts(DateTime.MinValue, logs);
        h.Check("conversion alerts: only run logs after the acknowledged time are reported, newest first",
            recent.Count == 1 && recent[0].ProcessId == pid && recent[0].LogPath.EndsWith("hwp-new.log", StringComparison.Ordinal) &&
            all.Count == 2 && all[0].WrittenAt > all[1].WrittenAt);
        h.Check("conversion alerts: the notice is empty without alerts and counts several",
            LauncherWindowController.DescribeConversionAlerts([]) is null &&
            LauncherWindowController.DescribeConversionAlerts(all)!.Contains("2건"));
        h.Check("conversion alerts: a missing log folder reports nothing",
            RejitLog.FindConversionAlerts(DateTime.MinValue, Path.Combine(logs, "missing")).Count == 0);
    }

    private static void RunCatalogTests(TestHarness h)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        ECParameters parameters = key.ExportParameters(false);
        string publicKey = Convert.ToBase64String([.. parameters.Q.X!, .. parameters.Q.Y!]);
        var builds = new[]
        {
            new KnownHwpBuild(new string('A', 64), "한글 2024 기관용", "13.0.0.5000", Guid.NewGuid(), 0x06000123),
            new KnownHwpBuild(new string('B', 64), "한글 2022", "12.0.0.5000", Guid.NewGuid(), 0x06000456),
        };
        var issued = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        string json = SignedBuildCatalog.Sign(builds, key, issued, 180);
        BuildCatalog catalog = SignedBuildCatalog.Verify(json, publicKey, issued.AddDays(1));
        h.Check("catalog: a signed list round-trips every field",
            catalog.Builds.SequenceEqual(builds) && catalog.IssuedAt == issued && catalog.ExpiresAt == issued.AddDays(180));
        // 저장소의 원본(updates/verified-builds.txt)은 처음에 주석만 있다. 첫 게시 워크플로가 빈 목록을 서명해도 런처가 받아들여야 한다.
        h.Check("catalog: an empty list signs and verifies",
            SignedBuildCatalog.Verify(SignedBuildCatalog.Sign(SignedBuildCatalog.ParseSource("# only comments\n"), key, issued, 180),
                publicKey, issued.AddDays(1)).Builds.Count == 0);

        bool Throws<T>(Action action) where T : Exception
        {
            try { action(); return false; }
            catch (T) { return true; }
        }
        h.Check("catalog: a changed entry fails the signature",
            Throws<CryptographicException>(() => SignedBuildCatalog.Verify(
                json.Replace("0x06000123", "0x06000124"), publicKey, issued.AddDays(1))));
        using ECDsa other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        h.Check("catalog: another key's signature is refused",
            Throws<CryptographicException>(() => SignedBuildCatalog.Verify(
                SignedBuildCatalog.Sign(builds, other, issued, 180), publicKey, issued.AddDays(1))));
        h.Check("catalog: an expired list is refused as expired",
            Throws<ManifestExpiredException>(() => SignedBuildCatalog.Verify(json, publicKey, issued.AddDays(181))));
        h.Check("catalog: an update manifest signature is not accepted as a catalog",
            Throws<FormatException>(() => SignedBuildCatalog.Verify(json.Replace(SignedBuildCatalog.Format, "hwpsavehook-update-v1"),
                publicKey, issued.AddDays(1))));

        h.Check("catalog source: comments and blank lines are skipped",
            SignedBuildCatalog.ParseSource("# header\n\n" + SignedBuildCatalog.FormatEntry(builds[0]) + "\r\n  # note\n")
                .SequenceEqual([builds[0]]) &&
            SignedBuildCatalog.ParseSource("# only comments\n").Count == 0);
        h.Check("catalog source: malformed entries are refused",
            Throws<FormatException>(() => SignedBuildCatalog.ParseEntries("A|B|C")) &&
            Throws<FormatException>(() => SignedBuildCatalog.ParseEntries(
                SignedBuildCatalog.FormatEntry(builds[0]).Replace("0x06000123", "0x02000123"))) &&
            Throws<FormatException>(() => SignedBuildCatalog.ParseEntries(SignedBuildCatalog.FormatEntries([builds[0], builds[0]]))));

        string? source = FindRepoFile("updates", "verified-builds.txt");
        if (source is not null)
        {
            h.Check("catalog source: the repository source file parses",
                !Throws<FormatException>(() => SignedBuildCatalog.ParseSource(File.ReadAllText(source))));
        }

        string settings = h.NewTempDir();
        h.Check("catalog cache: a new list is stored, the same or an older one is not",
            SignedBuildCatalog.Store(json, settings, issued.AddDays(1), publicKey) &&
            !SignedBuildCatalog.Store(json, settings, issued.AddDays(1), publicKey) &&
            !SignedBuildCatalog.Store(SignedBuildCatalog.Sign(builds[..1], key, issued.AddDays(-1), 180), settings,
                issued.AddDays(1), publicKey) &&
            SignedBuildCatalog.LoadCached(settings, issued.AddDays(1), publicKey)!.Builds.Count == 2);
        h.Check("catalog cache: a newer list replaces the cache",
            SignedBuildCatalog.Store(SignedBuildCatalog.Sign(builds[..1], key, issued.AddDays(2), 180), settings,
                issued.AddDays(3), publicKey) &&
            SignedBuildCatalog.LoadCached(settings, issued.AddDays(3), publicKey)!.Builds.Count == 1);
        string shared = h.NewTempDir();
        string gate = Path.Combine(shared, "start");
        string oldFile = Path.Combine(shared, "older.json"), newFile = Path.Combine(shared, "newer.json");
        File.WriteAllText(oldFile, json);
        File.WriteAllText(newFile, SignedBuildCatalog.Sign(builds[..1], key, issued.AddDays(2), 180));
        using (Process older = h.StartSelf("--self-store-catalog", shared, oldFile, publicKey, gate))
        using (Process newer = h.StartSelf("--self-store-catalog", shared, newFile, publicKey, gate))
        {
            bool ready = SpinWait.SpinUntil(() => File.Exists(oldFile + ".ready") && File.Exists(newFile + ".ready"),
                TimeSpan.FromSeconds(10));
            File.WriteAllText(gate, "");
            h.Check("catalog: two processes keep the latest issue time",
                older.WaitForExit(15000) && newer.WaitForExit(15000) && ready && older.ExitCode == 0 && newer.ExitCode == 0 &&
                SignedBuildCatalog.LoadCached(shared, issued.AddDays(3), publicKey)?.IssuedAt == issued.AddDays(2));
        }
        using (File.Open(SignedBuildCatalog.GetCachePath(shared), FileMode.Open, FileAccess.Read, FileShare.None))
            h.Check("catalog: a locked cache is not treated as absent",
                Throws<IOException>(() => SignedBuildCatalog.Store(json, shared, issued.AddDays(3), publicKey)));
        h.Check("catalog cache: an expired cache yields no builds",
            SignedBuildCatalog.LoadCached(settings, issued.AddDays(400), publicKey) is null);
        File.WriteAllText(SignedBuildCatalog.GetCachePath(settings), json.Replace("0x06000123", "0x06000124"));
        h.Check("catalog cache: a tampered cache yields no builds",
            SignedBuildCatalog.LoadCached(settings, issued.AddDays(1), publicKey) is null);
        h.Check("catalog cache: the product key does not accept a test-key cache",
            SignedBuildCatalog.LoadCachedBuilds(settings).Count == 0);
    }

    private static async Task RunSelfTestTests(TestHarness h)
    {
        string source = Path.Combine(h.NewTempDir(), "원본.hwp");
        CompoundFileFixture.Create(source, FileInspectionHeaders.Hwp5, FileInspectionHeaders.DocInfo);
        byte[] original = File.ReadAllBytes(source);
        string root = h.NewTempDir();

        SelfTestSnapshot untouched = SaveSelfTest.Prepare(source, root);
        h.Check("self-test: the copy lives in its own folder and the original is untouched",
            File.Exists(untouched.CopyPath) && !untouched.CopyPath.StartsWith(Path.GetDirectoryName(source)!, StringComparison.OrdinalIgnoreCase) &&
            File.ReadAllBytes(source).SequenceEqual(original));
        h.Check("self-test: an unsaved copy is reported as not saved",
            SaveSelfTest.Evaluate(untouched, RejitStatus.RequestAccepted) is { Verdict: SelfTestVerdict.NotSaved, ExitCode: 3 });

        SelfTestSnapshot saved = SaveSelfTest.Prepare(source, root);
        CompoundFileFixture.Create(saved.CopyPath, FileInspectionHeaders.Hwp5, FileInspectionHeaders.DocInfo);
        File.SetLastWriteTimeUtc(saved.CopyPath, DateTime.UtcNow);
        h.Check("self-test: a copy saved as HWP with the hook applied passes and notes the edition condition",
            SaveSelfTest.Evaluate(saved, RejitStatus.Applied) is { Verdict: SelfTestVerdict.Passed, ExitCode: 0 } pass &&
            pass.Message.Contains(SaveSelfTest.EditionNote, StringComparison.Ordinal));
        h.Check("self-test: HWP output saved without the hook running is not a pass",
            SaveSelfTest.Evaluate(saved, RejitStatus.RequestAccepted) is { Verdict: SelfTestVerdict.HookNotReached, ExitCode: 5 } &&
            SaveSelfTest.Evaluate(saved, RejitStatus.NotObserved) is { Verdict: SelfTestVerdict.HookNotReached } &&
            SaveSelfTest.Evaluate(saved, RejitStatus.ProcessExited) is { Verdict: SelfTestVerdict.HookNotReached });
        h.Check("self-test: HWP output without the hook applied is not called a pass",
            SaveSelfTest.Evaluate(saved, RejitStatus.Failed) is { Verdict: SelfTestVerdict.NotHooked, ExitCode: 5 });
        h.Check("self-test: a conversion seen by the profiler fails first",
            SaveSelfTest.Evaluate(saved, RejitStatus.ConversionObserved) is { Verdict: SelfTestVerdict.ConversionObserved, ExitCode: 4 });

        string sibling = Path.ChangeExtension(saved.CopyPath, ".hwpx");
        File.WriteAllText(sibling, "PK");
        h.Check("self-test: a new .hwpx beside the copy fails",
            SaveSelfTest.Evaluate(saved, RejitStatus.Applied) is { Verdict: SelfTestVerdict.ConvertedToHwpx } outcome &&
            outcome.EvidencePath == sibling);
        File.Delete(sibling);

        SelfTestSnapshot zipped = SaveSelfTest.Prepare(source, root);
        FileInspectionHeaders.WriteHwpx(zipped.CopyPath);
        File.SetLastWriteTimeUtc(zipped.CopyPath, DateTime.UtcNow);
        h.Check("self-test: HWPX content under the .hwp name fails",
            SaveSelfTest.Evaluate(zipped, RejitStatus.Applied) is { Verdict: SelfTestVerdict.ConvertedToHwpx, ExitCode: 4 });

        SelfTestSnapshot vanished = SaveSelfTest.Prepare(source, root);
        File.Delete(vanished.CopyPath);
        h.Check("self-test: a vanished copy cannot be judged",
            SaveSelfTest.Evaluate(vanished, RejitStatus.Applied) is { Verdict: SelfTestVerdict.Unknown, ExitCode: 5 });

        string text = Path.Combine(h.NewTempDir(), "note.hwp");
        File.WriteAllText(text, "not a document");
        bool refused = false;
        try { SaveSelfTest.Prepare(text, root); }
        catch (InvalidDataException) { refused = true; }
        h.Check("self-test: a non-HWP source is refused before launching", refused);

        var unhooked = new LaunchPlan(@"C:\HNC\Hwp.exe", false, "target-not-found", null, SaveHookLauncher.ProfilerClsid,
            null, SaveHookLauncher.DefaultExpectedSha256, new Dictionary<string, string>());
        SelfTestOutcome skipped = await SaveSelfTest.RunAsync(unhooked, untouched);
        h.Check("self-test: an unhooked plan is not launched and its copy is removed",
            skipped.Verdict == SelfTestVerdict.NotHooked && !Directory.Exists(Path.GetDirectoryName(untouched.CopyPath)));

        // 사본을 만들기 전에 시작할 수 있는지 확인한다.
        h.Check("self-test: an unhooked plan is refused before any copy is made",
            SaveSelfTest.CheckCanStart(unhooked, isHangulRunning: () => throw new InvalidOperationException()) is
                { Verdict: SelfTestVerdict.NotHooked });
        var hookedPlan = unhooked with { Hooked = true, Reason = "build-hash-match" };
        var rejected = SaveSelfTest.Prepare(source, root);
        bool startFailed = false;
        try
        {
            await SaveSelfTest.RunAsync(hookedPlan, rejected, null, isolateConsole: true,
                newLogPath: () => Path.Combine(root, "test.log"),
                launch: () => throw new System.ComponentModel.Win32Exception(5));
        }
        catch (IOException error) when (error.InnerException is System.ComponentModel.Win32Exception)
        {
            startFailed = true;
        }
        h.Check("self-test: launch denial uses the CLI I/O failure path and discards only the unopened copy",
            startFailed && !File.Exists(rejected.CopyPath) && File.ReadAllBytes(source).SequenceEqual(original));
        bool runningRefused = false;
        try { SaveSelfTest.CheckCanStart(hookedPlan, isHangulRunning: () => true); }
        catch (HangulAlreadyRunningException) { runningRefused = true; }
        h.Check("self-test: a running Hangul is refused before any copy is made",
            runningRefused && SaveSelfTest.CheckCanStart(hookedPlan, isHangulRunning: () => false) is null);

        h.Check("self-test: a passed run's copy can be discarded, a failed one stays as evidence until pruned",
            SaveSelfTest.Discard(saved) && !File.Exists(saved.CopyPath) && File.Exists(zipped.CopyPath));
        string foreign = Path.Combine(h.NewTempDir(), SaveSelfTest.CopyFileName);
        File.WriteAllText(foreign, "keep");
        h.Check("self-test: discard never deletes a file that is not a self-test copy",
            !SaveSelfTest.Discard(SaveSelfTest.Capture(foreign)) && File.Exists(foreign));

        string pruneRoot = h.NewTempDir();
        string oldFolder = Path.Combine(pruneRoot, "20261101-010000-000");
        string recentFolder = Path.Combine(pruneRoot, Guid.NewGuid().ToString("N"));
        string otherFolder = Path.Combine(pruneRoot, "other");
        string mixedFolder = Path.Combine(pruneRoot, Guid.NewGuid().ToString("N"));
        string sourceFolder = Path.Combine(pruneRoot, "20261101-020000-000");
        foreach (string folder in new[] { oldFolder, recentFolder, otherFolder, mixedFolder, sourceFolder })
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, SaveSelfTest.CopyFileName), "copy");
        }
        File.WriteAllText(Path.Combine(oldFolder, "save-self-test.hwpx"), "converted");
        File.WriteAllText(Path.Combine(mixedFolder, "notes.txt"), "keep");
        DateTime now = DateTime.UtcNow;
        foreach (string folder in new[] { oldFolder, otherFolder, mixedFolder, sourceFolder })
        {
            foreach (string file in Directory.GetFiles(folder)) File.SetLastWriteTimeUtc(file, now.AddDays(-15));
            Directory.SetLastWriteTimeUtc(folder, now.AddDays(-15));
        }
        File.SetLastWriteTimeUtc(Path.Combine(recentFolder, SaveSelfTest.CopyFileName), now.AddDays(-1));
        Directory.SetLastWriteTimeUtc(recentFolder, now.AddDays(-1));
        h.Check("self-test: pruning keeps recent runs, foreign files, and the folder of the selected source",
            SaveSelfTest.Prune(pruneRoot, SaveSelfTest.Retention, now, sourceFolder) == 1 &&
            !Directory.Exists(oldFolder) && Directory.Exists(recentFolder) && Directory.Exists(otherFolder) &&
            File.Exists(Path.Combine(mixedFolder, "notes.txt")) && File.Exists(Path.Combine(sourceFolder, SaveSelfTest.CopyFileName)));

        string addedFile = Path.Combine(Path.GetDirectoryName(zipped.CopyPath)!, "notes.txt");
        File.WriteAllText(addedFile, "keep");
        h.Check("self-test: immediate cleanup keeps a run folder containing user files",
            !SaveSelfTest.Discard(zipped) && File.Exists(addedFile) && File.Exists(zipped.CopyPath));
    }

    private static async Task RunTransparentTests(TestHarness h)
    {
        var unhooked = new LaunchPlan(@"C:\Hnc\Hwp.exe", false, SaveHookLauncher.CompatibleNeedsOptInReason, null,
            SaveHookLauncher.ProfilerClsid, new string('c', 64), SaveHookLauncher.DefaultExpectedSha256,
            new Dictionary<string, string>(StringComparer.Ordinal)) { BuildLabel = "한글 2024 13.0.0.5000" };
        var hooked = unhooked with { Hooked = true, Reason = "compatible-signature", ProfilerPath = @"C:\p\HwpSaveHookProfiler.dll" };

        h.Check("transparent: 'try this build' is offered only for opt-in builds with a known hash",
            TransparentRunner.CanTryThisBuild(unhooked) &&
            !TransparentRunner.CanTryThisBuild(unhooked with { ActualSha256 = null }) &&
            !TransparentRunner.CanTryThisBuild(unhooked with { Reason = "target-not-found" }) &&
            !TransparentRunner.CanTryThisBuild(hooked));

        int acknowledgements = 0;
        TransparentOperations Ops(Func<LaunchPlan, LaunchPlan> approve, Action<LaunchPlan> launched,
            Func<RejitStatus>? rejit = null, string? previous = null, LaunchPlan? resolved = null) =>
            new TransparentOperations(
                ResolveLaunchAsync: _ => Task.FromResult(new TransparentLaunchResolution(resolved ?? unhooked, true, false, [])),
                ReadSettledStateAsync: (_, _) => Task.FromResult(RunningHangulState.None),
                ReadFinalStateAsync: (_, _) => Task.FromResult(RunningHangulState.None),
                WaitRejitAsync: (_, _, _, _) => Task.FromResult(rejit?.Invoke() ?? RejitStatus.RequestAccepted),
                RepairAssociation: () => { },
                NewRejitLogPath: () => Path.Combine(Path.GetTempPath(), "hwp-test.log"),
                DeleteRejitLog: _ => { },
                WriteSelectedPath: _ => { },
                WriteAutomaticPath: () => { },
                ReadAutomaticPathEnabled: () => false,
                TryWriteDetectedPath: _ => { },
                WithChoiceLock: action => action(),
                HasPathPreference: () => false,
                Launch: (_, plan, _, _, _) =>
                {
                    launched(plan);
                    return new TransparentLaunchResult(Process.GetCurrentProcess(), plan.Hooked);
                })
            {
                ApproveBuild = approve,
                ObserveBuild = _ => previous,
                AcknowledgeBuildChange = _ => acknowledgements++,
            };

        string? shownDetail = null;
        bool offered = false;
        var tryIt = new Interaction((detail, canTry) =>
        {
            shownDetail = detail;
            offered = canTry;
            return NormalModeChoice.TryThisBuild;
        });
        LaunchPlan? started = null;
        int approvals = 0;
        TransparentResult tried = await TransparentRunner.RunAsync([], Path.GetTempPath(), tryIt,
            Ops(plan => { approvals++; return hooked; }, plan => started = plan, previous: "한글 2024 13.0.0.4288"));
        h.Check("transparent: 'try this build' approves once and opens with the hooked plan",
            tried.ExitCode == 0 && offered && approvals == 1 && started is { Hooked: true });
        h.Check("transparent: the normal-mode dialog leads with the build change and marks it as seen",
            shownDetail is not null && shownDetail.StartsWith("한글이 업데이트됐습니다", StringComparison.Ordinal) &&
            shownDetail.Contains("13.0.0.4288") && acknowledgements == 1);

        // 새 빌드가 그대로 후킹되면 확인 창이 뜨지 않는다. 안내는 다음에 런처 창을 열 때 보이도록 남겨 둔다.
        acknowledgements = 0;
        bool asked = false;
        started = null;
        TransparentResult silent = await TransparentRunner.RunAsync([], Path.GetTempPath(),
            new Interaction((_, _) => { asked = true; return NormalModeChoice.Cancel; }),
            Ops(plan => plan, plan => started = plan, previous: "한글 2024 13.0.0.4288", resolved: hooked));
        h.Check("transparent: a build change opened without a dialog stays pending for the launcher window",
            silent.ExitCode == 0 && !asked && started is { Hooked: true } && acknowledgements == 0);

        started = null;
        TransparentResult stillUnhooked = await TransparentRunner.RunAsync([], Path.GetTempPath(), tryIt,
            Ops(plan => plan, plan => started = plan));
        h.Check("transparent: an approval that still cannot hook reports instead of opening silently",
            stillUnhooked.ExitCode == 1 && stillUnhooked.NoticeMessage is not null && started is null);

        started = null;
        TransparentResult normal = await TransparentRunner.RunAsync([], Path.GetTempPath(),
            new Interaction((_, _) => NormalModeChoice.OpenNormal), Ops(_ => throw new InvalidOperationException(), plan => started = plan));
        h.Check("transparent: opening normally never approves the build",
            normal.ExitCode == 0 && started is { Hooked: false });

        TransparentResult converted = await TransparentRunner.RunAsync([], Path.GetTempPath(), tryIt,
            Ops(_ => hooked, _ => { }, rejit: () => RejitStatus.ConversionObserved));
        h.Check("transparent: a conversion seen right after launch is reported",
            converted.ExitCode == 5 && converted.NoticeMessage == LauncherWindowController.ConversionObservedMessage);
    }

    private sealed class Interaction(Func<string, bool, NormalModeChoice> normalMode) : ITransparentInteraction
    {
        public (bool Confirmed, string? SelectedPath) ChooseInstallation(IReadOnlyList<string> choices) => (false, null);
        public NormalModeChoice ConfirmNormalMode(string detail, bool canTryThisBuild) => normalMode(detail, canTryThisBuild);
        public bool ConfirmUnverifiedRunning(string reason) => true;
    }

    private static string? FindRepoFile(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine([dir.FullName, .. parts]);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}

/// <summary>자가 진단 판정용 최소 HWP 5·HWPX 파일.</summary>
internal static class FileInspectionHeaders
{
    public static byte[] Hwp5
    {
        get
        {
            byte[] header = new byte[256];
            Encoding.ASCII.GetBytes("HWP Document File").CopyTo(header, 0);
            header[35] = 5;
            return header;
        }
    }

    public static byte[] DocInfo => [1];

    public static void WriteHwpx(string path)
    {
        File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach ((string name, string content) in new[]
                 {
                     ("mimetype", "application/hwp+zip"), ("Contents/header.xml", "<x/>"), ("Contents/section0.xml", "<x/>"),
                 })
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(content);
        }
    }
}
