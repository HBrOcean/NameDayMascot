using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NameDayMascot.Services;

/// <summary>
/// 角色语音索引。
///
/// 目录约定（和 UTTU 源站的结构一致）：
///     Assets/characters/{角色ID}/voice/{语言}/{文件名}.ogg
/// 语言固定四种：en / zh / jp / kr。
///
/// 语音属于可选装饰：目录不存在、文件为空、格式不对，都只是安静地少一个功能，
/// 不抛异常、不弹窗 —— 桌宠该动还是动。
/// </summary>
public static class VoiceCatalog
{
    /// <summary>支持的语音语言，顺序即设置面板里的排列顺序。</summary>
    public static readonly string[] Languages = { "en", "zh", "jp", "kr" };

    public static string DisplayName(string lang) => lang switch
    {
        "en" => "English",
        "zh" => "中文",
        "jp" => "日本語",
        "kr" => "한국어",
        _ => lang,
    };

    // 角色ID|语言 → 文件列表。换素材时调 Invalidate 清掉。
    private static readonly Dictionary<string, List<string>> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>该角色该语言的语音目录；不存在返回 null。</summary>
    public static string? DirOf(string characterId, string lang)
    {
        if (string.IsNullOrWhiteSpace(characterId) || string.IsNullOrWhiteSpace(lang)) return null;

        string? own = TryDir(characterId, lang);
        if (own != null) return own;

        // 语音按「角色」共用，不按「装束」重复存。
        // 311801 / 311802 / 311803 是同一个角色的三套装束，语音只在其中一套目录下，
        // 所以找不到自己的就去找同前 4 位的兄弟目录 —— 换装束时声音保持一致。
        string prefix = characterId.Length >= 4 ? characterId[..4] : characterId;

        foreach (string root in SkinCatalog.RootCandidates())
        {
            try
            {
                if (!Directory.Exists(root)) continue;

                var siblings = Directory.GetDirectories(root)
                    .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase);

                foreach (string sub in siblings)
                {
                    string name = Path.GetFileName(sub);
                    if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;

                    string cand = Path.Combine(sub, "voice", lang);
                    if (Directory.Exists(cand)) return cand;
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"[Voice] 回退查找语音目录失败 {root}", ex);
            }
        }

        return null;
    }

    private static string? TryDir(string characterId, string lang)
    {
        string? charDir = SkinCatalog.DirOf(characterId);
        if (charDir == null) return null;

        string dir = Path.Combine(charDir, "voice", lang);
        return Directory.Exists(dir) ? dir : null;
    }

    /// <summary>
    /// 该角色该语言下的语音文件（已排序）。
    /// kind 为 Any 时返回全部；Daily / Battle 时按文件名过滤。
    /// </summary>
    public static List<string> FilesOf(string characterId, string lang, VoiceKind kind = VoiceKind.Any)
    {
        string key = characterId + "|" + lang;
        if (!_cache.TryGetValue(key, out var all))
        {
            all = new List<string>();
            try
            {
                string? dir = DirOf(characterId, lang);
                if (dir != null)
                {
                    all.AddRange(Directory.GetFiles(dir, "*.ogg", SearchOption.TopDirectoryOnly));
                    all.Sort(StringComparer.OrdinalIgnoreCase);
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"[Voice] 扫描语音目录失败 ({characterId}/{lang})", ex);
            }
            _cache[key] = all;
        }

        if (kind == VoiceKind.Any) return all;

        // 分类完全按源站命名：fightingvoc / skill 归战斗，其余（mainvoc 等）归日常
        return all.Where(f => Classify(f) == kind).ToList();
    }

    internal static VoiceKind Classify(string file)
    {
        string n = Path.GetFileName(file);
        return n.Contains("fightingvoc", StringComparison.OrdinalIgnoreCase)
               || n.Contains("skill", StringComparison.OrdinalIgnoreCase)
               || n.Contains("battle", StringComparison.OrdinalIgnoreCase)
            ? VoiceKind.Battle
            : VoiceKind.Daily;
    }

    /// <summary>
    /// 读某条语音对应的台词文本：同目录、同名的 .txt（UTF-8，由 fetch_voice.py 顺带下载）。
    /// 没有就返回空串 —— 气泡逻辑据此决定要不要显示。
    /// </summary>
    public static string LineOf(string oggPath)
    {
        try
        {
            string txt = Path.ChangeExtension(oggPath, ".txt");
            if (!File.Exists(txt)) return "";
            string line = File.ReadAllText(txt).Trim();
            return line.Length > 120 ? line[..120] + "…" : line;   // 太长会撑爆气泡
        }
        catch
        {
            return "";
        }
    }

    /// <summary>该角色实际有语音的语言（用于设置面板标注「该皮肤无此语言」）。</summary>
    public static List<string> AvailableLanguages(string characterId) =>
        Languages.Where(l => FilesOf(characterId, l).Count > 0).ToList();

    public static bool HasAny(string characterId) => AvailableLanguages(characterId).Count > 0;

    /// <summary>素材可能变了（重新下载语音后），清缓存。</summary>
    public static void Invalidate() => _cache.Clear();
}
