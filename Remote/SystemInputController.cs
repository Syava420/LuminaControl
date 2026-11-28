using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;

namespace LuminaControl.Remote;

public static class SystemInputController
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;

    private const uint KeyEventFKeyUp = 0x0002;
    private const uint KeyEventFUnicode = 0x0004;

    private const uint MouseEventFMove = 0x0001;
    private const uint MouseEventFLeftDown = 0x0002;
    private const uint MouseEventFLeftUp = 0x0004;
    private const uint MouseEventFRightDown = 0x0008;
    private const uint MouseEventFRightUp = 0x0010;
    private const uint MouseEventFWheel = 0x0800;
    private const uint MouseEventFVirtualDesk = 0x4000;
    private const uint MouseEventFAbsolute = 0x8000;

    private static readonly Dictionary<string, ushort> KeyMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["play_pause"] = 0xB3, // VK_MEDIA_PLAY_PAUSE
        ["next"] = 0xB0,       // VK_MEDIA_NEXT_TRACK
        ["prev"] = 0xB1,       // VK_MEDIA_PREV_TRACK
        ["left"] = 0x25,       // VK_LEFT
        ["up"] = 0x26,         // VK_UP
        ["right"] = 0x27,      // VK_RIGHT
        ["down"] = 0x28,       // VK_DOWN
        ["enter"] = 0x0D,      // VK_RETURN
        ["backspace"] = 0x08,  // VK_BACK
        ["space"] = 0x20,      // VK_SPACE
        ["escape"] = 0x1B,     // VK_ESCAPE
        ["esc"] = 0x1B,
        ["tab"] = 0x09,        // VK_TAB
        ["f"] = 0x46,          // 'F' key
        ["m"] = 0x4D,
        ["win"] = 0x5B         // VK_LWIN
    };

    private static readonly Dictionary<string, (ushort Mod, ushort Key)> ComboMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["alt_tab"] = (0x12, 0x09),   // VK_MENU + Tab
        ["alt_left"] = (0x12, 0x25),  // Browser/Explorer Back
        ["alt_right"] = (0x12, 0x27), // Browser/Explorer Forward
        ["win_tab"] = (0x5B, 0x09),   // Task View (Mission Control)
        ["ctrl_c"] = (0x11, 0x43),    // VK_CONTROL + C
        ["ctrl_v"] = (0x11, 0x56),    // VK_CONTROL + V
        ["ctrl_z"] = (0x11, 0x5A),    // VK_CONTROL + Z
        ["ctrl_w"] = (0x11, 0x57),    // VK_CONTROL + W
        ["win_d"] = (0x5B, 0x44)      // VK_LWIN + D
    };

    public static bool SendKey(string keyName, out bool blocked)
    {
        blocked = false;
        if (string.IsNullOrWhiteSpace(keyName)) return false;
        string key = keyName.Trim();

        if (ComboMap.TryGetValue(key, out var combo))
        {
            blocked = !SendCombo(combo.Mod, combo.Key);
            return !blocked;
        }

        if (!KeyMap.TryGetValue(key, out ushort vk))
            return false;

        blocked = !SendVirtualKey(vk);
        return !blocked;
    }

    public static bool TypeText(string text, bool pressEnter = false) =>
        ApplyLiveDiff(0, text, pressEnter);

    public static bool ApplyLiveDiff(int eraseCount, string text, bool pressEnter = false)
    {
        eraseCount = Math.Clamp(eraseCount, 0, 200);
        text ??= string.Empty;
        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        var inputs = new List<INPUT>(eraseCount * 2 + normalized.Length * 2 + 2);

        for (int i = 0; i < eraseCount; i++)
        {
            inputs.Add(CreateKeyInput(0x08, 0, false));
            inputs.Add(CreateKeyInput(0x08, 0, true));
        }

        foreach (char ch in normalized)
        {
            if (ch == '\n')
            {
                inputs.Add(CreateKeyInput(0x0D, 0, false));
                inputs.Add(CreateKeyInput(0x0D, 0, true));
                continue;
            }

            inputs.Add(CreateUnicodeInput(ch, false));
            inputs.Add(CreateUnicodeInput(ch, true));
        }

        if (pressEnter)
        {
            inputs.Add(CreateKeyInput(0x0D, 0, false));
            inputs.Add(CreateKeyInput(0x0D, 0, true));
        }

        return inputs.Count == 0 || InjectInputs(inputs.ToArray());
    }

    public static bool MoveMouse(int dx, int dy)
    {
        if (dx == 0 && dy == 0) return true;
        dx = Math.Clamp(dx, -600, 600);
        dy = Math.Clamp(dy, -600, 600);

        var input = new INPUT
        {
            Type = InputMouse,
            Data = new InputUnion
            {
                Mouse = new MOUSEINPUT
                {
                    Dx = dx,
                    Dy = dy,
                    DwFlags = MouseEventFMove
                }
            }
        };

        if (InjectInputs([input]))
            return true;

        // UIPI blocks relative SendInput when focus/cursor is in an elevated window (e.g. Antigravity as Admin);
        // SetCursorPos lets the cursor move back out onto normal windows without physical mouse intervention.
        return TryMoveCursorPosFallback(dx, dy);
    }

    public static bool ReleaseAllStuckInputs(out bool blocked)
    {
        ushort[] keysToRelease =
        [
            0xA2, 0xA3, // LCtrl, RCtrl
            0xA0, 0xA1, // LShift, RShift
            0xA4, 0xA5, // LAlt, RAlt
            0x5B        // LWin
        ];

        var inputs = new List<INPUT>(keysToRelease.Length + 2);
        foreach (ushort vk in keysToRelease)
        {
            inputs.Add(CreateKeyInput(vk, 0, true));
        }

        inputs.Add(new INPUT { Type = InputMouse, Data = new InputUnion { Mouse = new MOUSEINPUT { DwFlags = MouseEventFLeftUp } } });
        inputs.Add(new INPUT { Type = InputMouse, Data = new InputUnion { Mouse = new MOUSEINPUT { DwFlags = MouseEventFRightUp } } });
        inputs.Add(new INPUT { Type = InputMouse, Data = new InputUnion { Mouse = new MOUSEINPUT { DwFlags = MouseEventFMove } } });

        bool ok = InjectInputs([.. inputs]);
        blocked = !ok;
        return ok;
    }

    private static bool TryMoveCursorPosFallback(int dx, int dy)
    {
        IntPtr prevDpi = IntPtr.Zero;
        try
        {
            prevDpi = SetThreadDpiAwarenessContext(new IntPtr(-4));
            if (!GetCursorPos(out POINT pt))
                return false;

            return SetCursorPos(pt.X + dx, pt.Y + dy);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (prevDpi != IntPtr.Zero)
            {
                try { SetThreadDpiAwarenessContext(prevDpi); } catch { }
            }
        }
    }

    public static bool ClickMouse(string button, out bool blocked)
    {
        blocked = false;
        switch (button.ToLowerInvariant())
        {
            case "left":
                blocked = !SendMouseFlags(MouseEventFLeftDown, MouseEventFLeftUp);
                return !blocked;
            case "double":
                blocked = !(SendMouseFlags(MouseEventFLeftDown, MouseEventFLeftUp) &&
                            SendMouseFlags(MouseEventFLeftDown, MouseEventFLeftUp));
                return !blocked;
            case "right":
                blocked = !SendMouseFlags(MouseEventFRightDown, MouseEventFRightUp);
                return !blocked;
            default:
                return false;
        }
    }

    public static bool MoveOrActAtScreenNorm(int monitorIndex, double normX, double normY, string action, out bool blocked)
    {
        blocked = false;
        if (!ScreenMirrorController.TryResolvePixelPoint(monitorIndex, normX, normY, out int px, out int py))
        {
            return false;
        }

        IntPtr prevDpi = IntPtr.Zero;
        try
        {
            prevDpi = SetThreadDpiAwarenessContext(new IntPtr(-4));
            if (!SetCursorPos(px, py))
            {
                blocked = true;
                return false;
            }

            string normalized = (action ?? "move").Trim().ToLowerInvariant();
            if (normalized == "move")
                return true;

            return normalized switch
            {
                "click" or "left" => ClickMouse("left", out blocked),
                "double" => ClickMouse("double", out blocked),
                "right" => ClickMouse("right", out blocked),
                "down" => MouseDown("left", out blocked),
                "up" => MouseUp("left", out blocked),
                _ => false
            };
        }
        finally
        {
            if (prevDpi != IntPtr.Zero)
            {
                try { SetThreadDpiAwarenessContext(prevDpi); } catch { }
            }
        }
    }

    public static bool MouseDown(string button, out bool blocked)
    {
        blocked = false;
        uint flag = button.ToLowerInvariant() switch
        {
            "left" => MouseEventFLeftDown,
            "right" => MouseEventFRightDown,
            _ => 0
        };
        if (flag == 0) return false;

        blocked = !SendSingleMouseFlag(flag);
        return !blocked;
    }

    public static bool MouseUp(string button, out bool blocked)
    {
        blocked = false;
        uint flag = button.ToLowerInvariant() switch
        {
            "left" => MouseEventFLeftUp,
            "right" => MouseEventFRightUp,
            _ => 0
        };
        if (flag == 0) return false;

        blocked = !SendSingleMouseFlag(flag);
        return !blocked;
    }

    public static bool ScrollMouse(int delta)
    {
        if (delta == 0) return true;
        delta = Math.Clamp(delta, -1200, 1200);

        var input = new INPUT
        {
            Type = InputMouse,
            Data = new InputUnion
            {
                Mouse = new MOUSEINPUT
                {
                    MouseData = unchecked((uint)delta),
                    DwFlags = MouseEventFWheel
                }
            }
        };

        return InjectInputs([input]);
    }

    public static bool ZoomMouse(int delta)
    {
        if (delta == 0) return true;
        delta = Math.Clamp(delta, -600, 600);

        INPUT[] inputs =
        [
            CreateKeyInput(0x11, 0, false), // VK_CONTROL down
            new INPUT
            {
                Type = InputMouse,
                Data = new InputUnion
                {
                    Mouse = new MOUSEINPUT
                    {
                        MouseData = unchecked((uint)delta),
                        DwFlags = MouseEventFWheel
                    }
                }
            },
            CreateKeyInput(0x11, 0, true)   // VK_CONTROL up
        ];

        return InjectInputs(inputs);
    }

    public static void SetClipboardText(string text)
    {
        if (text == null) return;
        Application.Current?.Dispatcher?.InvokeAsync(() =>
        {
            try
            {
                Clipboard.SetText(text);
            }
            catch (Exception ex)
            {
                Logger.Log($"SystemInputController: Clipboard.SetText failed: {ex.Message}");
            }
        });
    }

    public static bool OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        string trimmed = url.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? parsed))
            return false;

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            Process.Start(new ProcessStartInfo(parsed.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Logger.Log($"SystemInputController: OpenUrl failed: {ex.Message}");
            return false;
        }
    }

    private static bool SendVirtualKey(ushort vk)
    {
        INPUT[] inputs =
        [
            CreateKeyInput(vk, 0, false),
            CreateKeyInput(vk, 0, true)
        ];
        return InjectInputs(inputs);
    }

    private static bool SendCombo(ushort modifierVk, ushort keyVk)
    {
        INPUT[] inputs =
        [
            CreateKeyInput(modifierVk, 0, false),
            CreateKeyInput(keyVk, 0, false),
            CreateKeyInput(keyVk, 0, true),
            CreateKeyInput(modifierVk, 0, true)
        ];
        return InjectInputs(inputs);
    }

    private static bool SendSingleMouseFlag(uint flag)
    {
        INPUT[] inputs =
        [
            new INPUT { Type = InputMouse, Data = new InputUnion { Mouse = new MOUSEINPUT { DwFlags = flag } } }
        ];
        return InjectInputs(inputs);
    }

    private static bool SendMouseFlags(uint downFlag, uint upFlag)
    {
        INPUT[] inputs =
        [
            new INPUT { Type = InputMouse, Data = new InputUnion { Mouse = new MOUSEINPUT { DwFlags = downFlag } } },
            new INPUT { Type = InputMouse, Data = new InputUnion { Mouse = new MOUSEINPUT { DwFlags = upFlag } } }
        ];
        return InjectInputs(inputs);
    }

    private static bool InjectInputs(INPUT[] inputs)
    {
        if (inputs.Length == 0) return true;
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent == 0)
        {
            int err = Marshal.GetLastWin32Error();
            Logger.Log($"SystemInputController: SendInput blocked or failed (err={err})");
            return false;
        }
        return true;
    }

    private static INPUT CreateKeyInput(ushort vk, ushort scan, bool keyUp)
    {
        return new INPUT
        {
            Type = InputKeyboard,
            Data = new InputUnion
            {
                Keyboard = new KEYBDINPUT
                {
                    WVk = vk,
                    WScan = scan,
                    DwFlags = keyUp ? KeyEventFKeyUp : 0
                }
            }
        };
    }

    private static INPUT CreateUnicodeInput(char ch, bool keyUp)
    {
        return new INPUT
        {
            Type = InputKeyboard,
            Data = new InputUnion
            {
                Keyboard = new KEYBDINPUT
                {
                    WVk = 0,
                    WScan = ch,
                    DwFlags = KeyEventFUnicode | (keyUp ? KeyEventFKeyUp : 0)
                }
            }
        };
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT Mouse;
        [FieldOffset(0)] public KEYBDINPUT Keyboard;
        [FieldOffset(0)] public HARDWAREINPUT Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint DwFlags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort WVk;
        public ushort WScan;
        public uint DwFlags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint UMsg;
        public ushort WParamL;
        public ushort WParamH;
    }
}
