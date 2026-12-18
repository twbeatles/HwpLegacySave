using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using HwpSaveHook.Launcher.Discovery;
using HwpSaveHook.Launcher.Inspection;

namespace HwpSaveHook.Launcher.Execution;

/// <summary>
/// HWP 저장 형식 유지를 위한 전용 런처.
/// 대상 Hwp.exe를 해시로 게이트한 뒤, 일치할 때만 CLR 프로파일러 환경변수를 설정해
/// 자식 프로세스로 띄운다. 불일치·프로파일러 없음이면 후킹 없이 그냥 실행(fail-safe).
/// 디스크·서명은 건드리지 않는다.
/// 설계: docs/superpowers/specs/2026-11-26-hwp-save-hook-design.md
/// </summary>

/// <summary>후킹 여부 결정.</summary>
public enum HookDecision
{
    /// <summary>대상 확인됨 + 프로파일러 존재 → 후킹하여 실행.</summary>
    Hook,
    /// <summary>해시 불일치·프로파일러 없음·사용자 강제 → 후킹 없이 그냥 실행(fail-safe).</summary>
    RunWithoutHook,
}

/// <summary>프로파일러를 로드할 CLR 종류. §7 미확정이면 Auto(양쪽 다 설정, 무해).</summary>
public enum ClrKind
{
    /// <summary>CLR 종류 미확정 → COR_*(.NET Framework)와 CORECLR_*(.NET Core) 모두 설정.</summary>
    Auto,
    /// <summary>.NET Framework 4.x → COR_* 패밀리만.</summary>
    NetFramework,
    /// <summary>.NET Core/5+ → CORECLR_* 패밀리만.</summary>
    NetCore,
}

/// <summary>해시 게이트 판정 결과.</summary>
public sealed record GateResult(HookDecision Decision, string Reason, string? ActualSha256);

/// <summary>
/// 프로파일러가 대상 메서드를 확인하는 방식.
/// Verified: 카탈로그의 MVID·토큰과 정확히 일치해야 한다.
/// Compatible: 이름·시그니처로 찾은 메서드가 런처가 분석한 토큰과 같으면 적용한다(검증되지 않은 빌드).
/// </summary>
public enum TargetMode
{
    Verified,
    Compatible,
}

/// <summary>실기 검증을 마친 한글 빌드.</summary>
public sealed record KnownHwpBuild(string Sha256, string Product, string FileVersion, Guid Mvid, int TargetToken);

/// <summary>
/// 검증된 빌드 목록. 새 빌드를 추가하면 profiler/Target.h의 VERIFIED_TARGETS에도 같은 MVID·토큰을 넣는다.
/// 값은 `hwp-save-hook inspect --hwp PATH`로 얻는다.
/// </summary>
public static class HwpBuildCatalog
{
    public static IReadOnlyList<KnownHwpBuild> Verified { get; } =
    [
        // 2026-11 업데이트 빌드. Hwp.HwpFrame::ConvertToHwpxPath. 2026-12-04 실기 검증.
        new("27AEE96D30815EEAE70320BED5EFD399967D502C0E6F7A836948D1F6542DBB63",
            "한글 2018", "10.0.0.14945",
            new Guid("6162895f-bfd6-49f9-8f29-9083891a305e"), 0x060007BA),
        new("8211F34ED67E169C7A957A91BBACB6AA0DED64F642C3E5B112B1EA56CD6BCDD4",
            "한글 2022 교육기관용", "12.0.0.4645",
            new Guid("065aaa74-990a-4f2e-af36-4953def747ee"), 0x06000244),
        // 2026-11 업데이트 빌드. 대상 메서드가 Hwp.HwpEditorFrame으로 옮겨졌다. 2026-12-04 실기 검증.
        new("9F2C3A45081AD3738FF20777D755ABF22EEA1AD2139AB9CC7678516151352E49",
            "한글 2024 기관용", "13.0.0.4288",
            new Guid("e2943e61-628f-44f5-ba85-699e36a2a293"), 0x0600008D),
    ];

    public static KnownHwpBuild? Find(string? sha256) => sha256 is null ? null
        : Verified.FirstOrDefault(build => string.Equals(build.Sha256, sha256, StringComparison.OrdinalIgnoreCase));

    /// <summary>이 목록(Verified)에 넣을 C# 한 항목. inspect가 새 빌드 등록용으로 출력한다.</summary>
    public static string FormatCSharpEntry(KnownHwpBuild build) =>
        $"new(\"{build.Sha256.ToUpperInvariant()}\", \"{build.Product}\", \"{build.FileVersion}\", " +
        $"new Guid(\"{build.Mvid:D}\"), 0x{build.TargetToken:X8}),";

