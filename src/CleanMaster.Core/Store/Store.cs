using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using CleanMaster.Core.Models;

namespace CleanMaster.Core.Store;

public sealed class AppSettings
{
    // —— 通用 ——
    public bool LaunchAtStartup { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    /// <summary>light / dark / system</summary>
    public string Theme { get; set; } = "light";
    /// <summary>auto / zh-CN / zh-TW / en-US / ja-JP / ko-KR / fr-FR / es-ES / de-DE</summary>
    public string Language { get; set; } = "auto";

    // —— 清理 ——
    public bool QuarantineEnabled { get; set; } = true;
    public int QuarantineDays { get; set; } = 30;
    public bool AutoCleanEnabled { get; set; }
    /// <summary>daily / weekly / monthly</summary>
    public string AutoCleanFrequency { get; set; } = "weekly";
    /// <summary>Windows 计划任务驱动的后台自动清理(应用关闭时也生效;每日 12:00)。</summary>
    public bool ScheduledAutoClean { get; set; }
    public bool AutoCleanIncludeBrowser { get; set; } = true;
    public int SkipRecentMinutes { get; set; } = 10;

    // —— 通知 ——
    public bool NotifyDiskLow { get; set; } = true;
    public bool NotifyAutoCleanResult { get; set; } = true;
    public bool NotifyWeeklyReport { get; set; }
    public bool NotifyProductNews { get; set; }

    // —— 高级 ——
    public int ScanThreads { get; set; } = Math.Max(2, Environment.ProcessorCount / 2);
    public bool ScanHiddenFiles { get; set; } = true;
    public bool FollowJunctions { get; set; }
    public bool ShowSystemFiles { get; set; }
    public string LogLevel { get; set; } = "info";

    // —— 隐私 ——
    public bool AnonymousStats { get; set; }
    public bool CrashReports { get; set; } = true;

    // —— 窗口 ——
    public double? WindowX { get; set; }
    public double? WindowY { get; set; }
    public double? WindowW { get; set; }
    public double? WindowH { get; set; }
    public bool WindowMaximized { get; set; }

    // —— 路径 ——
    public List<string> ExcludedPaths { get; set; } = new();
    public List<string> Whitelist { get; set; } = new();
    public List<string> DuplicateScanDirs { get; set; } = new();
    public List<string> EmptyFolderScanDirs { get; set; } = new();
    public List<string> CustomCleanDirs { get; set; } = new();

    [JsonIgnore]
    public static AppSettings Default { get; } = new();

    /// <summary>把 source 的全部可写属性复制进本实例(保留单例引用,配合导入/重置)。</summary>
    public void CopyFrom(AppSettings source)
    {
        foreach (var prop in typeof(AppSettings).GetProperties())
        {
            if (!prop.CanRead || !prop.CanWrite) continue;
            prop.SetValue(this, prop.GetValue(source));
        }
    }

    /// <summary>把本实例的全部可写属性复制进 target。</summary>
    public void CopyTo(AppSettings target) => target.CopyFrom(this);
}

public sealed class SettingsService
{
    private static readonly object Lock = new();
    private static AppSettings? _current;

    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CleanMaster");

    public static string QuarantineDir => Path.Combine(DataDir, "Quarantine");
    public static string StartupBackupDir => Path.Combine(DataDir, "StartupBackup");

    private static string SettingsFile => Path.Combine(DataDir, "settings.json");

    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static AppSettings Current
    {
        get
        {
            if (_current == null) Load();
            return _current!;
        }
    }

    public static void Load()
    {
        lock (Lock)
        {
            try
            {
                if (File.Exists(SettingsFile))
                    _current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile)) ?? new AppSettings();
                else
                    _current = new AppSettings();
            }
            catch
            {
                _current = new AppSettings();
            }
            Directory.CreateDirectory(DataDir);
        }
    }

    /// <summary>设置修订号:每次落盘自增。扫描结果缓存据此判断是否需要重扫。</summary>
    public static int Revision { get; private set; }

    /// <summary>导出当前设置为 JSON 字符串(含版本标记,供换机/重装迁移)。</summary>
    public static string ExportSettings()
    {
        var payload = new
        {
            app = "CleanMaster",
            version = 1,
            exportedAt = DateTime.Now,
            settings = Current,
        };
        return JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }

    /// <summary>从 JSON 导入设置并落盘。成功返回 true;文件格式不符返回 false。
    /// 值复制进现有实例(界面持有旧引用,直接替换会导致写入丢失)。</summary>
    public static bool ImportSettings(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("app", out var appEl) ||
                appEl.GetString() != "CleanMaster")
                return false;
            if (!root.TryGetProperty("settings", out var settingsEl))
                return false;
            var imported = settingsEl.Deserialize<AppSettings>(new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
            });
            if (imported == null) return false;
            imported.CopyTo(Current);
            Save();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>重置为出厂默认设置并落盘(不影响隔离区/历史数据)。值复制进现有实例。</summary>
    public static void ResetToDefault()
    {
        new AppSettings().CopyTo(Current);
        Save();
    }

    public static void Save()
    {
        lock (Lock)
        {
            Revision++;
            try
            {
                Directory.CreateDirectory(DataDir);
                File.WriteAllText(SettingsFile, JsonSerializer.Serialize(_current ?? new AppSettings(), JsonOpt));
            }
            catch { }
        }
    }
}

public sealed class HistoryService
{
    private static readonly object Lock = new();
    private static string File => Path.Combine(SettingsService.DataDir, "history.json");
    /// <summary>保留上限(条)与保留时长(天),超出即裁剪。</summary>
    private const int MaxEntries = 500;
    private const int MaxAgeDays = 90;

    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static void Add(string type, string title, string detail = "", long bytes = 0)
    {
        var list = LoadAll();
        list.Insert(0, new ActivityRecord { Type = type, Title = title, Detail = detail, Bytes = bytes });
        var cutoff = DateTime.Now.AddDays(-MaxAgeDays);
        list = list.Where(r => r.Time >= cutoff).ToList();
        if (list.Count > MaxEntries) list.RemoveRange(MaxEntries, list.Count - MaxEntries);
        lock (Lock)
        {
            try { System.IO.File.WriteAllText(File, JsonSerializer.Serialize(list, JsonOpt)); } catch { }
        }
    }

    public static List<ActivityRecord> LoadAll()
    {
        lock (Lock)
        {
            try
            {
                if (System.IO.File.Exists(File))
                    return JsonSerializer.Deserialize<List<ActivityRecord>>(System.IO.File.ReadAllText(File)) ?? new();
            }
            catch { }
            return new();
        }
    }

    public static void Clear()
    {
        lock (Lock)
        {
            try { if (System.IO.File.Exists(File)) System.IO.File.Delete(File); } catch { }
        }
    }
}
