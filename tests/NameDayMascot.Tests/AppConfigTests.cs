using System.Text.Json;
using NameDayMascot.Config;
using Xunit;

namespace NameDayMascot.Tests;

public class AppConfigTests
{
    [Fact]
    public void DefaultBindings_AreTenUniqueCtrlBindings()
    {
        var bindings = AppConfig.CreateDefaultBindings();

        Assert.Equal(10, bindings.Count);
        Assert.All(bindings, b => Assert.StartsWith("Ctrl+Vc", b.Key));
        Assert.All(bindings, b => Assert.NotEmpty(b.Actions));
        Assert.Equal(bindings.Count, bindings.Select(b => b.Key).Distinct().Count());
    }

    [Fact]
    public void LoadFrom_MigratesTopmostFalseToFree()
    {
        var cfg = Load("""{"Topmost":false,"KeyBindings":[]}""");

        Assert.Equal("free", cfg.ZOrder);
        Assert.False(cfg.Topmost);
        // 没有有效绑定 → 自动补默认快捷键
        Assert.Equal(10, cfg.KeyBindings.Count);
    }

    [Fact]
    public void LoadFrom_MigratesTopmostTrueToTop()
    {
        var cfg = Load("""{"Topmost":true}""");

        Assert.Equal("top", cfg.ZOrder);
        Assert.Equal(10, cfg.KeyBindings.Count);
    }

    [Fact]
    public void LoadFrom_KeepsExplicitZOrder()
    {
        var cfg = Load("""{"Topmost":true,"ZOrder":"bottom"}""");

        Assert.Equal("bottom", cfg.ZOrder);
    }

    [Fact]
    public void LoadFrom_KeepsValidBindings()
    {
        var cfg = Load("""
            {
              "ZOrder": "free",
              "KeyBindings": [
                { "Key": "Ctrl+Vc1", "Actions": ["idle"], "Enabled": true }
              ]
            }
            """);

        Assert.Single(cfg.KeyBindings);
        Assert.Equal("Ctrl+Vc1", cfg.KeyBindings[0].Key);
        Assert.Equal(new[] { "idle" }, cfg.KeyBindings[0].Actions);
    }

    [Fact]
    public void LoadFrom_FallsBackOnBrokenJson()
    {
        var cfg = Load("{ this is not json");

        Assert.Equal(10, cfg.KeyBindings.Count);
        Assert.True(cfg.DefaultKeysApplied);
    }

    private static AppConfig Load(string json)
    {
        string path = Path.Combine(Path.GetTempPath(), "ndm-test-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, json);
            return ConfigStore.LoadFrom(path);
        }
        finally
        {
            try { File.Delete(path); } catch { /* ignore */ }
        }
    }
}
