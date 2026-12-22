using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
namespace HwpSaveHook.Launcher.Inspection;

/// <summary>Hwp.exe의 실행 파일 구조 분류.</summary>
public enum HwpBuildKind
{
    /// <summary>파일을 읽지 못했거나 PE가 아니다.</summary>
    Unreadable,
    /// <summary>CLR 헤더가 없는 네이티브 실행 파일. CLR 프로파일러 방식을 적용할 수 없다.</summary>
    Native,
    /// <summary>.NET 어셈블리.</summary>
    Managed,
}

/// <summary>실행 파일이 실제로 실행될 비트폭. 프로파일러 DLL의 비트폭과 맞아야 한다.</summary>
public enum ImageArchitecture
{
    /// <summary>판정하지 않았거나 알 수 없다.</summary>
    Unknown,
    /// <summary>32비트 전용(x86 + 32BITREQUIRED 또는 x86 네이티브).</summary>
    X86,
    /// <summary>AnyCPU 관리 어셈블리. 64비트 Windows에서는 64비트로 실행된다.</summary>
    AnyCpu,
    /// <summary>x64(PE32+).</summary>
    X64,
    /// <summary>그 밖의 아키텍처(ARM64 등). 이 런처의 프로파일러가 없다.</summary>
    Other,
}

/// <summary>
/// 설치된 Hwp.exe를 읽기 전용으로 분석한 결과.
/// <see cref="TargetToken"/>은 <c>Hwp.HwpFrame::ConvertToHwpxPath(ref string, ref string) : bool</c>를
/// 정확한 시그니처로 찾았을 때만 값이 있다.
/// </summary>
public sealed record HwpBuildInfo(
    HwpBuildKind Kind,
    string? FileVersion,
    string? ProductName,
    bool IsX86,
    Guid? Mvid,
    string? RuntimeVersion,
    int? TargetToken,
    string? Error)
{
    /// <summary>대상 메서드 본문이 호출하는 메서드 이름(중복 제거, 등장 순서).</summary>
    public IReadOnlyList<string> TargetCalls { get; init; } = [];

    /// <summary>대상 메서드를 찾은 타입(예: Hwp.HwpEditorFrame). 찾지 못했으면 null.</summary>
    public string? TargetType { get; init; }

    /// <summary>
    /// 메서드 본문이 한글 2022와 같은 의미(에디션을 확인한 뒤에만 경로를 HWPX로 바꿈)로 보이는지.
    /// 에디션 판정(IsGovernmentProduct 또는 IsEducationProduct)이 GetUniqueHwpxPath보다 먼저 호출되어야 한다.
    /// 호출 존재만으로는 분기·순서가 뒤바뀐 빌드를 걸러내지 못한다(ISSUE-001).
    /// </summary>
    public bool TargetSemanticsMatch => HwpBuildInspector.MatchesSemantics(TargetCalls);

    /// <summary>실행 비트폭. <see cref="IsX86"/>는 기존 판정과의 호환을 위해 그대로 둔다.</summary>
    public ImageArchitecture Architecture { get; init; }

    /// <summary>64비트로 실행되는 관리 빌드(x64 또는 AnyCPU). x64 프로파일러가 있어야 후킹할 수 있다.</summary>
    public bool Is64BitManaged => Kind == HwpBuildKind.Managed && !IsX86 && Architecture is ImageArchitecture.X64 or ImageArchitecture.AnyCpu;

    public bool HasTargetMethod => Kind == HwpBuildKind.Managed && (IsX86 || Is64BitManaged) && TargetToken is not null;

    public bool HasCompatibleTarget => HasTargetMethod && TargetSemanticsMatch;

    /// <summary>
    /// 대상 메서드를 알려진 타입 목록(<see cref="HwpBuildInspector.TargetTypeNames"/>)이 아니라
    /// Hwp 네임스페이스 전체를 찾아서 발견했는지. 한컴이 메서드를 새 타입으로 옮긴 빌드다.
    /// </summary>
    public bool TargetFoundByScan { get; init; }

    /// <summary>
    /// 대상 메서드 말고도 HWPX 경로 생성(GetUniqueHwpxPath)을 부르는 메서드, 그리고 대상 메서드를 부르지 않고
    /// 변환 안내(ShowHwpxConvertedMessage)를 띄우는 메서드("타입::메서드"). 비어 있지 않으면 대상 메서드만 바꿔서는 HWPX 전환을 모두 막는다고 볼 수 없다.
    /// </summary>
    public IReadOnlyList<string> AdditionalConversionCallers { get; init; } = [];

    /// <summary>
    /// Hwp.exe가 .NET(Core) apphost일 때 실제 코드가 든 어셈블리(Hwp.dll) 경로. 아니면 null.
    /// 이때 나머지 필드는 그 어셈블리를 분석한 결과다.
    /// </summary>
    public string? AppHostAssemblyPath { get; init; }

    /// <summary>
    /// 대상 메서드가 없는 x86·64비트 관리 빌드에서만 채운다. 기관용 HWPX 강제 저장 코드의 흔적이 있으면 true,
    /// Hwp.exe와 에디션 모듈을 모두 읽었는데 없으면 false, 판단할 수 없으면 null.
    /// </summary>
    public bool? ForcedHwpxCode { get; init; }
}

