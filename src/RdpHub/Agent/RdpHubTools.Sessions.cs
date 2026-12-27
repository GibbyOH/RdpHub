using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using RdpHub.Core.Agent;
using RdpHub.Core.Input;
using RdpHub.Platform;

namespace RdpHub.Agent;

/// <summary>
/// Tools for seeing and using an open session: a screenshot, then mouse and keyboard input placed in that
/// screenshot's pixels. Approving one request covers the same kind in that signed-in session for a few minutes
/// (AgentGrants), so the prompt says so up front.
/// </summary>
public sealed partial class RdpHubTools
{
    private const int MaxTypedChars = 2000;
    private const int MaxScrollNotches = 30;
    private const int TypedPreviewChars = 40;

    private static readonly string GrantMinutes = $"{AgentGrants.Duration.TotalMinutes:0} minutes";

    private static readonly string ScreenNote =
        $"Approving lets the agent see this session's screen for the next {GrantMinutes} without asking again. " +
        "Everything on screen is sent to the agent, including anything private that's showing.";

    private static readonly string ControlNote =
        $"Approving lets the agent use the keyboard and mouse in this session, and see its screen, for the next {GrantMinutes} " +
        "without asking again. With them it can do anything you could do in the session, including running commands. " +
        "Denying any agent request ends its approvals.";

