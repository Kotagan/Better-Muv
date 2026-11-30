using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BetterMuv.Models;

namespace BetterMuv.Services.Roster;

/// <summary>调用 tools/IzanamiBridge/import_roster.py，解析油猴 mgg-http-capture 快照。</summary>
public sealed class RosterImportClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly string _repoRoot;
    private readonly Action<string> _log;

    public RosterImportClient(string? repoRoot = null, Action<string>? log = null)
    {
        _repoRoot = repoRoot ?? FindRepoRoot()
            ?? throw new InvalidOperationException("找不到仓库根（需含 vendor/Izanami-Lab 与 tools/IzanamiBridge）。");
        _log = log ?? (_ => { });
    }

    public string BridgeScriptPath => Path.Combine(_repoRoot, "tools", "IzanamiBridge", "import_roster.py");
    public string VendorPath => Path.Combine(_repoRoot, "vendor", "Izanami-Lab");
    public string UserScriptPath => Path.Combine(_repoRoot, "Assets", "Roster", "mgg-capture.user.js");

    public bool IsAvailable =>
        File.Exists(BridgeScriptPath) &&
        File.Exists(Path.Combine(VendorPath, "src", "importer", "snapshot.py"));

    public async Task<RosterImportResult> ImportAsync(string snapshotPath, CancellationToken cancellationToken = default)
    {
        if (!IsAvailable)
            throw new FileNotFoundException("Izanami 导入桥未就绪。", BridgeScriptPath);
        if (!File.Exists(snapshotPath))
            throw new FileNotFoundException("快照文件不存在。", snapshotPath);

        string python = ResolvePython();
        var psi = new ProcessStartInfo
        {
            FileName = python,
            Arguments = $"\"{BridgeScriptPath}\" \"{snapshotPath}\"",
            WorkingDirectory = _repoRoot,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        _log($"导入快照：{python} {psi.Arguments}");
        using var process = new Process { StartInfo = psi };
        if (!process.Start())
            throw new InvalidOperationException("无法启动 Python。");

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        string stdout = await stdoutTask;
        string stderr = await stderrTask;
        if (!string.IsNullOrWhiteSpace(stderr))
            _log("导入 stderr：" + stderr.Trim());

        var result = JsonSerializer.Deserialize<RosterImportResult>(stdout, JsonOptions)
            ?? new RosterImportResult { Ok = false, Message = "空响应" };

        if (process.ExitCode != 0 && result.Ok)
        {
            result.Ok = false;
            result.Message ??= $"导入进程退出码 {process.ExitCode}";
        }

        if (!result.Ok && string.IsNullOrWhiteSpace(result.Message))
            result.Message = string.IsNullOrWhiteSpace(stderr) ? $"导入失败（退出码 {process.ExitCode}）" : stderr.Trim();

        return result;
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
                    CreateNoWindow = true,
                };
                using var p = Process.Start(psi);
                if (p is null) continue;
                p.WaitForExit(3000);
                if (p.ExitCode == 0)
                    return name == "py" ? "py" : name;
            }
            catch
            {
                // try next
            }
        }

        throw new FileNotFoundException("未找到 python / py，无法解析抓包快照。");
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

public sealed class RosterImportResult
{
    public bool Ok { get; set; }
    public string? Message { get; set; }
    public string? Source { get; set; }
    public string? CapturedAt { get; set; }
    public string? ClientVersion { get; set; }
    public Dictionary<string, JsonElement>? Account { get; set; }
    public Dictionary<string, JsonElement>? Stats { get; set; }
    public List<string>? Warnings { get; set; }
    public RosterData? Roster { get; set; }
}
