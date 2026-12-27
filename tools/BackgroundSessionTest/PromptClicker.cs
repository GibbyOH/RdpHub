using System.Runtime.InteropServices;
using System.Text;

namespace RdpHub.BackgroundSessionTest;

/// <summary>Answers the RDP control's own "can't verify this PC" prompts in this program, as the user would, and lists what it saw.</summary>
internal sealed class PromptClicker : IDisposable
{
    private const uint BmClick = 0x00F5;
    private const string DialogClass = "#32770";
    private readonly System.Threading.Timer _timer;

    public PromptClicker() => _timer = new System.Threading.Timer(_ => Answer(), null, 500, 500);

    public void Dispose() => _timer.Dispose();

    private static void Answer() => EnumWindows((window, _) =>
    {
        GetWindowThreadProcessId(window, out var process);
        if (process == Environment.ProcessId && IsWindowVisible(window) && Text(window, GetClassName) == DialogClass)
        {
            GetWindowRect(window, out var place);
            var buttons = new List<(IntPtr Handle, string Text)>();
            EnumChildWindows(window, (child, _) =>
            {
                if (Text(child, GetClassName) == "Button") buttons.Add((child, Text(child, GetWindowText)));
                return true;
            }, IntPtr.Zero);
            Console.WriteLine($"      prompt “{Text(window, GetWindowText)}” at {place.Left},{place.Top}: {string.Join(" / ", buttons.Select(b => b.Text))}");
            var yes = buttons.FirstOrDefault(b => b.Text.Replace("&", "") is "Yes" or "Connect" or "OK");
            if (yes.Handle != IntPtr.Zero) PostMessage(yes.Handle, BmClick, IntPtr.Zero, IntPtr.Zero);
        }
        return true;
    }, IntPtr.Zero);

    private static string Text(IntPtr window, Func<IntPtr, StringBuilder, int, int> read)
    {
        var text = new StringBuilder(256);
        read(window, text, text.Capacity);
        return text.ToString();
    }

    private delegate bool EnumProc(IntPtr window, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int process);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out Rect rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder text, int size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int size);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
