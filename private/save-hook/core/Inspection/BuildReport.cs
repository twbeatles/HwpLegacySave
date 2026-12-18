using System;
using System.Collections.Generic;
using System.Linq;
using HwpSaveHook.Launcher.Execution;
using HwpSaveHook.Launcher.Update;

namespace HwpSaveHook.Launcher.Inspection;

/// <summary>
/// N-1: 검증 제보용 빌드 정보. 설치 경로는 기본으로 제외한다(개인정보).
/// CLI inspect JSON과 GUI [빌드 정보 복사]가 같은 조립을 쓰도록 판정 조립만 둔다.
/// </summary>
public static class BuildReport
{
    /// <summary>
    /// 카탈로그 항목의 제품명. 리팩터링 전 InstallDiagnostics와 같은 우선순위(내장 목록 → 로컬 분석 → "한글")를 유지한다.
    /// 온라인 목록 제품명을 쓰면 서명 줄 바이트가 이전과 달라지므로 쓰지 않는다.
    /// </summary>
    public static string ResolveProductName(KnownHwpBuild? known, HwpBuildInfo build) =>
        known?.Product ?? build.ProductName ?? "한글";

    /// <summary>카탈로그 등록에 쓸 수 있으면 빌드를 돌려준다. InstallDiagnostics의 조건과 같다.</summary>
    public static KnownHwpBuild? BuildCatalogEntry(string? hash, HwpBuildInfo build, string? product)
    {
        if (hash is null || !build.HasCompatibleTarget || build.Mvid is not Guid mvid ||
            build.TargetToken is not int entryToken ||
            build.AdditionalConversionCallers.Count != 0 || build.AppHostAssemblyPath is not null)
            return null;
        return new KnownHwpBuild(hash.ToUpperInvariant(), product ?? build.ProductName ?? "한글",
            build.FileVersion ?? "0.0.0.0", mvid, entryToken);
    }

    /// <summary>제보용 키-값 목록. 설치 경로(hwp)와 사용자 폴더가 들어가지 않는다.</summary>
    public static IReadOnlyDictionary<string, string> BuildFields(string? hash, HwpBuildInfo build,
        KnownHwpBuild? known, bool distributedMatch, string? reason, string? launcherVersion = null)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        fields["sha256"] = hash ?? "";
        fields["fileVersion"] = build.FileVersion ?? "";
        fields["product"] = known?.Product ?? build.ProductName ?? "";
        fields["kind"] = build.Kind.ToString().ToLowerInvariant();
        fields["compatible"] = build.HasCompatibleTarget ? "true" : "false";
        fields["targetMethod"] = build.TargetType is string targetType
            ? $"{targetType}::{HwpBuildInspector.TargetMethodName}"
            : $"{HwpBuildInspector.TargetTypeNamespace}.{{{string.Join(",", HwpBuildInspector.TargetTypeNames)}}}::{HwpBuildInspector.TargetMethodName}";
        fields["targetToken"] = build.TargetToken is int entryToken ? $"0x{entryToken:X8}" : "";
        fields["mvid"] = build.Mvid?.ToString() ?? "";
        fields["verified"] = known is not null ? "true" : "false";
        fields["distributedCatalog"] = distributedMatch ? "true" : "false";
        fields["reason"] = reason ?? "";
        fields["launcherVersion"] = launcherVersion ?? "";
        fields["architecture"] = build.IsX86 ? "x86" : build.Architecture.ToString().ToLowerInvariant();
        fields["additionalConversionPath"] = build.AdditionalConversionCallers.Count == 0
            ? "none" : string.Join(";", build.AdditionalConversionCallers);
        if (!string.IsNullOrWhiteSpace(build.Error))
            fields["error"] = build.Error!;
        return fields;
    }

    /// <summary>클립보드·이슈에 붙여 넣는 사람용 텍스트. 경로를 포함하지 않는다.</summary>
    public static string FormatHumanReadable(IReadOnlyDictionary<string, string> fields,
        KnownHwpBuild? catalogEntry)
    {
        var lines = fields.Select(pair => $"{pair.Key}: {pair.Value}").ToList();
        if (catalogEntry is not null)
        {
            lines.Add("catalogEntry.source: " + SignedBuildCatalog.FormatEntry(catalogEntry));
            lines.Add("catalogEntry.csharp: " + HwpBuildCatalog.FormatCSharpEntry(catalogEntry));
            lines.Add("catalogEntry.targetH: " + HwpBuildCatalog.FormatProfilerEntry(catalogEntry));
        }
        return string.Join("\n", lines);
    }
}
