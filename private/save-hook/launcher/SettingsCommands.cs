using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Text.Json.Nodes;
using System.Xml;
using HwpSaveHook.Launcher.Execution;
using HwpSaveHook.Launcher.Inspection;
using HwpSaveHook.Launcher.Platform;
using HwpSaveHook.Launcher.Update;

/// <summary>
/// GUI 화면의 스위치·버튼과 같은 설정을 CLI에서 다룬다.
/// GUI와 같은 설정 파일·레지스트리를 쓰므로 한쪽에서 바꾸면 다른 쪽에도 그대로 보인다.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class SettingsCommands
{
    /// <summary>
    /// 설정 폴더를 바꾼다(절대 경로). 설정 파일(모드·호환·경로·연동 되돌리기 정보)만 격리한다.
    /// 레지스트리 연동은 <see cref="ClassesPrefixVariable"/>를 함께 지정해야 격리된다.
    /// </summary>
    internal const string SettingsDirectoryVariable = "HWPSAVEHOOK_SETTINGS_DIR";

    /// <summary>
    /// 더블클릭 연동이 쓰는 HKCU 하위 키(기본 Software\Classes)를 바꾼다. 테스트·자동화 전용이다.
    /// 되돌리기 정보(설정 폴더)와 레지스트리가 서로 다른 곳을 가리키지 않도록 associate는 두 변수를 함께 요구한다.
    /// </summary>
    internal const string ClassesPrefixVariable = "HWPSAVEHOOK_CLASSES_PREFIX";
    private const string UserClassesKey = @"Software\Classes";
    private const string LauncherExecutableName = "HwpSaveHook.exe";

    internal const string Usage =
        "       hwp-save-hook status [--launcher HwpSaveHook.exe]\n" +
        "       hwp-save-hook mode on|off\n" +
        "       hwp-save-hook compatible on|off\n" +
        "       hwp-save-hook verify FILE\n" +
        "       hwp-save-hook shortcut create|remove [--launcher HwpSaveHook.exe] [--shortcut FILE.lnk|--start-menu]\n" +
        "       hwp-save-hook associate on|off [--launcher HwpSaveHook.exe]\n" +
        "       hwp-save-hook approve-build|revoke-build SHA256|--hwp Hwp.exe";

    public static bool Handles(string command) =>
        command is "status" or "mode" or "compatible" or "verify" or "shortcut" or "associate"
            or "approve-build" or "revoke-build";

    public static int Run(string command, string[] args)
    {
        string? settings;
        string? classesPrefix;
        try
        {
            settings = GetSettingsDirectory();
            classesPrefix = GetClassesPrefix();
        }
        catch (ArgumentException error)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }

        try
        {
            return command switch
            {
                "status" => Status(args, settings, classesPrefix),
                "mode" => Toggle(args, "mode", value => SaveHookSettings.WriteHookEnabled(value, settings), settings),
                "compatible" => Toggle(args, "compatible", value => SaveHookSettings.WriteCompatibleEnabled(value, settings), settings),
                "verify" => Verify(args),
                "shortcut" => Shortcut(args),
                "associate" => Associate(args, settings, classesPrefix),
                "approve-build" or "revoke-build" => BuildApproval(command, args, settings),
                _ => UsageError(),
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException
                                      or InvalidDataException or InvalidOperationException or COMException)
        {
            InstallDiagnostics.WriteJson(new JsonObject { ["command"] = command, ["status"] = "failed", ["error"] = error.Message });
            return 5;
        }
    }

    internal static string? GetSettingsDirectory()
    {
        string? folder = Environment.GetEnvironmentVariable(SettingsDirectoryVariable);
        if (string.IsNullOrWhiteSpace(folder)) return null;
        if (!Path.IsPathFullyQualified(folder))
            throw new ArgumentException($"{SettingsDirectoryVariable} requires an absolute path.");
        return Path.GetFullPath(folder);
    }

    /// <summary>
    /// 테스트·자동화용 레지스트리 접두사. 실제 사용자 연결(Software\Classes)과 그 하위는 허용하지 않는다.
    /// </summary>
    internal static string? GetClassesPrefix()
    {
        string? value = Environment.GetEnvironmentVariable(ClassesPrefixVariable);
        if (string.IsNullOrWhiteSpace(value)) return null;
        string prefix = value.Trim().TrimEnd('\\');
        string[] parts = prefix.Split('\\');
        if (prefix.StartsWith("\\", StringComparison.Ordinal) || prefix.Contains(':') ||
            Array.Exists(parts, part => part.Length == 0 || part.Trim() is "." or ".."))
            throw new ArgumentException($"{ClassesPrefixVariable} must be a relative HKCU key path such as Software\\HwpSaveHookTest\\Classes.");
        if (prefix.Equals(UserClassesKey, StringComparison.OrdinalIgnoreCase) ||
            prefix.StartsWith(UserClassesKey + "\\", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"{ClassesPrefixVariable} must not point at the real file associations ({UserClassesKey}).");
        return prefix;
    }

    private static int UsageError(string? detail = null)
    {
        if (detail is not null) Console.Error.WriteLine(detail);
        Console.Error.WriteLine("Usage:\n" + Usage);
        return 2;
    }

    /// <summary>--launcher PATH와 --shortcut PATH 같은 선택 옵션만 허용한다. 알 수 없는 옵션은 null.</summary>
    private static bool TryParseOptions(string[] args, int start, bool allowShortcut, out string? launcher, out string? shortcut)
    {
        launcher = null;
        shortcut = null;
        for (int i = start; i < args.Length; i++)
        {
            bool isLauncher = args[i] == "--launcher";
            bool isShortcut = allowShortcut && args[i] == "--shortcut";
            if (!isLauncher && !isShortcut) return false;
            if (i + 1 == args.Length || string.IsNullOrWhiteSpace(args[i + 1]) ||
                args[i + 1].StartsWith("--", StringComparison.Ordinal)) return false;
            if (isLauncher) launcher = args[++i];
            else shortcut = args[++i];
        }
        return true;
    }

    private static string ResolveLauncher(string? explicitPath) =>
        Path.GetFullPath(explicitPath ?? Path.Combine(AppContext.BaseDirectory, LauncherExecutableName));

    internal static string FormatStatus(IntegrationStatus status) => status switch
    {
        IntegrationStatus.Enabled => "enabled",
        IntegrationStatus.PointsElsewhere => "points-elsewhere",
        IntegrationStatus.OtherDefaultApp => "other-default-app",
        _ => "disabled",
    };

    private static bool? ParseSwitch(string value) => value switch
    {
        "on" => true,
        "off" => false,
        _ => null,
    };

    private static int Toggle(string[] args, string name, Action<bool> write, string? settings)
    {
        if (args.Length != 1 || ParseSwitch(args[0]) is not bool enabled)
            return UsageError($"Usage: hwp-save-hook {name} on|off");
        write(enabled);
        var output = new JsonObject { ["command"] = name, ["status"] = "saved", [name] = enabled ? "on" : "off" };
        if (name == "mode") output["note"] = LauncherWindowController.FormatSaveModeToggled(enabled);
        output["settingsDirectory"] = settings ?? SaveHookSettings.DefaultSettingsDirectory;
        InstallDiagnostics.WriteJson(output);
        return 0;
    }

    private static int Status(string[] args, string? settings, string? classesPrefix)
    {
        if (!TryParseOptions(args, 0, allowShortcut: false, out string? launcherOption, out _))
            return UsageError("Usage: hwp-save-hook status [--launcher HwpSaveHook.exe]");
        string launcher = ResolveLauncher(launcherOption);

        var output = new JsonObject
        {
            ["command"] = "status",
            ["settingsDirectory"] = settings ?? SaveHookSettings.DefaultSettingsDirectory,
        };
        bool? useHook = null;
        try
        {
            useHook = SaveHookSettings.ReadHookEnabled(settings);
            output["mode"] = useHook == true ? "on" : "off";
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            output["mode"] = "unreadable";
            output["modeError"] = error.Message;
        }
        output["compatible"] = SaveHookSettings.ReadCompatibleEnabled(settings) ? "on" : "off";
        var approved = new JsonArray();
        foreach (string sha in SaveHookSettings.ReadApprovedBuilds(settings)) approved.Add(sha);
        output["approvedBuilds"] = approved;
        BuildCatalog? catalog = SignedBuildCatalog.LoadCached(settings);
        output["buildCatalog"] = catalog is null
            ? null
            : new JsonObject
            {
                ["issuedAt"] = catalog.IssuedAt.ToString("o"),
                ["expiresAt"] = catalog.ExpiresAt.ToString("o"),
                ["builds"] = catalog.Builds.Count,
            };
        if (useHook is bool hook) output["modeNote"] = LauncherWindowController.DescribeSaveMode(hook, plan: null);

        try
        {
            output["selectedPath"] = SaveHookSettings.ReadSelectedPathRaw(settings);
            output["automaticPath"] = SaveHookSettings.ReadAutomaticPathEnabled(settings);
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            output["pathError"] = error.Message;
        }

        output["launcher"] = launcher;
        output["launcherExists"] = File.Exists(launcher);
        IntegrationStatus shortcut = WindowsIntegration.GetDesktopShortcutStatus(launcher).Status;
        IntegrationStatus startMenuShortcut = WindowsIntegration.GetStartMenuShortcutStatus(launcher);
        IntegrationStatus association = WindowsIntegration.GetFileAssociationStatus(launcher, classesPrefix);
        bool optedIn = WindowsIntegration.IsFileAssociationOptedIn(settings);
        output["shortcut"] = FormatStatus(shortcut);
        output["startMenuShortcut"] = FormatStatus(startMenuShortcut);
        output["association"] = FormatStatus(association);
        if (classesPrefix is not null) output["classesPrefix"] = classesPrefix;
        output["associationOptedIn"] = optedIn;
        output["associationNote"] = LauncherWindowController.DescribeAssociation(association, optedIn, useHook ?? false,
            association == IntegrationStatus.OtherDefaultApp ? WindowsIntegration.DescribeDefaultHwpApp() : null);
        InstallDiagnostics.WriteJson(output);
        return 0;
    }

    /// <summary>
    /// GUI [이 빌드에 실험 적용]과 같은 빌드별 승인. 구조 판정을 통과한 빌드만 실제로 후킹되며,
    /// 승인 자체는 SHA-256만 기록한다(한글이 다시 업데이트되면 새 빌드는 다시 승인해야 한다).
    /// </summary>
    private static int BuildApproval(string command, string[] args, string? settings)
    {
        string? sha = args switch
        {
            ["--hwp", string path] when !string.IsNullOrWhiteSpace(path) && !path.StartsWith("--", StringComparison.Ordinal) =>
                SaveHookLauncher.TryHashFile(path) ?? throw new IOException($"Hwp.exe를 읽을 수 없습니다: {path}"),
            [string value] when SaveHookSettings.IsSha256Hex(value) => value.ToUpperInvariant(),
            _ => null,
        };
        if (sha is null) return UsageError($"Usage: hwp-save-hook {command} SHA256|--hwp Hwp.exe");

        bool approve = command == "approve-build";
        bool changed;
        if (approve)
        {
            changed = !SaveHookSettings.IsBuildApproved(sha, settings);
            SaveHookSettings.ApproveBuild(sha, settings);
        }
        else
        {
            changed = SaveHookSettings.RevokeBuild(sha, settings);
        }
        InstallDiagnostics.WriteJson(new JsonObject
        {
            ["command"] = command,
            ["status"] = approve ? "approved" : changed ? "revoked" : "not-approved",
            ["sha256"] = sha,
            ["changed"] = changed,
            ["settingsDirectory"] = settings ?? SaveHookSettings.DefaultSettingsDirectory,
        });
        return 0;
    }

    private static int Verify(string[] args)
    {
        if (args.Length != 1 || string.IsNullOrWhiteSpace(args[0]) || args[0].StartsWith("--", StringComparison.Ordinal))
            return UsageError("Usage: hwp-save-hook verify FILE");
        SavedFileCheck result = SavedFileInspector.Inspect(args[0]);
        string kind = result.Kind switch
        {
            SavedFileKind.HwpCandidate => "hwp",
            SavedFileKind.HwpxCandidate => "hwpx",
            _ => "unknown",
        };
        string note = LauncherWindowController.AppendVerifyHints(result.Note, result.Kind,
            args[0], File.Exists, File.GetLastWriteTimeUtc);
        InstallDiagnostics.WriteJson(new JsonObject
        {
            ["command"] = "verify",
            ["file"] = Path.GetFullPath(args[0]),
            ["format"] = kind,
            ["note"] = note,
        });
        // 0: HWP 5, 4: HWPX, 3: 판별 불가. 스크립트가 저장 결과를 바로 판정할 수 있게 한다.
        return result.Kind switch
        {
            SavedFileKind.HwpCandidate => 0,
            SavedFileKind.HwpxCandidate => 4,
            _ => 3,
        };
    }

    private static int Shortcut(string[] args)
    {
        // E-6: --start-menu면 시작 메뉴 항목을 대상으로 한다. --shortcut과 함께 쓸 수 없다.
        bool startMenu = false;
        var filtered = new System.Collections.Generic.List<string>();
        foreach (string part in args)
        {
            if (part == "--start-menu") startMenu = true;
            else filtered.Add(part);
        }
        args = filtered.ToArray();
        if (startMenu && args.Any(part => part == "--shortcut"))
            return UsageError("Usage: hwp-save-hook shortcut create|remove [--launcher HwpSaveHook.exe] [--shortcut FILE.lnk|--start-menu]");

        if (args.Length < 1 || args[0] is not ("create" or "remove") ||
            !TryParseOptions(args, 1, allowShortcut: true, out string? launcherOption, out string? shortcutOption))
            return UsageError("Usage: hwp-save-hook shortcut create|remove [--launcher HwpSaveHook.exe] [--shortcut FILE.lnk|--start-menu]");

        string shortcut = Path.GetFullPath(shortcutOption ?? (startMenu
            ? WindowsIntegration.GetStartMenuShortcutPath()
            : WindowsIntegration.GetDesktopShortcutPath()));
        string launcher = ResolveLauncher(launcherOption);
        string status = "created";
        // E-3: 임시 폴더 실행이면 JSON에 경고한다. 차단은 하지 않는다(GUI는 확인 창).
        bool temporaryLauncher = WindowsIntegration.IsTemporaryInstallPath(launcher);
        if (!string.Equals(Path.GetExtension(shortcut), ".lnk", StringComparison.OrdinalIgnoreCase))
            return UsageError($"--shortcut must be a .lnk file: {shortcut}");
        if (args[0] == "remove")
        {
            // 경로를 직접 지정하지 않으면 예전 위치·이름의 바로가기도 함께 정리한다.
            string? legacy = startMenu ? WindowsIntegration.GetLegacyStartMenuShortcutPath()
                : shortcutOption is null ? WindowsIntegration.GetLegacyDesktopShortcutPath()
                : null;
            bool exists = File.Exists(shortcut) || (legacy is not null && File.Exists(legacy));
            // GUI [삭제]와 같은 기준: 이 런처(--launcher)를 가리키는 --open 바로가기(.lnk)만 지운다.
            if (!exists)
            {
                status = "absent";
            }
            else if (legacy is not null)
            {
                if (!WindowsIntegration.RemoveOwnedShortcut(shortcut, legacy, launcher))
                {
                    InstallDiagnostics.WriteJson(new JsonObject
                    {
                        ["command"] = "shortcut",
                        ["status"] = "not-owned",
                        ["shortcut"] = shortcut,
                        ["launcher"] = launcher,
                        ["note"] = "The shortcut does not open this launcher with --open, so it was left in place. " +
                                   "Pass --launcher with the HwpSaveHook.exe the shortcut points to.",
                    });
                    return 2;
                }
                status = "removed";
            }
            else if (WindowsIntegration.GetShortcutStatus(shortcut, launcher) != IntegrationStatus.Enabled)
            {
                InstallDiagnostics.WriteJson(new JsonObject
                {
                    ["command"] = "shortcut",
                    ["status"] = "not-owned",
                    ["shortcut"] = shortcut,
                    ["launcher"] = launcher,
                    ["note"] = "The shortcut does not open this launcher with --open, so it was left in place. " +
                               "Pass --launcher with the HwpSaveHook.exe the shortcut points to.",
                });
                return 2;
            }
            else
            {
                WindowsIntegration.RemoveShortcut(shortcut);
                status = "removed";
            }
        }
        else
        {
            if (!IsLauncherExecutable(launcher, out string? error)) return UsageError(error);
            if (startMenu) WindowsIntegration.CreateStartMenuShortcut(launcher);
            else if (shortcutOption is null) WindowsIntegration.CreateDesktopShortcut(launcher);
            else WindowsIntegration.CreateShortcut(shortcut, launcher);
        }
        InstallDiagnostics.WriteJson(new JsonObject
        {
            ["command"] = "shortcut",
            ["status"] = status,
            ["shortcut"] = shortcut,
            ["launcher"] = launcher,
            ["startMenu"] = startMenu,
            ["temporaryLauncher"] = temporaryLauncher,
            ["note"] = temporaryLauncher && status == "created" ? LauncherWindowController.TemporaryLaunchWarning : null,
        });
        return 0;
    }

    private static int Associate(string[] args, string? settings, string? classesPrefix)
    {
        if (args.Length < 1 || ParseSwitch(args[0]) is not bool enable ||
            !TryParseOptions(args, 1, allowShortcut: false, out string? launcherOption, out _))
            return UsageError("Usage: hwp-save-hook associate on|off [--launcher HwpSaveHook.exe]");

        // 되돌리기 정보(설정 폴더)와 레지스트리를 같은 쪽에 둔다. 한쪽만 격리하면 GUI의 자동 복구가
        // 해제를 되돌리거나 원래 열기 명령 백업을 잃는다(PROJECT_AUDIT.md ISSUE-001).
        if ((settings is null) != (classesPrefix is null))
            return UsageError($"associate changes the registry: set both {SettingsDirectoryVariable} and {ClassesPrefixVariable} " +
                              "to isolate it, or neither to change the real file associations the GUI uses.");

        string launcher = ResolveLauncher(launcherOption);
        if (enable)
        {
            if (!IsLauncherExecutable(launcher, out string? error)) return UsageError(error);
            WindowsIntegration.EnableFileAssociation(launcher, settings, classesPrefix);
        }
        else
        {
            WindowsIntegration.DisableFileAssociation(settings, classesPrefix);
        }
        IntegrationStatus status = WindowsIntegration.GetFileAssociationStatus(launcher, classesPrefix);
        bool temporaryLauncher = enable && WindowsIntegration.IsTemporaryInstallPath(launcher);
        InstallDiagnostics.WriteJson(new JsonObject
        {
            ["command"] = "associate",
            ["status"] = enable ? "enabled" : "disabled",
            ["association"] = FormatStatus(status),
            ["launcher"] = launcher,
            ["temporaryLauncher"] = temporaryLauncher,
            ["note"] = temporaryLauncher ? LauncherWindowController.TemporaryLaunchWarning : null,
        });
        return 0;
    }

    /// <summary>바로가기·더블클릭 연동은 CLI가 아니라 GUI 실행 파일(HwpSaveHook.exe)을 가리켜야 한다.</summary>
    private static bool IsLauncherExecutable(string launcher, out string? error)
    {
        if (!string.Equals(Path.GetFileName(launcher), LauncherExecutableName, StringComparison.OrdinalIgnoreCase))
        {
            error = $"--launcher must point to {LauncherExecutableName} (the GUI launcher), not {Path.GetFileName(launcher)}.";
            return false;
        }
        if (!File.Exists(launcher))
        {
            error = $"Launcher not found: {launcher}. Pass --launcher PATH\\{LauncherExecutableName}.";
            return false;
        }
        // 이름만 같은 다른 파일이면 바로가기·모든 한글 문서 더블클릭이 실패한다. 업데이트 스모크와 같은 기준으로 확인한다.
        string directory = Path.GetDirectoryName(launcher)!;
        bool complete;
        try { complete = UpdateInstaller.CheckRuntimeFiles(directory); }
        catch (Exception check) when (check is IOException or UnauthorizedAccessException or XmlException)
        {
            complete = false;
        }
        if (!complete)
        {
            error = $"{launcher} is not a complete launcher installation. The folder needs " +
                    $"{string.Join(", ", UpdateInstaller.RequiredFiles)} from the release package.";
            return false;
        }
        error = null;
        return true;
    }
}
