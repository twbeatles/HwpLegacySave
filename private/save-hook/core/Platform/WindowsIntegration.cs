using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
#if !NETFRAMEWORK
using System.Runtime.Versioning;
#endif
using System.Security;
using System.Security.Principal;
using System.Threading;
using System.Text;
using Microsoft.Win32;
namespace HwpSaveHook.Launcher.Platform;

public enum IntegrationStatus
{
    Disabled,
    Enabled,
    PointsElsewhere,
    /// <summary>.hwp 기본 앱이 한글이 아닌 다른 앱(HOP, 이음오피스 등)이다. 더블클릭이 한글로 가지 않는다.</summary>
    OtherDefaultApp,
}

public sealed record ShortcutInfo(string TargetPath, string Arguments, string IconLocation);

/// <summary>
/// 관리자 권한 없이 현재 사용자(HKCU) 수준에서 바탕화면 바로가기 및 한글 문서 파일 연결을 관리한다.
/// </summary>
#if !NETFRAMEWORK
[SupportedOSPlatform("windows")]
#endif
public static class WindowsIntegration
{
    public const string DefaultShortcutName = "한글 (HWP 저장).lnk";
    /// <summary>v1.7.8까지 쓰던 바탕화면 아이콘 이름. 한글 버전과 관계없이 2022로 만들어졌다.</summary>
    public const string LegacyDesktopShortcutName = "한글 2022 (HWP 저장).lnk";
    private const string DefaultClassesPrefix = @"Software\Classes";
    private const string DefaultFallbackProgId = "Hwp.Document.120";
    private const string WrapperFlag = "--open";
    private const string LauncherExecutableName = "HwpSaveHook.exe";
    private const string HangulExecutableName = "Hwp.exe";
    private const string FileExtsKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts";

    /// <summary>
    /// 한글이 여는 문서 형식. .hwp만 감싸면 .hwpx·서식 파일로 먼저 연 한글이 훅 없이 실행되고,
    /// 그 뒤에 더블클릭한 .hwp도 그 창으로 전달돼 HWPX로 저장된다. 그래서 한글 문서 형식 전체를 감싼다.
    /// 프로파일러는 .hwp 경로를 HWPX로 바꾸는 메서드에만 작용하므로 다른 형식의 저장 결과는 그대로다.
    /// </summary>
    public static IReadOnlyList<string> HangulDocumentExtensions { get; } =
        [".hwp", ".hwpx", ".hwt", ".hwtx", ".hml", ".owpml"];

    public static string GetCurrentLauncherExecutablePath()
    {
        string? candidate = Assembly.GetEntryAssembly()?.Location;
        if (!string.IsNullOrWhiteSpace(candidate) &&
            candidate!.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(candidate))
        {
            return Path.GetFullPath(candidate);
        }

        using Process current = Process.GetCurrentProcess();
        string? modulePath = current.MainModule?.FileName;
        if (!string.IsNullOrWhiteSpace(modulePath))
        {
            return Path.GetFullPath(modulePath!);
        }

        return Path.Combine(AppContext.BaseDirectory, LauncherExecutableName);
    }