    [McpServerTool(Name = "screenshot_session", ReadOnly = true),
     Description("Takes a picture of an open, signed-in session's remote desktop. Works in the background: the user's own tab stays in front. Large desktops are scaled down; " +
                 "give click, drag and scroll points in this picture's pixels. Take a new one after the desktop changes size.")]
    public async Task<CallToolResult> ScreenshotSession([Description("PC name or address of an open session (see list_open_sessions).")] string pc)
    {
        var target = Find(pc);
        await Authorize(AgentCapability.ViewSessionScreens, $"See the screen of the session to {AgentText.Label(target)} for {GrantMinutes}", ScreenNote, target);
        var shot = await host.DriveSessionAsync(target, Client, SessionUse.Look, d => Task.FromResult(d.Screenshot(Client)), Aborted);
        var info = Serialize(new
        {
            pc = target.Title,
            address = target.Address,
            width = shot.Image.Width,
            height = shot.Image.Height,
            desktopWidth = shot.Desktop.Width,
            desktopHeight = shot.Desktop.Height,
        });
        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = info }, ImageContentBlock.FromBytes(shot.Png, "image/png")],
        };
    }

    [McpServerTool(Name = "click", Destructive = true, OpenWorld = true),
     Description("Clicks in an open session at a point on the latest screenshot_session picture.")]
    public Task<string> Click(
        [Description("PC name or address of an open session.")] string pc,
        [Description("X in screenshot pixels.")] int x,
        [Description("Y in screenshot pixels.")] int y,
        [Description("left, right or middle.")] string button = "left",
        [Description("1 for a click, 2 for a double-click.")] int clicks = 1)
    {
        var which = ParseButton(button);
        if (clicks is < 1 or > 3) throw new McpException("clicks must be 1, 2 or 3.");
        var what = clicks == 2 ? "Double-click" : which == MouseButton.Left ? "Click" : $"{which.ToString().ToLowerInvariant()}-click";
        return Control(pc, $"{what} at ({x}, {y})",
            async (d, ct) => { await d.ClickAsync(At(d, x, y), which, clicks, ct); return $"{what}ed at ({x}, {y})."; });
    }

    [McpServerTool(Name = "move_mouse", OpenWorld = true), Description("Moves the mouse in an open session to a point on the latest screenshot (to hover).")]
    public Task<string> MoveMouse(
        [Description("PC name or address of an open session.")] string pc,
        [Description("X in screenshot pixels.")] int x,
        [Description("Y in screenshot pixels.")] int y) =>
        Control(pc, $"Move the mouse to ({x}, {y})", async (d, ct) => { await d.MoveMouseAsync(At(d, x, y), ct); return $"Moved to ({x}, {y})."; });

    [McpServerTool(Name = "drag", Destructive = true, OpenWorld = true), Description("Drags with the left button held, between two points on the latest screenshot.")]
    public Task<string> Drag(
        [Description("PC name or address of an open session.")] string pc,
        [Description("Start X in screenshot pixels.")] int fromX,
        [Description("Start Y in screenshot pixels.")] int fromY,
        [Description("End X in screenshot pixels.")] int toX,
        [Description("End Y in screenshot pixels.")] int toY) =>
        Control(pc, $"Drag from ({fromX}, {fromY}) to ({toX}, {toY})",
            async (d, ct) => { await d.DragAsync(At(d, fromX, fromY), At(d, toX, toY), ct); return $"Dragged to ({toX}, {toY})."; });

    [McpServerTool(Name = "scroll", OpenWorld = true), Description("Turns the mouse wheel over a point on the latest screenshot.")]
    public Task<string> Scroll(
        [Description("PC name or address of an open session.")] string pc,
        [Description("X in screenshot pixels.")] int x,
        [Description("Y in screenshot pixels.")] int y,
        [Description("Wheel notches: positive scrolls down, negative scrolls up.")] int notches)
    {
        if (notches is 0 or > MaxScrollNotches or < -MaxScrollNotches)
        {
            throw new McpException($"notches must be 1 to {MaxScrollNotches}, or -1 to -{MaxScrollNotches}.");
        }
        var way = notches > 0 ? "down" : "up";
        return Control(pc, $"Scroll {way} {Math.Abs(notches)} at ({x}, {y})",
            async (d, ct) => { await d.ScrollAsync(At(d, x, y), notches, ct); return $"Scrolled {way}."; });
    }

    [McpServerTool(Name = "type_text", Destructive = true, OpenWorld = true),
     Description("Types text into whatever has focus in an open session. New lines press Enter. Uses this PC's keyboard layout. Never use it for passwords.")]
    public Task<string> TypeText(
        [Description("PC name or address of an open session.")] string pc,
        [Description("The text to type (up to 2000 characters).")] string text)
    {
        if (string.IsNullOrEmpty(text)) throw new McpException("The text is empty.");
        if (text.Length > MaxTypedChars) throw new McpException($"The text is too long (over {MaxTypedChars} characters). Type it in parts.");
        // Control characters would type as Ctrl+letter shortcuts; key combinations go through press_keys instead.
        if (text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
        {
            throw new McpException("The text contains control characters. Use press_keys for key combinations.");
        }
        var preview = text.Length <= TypedPreviewChars ? text : text[..TypedPreviewChars] + "…";
        return Control(pc, $"Type {text.Length} characters (“{preview}”)",
            async (d, ct) => { await d.TypeAsync(text, ct); return $"Typed {text.Length} characters."; }, text);
    }

    [McpServerTool(Name = "press_keys", Destructive = true, OpenWorld = true),
     Description("Presses a key or key combination in an open session, such as enter, esc, tab, ctrl+s, alt+f4, win+r or ctrl+shift+esc.")]
    public Task<string> PressKeys(
        [Description("PC name or address of an open session.")] string pc,
        [Description("Keys joined by +, modifiers first (ctrl, alt, shift, win).")] string keys)
    {
        KeyChord chord;
        try
        {
            chord = KeyChord.Parse(keys);
        }
        catch (FormatException ex)
        {
            throw new McpException(ex.Message);
        }
        var name = keys.Trim().ToLowerInvariant();
        return Control(pc, $"Press {name}", async (d, ct) => { await d.PressAsync(chord, ct); return $"Pressed {name}."; });
    }

    /// <summary>Checks the user's say-so for input in this session, then runs <paramref name="run"/> in it.</summary>
    private async Task<string> Control(string pc, string action, Func<ISessionDriver, CancellationToken, Task<string>> run, string? typed = null)
    {
        var target = Find(pc);
        var details = typed is null ? ControlNote : $"{ControlNote}\n\nText to type:\n{typed}";
        await Authorize(AgentCapability.ControlSessions,
            $"Control the session to {AgentText.Label(target)} (keyboard, mouse and screen) for {GrantMinutes}, starting with: {action}", details, target);
        var aborted = Aborted;
        return await host.DriveSessionAsync(target, Client, SessionUse.Control, d => run(d, aborted), aborted);
    }

    /// <summary>A point on this agent's latest screenshot, on the desktop. Refused if the desktop has changed size since.</summary>
    private Point At(ISessionDriver session, int x, int y)
    {
        var desktop = session.DesktopSize;
        if (session.PicturedSize(Client) is not { } pictured)
        {
            throw new McpException("Take a screenshot_session first, then give points in its pixels.");
        }
        if (pictured != desktop)
        {
            throw new McpException("The session's desktop changed size since the last screenshot. Take a new screenshot_session.");
        }
        var (dx, dy) = AgentScreen.ToDesktop(x, y, desktop.Width, desktop.Height);
        return new Point(dx, dy);
    }

    private static MouseButton ParseButton(string? button) => (button ?? "left").Trim().ToLowerInvariant() switch
    {
        "left" => MouseButton.Left,
        "right" => MouseButton.Right,
        "middle" => MouseButton.Middle,
        _ => throw new McpException($"“{button}” isn't a mouse button. Use left, right or middle."),
    };
}
