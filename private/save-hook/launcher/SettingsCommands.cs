using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Text.Json.Nodes;
using HwpSaveHook.Launcher.Execution;
using HwpSaveHook.Launcher.Inspection;
using HwpSaveHook.Launcher.Platform;

/// <summary>
/// GUI 화면의 스위치·버튼과 같은 설정을 CLI에서 다룬다.
/// GUI와 같은 설정 파일·레지스트리를 쓰므로 한쪽에서 바꾸면 다른 쪽에도 그대로 보인다.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class SettingsCommands
{
    /// <summary>설정 폴더를 바꾼다(절대 경로). 테스트·자동화에서 사용자 설정을 건드리지 않기 위한 것이다.</summary>
    internal const string SettingsDirectoryVariable = "HWPSAVEHOOK_SETTINGS_DIR";
    private const string LauncherExecutableName = "HwpSaveHook.exe";

    internal const string Usage =
        "       hwp-save-hook status [--launcher HwpSaveHook.exe]\n" +
        "       hwp-save-hook mode on|off\n" +
        "       hwp-save-hook compatible on|off\n" +
        "       hwp-save-hook verify FILE\n" +
        "       hwp-save-hook shortcut create|remove [--launcher HwpSaveHook.exe] [--shortcut FILE.lnk]\n" +
        "       hwp-save-hook associate on|off [--launcher HwpSaveHook.exe]";

    public static bool Handles(string command) =>
        command is "status" or "mode" or "compatible" or "verify" or "shortcut" or "associate";

    public static int Run(string command, string[] args)
    {
        string? settings;
        try { settings = GetSettingsDirectory(); }
        catch (ArgumentException error)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }

        try
        {
            return command switch
            {
                "status" => Status(args, settings),
                "mode" => Toggle(args, "mode", value => SaveHookSettings.WriteHookEnabled(value, settings), settings),
                "compatible" => Toggle(args, "compatible", value => SaveHookSettings.WriteCompatibleEnabled(value, settings), settings),
                "verify" => Verify(args),
                "shortcut" => Shortcut(args),
                "associate" => Associate(args, settings),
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

    private static int Status(string[] args, string? settings)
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
        IntegrationStatus shortcut = WindowsIntegration.GetShortcutStatus(WindowsIntegration.GetDesktopShortcutPath(), launcher);
        IntegrationStatus association = WindowsIntegration.GetFileAssociationStatus(launcher);
        bool optedIn = WindowsIntegration.IsFileAssociationOptedIn(settings);
        output["shortcut"] = FormatStatus(shortcut);
        output["association"] = FormatStatus(association);
        output["associationOptedIn"] = optedIn;
        output["associationNote"] = LauncherWindowController.DescribeAssociation(association, optedIn, useHook ?? false,
            association == IntegrationStatus.OtherDefaultApp ? WindowsIntegration.DescribeDefaultHwpApp() : null);
        InstallDiagnostics.WriteJson(output);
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
        InstallDiagnostics.WriteJson(new JsonObject
        {
            ["command"] = "verify",
            ["file"] = Path.GetFullPath(args[0]),
            ["format"] = kind,
            ["note"] = result.Note,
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
        if (args.Length < 1 || args[0] is not ("create" or "remove") ||
            !TryParseOptions(args, 1, allowShortcut: true, out string? launcherOption, out string? shortcutOption))
            return UsageError("Usage: hwp-save-hook shortcut create|remove [--launcher HwpSaveHook.exe] [--shortcut FILE.lnk]");

        string shortcut = Path.GetFullPath(shortcutOption ?? WindowsIntegration.GetDesktopShortcutPath());
        string launcher = ResolveLauncher(launcherOption);
        if (args[0] == "remove")
        {
            WindowsIntegration.RemoveShortcut(shortcut);
        }
        else
        {
            if (!IsLauncherExecutable(launcher, out string? error)) return UsageError(error);
            WindowsIntegration.CreateShortcut(shortcut, launcher);
        }
        InstallDiagnostics.WriteJson(new JsonObject
        {
            ["command"] = "shortcut",
            ["status"] = args[0] == "create" ? "created" : "removed",
            ["shortcut"] = shortcut,
            ["launcher"] = launcher,
        });
        return 0;
    }

    private static int Associate(string[] args, string? settings)
    {
        if (args.Length < 1 || ParseSwitch(args[0]) is not bool enable ||
            !TryParseOptions(args, 1, allowShortcut: false, out string? launcherOption, out _))
            return UsageError("Usage: hwp-save-hook associate on|off [--launcher HwpSaveHook.exe]");

        string launcher = ResolveLauncher(launcherOption);
        if (enable)
        {
            if (!IsLauncherExecutable(launcher, out string? error)) return UsageError(error);
            WindowsIntegration.EnableFileAssociation(launcher, settings);
        }
        else
        {
            WindowsIntegration.DisableFileAssociation(settings);
        }
        IntegrationStatus status = WindowsIntegration.GetFileAssociationStatus(launcher);
        InstallDiagnostics.WriteJson(new JsonObject
        {
            ["command"] = "associate",
            ["status"] = enable ? "enabled" : "disabled",
            ["association"] = FormatStatus(status),
            ["launcher"] = launcher,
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
        error = null;
        return true;
    }
}
