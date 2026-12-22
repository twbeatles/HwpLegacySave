using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Data;
using HwpSaveHook.Launcher.Inspection;

namespace HwpSaveHook.Gui;

/// <summary>
/// 설치 경로별 제품명·버전. 파일을 읽으므로 탐색하는 백그라운드 스레드에서 미리 채우고(<see cref="Load"/>),
/// 화면은 채워진 값만 읽는다.
/// </summary>
internal static class InstallationNames
{
    private static readonly ConcurrentDictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);

    public static void Load(IEnumerable<string> paths)
    {
        foreach (string path in paths) Names[path] = HwpBuildInspector.DescribeInstallation(path);
    }

    public static string Get(string path) => Names.TryGetValue(path, out string? name) ? name : "한글";
}

internal sealed class InstallationNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string path ? InstallationNames.Get(path) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
