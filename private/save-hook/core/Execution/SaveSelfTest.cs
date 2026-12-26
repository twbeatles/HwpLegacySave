using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HwpSaveHook.Launcher.Inspection;

namespace HwpSaveHook.Launcher.Execution;

/// <summary>저장 자가 진단의 판정.</summary>
public enum SelfTestVerdict
{
    /// <summary>
    /// 이번 실행에서 HWP 저장 고정이 실행됐고(ReJIT 적용 기록 compiled), 결과가 HWP 형식이며 HWPX 파일도 생기지 않았다.
    /// compiled는 대상 메서드가 처음 불릴 때 한 번 기록되므로 저장 시각과 직접 대조하지는 않는다.
    /// </summary>
    Passed,

    /// <summary>문서가 저장되지 않았다(내용·시각 변화 없음).</summary>
    NotSaved,

    /// <summary>저장 결과가 HWPX이거나 같은 폴더에 새 .hwpx 파일이 생겼다.</summary>
    ConvertedToHwpx,

    /// <summary>프로파일러가 HWPX 변환 안내 실행을 감지했다.</summary>
    ConversionObserved,

    /// <summary>HWP 저장 고정을 적용하지 못했다(실행 계획이 후킹이 아니거나 ReJIT 실패).</summary>
    NotHooked,

    /// <summary>결과를 판정할 수 없다(문서가 사라졌거나 형식을 읽지 못함).</summary>
    Unknown,

    /// <summary>
    /// HWP로 저장됐지만 이번 실행에서 HWP 저장 고정이 실행된 기록이 없다.
    /// 한글 2024 13.0.0.4288에서는 모든 저장이 ConvertToHwpxPath를 거치므로, 저장했는데 적용 기록이 없으면
    /// 확인된 경로 밖에서 저장했다는 뜻일 수 있다. 통과로 보지 않는다.
    /// </summary>
    HookNotReached,
}

/// <summary>자가 진단 전 상태. 같은 폴더의 기존 .hwpx는 새로 생긴 것과 구분하려고 기억한다.</summary>
public sealed record SelfTestSnapshot(string CopyPath, DateTime LastWriteUtc, long Length, IReadOnlyCollection<string> ExistingHwpx)
{
    internal string? PreparedCopyPath { get; init; }
}

/// <summary>자가 진단 결과. ExitCode는 CLI 종료 코드와 같다.</summary>
public sealed record SelfTestOutcome(SelfTestVerdict Verdict, string Message, string? EvidencePath)
{
    public int ExitCode => Verdict switch
    {
        SelfTestVerdict.Passed => 0,
        SelfTestVerdict.NotSaved => 3,
        SelfTestVerdict.ConvertedToHwpx or SelfTestVerdict.ConversionObserved => 4,
        _ => 5,
    };

    public bool Passed => Verdict == SelfTestVerdict.Passed;
}

/// <summary>
/// 한컴 업데이트 직후 "정말 HWP로 저장되는지"를 반자동으로 확인한다.
/// 사용자가 고른 .hwp를 작업 폴더에 복사해 HWP 저장 고정으로 열고, 사용자가 저장(Ctrl+S)하고 닫으면
/// 복사본의 형식과 새 .hwpx 생성 여부, 프로파일러의 변환 감지 기록으로 판정한다. 원본 문서는 건드리지 않는다.
/// </summary>
public static class SaveSelfTest
{
    public const string CopyFileName = "save-self-test.hwp";
    private const string ConvertedCopyFileName = "save-self-test.hwpx";
    private const string BackupCopyFileName = "save-self-test.bak";
    private const string LockCopyFileName = "~$save-self-test.hwp";
    private const string LegacyFolderFormat = "yyyyMMdd-HHmmss-fff";

    public static string DefaultRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HwpSaveHook", "self-test");

    /// <summary>
    /// 사본 보관 기간. 실패 판정의 사본은 확인용으로 남기되, 이보다 오래된 작업 폴더는 다음 진단을 준비할 때 지운다.
    /// 사용자 문서의 사본이므로 무기한 쌓아 두지 않는다.
    /// </summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(14);

    /// <summary>
    /// 사본을 만들기 전에 진단을 시작할 수 있는지 확인한다. 후킹할 수 없는 빌드면 그 판정을 돌려주고,
    /// 한글이 이미 실행 중이면 <see cref="HangulAlreadyRunningException"/>을 던진다. 시작할 수 있으면 null.
    /// </summary>
    public static SelfTestOutcome? CheckCanStart(LaunchPlan plan, Func<bool>? isHangulRunning = null)
    {
        if (!plan.Hooked) return NotHookedOutcome(plan);
        if ((isHangulRunning ?? SaveHookLauncher.IsHangulRunningInSession)())
        {
            throw new HangulAlreadyRunningException("한글이 이미 실행 중이라 자가 진단을 시작하지 않았습니다. 한글을 모두 닫은 뒤 다시 시도하세요.");
        }
        return null;
    }