    public static string GetDesktopShortcutPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), DefaultShortcutName);

    internal static string GetLegacyDesktopShortcutPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), LegacyDesktopShortcutName);

    /// <summary>바탕화면 아이콘 상태. 새 이름을 먼저 보고, 없으면 예전 이름의 상태와 함께 <c>Legacy</c>를 true로 돌려준다.</summary>
    public static (IntegrationStatus Status, bool Legacy) GetDesktopShortcutStatus(string launcherExePath) =>
        GetDesktopShortcutStatusAt(GetDesktopShortcutPath(), GetLegacyDesktopShortcutPath(), launcherExePath);

    internal static (IntegrationStatus Status, bool Legacy) GetDesktopShortcutStatusAt(
        string shortcutPath, string legacyShortcutPath, string launcherExePath)
    {
        IntegrationStatus current = GetShortcutStatus(shortcutPath, launcherExePath);
        if (current != IntegrationStatus.Disabled) return (current, false);
        IntegrationStatus legacy = GetShortcutStatus(legacyShortcutPath, launcherExePath);
        return (legacy, legacy != IntegrationStatus.Disabled);
    }

    /// <summary>
    /// 새 이름으로 바탕화면 아이콘을 만들고, 런처가 예전 이름으로 만든 아이콘은 지운다. 같은 이름을 덮어쓰던 때처럼
    /// 옮기거나 지운 다른 위치의 런처를 가리키는 것도 바꾼다. 런처 바로가기가 아닌 파일은 남긴다.
    /// </summary>
    public static void CreateDesktopShortcut(string launcherExePath, string? hwpExePath = null) =>
        CreateDesktopShortcutAt(GetDesktopShortcutPath(), GetLegacyDesktopShortcutPath(), launcherExePath, hwpExePath);

    internal static void CreateDesktopShortcutAt(string shortcutPath, string legacyShortcutPath,
        string launcherExePath, string? hwpExePath = null)
    {
        CreateShortcut(shortcutPath, launcherExePath, hwpExePath);
        if (ReadShortcut(legacyShortcutPath) is ShortcutInfo legacy &&
            legacy.Arguments.Trim().Equals(WrapperFlag, StringComparison.OrdinalIgnoreCase) &&
            legacy.TargetPath.EndsWith("\\" + LauncherExecutableName, StringComparison.OrdinalIgnoreCase))
        {
            RemoveShortcut(legacyShortcutPath);
        }
    }

    /// <summary>E-6: 시작 메뉴 바로가기 경로(Windows 10/11 표준 Programs 폴더). 버전 표기 없이 고정한다.</summary>
    public static string GetStartMenuShortcutPath(string? shortcutName = null) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            shortcutName ?? HwpSaveHook.Launcher.Execution.LauncherWindowController.StartMenuShortcutName);

    /// <summary>v1.7.4~v1.7.6에서 Start Menu 루트에 생성된 레거시 바로가기 경로.</summary>
    internal static string GetLegacyStartMenuShortcutPath(string? shortcutName = null) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            shortcutName ?? HwpSaveHook.Launcher.Execution.LauncherWindowController.StartMenuShortcutName);

    /// <summary>표준 Programs 폴더를 우선 확인하고, 없으면 레거시 Start Menu 루트 바로가기 상태를 반환한다.</summary>
    public static IntegrationStatus GetStartMenuShortcutStatus(string launcherExePath, string? shortcutName = null) =>
        GetStartMenuShortcutStatusAt(GetStartMenuShortcutPath(shortcutName), GetLegacyStartMenuShortcutPath(shortcutName), launcherExePath);

    internal static IntegrationStatus GetStartMenuShortcutStatusAt(string shortcutPath, string legacyShortcutPath, string launcherExePath)
    {
        IntegrationStatus current = GetShortcutStatus(shortcutPath, launcherExePath);
        return current != IntegrationStatus.Disabled ? current : GetShortcutStatus(legacyShortcutPath, launcherExePath);
    }

    /// <summary>표준 Programs 폴더에 시작 메뉴 바로가기를 만들고, 이 런처 소유의 레거시 루트 바로가기가 있으면 중복을 정리한다.</summary>
    public static void CreateStartMenuShortcut(string launcherExePath, string? hwpExePath = null, string? shortcutName = null) =>
        CreateStartMenuShortcutAt(GetStartMenuShortcutPath(shortcutName), GetLegacyStartMenuShortcutPath(shortcutName),
            launcherExePath, hwpExePath);

    internal static void CreateStartMenuShortcutAt(string shortcutPath, string legacyShortcutPath,
        string launcherExePath, string? hwpExePath = null)
    {
        CreateShortcut(shortcutPath, launcherExePath, hwpExePath);
        if (!PathsEqual(shortcutPath, legacyShortcutPath) &&
            GetShortcutStatus(legacyShortcutPath, launcherExePath) == IntegrationStatus.Enabled)
        {
            RemoveShortcut(legacyShortcutPath);
        }
    }

    /// <summary>현재 위치와 예전 위치(시작 메뉴 루트, 바탕화면의 예전 이름)에서 이 런처 소유의 바로가기를 삭제한다.</summary>
    internal static bool RemoveOwnedShortcut(string shortcutPath, string legacyShortcutPath, string launcherExePath)
    {
        bool removed = false;
        if (File.Exists(shortcutPath) && GetShortcutStatus(shortcutPath, launcherExePath) == IntegrationStatus.Enabled)
        {
            RemoveShortcut(shortcutPath);
            removed = true;
        }
        if (!PathsEqual(shortcutPath, legacyShortcutPath) &&
            File.Exists(legacyShortcutPath) && GetShortcutStatus(legacyShortcutPath, launcherExePath) == IntegrationStatus.Enabled)
        {
            RemoveShortcut(legacyShortcutPath);
            removed = true;
        }
        return removed;
    }

    /// <summary>E-3: 임시 폴더(ZIP 미리보기 등)에서 실행 중인지. 차단이 아니라 확인용이다.</summary>
    public static bool IsTemporaryInstallPath(string launcherExecutablePath) =>
        HwpSaveHook.Launcher.Execution.LauncherWindowController.IsTemporaryLaunchLocation(
            launcherExecutablePath, Path.GetTempPath());

    public static void CreateShortcut(string shortcutPath, string launcherExePath, string? hwpExePath = null)
    {
        string fullShortcut = Path.GetFullPath(shortcutPath);
        string fullLauncher = Path.GetFullPath(launcherExePath);
        string? launcherDir = Path.GetDirectoryName(fullLauncher);
        string iconTarget = !string.IsNullOrWhiteSpace(hwpExePath) && File.Exists(hwpExePath)
            ? Path.GetFullPath(hwpExePath!)
            : fullLauncher;

        string? shortcutDir = Path.GetDirectoryName(fullShortcut);
        if (!string.IsNullOrEmpty(shortcutDir))
        {
            Directory.CreateDirectory(shortcutDir!);
        }

        var link = (IShellLinkW)new ShellLinkCoClass();
        try
        {
            link.SetPath(fullLauncher);
            link.SetArguments(WrapperFlag);
            if (!string.IsNullOrEmpty(launcherDir))
            {
                link.SetWorkingDirectory(launcherDir!);
            }
            link.SetIconLocation(iconTarget, 0);
            link.SetDescription("한글 문서를 HWP(.hwp) 형식으로 유지하여 실행합니다.");

            var file = (IPersistFile)link;
            file.Save(fullShortcut, true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    public static ShortcutInfo? ReadShortcut(string shortcutPath)
    {
        if (!File.Exists(shortcutPath)) return null;

        var link = (IShellLinkW)new ShellLinkCoClass();
        try
        {
            var file = (IPersistFile)link;
            file.Load(Path.GetFullPath(shortcutPath), 0);

            var target = new StringBuilder(1024);
            link.GetPath(target, target.Capacity, IntPtr.Zero, 0);

            var args = new StringBuilder(1024);
            link.GetArguments(args, args.Capacity);

            var icon = new StringBuilder(1024);
            link.GetIconLocation(icon, icon.Capacity, out _);

            return new ShortcutInfo(target.ToString(), args.ToString(), icon.ToString());
        }
        catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    public static IntegrationStatus GetShortcutStatus(string shortcutPath, string launcherExePath)
    {
        ShortcutInfo? info = ReadShortcut(shortcutPath);
        if (info is null) return IntegrationStatus.Disabled;

        bool hasOpenArg = info.Arguments.Trim().Equals(WrapperFlag, StringComparison.OrdinalIgnoreCase);
        if (!hasOpenArg) return IntegrationStatus.PointsElsewhere;

        return PathsEqual(info.TargetPath, launcherExePath)
            ? IntegrationStatus.Enabled
            : IntegrationStatus.PointsElsewhere;
    }

    public static void RemoveShortcut(string shortcutPath)
    {
        if (File.Exists(shortcutPath))
        {
            File.Delete(shortcutPath);
        }
    }

    public static (string ProgId, bool HasExistingMapping) ResolveHwpProgId() => ResolveProgId(".hwp");

    /// <summary>확장자의 ProgId. UserChoiceLatest가 있으면 먼저 읽고, 없으면 UserChoice·시스템 기본값으로 폴백한다(읽기 전용).</summary>
    internal static (string ProgId, bool HasExistingMapping) ResolveProgId(string extension)
    {
        foreach (string userChoice in new[] { $@"{FileExtsKey}\{extension}\UserChoiceLatest\ProgId", $@"{FileExtsKey}\{extension}\UserChoice" })
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(userChoice);
                if (key?.GetValue("ProgId") is string userProgId && !string.IsNullOrWhiteSpace(userProgId))
                {
                    return (userProgId.Trim(), true);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }
        }

        try
        {
            using RegistryKey? extKey = Registry.ClassesRoot.OpenSubKey(extension);
            if (extKey?.GetValue(null) is string rootProgId && !string.IsNullOrWhiteSpace(rootProgId))
            {
                return (rootProgId.Trim(), true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }

        return (DefaultFallbackProgId, false);
    }

    /// <summary>확장자에 연결될 수 있는 ProgId 후보(사용자 선택, 시스템 기본, [연결 프로그램] 목록).</summary>
    private static List<string> CandidateProgIds(string extension)
    {
        var candidates = new List<string>();
        (string resolved, bool mapped) = ResolveProgId(extension);
        if (mapped) candidates.Add(resolved);

        try
        {
            using RegistryKey? extKey = Registry.ClassesRoot.OpenSubKey(extension);
            if (extKey?.GetValue(null) is string rootProgId && !string.IsNullOrWhiteSpace(rootProgId)) candidates.Add(rootProgId.Trim());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }

        foreach ((RegistryKey hive, string listKey) in new[]
                 {
                     (Registry.CurrentUser, $@"{FileExtsKey}\{extension}\OpenWithProgids"),
                     (Registry.ClassesRoot, $@"{extension}\OpenWithProgids"),
                 })
        {
            try
            {
                using RegistryKey? key = hive.OpenSubKey(listKey);
                foreach (string name in key?.GetValueNames() ?? [])
                {
                    if (!string.IsNullOrWhiteSpace(name)) candidates.Add(name.Trim());
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }
        }
        return candidates;
    }

    /// <summary>
    /// 한글(Hwp.exe)로 문서를 여는 ProgId 전체. 다른 앱(HOP, 이음오피스 등)의 ProgId는 건드리지 않는다.
    /// 이미 런처로 감싼 ProgId도 포함한다.
    /// </summary>
    public static IReadOnlyList<string> FindHangulProgIds() =>
        FindHangulProgIds(DefaultClassesPrefix);

    internal static IReadOnlyList<string> FindHangulProgIds(string classesPrefix)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (string extension in HangulDocumentExtensions)
        {
            foreach (string progId in CandidateProgIds(extension))
            {
                if (seen.Add(progId) && IsHangulProgId(progId, classesPrefix)) result.Add(progId);
            }
        }
        return result;
    }

    /// <summary>ProgId의 열기 명령이 Hwp.exe를 실행하거나 이미 런처로 감싸져 있는지.</summary>
    internal static bool IsHangulProgId(string progId, string classesPrefix = DefaultClassesPrefix)
    {
        if (string.Equals(progId, $@"Applications\{HangulExecutableName}", StringComparison.OrdinalIgnoreCase)) return true;

        string? userCommand = ReadUserKeyDefault($@"{classesPrefix}\{progId}\shell\open\command");
        if (userCommand is not null && (IsWrapperCommand(userCommand) || IsHangulCommand(userCommand))) return true;
        return IsHangulCommand(ReadMachineCommand(progId));
    }

    internal static bool IsHangulCommand(string? command)
    {
        string? fileName = TryGetFileName(CommandExecutable(command));
        return fileName is not null &&
               string.Equals(fileName, HangulExecutableName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>위치와 관계없이 이 런처의 투명 실행 명령인지.</summary>
    internal static bool IsWrapperCommand(string command)
    {
        string? fileName = TryGetFileName(CommandExecutable(command));
        return fileName is not null &&
               string.Equals(fileName, LauncherExecutableName, StringComparison.OrdinalIgnoreCase) &&
               command.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)
                   .Any(token => string.Equals(token, WrapperFlag, StringComparison.OrdinalIgnoreCase));
    }

    internal static string? CommandExecutable(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string trimmed = Environment.ExpandEnvironmentVariables(command!).Trim();
        if (trimmed.StartsWith("\"", StringComparison.Ordinal))
        {
            int closing = trimmed.IndexOf('"', 1);
            return closing > 1 ? trimmed.Substring(1, closing - 1) : null;
        }
        // 따옴표로 시작하지 않는 명령에서 뒤 인자의 따옴표+".exe"를 잘못 포함하지 않도록 첫 따옴표 이전만 검사한다.
        int quote = trimmed.IndexOf('"');
        string head = quote >= 0 ? trimmed.Substring(0, quote) : trimmed;
        int exe = head.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0) return head.Substring(0, exe + 4);
        int space = head.IndexOf(' ');
        string token = space > 0 ? head.Substring(0, space) : head;
        return string.IsNullOrWhiteSpace(token) ? null : token;
    }

    /// <summary>.NET Framework 4.8의 Path.GetFileName은 불법 경로 문자에 ArgumentException을 던지므로 안전하게 감싼다.</summary>
    internal static string? TryGetFileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetFileName(path); }
        catch (ArgumentException) { return null; }
    }

    /// <summary>시스템(HKLM)에 등록된 원래 열기 명령.</summary>
    private static string? ReadMachineCommand(string progId)
    {
        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using RegistryKey? key = root.OpenSubKey($@"Software\Classes\{progId}\shell\open\command");
                if (key?.GetValue(null) is string command && !string.IsNullOrWhiteSpace(command)) return command;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException) { }
        }
        return null;
    }

    public static string BuildWrapperCommand(string launcherExePath) =>
        $"\"{Path.GetFullPath(launcherExePath)}\" {WrapperFlag} \"%1\"";

    /// <summary>
    /// 원래 한글 열기 명령의 인자를 유지한 래퍼 명령. 한글 버전에 따라 "%1" 뒤에 옵션이 붙을 수 있어
    /// 실행 파일 부분만 런처로 바꾸고 나머지는 그대로 Hwp.exe에 넘긴다.
    /// </summary>
    internal static string BuildWrapperCommand(string launcherExePath, string? originalCommand)
    {
        if (!IsHangulCommand(originalCommand)) return BuildWrapperCommand(launcherExePath);
        string trimmed = Environment.ExpandEnvironmentVariables(originalCommand!).Trim();
        string rest;
        if (trimmed.StartsWith("\"", StringComparison.Ordinal))
        {
            int closing = trimmed.IndexOf('"', 1);
            if (closing <= 1) return BuildWrapperCommand(launcherExePath);
            rest = trimmed.Substring(closing + 1);
        }
        else
        {
            int exe = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exe <= 0) return BuildWrapperCommand(launcherExePath);
            rest = trimmed.Substring(exe + 4);
        }
        rest = QuoteDocumentPlaceholders(rest.Trim());
        if (rest.IndexOf("%1", StringComparison.Ordinal) < 0 && rest.IndexOf("%L", StringComparison.OrdinalIgnoreCase) < 0)
        {
            rest = (rest + " \"%1\"").Trim();
        }
        return $"\"{Path.GetFullPath(launcherExePath)}\" {WrapperFlag} {rest}";
    }

    /// <summary>
    /// 따옴표 없는 %1·%L을 "%1"로 감싼다. Hwp.exe는 명령줄을 직접 읽어 공백 경로를 처리할 수 있지만,
    /// 런처는 인자 배열로 받아 다시 인용하므로 공백에서 쪼개진 경로가 여러 문서로 전달된다.
    /// </summary>
    internal static string QuoteDocumentPlaceholders(string arguments) =>
        System.Text.RegularExpressions.Regex.Replace(arguments, @"(?<![""\w])%([1Ll])(?![""\w])", "\"%$1\"");

    /// <summary>
    /// .hwp 더블클릭 연동 상태. 기본 앱이 한글이 아닌 다른 앱이면 <see cref="IntegrationStatus.OtherDefaultApp"/>.
    /// </summary>
    public static IntegrationStatus GetFileAssociationStatus(
        string launcherExePath,
        string? classesSubKeyPrefix = null,
        string? customProgId = null)
    {
        string prefix = classesSubKeyPrefix ?? DefaultClassesPrefix;
        (string resolvedProgId, bool mapped) = customProgId is null ? ResolveHwpProgId() : (customProgId, true);
        string progId = customProgId ?? resolvedProgId;

        string? command = ReadUserKeyDefault($@"{prefix}\{progId}\shell\open\command");
        if (!string.IsNullOrWhiteSpace(command))
        {
            IntegrationStatus status = ClassifyWrapperCommand(command!, launcherExePath);
            if (status != IntegrationStatus.Disabled) return status;
        }

        if (customProgId is null && mapped && !IsHangulProgId(progId, prefix))
        {
            return IntegrationStatus.OtherDefaultApp;
        }
        return IntegrationStatus.Disabled;
    }

    /// <summary>현재 .hwp 기본 앱의 실행 파일 이름(안내 문구용). 알 수 없으면 null.</summary>
    public static string? DescribeDefaultHwpApp()
    {
        (string progId, bool mapped) = ResolveHwpProgId();
        if (!mapped) return null;
        string? command = ReadUserKeyDefault($@"{DefaultClassesPrefix}\{progId}\shell\open\command") ?? ReadMachineCommand(progId);
        return TryGetFileName(CommandExecutable(command)) ?? progId;
    }

    /// <summary>사용자가 더블클릭 연동을 켠 적이 있는지(되돌리기 정보가 남아 있는지).</summary>
    public static bool IsFileAssociationOptedIn(string? settingsDirectory = null) =>
        File.Exists(SaveHookSettings.GetAssociationBackupFilePath(settingsDirectory));

    /// <summary>
    /// 연동을 켠 뒤 한컴 업데이트·기본 앱 변경으로 감싸지지 않은 한글 ProgId가 생겼는지.
    /// 임시 폴더 실행, 다른 위치의 런처를 가리키는 연동, 비한글 기본 앱 상태는 자동 복구 대상에서 뺀다.
    /// </summary>
    public static bool NeedsAssociationRepair(string launcherExePath, string? settingsDirectory = null) =>
        NeedsAssociationRepair(launcherExePath, settingsDirectory, classesSubKeyPrefix: null);

    internal static bool NeedsAssociationRepair(string launcherExePath, string? settingsDirectory, string? classesSubKeyPrefix)
    {
        if (!IsFileAssociationOptedIn(settingsDirectory)) return false;
        if (IsTemporaryInstallPath(launcherExePath)) return false;
        if (GetFileAssociationStatus(launcherExePath, classesSubKeyPrefix) is IntegrationStatus.PointsElsewhere or IntegrationStatus.OtherDefaultApp)
            return false;
        string prefix = classesSubKeyPrefix ?? DefaultClassesPrefix;
        return FindHangulProgIds(prefix).Any(progId =>
            CommandNeedsRepair(ReadUserKeyDefault($@"{prefix}\{progId}\shell\open\command"), launcherExePath));
    }

    /// <summary>
    /// 감싸지지 않았거나, 이 런처로 감쌌지만 이전 버전이 만든 따옴표 없는 %1을 그대로 가진 명령이면 true.
    /// 다른 위치의 런처를 가리키는 명령은 사용자가 고를 일이므로 건드리지 않는다.
    /// </summary>
    internal static bool CommandNeedsRepair(string? command, string launcherExePath)
    {
        if (command is null) return true;
        IntegrationStatus status = ClassifyWrapperCommand(command, launcherExePath);
        return status == IntegrationStatus.Disabled ||
               (status == IntegrationStatus.Enabled && !string.Equals(QuoteDocumentPlaceholders(command), command, StringComparison.Ordinal));
    }

    /// <summary>연동을 켜 둔 사용자에게서 풀린 연결을 다시 감싼다. 바꾼 것이 있으면 true.</summary>
    public static bool RepairFileAssociation(string launcherExePath, string? settingsDirectory = null) =>
        RepairFileAssociation(launcherExePath, settingsDirectory, classesSubKeyPrefix: null);

    internal static bool RepairFileAssociation(string launcherExePath, string? settingsDirectory, string? classesSubKeyPrefix) =>
        WithAssociationLock(() =>
        {
            if (!IsFileAssociationOptedIn(settingsDirectory) ||
                IsTemporaryInstallPath(launcherExePath) ||
                GetFileAssociationStatus(launcherExePath, classesSubKeyPrefix) is IntegrationStatus.PointsElsewhere or IntegrationStatus.OtherDefaultApp)
            {
                return false;
            }
            string prefix = classesSubKeyPrefix ?? DefaultClassesPrefix;
            return RepairAssociationCommands(launcherExePath, settingsDirectory, prefix, FindHangulProgIds(prefix));
        });

    internal static bool RepairAssociationCommands(string launcherExePath, string? settingsDirectory,
        string prefix, IEnumerable<string> progIds)
    {
        string[] targets = progIds.Where(progId => CommandNeedsRepair(
            ReadUserKeyDefault($@"{prefix}\{progId}\shell\open\command"), launcherExePath)).ToArray();
        if (targets.Length == 0) return false;
        EnableAssociationCore(launcherExePath, settingsDirectory, prefix, null, true, targets);
        if (prefix == DefaultClassesPrefix) NotifyShellAssociationChanged();
        return true;
    }

    public static void EnableFileAssociation(
        string launcherExePath,
        string? settingsDirectory = null,
        string? classesSubKeyPrefix = null,
        string? customProgId = null,
        bool? hasExistingSystemMapping = null) =>
        WithAssociationLock(() =>
        {
            EnableAssociationCore(launcherExePath, settingsDirectory, classesSubKeyPrefix, customProgId, hasExistingSystemMapping);
            return true;
        });

    /// <summary>.hwp 기본 앱이 한글이 아닌 다른 앱으로 매핑돼 있으면 부분 래핑(.hwpx 등)을 막고 연동을 거부한다.</summary>
    internal static bool ShouldRejectAssociationForNonHangulDefault(bool hasExistingMapping, bool resolvedProgIdIsHangul) =>
        hasExistingMapping && !resolvedProgIdIsHangul;

    private static void EnableAssociationCore(string launcherExePath, string? settingsDirectory,
        string? classesSubKeyPrefix, string? customProgId, bool? hasExistingSystemMapping,
        IReadOnlyList<string>? repairTargets = null)
    {
        string prefix = classesSubKeyPrefix ?? DefaultClassesPrefix;
        (string resolvedProgId, bool existingMapping) = ResolveHwpProgId();
        bool hasMapping = hasExistingSystemMapping ?? existingMapping;

        var progIds = new List<string>();
        if (repairTargets is not null)
        {
            progIds.AddRange(repairTargets);
        }
        else if (customProgId is not null)
        {
            progIds.Add(customProgId);
        }
        else
        {
            if (ShouldRejectAssociationForNonHangulDefault(hasMapping, IsHangulProgId(resolvedProgId, prefix)))
            {
                throw new InvalidOperationException(
                    $".hwp 문서가 한글이 아닌 다른 앱({DescribeDefaultHwpApp() ?? resolvedProgId})에 연결돼 있어 더블클릭 연동을 켤 수 없습니다. " +
                    "Windows 설정 > 앱 > 기본 앱에서 .hwp를 한글로 지정한 뒤 다시 켜 주세요.");
            }
            progIds.AddRange(FindHangulProgIds(prefix));
            if (progIds.Count == 0)
            {
                progIds.Add(resolvedProgId);
            }
        }

        string backupFile = SaveHookSettings.GetAssociationBackupFilePath(settingsDirectory);
        List<AssociationBackup> backup = ReadAssociationBackup(backupFile);
        bool backupWritten = File.Exists(backupFile);
        bool extensionHandled = hasMapping;

        foreach (string progId in progIds)
        {
            string commandKeyPath = $@"{prefix}\{progId}\shell\open\command";
            using RegistryKey? oldCommand = Registry.CurrentUser.OpenSubKey(commandKeyPath);
            string? currentCommand = oldCommand?.GetValue(null, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            RegistryValueKind currentKind = currentCommand is null
                ? RegistryValueKind.String
                : oldCommand!.GetValueKind(null);
            if (repairTargets is not null && !CommandNeedsRepair(currentCommand, launcherExePath)) continue;
            bool alreadyWrapped = currentCommand is not null && IsWrapperCommand(currentCommand);
            int backupIndex = backup.FindIndex(entry => string.Equals(entry.ProgId, progId, StringComparison.OrdinalIgnoreCase));

            if (!alreadyWrapped && backupIndex < 0)
            {
                string extKeyPath = $@"{prefix}\.hwp";
                using RegistryKey? extension = !extensionHandled ? Registry.CurrentUser.OpenSubKey(extKeyPath) : null;
                bool createdExt = !extensionHandled && IsEmptyExtensionMapping(extension?.GetValue(null));
                extensionHandled = true;
                backup.Add(new AssociationBackup(progId, currentCommand, createdExt, currentKind));
                WriteAssociationBackup(backupFile, backup);
                backupWritten = true;
                if (createdExt)
                    EnsureExtensionMapping(extKeyPath, progId);
            }
            else if (alreadyWrapped && backupIndex < 0)
            {
                // 이미 감싸져 있는데 되돌리기 정보가 없으면(파일 삭제 등) 연동 표식과 항목만 다시 만든다.
                // 감싸기 전 사용자(HKCU) 값은 알 수 없으므로 원본을 null로 기록한다. 해제하면 키를 지워
                // 시스템(HKLM) 기본값으로 돌아간다. HKLM 명령 사본을 HKCU에 고정하면 한글 재설치·경로 변경 뒤
                // 사본이 옛 실행 파일을 가리켜 더블클릭이 실패한다. 래퍼 명령은 아래에서 기계값으로 만든다.
                backup.Add(new AssociationBackup(progId, null, false));
                WriteAssociationBackup(backupFile, backup);
                backupWritten = true;
            }
            else if (!extensionHandled && backup.Any(entry => entry.CreatedExtensionMapping &&
                         string.Equals(entry.ProgId, progId, StringComparison.OrdinalIgnoreCase)))
            {
                EnsureExtensionMapping($@"{prefix}\.hwp", progId);
                extensionHandled = true;
            }

            if (!alreadyWrapped && backupIndex >= 0 &&
                (backup[backupIndex].PreviousCommand != currentCommand || backup[backupIndex].PreviousCommandKind != currentKind))
            {
                backup[backupIndex] = backup[backupIndex] with { PreviousCommand = currentCommand, PreviousCommandKind = currentKind };
                WriteAssociationBackup(backupFile, backup);
            }

            string? originalCommand = alreadyWrapped
                ? (backupIndex >= 0 ? backup[backupIndex].PreviousCommand : null)
                : currentCommand;
            if (!IsHangulCommand(originalCommand) && customProgId is null) originalCommand = ReadMachineCommand(progId);

            using RegistryKey cmdKey = Registry.CurrentUser.CreateSubKey(commandKeyPath)
                ?? throw new InvalidOperationException("파일 연결 레지스트리 키를 만들 수 없습니다.");
            cmdKey.SetValue(null, BuildWrapperCommand(launcherExePath, originalCommand), RegistryValueKind.String);
        }

        // 연동을 켰다는 표식(되돌리기 정보)은 항상 남긴다. 자동 복구가 이 파일로 사용자 선택을 판단한다.
        if (!backupWritten) WriteAssociationBackup(backupFile, backup);

        if (classesSubKeyPrefix is null)
        {
            NotifyShellAssociationChanged();
        }
    }

    public static void DisableFileAssociation(
        string? settingsDirectory = null,
        string? classesSubKeyPrefix = null,
        string? customProgId = null) =>
        WithAssociationLock(() =>
        {
            DisableAssociationCore(settingsDirectory, classesSubKeyPrefix, customProgId);
            return true;
        });

    private static T WithAssociationLock<T>(Func<T> operation)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        using var mutex = new Mutex(false, $@"Global\HwpSaveHook.Association.{identity.User?.Value}");
        bool owns;
        try { owns = mutex.WaitOne(TimeSpan.FromSeconds(5)); }
        catch (AbandonedMutexException) { owns = true; }
        if (!owns) throw new InvalidOperationException("다른 런처에서 문서 연결을 변경하는 중입니다.");
        try { return operation(); }
        finally { mutex.ReleaseMutex(); }
    }

    private static void EnsureExtensionMapping(string extKeyPath, string progId)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(extKeyPath)
            ?? throw new InvalidOperationException(".hwp 확장자 레지스트리 키를 만들 수 없습니다.");
        if (IsEmptyExtensionMapping(key.GetValue(null)))
            key.SetValue(null, progId, RegistryValueKind.String);
    }

    private static bool IsEmptyExtensionMapping(object? value) =>
        value is null || (value is string text && string.IsNullOrWhiteSpace(text));

    private static void DisableAssociationCore(string? settingsDirectory, string? classesSubKeyPrefix, string? customProgId)
    {
        string prefix = classesSubKeyPrefix ?? DefaultClassesPrefix;
        string backupFile = SaveHookSettings.GetAssociationBackupFilePath(settingsDirectory);
        List<AssociationBackup> backup = ReadAssociationBackup(backupFile);

        var targets = new List<AssociationBackup>();
        if (customProgId is not null)
        {
            targets.Add(backup.FirstOrDefault(entry => string.Equals(entry.ProgId, customProgId, StringComparison.OrdinalIgnoreCase))
                        ?? new AssociationBackup(customProgId, null, false));
        }
        else
        {
            targets.AddRange(backup);
            // 되돌리기 정보에 없지만 런처로 감싸진 한글 ProgId(이전 버전·정보 유실)도 정리한다.
            foreach (string progId in FindHangulProgIds(prefix))
            {
                if (targets.Any(entry => string.Equals(entry.ProgId, progId, StringComparison.OrdinalIgnoreCase))) continue;
                string? command = ReadUserKeyDefault($@"{prefix}\{progId}\shell\open\command");
                if (command is not null && IsWrapperCommand(command)) targets.Add(new AssociationBackup(progId, null, false));
            }
            if (targets.Count == 0) targets.Add(new AssociationBackup(ResolveHwpProgId().ProgId, null, false));
        }

        foreach (AssociationBackup entry in targets)
        {
            string commandKeyPath = $@"{prefix}\{entry.ProgId}\shell\open\command";
            using RegistryKey? command = Registry.CurrentUser.OpenSubKey(commandKeyPath);
            string? current = command?.GetValue(null) as string;
            // 바뀐 명령이나 기본 연결은 각각 현재 값의 소유권을 확인한다.
            if (current is not null && IsWrapperCommand(current))
            {
                if (entry.PreviousCommand is string previous)
                {
                    using RegistryKey cmdKey = Registry.CurrentUser.OpenSubKey(commandKeyPath, writable: true)
                        ?? throw new InvalidOperationException("기존 파일 연결 레지스트리 키를 복원할 수 없습니다.");
                    cmdKey.SetValue(null, previous, entry.PreviousCommandKind);
                }
                else
                {
                    DeleteKeyAndEmptyParents(prefix, entry.ProgId);
                }
            }

            if (entry.CreatedExtensionMapping)
                DeleteOwnedDefault($@"{prefix}\.hwp", entry.ProgId);
        }

        List<AssociationBackup> remaining = customProgId is null ? [] : backup.Where(entry =>
            !string.Equals(entry.ProgId, customProgId, StringComparison.OrdinalIgnoreCase)).ToList();
        if (remaining.Count > 0) WriteAssociationBackup(backupFile, remaining);
        else if (File.Exists(backupFile)) File.Delete(backupFile);

        if (classesSubKeyPrefix is null)
        {
            NotifyShellAssociationChanged();
        }
    }

    internal static IntegrationStatus ClassifyWrapperCommand(string command, string expectedLauncherExePath)
    {
        string trimmed = command.Trim();
        string? exePart = null;
        string rest = "";

        if (trimmed.StartsWith("\"", StringComparison.Ordinal))
        {
            int closing = trimmed.IndexOf('"', 1);
            if (closing > 1)
            {
                exePart = trimmed.Substring(1, closing - 1);
                rest = trimmed.Substring(closing + 1);
            }
        }
        else
        {
            int space = trimmed.IndexOf(' ');
            if (space > 0)
            {
                exePart = trimmed.Substring(0, space);
                rest = trimmed.Substring(space + 1);
            }
        }

        if (string.IsNullOrWhiteSpace(exePart)) return IntegrationStatus.Disabled;

        bool hasOpenFlag = rest.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Any(token => string.Equals(token, WrapperFlag, StringComparison.OrdinalIgnoreCase));
        if (!hasOpenFlag) return IntegrationStatus.Disabled;

        string? expectedFileName = TryGetFileName(expectedLauncherExePath);
        string? actualFileName = TryGetFileName(exePart);
        if (expectedFileName is null || actualFileName is null ||
            !string.Equals(actualFileName, expectedFileName, StringComparison.OrdinalIgnoreCase))
        {
            return IntegrationStatus.Disabled;
        }

        return PathsEqual(exePart!, expectedLauncherExePath)
            ? IntegrationStatus.Enabled
            : IntegrationStatus.PointsElsewhere;
    }

    private static bool PathsEqual(string left, string right)
    {
        try
        {
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string? ReadUserKeyDefault(string subKeyPath)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(subKeyPath);
            return key?.GetValue(null) as string;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    private static void DeleteKeyAndEmptyParents(string prefix, string progId)
    {
        string[] hierarchy =
        [
            $@"{prefix}\{progId}\shell\open\command",
            $@"{prefix}\{progId}\shell\open",
            $@"{prefix}\{progId}\shell",
            $@"{prefix}\{progId}",
        ];

        using (RegistryKey? command = Registry.CurrentUser.OpenSubKey(hierarchy[0], writable: true))
        {
            if (command?.GetValue(null) is string current && IsWrapperCommand(current))
                command.DeleteValue("", throwOnMissingValue: false);
        }
        foreach (string keyPath in hierarchy)
        {
            if (!IsRegistryKeyEmpty(keyPath)) break;
            Registry.CurrentUser.DeleteSubKey(keyPath, throwOnMissingSubKey: false);
        }
    }

    private static void DeleteOwnedDefault(string keyPath, string progId)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
        if (key?.GetValue(null) is not string current || !string.Equals(current, progId, StringComparison.OrdinalIgnoreCase))
            return;
        key.DeleteValue("", throwOnMissingValue: false);
        bool empty = key.ValueCount == 0 && key.SubKeyCount == 0;
        key.Close();
        if (empty) Registry.CurrentUser.DeleteSubKey(keyPath, throwOnMissingSubKey: false);
    }

    private static bool IsRegistryKeyEmpty(string keyPath)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(keyPath);
        if (key is null) return false;
        return key.SubKeyCount == 0 && key.ValueCount == 0;
    }

    internal sealed record AssociationBackup(string ProgId, string? PreviousCommand, bool CreatedExtensionMapping,
        RegistryValueKind PreviousCommandKind = RegistryValueKind.String);

    // Format 3 stores the raw command and its registry type. Formats 1 and 2 stored plain strings.
    private const string BackupFormatLine = "format=3";
    private const string LegacyBackupFormatLine = "format=2";

    internal static void WriteAssociationBackup(string backupFile, IReadOnlyList<AssociationBackup> entries)
    {
        var lines = new List<string> { BackupFormatLine };
        foreach (AssociationBackup entry in entries)
        {
            lines.Add(string.Join("\t",
                "entry=" + entry.ProgId,
                entry.CreatedExtensionMapping ? "1" : "0",
                entry.PreviousCommand is null ? "0" : entry.PreviousCommandKind == RegistryValueKind.ExpandString ? "2" : "1",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(entry.PreviousCommand ?? ""))));
        }
        SaveHookSettings.WriteSettingAtomic(backupFile, string.Join(Environment.NewLine, lines),
            Path.GetDirectoryName(backupFile));
    }

    internal static List<AssociationBackup> ReadAssociationBackup(string backupFile)
    {
        var entries = new List<AssociationBackup>();
        if (!File.Exists(backupFile)) return entries;
        try
        {
            string[] lines = SaveHookSettings.ReadSettingText(backupFile)
                .Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);

            bool typed = lines.Any(line => line.Trim() == BackupFormatLine);
            if (typed || lines.Any(line => line.Trim() == LegacyBackupFormatLine))
            {
                foreach (string line in lines)
                {
                    if (!line.StartsWith("entry=", StringComparison.Ordinal)) continue;
                    string[] parts = line.Substring("entry=".Length).Split(['\t'], 4);
                    if (parts.Length < 3 || string.IsNullOrWhiteSpace(parts[0])) continue;
                    RegistryValueKind kind = typed && parts[2] == "2" ? RegistryValueKind.ExpandString : RegistryValueKind.String;
                    string? previous = parts[2] == "1" || kind == RegistryValueKind.ExpandString
                        ? (parts.Length == 4 ? parts[3] : "") : null;
                    if (typed && previous is not null)
                    {
                        try { previous = Encoding.UTF8.GetString(Convert.FromBase64String(previous)); }
                        catch (FormatException error) { throw new InvalidDataException("파일 연결 백업을 읽을 수 없습니다.", error); }
                    }
                    if (!entries.Any(entry => string.Equals(entry.ProgId, parts[0], StringComparison.OrdinalIgnoreCase)))
                    {
                        entries.Add(new AssociationBackup(parts[0], previous, parts[1] == "1", kind));
                    }
                }
                return entries;
            }

            string? progId = null;
            string? previousCommand = null;
            bool createdExt = false;
            foreach (string line in lines)
            {
                int sep = line.IndexOf('=');
                if (sep <= 0) continue;
                string key = line.Substring(0, sep);
                string value = line.Substring(sep + 1);
                switch (key)
                {
                    case "progId":
                        progId = value;
                        break;
                    case "previousCommand":
                        previousCommand = value;
                        break;
                    case "createdExt":
                        createdExt = value == "1";
                        break;
                }
            }
            if (!string.IsNullOrWhiteSpace(progId)) entries.Add(new AssociationBackup(progId!, previousCommand, createdExt));
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        return entries;
    }

    private static void NotifyShellAssociationChanged()
    {
        const int ShcneAssocChanged = 0x08000000;
        const uint ShcnfIdList = 0x0000;
        try { SHChangeNotify(ShcneAssocChanged, ShcnfIdList, IntPtr.Zero, IntPtr.Zero); }
        catch { /* best effort */ }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkCoClass
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
