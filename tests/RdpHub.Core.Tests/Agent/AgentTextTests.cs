using RdpHub.Core.Agent;
using RdpHub.Core.Models;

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

    [Fact]
    public void LoneCarriageReturn_IsShownAndCountedAsALineBreak()
    {
        // PowerShell ends the comment at the CR and runs what follows; a text box would draw it all as one comment line.
        const string script = "# list disks\rRemove-Item C:\\Data -Recurse";

        Assert.Equal("# list disks\nRemove-Item C:\\Data -Recurse", AgentText.ForBlock(script));
        Assert.Equal("# list disks\nRemove-Item C:\\Data -Recurse", AgentText.NormalizeLineBreaks(script));
        Assert.StartsWith("2 lines", AgentText.Size(script));
        Assert.Equal("a\n\r\nb\n", AgentText.NormalizeLineBreaks("a\r\r\nb\r"));
    }

    [Theory]
    [InlineData("\u200B", "[U+200B]")]     // Zero-width space.
    [InlineData("\u2028", "[U+2028]")]     // Line separator.
    [InlineData("\u0085", "[U+0085]")]     // Next line.
    [InlineData("\u00AD", "[U+00AD]")]     // Soft hyphen.
    [InlineData("\u2800", "[U+2800]")]     // Braille blank.
    [InlineData("\uFE00", "[U+FE00]")]     // Variation selector.
    [InlineData("\uFE0F", "[U+FE0F]")]     // The emoji one, but not after an emoji.
    [InlineData("\u3164", "[U+3164]")]     // Hangul filler, drawn as nothing.
    [InlineData("\U000E0041", "[U+E0041]")] // Tag letter, outside the basic plane.
    public void InvisibleCharacters_AreMarkedAndWarnedAbout(string hidden, string marker)
    {
        Assert.Equal($"a{marker}b", AgentText.ForBlock($"a{hidden}b"));
        Assert.True(AgentText.HasHiddenCharacters($"a{hidden}b"));
    }

    [Fact]
    public void OrdinaryText_IsUntouched()
    {
        const string text = "Write-Host 'Größe: 5 €, 日本語 🚀 ⚠️'";

        Assert.Equal(text, AgentText.ForBlock(text));
        Assert.False(AgentText.HasHiddenCharacters(text));
    }

    [Theory]
    [InlineData("Lab printer 2", true)]
    [InlineData("Lab\nprinter", false)]
    [InlineData("DC\u200B01", false)]
    public void IsPlainName_RefusesNamesThatCouldDisguiseAPc(string name, bool expected)
    {
        Assert.Equal(expected, AgentText.IsPlainName(name));
    }

    [Fact]
    public void ForTargets_MarksPcsAnAgentAdded()
    {
        var pc = new Connection { Host = "x01.contoso.com", DisplayName = "X", Source = ConnectionSource.AddedByAgent };

        Assert.Equal("x01.contoso.com [added by an agent] (X)", AgentText.ForTargets(new[] { pc }));
    }

    [Fact]
    public void ForTargets_NamesEveryPc_AddressFirst()
    {
        var pcs = Enumerable.Range(1, 12).Select(i => new Connection { DisplayName = $"PC {i}", Host = $"pc{i}.contoso.com" }).ToArray();

        var lines = AgentText.ForTargets(pcs).Split('\n');

        Assert.Equal(12, lines.Length);
        Assert.Equal("pc12.contoso.com (PC 12)", lines[11]);
        Assert.StartsWith("12 PCs (PC 1 (pc1.contoso.com), ", AgentText.Names(pcs));
    }

    [Fact]
    public void ForTargets_ANameCannotHideTheAddressOrAddALine()
    {
        var pc = new Connection { DisplayName = "Lab\nprinter " + new string('x', 500), Host = "dc01.contoso.com" };

        var shown = AgentText.ForTargets(new[] { pc });

        Assert.StartsWith("dc01.contoso.com (Lab printer", shown);
        Assert.DoesNotContain('\n', shown);
    }
}