    /// <summary>profiler/Target.h의 VERIFIED_TARGETS에 넣을 한 항목(같은 MVID·토큰).</summary>
    public static string FormatProfilerEntry(KnownHwpBuild build)
    {
        byte[] bytes = build.Mvid.ToByteArray();
        uint data1 = BitConverter.ToUInt32(bytes, 0);
        ushort data2 = BitConverter.ToUInt16(bytes, 4);
        ushort data3 = BitConverter.ToUInt16(bytes, 6);
        string tail = string.Join(", ", bytes.Skip(8).Select(value => $"0x{value:X2}"));
        return $"{{ {{ 0x{data1:X8}, 0x{data2:X4}, 0x{data3:X4}, {{ {tail} }} }}, 0x{build.TargetToken:X8} }},";
    }
}

/// <summary>실행 계획(프로세스를 띄우기 전의 전체 결정). dry-run으로 그대로 출력 가능.</summary>
public sealed record LaunchPlan(
    string HwpPath,
    bool Hooked,
    string Reason,
    string? ProfilerPath,
    string Clsid,
    string? ActualSha256,
    string ExpectedSha256,
    IReadOnlyDictionary<string, string> ProfilerEnvironment)
{
    /// <summary>실행 파일 구조 분석 결과. 해시가 검증 목록에 있으면 분석을 생략한다.</summary>
    public HwpBuildInfo? Build { get; init; }

    /// <summary>후킹 시 프로파일러가 쓰는 확인 방식.</summary>
    public TargetMode TargetMode { get; init; } = TargetMode.Verified;

    /// <summary>ReJIT 대상 메서드 토큰. 실행 로그의 상태 판정에도 쓴다.</summary>
    public int TargetToken { get; init; } = SaveHookLauncher.DefaultTargetToken;

    /// <summary>사람이 읽는 빌드 이름(예: "한글 2022 교육기관용 12.0.0.4645").</summary>
    public string? BuildLabel { get; init; }

    /// <summary>서명된 온라인 검증 목록에서 찾은 빌드. 내장 목록 빌드나 그 밖의 빌드면 null.</summary>
    public KnownHwpBuild? DistributedBuild { get; init; }

    /// <summary>사용자가 이 빌드(SHA-256)에만 실험 적용을 승인해 후킹하는지.</summary>
    public bool ApprovedBuild { get; init; }

    /// <summary>64비트 한글이라 x64 프로파일러로 후킹하는지.</summary>
    public bool Uses64BitProfiler { get; init; }
}

/// <summary>투명 실행(--open) 결과.</summary>
public sealed record TransparentLaunchResult(Process Process, bool AttachedProfiler);

public static class SaveHookLauncher
{
    /// <summary>지원 빌드. 한컴오피스 2022 한글 교육기관용 12.0.0.4645 x86.</summary>
    public const string DefaultExpectedSha256 =
        "8211f34ed67e169c7a957a91bbacb6aa0ded64f642c3e5b112b1ea56cd6bcdd4";

    /// <summary>지원 빌드의 대상 메서드 토큰(Hwp.HwpFrame::ConvertToHwpxPath).</summary>
    public const int DefaultTargetToken = 0x06000244;

    /// <summary>기관용 HWPX 강제 저장 코드가 없는 빌드. 후킹이 필요 없으므로 확인 없이 일반 실행한다.</summary>
    public const string NoForcedHwpxReason = "no-forced-hwpx";

    public const string TargetModeVariable = "HWP_SAVEHOOK_TARGET_MODE";
    public const string TargetTokenVariable = "HWP_SAVEHOOK_TARGET_TOKEN";

    /// <summary>compatible 모드에서 프로파일러가 모듈 MVID까지 대조하도록 넘기는 값(런처가 같은 파일에서 읽은 MVID).</summary>
    public const string TargetMvidVariable = "HWP_SAVEHOOK_TARGET_MVID";

    /// <summary>서명된 온라인 검증 목록에 있는 빌드. 프로파일러는 compatible 모드(토큰·MVID 대조)로 확인한다.</summary>
    public const string CatalogHashMatchReason = "catalog-hash-match";

    /// <summary>대상 메서드 밖에도 HWPX 경로를 만드는 코드가 있어 대상만 바꿔서는 막을 수 없는 빌드.</summary>
    public const string AdditionalConversionPathReason = "additional-conversion-path";

    /// <summary>Hwp.exe가 .NET(Core) apphost인 빌드. 아직 지원하지 않는다.</summary>
    public const string ManagedAppHostReason = "managed-apphost-unsupported";

    /// <summary>검증 목록에 없지만 구조가 같아 사용자가 켜면 적용할 수 있는 빌드.</summary>
    public const string CompatibleNeedsOptInReason = "compatible-needs-opt-in";

    /// <summary>프로파일러 COM 클래스 식별자. C++ 프로파일러의 CLSID와 반드시 일치해야 한다.</summary>
    public const string ProfilerClsid = "{E72ECB74-8EC7-43AE-B9F1-C03CAC1CACD3}";

    public static string DefaultProfilerPath =>
        Path.Combine(AppContext.BaseDirectory, "profiler", "HwpSaveHookProfiler.dll");

