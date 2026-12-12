using NameDayMascot.Services;
using Xunit;

namespace NameDayMascot.Tests;

public class VoiceCatalogTests
{
    [Theory]
    [InlineData("play_hero3118_fightingvoc_12.ogg", VoiceKind.Battle)]
    [InlineData("play_hero3118_skill_01.ogg", VoiceKind.Battle)]
    [InlineData("battle_intro.ogg", VoiceKind.Battle)]
    [InlineData("play_hero3118_mainvoc_12.ogg", VoiceKind.Daily)]
    [InlineData("/tmp/voice/mainvoc_1.ogg", VoiceKind.Daily)]
    public void Classify_SplitsBattleAndDaily(string file, VoiceKind expected)
    {
        Assert.Equal(expected, VoiceCatalog.Classify(file));
    }
}
