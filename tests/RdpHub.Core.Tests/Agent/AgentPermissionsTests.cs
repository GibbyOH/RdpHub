using RdpHub.Core.Agent;
using RdpHub.Core.Models;
using RdpHub.Core.Storage;
using RdpHub.Core.Tests.Import;

namespace RdpHub.Core.Tests.Agent;

public sealed class AgentPermissionsTests
{
    [Fact]
    public void Defaults_LetAgentsLookButAskBeforeChangingAnything()
    {
        var p = new AgentPermissions();

        Assert.Equal(AgentPermission.Allow, p.For(AgentCapability.ViewPcs));
        Assert.Equal(AgentPermission.Allow, p.For(AgentCapability.OpenSessions));
        foreach (var change in new[] { AgentCapability.RunPowerShell, AgentCapability.RunSavedScripts, AgentCapability.RestartAndShutDown,
                     AgentCapability.SignOutAndMessage, AgentCapability.Wake, AgentCapability.EditLibrary,
                     AgentCapability.ViewSessionScreens, AgentCapability.ControlSessions, AgentCapability.RecordSessions })
        {
            Assert.Equal(AgentPermission.Ask, p.For(change));
        }
    }

    [Fact]
    public void With_ChangesOneCapabilityOnly_AndEveryCapabilityRoundTrips()
    {
        foreach (var capability in Enum.GetValues<AgentCapability>())
        {
            var changed = new AgentPermissions().With(capability, AgentPermission.Off);

            Assert.Equal(AgentPermission.Off, changed.For(capability));
            Assert.All(Enum.GetValues<AgentCapability>().Where(c => c != capability),
                other => Assert.Equal(new AgentPermissions().For(other), changed.For(other)));
            Assert.False(string.IsNullOrWhiteSpace(AgentPermissions.Describe(capability)));
        }
    }

    [Fact]
    public void AgentSettings_DefaultToOff_AndSaveAsNames()
    {
        using var dir = new TempDirectory();
        var store = new JsonFileStore<AppSettings>(Path.Combine(dir.Path, "settings.json"), () => new AppSettings());

        Assert.False(new AppSettings().AgentServerEnabled);
        Assert.False(new AppSettings().AgentAllowNetwork);
        store.Save(new AppSettings { AgentServerEnabled = true, AgentAllowedNetworks = new[] { "192.168.50.0/24" },
            AgentPermissions = new AgentPermissions { RunPowerShell = AgentPermission.Off } });

        var loaded = store.Load();
        Assert.True(loaded.AgentServerEnabled);
        Assert.Equal(AgentPermission.Off, loaded.AgentPermissions.RunPowerShell);
        Assert.Equal(AgentPermission.Ask, loaded.AgentPermissions.RestartAndShutDown);
        Assert.Contains("\"runPowerShell\": \"Off\"", File.ReadAllText(store.FilePath));
    }
}
