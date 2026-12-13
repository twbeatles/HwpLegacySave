using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using HwpSaveHook.Launcher.Execution;
using HwpSaveHook.Launcher.Update;

/// <summary>
/// 서명된 검증 빌드 목록(updates/verified-builds.json) 도구.
/// 릴리스 없이 새 한글 빌드를 검증 목록에 올릴 때 쓴다. 개인키는 환경변수로만 받는다.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class BuildCatalogCommands
{
    internal const string Usage =
        "       hwp-save-hook builds-sign --source verified-builds.txt --out verified-builds.json [--private-key-env NAME] [--expires-in-days N]\n" +
        "       hwp-save-hook builds-verify --catalog verified-builds.json\n" +
        "       hwp-save-hook builds-refresh";

    public static bool Handles(string command) => command is "builds-sign" or "builds-verify" or "builds-refresh";

    public static int Run(string command, string[] args)
    {
        string[] allowed = command switch
        {
            "builds-sign" => ["--source", "--out", "--private-key-env", "--expires-in-days"],
            "builds-verify" => ["--catalog"],
            _ => [],
        };
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i += 2)
        {
            string option = args[i];
            if (!allowed.Contains(option, StringComparer.Ordinal))
            {
                Console.Error.WriteLine($"Unknown option for {command}: {option}");
                return 2;
            }
            if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) ||
                args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                Console.Error.WriteLine($"Missing value for {option}.");
                return 2;
            }
            if (!options.TryAdd(option, args[i + 1]))
            {
                Console.Error.WriteLine($"Duplicate option: {option}");
                return 2;
            }
        }

        try
        {
            return command switch
            {
                "builds-sign" => Sign(options),
                "builds-verify" => Verify(options),
                _ => Refresh(),
            };
        }
        catch (ArgumentException error)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
        catch (Exception error) when (error is FormatException or IOException
                                      or UnauthorizedAccessException or CryptographicException or InvalidDataException
                                      or OverflowException or SecurityException or InvalidOperationException)
        {
            Console.Error.WriteLine(error.Message);
            // builds-refresh는 네트워크·서명·만료·캐시 저장 실패를 모두 런타임 실패(5)로 반환하고,
            // builds-sign/builds-verify는 update-sign/update-verify와 같이 입력·검증 오류(2)로 통일한다.
            return command == "builds-refresh" ? 5 : 2;
        }
    }

    private static int Sign(Dictionary<string, string> options)
    {
        string source = Required(options, "--source");
        string output = Required(options, "--out");
        string keyVariable = options.TryGetValue("--private-key-env", out string? name) ? name : "HWPSAVEHOOK_UPDATE_PRIVATE_KEY";
        int days = options.TryGetValue("--expires-in-days", out string? daysText) ? int.Parse(daysText) : 365;

        IReadOnlyList<KnownHwpBuild> builds = SignedBuildCatalog.ParseSource(File.ReadAllText(source, Encoding.UTF8));
        string? keyText = Environment.GetEnvironmentVariable(keyVariable);
        if (string.IsNullOrWhiteSpace(keyText)) throw new ArgumentException($"Environment variable {keyVariable} is not set.");
        using ECDsa key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(Convert.FromBase64String(keyText.Trim()), out _);
        if (key.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
            throw new CryptographicException("The signing key must use ECDSA P-256.");

        string json = SignedBuildCatalog.Sign(builds, key, DateTimeOffset.UtcNow, days);
        if (Encoding.UTF8.GetByteCount(json) > SignedBuildCatalog.MaxCatalogBytes)
            throw new FormatException("The signed build catalog exceeds the client size limit.");
        File.WriteAllText(output, json);
        Console.WriteLine($"Signed {output} ({builds.Count} build(s)).");
        return 0;
    }

    private static int Verify(Dictionary<string, string> options)
    {
        string path = Required(options, "--catalog");
        BuildCatalog catalog = SignedBuildCatalog.Verify(File.ReadAllText(path, Encoding.UTF8), UpdateInstaller.PublicKeyBase64);
        var builds = new JsonArray();
        foreach (KnownHwpBuild build in catalog.Builds)
        {
            builds.Add(new JsonObject
            {
                ["sha256"] = build.Sha256,
                ["product"] = build.Product,
                ["fileVersion"] = build.FileVersion,
                ["mvid"] = build.Mvid.ToString("D"),
                ["targetToken"] = $"0x{build.TargetToken:X8}",
            });
        }
        InstallDiagnostics.WriteJson(new JsonObject
        {
            ["command"] = "builds-verify",
            ["status"] = "verified",
            ["issuedAt"] = catalog.IssuedAt.ToString("o"),
            ["expiresAt"] = catalog.ExpiresAt.ToString("o"),
            ["builds"] = builds,
        });
        return 0;
    }

    private static int Refresh()
    {
        if (!UpdateInstaller.IsConfigured)
        {
            Console.Error.WriteLine("This build has no update signing key; the online build catalog is disabled.");
            return 2;
        }
        string? settings = SettingsCommands.GetSettingsDirectory();
        bool changed = SignedBuildCatalog.Refresh(settings);
        BuildCatalog? cached = SignedBuildCatalog.LoadCached(settings);
        InstallDiagnostics.WriteJson(new JsonObject
        {
            ["command"] = "builds-refresh",
            ["status"] = changed ? "updated" : "unchanged",
            ["url"] = SignedBuildCatalog.Url,
            ["builds"] = cached?.Builds.Count ?? 0,
            ["expiresAt"] = cached?.ExpiresAt.ToString("o"),
        });
        return 0;
    }

    private static string Required(Dictionary<string, string> options, string name) =>
        options.TryGetValue(name, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException($"Missing {name}.");
}
