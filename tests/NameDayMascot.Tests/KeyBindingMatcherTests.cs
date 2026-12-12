using NameDayMascot.Services;
using Xunit;

namespace NameDayMascot.Tests;

public class KeyBindingMatcherTests
{
    [Fact]
    public void Matches_CtrlDigit()
    {
        Assert.True(KeyBindingMatcher.Matches(
            "Ctrl+Vc1", new KeyEvent("Vc1", Ctrl: true, Alt: false, Shift: false)));
    }

    [Fact]
    public void Matches_IsCaseInsensitive_ForKeyAndModifier()
    {
        Assert.True(KeyBindingMatcher.Matches(
            "ctrl+vca", new KeyEvent("VcA", Ctrl: true, Alt: false, Shift: false)));
        Assert.True(KeyBindingMatcher.Matches(
            "CTRL+SHIFT+VCA", new KeyEvent("VcA", Ctrl: true, Alt: false, Shift: true)));
    }

    [Fact]
    public void Matches_RequiresExactModifierSet()
    {
        // 配置 Ctrl+Vc1 时，多按 Shift 不应触发
        Assert.False(KeyBindingMatcher.Matches(
            "Ctrl+Vc1", new KeyEvent("Vc1", Ctrl: true, Alt: false, Shift: true)));
        // 配置 Ctrl+Shift+VcA 时，少按 Shift 也不应触发
        Assert.False(KeyBindingMatcher.Matches(
            "Ctrl+Shift+VcA", new KeyEvent("VcA", Ctrl: true, Alt: false, Shift: false)));
    }

    [Fact]
    public void Matches_PlainKey_RequiresNoModifiers()
    {
        Assert.True(KeyBindingMatcher.Matches(
            "VcF1", new KeyEvent("VcF1", Ctrl: false, Alt: false, Shift: false)));
        Assert.False(KeyBindingMatcher.Matches(
            "VcF1", new KeyEvent("VcF1", Ctrl: true, Alt: false, Shift: false)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+v")]
    [InlineData("Ctrl+1")]
    [InlineData("1")]
    public void Matches_RejectsMalformedSpec(string spec)
    {
        Assert.False(KeyBindingMatcher.Matches(
            spec, new KeyEvent("Vc1", Ctrl: true, Alt: false, Shift: false)));
    }

    [Theory]
    [InlineData("Vc1", true)]
    [InlineData("VcF1", true)]
    [InlineData("Ctrl+Vc1", true)]
    [InlineData("Ctrl+Shift+VcA", true)]
    [InlineData("CTRL+ALT+VcSpace", true)]
    [InlineData("Ctrl+v", false)]
    [InlineData("Ctrl+1", false)]
    [InlineData("Ctrl+", false)]
    [InlineData("V", false)]
    public void IsValidSpec_ChecksShape(string spec, bool expected)
    {
        Assert.Equal(expected, KeyBindingMatcher.IsValidSpec(spec));
    }
}
