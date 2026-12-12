using System;
using System.Threading.Tasks;
using Velopack;
using Velopack.Sources;

namespace NameDayMascot.Services;

/// <summary>一次更新检查的结果。CanAutoInstall=false 表示当前是便携版，只能打开发布页手动下载。</summary>
public readonly record struct UpdateCheckResult(
    bool HasUpdate,
    string Current,
    string Latest,
    string? ReleaseUrl,
    bool CanAutoInstall,
    string? Error);

/// <summary>
/// 更新入口：
///   1. 优先用 Velopack（安装版支持增量下载、自动替换并重启）；
///   2. 便携版或 Velopack 不可用时退回 GitHub Releases API，只提示新版本并打开发布页。
/// 所有失败都通过返回值表达，不向 UI 抛异常。
/// </summary>
public static class UpdateService
{
    private const string RepoUrl = "https://github.com/HBrOcean/NameDayMascot";

    public static async Task<UpdateCheckResult> CheckAsync()
    {
        try
        {
            var mgr = new UpdateManager(new GithubSource(RepoUrl, null, false));
            if (mgr.IsInstalled)
            {
                var update = await mgr.CheckForUpdatesAsync();
                string current = mgr.CurrentVersion?.ToString() ?? UpdateChecker.CurrentVersion;

                if (update == null)
                    return new UpdateCheckResult(false, current, "", null, true, null);

                string latest = update.TargetFullRelease.Version.ToString();
                return new UpdateCheckResult(true, current, latest, UpdateChecker.ReleasesUrl, true, null);
            }
        }
        catch (Exception ex)
        {
            // 开发目录、便携版、没有安装器元数据时都会走到这里，静默回退即可
            Logger.Log("[Update] Velopack 检查不可用，回退 GitHub API：" + ex.Message);
        }

        var r = await UpdateChecker.CheckAsync();
        return new UpdateCheckResult(r.HasUpdate, r.Current, r.Latest, r.Url, false, r.Error);
    }

    /// <summary>
    /// 下载并应用更新；成功后进程会退出并由 Velopack 重启。
    /// 返回 false 表示当前不是安装版，调用方应改为打开 release 页面。
    /// </summary>
    public static async Task<bool> DownloadAndApplyAsync(IProgress<int>? progress = null)
    {
        try
        {
            var mgr = new UpdateManager(new GithubSource(RepoUrl, null, false));
            if (!mgr.IsInstalled) return false;

            var update = await mgr.CheckForUpdatesAsync();
            if (update == null) return false;

            await mgr.DownloadUpdatesAsync(update, p => progress?.Report(p));
            mgr.ApplyUpdatesAndRestart(update.TargetFullRelease);
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("[Update] 下载/安装更新失败", ex);
            return false;
        }
    }
}
