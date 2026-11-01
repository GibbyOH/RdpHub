namespace RdpHub.Core.Agent;

/// <summary>What RDP Hub does when an agent asks for something.</summary>
public enum AgentPermission
{
    /// <summary>Refused: the agent is told it's turned off in RDP Hub's settings.</summary>
    Off,

    /// <summary>RDP Hub shows the request and waits for the user to approve or deny it.</summary>
    Ask,

    /// <summary>Done straight away (and written to the agent log).</summary>
    Allow,
}

/// <summary>The kinds of things an agent can ask RDP Hub to do, each with its own setting.</summary>
public enum AgentCapability
{
    ViewPcs,
    ViewSignedInUsers,
    OpenSessions,
    RunSavedScripts,
    RunPowerShell,
    RestartAndShutDown,
    SignOutAndMessage,
    Wake,
    EditLibrary,
    ViewSessionScreens,
    ControlSessions,
    RecordSessions,
}

/// <summary>
/// The user's per-capability choices. Defaults: looking is allowed, opening session tabs is allowed (the user still
/// signs in), and everything that changes a PC or the library asks first, as does seeing, using or recording an open session.
/// </summary>
public sealed record AgentPermissions
{
    public AgentPermission ViewPcs { get; init; } = AgentPermission.Allow;
    public AgentPermission ViewSignedInUsers { get; init; } = AgentPermission.Allow;
    public AgentPermission OpenSessions { get; init; } = AgentPermission.Allow;
    public AgentPermission RunSavedScripts { get; init; } = AgentPermission.Ask;
    public AgentPermission RunPowerShell { get; init; } = AgentPermission.Ask;
    public AgentPermission RestartAndShutDown { get; init; } = AgentPermission.Ask;
    public AgentPermission SignOutAndMessage { get; init; } = AgentPermission.Ask;
    public AgentPermission Wake { get; init; } = AgentPermission.Ask;
    public AgentPermission EditLibrary { get; init; } = AgentPermission.Ask;
    public AgentPermission ViewSessionScreens { get; init; } = AgentPermission.Ask;
    public AgentPermission ControlSessions { get; init; } = AgentPermission.Ask;
    public AgentPermission RecordSessions { get; init; } = AgentPermission.Ask;

    public AgentPermission For(AgentCapability capability) => capability switch
    {
        AgentCapability.ViewPcs => ViewPcs,
        AgentCapability.ViewSignedInUsers => ViewSignedInUsers,
        AgentCapability.OpenSessions => OpenSessions,
        AgentCapability.RunSavedScripts => RunSavedScripts,
        AgentCapability.RunPowerShell => RunPowerShell,
        AgentCapability.RestartAndShutDown => RestartAndShutDown,
        AgentCapability.SignOutAndMessage => SignOutAndMessage,
        AgentCapability.Wake => Wake,
        AgentCapability.EditLibrary => EditLibrary,
        AgentCapability.ViewSessionScreens => ViewSessionScreens,
        AgentCapability.ControlSessions => ControlSessions,
        AgentCapability.RecordSessions => RecordSessions,
        _ => AgentPermission.Off,
    };

    public AgentPermissions With(AgentCapability capability, AgentPermission permission) => capability switch
    {
        AgentCapability.ViewPcs => this with { ViewPcs = permission },
        AgentCapability.ViewSignedInUsers => this with { ViewSignedInUsers = permission },
        AgentCapability.OpenSessions => this with { OpenSessions = permission },
        AgentCapability.RunSavedScripts => this with { RunSavedScripts = permission },
        AgentCapability.RunPowerShell => this with { RunPowerShell = permission },
        AgentCapability.RestartAndShutDown => this with { RestartAndShutDown = permission },
        AgentCapability.SignOutAndMessage => this with { SignOutAndMessage = permission },
        AgentCapability.Wake => this with { Wake = permission },
        AgentCapability.EditLibrary => this with { EditLibrary = permission },
        AgentCapability.ViewSessionScreens => this with { ViewSessionScreens = permission },
        AgentCapability.ControlSessions => this with { ControlSessions = permission },
        AgentCapability.RecordSessions => this with { RecordSessions = permission },
        _ => this,
    };

    /// <summary>Kinds that act on an open, signed-in session tab rather than on a PC.</summary>
    public static bool IsAboutOpenSession(AgentCapability capability) =>
        capability is AgentCapability.ViewSessionScreens or AgentCapability.ControlSessions or AgentCapability.RecordSessions;

    /// <summary>Plain-language label for the Settings window.</summary>
    public static string Describe(AgentCapability capability) => capability switch
    {
        AgentCapability.ViewPcs => "See saved PCs, groups and online status",
        AgentCapability.ViewSignedInUsers => "See who is signed in to a PC",
        AgentCapability.OpenSessions => "Open session tabs",
        AgentCapability.RunSavedScripts => "Run scripts from the script library",
        AgentCapability.RunPowerShell => "Run any PowerShell it writes",
        AgentCapability.RestartAndShutDown => "Restart and shut down PCs",
        AgentCapability.SignOutAndMessage => "Sign users out and send them messages",
        AgentCapability.Wake => "Wake PCs and start VMs",
        AgentCapability.EditLibrary => "Add, move and rename PCs and groups",
        AgentCapability.ViewSessionScreens => "See what's on screen in open sessions",
        AgentCapability.ControlSessions => "Use the keyboard and mouse in open sessions",
        AgentCapability.RecordSessions => "Record open sessions to video files",
        _ => capability.ToString(),
    };
}
