using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
namespace HwpSaveHook.Launcher.Platform;

/// <summary>
/// 런처 GUI와 투명 실행(--open) 모드가 공유하는 사용자별 설정 및 인자 파서.
/// </summary>
public static class SaveHookSettings
{
    public static string DefaultSettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HwpSaveHook");

    public static string GetModeFilePath(string? settingsDirectory = null) =>
        Path.Combine(settingsDirectory ?? DefaultSettingsDirectory, "save-mode.txt");

    public static string GetSelectedPathFilePath(string? settingsDirectory = null) =>
        Path.Combine(settingsDirectory ?? DefaultSettingsDirectory, "hwp-path.txt");

    public static string GetAssociationBackupFilePath(string? settingsDirectory = null) =>
        Path.Combine(settingsDirectory ?? DefaultSettingsDirectory, "assoc-backup.txt");

    public static bool ReadHookEnabled(string? settingsDirectory = null)
    {
        string modeFile = GetModeFilePath(settingsDirectory);
        try
        {
            return ReadSettingText(modeFile).Trim() switch
            {
                "on" => true,
                "off" => false,
                _ => throw new InvalidDataException("HWP 저장 고정 설정 파일이 올바르지 않습니다. 런처에서 스위치를 다시 켜거나 꺼 주세요.")
            };
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            throw new IOException("HWP 저장 고정 설정을 읽지 못했습니다. 잠시 후 다시 시도하거나 런처에서 스위치를 다시 켜거나 꺼 주세요.", error);
        }
    }

