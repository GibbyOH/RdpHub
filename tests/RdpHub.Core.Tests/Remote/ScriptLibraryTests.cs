using RdpHub.Core.Models;
using RdpHub.Core.Remote;

namespace RdpHub.Core.Tests.Remote;

public sealed class ScriptLibraryTests
{
    private static readonly CommandSnippet[] Mine =
    {
        new("Certificates expiring in 60 days", "Get-ChildItem Cert:\\LocalMachine\\My"),
        new("Who is signed in", "quser"),
    };

    [Fact]
    public void Save_AddsANewScriptAtTheEnd()
    {
        var saved = ScriptLibrary.Save(Mine, originalName: null, new CommandSnippet("Spooler", "Get-Service Spooler"));

        Assert.Equal(new[] { "Certificates expiring in 60 days", "Who is signed in", "Spooler" }, saved.Select(s => s.Name));
    }

    [Fact]
    public void Save_RenamesAndEditsInPlace()
    {
        var saved = ScriptLibrary.Save(Mine, "Certificates expiring in 60 days", new CommandSnippet("Certificates expiring in 30 days", "dir cert:"));

        Assert.Equal("Certificates expiring in 30 days", saved[0].Name);
        Assert.Equal("dir cert:", saved[0].Script);
        Assert.Equal(2, saved.Count);
        Assert.Equal("Get-ChildItem Cert:\\LocalMachine\\My", Mine[0].Script); // The input list is untouched.
    }

    [Fact]
    public void Save_NormalizesLineEndingsAndTrimsTheName()
    {
        var saved = ScriptLibrary.Save(Array.Empty<CommandSnippet>(), null, new CommandSnippet("  Two lines  ", "a\r\nb\r\n"));

        Assert.Equal("Two lines", saved[0].Name);
        Assert.Equal("a\nb", saved[0].Script);
    }

    [Fact]
    public void Delete_RemovesByNameIgnoringCase()
    {
        var left = ScriptLibrary.Delete(Mine, "WHO IS SIGNED IN");

        Assert.Equal("Certificates expiring in 60 days", Assert.Single(left).Name);
    }

    [Theory]
    [InlineData("", "quser", null, "Give the script a name.")]
    [InlineData("New one", "   ", null, "The script is empty.")]
    [InlineData("who is signed in", "quser", null, "You already have a script called “Who is signed in”.")]
    [InlineData("Free disk space", "dir", null, "“Free disk space” is a built-in script. Pick another name.")]
    [InlineData("Who is signed in", "quser /server:x", "Who is signed in", null)]
    [InlineData("WHO IS SIGNED IN", "quser", "Who is signed in", null)]
    [InlineData("New one", "dir", null, null)]
    public void Validate_RequiresANameAScriptAndAUniqueName(string name, string script, string? originalName, string? error)
    {
        Assert.Equal(error, ScriptLibrary.Validate(name, script, Mine, RemoteScript.BuiltIn, originalName));
    }

    [Fact]
    public void Validate_RejectsOverlongNames()
    {
        Assert.NotNull(ScriptLibrary.Validate(new string('x', ScriptLibrary.MaxNameLength + 1), "dir", Mine, RemoteScript.BuiltIn, null));
    }

    [Fact]
    public void CopyName_PicksTheFirstFreeName()
    {
        var taken = new[] { "Free disk space", "Free disk space (copy)", "Free disk space (copy 2)" };

        Assert.Equal("Free disk space (copy 3)", ScriptLibrary.CopyName("Free disk space", taken));
        Assert.Equal("Uptime (copy)", ScriptLibrary.CopyName("Uptime", taken));
    }
}
