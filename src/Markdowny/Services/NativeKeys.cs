using System.Runtime.InteropServices;
using Windows.System;

namespace Markdowny.Services;

/// <summary>
/// Presses keys as the keyboard would, through Windows' input queue, so they reach whatever has the
/// focus, a WebView2's browser process included (used by the self-test).
/// </summary>
internal static class NativeKeys
{
    private const uint InputKeyboard = 1;
    private const uint KeyUp = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    // MOUSEINPUT is the union's largest member: it sets the size SendInput checks.
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(nint window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint attach, uint attachTo, bool join);

    /// <summary>
    /// Brings <paramref name="window"/> to the front. Windows lets only the foreground process do
    /// that, so this joins the foreground window's input queue for the moment, and if that isn't
    /// enough, presses Alt first, which also lifts the lock. Returns whether it is in front.
    /// </summary>
    public static bool BringToFront(nint window)
    {
        if (GetForegroundWindow() == window) return true;
        var foreground = GetForegroundWindow();
        var theirs = foreground == 0 ? 0 : GetWindowThreadProcessId(foreground, out _);
        var ours = GetCurrentThreadId();
        var attached = theirs != 0 && theirs != ours && AttachThreadInput(ours, theirs, true);
        try
        {
            BringWindowToTop(window);
            SetForegroundWindow(window);
        }
        finally
        {
            if (attached) AttachThreadInput(ours, theirs, false);
        }
        if (GetForegroundWindow() == window) return true;
        Press(VirtualKey.Menu);
        SetForegroundWindow(window);
        return GetForegroundWindow() == window;
    }

    private const uint WmKeyDown = 0x0100;
    private const uint WmKeyUp = 0x0101;

    private delegate bool EnumWindowsProc(nint window, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(nint parent, EnumWindowsProc callback, nint parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, System.Text.StringBuilder name, int size);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Rect CaretRect;
    }

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);

    /// <summary>The window that has the keyboard focus on <paramref name="window"/>'s thread, if any.</summary>
    public static nint FocusOnThreadOf(nint window)
    {
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(GetWindowThreadProcessId(window, out _), ref info) ? info.Focus : 0;
    }

    /// <summary>The class name of <paramref name="window"/>.</summary>
    public static string ClassOf(nint window)
    {
        var name = new System.Text.StringBuilder(256);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    /// <summary>The class names of <paramref name="window"/>'s descendants, with their handles.</summary>
    public static List<(nint Window, string Class)> Descendants(nint window)
    {
        var found = new List<(nint, string)>();
        EnumChildWindows(window, (child, _) =>
        {
            var name = new System.Text.StringBuilder(256);
            GetClassName(child, name, name.Capacity);
            found.Add((child, name.ToString()));
            return true;
        }, 0);
        return found;
    }

    /// <summary>
    /// Posts a press of <paramref name="key"/> (no modifiers) straight to <paramref name="target"/>,
    /// as the keyboard would deliver it there. For when the window can't be brought to the front,
    /// which <see cref="Press"/> needs. Returns whether both messages were posted.
    /// </summary>
    public static bool PostPress(nint target, VirtualKey key)
    {
        var scan = (nint)(MapVirtualKey((uint)key, 0) << 16);
        return PostMessage(target, WmKeyDown, (nint)key, 1 | scan)
            && PostMessage(target, WmKeyUp, (nint)key, 1 | scan | unchecked((nint)0xC0000000L));
    }

    /// <summary>Presses <paramref name="key"/> with <paramref name="modifiers"/> held, then lets them all go.</summary>
    /// <returns>Whether Windows took every key event.</returns>
    public static bool Press(VirtualKey key, params VirtualKey[] modifiers)
    {
        var inputs = new List<Input>();
        foreach (var m in modifiers) inputs.Add(Make(m, up: false));
        inputs.Add(Make(key, up: false));
        inputs.Add(Make(key, up: true));
        foreach (var m in modifiers.Reverse()) inputs.Add(Make(m, up: true));
        return SendInput((uint)inputs.Count, [.. inputs], Marshal.SizeOf<Input>()) == inputs.Count;
    }

    private static Input Make(VirtualKey key, bool up) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion { Keyboard = new KeyboardInput { Vk = (ushort)key, Flags = up ? KeyUp : 0 } },
    };
}
