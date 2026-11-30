using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace BetterMuv.Services.Izanami;

/// <summary>
/// 调用 tools/IzanamiBridge/recommend.py（背后是 vendor/Izanami-Lab）。
/// 当前用于探测/列敌；完整配队搜索待账号快照与爬塔敌方数据就绪后再接。
/// </summary>
public sealed class IzanamiRecommendClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly string _repoRoot;
    private readonly Action<string> _log;

    public IzanamiRecommendClient(string? repoRoot = null, Action<string>? log = null)
    {
        _repoRoot = repoRoot ?? FindRepoRoot()
            ?? throw new InvalidOperationException("找不到仓库根（需含 vendor/Izanami-Lab）。");
        _log = log ?? (_ => { });
    }

    public string BridgeScriptPath => Path.Combine(_repoRoot, "tools", "IzanamiBridge", "recommend.py");
    public string VendorPath => Path.Combine(_repoRoot, "vendor", "Izanami-Lab");

    public bool IsAvailable =>
        File.Exists(BridgeScriptPath) &&
        File.Exists(Path.Combine(VendorPath, "src", "optimizer", "engine.py"));

    public async Task<IzanamiRecommendResponse> RecommendAsync(
        string mode,
        string? enemyId = null,
        int budget = 200,
        string? userDataDir = null,
        CancellationToken cancellationToken = default)
    {
        var args = new StringBuilder();
        args.Append("\"").Append(BridgeScriptPath).Append("\" --mode ").Append(mode);
        if (!string.IsNullOrWhiteSpace(enemyId))
            args.Append(" --enemy-id ").Append(enemyId);
        args.Append(" --budget ").Append(budget);
        if (!string.IsNullOrWhiteSpace(userDataDir))
            args.Append(" --user-data-dir \"").Append(userDataDir).Append('"');

        string stdout = await RunPythonAsync(args.ToString(), cancellationToken);
        return JsonSerializer.Deserialize<IzanamiRecommendResponse>(stdout, JsonOptions)
            ?? new IzanamiRecommendResponse { Ok = false, Message = "空响应" };
    }

    private async Task<string> RunPythonAsync(string arguments, CancellationToken cancellationToken)
    {
        if (!IsAvailable)
            throw new FileNotFoundException("Izanami Bridge / vendor 未就绪。", BridgeScriptPath);

        string python = ResolvePython();
        var psi = new ProcessStartInfo
        {
            FileName = python,
            Arguments = arguments,
            WorkingDirectory = _repoRoot,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        _log($"Izanami：{python} {arguments}");
        using var process = new Process { StartInfo = psi };
        if (!process.Start())
            throw new InvalidOperationException("无法启动 Python。");

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        string stdout = await stdoutTask;
        string stderr = await stderrTask;
        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"Izanami Bridge 退出码 {process.ExitCode}"
                + (string.IsNullOrWhiteSpace(stderr) ? "" : "：\n" + stderr.Trim()));

        if (!string.IsNullOrWhiteSpace(stderr))
            _log("Izanami stderr：" + stderr.Trim());
        return stdout;
    }

    private static string ResolvePython()
    {
        foreach (string name in new[] { "python", "py" })
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = name,
                    Arguments = name == "py" ? "-3 -c \"print(1)\"" : "-c \"print(1)\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p is null)
                    continue;
                p.WaitForExit(3000);
                if (p.ExitCode == 0)
                    return name == "py" ? "py" : name;
            }
            catch
            {
                // try next
            }
        }

        throw new FileNotFoundException("未找到 python / py，无法调用 Izanami Bridge。");
    }

    private static string? FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            if (Directory.Exists(Path.Combine(dir, "vendor", "Izanami-Lab")) &&
                Directory.Exists(Path.Combine(dir, "tools", "IzanamiBridge")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }

        string cwd = Directory.GetCurrentDirectory();
        if (Directory.Exists(Path.Combine(cwd, "vendor", "Izanami-Lab")))
            return cwd;
        return null;
    }
}

public sealed class IzanamiRecommendResponse
{
    public bool Ok { get; set; }
    public string? Mode { get; set; }
    public string? EnemyId { get; set; }
    public int Budget { get; set; }
    public string? Message { get; set; }
    public string? Evaluator { get; set; }
}
