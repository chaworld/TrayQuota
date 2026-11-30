using OpenUsage.Core.Localization;
using Xunit;

namespace OpenUsage.Core.Tests;

public class ZhTests
{
    [Theory]
    [InlineData("Session", "工作階段")]
    [InlineData("On-demand", "隨用隨付")]
    [InlineData("Claude Weekly", "Claude 每週")]
    [InlineData("OpenRouter API Key", "OpenRouter API 金鑰")]
    [InlineData("Last 7 Days", "近 7 天")]
    [InlineData("Amp device sign-in was denied.", "Amp 裝置登入遭拒絕。")]
    [InlineData("OpenRouter Account", "OpenRouter 帳號")]
    [InlineData("Sonnet", "Sonnet")]
    public void Translates(string english, string expected) => Assert.Equal(expected, Zh.T(english));

    [Fact]
    public void UnknownPassesThrough() => Assert.Equal("Totally unknown text", Zh.T("Totally unknown text"));
}
