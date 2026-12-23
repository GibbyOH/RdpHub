using RdpHub.Core.Sessions;

namespace RdpHub.Core.Tests.Sessions;

public sealed class RdpSignInFailuresTests
{
    [Theory]
    [InlineData(2055, true)]  // Login failed.
    [InlineData(2567, false)] // No such user.
    [InlineData(2823, false)] // Disabled.
    [InlineData(3335, false)] // Locked out.
    [InlineData(3591, false)] // Account expired.
    [InlineData(3847, false)] // Password expired.
    public void SignInFailures_AskAgain_ButOnlyAWrongPasswordIsForgotten(int reason, bool forget)
    {
        Assert.True(RdpSignInFailures.IsSignInFailure(reason));
        Assert.Equal(forget, RdpSignInFailures.IsWrongPassword(reason));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(2825)]
    [InlineData(-7)]
    public void OtherEndings_AreNotSignInFailures(int reason)
    {
        Assert.False(RdpSignInFailures.IsSignInFailure(reason));
        Assert.False(RdpSignInFailures.IsWrongPassword(reason));
    }
}