/// <summary>
/// 외부 패키지 없이 ECMA-335 메타데이터에서 대상 메서드를 찾는다.
/// .NET Framework 4.8 GUI와 .NET 10 CLI가 같은 코드를 쓴다.
/// </summary>
public static class HwpBuildInspector
{
    public const string TargetTypeNamespace = "Hwp";
    public const string TargetTypeName = "HwpFrame";

    /// <summary>
    /// 대상 메서드를 찾을 타입 후보. 한글 2022는 HwpFrame, 한글 2024 13.0.0.4288은 HwpEditorFrame에 있다.
    /// profiler/Target.h의 TARGET_TYPE_NAMES와 같은 목록을 유지한다. 두 곳 이상에서 찾으면 모호하므로 대상 없음으로 본다.
    /// </summary>
    public static IReadOnlyList<string> TargetTypeNames { get; } = [TargetTypeName, "HwpEditorFrame"];
    public const string TargetMethodName = "ConvertToHwpxPath";

    /// <summary>instance bool (ref string, ref string)</summary>
    internal static readonly byte[] TargetSignature = [0x20, 0x02, 0x02, 0x10, 0x0E, 0x10, 0x0E];

    private const long MaxImageBytes = 512L * 1024 * 1024;

    /// <summary>해시와 구조 분석이 바이트를 공유하도록 파일을 한 번만 읽는다. 크기 초과·읽기 실패면 null.</summary>
    internal static byte[]? TryReadImage(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxImageBytes) return null;
            return File.ReadAllBytes(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>버전 정보만 가볍게 읽는다. Inspect의 버전 판독과 같은 예외 범위를 쓴다.</summary>
    internal static string? TryGetFileVersion(string path)
    {
        try { return FileVersionInfo.GetVersionInfo(path).FileVersion?.Trim(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FileNotFoundException) { return null; }
    }

    /// <summary>
    /// IL 지문. 한글 2022 교육기관용의 ConvertToHwpxPath는 에디션을 확인한 뒤에만 고유한 .hwpx 경로를 만든다.
    /// 호출이 존재해도 순서가 뒤바뀌면(검증 전 경로 생성 등) 반환값의 의미가 달라졌을 수 있어 false 반환을 적용하지 않는다.
    /// <paramref name="calls"/>는 등장 순서(중복 제거)이며, 에디션 판정이 GetUniqueHwpxPath보다 앞에 있어야 한다.
    /// </summary>
    internal static bool MatchesSemantics(IReadOnlyList<string> calls)
    {
        int edition = -1, unique = -1;
        for (int i = 0; i < calls.Count; i++)
        {
            if (edition < 0 && (calls[i] == "IsGovernmentProduct" || calls[i] == "IsEducationProduct"))
                edition = i;
            if (calls[i] == "GetUniqueHwpxPath")
            {
                unique = i;
                break;
            }
        }
        return edition >= 0 && unique > edition;
    }

    public static HwpBuildInfo Inspect(string path)
    {
        string? fileVersion = null;
        try { fileVersion = FileVersionInfo.GetVersionInfo(path).FileVersion?.Trim(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FileNotFoundException) { }

        byte[] image;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return Fail("file-not-found");
            if (info.Length > MaxImageBytes) return Fail("file-too-large");
            image = File.ReadAllBytes(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Fail(error.Message);
        }

        return InspectResolved(image, path, fileVersion);

        HwpBuildInfo Fail(string reason) =>
            new(HwpBuildKind.Unreadable, fileVersion, DescribeProduct(fileVersion), false, null, null, null, reason);
    }

    /// <summary>
    /// 이미 읽은 Hwp.exe 바이트를 구조 분석·apphost 확인·강제 변환 흔적 확인까지 마친다.
    /// <see cref="Inspect(string)"/>와 실행 계획(CreatePlan)이 같은 판정을 쓰도록 한 곳에 둔다.
    /// </summary>
    internal static HwpBuildInfo InspectResolved(byte[] image, string path, string? fileVersion)
    {
        HwpBuildInfo result = InspectImage(image);
        if (result.Kind == HwpBuildKind.Native && TryInspectAppHost(path, result) is HwpBuildInfo appHost)
        {
            result = appHost;
        }
        else
        {
            result = WithForcedHwpxCheck(result, image, path);
        }
        return result with { FileVersion = fileVersion, ProductName = DescribeProduct(fileVersion) };
    }

    /// <summary>
    /// .NET(Core) 앱은 Hwp.exe가 네이티브 apphost이고 코드는 같은 이름의 .dll에 있다(Hwp.runtimeconfig.json이 함께 있음).
    /// 이 구조를 "네이티브 빌드"로 오인해 엉뚱한 안내를 하지 않도록, 그 .dll을 분석한 결과를 돌려준다.
    /// apphost가 아니면 null.
    /// </summary>
    internal static HwpBuildInfo? TryInspectAppHost(string exePath, HwpBuildInfo native)
    {
        try
        {
            string runtimeConfig = Path.ChangeExtension(exePath, ".runtimeconfig.json");
            string assembly = Path.ChangeExtension(exePath, ".dll");
            if (!File.Exists(runtimeConfig) || !File.Exists(assembly)) return null;
            var info = new FileInfo(assembly);
            if (info.Length > MaxImageBytes) return null;
            byte[] bytes = File.ReadAllBytes(assembly);
            HwpBuildInfo managed = InspectImage(bytes);
            if (managed.Kind != HwpBuildKind.Managed) return null;
            // 프로세스 비트폭은 apphost(네이티브 EXE)가 정한다. Kind도 Hwp.exe 자체(네이티브)를 따른다:
            // .dll 분석 결과(토큰·MVID)는 진단용으로만 붙이고, HasTargetMethod가 false라 어떤 경로로도 후킹되지 않는다.
            return managed with
            {
                Kind = HwpBuildKind.Native,
                IsX86 = native.Architecture == ImageArchitecture.X86,
                Architecture = native.Architecture,
                AppHostAssemblyPath = info.FullName,
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException
                                      or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// 파일 버전의 주 번호로 제품 이름을 추정한다(한컴오피스 설치 폴더 HOffice{주번호}0과 같은 규칙).
    /// 9.x는 2014 VP와 NEO가 같은 주 번호를 써서 함께 표기한다.
    /// </summary>
    public static string? DescribeProduct(string? fileVersion)
    {
        if (fileVersion is null) return null;
        string head = fileVersion.Split('.', ',', ' ')[0];
        if (!int.TryParse(head, out int major)) return null;
        return major switch
        {
            8 => "한글 2010",
            9 => "한글 2014/NEO",
            10 => "한글 2018",
            11 => "한글 2020",
            12 => "한글 2022",
            13 => "한글 2024",
            > 13 => $"한글 (버전 {major})",
            _ => null,
        };
    }

    /// <summary>설치본 목록에 보일 이름(제품명과 파일 버전). 읽지 못하면 "한글".</summary>
    internal static string DescribeInstallation(string path)
    {
        try
        {
            string? version = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileVersion;
            string name = DescribeProduct(version) ?? "한글";
            return string.IsNullOrWhiteSpace(version) ? name : $"{name} ({version!.Trim()})";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
                                      or NotSupportedException or System.Security.SecurityException)
        {
            return "한글";
        }
    }

    /// <summary>
    /// 기관용 HWPX 강제 저장 코드의 흔적. 한글 2022는 Hwp.exe와 HncOfficeModule.dll에 있다.
    /// 메서드 이름이 바뀌어도 전환 안내(ShowHwpxConvertedMessage, 리소스 키 IDS_HwpxConvertDoneMsg)가 남으면 찾는다.
    /// 리소스 키는 .NET 사용자 문자열 힙(#US)에 UTF-16으로 들어가므로 두 인코딩을 모두 본다.
    /// HncCertificationProxy처럼 일반 빌드에도 있는 이름은 넣지 않는다(한글 2024 13.0.0.711 오탐 방지).
    /// </summary>
    internal static readonly string[] ForcedHwpxMarkers =
        ["ConvertToHwpxPath", "GetUniqueHwpxPath", "IsEducationProduct", "IsGovernmentProduct",
         "ShowHwpxConvertedMessage", "IDS_HwpxConvertDoneMsg"];

    private static readonly byte[][] ForcedHwpxMarkerPatterns = ForcedHwpxMarkers
        .SelectMany(marker => new[] { Encoding.ASCII.GetBytes(marker), Encoding.Unicode.GetBytes(marker) })
        .ToArray();

    /// <summary>강제 변환 후 표시되는 안내 메서드. 프로파일러가 이 메서드의 JIT를 "실제 전환이 일어남"의 신호로 쓴다.</summary>
    public const string ConversionNoticeMethodName = "ShowHwpxConvertedMessage";

    /// <summary>HWPX 경로를 만드는 메서드. 대상 메서드 밖에서 부르면 다른 전환 경로가 있다는 뜻이다.</summary>
    public const string HwpxPathMethodName = "GetUniqueHwpxPath";

    /// <summary>한글 2022·2024에서 에디션(교육·공공기관용) 판정 메서드를 제공하는 어셈블리. 한글 2018은 HncOfficeModule100.dll처럼 버전 번호가 붙는다.</summary>
    internal const string EditionModuleName = "HncOfficeModule.dll";
    private const string EditionModuleSearchPattern = "HncOfficeModule*.dll";

    private const long MaxModuleBytes = 64L * 1024 * 1024;

    /// <summary>
    /// 대상 메서드가 없는 x86·64비트 관리 빌드에만 <see cref="HwpBuildInfo.ForcedHwpxCode"/>를 채운다.
    /// 대상 메서드가 있거나 후킹할 수 없는 빌드는 기존 판정이 우선하므로 읽지 않는다.
    /// </summary>
    internal static HwpBuildInfo WithForcedHwpxCheck(HwpBuildInfo build, byte[] image, string hwpPath) =>
        build.Kind == HwpBuildKind.Managed && (build.IsX86 || build.Is64BitManaged) && build.TargetToken is null
            ? build with { ForcedHwpxCode = DetectForcedHwpxCode(image, hwpPath) }
            : build;

    /// <summary>
    /// 대상 메서드를 찾지 못한 빌드에 기관용 HWPX 강제 저장 코드가 있는지 메서드 이름으로 추정한다.
    /// 예: 한글 2024 13.0.0.711에는 ConvertToHwpxPath도 에디션 판정도 없어 강제 변환이 일어나지 않는다.
    /// 이름이 Hwp.exe나 에디션 모듈 어디에든 있으면 true(다른 곳으로 옮겨졌을 수 있다)를 돌려준다.
    /// 에디션 모듈이 없거나 읽지 못하면 판단을 보류한다(null).
    /// </summary>
    internal static bool? DetectForcedHwpxCode(byte[] image, string hwpPath)
    {
        if (ContainsAnyMarker(image)) return true;
        string? directory = Path.GetDirectoryName(hwpPath);
        if (string.IsNullOrEmpty(directory)) return null;

        string defaultModule = Path.Combine(directory, EditionModuleName);
        IEnumerable<string> candidates;
        if (File.Exists(defaultModule))
        {
            candidates = [defaultModule];
        }
        else
        {
            try
            {
                if (!Directory.Exists(directory)) return null;
                candidates = Directory.EnumerateFiles(directory, EditionModuleSearchPattern)
                    .Where(path => !path.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException
                                          or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }

        bool inspectedAny = false;
        bool anyUnreadable = false;
        foreach (string candidate in candidates)
        {
            byte[] module;
            try
            {
                var info = new FileInfo(candidate);
                if (!info.Exists || info.Length > MaxModuleBytes)
                {
                    anyUnreadable = true;
                    continue;
                }
                module = File.ReadAllBytes(info.FullName);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException
                                          or ArgumentException or NotSupportedException)
            {
                anyUnreadable = true;
                continue;
            }
            inspectedAny = true;
            if (ContainsAnyMarker(module)) return true;
        }
        return anyUnreadable ? null : inspectedAny ? false : null;
    }

    internal static bool ContainsAnyMarker(byte[] data)
    {
        foreach (byte[] pattern in ForcedHwpxMarkerPatterns)
        {
            if (IndexOf(data, pattern) >= 0) return true;
        }
        return false;
    }

    private static int IndexOf(byte[] data, byte[] pattern)
    {
        if (data.Length == 0 || pattern.Length == 0) return -1;
        int last = data.Length - pattern.Length;
        for (int i = Array.IndexOf(data, pattern[0]); i >= 0 && i <= last; i = Array.IndexOf(data, pattern[0], i + 1))
        {
            int j = 1;
            while (j < pattern.Length && data[i + j] == pattern[j]) j++;
            if (j == pattern.Length) return i;
        }
        return -1;
    }

    internal static HwpBuildInfo InspectImage(byte[] image)
    {
        try
        {
            return InspectCore(new Image(image));
        }
        catch (Exception error) when (error is BadImageException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            // ArgumentException은 범위를 벗어난 Buffer.BlockCopy 등에서 나온다.
            // ArgumentOutOfRangeException은 ArgumentException에 포함된다.
            return new(HwpBuildKind.Unreadable, null, null, false, null, null, null,
                error is BadImageException ? error.Message : "invalid-image");
        }
    }

    /// <summary>이미 읽은 바이트를 파싱하고 버전 정보를 덧붙인다. Inspect(path)와 같은 결과다.</summary>
    internal static HwpBuildInfo InspectImage(byte[] image, string? fileVersion) =>
        InspectImage(image) with { FileVersion = fileVersion, ProductName = DescribeProduct(fileVersion) };

    private static HwpBuildInfo InspectCore(Image pe)
    {
        if (pe.U16(0) != 0x5A4D) throw new BadImageException("not-pe");
        int peHeader = checked((int)pe.U32(0x3C));
        if (pe.U32(peHeader) != 0x00004550) throw new BadImageException("not-pe");

        int coff = peHeader + 4;
        ushort machine = pe.U16(coff);
        ushort sectionCount = pe.U16(coff + 2);
        ushort optionalSize = pe.U16(coff + 16);
        int optional = coff + 20;
        ushort magic = pe.U16(optional);
        int directories = magic switch
        {
            0x10B => optional + 96,
            0x20B => optional + 112,
            _ => throw new BadImageException("bad-optional-header"),
        };
        uint directoryCount = pe.U32(directories - 4);
        bool isX86 = machine == 0x014C;

        var sections = new List<(uint Va, uint VirtualSize, uint RawPointer, uint RawSize)>();
        int sectionTable = optional + optionalSize;
        for (int i = 0; i < sectionCount; i++)
        {
            int s = sectionTable + (i * 40);
            sections.Add((pe.U32(s + 12), pe.U32(s + 8), pe.U32(s + 20), pe.U32(s + 16)));
        }

        int Offset(uint rva)
        {
            foreach (var section in sections)
            {
                uint span = Math.Max(section.VirtualSize, section.RawSize);
                if (rva >= section.Va && rva < section.Va + span)
                {
                    return checked((int)(rva - section.Va + section.RawPointer));
                }
            }
            throw new BadImageException("rva-out-of-range");
        }

        if (directoryCount <= 14 || pe.U32(directories + (14 * 8)) == 0)
        {
            return new(HwpBuildKind.Native, null, null, isX86, null, null, null, null)
            {
                Architecture = machine switch
                {
                    0x014C => ImageArchitecture.X86,
                    0x8664 => ImageArchitecture.X64,
                    _ => ImageArchitecture.Other,
                },
            };
        }

        int cli = Offset(pe.U32(directories + (14 * 8)));
        uint corFlags = pe.U32(cli + 16);
        // 32BITREQUIRED가 없는 AnyCPU 어셈블리는 64비트 OS에서 x64로 뜰 수 있어 x86 프로파일러를 쓸 수 없다.
        bool requires32Bit = (corFlags & 0x2) != 0;
        ImageArchitecture architecture = machine switch
        {
            0x014C when magic == 0x10B => requires32Bit ? ImageArchitecture.X86 : ImageArchitecture.AnyCpu,
            0x8664 => ImageArchitecture.X64,
            _ => ImageArchitecture.Other,
        };
        int metadata = Offset(pe.U32(cli + 8));
        if (pe.U32(metadata) != 0x424A5342) throw new BadImageException("bad-metadata-signature");
        int versionLength = checked((int)pe.U32(metadata + 12));
        string runtime = Encoding.ASCII.GetString(pe.Bytes, metadata + 16, versionLength).TrimEnd('\0');
        int cursor = metadata + 16 + versionLength;
        ushort streamCount = pe.U16(cursor + 2);
        cursor += 4;

        int tables = -1, strings = -1, blob = -1, guid = -1;
        for (int i = 0; i < streamCount; i++)
        {
            int offset = metadata + checked((int)pe.U32(cursor));
            cursor += 8;
            int nameStart = cursor;
            while (pe.Bytes[cursor] != 0) cursor++;
            string name = Encoding.ASCII.GetString(pe.Bytes, nameStart, cursor - nameStart);
            cursor = nameStart + (((cursor - nameStart) + 4) & ~3);
            switch (name)
            {
                case "#~": tables = offset; break;
                case "#-": throw new BadImageException("uncompressed-metadata");
                case "#Strings": strings = offset; break;
                case "#Blob": blob = offset; break;
                case "#GUID": guid = offset; break;
            }
        }
        if (tables < 0 || strings < 0 || blob < 0 || guid < 0) throw new BadImageException("missing-metadata-stream");

        byte heapSizes = pe.Bytes[tables + 6];
        ulong valid = pe.U64(tables + 8);
        var rows = new uint[64];
        int rowCursor = tables + 24;
        for (int t = 0; t < 64; t++)
        {
            if ((valid & (1UL << t)) == 0) continue;
            rows[t] = pe.U32(rowCursor);
            rowCursor += 4;
        }
        if ((heapSizes & 0x40) != 0) rowCursor += 4;

        int stringIndex = (heapSizes & 0x01) != 0 ? 4 : 2;
        int guidIndex = (heapSizes & 0x02) != 0 ? 4 : 2;
        int blobIndex = (heapSizes & 0x04) != 0 ? 4 : 2;
        int Simple(int table) => rows[table] < 0x10000 ? 2 : 4;
        int Coded(int tagBits, params int[] tablesInCode) =>
            tablesInCode.Max(t => rows[t]) < (1u << (16 - tagBits)) ? 2 : 4;

        const int Module = 0x00, TypeRef = 0x01, TypeDef = 0x02, FieldPtr = 0x03, Field = 0x04,
            MethodPtr = 0x05, MethodDef = 0x06, Param = 0x08, ModuleRef = 0x1A, TypeSpec = 0x1B, AssemblyRef = 0x23;
        if (rows[FieldPtr] != 0 || rows[MethodPtr] != 0) throw new BadImageException("indirect-method-table");

        int moduleRow = 2 + stringIndex + (3 * guidIndex);
        int typeRefRow = Coded(2, Module, ModuleRef, AssemblyRef, TypeRef) + (2 * stringIndex);
        int fieldIndex = Simple(Field);
        int methodIndex = Simple(MethodDef);
        int typeDefRow = 4 + (2 * stringIndex) + Coded(2, TypeDef, TypeRef, TypeSpec) + fieldIndex + methodIndex;
        int fieldRow = 2 + stringIndex + blobIndex;
        int methodRow = 4 + 2 + 2 + stringIndex + blobIndex + Simple(Param);

        const int ParamPtr = 0x07, InterfaceImpl = 0x09, MemberRef = 0x0A;
        int paramPtrRow = Simple(Param);
        int paramRow = 2 + 2 + stringIndex;
        int interfaceImplRow = Simple(TypeDef) + Coded(2, TypeDef, TypeRef, TypeSpec);
        int memberRefRow = Coded(3, TypeDef, TypeRef, ModuleRef, MethodDef, TypeSpec) + stringIndex + blobIndex;

        int moduleTable = rowCursor;
        int typeRefTable = moduleTable + (checked((int)rows[Module]) * moduleRow);
        int typeDefTable = typeRefTable + (checked((int)rows[TypeRef]) * typeRefRow);
        int fieldTable = typeDefTable + (checked((int)rows[TypeDef]) * typeDefRow);
        int methodTable = fieldTable + (checked((int)rows[Field]) * fieldRow);
        int paramPtrTable = methodTable + (checked((int)rows[MethodDef]) * methodRow);
        int paramTable = paramPtrTable + (checked((int)rows[ParamPtr]) * paramPtrRow);
        int interfaceImplTable = paramTable + (checked((int)rows[Param]) * paramRow);
        int memberRefTable = interfaceImplTable + (checked((int)rows[InterfaceImpl]) * interfaceImplRow);

        uint Index(int offset, int size) => size == 2 ? pe.U16(offset) : pe.U32(offset);
        string ReadString(uint index)
        {
            int start = strings + checked((int)index);
            int end = start;
            while (pe.Bytes[end] != 0) end++;
            return Encoding.UTF8.GetString(pe.Bytes, start, end - start);
        }
        byte[] ReadBlob(uint index)
        {
            int at = blob + checked((int)index);
            if (at < 0 || at >= pe.Bytes.Length) throw new BadImageException("blob-out-of-range");
            byte first = pe.Bytes[at];
            // 길이 헤더(1·2·4바이트)가 이미지 안에 다 있어야 한다.
            int header = (first & 0x80) == 0 ? 1 : (first & 0xC0) == 0x80 ? 2 : 4;
            if (at + header > pe.Bytes.Length) throw new BadImageException("blob-out-of-range");
            int length;
            if (header == 1) { length = first; at += 1; }
            else if (header == 2) { length = ((first & 0x3F) << 8) | pe.Bytes[at + 1]; at += 2; }
            else { length = ((first & 0x1F) << 24) | (pe.Bytes[at + 1] << 16) | (pe.Bytes[at + 2] << 8) | pe.Bytes[at + 3]; at += 4; }
            // 거짓 길이 선언으로 남은 이미지를 넘어 읽거나 과도하게 할당하지 않는다.
            if (length < 0 || length > pe.Bytes.Length - at) throw new BadImageException("blob-out-of-range");
            var value = new byte[length];
            Buffer.BlockCopy(pe.Bytes, at, value, 0, length);
            return value;
        }

        Guid? mvid = null;
        if (rows[Module] > 0)
        {
            uint mvidIndex = Index(moduleTable + 2 + stringIndex, guidIndex);
            if (mvidIndex > 0)
            {
                var raw = new byte[16];
                Buffer.BlockCopy(pe.Bytes, guid + checked((int)((mvidIndex - 1) * 16)), raw, 0, 16);
                mvid = new Guid(raw);
            }
        }

        // 호출 토큰(MethodDef 0x06 / MemberRef 0x0A)을 메서드 이름으로 바꾼다.
        string? CalleeName(uint callToken)
        {
            uint table = callToken >> 24, row = callToken & 0xFFFFFF;
            if (row == 0) return null;
            if (table == MethodDef && row <= rows[MethodDef])
            {
                return ReadString(Index(methodTable + checked((int)((row - 1) * methodRow)) + 8, stringIndex));
            }
            if (table == MemberRef && row <= rows[MemberRef])
            {
                int at = memberRefTable + checked((int)((row - 1) * memberRefRow));
                return ReadString(Index(at + Coded(3, TypeDef, TypeRef, ModuleRef, MethodDef, TypeSpec), stringIndex));
            }
            return null;
        }

        List<string> CallsOf(uint rva)
        {
            var calls = new List<string>();
            if (rva == 0) return calls;
            int body = Offset(rva);
            byte first = pe.Bytes[body];
            int codeStart, codeSize;
            if ((first & 0x3) == 0x2)
            {
                codeStart = body + 1;
                codeSize = first >> 2;
            }
            else if ((first & 0x3) == 0x3)
            {
                codeStart = body + ((pe.Bytes[body + 1] >> 4) * 4);
                codeSize = checked((int)pe.U32(body + 4));
            }
            else
            {
                throw new BadImageException("bad-method-header");
            }
            if (codeSize > 64 * 1024) throw new BadImageException("method-too-large");

            // call(0x28)·callvirt(0x6F)·newobj(0x73) 뒤의 메서드 토큰만 본다. 이름이 맞아야 하므로 오탐은 판정을 넓히지 않는다.
            for (int i = codeStart; i + 4 < codeStart + codeSize; i++)
            {
                byte op = pe.Bytes[i];
                if (op is not (0x28 or 0x6F or 0x73)) continue;
                if (CalleeName(pe.U32(i + 1)) is string name && !calls.Contains(name)) calls.Add(name);
            }
            return calls;
        }

        int methodListOffset = 4 + (2 * stringIndex) + Coded(2, TypeDef, TypeRef, TypeSpec) + fieldIndex;
        (uint First, uint Last) MethodsOf(uint type)
        {
            int row = typeDefTable + checked((int)(type * typeDefRow));
            uint first = Index(row + methodListOffset, methodIndex);
            uint last = type + 1 < rows[TypeDef]
                ? Index(row + typeDefRow + methodListOffset, methodIndex)
                : rows[MethodDef] + 1;
            return (first, last);
        }
        string TypeName(uint type) => ReadString(Index(typeDefTable + checked((int)(type * typeDefRow)) + 4, stringIndex));
        string TypeNamespace(uint type) =>
            ReadString(Index(typeDefTable + checked((int)(type * typeDefRow)) + 4 + stringIndex, stringIndex));
        int MethodRowOffset(uint method) => methodTable + checked((int)((method - 1) * methodRow));
        string MethodName(uint method) => ReadString(Index(MethodRowOffset(method) + 8, stringIndex));

        // 1차: 검증된 빌드들이 쓰는 타입 목록(HwpFrame, HwpEditorFrame). 기존 빌드의 판정을 그대로 유지한다.
        // 2차: 목록 어디에도 없으면 Hwp 네임스페이스의 모든 타입. 한컴이 메서드를 새 타입으로 옮긴 빌드를 위한 것이며,
        //      정확히 한 곳에서만 찾아야 하고 IL 지문·사용자 승인(compatible)이 함께 필요하다.
        var known = new List<(uint Method, string Type)>();
        var scanned = new List<(uint Method, string Type)>();
        for (uint type = 0; type < rows[TypeDef]; type++)
        {
            if (TypeNamespace(type) != TargetTypeNamespace) continue;
            string typeName = TypeName(type);
            (uint first, uint last) = MethodsOf(type);
            for (uint method = first; method < last && method <= rows[MethodDef]; method++)
            {
                int methodRowOffset = MethodRowOffset(method);
                if (ReadString(Index(methodRowOffset + 8, stringIndex)) != TargetMethodName) continue;
                if (!ReadBlob(Index(methodRowOffset + 8 + stringIndex, blobIndex)).SequenceEqual(TargetSignature)) continue;
                (TargetTypeNames.Contains(typeName) ? known : scanned).Add((method, typeName));
                break;
            }
        }

        // 여러 타입에 같은 메서드가 있으면 어느 쪽이 저장 경로인지 정적으로 정할 수 없다. 프로파일러도 적용하지 않는다.
        bool byScan = known.Count == 0;
        List<(uint Method, string Type)> candidates = byScan ? scanned : known;
        int? token = null;
        List<string> targetCalls = [];
        string? targetType = null;
        List<string> additionalCallers = [];
        if (candidates.Count == 1)
        {
            (uint method, string typeName) = candidates[0];
            token = unchecked((int)(0x06000000u | method));
            targetCalls = CallsOf(pe.U32(MethodRowOffset(method)));
            targetType = $"{TargetTypeNamespace}.{typeName}";
            additionalCallers = FindOtherCallers(method);
        }

        return new(HwpBuildKind.Managed, null, null, isX86 && requires32Bit, mvid, runtime, token, null)
        {
            TargetCalls = targetCalls,
            TargetType = targetType,
            Architecture = architecture,
            TargetFoundByScan = token is not null && byScan,
            AdditionalConversionCallers = additionalCallers,
        };

        // 대상만 false로 바꿔도 HWPX로 바꾸는 다른 경로가 있으면 저장 고정이 우회될 수 있다. 두 가지를 찾는다.
        // 1) 대상 메서드 밖에서 GetUniqueHwpxPath를 부르는(또는 대리자로 넘기는) 메서드.
        // 2) 변환 안내(ShowHwpxConvertedMessage)를 부르면서 대상 메서드는 부르지 않는 메서드.
        //    한글 2024 13.0.0.4288에서 안내를 부르는 DoSaveDocument·DoSaveActiveDocument는 모두 ConvertToHwpxPath의
        //    결과가 true일 때만 안내를 띄운다. 대상을 거치지 않고 안내를 띄우는 메서드가 생겼다면,
        //    GetUniqueHwpxPath를 쓰지 않는 새 변환 경로가 생긴 것으로 본다.
        List<string> FindOtherCallers(uint targetMethod)
        {
            var result = new List<string>();
            // 거짓 행 수로 수십억 번 반복하지 않도록 표가 이미지 안에 있는지 먼저 확인한다.
            if (methodTable + ((long)rows[MethodDef] * methodRow) > pe.Bytes.Length ||
                memberRefTable + ((long)rows[MemberRef] * memberRefRow) > pe.Bytes.Length) return result;

            HashSet<uint> pathTokens = TokensNamed(HwpxPathMethodName);
            foreach (uint method in MethodsReferencing(pathTokens))
            {
                if (method != targetMethod) Add(method);
            }

            HashSet<uint> noticeTokens = TokensNamed(ConversionNoticeMethodName);
            if (noticeTokens.Count > 0)
            {
                HashSet<uint> targetTokens = TokensNamed(TargetMethodName);
                targetTokens.Add(0x06000000u | targetMethod);
                foreach (uint method in MethodsReferencing(noticeTokens))
                {
                    if (method == targetMethod || !SafeBodyReferences(method, targetTokens)) Add(method);
                }
            }
            return result;

            void Add(uint method)
            {
                string name = $"{OwnerOf(method)}::{MethodName(method)}";
                if (!result.Contains(name)) result.Add(name);
            }
        }

        // 이름이 같은 MethodDef(0x06)와 MemberRef(0x0A) 토큰.
        HashSet<uint> TokensNamed(string name)
        {
            var tokens = new HashSet<uint>();
            for (uint method = 1; method <= rows[MethodDef]; method++)
            {
                if (MethodName(method) == name) tokens.Add(0x06000000u | method);
            }
            int memberRefNameOffset = Coded(3, TypeDef, TypeRef, ModuleRef, MethodDef, TypeSpec);
            for (uint member = 1; member <= rows[MemberRef]; member++)
            {
                int at = memberRefTable + checked((int)((member - 1) * memberRefRow));
                if (ReadString(Index(at + memberRefNameOffset, stringIndex)) == name) tokens.Add(0x0A000000u | member);
            }
            return tokens;
        }

        IEnumerable<uint> MethodsReferencing(HashSet<uint> tokens)
        {
            if (tokens.Count == 0) yield break;
            for (uint method = 1; method <= rows[MethodDef]; method++)
            {
                if (SafeBodyReferences(method, tokens)) yield return method;
            }
        }

        bool SafeBodyReferences(uint method, HashSet<uint> tokens)
        {
            try { return BodyReferences(pe.U32(MethodRowOffset(method)), tokens); }
            catch (Exception error) when (error is BadImageException or IndexOutOfRangeException or ArgumentException
                                          or OverflowException)
            {
                return false; // 읽을 수 없는 본문 하나 때문에 전체 판정을 버리지 않는다.
            }
        }

        string OwnerOf(uint method)
        {
            for (uint type = 0; type < rows[TypeDef]; type++)
            {
                (uint first, uint last) = MethodsOf(type);
                if (method < first || method >= last) continue;
                string ns = TypeNamespace(type);
                return ns.Length == 0 ? TypeName(type) : $"{ns}.{TypeName(type)}";
            }
            return "?";
        }

        bool BodyReferences(uint rva, HashSet<uint> tokens)
        {
            if (rva == 0) return false;
            int body = Offset(rva);
            byte first = pe.Bytes[body];
            int codeStart, codeSize;
            if ((first & 0x3) == 0x2)
            {
                codeStart = body + 1;
                codeSize = first >> 2;
            }
            else if ((first & 0x3) == 0x3)
            {
                codeStart = body + ((pe.Bytes[body + 1] >> 4) * 4);
                codeSize = checked((int)pe.U32(body + 4));
            }
            else
            {
                return false;
            }
            int end = Math.Min(pe.Bytes.Length, codeStart + Math.Max(0, codeSize));
            for (int i = codeStart; i + 4 < end; i++)
            {
                // call·callvirt·newobj, 그리고 ldftn·ldvirtftn(FE 06·FE 07: 대리자로 넘기는 경로).
                byte op = pe.Bytes[i];
                bool direct = op is 0x28 or 0x6F or 0x73;
                bool pointer = op == 0xFE && i + 5 < end && pe.Bytes[i + 1] is 0x06 or 0x07;
                if (!direct && !pointer) continue;
                if (tokens.Contains(pe.U32(direct ? i + 1 : i + 2))) return true;
            }
            return false;
        }
    }

    private sealed class Image(byte[] bytes)
    {
        public byte[] Bytes { get; } = bytes;
        public ushort U16(int offset) => (ushort)(Bytes[offset] | (Bytes[offset + 1] << 8));
        public uint U32(int offset) => (uint)(Bytes[offset] | (Bytes[offset + 1] << 8) | (Bytes[offset + 2] << 16) | (Bytes[offset + 3] << 24));
        public ulong U64(int offset) => U32(offset) | ((ulong)U32(offset + 4) << 32);
    }

    private sealed class BadImageException(string message) : Exception(message);
}
