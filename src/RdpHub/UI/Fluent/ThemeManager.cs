using System.Runtime.InteropServices;
using Microsoft.Win32;
using RdpHub.Core.Models;

namespace RdpHub.UI.Fluent;

/// <summary>
/// Holds the active palette and keeps it in step with Windows: light/dark mode and the accent colour.
/// Controls read <see cref="Current"/> when they paint, so a theme change only needs a repaint.
/// </summary>
public static class ThemeManager
{
    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmWindowCornerPreference = 33;
    private const int DwmBorderColor = 34;
    private const int DwmCaptionColor = 35;
    private const int DwmTextColor = 36;
    private const int CornerRound = 2;
    private static readonly Color DefaultAccent = Color.FromArgb(0x00, 0x78, 0xD4);

    private static ThemeMode _mode = ThemeMode.System;
    private static bool _listening;
    private static SynchronizationContext? _ui;

    public static Palette Current { get; private set; } = Palette.Dark(DefaultAccent);

    public static event EventHandler? Changed;

    public static void SetMode(ThemeMode mode)
    {
        _mode = mode;
        _ui ??= SynchronizationContext.Current;
        if (!_listening)
        {
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            _listening = true;
        }
        Refresh();
    }

    /// <summary>Re-reads the Windows setting and accent colour; raises <see cref="Changed"/> if anything differs.</summary>
    public static void Refresh()
    {
        var dark = _mode switch
        {
            ThemeMode.Dark => true,
            ThemeMode.Light => false,
            _ => !WindowsUsesLightTheme(),
        };
        var accent = WindowsAccentColor();
        var next = dark ? Palette.Dark(accent) : Palette.Light(accent);
        if (next == Current)
        {
            return;
        }
        Current = next;
        foreach (Form form in Application.OpenForms)
        {
            ApplyWindowChrome(form);
            form.Invalidate(invalidateChildren: true);
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Colours the native title bar to match the window and asks for Windows 11 rounded corners.</summary>
    public static void ApplyWindowChrome(Form form)
    {
        if (!form.IsHandleCreated)
        {
            form.HandleCreated -= OnFormHandleCreated;
            form.HandleCreated += OnFormHandleCreated;
            return;
        }
        var p = Current;
        var dark = p.IsDark ? 1 : 0;
        var corner = CornerRound;
        var caption = ToColorRef(p.Base);
        var text = ToColorRef(p.Text);
        var border = ToColorRef(p.Stroke);
        // Each attribute is best-effort: older Windows versions just ignore what they don't support.
        _ = DwmSetWindowAttribute(form.Handle, DwmUseImmersiveDarkMode, ref dark, sizeof(int));
        _ = DwmSetWindowAttribute(form.Handle, DwmWindowCornerPreference, ref corner, sizeof(int));
        _ = DwmSetWindowAttribute(form.Handle, DwmCaptionColor, ref caption, sizeof(int));
        _ = DwmSetWindowAttribute(form.Handle, DwmTextColor, ref text, sizeof(int));
        _ = DwmSetWindowAttribute(form.Handle, DwmBorderColor, ref border, sizeof(int));
    }

    /// <summary>Dark or light native scroll bars for a standard control.</summary>
    public static void ApplyControlTheme(Control control)
    {
        if (!control.IsHandleCreated)
        {
            control.HandleCreated += (_, _) => ApplyControlTheme(control);
            return;
        }
        _ = SetWindowTheme(control.Handle, Current.IsDark ? "DarkMode_Explorer" : "Explorer", null);
    }

    private static void OnFormHandleCreated(object? sender, EventArgs e)
    {
        if (sender is Form form)
        {
            ApplyWindowChrome(form);
        }
    }

    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
        {
            // SystemEvents fires on its own thread; theme work belongs on the UI thread. Never throw here:
            // SystemEvents would drop the handler and theme tracking would stop.
            _ui?.Post(_ =>
            {
                try
                {
                    Refresh();
                }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
                {
                    // A window was closing mid-refresh; the next change will catch up.
                }
            }, null);
        }
    }

    private static bool WindowsUsesLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
    }

    private static Color WindowsAccentColor()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
        if (key?.GetValue("AccentColor") is int abgr)
        {
            // Stored as 0xAABBGGRR.
            return Color.FromArgb(abgr & 0xFF, (abgr >> 8) & 0xFF, (abgr >> 16) & 0xFF);
        }
        return DefaultAccent;
    }

    private static int ToColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? appName, string? idList);
}