    private static SelfTestOutcome NotHookedOutcome(LaunchPlan plan) =>
        new(SelfTestVerdict.NotHooked,
            "선택한 한글에는 HWP 저장 고정을 적용할 수 없어 자가 진단을 하지 않았습니다. " + SaveHookLauncher.DescribePlan(plan), null);

    /// <summary>원본 .hwp를 새 작업 폴더에 복사하고 비교 기준을 기록한다. 보관 기간이 지난 작업 폴더는 먼저 지운다.</summary>
    /// <exception cref="InvalidDataException">원본이 HWP 문서가 아니면.</exception>
    public static SelfTestSnapshot Prepare(string sourceHwp, string? root = null)
    {
        if (!File.Exists(sourceHwp)) throw new FileNotFoundException("자가 진단에 쓸 문서를 찾을 수 없습니다.", sourceHwp);
        SavedFileCheck check = SavedFileInspector.Inspect(sourceHwp);
        if (check.Kind != SavedFileKind.HwpCandidate)
        {
            throw new InvalidDataException("자가 진단에는 HWP 형식으로 저장된 .hwp 문서가 필요합니다. " + check.Note);
        }

        string workRoot = Path.GetFullPath(root ?? DefaultRoot);
        Prune(workRoot, Retention, DateTime.UtcNow, Path.GetDirectoryName(Path.GetFullPath(sourceHwp)));
        string folder = Path.Combine(workRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string copy = Path.Combine(folder, CopyFileName);
        try
        {
            File.Copy(sourceHwp, copy, overwrite: false);
            // 원본이 읽기 전용(ReadOnly)이면 Windows File.Copy가 사본에도 속성을 복사해 타임스탬프 변경·저장·삭제가 모두 막힌다.
            ClearReadOnly(copy);
            // 복사본의 수정 시각을 과거로 돌려, 같은 초 안에 저장해도 변화를 알아볼 수 있게 한다.
            File.SetLastWriteTimeUtc(copy, DateTime.UtcNow.AddMinutes(-1));
            return Capture(copy) with { PreparedCopyPath = copy };
        }
        catch
        {
            TryCleanupFailedPrepare(folder, copy);
            throw;
        }
    }

    /// <summary>
    /// 한글이 강제로 HWPX로 바꾸는 조건. 한글 2024 13.0.0.4288의 ConvertToHwpxPath를 정적 분석한 결과다:
    /// 교육·공공기관용 에디션이고, 로컬 파일이며, 확장자가 .hwp이고, 형식이 HWP 3.0이 아닐 때만 바꾼다.
    /// 에디션은 한글 내부(네이티브 코드)에서 정해져 런처가 미리 알 수 없으므로 결과에 함께 알린다.
    /// </summary>
    internal const string EditionNote =
        "참고: 강제 HWPX 변환은 교육·공공기관용 한글에서만 일어나므로, 일반 에디션에서는 고정이 없어도 HWP로 저장됩니다.";

    /// <summary>현재 상태를 비교 기준으로 기록한다.</summary>
    public static SelfTestSnapshot Capture(string copyPath)
    {
        var info = new FileInfo(copyPath);
        return new SelfTestSnapshot(copyPath, info.LastWriteTimeUtc, info.Length, ListHwpx(Path.GetDirectoryName(copyPath)!));
    }

    /// <summary>한글을 닫은 뒤의 상태로 판정한다. status는 그 실행의 ReJIT 기록 판정이다.</summary>
    public static SelfTestOutcome Evaluate(SelfTestSnapshot before, RejitStatus status)
    {
        if (status == RejitStatus.ConversionObserved)
        {
            return new(SelfTestVerdict.ConversionObserved,
                "HWP 저장 고정을 적용했는데도 한글이 HWPX 변환을 실행했습니다. 한컴 업데이트로 다른 저장 경로가 생긴 것으로 보입니다. " +
                "이 빌드는 실험 적용을 끄고 사용하세요.", null);
        }

        string folder = Path.GetDirectoryName(before.CopyPath)!;
        string? created = ListHwpx(folder).FirstOrDefault(path =>
            !before.ExistingHwpx.Contains(path, StringComparer.OrdinalIgnoreCase));
        if (created is not null)
        {
            return new(SelfTestVerdict.ConvertedToHwpx,
                $"저장하자 HWPX 파일이 새로 생겼습니다({Path.GetFileName(created)}). 이 빌드에서는 HWP 저장 고정이 통하지 않습니다.",
                created);
        }

        var info = new FileInfo(before.CopyPath);
        if (!info.Exists)
        {
            return new(SelfTestVerdict.Unknown, "자가 진단 문서가 사라졌습니다. 다른 이름이나 위치로 저장했는지 확인해 주세요.", null);
        }
        if (info.LastWriteTimeUtc == before.LastWriteUtc && info.Length == before.Length)
        {
            return new(SelfTestVerdict.NotSaved,
                "문서가 저장되지 않았습니다. 한글에서 내용을 조금 고친 뒤 [저장](Ctrl+S)하고 한글을 닫아 주세요.", before.CopyPath);
        }

        SavedFileCheck check = SavedFileInspector.Inspect(before.CopyPath);
        if (check.Kind == SavedFileKind.HwpxCandidate)
        {
            return new(SelfTestVerdict.ConvertedToHwpx,
                "확장자는 .hwp이지만 HWPX 형식으로 저장됐습니다. 이 빌드에서는 HWP 저장 고정이 통하지 않습니다.", before.CopyPath);
        }
        if (check.Kind != SavedFileKind.HwpCandidate)
        {
            return new(SelfTestVerdict.Unknown, "저장한 문서의 형식을 판정하지 못했습니다. " + check.Note, before.CopyPath);
        }
        if (status == RejitStatus.Failed)
        {
            return new(SelfTestVerdict.NotHooked,
                "HWP로 저장됐지만 HWP 저장 고정은 적용하지 못했습니다(ReJIT 실패). " + EditionNote + " 실행 로그를 확인해 주세요.",
                before.CopyPath);
        }
        if (status != RejitStatus.Applied)
        {
            return new(SelfTestVerdict.HookNotReached,
                "HWP로 저장됐지만 이번 실행에서 HWP 저장 고정이 실행된 기록이 없습니다. " +
                "한컴 업데이트로 저장 경로가 바뀌어 확인된 경로를 거치지 않았을 수 있습니다. " +
                "이 빌드는 실험 적용을 끄고 실행 로그를 확인해 주세요.",
                before.CopyPath);
        }
        return new(SelfTestVerdict.Passed,
            "통과: 이번 실행에서 HWP 저장 고정이 실행됐고, 문서가 HWP 형식으로 저장됐습니다. " + EditionNote,
            before.CopyPath);
    }

    /// <summary>
    /// 복사본을 HWP 저장 고정으로 열고, 사용자가 저장하고 한글을 닫을 때까지 기다린 뒤 판정한다.
    /// 한글이 이미 실행 중이면 문서가 기존 창으로 넘어가 검사가 무의미하므로 HangulAlreadyRunningException을 던진다.
    /// 한글을 띄우지 못했거나 통과하면 사본 작업 폴더를 지운다. 실패 판정은 확인용으로 사본을 남긴다(<see cref="Retention"/> 뒤 정리).
    /// 호출자는 사본을 만들기 전에 <see cref="CheckCanStart"/>로 먼저 확인한다.
    /// </summary>
    /// <param name="installDirectory">런처 설치 폴더. 주면 업데이트 교체와 겹치지 않게 실행 파일 사용을 표시한다.</param>
    public static Task<SelfTestOutcome> RunAsync(LaunchPlan plan, SelfTestSnapshot snapshot,
        string? installDirectory = null, CancellationToken cancellationToken = default) =>
        RunAsync(plan, snapshot, installDirectory, isolateConsole: false, cancellationToken);

    internal static async Task<SelfTestOutcome> RunAsync(LaunchPlan plan, SelfTestSnapshot snapshot,
        string? installDirectory, bool isolateConsole, CancellationToken cancellationToken = default,
        Func<string>? newLogPath = null, Func<Process>? launch = null)
    {
        if (!plan.Hooked)
        {
            Discard(snapshot);
            return NotHookedOutcome(plan);
        }

        string? log = null;
        Process started;
        try
        {
            log = (newLogPath ?? RejitLog.NewPath)();
            Process Start() => launch is null
                ? SaveHookLauncher.Launch(plan, [snapshot.CopyPath], log, isolateConsole)
                : launch();
            started = await Task.Run(() => installDirectory is null
                ? Start()
                : Update.UpdateTransaction.UseRuntimeFiles(installDirectory, Start), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            // 한글이 사본을 열지 않았다(실행 중 거부·시작 실패·취소). 남길 이유가 없다.
            Discard(snapshot);
            if (log is not null) RejitLog.TryDelete(log);
            if (error is System.ComponentModel.Win32Exception)
                throw new IOException($"한글을 시작하지 못했습니다. {error.Message}", error);
            throw;
        }
        using Process process = started;
        int processId = process.Id;
        // 변환 감지는 한글이 끝날 때까지 지켜본다. 감지되면 곧바로 판정한다(한글 안에도 경고 창이 뜬다).
        bool converted = await RejitLog.WaitForConversionAsync(process, log, plan.TargetToken, cancellationToken)
            .ConfigureAwait(false);
        RejitStatus status = converted
            ? RejitStatus.ConversionObserved
            : ReadFinalStatus(log, processId, plan.TargetToken);
        SelfTestOutcome outcome = Evaluate(snapshot, status);
        if (!outcome.Passed) return outcome;
        RejitLog.TryDelete(log);
        // 통과했으면 사본은 더 볼 필요가 없다. 지우지 못하면(한글이 아직 잡고 있음 등) 보관 기간 뒤에 정리된다.
        return Discard(snapshot) ? outcome with { EvidencePath = null } : outcome;
    }

    /// <summary>
    /// 자가 진단 작업 폴더(사본이 든 폴더)를 지운다. <see cref="Prepare"/>가 만든 사본이 아니면 건드리지 않는다.
    /// 지웠거나 이미 없으면 true.
    /// </summary>
    public static bool Discard(SelfTestSnapshot snapshot)
    {
        if (snapshot.PreparedCopyPath != snapshot.CopyPath) return false;
        string folder = Path.GetDirectoryName(snapshot.CopyPath)!;
        try
        {
            if (!Directory.Exists(folder)) return true;
            string[]? files = GetDiagnosticFiles(folder);
            if (files is null) return false;
            DeleteDiagnosticFiles(folder, files);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>
    /// 보관 기간이 지난 작업 폴더를 지운다. 폴더 안 가장 최근 파일 수정 시각으로 판단하고, 지우지 못한 폴더는 건너뛴다.
    /// 진단 산출물만 든 작업 폴더를 정리하며, 이번 진단에 고른 원본의 폴더는 건너뛴다.
    /// </summary>
    internal static int Prune(string root, TimeSpan retention, DateTime utcNow, string? sourceFolder = null)
    {
        int deleted = 0;
        try
        {
            if (!Directory.Exists(root)) return 0;
            foreach (string folder in Directory.GetDirectories(root))
            {
                try
                {
                    if (string.Equals(folder, sourceFolder, StringComparison.OrdinalIgnoreCase)) continue;
                    string name = Path.GetFileName(folder);
                    if (!Guid.TryParseExact(name, "N", out _) &&
                        !DateTime.TryParseExact(name, LegacyFolderFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    {
                        continue;
                    }
                    string[]? files = GetDiagnosticFiles(folder);
                    if (files is null || files.Length == 0) continue;
                    DateTime newest = Directory.GetLastWriteTimeUtc(folder);
                    foreach (string file in files)
                    {
                        DateTime written = File.GetLastWriteTimeUtc(file);
                        if (written > newest) newest = written;
                    }
                    if (utcNow - newest < retention) continue;
                    DeleteDiagnosticFiles(folder, files);
                    deleted++;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return deleted;
    }

    private static string[]? GetDiagnosticFiles(string folder)
    {
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return null;
        string[] entries = Directory.GetFileSystemEntries(folder);
        foreach (string entry in entries)
        {
            string name = Path.GetFileName(entry);
            if ((!string.Equals(name, CopyFileName, StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(name, ConvertedCopyFileName, StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(name, BackupCopyFileName, StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(name, LockCopyFileName, StringComparison.OrdinalIgnoreCase)) ||
                (File.GetAttributes(entry) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                return null;
            }
        }
        return entries;
    }

    private static void DeleteDiagnosticFiles(string folder, string[] files)
    {
        foreach (string file in files)
        {
            ClearReadOnly(file);
            File.Delete(file);
        }
        Directory.Delete(folder);
    }

    private static void ClearReadOnly(string path)
    {
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }
    }

    private static void TryCleanupFailedPrepare(string folder, string copy)
    {
        try
        {
            if (File.Exists(copy))
            {
                ClearReadOnly(copy);
                File.Delete(copy);
            }
            if (Directory.Exists(folder)) Directory.Delete(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    private static RejitStatus ReadFinalStatus(string log, int processId, int targetToken)
    {
        try { return RejitLog.ReadStatus(RejitLog.ReadLines(log), processId, targetToken); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return RejitStatus.NotObserved; }
    }

    private static IReadOnlyCollection<string> ListHwpx(string folder) =>
        Directory.Exists(folder) ? Directory.GetFiles(folder, "*.hwpx") : [];
}