    /// <summary>x86 프로파일러 옆 x64\ 폴더의 64비트 프로파일러 경로. 64비트 한글에만 쓴다.</summary>
    public static string GetX64ProfilerPath(string x86ProfilerPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(x86ProfilerPath)) ?? ".", "x64", Path.GetFileName(x86ProfilerPath));

    /// <summary>x86 프로파일러와 함께 64비트 프로파일러 DLL이 존재하는지 확인한다.</summary>
    public static bool HasX64Profiler(string? x86ProfilerPath = null)
    {
        string x86 = Path.GetFullPath(x86ProfilerPath ?? DefaultProfilerPath);
        return File.Exists(x86) && File.Exists(GetX64ProfilerPath(x86));
    }

    /// <summary>이 런처가 로드할 수 있는 자사 프로파일러 경로 목록(x86 기본, 존재하면 x64 포함).</summary>
    internal static IReadOnlyList<string> GetExpectedProfilerPaths(string? x86ProfilerPath = null)
    {
        string x86 = Path.GetFullPath(x86ProfilerPath ?? DefaultProfilerPath);
        string x64 = GetX64ProfilerPath(x86);
        return File.Exists(x64) ? [x86, x64] : [x86];
    }

    /// <summary>
    /// 이 Windows 사용자의 설정(빌드별 승인)과 서명된 온라인 검증 목록을 반영한 실행 계획.
    /// GUI·문서 더블클릭·CLI가 같은 판정을 쓰도록 한 곳에서 묶는다.
    /// </summary>
    public static LaunchPlan CreateUserPlan(string hwpPath, bool forceRunWithoutHook, bool allowCompatible,
        string? profilerDllPath = null, ClrKind clrKind = ClrKind.NetFramework, string? expectedSha256 = null,
        string? settingsDirectory = null) =>
        CreatePlan(hwpPath, profilerDllPath ?? DefaultProfilerPath, ProfilerClsid, clrKind,
            expectedSha256 ?? DefaultExpectedSha256, forceRunWithoutHook, allowCompatible,
            isBuildApproved: sha => Platform.SaveHookSettings.IsBuildApproved(sha, settingsDirectory),
            distributedBuilds: Update.SignedBuildCatalog.LoadCachedBuilds(settingsDirectory));

    /// <summary>파일의 SHA-256(대문자 16진). 존재하지 않으면 null.</summary>
    public static string? TryHashFile(string path)
    {
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using SHA256 hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>바이트의 SHA-256(대문자 16진). TryHashFile과 같은 형식이다.</summary>
    internal static string ToHexHash(byte[] bytes)
    {
        using SHA256 hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "");
    }

    /// <summary>
    /// 프로파일러 attach용 환경변수. 레지스트리 등록을 피하려 *_PROFILER_PATH를 쓴다(설계 §4).
    /// 인라이닝 억제(COR_PRF_DISABLE_INLINING)와 ReJIT은 프로파일러가 SetEventMask로 처리하므로
    /// 여기서 설정하지 않는다. CLR 종류 미확정이면 Auto로 양쪽 패밀리를 모두 설정(무해).
    /// </summary>
    /// <param name="x64ProfilerDllPath">64비트 프로파일러. 주면 *_PROFILER_PATH_64도 설정한다.</param>
    /// <param name="target64Bit">대상 한글이 64비트로 실행되면 true. 공통 *_PROFILER_PATH가 x64 DLL을 가리킨다.</param>
    public static IReadOnlyDictionary<string, string> BuildProfilerEnvironment(
        string profilerDllPath, string clsid, ClrKind clrKind, string? x64ProfilerDllPath = null, bool target64Bit = false)
    {
        string fullPath = Path.GetFullPath(profilerDllPath);
        string? fullPath64 = x64ProfilerDllPath is null ? null : Path.GetFullPath(x64ProfilerDllPath);
        string primary = target64Bit && fullPath64 is not null ? fullPath64 : fullPath;
        var env = new Dictionary<string, string>(StringComparer.Ordinal);

        if (clrKind is ClrKind.NetFramework or ClrKind.Auto)
        {
            env["COR_ENABLE_PROFILING"] = "1";
            env["COR_PROFILER"] = clsid;
            env["COR_PROFILER_PATH"] = primary;
            // 비트폭별 경로가 공통 경로보다 우선한다. 프로세스 비트폭에 맞는 DLL만 로드된다.
            env["COR_PROFILER_PATH_32"] = fullPath;
            if (fullPath64 is not null) env["COR_PROFILER_PATH_64"] = fullPath64;
        }

        if (clrKind is ClrKind.NetCore or ClrKind.Auto)
        {
            env["CORECLR_ENABLE_PROFILING"] = "1";
            env["CORECLR_PROFILER"] = clsid;
            env["CORECLR_PROFILER_PATH"] = primary;
            env["CORECLR_PROFILER_PATH_32"] = fullPath;
            if (fullPath64 is not null) env["CORECLR_PROFILER_PATH_64"] = fullPath64;
        }

        return env;
    }

    /// <summary>해시·프로파일러 존재·환경변수를 묶어 실행 계획을 만든다. 프로세스는 띄우지 않는다.</summary>
    /// <param name="allowCompatible">
    /// 검증 목록에 없지만 대상 메서드 구조가 같은 빌드(한글 2018·2020·2024 등)에도 적용할지 여부.
    /// 사용자가 명시적으로 켰을 때만 true로 넘긴다.
    /// </param>
    /// <param name="isBuildApproved">사용자가 이 SHA-256 빌드에만 실험 적용을 승인했는지. null이면 승인 없음.</param>
    /// <param name="distributedBuilds">서명을 확인한 온라인 검증 목록. null이면 내장 목록만 쓴다.</param>
    public static LaunchPlan CreatePlan(
        string hwpPath, string profilerDllPath, string clsid, ClrKind clrKind, string expectedSha256,
        bool forceRunWithoutHook = false, bool allowCompatible = false,
        Func<string, bool>? isBuildApproved = null, IReadOnlyList<KnownHwpBuild>? distributedBuilds = null)
    {
        string resolvedHwp = Path.GetFullPath(hwpPath);
        string resolvedProfiler = Path.GetFullPath(profilerDllPath);
        bool profilerExists = File.Exists(resolvedProfiler);
        string x64Profiler = GetX64ProfilerPath(resolvedProfiler);
        bool x64ProfilerExists = profilerExists && File.Exists(x64Profiler);
        // 해시와 구조 분석이 같은 바이트를 공유한다. 파일이 크거나 읽지 못하면
        // actual은 null이어서 hwp-unreadable로 거부된다(512MB 초과 포함).
        byte[]? image = HwpBuildInspector.TryReadImage(resolvedHwp);
        string? actual = image is null ? null : ToHexHash(image);
        KnownHwpBuild? known = HwpBuildCatalog.Find(actual);
        KnownHwpBuild? distributed = known is null && actual is not null
            ? distributedBuilds?.FirstOrDefault(entry => string.Equals(entry.Sha256, actual, StringComparison.OrdinalIgnoreCase))
            : null;
        bool expectedMatch = actual is not null && string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase);

        // 검증된 빌드는 카탈로그 값을 쓰고, 그 밖에는 읽은 바이트로 구조를 직접 분석한다.
        // 버전은 카탈로그 빌드의 거부 경로(명시 핀 불일치) 진단에도 쓰이므로 actual이 있으면 읽는다.
        string? fileVersion = actual is not null ? HwpBuildInspector.TryGetFileVersion(resolvedHwp) : null;
        HwpBuildInfo? build = known is null && actual is not null
            ? HwpBuildInspector.InspectResolved(image!, resolvedHwp, fileVersion) : null;
        string? label = known is not null ? $"{known.Product} {known.FileVersion}"
            : distributed is not null ? $"{distributed.Product} {distributed.FileVersion}"
            : build is null ? null
            : string.Join(" ", new[] { build.ProductName, build.FileVersion }.Where(part => !string.IsNullOrEmpty(part)));

        GateResult gate;
        TargetMode mode = TargetMode.Verified;
        bool approved = false;
        int token = known?.TargetToken ?? build?.TargetToken ?? DefaultTargetToken;
        if (forceRunWithoutHook)
        {
            gate = new GateResult(HookDecision.RunWithoutHook, "forced-no-hook", actual);
        }
        else if (!profilerExists)
        {
            gate = new GateResult(HookDecision.RunWithoutHook, "profiler-missing", actual);
        }
        else if (actual is null)
        {
            gate = new GateResult(HookDecision.RunWithoutHook, "hwp-unreadable", null);
        }
        else if (known is not null && (expectedMatch || IsDefaultExpected(expectedSha256)))
        {
            gate = new GateResult(HookDecision.Hook, "build-hash-match", actual);
        }
        else
        {
            // 검증 목록 밖의 빌드는 프로파일러도 이름·시그니처·토큰으로 다시 확인한다(compatible 모드).
            // --expected-sha256로 직접 지정한 해시가 맞으면 개발자 확인으로 보고 구조 판정 없이 시도한다.
            // image는 actual이 null이 아닐 때 non-null이다(위에서 함께 결정된다).
            // 검증된 빌드를 명시 핀으로 다시 고른 경우(위 조건을 통과하지 못한 known)는 그 바이트를 분석한다.
            build ??= HwpBuildInspector.InspectResolved(image!, resolvedHwp, fileVersion);
            token = build.TargetToken ?? DefaultTargetToken;
            if (!expectedMatch && !IsDefaultExpected(expectedSha256))
            {
                // 사용자가 명시한 핀과 실제 해시가 다르면 구조가 맞아도 후킹하지 않는다.
                gate = new GateResult(HookDecision.RunWithoutHook, "expected-hash-mismatch", actual);
            }
            else if (expectedMatch && (known is not null || IsDefaultExpected(expectedSha256)))
            {
                gate = new GateResult(HookDecision.Hook, "build-hash-match", actual);
            }
            else if (expectedMatch)
            {
                gate = new GateResult(HookDecision.Hook, "explicit-hash-match", actual);
            }
            else if (distributed is not null && MatchesDistributed(build, distributed) &&
                     (!build.Is64BitManaged || x64ProfilerExists))
            {
                // 서명된 온라인 목록에 있고, 이 파일에서 읽은 MVID·토큰·IL 지문까지 목록과 같다.
                gate = new GateResult(HookDecision.Hook, CatalogHashMatchReason, actual);
            }
            else
            {
                approved = !allowCompatible && isBuildApproved?.Invoke(actual) == true;
                gate = EvaluateStructure(build, actual, allowCompatible || approved, x64ProfilerExists);
                approved &= gate.Decision == HookDecision.Hook;
            }
            mode = TargetMode.Compatible;
        }

        bool hooked = gate.Decision == HookDecision.Hook;
        bool uses64Bit = hooked && build?.Is64BitManaged == true;
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        if (hooked)
        {
            foreach (KeyValuePair<string, string> entry in BuildProfilerEnvironment(resolvedProfiler, clsid, clrKind,
                         x64ProfilerExists ? x64Profiler : null, uses64Bit))
            {
                env[entry.Key] = entry.Value;
            }
            env[TargetModeVariable] = mode == TargetMode.Compatible ? "compatible" : "verified";
            env[TargetTokenVariable] = $"0x{token:X8}";
            if (mode == TargetMode.Compatible && build?.Mvid is Guid mvid)
            {
                env[TargetMvidVariable] = mvid.ToString("D");
            }
        }

        return new LaunchPlan(
            resolvedHwp, hooked, gate.Reason,
            profilerExists ? resolvedProfiler : null,
            clsid, actual, expectedSha256, env)
        {
            Build = build,
            TargetMode = mode,
            TargetToken = token,
            BuildLabel = string.IsNullOrWhiteSpace(label) ? null : label,
            DistributedBuild = gate.Reason == CatalogHashMatchReason ? distributed : null,
            ApprovedBuild = approved,
            Uses64BitProfiler = uses64Bit,
        };
    }

    /// <summary>온라인 목록의 값이 이 파일에서 직접 읽은 값과 모두 같은지. 목록만 믿고 후킹하지 않는다.</summary>
    internal static bool MatchesDistributed(HwpBuildInfo build, KnownHwpBuild entry) =>
        build.HasCompatibleTarget && build.AdditionalConversionCallers.Count == 0 &&
        build.AppHostAssemblyPath is null &&
        build.Mvid == entry.Mvid && build.TargetToken == entry.TargetToken;

    private static bool IsDefaultExpected(string expectedSha256) =>
        string.Equals(expectedSha256, DefaultExpectedSha256, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 검증 목록에 없는 빌드의 구조 판정. 네이티브 빌드나 대상 메서드가 없는 빌드는 후킹하지 않는다.
    /// 구조가 같아도 메서드의 의미가 바뀌었을 수 있으므로 사용자가 켠 경우에만 적용한다.
    /// </summary>
    /// <param name="x64ProfilerAvailable">64비트 프로파일러(profiler\x64)가 있으면 64비트 관리 빌드도 같은 기준으로 판정한다.</param>
    public static GateResult EvaluateStructure(HwpBuildInfo? build, string? actual, bool allowCompatible,
        bool x64ProfilerAvailable = false)
    {
        if (build is null || build.Kind == HwpBuildKind.Unreadable)
        {
            return new(HookDecision.RunWithoutHook, "build-hash-mismatch", actual);
        }
        if (build.AppHostAssemblyPath is not null)
        {
            // .NET(Core)로 옮긴 한글: CoreCLR 프로파일링과 모듈 경로(Hwp.dll) 처리를 아직 실기 검증하지 않았다.
            return new(HookDecision.RunWithoutHook, ManagedAppHostReason, actual);
        }
        if (build.Kind == HwpBuildKind.Native)
        {
            return new(HookDecision.RunWithoutHook, "native-build-unsupported", actual);
        }
        if (!build.IsX86 && !(build.Is64BitManaged && x64ProfilerAvailable))
        {
            // 64비트 managed 빌드인데 x64 프로파일러가 없거나, ARM64 등 프로파일러가 없는 아키텍처.
            // target-not-found로 뭉뚱그리면 사용자가 엉뚱한 방향(재설치 등)으로 대응한다.
            return new(HookDecision.RunWithoutHook, "unsupported-architecture", actual);
        }
        if (!build.HasTargetMethod)
        {
            // 대상 메서드도, 에디션 판정·HWPX 경로 생성 코드도 없는 빌드(예: 한글 2024 13.0.0.711)는
            // 기관용 강제 변환이 없어 일반 실행이 곧 HWP 저장이다. 흔적이 있거나 판단할 수 없으면 기존처럼 미지원이다.
            return new(HookDecision.RunWithoutHook,
                build.ForcedHwpxCode == false ? NoForcedHwpxReason : "target-not-found", actual);
        }
        if (!build.TargetSemanticsMatch)
        {
            // 이름·시그니처는 같지만 본문이 에디션 판정·HWPX 경로 생성을 하지 않는다. false 반환의 의미를 보장할 수 없다.
            return new(HookDecision.RunWithoutHook, "target-semantics-differ", actual);
        }
        if (build.AdditionalConversionCallers.Count > 0)
        {
            // 다른 메서드도 HWPX 경로를 만든다. 대상만 false로 바꾸면 그 경로로 HWPX가 저장될 수 있다.
            return new(HookDecision.RunWithoutHook, AdditionalConversionPathReason, actual);
        }
        if (allowCompatible)
        {
            return new(HookDecision.Hook, "compatible-signature", actual);
        }
        return new(HookDecision.RunWithoutHook, CompatibleNeedsOptInReason, actual);
    }

    /// <summary>실행 계획의 빌드·적용 가능 여부를 사람이 읽는 문장으로 바꾼다. GUI와 투명 실행이 함께 쓴다.</summary>
    public static string DescribePlan(LaunchPlan? plan)
    {
        if (plan is null) return "한글 실행 파일을 찾지 못했습니다.";
        string label = plan.BuildLabel ?? "알 수 없는 한글 빌드";
        return plan.Reason switch
        {
            "build-hash-match" => $"{label} · 검증된 빌드 · HWP 저장 고정 가능",
            "explicit-hash-match" => $"{label} · 직접 지정한 해시와 일치 · HWP 저장 고정 가능(개발자 확인)",
            "expected-hash-mismatch" => "지정한 해시와 다른 한글 실행 파일입니다. --expected-sha256 값을 확인하세요.",
            CatalogHashMatchReason => $"{label} · 온라인 검증 목록에 등록된 빌드 · HWP 저장 고정 가능",
            "compatible-signature" => plan.ApprovedBuild
                ? $"{label} · 검증 목록에 없는 빌드 · 이 빌드에만 실험 적용을 승인해 HWP 저장 고정을 적용합니다."
                : $"{label} · 검증 목록에 없는 빌드 · 같은 방식이 통하는 구조라 실험적으로 HWP 저장 고정을 적용합니다.",
            CompatibleNeedsOptInReason => $"{label} · 검증 목록에 없는 빌드입니다. 같은 방식이 통하는 구조라 [이 빌드에 실험 적용]을 누르거나 [고급 설정]의 '검증되지 않은 한글 버전에도 시도'를 켜면 적용할 수 있습니다.",
            AdditionalConversionPathReason => $"{label} · 이 한글에는 HWPX로 바꾸는 경로가 하나 더 있어 HWP 저장 고정을 적용하지 않습니다. 이 빌드를 지원하는 런처 업데이트를 기다려 주세요.",
            ManagedAppHostReason => $"{label} · 한글이 새 .NET 실행 구조로 바뀌어 아직 HWP 저장 고정을 지원하지 않습니다. 이 구조를 지원하는 런처 업데이트를 기다려 주세요.",
            "native-build-unsupported" => $"{label} · .NET 기반이 아닌 Hwp.exe라 이 한글에는 HWP 저장 고정을 적용할 수 없습니다.",
            "unsupported-architecture" => $"{label} · 이 한글의 실행 비트폭(64비트 등)에 맞는 구성 파일이 없어 HWP 저장 고정을 적용할 수 없습니다. 런처 ZIP을 최신 버전으로 다시 풀어 주세요.",
            NoForcedHwpxReason => $"{label} · 이 빌드는 HWPX로 강제 저장하지 않아 고정이 필요 없습니다. 한글의 [도구] → [환경 설정] → [파일]에서 고른 형식대로 저장됩니다.",
            "target-not-found" => $"{label} · 저장 형식을 바꾸는 코드를 찾지 못해 이 한글에는 HWP 저장 고정을 적용할 수 없습니다.",
            "target-semantics-differ" => $"{label} · 저장 형식을 바꾸는 코드의 동작이 검증된 빌드와 달라 HWP 저장 고정을 적용하지 않습니다.",
            "profiler-missing" => "런처 구성 파일(profiler 폴더의 DLL)이 없어 HWP 저장 고정을 적용할 수 없습니다. 런처 ZIP을 다시 풀어 주세요.",
            "build-hash-mismatch" => "검증된 빌드와 다른 한글이라 HWP 저장 고정을 적용할 수 없습니다.",
            "hwp-unreadable" => "한글 실행 파일을 읽을 수 없습니다.",
            "forced-no-hook" => $"{label} · HWP 저장 고정 꺼짐",
            _ => label,
        };
    }

    /// <summary>
    /// 계획대로 자식 Hwp.exe를 띄운다. 후킹 환경변수는 자식에게만 설정되고 상속된다.
    /// 이미 열려 있던 한글에는 영향 없다(설계 §6-4). 디스크·서명 무변경.
    /// </summary>
    public static Process Launch(LaunchPlan plan, IEnumerable<string>? hwpArguments = null, string? profilerLog = null) =>
        Launch(plan, hwpArguments, profilerLog, isolateConsole: false);

    internal static Process Launch(LaunchPlan plan, IEnumerable<string>? hwpArguments, string? profilerLog, bool isolateConsole)
    {
        ProcessStartInfo startInfo = CreateStartInfo(plan, applyProfiler: plan.Hooked, hwpArguments, profilerLog, isolateConsole);
        return StartSingleInstance(IsHangulRunningInSession, () =>
        {
            Process process = Process.Start(startInfo)
                ?? throw new InvalidOperationException($"Failed to start {plan.HwpPath}.");
            if (isolateConsole)
            {
                process.OutputDataReceived += (_, _) => { };
                process.ErrorDataReceived += (_, _) => { };
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
            return process;
        });
    }

    internal static (LaunchPlan Plan, bool ModeChanged) RecheckLaunchPlan(
        LaunchPlan displayedPlan, bool useHook, Func<bool, LaunchPlan> createPlan)
    {
        LaunchPlan plan = createPlan(!useHook);
        return (plan, (useHook && displayedPlan.Hooked) != plan.Hooked);
    }

    /// <summary>
    /// 투명 래퍼(--open)용 실행. 후킹 계획이면 한글 실행 여부와 관계없이 프로파일러를 연결한다.
    /// 한글이 이미 실행 중이면 새 프로세스는 문서를 기존 창으로 넘기고 바로 끝난다(약 0.3초 추가).
    /// 기존 창이 아직 준비되지 않아 새 프로세스가 독립 인스턴스로 남더라도 저장 모드를 적용한다.
    /// 시작이나 내보내기가 진행 중이면 같은 뮤텍스로 대기하고, 실행 직전에 설치 경로를 확인한다.
    /// </summary>
    public static TransparentLaunchResult LaunchTransparent(
        LaunchPlan plan, IEnumerable<string>? hwpArguments = null, string? profilerLog = null,
        RunningHangulState? approvedUnverifiedState = null) =>
        LaunchTransparentCore(plan, hwpArguments, profilerLog,
            startInfo => Process.Start(startInfo) ?? throw new InvalidOperationException($"Failed to start {plan.HwpPath}."),
            beforeStart: () =>
            {
                RunningHangulState current = HangulProcesses.GetStateForPath(plan.HwpPath,
                    plan.Hooked ? plan.TargetToken : null);
                // 잠금을 쥔 채 기다리면 동시에 연 다른 문서의 런처가 시간 초과된다. 시작 중이면 호출자가 잠금 밖에서 기다린다.
                bool starting = plan.Hooked && current is RunningHangulState.SomeUnhooked or RunningHangulState.Unknown &&
                                current != approvedUnverifiedState &&
                                HangulProcesses.HasStartingInstance(HangulProcesses.StartupWindow);
                ValidateTransparentState(plan.Hooked, current, approvedUnverifiedState, starting);
            });

    /// <param name="hangulStarting">
    /// 방금 시작된 한글이 있어 미적용·확인 불가가 시작 과정의 일시 상태일 수 있으면 true.
    /// 이때는 거부 대신 <see cref="HangulStartingException"/>으로 다시 시도를 요청한다.
    /// </param>
    internal static void ValidateTransparentState(bool hooked, RunningHangulState current,
        RunningHangulState? approvedUnverifiedState, bool hangulStarting = false)
    {
        // 다른 설치본 차단은 후킹 안 된 창으로 문서가 넘어가는 것을 막는 장치다. 일반 모드(OFF·미지원 빌드)는
        // 지킬 대상이 없으므로 지정한 Hwp.exe를 그대로 실행해 한글의 단일 인스턴스 동작에 맡긴다.
        if (hooked && current == RunningHangulState.OtherInstallation)
            throw new HangulAlreadyRunningException("다른 경로의 한글이 실행 중입니다. 문서를 저장하고 한글을 모두 닫은 뒤 다시 여세요.");
        if (hooked && current is RunningHangulState.SomeUnhooked or RunningHangulState.Unknown &&
            current != approvedUnverifiedState)
        {
            if (hangulStarting)
                throw new HangulStartingException("한글이 시작되는 중입니다. 잠시 후 다시 시도하세요.");
            throw new HangulAlreadyRunningException("실행 중인 한글의 HWP 저장 고정 상태가 바뀌었습니다. 문서를 다시 열어 주세요.");
        }
    }

    internal static TransparentLaunchResult LaunchTransparentCore(
        LaunchPlan plan,
        IEnumerable<string>? hwpArguments,
        string? profilerLog,
        Func<ProcessStartInfo, Process> startProcess,
        string mutexName = @"Local\HwpSaveHook.Launch",
        Action? beforeStart = null,
        TimeSpan? mutexTimeout = null)
    {
        using var mutex = new Mutex(false, mutexName);
        bool ownsMutex;
        try { ownsMutex = mutex.WaitOne(mutexTimeout ?? TimeSpan.FromSeconds(5)); }
        catch (AbandonedMutexException) { ownsMutex = true; }
        if (!ownsMutex)
            throw new HangulAlreadyRunningException("한글 시작 또는 HWP 내보내기가 진행 중입니다. 작업이 끝난 뒤 문서를 다시 열어 주세요.");

        try
        {
            beforeStart?.Invoke();
            bool attachProfiler = plan.Hooked;
            ProcessStartInfo startInfo = CreateStartInfo(plan, attachProfiler, hwpArguments, profilerLog);
            return new TransparentLaunchResult(startProcess(startInfo), attachProfiler);
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    internal static ProcessStartInfo CreateStartInfo(
        LaunchPlan plan, bool applyProfiler, IEnumerable<string>? hwpArguments, string? profilerLog, bool isolateConsole = false)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = plan.HwpPath,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(plan.HwpPath) ?? Environment.CurrentDirectory,
            RedirectStandardOutput = isolateConsole,
            RedirectStandardError = isolateConsole,
        };

#if NETFRAMEWORK
        startInfo.Arguments = string.Join(" ", (hwpArguments ?? Enumerable.Empty<string>()).Select(QuoteArgument));
#else
        foreach (string argument in hwpArguments ?? Enumerable.Empty<string>())
        {
            startInfo.ArgumentList.Add(argument);
        }
#endif

        foreach (string family in new[] { "COR", "CORECLR" })
        {
            foreach (string suffix in new[] { "ENABLE_PROFILING", "PROFILER", "PROFILER_PATH", "PROFILER_PATH_32", "PROFILER_PATH_64" })
            {
                startInfo.Environment.Remove($"{family}_{suffix}");
            }
        }
        // 상속된 이전 실행의 대상 값을 지운다. HWP_SAVEHOOK_ALERT는 사용자가 정하는 동작 옵션이라 그대로 넘긴다.
        foreach (string name in new[] { TargetModeVariable, TargetTokenVariable, TargetMvidVariable, "HWP_SAVEHOOK_LOG" })
        {
            startInfo.Environment.Remove(name);
        }

        if (applyProfiler)
        {
            foreach (KeyValuePair<string, string> entry in plan.ProfilerEnvironment)
            {
                startInfo.Environment[entry.Key] = entry.Value;
            }

            if (profilerLog is not null)
            {
                startInfo.Environment["HWP_SAVEHOOK_LOG"] = Path.GetFullPath(profilerLog);
            }
        }

        return startInfo;
    }

    internal static T StartSingleInstance<T>(Func<bool> isRunning, Func<T> start, string mutexName = @"Local\HwpSaveHook.Launch")
    {
        using var mutex = new Mutex(false, mutexName);
        bool ownsMutex;
        try { ownsMutex = mutex.WaitOne(TimeSpan.FromSeconds(3)); }
        catch (AbandonedMutexException) { ownsMutex = true; }
        if (!ownsMutex) throw new HangulAlreadyRunningException("한글 시작, HWP 내보내기 또는 업데이트가 진행 중입니다. 작업이 끝난 뒤 다시 시도하세요.");

        try
        {
            if (isRunning()) throw new HangulAlreadyRunningException("실행 중인 한글이 있습니다. 열린 문서를 저장하고 한글을 모두 닫은 뒤 다시 시도하세요.");
            return start();
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    public static bool IsHangulRunningInSession()
    {
        using Process current = Process.GetCurrentProcess();
        int session = current.SessionId;
        Process[] instances = Process.GetProcessesByName("Hwp");
        try
        {
            const int errorAccessDenied = 5;
            foreach (Process instance in instances)
            {
                try
                {
                    if (instance.SessionId != session) continue;
                    if (instance.HasExited) continue;
                    // 같은 이름의 다른 프로그램 때문에 실행을 막지 않는다. 알 수 없으면 실행 중으로 본다.
                    if (!HangulProcesses.LooksLikeHangulInstance(instance)) continue;
                    return true;
                }
                catch (InvalidOperationException)
                {
                    // 스냅샷 이후 종료된 프로세스는 건너뛴다.
                }
                catch (Win32Exception error) when (error.NativeErrorCode == errorAccessDenied)
                {
                    // 같은 세션의 관리자 권한 Hwp.exe 등 핸들 조회가 거부되면 실행 중으로 간주한다.
                    return true;
                }
                catch (Win32Exception)
                {
                    // ERROR_INVALID_PARAMETER(87) 등 프로세스 종료 경합 오류는 건너뛴다.
                }
            }
            return false;
        }
        finally
        {
            foreach (Process instance in instances) instance.Dispose();
        }
    }

#if NETFRAMEWORK
    // Windows treats runs of backslashes specially before quotes and the closing delimiter.
    private static string QuoteArgument(string argument)
    {
        var quoted = new StringBuilder().Append('"');
        int backslashes = 0;
        foreach (char character in argument)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }
            quoted.Append('\\', character == '"' ? (backslashes * 2) + 1 : backslashes).Append(character);
            backslashes = 0;
        }
        return quoted.Append('\\', backslashes * 2).Append('"').ToString();
    }
#endif
}

public class HangulAlreadyRunningException(string message) : InvalidOperationException(message);

/// <summary>다른 런처가 방금 띄운 한글의 상태가 아직 정해지지 않았다. 잠금을 놓고 기다린 뒤 다시 시도한다.</summary>
public sealed class HangulStartingException(string message) : HangulAlreadyRunningException(message);
