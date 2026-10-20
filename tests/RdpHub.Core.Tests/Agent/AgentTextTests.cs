using RdpHub.Core.Agent;

namespace RdpHub.Core.Tests.Agent;

public sealed class AgentTextTests
{
    [Fact]
    public void ForBlock_MarksNulAndBidiCharacters_SoNothingIsHidden()
    {
        var script = "Get-Date\0; Remove-Item C:\\ -Recurse\u202Etxt.exe";

        var shown = AgentText.ForBlock(script);

        Assert.Contains("[U+0000]", shown);
        Assert.Contains("[U+202E]", shown);
        Assert.Contains("Remove-Item", shown);
        Assert.DoesNotContain('\0', shown);
        Assert.True(AgentText.HasHiddenCharacters(script));
    }

    [Fact]
    public void ForBlock_KeepsLineBreaksAndTabs()
    {
        Assert.Equal("a\r\n\tb", AgentText.ForBlock("a\r\n\tb"));
        Assert.False(AgentText.HasHiddenCharacters("a\r\n\tb"));
    }

    [Fact]
    public void ForLine_FlattensAndCaps()
    {
        var shown = AgentText.ForLine("Rename DC01\nto " + new string('x', 500));

        Assert.DoesNotContain('\n', shown);
        Assert.Contains("characters)", shown);
        Assert.True(shown.Length < AgentText.MaxSummaryChars + 40);
    }

    [Theory]
    [InlineData("hostname", "1 line, 8 characters")]
    [InlineData("a\nb\nc", "3 lines, 5 characters")]
    public void Size_CountsLinesAndCharacters(string text, string expected)
    {
        Assert.Equal(expected, AgentText.Size(text));
    }
}