    /// <summary>
    /// 설정 파일을 읽는다. 다른 런처 창이 같은 파일을 원자적으로 교체하는 순간에는 공유 위반이 날 수 있어
    /// 잠시 기다렸다 다시 읽는다. 공유 위반 때문에 HWP 저장 모드가 꺼진 것으로 잘못 판정되지 않게 한다.
    /// <para>
    /// 삭제 공유(<see cref="FileShare.Delete"/>)까지 열어 둔다. <see cref="File.ReadAllText(string)"/>는 이를 열어 두지 않아,
    /// 읽는 동안 <see cref="WriteSettingAtomic"/>의 ReplaceFileW가 기존 파일을 치우지 못하고 공유 위반(32)·1175로 실패했다.
    /// 읽기와 쓰기가 계속 겹치면 양쪽 재시도가 모두 바닥나 간헐적으로 실패했다(동시성 테스트에서 약 2%).
    /// 삭제 공유를 열면 읽는 쪽은 이미 연 이전 내용을 끝까지 읽고, 쓰는 쪽은 막히지 않는다.
    /// </para>
    /// </summary>
    internal static string ReadSettingText(string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var reader = new StreamReader(OpenSettingForRead(path));
                return reader.ReadToEnd();
            }
            catch (FileNotFoundException) when (attempt < 8 && IsSettingReplacementInProgress(path))
            {
                // ReplaceFileW 교체 찰나에 대상 이름이 잠시 사라진 경우 짧게 재시도한다.
                System.Threading.Thread.Sleep(25 * (attempt + 1));
            }
            catch (IOException error) when (attempt < 8 && error is not FileNotFoundException and not DirectoryNotFoundException)
            {
                System.Threading.Thread.Sleep(40 * (attempt + 1));
            }
            catch (UnauthorizedAccessException) when (attempt < 8)
            {
                // ReplaceFileW가 기존 파일을 교체하는 찰나(STATUS_DELETE_PENDING)에는 일시적 ACCESS_DENIED가 날 수 있다.
                System.Threading.Thread.Sleep(40 * (attempt + 1));
            }
        }
    }

    /// <summary>
    /// <see cref="WriteSettingAtomic"/>의 <see cref="File.Replace(string, string, string?)"/>가 교체 중인지 확인한다.
    /// 파일이 실제로 없는 정상 경로에서는 즉시 false를 돌려 불필요한 대기를 피한다.
    /// </summary>
    internal static bool IsSettingReplacementInProgress(string path)
    {
        if (File.Exists(path)) return true;
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir) &&
                Directory.EnumerateFiles(dir, "setting-*.tmp").Any())
            {
                return true;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
        // tmp 확인 도중 교체가 끝났다면 이제 대상 파일이 존재한다(역전 TOCTOU 방지).
        return File.Exists(path);
    }

    /// <summary>설정 파일을 읽기용으로 연다. 열려 있는 동안에도 <see cref="WriteSettingAtomic"/>가 파일을 교체할 수 있다.</summary>
    internal static FileStream OpenSettingForRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public static void WriteHookEnabled(bool enabled, string? settingsDirectory = null) =>
        WriteSettingAtomic(GetModeFilePath(settingsDirectory), enabled ? "on" : "off", settingsDirectory);

    public static string GetCompatibleModeFilePath(string? settingsDirectory = null) =>
        Path.Combine(settingsDirectory ?? DefaultSettingsDirectory, "compatible-mode.txt");

    /// <summary>
    /// 검증되지 않았지만 대상 메서드 구조가 같은 한글 빌드에도 적용할지 여부. 기본값은 OFF다.
    /// 파일을 읽지 못하면 안전하게 OFF로 본다.
    /// </summary>
    public static bool ReadCompatibleEnabled(string? settingsDirectory = null)
    {
        try
        {
            return string.Equals(ReadSettingText(GetCompatibleModeFilePath(settingsDirectory)).Trim(), "on", StringComparison.Ordinal);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    public static void WriteCompatibleEnabled(bool enabled, string? settingsDirectory = null) =>
        WriteSettingAtomic(GetCompatibleModeFilePath(settingsDirectory), enabled ? "on" : "off", settingsDirectory);

    // ----------------------------------------------------------------------------------------------
    // 빌드별 실험 적용 승인. 전역 스위치(compatible-mode.txt)와 달리 승인한 SHA-256 빌드에만 적용되므로
    // 한컴이 다시 업데이트하면(해시가 바뀌면) 새 빌드에 대해 다시 묻는다.
    // ----------------------------------------------------------------------------------------------

    public static string GetApprovedBuildsFilePath(string? settingsDirectory = null) =>
        Path.Combine(settingsDirectory ?? DefaultSettingsDirectory, "approved-builds.txt");

    /// <summary>승인한 빌드의 SHA-256(대문자) 목록. 읽지 못하면 안전하게 빈 목록이다.</summary>
    public static IReadOnlyList<string> ReadApprovedBuilds(string? settingsDirectory = null)
    {
        try
        {
            return ParseApprovedBuilds(ReadSettingText(GetApprovedBuildsFilePath(settingsDirectory)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return [];
        }
    }

    internal static IReadOnlyList<string> ParseApprovedBuilds(string text) => text
        .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Trim().ToUpperInvariant())
        .Where(IsSha256Hex)
        .Distinct(StringComparer.Ordinal)
        .ToList();

    public static bool IsBuildApproved(string? sha256, string? settingsDirectory = null) =>
        sha256 is not null && ReadApprovedBuilds(settingsDirectory).Contains(sha256.ToUpperInvariant(), StringComparer.Ordinal);

    /// <summary>이 빌드에만 실험 적용을 승인한다. 이미 있으면 그대로 둔다.</summary>
    public static void ApproveBuild(string sha256, string? settingsDirectory = null)
    {
        if (!IsSha256Hex(sha256)) throw new ArgumentException("SHA-256은 16진수 64자여야 합니다.", nameof(sha256));
        string normalized = sha256.ToUpperInvariant();
        WithSettingsLock(settingsDirectory, () =>
        {
            List<string> builds = ReadApprovedBuilds(settingsDirectory).ToList();
            if (builds.Contains(normalized, StringComparer.Ordinal)) return true;
            builds.Add(normalized);
            // 한컴 업데이트마다 한 줄씩 늘어나므로 최근 32개만 남긴다.
            WriteSettingAtomic(GetApprovedBuildsFilePath(settingsDirectory),
                string.Join("\n", builds.Skip(Math.Max(0, builds.Count - 32))) + "\n", settingsDirectory);
            return true;
        });
    }

    /// <summary>승인을 취소한다. 지운 것이 있으면 true. 같은 빌드의 최근 더블클릭 결정 캐시도 함께 지운다.</summary>
    public static bool RevokeBuild(string sha256, string? settingsDirectory = null)
    {
        string normalized = sha256.Trim().ToUpperInvariant();
        return WithSettingsLock(settingsDirectory, () =>
        {
            ClearNormalModeDecisionIfMatches(normalized, settingsDirectory);
            List<string> builds = ReadApprovedBuilds(settingsDirectory).ToList();
            if (!builds.Remove(normalized)) return false;
            WriteSettingAtomic(GetApprovedBuildsFilePath(settingsDirectory),
                builds.Count == 0 ? "" : string.Join("\n", builds) + "\n", settingsDirectory);
            return true;
        });
    }

    internal static bool IsSha256Hex(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    // ----------------------------------------------------------------------------------------------
    // 한글 빌드 변경 감지. 설치 경로마다 마지막으로 본 SHA-256과 이름을 남겨, 한컴 자동 업데이트로
    // Hwp.exe가 바뀐 것을 사용자에게 알린다.
    // ----------------------------------------------------------------------------------------------

    public static string GetSeenBuildsFilePath(string? settingsDirectory = null) =>
        Path.Combine(settingsDirectory ?? DefaultSettingsDirectory, "seen-builds.txt");

    /// <summary>
    /// 이 경로에서 본 빌드를 기록하고, 아직 사용자에게 알리지 않은 빌드 변경이 있으면 이전 빌드 이름
    /// (없으면 "이전 빌드")을 돌려준다. 처음 보는 경로이거나 알릴 변경이 없으면 null.
    /// 변경은 <see cref="AcknowledgeBuildChange"/>를 부를 때까지 계속 돌려준다. 기록하는 것과 사용자가 본 것을
    /// 나눠야, 화면에 남지 않았거나 확인 창이 뜨지 않은 실행에서 안내가 조용히 사라지지 않는다.
    /// 그사이 한 번 더 바뀌면 처음 이전 빌드 이름을 유지한다. 기록 실패는 실행에 영향을 주지 않는다.
    /// </summary>
    public static string? ObserveBuild(string hwpPath, string sha256, string? label, string? settingsDirectory = null)
    {
        try
        {
            return WithSettingsLock(settingsDirectory, () =>
            {
                List<SeenBuild> entries = ReadSeenBuilds(settingsDirectory);
                int index = entries.FindIndex(entry => string.Equals(entry.Path, hwpPath, StringComparison.OrdinalIgnoreCase));
                string normalized = sha256.ToUpperInvariant();
                string cleanLabel = CleanSeenField(label);
                if (index >= 0)
                {
                    SeenBuild entry = entries[index];
                    if (string.Equals(entry.Sha, normalized, StringComparison.OrdinalIgnoreCase)) return entry.PendingPrevious;
                    string previous = entry.PendingPrevious ?? (string.IsNullOrWhiteSpace(entry.Label) ? "이전 빌드" : entry.Label);
                    entries[index] = new SeenBuild(hwpPath, normalized, cleanLabel, previous);
                    WriteSeenBuilds(entries, settingsDirectory);
                    return previous;
                }
                entries.Add(new SeenBuild(hwpPath, normalized, cleanLabel, null));
                WriteSeenBuilds(entries, settingsDirectory);
                return null;
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// 이 경로·빌드의 변경 안내를 사용자가 봤다고 기록한다. 그 사이 다른 빌드로 바뀌었으면(해시가 다르면) 그대로 둔다.
    /// 실패는 무시한다(다음에 한 번 더 알릴 뿐이다).
    /// </summary>
    public static void AcknowledgeBuildChange(string hwpPath, string sha256, string? settingsDirectory = null)
    {
        try
        {
            WithSettingsLock(settingsDirectory, () =>
            {
                List<SeenBuild> entries = ReadSeenBuilds(settingsDirectory);
                int index = entries.FindIndex(entry => string.Equals(entry.Path, hwpPath, StringComparison.OrdinalIgnoreCase) &&
                                                       string.Equals(entry.Sha, sha256, StringComparison.OrdinalIgnoreCase));
                if (index < 0 || entries[index].PendingPrevious is null) return false;
                entries[index] = entries[index] with { PendingPrevious = null };
                WriteSeenBuilds(entries, settingsDirectory);
                return true;
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException) { }
    }

    /// <summary>seen-builds.txt 한 줄: 경로, SHA-256, 이름, 아직 알리지 않은 이전 빌드 이름(없으면 빈 칸·생략).</summary>
    private sealed record SeenBuild(string Path, string Sha, string Label, string? PendingPrevious);

    private static List<SeenBuild> ReadSeenBuilds(string? settingsDirectory)
    {
        string text;
        try { text = ReadSettingText(GetSeenBuildsFilePath(settingsDirectory)); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { text = ""; }

        var entries = new List<SeenBuild>();
        foreach (string line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            // v1.7.0의 세 칸 형식은 이미 알린 기록으로 읽는다.
            string[] parts = line.Split('\t');
            if (parts.Length is 3 or 4 && IsSha256Hex(parts[1]))
            {
                string? pending = parts.Length == 4 && !string.IsNullOrWhiteSpace(parts[3]) ? parts[3] : null;
                entries.Add(new SeenBuild(parts[0], parts[1], parts[2], pending));
            }
        }
        return entries;
    }

    private static void WriteSeenBuilds(List<SeenBuild> entries, string? settingsDirectory) =>
        WriteSettingAtomic(GetSeenBuildsFilePath(settingsDirectory), string.Join("\n", entries.Skip(Math.Max(0, entries.Count - 16))
            .Select(entry => $"{entry.Path}\t{entry.Sha}\t{entry.Label}\t{CleanSeenField(entry.PendingPrevious)}")) + "\n",
            settingsDirectory);

    private static string CleanSeenField(string? value) =>
        (value ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    // ----------------------------------------------------------------------------------------------
    // HWPX 전환 감지 경고를 마지막으로 보여 준 시각(UTC). 그 뒤에 기록된 감지만 다시 알린다.
    // ----------------------------------------------------------------------------------------------

    public static string GetConversionAlertAckFilePath(string? settingsDirectory = null) =>
        Path.Combine(settingsDirectory ?? DefaultSettingsDirectory, "conversion-alert-ack.txt");

    public static DateTime ReadConversionAlertAck(string? settingsDirectory = null)
    {
        try
        {
            string text = ReadSettingText(GetConversionAlertAckFilePath(settingsDirectory)).Trim();
            return DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
                out DateTime value) ? value : DateTime.MinValue;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return DateTime.MinValue;
        }
    }

    public static void WriteConversionAlertAck(DateTime utc, string? settingsDirectory = null) =>
        WriteSettingAtomic(GetConversionAlertAckFilePath(settingsDirectory),
            utc.ToUniversalTime().ToString("o", System.Globalization.CultureInfo.InvariantCulture), settingsDirectory);

    // ----------------------------------------------------------------------------------------------
    // E-4: 온라인 검증 목록 갱신 시도 시각(성공·실패 공통). 실패해도 매 실행마다 네트워크를
    // 기다리지 않게 네거티브 캐시로 쓴다. 목록 캐시와 별도 파일이라 만료·서명 검증에 닿지 않는다.
    // ----------------------------------------------------------------------------------------------

    public static string GetCatalogRefreshAttemptFilePath(string? settingsDirectory = null) =>
        Path.Combine(settingsDirectory ?? DefaultSettingsDirectory, "catalog-refresh-attempt.txt");

    public static DateTime? ReadCatalogRefreshAttempt(string? settingsDirectory = null)
    {
        try
        {
            string text = ReadSettingText(GetCatalogRefreshAttemptFilePath(settingsDirectory)).Trim();
            return DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
                out DateTime value) ? value : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    public static void WriteCatalogRefreshAttempt(DateTime utc, string? settingsDirectory = null) =>
        WriteSettingAtomic(GetCatalogRefreshAttemptFilePath(settingsDirectory),
            utc.ToUniversalTime().ToString("o", System.Globalization.CultureInfo.InvariantCulture), settingsDirectory);

    internal static string GetPathPreferenceFilePath(string? settingsDirectory = null) =>
        Path.Combine(settingsDirectory ?? DefaultSettingsDirectory, "hwp-path-preference.txt");

    public static string? ReadSelectedPathRaw(string? settingsDirectory = null) =>
        ReadPathPreference(settingsDirectory).SelectedPath;

    public static bool ReadAutomaticPathEnabled(string? settingsDirectory = null) =>
        ReadPathPreference(settingsDirectory).Automatic;

    internal static (string? SelectedPath, bool Automatic) ReadPathPreference(string? settingsDirectory = null)
    {
        try
        {
            string? preference = ReadOptionalSetting(GetPathPreferenceFilePath(settingsDirectory));
            if (preference is not null)
            {
                if (preference == "auto") return (null, true);
                if (preference == "unset") return (null, false);
                if (preference.StartsWith("manual:", StringComparison.Ordinal) &&
                    !string.IsNullOrWhiteSpace(preference.Substring("manual:".Length)))
                    return (preference.Substring("manual:".Length).Trim(), false);
                throw new InvalidDataException("저장한 한글 경로 설정이 올바르지 않습니다. 사용할 경로를 다시 지정하세요.");
            }

            string? legacyPath = ReadOptionalSetting(GetSelectedPathFilePath(settingsDirectory));
            if (legacyPath is not null)
            {
                if (legacyPath.Length == 0)
                    throw new InvalidDataException("저장한 한글 경로가 비어 있습니다. 사용할 경로를 다시 지정하세요.");
                return (legacyPath, false);
            }

            string legacyAuto = Path.Combine(settingsDirectory ?? DefaultSettingsDirectory, "hwp-path-auto.txt");
            return (null, string.Equals(ReadPathFile(legacyAuto), "on", StringComparison.Ordinal));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            throw new IOException("저장한 한글 경로를 읽지 못했습니다. 잠시 후 다시 시도하거나 경로를 다시 지정하세요.", error);
        }
    }

    private static string? ReadOptionalSetting(string path)
    {
        try { return ReadSettingText(path).Trim(); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    public static void WriteAutomaticPath(string? settingsDirectory = null)
    {
        TryWriteDetectedPath(null, settingsDirectory);
        WriteSettingAtomic(GetPathPreferenceFilePath(settingsDirectory), "auto", settingsDirectory);
    }

    /// <summary>
    /// 마지막으로 자동 탐지한 Hwp.exe 경로. 직접 지정(hwp-path.txt)과 구분한다.
    /// 더블클릭·바로가기 실행이 매번 전체 탐지를 하다가 느린 드라이브 때문에 시간 초과되는 일을 막는다.
    /// </summary>
    public static string GetDetectedPathFilePath(string? settingsDirectory = null) =>
        Path.Combine(settingsDirectory ?? DefaultSettingsDirectory, "hwp-path-detected.txt");

    public static string? ReadDetectedPathRaw(string? settingsDirectory = null) =>
        ReadPathFile(GetDetectedPathFilePath(settingsDirectory));

    /// <summary>자동 탐지 결과를 기록한다. 실패해도 실행에는 영향이 없다.</summary>
    public static void TryWriteDetectedPath(string? hwpPath, string? settingsDirectory = null)
    {
        try
        {
            string file = GetDetectedPathFilePath(settingsDirectory);
            if (string.IsNullOrWhiteSpace(hwpPath))
            {
                if (File.Exists(file)) File.Delete(file);
                return;
            }
            if (string.Equals(ReadPathFile(file), hwpPath, StringComparison.OrdinalIgnoreCase)) return;
            WriteSettingAtomic(file, hwpPath!, settingsDirectory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException) { }
    }

    private static string? ReadPathFile(string file)
    {
        try
        {
            string stored = ReadSettingText(file).Trim();
            return string.IsNullOrWhiteSpace(stored) ? null : stored;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    public static void WriteSelectedPath(string? hwpPath, string? settingsDirectory = null)
    {
        string preference = string.IsNullOrWhiteSpace(hwpPath) ? "unset" : "manual:" + hwpPath;
        WriteSettingAtomic(GetPathPreferenceFilePath(settingsDirectory), preference, settingsDirectory);
    }

    /// <summary>
    /// 첫 번째 인자가 "--open"이면 투명 래퍼 모드로 판정하고 이후 인자들을 한글로 전달한다.
    /// </summary>
    public static (bool IsOpenMode, string[] ForwardedArgs) ParseOpenArgs(IReadOnlyList<string> args)
    {
        if (args.Count > 0 && string.Equals(args[0], "--open", StringComparison.OrdinalIgnoreCase))
        {
            return (true, args.Skip(1).ToArray());
        }
        return (false, []);
    }

    /// <summary>
    /// 비정상 종료로 남은 설정 임시 파일(setting-*.tmp)을 정리한다. 원자적 교체가 끝나면
    /// 임시 파일은 그 자리에서 사라지므로, 남아 있는 것은 쓰기 도중 중단된 잔재다.
    /// 다른 프로세스가 지금 쓰고 있을 수 있어 <paramref name="maxAge"/>보다 오래된 것만 지운다.
    /// </summary>
    internal static int PruneTempFiles(string? settingsDirectory = null, TimeSpan? maxAge = null, DateTime? utcNow = null)
    {
        try
        {
            string dir = settingsDirectory ?? DefaultSettingsDirectory;
            if (!Directory.Exists(dir)) return 0;
            DateTime now = utcNow ?? DateTime.UtcNow;
            TimeSpan age = maxAge ?? TimeSpan.FromDays(1);
            int deleted = 0;
            foreach (string file in Directory.GetFiles(dir, "setting-*.tmp"))
            {
                try
                {
                    if (now - File.GetCreationTimeUtc(file) < age) continue;
                    File.Delete(file);
                    deleted++;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }
            }
            return deleted;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { return 0; }
    }

    internal static void WriteSettingAtomic(string path, string value, string? settingsDirectory = null)
    {
        string dir = settingsDirectory ?? Path.GetDirectoryName(path) ?? DefaultSettingsDirectory;
        Directory.CreateDirectory(dir);
        string temporaryFile = Path.Combine(dir, $"setting-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporaryFile, value);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(path)) File.Replace(temporaryFile, path, destinationBackupFileName: null);
                    else File.Move(temporaryFile, path);
                    break;
                }
                catch (IOException error) when (attempt < 4 && IsTransientReplaceError(error))
                {
                    System.Threading.Thread.Sleep(40 * (attempt + 1));
                }
                catch (UnauthorizedAccessException) when (attempt < 4 && !IsReadOnlyFile(path))
                {
                    // Windows ReplaceFileW는 백신·동시 읽기/교체와 겹칠 때 일시적으로 ERROR_ACCESS_DENIED를 던질 수 있다.
                    System.Threading.Thread.Sleep(40 * (attempt + 1));
                }
            }
        }
        finally
        {
            if (File.Exists(temporaryFile))
            {
                try { File.Delete(temporaryFile); } catch { /* best effort */ }
            }
        }
    }

    internal static bool IsTransientReplaceError(IOException error) =>
        (error.HResult & 0xffff) is 2 or 32 or 80 or 183 or 1175 or 1176 or 1177;

    // ----------------------------------------------------------------------------------------------
    // E-5: 일반 모드 확인 결정(빌드 SHA + 선택 + 시각). 여러 문서를 동시에 열 때 확인 창을 한 번만 묻는다.
    // "cancel"은 공유하지 않으므로 호출자가 기록하지 않는다. 수명은 판정 쪽(기본 60초)에서 검사한다.
    // ----------------------------------------------------------------------------------------------

    public static string GetNormalModeDecisionFilePath(string? settingsDirectory = null) =>
        Path.Combine(settingsDirectory ?? DefaultSettingsDirectory, "normal-mode-decision.txt");

    public static (string BuildSha, string Choice, DateTime DecidedUtc)? ReadNormalModeDecision(
        string? settingsDirectory = null)
    {
        try
        {
            string text = ReadSettingText(GetNormalModeDecisionFilePath(settingsDirectory)).Trim();
            string[] parts = text.Split('|');
            if (parts.Length != 3) return null;
            if (!DateTime.TryParse(parts[2], System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
                    out DateTime decided)) return null;
            return (parts[0], parts[1], decided);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    public static void WriteNormalModeDecision(string buildSha, string choice, DateTime decidedUtc,
        string? settingsDirectory = null) =>
        WriteSettingAtomic(GetNormalModeDecisionFilePath(settingsDirectory),
            $"{buildSha}|{choice}|{decidedUtc.ToUniversalTime():o}", settingsDirectory);

    /// <summary>지정한 빌드의 일반 모드 결정 캐시가 남아 있으면 지운다. 실험 적용 취소 직후 60초 안에 재승인되는 것을 막는다.</summary>
    public static void ClearNormalModeDecisionIfMatches(string buildSha, string? settingsDirectory = null)
    {
        try
        {
            var stored = ReadNormalModeDecision(settingsDirectory);
            if (stored is null || !string.Equals(stored.Value.BuildSha, buildSha, StringComparison.OrdinalIgnoreCase))
                return;
            string path = GetNormalModeDecisionFilePath(settingsDirectory);
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }
    }

    /// <summary>
    /// 다중 레코드 설정 파일(approved-builds.txt·seen-builds.txt)의 Read-Modify-Write 구간을
    /// 설정 폴더별 로컬 뮤텍스로 직렬화해 동시 실행 시 변경 유실(Lost Update)을 막는다.
    /// </summary>
    private static T WithSettingsLock<T>(string? settingsDirectory, Func<T> operation)
    {
        string key;
        try
        {
            string normalized = Path.GetFullPath(settingsDirectory ?? DefaultSettingsDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .ToUpperInvariant();
            using SHA256 hash = SHA256.Create();
            key = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(normalized)), 0, 16).Replace("-", "");
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return operation();
        }

        Mutex? mutex = null;
        bool owns = false;
        try
        {
            mutex = new Mutex(false, $@"Local\HwpSaveHook.Settings.{key}");
            try { owns = mutex.WaitOne(TimeSpan.FromSeconds(3)); }
            catch (AbandonedMutexException) { owns = true; }
        }
        catch (UnauthorizedAccessException)
        {
            // 승격/비승격 프로세스 간 뮤텍스 ACL 충돌 시에도 개별 파일은 원자적 교체로 안전하게 진행한다.
            mutex?.Dispose();
            mutex = null;
        }

        try
        {
            return operation();
        }
        finally
        {
            if (owns) mutex?.ReleaseMutex();
            mutex?.Dispose();
        }
    }

    private static bool IsReadOnlyFile(string path)
    {
        try { return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { return false; }
    }
}
