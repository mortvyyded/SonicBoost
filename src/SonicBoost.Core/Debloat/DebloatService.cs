using SonicBoost.Core.Infrastructure;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;

namespace SonicBoost.Core.Debloat;

[SupportedOSPlatform("windows")]
public class DebloatService
{
    private static readonly Regex SafePackageName = new(
        @"^[A-Za-z0-9][A-Za-z0-9._-]{0,255}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public List<BloatApp> GetInstalledBloatware()
    {
        var result = new List<BloatApp>();
        try
        {
            var packageList = RunPowerShellAsync(
                "Get-AppxPackage | ForEach-Object { $_.Name }").GetAwaiter().GetResult();
            if (string.IsNullOrWhiteSpace(packageList))
                return result;

            var installed = packageList.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var known in GetKnownBloatware())
            {
                if (installed.Contains(known.PackageName))
                {
                    known.IsInstalled = true;
                    result.Add(known);
                }
            }
        }
        catch
        {
            // Сканирование не должно ронять приложение; пустой список означает «ничего не найдено».
        }

        return result;
    }

    public async Task<bool> RemoveAppAsync(string packageName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(packageName) || !SafePackageName.IsMatch(packageName))
            throw new ArgumentException("Недопустимое имя пакета.", nameof(packageName));

        string PkgLiteral() => packageName.Replace("'", "''", StringComparison.Ordinal);
        var removeScript =
            "[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; " +
            "$ErrorActionPreference='Stop'; " +
            $"$packages = @(Get-AppxPackage -Name '{PkgLiteral()}'); " +
            "if ($packages.Count -eq 0) { Write-Output 'NOT_FOUND'; exit 2 }; " +
            "foreach ($pkg in $packages) { $pkg | Remove-AppxPackage -ErrorAction Stop }; " +
            $"if (@(Get-AppxPackage -Name '{PkgLiteral()}').Count -gt 0) {{ Write-Output 'STILL_INSTALLED'; exit 3 }}; " +
            "Write-Output 'REMOVED'";
        var result = await RunPowerShellCoreAsync(removeScript, TimeSpan.FromSeconds(120), cancellationToken)
            .ConfigureAwait(false);
        return result.Succeeded && result.StandardOutput.Contains("REMOVED", StringComparison.Ordinal);
    }

    public CleanupResult CleanTempFiles()
    {
        var dirs = new[]
        {
            Path.GetTempPath(),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } local
                ? Path.Combine(local, "Temp") : "",
            Environment.GetEnvironmentVariable("SystemRoot") is { Length: > 0 } root
                ? Path.Combine(root, "Temp") : ""
        };
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long freed = 0;
        int deleted = 0, skipped = 0;

        foreach (var dir in dirs.Where(d => !string.IsNullOrWhiteSpace(d)))
        {
            string full;
            try { full = Path.GetFullPath(dir); } catch { continue; }
            if (!visited.Add(full.TrimEnd(Path.DirectorySeparatorChar)) || !Directory.Exists(full))
                continue;

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(full, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                }).ToList();
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                try
                {
                    var info = new FileInfo(file);
                    var length = info.Length;
                    info.Delete();
                    freed += length;
                    deleted++;
                }
                catch
                {
                    skipped++;
                }
            }
        }

        return new CleanupResult(freed, deleted, skipped);
    }

    private static async Task<string> RunPowerShellAsync(string command, CancellationToken cancellationToken = default)
    {
        var script = "[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; " + command;
        var result = await RunPowerShellCoreAsync(script, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        return result.StandardOutput;
    }

    private static Task<ProcessResult> RunPowerShellCoreAsync(string script, TimeSpan timeout, CancellationToken cancellationToken)
        => ProcessRunner.RunAsync(
            "powershell.exe",
            new[] { "-NoProfile", "-NonInteractive", "-Command", script },
            timeout,
            new UTF8Encoding(false),
            cancellationToken);

    private static List<BloatApp> GetKnownBloatware() =>
    [
        new("Microsoft.BingWeather", "Погода MSN", "Приложение погоды"),
        new("Microsoft.BingNews", "Новости MSN", "Новости"),
        new("Microsoft.GetHelp", "Справка", "Справка Microsoft"),
        new("Microsoft.Getstarted", "Советы", "Советы Windows"),
        new("Microsoft.MicrosoftOfficeHub", "Office Hub", "Рекламное приложение Office"),
        new("Microsoft.MicrosoftSolitaireCollection", "Солитер", "Игры пасьянса"),
        new("Microsoft.People", "Люди", "Контакты"),
        new("Microsoft.WindowsFeedbackHub", "Центр отзывов", "Отзывы Microsoft"),
        new("Microsoft.Xbox.TCUI", "Xbox TCUI", "Чат и текст Xbox"),
        new("Microsoft.XboxApp", "Xbox", "Приложение Xbox"),
        new("Microsoft.XboxSpeechToTextOverlay", "Xbox Речь", "Речевой ввод Xbox"),
        new("Microsoft.ZuneMusic", "Groove Music", "Музыка"),
        new("Microsoft.ZuneVideo", "Кино и ТВ", "Видеоплеер"),
        new("Microsoft.WindowsMaps", "Карты", "Карты"),
        new("Microsoft.WindowsAlarms", "Будильник и часы", "Часы и будильник"),
        new("Microsoft.YourPhone", "Ваш телефон", "Связь с телефоном"),
        new("Microsoft.549981C3F5F10", "Cortana", "Голосовой помощник"),
        new("Clipchamp.Clipchamp", "Clipchamp", "Видеоредактор"),
        new("Microsoft.Todos", "Microsoft To Do", "Задачи"),
        new("MicrosoftTeams", "Microsoft Teams", "Чат и звонки"),
        new("Microsoft.PowerAutomateDesktop", "Power Automate", "Автоматизация"),
        new("Microsoft.MicrosoftStickyNotes", "Заметки", "Закладки на рабочем столе"),
        new("king.com.CandyCrushSaga", "Candy Crush Saga", "Игра"),
        new("king.com.CandyCrushFriends", "Candy Crush Friends", "Игра"),
        new("SpotifyAB.SpotifyMusic", "Spotify", "Предустановленная музыка"),
        new("Disney.37853FC22B2CE", "Disney+", "Предустановленный Disney+"),
    ];
}

public sealed record CleanupResult(long FreedBytes, int DeletedFiles, int SkippedFiles)
{
    public double FreedMegabytes => FreedBytes / 1024d / 1024d;
}

public class BloatApp
{
    public string PackageName { get; set; }
    public string DisplayName { get; set; }
    public string Description { get; set; }
    public bool IsInstalled { get; set; }
    public bool IsSelected { get; set; }

    public BloatApp(string packageName, string displayName, string description)
    {
        PackageName = packageName;
        DisplayName = displayName;
        Description = description;
    }
}
