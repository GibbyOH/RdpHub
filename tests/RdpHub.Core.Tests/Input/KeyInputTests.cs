using RdpHub.Core.Input;

namespace RdpHub.Core.Tests.Input;

public sealed class KeyInputTests
{
    [Theory]
    [InlineData("enter", new[] { 0x0D })]
    [InlineData("Ctrl+Shift+Esc", new[] { 0x11, 0x10, 0x1B })]
    [InlineData("win+r", new[] { 0x5B, 0x52 })]
    [InlineData("alt + F4", new[] { 0x12, 0x73 })]
    [InlineData("ctrl+5", new[] { 0x11, 0x35 })]
    [InlineData("PageDown", new[] { 0x22 })]
    [InlineData("win", new[] { 0x5B })]
    [InlineData("f1", new[] { 0x70 })]
    [InlineData("F24", new[] { 0x87 })]
    [InlineData("z", new[] { 0x5A })]
    [InlineData("0", new[] { 0x30 })]
    public void Parse_ReadsModifiersAndOneKey(string text, int[] expected)
    {
        Assert.Equal(expected, KeyChord.Parse(text).VirtualKeys);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ctrl+")]
    [InlineData("ctrl+ctrl+a")]
    [InlineData("a+b")]
    [InlineData("ctrl+banana")]
    [InlineData("ctrl+alt+shift+win+a")]
    [InlineData("f0")]
    [InlineData("f25")]
    [InlineData("é")]
    [InlineData(null)]
    public void Parse_RefusesWhatIsNotOneChord(string? text)
    {
        Assert.Throws<FormatException>(() => KeyChord.Parse(text!));
    }

    [Theory]
    [InlineData(0x25, true)]  // Left
    [InlineData(0x2E, true)]  // Delete
    [InlineData(0x5B, true)]  // Windows
    [InlineData(0x41, false)] // A
    [InlineData(0x0D, false)] // Enter (main keyboard)
    public void ExtendedKeys_AreMarked(int virtualKey, bool extended)
    {
        Assert.Equal(extended, KeyStrokes.IsExtended(virtualKey));
    }

    [Fact]
    public void Press_PutsKeysDownInOrder_AndUpInReverse()
    {
        var strokes = KeyStrokes.Press(new[] { 0x1D, 0x2A, 0x01 });

        Assert.Equal(new[] { 0x1D, 0x2A, 0x01, 0x01, 0x2A, 0x1D }, strokes.Select(s => s.KeyData));
        Assert.Equal(new[] { false, false, false, true, true, true }, strokes.Select(s => s.IsUp));
    }

    [Fact]
    public void KeyData_FlagsExtendedKeys()
    {
        Assert.Equal(0x4B | KeyStrokes.ExtendedFlag, KeyStrokes.KeyData(0x4B, extended: true));
        Assert.Equal(0x1E, KeyStrokes.KeyData(0x1E, extended: false));
    }

    [Fact]
    public void Batches_NeverSplitAKeyPress_AndStayWithinTheControlsLimit()
    {
        var presses = Enumerable.Range(0, 15).Select(i => KeyStrokes.Press(new[] { 0x2A, 0x10 + i })).ToArray();

        var batches = KeyStrokes.Batch(presses);

        Assert.All(batches, b => Assert.InRange(b.Count, 1, KeyStrokes.MaxPerCall));
        Assert.Equal(presses.SelectMany(p => p), batches.SelectMany(b => b));
        Assert.All(batches, b => Assert.Equal(0, b.Count % 4)); // Each press here is 4 strokes and stays whole.
    }

    [Fact]
    public void Batch_OfNothing_IsNoCalls_AndAnOversizedPressIsRefused()
    {
        Assert.Empty(KeyStrokes.Batch(Array.Empty<IReadOnlyList<KeyStroke>>()));
        var huge = Enumerable.Repeat(new KeyStroke(false, 0x1E), KeyStrokes.MaxPerCall + 1).ToArray();
        Assert.Throws<ArgumentException>(() => KeyStrokes.Batch(new[] { huge }));
    }
}
