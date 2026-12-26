using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HwpSaveHook.Launcher;
using HwpSaveHook.Launcher.Discovery;
using HwpSaveHook.Launcher.Execution;
using HwpSaveHook.Launcher.Inspection;
using HwpSaveHook.Launcher.Platform;
using HwpSaveHook.Launcher.Update;

namespace HwpSaveHook.Launcher.Tests;

/// <summary>CLI 진단·업데이트 키 생성과 서명 (원본 Program.cs 432-594에서 분리).</summary>
internal static class CliTests
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string link, string existing, IntPtr security);

    public static async Task RunAsync(TestHarness h, string dotnet, string cli)
    {
            async Task<(int Code, string Output, string Error)> RunCliEnv(IDictionary<string, string?>? env, params string[] arguments)
            {
                var start = new ProcessStartInfo(dotnet)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                };
                if (env is not null)
                {
                    foreach ((string key, string? value) in env)
                    {
                        if (value is null) start.Environment.Remove(key);
                        else start.Environment[key] = value;
                    }
                }
                foreach (string arg in new[] { cli }.Concat(arguments)) start.ArgumentList.Add(arg);
                using Process child = Process.Start(start)!;
                Task<string> output = child.StandardOutput.ReadToEndAsync();
                Task<string> error = child.StandardError.ReadToEndAsync();
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                try { await child.WaitForExitAsync(deadline.Token); }
                catch (OperationCanceledException)
                {
                    if (!child.HasExited) child.Kill(entireProcessTree: true);
                    throw;
                }
                return (child.ExitCode, await output, await error);
            }

            Task<(int Code, string Output, string Error)> RunCli(params string[] arguments) =>
                RunCliEnv(null, arguments);

            Task<(int Code, string Output, string Error)> RunPlan(params string[] arguments) =>
                RunCli(new[] { "plan" }.Concat(arguments).ToArray());

            foreach (string[] input in new[] { new[] { "--profiler", "" }, new[] { "--profiler", " " },
                         new[] { "--profiler" }, new[] { "--profiler", "--force-no-hook" } })
            {
                var invalid = await RunPlan(input);
                h.Check($"CLI: rejects missing value ({string.Join(",", input)})",
                    invalid.Code == 2 && invalid.Error.Contains("Missing value") && !invalid.Error.Contains("Unhandled exception"));
            }
            var unexpectedListOption = await RunCli("list", "--hwp", "Hwp.exe");
            h.Check("CLI: list rejects options before discovery",
                unexpectedListOption.Code == 2 && unexpectedListOption.Error.Contains("Usage: hwp-save-hook list"));
            var unexpectedInspectOption = await RunCli("inspect", "--profiler", "ignored.dll");
            h.Check("CLI: inspect rejects options it cannot use",
                unexpectedInspectOption.Code == 2 && unexpectedInspectOption.Error.Contains("Usage: hwp-save-hook inspect"));
            var invalidHash = await RunPlan("--expected-sha256", "abc");
            h.Check("CLI: rejects invalid SHA-256", invalidHash.Code == 2);
            string dir = h.NewTempDir();
            try
            {
                string executable = Path.Combine(dir, "Hwp.exe");
                File.Copy(Environment.ProcessPath!, executable);
                var missing = await RunPlan("--hwp", executable, "--profiler", Path.Combine(dir, "missing.dll"));
                h.Check("CLI: well-formed missing DLL has a structured plan",
                    missing.Code == 0 && missing.Output.Contains("profiler-missing"));

                string other = Path.Combine(dir, "다른 설치", "Hwp.exe");
                Directory.CreateDirectory(Path.GetDirectoryName(other)!);
                File.Copy(Environment.ProcessPath!, other);
                var ambiguous = await RunCli("inspect", "--hwp", dir);
                h.Check("CLI: an ambiguous folder requires a specific executable",
                    ambiguous.Code == 2 && !ambiguous.Error.Contains("Unhandled exception"));

                string fakeHwpx = Path.Combine(dir, "invalid.hwpx");
                string rejected = Path.Combine(dir, "rejected.hwp");
                File.WriteAllText(fakeHwpx, "not a ZIP package");
                var workspace = new Dictionary<string, string?> { ["HWPSAVEHOOK_EXPORT_WORKSPACE"] = dir };
                if (SaveHookLauncher.IsHangulRunningInSession())
                {
                    h.Skip("CLI launch: harmless process fixture (genuine Hangul running)");
                }
                else
                {
                    string stub = Path.Combine(dir, "launch stub", "Hwp.exe");
                    Directory.CreateDirectory(Path.GetDirectoryName(stub)!);
                    // The native shell on ARM64 is outside the launcher's x86/x64 discovery boundary.
                    string shellDirectory = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
                    File.Copy(Path.Combine(shellDirectory, "cmd.exe"), stub);
                    var exited = await RunCli("launch", "--hwp", stub, "--force-no-hook", "--", "/d", "/c", "exit", "7");
                    h.Check("CLI: early exit reports the child process code",
                        exited.Code == 5 && exited.Output.Contains("\"status\": \"process-exited\"") &&
                        exited.Output.Contains("\"processExitCode\": 7"));
                }

                var badExport = await RunCliEnv(workspace, "export-hwp", fakeHwpx, rejected);
                h.Check("CLI export: worker accepts a shared isolated workspace and checks the source",
                    Directory.Exists(Path.Combine(dir, "exports")) && badExport.Error.Contains("HWPX") &&
                    !badExport.Error.Contains("도우미가 결과 없이 종료"));
                var relativeWorkspace = new Dictionary<string, string?> { ["HWPSAVEHOOK_EXPORT_WORKSPACE"] = "relative" };
                h.Check("CLI export: rejects a relative workspace before launching the worker",
                    (await RunCliEnv(relativeWorkspace, "export-hwp", fakeHwpx, rejected)) is { Code: 1 } rejectedWorkspace &&
                    rejectedWorkspace.Error.Contains("absolute path"));
                h.Check("CLI: invalid HWPX fails without creating an output file",
                    badExport.Code == 1 && !File.Exists(rejected) && !badExport.Error.Contains("Unhandled exception"));
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
            }

            // --- 업데이터: 키 생성과 서명 (릴리스 파이프라인 경로, 기존 무커버리지) ---
            string keyEnv = "HWP_SAVEHOOK_TEST_" + Guid.NewGuid().ToString("N");
            string keyDir = h.NewTempDir();
            try
            {
                string keyFile = Path.Combine(keyDir, "test-private-key.txt");
                var unknown = await RunCli("update-keygen", "--private-key-out", keyFile, "--typo", "ignored");
                h.Check("update-keygen: unknown options prevent key creation",
                    unknown.Code == 2 && unknown.Error.Contains("Unknown option") && !File.Exists(keyFile));
                var duplicate = await RunCli("update-keygen", "--private-key-out", keyFile, "--private-key-out", keyFile);
                h.Check("update-keygen: duplicate options prevent key creation",
                    duplicate.Code == 2 && duplicate.Error.Contains("Duplicate option") && !File.Exists(keyFile));
                var missingValue = await RunCli("update-sign", "--private-key-env", "--version", "9.0.0");
                h.Check("update-sign: another option cannot become the key environment variable name",
                    missingValue.Code == 2 && missingValue.Error.Contains("Missing value for --private-key-env"));
                var keygen = await RunCli("update-keygen", "--private-key-out", keyFile);
                h.Check("update-keygen: creates a new key file",
                    keygen.Code == 0 && File.Exists(keyFile) && keygen.Output.Trim().Length == 88);
                var keygenAgain = await RunCli("update-keygen", "--private-key-out", keyFile);
                h.Check("update-keygen: refuses to overwrite an existing key", keygenAgain.Code == 2);
                string sharedKey = Path.Combine(keyDir, "concurrent-key.txt");
                var concurrent = await Task.WhenAll(RunCli("update-keygen", "--private-key-out", sharedKey),
                    RunCli("update-keygen", "--private-key-out", sharedKey));
                using (ECDsa persisted = ECDsa.Create())
                {
                    persisted.ImportPkcs8PrivateKey(Convert.FromBase64String(File.ReadAllText(sharedKey)), out _);
                    ECParameters publicKey = persisted.ExportParameters(false);
                    string actual = Convert.ToBase64String([.. publicKey.Q.X!, .. publicKey.Q.Y!]);
                    h.Check("update-keygen: concurrent calls have one exclusive writer",
                        concurrent.Count(result => result.Code == 0 && result.Output.Trim() == actual) == 1 &&
                        concurrent.Count(result => result.Code == 2) == 1);
                }
                bool usableKey = false;
                try
                {
                    using ECDsa probe = ECDsa.Create();
                    probe.ImportPkcs8PrivateKey(Convert.FromBase64String(File.ReadAllText(keyFile).Trim()), out _);
                    usableKey = true;
                }
                catch { }
                h.Check("update-keygen: the file is a usable PKCS#8 key", usableKey);

                string artifact = Path.Combine(keyDir, "package.zip");
                File.WriteAllBytes(artifact, [0x50, 0x4B, 0x03, 0x04, 0x00]);
                string manifest = Path.Combine(keyDir, "latest.json");
                var key = new Dictionary<string, string?> { [keyEnv] = File.ReadAllText(keyFile).Trim() };
                var signed = await RunCliEnv(key, "update-sign", "--version", "9.0.0", "--artifact", artifact,
                    "--url", "https://example.invalid/a.zip", "--out", manifest,
                    "--private-key-env", keyEnv, "--expires-in-days", "30");
                h.Check("update-sign: signs an artifact manifest",
                    signed.Code == 0 && File.Exists(manifest));
                h.Check("update-sign: the manifest verifies against the keygen key",
                    UpdateManifestVerifier.Verify(File.ReadAllText(manifest), keygen.Output.Trim(), new Version(1, 0, 0)) is not null);
                h.Check("update-verify: the release gate accepts the matching signature and ZIP",
                    h.Try(() => UpdateInstaller.VerifyRelease(manifest, artifact, new Version(9, 0, 0), keygen.Output.Trim())));
                h.Check("update-verify: the release gate rejects a different version",
                    !h.Try(() => UpdateInstaller.VerifyRelease(manifest, artifact, new Version(9, 0, 1), keygen.Output.Trim())));
                var mismatchedProductKey = await RunCli("update-verify", "--version", "9.0.0", "--artifact", artifact,
                    "--manifest", manifest);
                h.Check("update-verify: the CLI uses the embedded product key", mismatchedProductKey.Code == 2);
                string changedArchive = Path.Combine(keyDir, "changed.zip");
                File.WriteAllBytes(changedArchive, [0x50, 0x4B, 0x03, 0x04, 0xFF]);
                h.Check("update-verify: the release gate rejects a changed ZIP of equal length",
                    !h.Try(() => UpdateInstaller.VerifyRelease(manifest, changedArchive, new Version(9, 0, 0), keygen.Output.Trim())));

                var missingKey = await RunCli("update-sign", "--version", "9.0.0", "--artifact", artifact,
                    "--url", "https://example.invalid/a.zip", "--out", manifest + ".2",
                    "--private-key-env", keyEnv);
                h.Check("update-sign: missing key is rejected", missingKey.Code == 2);

                // 서명된 검증 빌드 목록: 같은 키 형식으로 서명하고, CLI 검증은 제품 공개키를 쓴다.
                string buildSource = Path.Combine(keyDir, "verified-builds.txt");
                File.WriteAllText(buildSource, "# test\n" + new string('A', 64) +
                    "|e2943e61-628f-44f5-ba85-699e36a2a293|0x0600008D|한글 테스트|13.0.0.9999\n");
                string buildCatalog = Path.Combine(keyDir, "verified-builds.json");
                var buildsSigned = await RunCliEnv(key, "builds-sign", "--source", buildSource, "--out", buildCatalog,
                    "--private-key-env", keyEnv, "--expires-in-days", "30");
                h.Check("builds-sign: signs the verified build list with the keygen key",
                    buildsSigned.Code == 0 &&
                    SignedBuildCatalog.Verify(File.ReadAllText(buildCatalog), keygen.Output.Trim()).Builds.Count == 1);
                var buildsProductKey = await RunCli("builds-verify", "--catalog", buildCatalog);
                h.Check("builds-verify: the CLI uses the embedded product key", buildsProductKey.Code == 2);
                File.WriteAllText(buildSource, "not|a|valid|entry\n");
                var badSource = await RunCliEnv(key, "builds-sign", "--source", buildSource, "--out", buildCatalog + ".2",
                    "--private-key-env", keyEnv);
                h.Check("builds-sign: a malformed source is refused without output",
                    badSource.Code == 2 && !File.Exists(buildCatalog + ".2"));
                var buildsUnknown = await RunCli("builds-verify", "--manifest", buildCatalog);
                h.Check("builds-verify: unknown options are refused", buildsUnknown.Code == 2);
                var httpUrl = await RunCliEnv(key, "update-sign", "--version", "9.0.0", "--artifact", artifact,
                    "--url", "http://example.invalid/a.zip", "--out", manifest + ".3",
                    "--private-key-env", keyEnv);
                h.Check("update-sign: non-HTTPS artifact URL is rejected", httpUrl.Code == 2);
                var badVersion = await RunCliEnv(key, "update-sign", "--version", "nine", "--artifact", artifact,
                    "--url", "https://example.invalid/a.zip", "--out", manifest + ".4",
                    "--private-key-env", keyEnv);
                h.Check("update-sign: bad version is rejected", badVersion.Code == 2);
                var badUrl = await RunCli("update-sign", "--version", "9.0.0", "--artifact", artifact,
                    "--url", "https://", "--out", manifest + ".5", "--private-key-env", keyEnv);
                h.Check("update-sign: malformed HTTPS URL is rejected before reading a key",
                    badUrl.Code == 2 && !badUrl.Error.Contains(keyEnv) && !File.Exists(manifest + ".5"));
                foreach (long size in new[] { 0L, UpdateManifestVerifier.MaxArtifactBytes + 1 })
                {
                    string invalidArchive = Path.Combine(keyDir, $"invalid-{size}.zip");
                    string rejectedManifest = manifest + $".{size}";
                    using (var invalid = File.Create(invalidArchive)) invalid.SetLength(size);
                    var rejected = await RunCli("update-sign", "--version", "9.0.0", "--artifact", invalidArchive,
                        "--url", "https://example.invalid/a.zip", "--out", rejectedManifest, "--private-key-env", keyEnv);
                    h.Check($"update-sign: rejects invalid ZIP length {size} before reading a key",
                        rejected.Code == 2 && !rejected.Error.Contains(keyEnv) && !File.Exists(rejectedManifest));
                }
            }
            finally
            {
                try { Directory.Delete(keyDir, recursive: true); } catch { /* best effort */ }
            }

            // GUI 스위치·버튼과 같은 설정을 CLI에서도 다룬다(docs/UX-REVIEW.md 2.4). 사용자 설정을 건드리지 않게 임시 폴더를 쓴다.
            string settingsDir = h.NewTempDir();
            try
            {
                var settingsEnv = new Dictionary<string, string?> { ["HWPSAVEHOOK_SETTINGS_DIR"] = settingsDir };
                var modeOff = await RunCliEnv(settingsEnv, "mode", "off");
                h.Check("CLI settings: mode off writes the same file the GUI switch reads",
                    modeOff.Code == 0 && !SaveHookSettings.ReadHookEnabled(settingsDir) && modeOff.Output.Contains("\"mode\": \"off\""));
                var modeOn = await RunCliEnv(settingsEnv, "mode", "on");
                h.Check("CLI settings: mode on", modeOn.Code == 0 && SaveHookSettings.ReadHookEnabled(settingsDir));
                var compatOn = await RunCliEnv(settingsEnv, "compatible", "on");
                h.Check("CLI settings: compatible on", compatOn.Code == 0 && SaveHookSettings.ReadCompatibleEnabled(settingsDir));
                var badMode = await RunCliEnv(settingsEnv, "mode", "yes");
                h.Check("CLI settings: mode rejects values other than on/off", badMode.Code == 2);
                var relative = await RunCliEnv(new Dictionary<string, string?> { ["HWPSAVEHOOK_SETTINGS_DIR"] = "relative" }, "mode", "on");
                h.Check("CLI settings: relative settings folder is rejected", relative.Code == 2);

                string fakeLauncher = Path.Combine(settingsDir, "HwpSaveHook.exe");
                File.WriteAllBytes(fakeLauncher, [0x4D, 0x5A]);
                var status = await RunCliEnv(settingsEnv, "status", "--launcher", fakeLauncher);
                h.Check("CLI status: reports saved mode, compatible flag and integration state as JSON",
                    status.Code == 0 && status.Output.Contains("\"mode\": \"on\"") &&
                    status.Output.Contains("\"compatible\": \"on\"") && status.Output.Contains("\"association\"") &&
                    status.Output.Contains("\"shortcut\"") && status.Output.Contains("\"launcherExists\": true"));
                var statusBadOption = await RunCliEnv(settingsEnv, "status", "--hwp", "x");
                h.Check("CLI status: unknown option is rejected", statusBadOption.Code == 2);

                // 빌드별 승인(GUI [이 빌드에 실험 적용])도 같은 설정 파일을 쓴다.
                string approvedSha = new('d', 64);
                var approve = await RunCliEnv(settingsEnv, "approve-build", approvedSha);
                var approvedStatus = await RunCliEnv(settingsEnv, "status", "--launcher", fakeLauncher);
                h.Check("CLI approve-build: stores the hash the GUI reads and status lists it",
                    approve.Code == 0 && approve.Output.Contains("\"status\": \"approved\"") &&
                    SaveHookSettings.IsBuildApproved(approvedSha, settingsDir) &&
                    approvedStatus.Output.Contains(approvedSha.ToUpperInvariant()));
                string hashed = Path.Combine(settingsDir, "Hwp.exe");
                File.WriteAllBytes(hashed, [1, 2, 3]);
                var approveByPath = await RunCliEnv(settingsEnv, "approve-build", "--hwp", hashed);
                h.Check("CLI approve-build: --hwp approves the file's SHA-256",
                    approveByPath.Code == 0 && SaveHookSettings.IsBuildApproved(SaveHookLauncher.TryHashFile(hashed), settingsDir));
                SaveHookSettings.WriteNormalModeDecision(approvedSha, "try-build", DateTime.UtcNow, settingsDir);
                using (File.Open(SaveHookSettings.GetApprovedBuildsFilePath(settingsDir), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var locked = await RunCliEnv(settingsEnv, "revoke-build", approvedSha);
                    h.Check("CLI revoke-build: inaccessible list is not an empty list",
                        locked.Code == 5 && locked.Output.Contains("\"failed\""));
                }
                using (File.OpenRead(SaveHookSettings.GetNormalModeDecisionFilePath(settingsDir)))
                {
                    var locked = await RunCliEnv(settingsEnv, "revoke-build", approvedSha);
                    h.Check("CLI revoke-build: cannot claim success with a locked decision",
                        locked.Code == 5 && SaveHookSettings.IsBuildApproved(approvedSha, settingsDir));
                }
                var revoke = await RunCliEnv(settingsEnv, "revoke-build", approvedSha);
                h.Check("CLI revoke-build: retry clears the cached decision",
                    SaveHookSettings.ReadNormalModeDecision(settingsDir) is null);
                var revokeAgain = await RunCliEnv(settingsEnv, "revoke-build", approvedSha);
                h.Check("CLI revoke-build: removes the approval and reports a second revoke as not approved",
                    revoke.Code == 0 && revoke.Output.Contains("\"revoked\"") && revokeAgain.Output.Contains("\"not-approved\"") &&
                    !SaveHookSettings.IsBuildApproved(approvedSha, settingsDir));
                var badApprove = await RunCliEnv(settingsEnv, "approve-build", "xyz");
                h.Check("CLI approve-build: a non-hash argument is a usage error", badApprove.Code == 2);
                var selfTestUsage = await RunCliEnv(settingsEnv, "self-test", "--hwp", hashed);
                h.Check("CLI self-test: --file is required", selfTestUsage.Code == 2);
                string selfTestWork = Path.Combine(settingsDir, "self-test-work");
                string dummyProfiler = Path.Combine(settingsDir, "dummy-profiler.dll");
                string selfTestHwp = Path.Combine(settingsDir, "self-test-bin", "Hwp.exe");
                Directory.CreateDirectory(Path.GetDirectoryName(selfTestHwp)!);
                File.Copy(Environment.ProcessPath!, selfTestHwp);
                File.WriteAllBytes(dummyProfiler, [0x4D, 0x5A]);
                var selfTestNotHooked = await RunCliEnv(settingsEnv, "self-test", "--file", hashed, "--hwp", selfTestHwp,
                    "--profiler", dummyProfiler, "--work-dir", selfTestWork);
                h.Check("CLI self-test: accepts --profiler and refuses unhookable build before copying document",
                    selfTestNotHooked.Code == 5 && selfTestNotHooked.Output.Contains("\"status\": \"not-hooked\"") &&
                    !selfTestNotHooked.Output.Contains("profiler-missing") && !Directory.Exists(selfTestWork));
                var badSelfTestProfiler = await RunCliEnv(settingsEnv, "self-test", "--file", hashed, "--profiler");
                h.Check("CLI self-test: rejects missing value for --profiler", badSelfTestProfiler.Code == 2);

                // ISSUE-005 회귀: self-test는 --hwp 생략 시 저장된 수동 경로를 우선 사용하고, 누락 시 fail-closed(5)로 실패한다.
                SaveHookSettings.WriteSelectedPath(selfTestHwp, settingsDir);
                var selfTestUsesConfigured = await RunCliEnv(settingsEnv, "self-test", "--file", hashed,
                    "--profiler", dummyProfiler, "--work-dir", selfTestWork);
                h.Check("CLI self-test: uses saved manual hwp path when --hwp is omitted",
                    selfTestUsesConfigured.Code == 5 && selfTestUsesConfigured.Output.Contains("\"status\": \"not-hooked\"") &&
                    selfTestUsesConfigured.Output.Contains("self-test-bin"));
                string missingConfiguredHwp = Path.Combine(settingsDir, "deleted-dir", "Hwp.exe");
                SaveHookSettings.WriteSelectedPath(missingConfiguredHwp, settingsDir);
                var selfTestMissingConfigured = await RunCliEnv(settingsEnv, "self-test", "--file", hashed,
                    "--profiler", dummyProfiler, "--work-dir", selfTestWork);
                h.Check("CLI self-test: fails closed when saved manual hwp path is missing",
                    selfTestMissingConfigured.Code == 5 &&
                    selfTestMissingConfigured.Output.Contains("\"status\": \"configured-hwp-missing\""));

                // ISSUE-002 회귀: 비유니코드 코드페이지(CP437) 리다이렉션에서도 BOM 없는 유효한 UTF-8 한글 JSON을 출력한다.
                {
                    var cp437Start = new ProcessStartInfo("cmd.exe")
                    {
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        Arguments = $"/d /c \"chcp 437 >nul & \"{dotnet}\" \"{cli}\" status --launcher \"{fakeLauncher}\"\"",
                    };
                    cp437Start.Environment["HWPSAVEHOOK_SETTINGS_DIR"] = settingsDir;
                    using Process cp437Proc = Process.Start(cp437Start)!;
                    using var ms = new MemoryStream();
                    Task copyTask = cp437Proc.StandardOutput.BaseStream.CopyToAsync(ms);
                    using var cp437Deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    await cp437Proc.WaitForExitAsync(cp437Deadline.Token);
                    await copyTask;
                    byte[] rawBytes = ms.ToArray();
                    bool hasBom = rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF;
                    string decoded = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(rawBytes);
                    var parsed = rawBytes.Length > 0 ? System.Text.Json.Nodes.JsonNode.Parse(decoded) : null;
                    string? modeNote = parsed?["modeNote"]?.GetValue<string>();
                    h.Check("CLI encoding: emits BOM-free valid UTF-8 Korean JSON even under CP437 redirection",
                        cp437Proc.ExitCode == 0 && rawBytes.Length > 0 && !hasBom && modeNote is not null &&
                        modeNote.Contains("켜짐") && modeNote.Contains("한글") && !modeNote.Contains("??"));
                }

                SaveHookSettings.WriteSelectedPath(hashed, settingsDir);
                var isolatedList = await RunCliEnv(settingsEnv, "list");
                h.Check("CLI list: reads configuredPath from HWPSAVEHOOK_SETTINGS_DIR",
                    (isolatedList.Code is 0 or 3) && isolatedList.Output.Contains("\"configuredPath\":"));

                string notHangul = Path.Combine(settingsDir, "plain.hwp");
                File.WriteAllText(notHangul, "not a Hangul document");
                var verifyUnknown = await RunCli("verify", notHangul);
                h.Check("CLI verify: non-Hangul file returns 3 with format unknown",
                    verifyUnknown.Code == 3 && verifyUnknown.Output.Contains("\"format\": \"unknown\""));
                var verifyUsage = await RunCli("verify");
                h.Check("CLI verify: missing file argument is a usage error", verifyUsage.Code == 2);

                string shortcutPath = Path.Combine(settingsDir, "test.lnk");
                var wrongLauncher = await RunCli("shortcut", "create", "--launcher", cli, "--shortcut", shortcutPath);
                h.Check("CLI shortcut: refuses to point the icon at anything but HwpSaveHook.exe",
                    wrongLauncher.Code == 2 && !File.Exists(shortcutPath));
                // ISSUE-003: 이름만 HwpSaveHook.exe인 파일(2바이트)은 런처로 인정하지 않는다.
                var fakeCreate = await RunCli("shortcut", "create", "--launcher", fakeLauncher, "--shortcut", shortcutPath);
                h.Check("CLI shortcut: refuses a file that is only named HwpSaveHook.exe",
                    fakeCreate.Code == 2 && !File.Exists(shortcutPath) && fakeCreate.Error.Contains("not a complete launcher installation"));

                string launcherA = CreateLauncherLayout(Path.Combine(settingsDir, "a"));
                string launcherB = CreateLauncherLayout(Path.Combine(settingsDir, "b"));
                var created = await RunCli("shortcut", "create", "--launcher", launcherA, "--shortcut", shortcutPath);
                h.Check("CLI shortcut: create makes an --open shortcut like the GUI button",
                    created.Code == 0 && WindowsIntegration.GetShortcutStatus(shortcutPath, launcherA) == IntegrationStatus.Enabled);

                // ISSUE-002: remove는 GUI [삭제]처럼 이 런처의 .lnk만 지운다.
                string victim = Path.Combine(settingsDir, "victim.docx");
                File.WriteAllText(victim, "user document");
                var removeDocument = await RunCli("shortcut", "remove", "--launcher", launcherA, "--shortcut", victim);
                h.Check("CLI shortcut: remove refuses a non-.lnk file and keeps it",
                    removeDocument.Code == 2 && File.Exists(victim));
                string otherShortcut = Path.Combine(settingsDir, "other.lnk");
                var otherCreated = await RunCli("shortcut", "create", "--launcher", launcherB, "--shortcut", otherShortcut);
                var removeOther = await RunCli("shortcut", "remove", "--launcher", launcherA, "--shortcut", otherShortcut);
                h.Check("CLI shortcut: remove keeps a shortcut that opens another launcher copy",
                    otherCreated.Code == 0 && removeOther.Code == 2 && File.Exists(otherShortcut) &&
                    removeOther.Output.Contains("\"status\": \"not-owned\""));
                var removed = await RunCli("shortcut", "remove", "--launcher", launcherA, "--shortcut", shortcutPath);
                h.Check("CLI shortcut: remove", removed.Code == 0 && !File.Exists(shortcutPath) &&
                    removed.Output.Contains("\"status\": \"removed\""));
                var removedAgain = await RunCli("shortcut", "remove", "--launcher", launcherA, "--shortcut", shortcutPath);
                h.Check("CLI shortcut: removing a missing shortcut is reported as absent",
                    removedAgain.Code == 0 && removedAgain.Output.Contains("\"status\": \"absent\""));

                var assocBad = await RunCliEnv(settingsEnv, "associate", "maybe");
                h.Check("CLI associate: rejects values other than on/off", assocBad.Code == 2);
                var assocWrongLauncher = await RunCliEnv(settingsEnv, "associate", "on", "--launcher", cli);
                h.Check("CLI associate: refuses a launcher that is not HwpSaveHook.exe before touching the registry",
                    assocWrongLauncher.Code == 2);

                // ISSUE-001: 되돌리기 정보와 레지스트리 중 한쪽만 격리하면 거부한다.
                string testClasses = $@"Software\HwpSaveHookCliTest-{Guid.NewGuid():N}\Classes";
                string testRoot = testClasses[..testClasses.LastIndexOf('\\')];
                var realBefore = SnapshotUserCommands();
                bool backupBefore = File.Exists(SaveHookSettings.GetAssociationBackupFilePath());
                try
                {
                    var settingsOnly = await RunCliEnv(settingsEnv, "associate", "on", "--launcher", launcherA);
                    h.Check("CLI associate: settings folder alone is refused (registry would not be isolated)",
                        settingsOnly.Code == 2 && settingsOnly.Error.Contains("HWPSAVEHOOK_CLASSES_PREFIX") &&
                        !File.Exists(SaveHookSettings.GetAssociationBackupFilePath(settingsDir)));
                    var prefixOnly = await RunCliEnv(new Dictionary<string, string?> { ["HWPSAVEHOOK_CLASSES_PREFIX"] = testClasses },
                        "associate", "off");
                    h.Check("CLI associate: registry prefix alone is refused (undo information would not be isolated)",
                        prefixOnly.Code == 2);
                    var realPrefix = await RunCliEnv(new Dictionary<string, string?>
                    {
                        ["HWPSAVEHOOK_SETTINGS_DIR"] = settingsDir,
                        ["HWPSAVEHOOK_CLASSES_PREFIX"] = @"Software\Classes\Sub",
                    }, "associate", "off");
                    h.Check("CLI associate: a prefix inside the real Software\\Classes is refused", realPrefix.Code == 2);

                    var isolatedEnv = new Dictionary<string, string?>
                    {
                        ["HWPSAVEHOOK_SETTINGS_DIR"] = settingsDir,
                        ["HWPSAVEHOOK_CLASSES_PREFIX"] = testClasses,
                    };
                    var assocOn = await RunCliEnv(isolatedEnv, "associate", "on", "--launcher", launcherA);
                    if (assocOn.Code == 5)
                    {
                        // .hwp가 한글이 아닌 다른 앱에 연결된 PC에서는 연동을 켤 대상이 없다(GUI와 같은 거부).
                        h.Skip("CLI associate: isolated on/off (this PC maps .hwp to a non-Hangul app)");
                    }
                    else
                    {
                        h.Check("CLI associate: isolated on wraps the test key and keeps undo info in the test folder",
                            assocOn.Code == 0 && assocOn.Output.Contains("\"association\": \"enabled\"") &&
                            WindowsIntegration.GetFileAssociationStatus(launcherA, testClasses) == IntegrationStatus.Enabled &&
                            File.Exists(SaveHookSettings.GetAssociationBackupFilePath(settingsDir)));
                        var isolatedStatus = await RunCliEnv(isolatedEnv, "status", "--launcher", launcherA);
                        h.Check("CLI status: reads the isolated association",
                            isolatedStatus.Code == 0 && isolatedStatus.Output.Contains("\"association\": \"enabled\"") &&
                            isolatedStatus.Output.Contains("\"associationOptedIn\": true"));
                        var assocOff = await RunCliEnv(isolatedEnv, "associate", "off");
                        h.Check("CLI associate: isolated off restores the test key and removes the undo info",
                            assocOff.Code == 0 &&
                            WindowsIntegration.GetFileAssociationStatus(launcherA, testClasses) == IntegrationStatus.Disabled &&
                            !File.Exists(SaveHookSettings.GetAssociationBackupFilePath(settingsDir)));
                    }
                    h.Check("CLI associate: the real file associations and GUI undo info are untouched",
                        SnapshotUserCommands().SequenceEqual(realBefore) &&
                        File.Exists(SaveHookSettings.GetAssociationBackupFilePath()) == backupBefore);
                }
                finally
                {
                    try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(testRoot, throwOnMissingSubKey: false); } catch { /* best effort */ }
                }
                var help = await RunCli("--help");
                h.Check("CLI help: lists the GUI-equivalent commands",
                    help.Code == 0 && help.Output.Contains("hwp-save-hook mode on|off") && help.Output.Contains("hwp-save-hook verify FILE"));

                // --- 2026-12-13 감사 ISSUE-006 & CLI 공백 회귀 ---
                var statusWithStartMenu = await RunCliEnv(settingsEnv, "status", "--launcher", launcherA);
                h.Check("CLI status: reports startMenuShortcut alongside desktop shortcut",
                    statusWithStartMenu.Code == 0 && statusWithStartMenu.Output.Contains("\"startMenuShortcut\":"));

                string nonLink = Path.Combine(settingsDir, "not-a-shortcut.txt");
                var badCreateShortcut = await RunCli("shortcut", "create", "--launcher", launcherA, "--shortcut", nonLink);
                h.Check("CLI shortcut create: rejects non-.lnk targets",
                    badCreateShortcut.Code == 2 && !File.Exists(nonLink));

                var missingCatalogSource = await RunCli("builds-sign", "--source", Path.Combine(settingsDir, "missing.txt"),
                    "--out", Path.Combine(settingsDir, "out.json"));
                var missingCatalogVerify = await RunCli("builds-verify", "--catalog", Path.Combine(settingsDir, "missing.json"));
                var badCatalogRefresh = await RunCliEnv(new Dictionary<string, string?>
                {
                    ["HWPSAVEHOOK_SETTINGS_DIR"] = settingsDir,
                    ["HWPSAVEHOOK_BUILDS_URL"] = "http://invalid.local/verified-builds.json",
                }, "builds-refresh");
                h.Check("CLI builds-*: sign/verify file errors return exit 2 while builds-refresh failures return exit 5",
                    missingCatalogSource.Code == 2 && missingCatalogVerify.Code == 2 && badCatalogRefresh.Code == 5);

                // --- 2026-12-18 감사 ISSUE-006: self-test --json-out 옵션 및 순수 JSON 출력 ---
                string selfTestDoc = Path.Combine(settingsDir, "sample.hwp");
                CompoundFileFixture.Create(selfTestDoc, FileInspectionHeaders.Hwp5, FileInspectionHeaders.DocInfo);
                string selfTestStubHwp = Path.Combine(settingsDir, "self-test-stub", "Hwp.exe");
                Directory.CreateDirectory(Path.GetDirectoryName(selfTestStubHwp)!);
                File.Copy(Environment.ProcessPath!, selfTestStubHwp, overwrite: true); // 비호환 실행 파일 -> not-hooked (exit 5)
                string jsonOutFile = Path.Combine(settingsDir, "self-test-out", "result.json");
                var selfTestResult = await RunCliEnv(settingsEnv, "self-test",
                    "--file", selfTestDoc, "--hwp", selfTestStubHwp, "--json-out", jsonOutFile);
                bool jsonOutValid = File.Exists(jsonOutFile) &&
                    File.ReadAllText(jsonOutFile).Contains("\"status\": \"not-hooked\"") &&
                    selfTestResult.Output.Contains("\"status\": \"not-hooked\"");
                h.Check("CLI self-test: --json-out writes structured JSON alongside stdout",
                    selfTestResult.Code == 5 && jsonOutValid);
                byte[] original = File.ReadAllBytes(selfTestDoc);
                string alias = Path.Combine(settingsDir, "문서 별칭.json");
                if (!CreateHardLink(alias, selfTestDoc, IntPtr.Zero))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                foreach (string output in new[] { selfTestDoc, selfTestDoc.ToUpperInvariant(),
                             Path.GetRelativePath(Environment.CurrentDirectory, selfTestDoc), alias })
                {
                    var collision = await RunCliEnv(settingsEnv, "self-test", "--file", selfTestDoc,
                        "--hwp", selfTestStubHwp, "--json-out", output);
                    h.Check("CLI self-test: refuses an input alias before any diagnostic write",
                        collision.Code == 2 && collision.Output.Contains("invalid-output") &&
                        File.ReadAllBytes(selfTestDoc).SequenceEqual(original) && FileIdentity.SameFile(alias, selfTestDoc));
                }
                string badSettings = Path.Combine(settingsDir, "unreadable");
                Directory.CreateDirectory(badSettings);
                Directory.CreateDirectory(Path.Combine(badSettings, "hwp-path-preference.txt"));
                var failure = await RunCliEnv(new Dictionary<string, string?> { ["HWPSAVEHOOK_SETTINGS_DIR"] = badSettings },
                    "self-test", "--file", selfTestDoc, "--json-out", jsonOutFile);
                h.Check("CLI self-test: I/O failure produces one matching JSON result and exit 5",
                    failure.Code == 5 && failure.Output.Contains("\"failed\"") &&
                    File.ReadAllText(jsonOutFile).Trim() == failure.Output.Trim());
                File.WriteAllText(jsonOutFile, "old");
                File.SetAttributes(jsonOutFile, FileAttributes.ReadOnly);
                try
                {
                    var readOnly = await RunCliEnv(settingsEnv, "self-test", "--file", selfTestDoc,
                        "--hwp", selfTestStubHwp, "--json-out", jsonOutFile);
                    h.Check("CLI self-test: read-only output preserves the old file and reports failure on stdout",
                        readOnly.Code == 5 && readOnly.Output.Contains("\"failed\"") &&
                        File.ReadAllText(jsonOutFile) == "old" &&
                        !Directory.EnumerateFiles(Path.GetDirectoryName(jsonOutFile)!, ".self-test-*.tmp").Any());
                }
                finally { File.SetAttributes(jsonOutFile, FileAttributes.Normal); }
                var replaced = await RunCliEnv(settingsEnv, "self-test", "--file", selfTestDoc,
                    "--hwp", selfTestStubHwp, "--json-out", jsonOutFile);
                h.Check("CLI self-test: replaces a separate result, leaves input intact",
                    replaced.Code == 5 && File.ReadAllText(jsonOutFile).Trim() == replaced.Output.Trim() &&
                    File.ReadAllBytes(selfTestDoc).SequenceEqual(original));
            }
            finally
            {
                try { Directory.Delete(settingsDir, recursive: true); } catch { /* best effort */ }
            }
    }
    /// <summary>업데이트 스모크가 인정하는 최소 런처 배치(관리 EXE, .config, x86 프로파일러)를 만든다.</summary>
    private static string CreateLauncherLayout(string directory)
    {
        Directory.CreateDirectory(Path.Combine(directory, "profiler"));
        string launcher = Path.Combine(directory, UpdateInstaller.RequiredFiles[0]);
        File.Copy(typeof(SaveHookLauncher).Assembly.Location, launcher, overwrite: true);
        File.WriteAllText(Path.Combine(directory, UpdateInstaller.RequiredFiles[1]), "<?xml version=\"1.0\"?><configuration />");
        File.WriteAllBytes(Path.Combine(directory, UpdateInstaller.RequiredFiles[2]), MinimalX86NativeImage());
        return launcher;
    }

    /// <summary>CLR 헤더가 없는 PE32(x86) 이미지. 섹션 없이 헤더만 있다.</summary>
    private static byte[] MinimalX86NativeImage()
    {
        var image = new byte[0x138];
        void U16(int offset, ushort value) => BitConverter.GetBytes(value).CopyTo(image, offset);
        void U32(int offset, uint value) => BitConverter.GetBytes(value).CopyTo(image, offset);
        U16(0x00, 0x5A4D);       // MZ
        U32(0x3C, 0x40);         // e_lfanew
        U32(0x40, 0x00004550);   // PE\0\0
        U16(0x44, 0x014C);       // Machine: x86
        U16(0x46, 0);            // NumberOfSections
        U16(0x54, 0xE0);         // SizeOfOptionalHeader
        U16(0x56, 0x2102);       // Characteristics: EXECUTABLE_IMAGE | 32BIT_MACHINE | DLL
        U16(0x58, 0x10B);        // PE32
        U32(0x58 + 92, 16);      // NumberOfRvaAndSizes (CLR 디렉터리는 0)
        return image;
    }

    /// <summary>실제 HKCU 한글 문서 열기 명령(.hwp 연결 ProgId와 한글 ProgId 전부).</summary>
    private static List<string> SnapshotUserCommands()
    {
        var progIds = new SortedSet<string>(WindowsIntegration.FindHangulProgIds(), StringComparer.OrdinalIgnoreCase)
        {
            WindowsIntegration.ResolveHwpProgId().ProgId,
        };
        var values = new List<string>();
        foreach (string progId in progIds)
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"Software\Classes\{progId}\shell\open\command");
            values.Add($"{progId}={key?.GetValue(null, null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames) ?? "<none>"}");
        }
        return values;
    }
}
