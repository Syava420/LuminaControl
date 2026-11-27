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
        ["f"] = 0x46,          // 'F' key (fullscreen in players/YouTube)
        ["m"] = 0x4D,
        ["win"] = 0x5B         // VK_LWIN
    };

    public static bool SendKey(string keyName)
    {
        if (string.IsNullOrWhiteSpace(keyName)) return false;

        if (string.Equals(keyName, "alt_tab", StringComparison.OrdinalIgnoreCase))
        {
            SendCombo(0x12, 0x09); // VK_MENU + VK_TAB
            return true;
        }

        if (!KeyMap.TryGetValue(keyName.Trim(), out ushort vk))
            return false;

        SendVirtualKey(vk);
        return true;
    }

    public static void TypeText(string text, bool pressEnter = false)
    {
        if (string.IsNullOrEmpty(text))
        {
            if (pressEnter) SendVirtualKey(0x0D);
            return;
        }

        var inputs = new List<INPUT>(text.Length * 2 + 2);
        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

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

        if (inputs.Count > 0)
        {
            var arr = inputs.ToArray();
            SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>());
        }
    }

    public static void MoveMouse(int dx, int dy)
    {
        if (dx == 0 && dy == 0) return;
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

        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    public static void ClickMouse(string button)
    {
        switch (button.ToLowerInvariant())
        {
            case "left":
                SendMouseFlags(MouseEventFLeftDown, MouseEventFLeftUp);
                break;
            case "double":
                SendMouseFlags(MouseEventFLeftDown, MouseEventFLeftUp);
                SendMouseFlags(MouseEventFLeftDown, MouseEventFLeftUp);
                break;
            case "right":
                SendMouseFlags(MouseEventFRightDown, MouseEventFRightUp);
                break;
        }
    }

    public static void ScrollMouse(int delta)
    {
        if (delta == 0) return;
        delta = Math.Clamp(delta, -600, 600);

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

        SendInput(1, [input], Marshal.SizeOf<INPUT>());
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

    private static void SendVirtualKey(ushort vk)
    {
        INPUT[] inputs =
        [
            CreateKeyInput(vk, 0, false),
            CreateKeyInput(vk, 0, true)
        ];
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static void SendCombo(ushort modifierVk, ushort keyVk)
    {
        INPUT[] inputs =
        [
            CreateKeyInput(modifierVk, 0, false),
            CreateKeyInput(keyVk, 0, false),
            CreateKeyInput(keyVk, 0, true),
            CreateKeyInput(modifierVk, 0, true)
        ];
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static void SendMouseFlags(uint downFlag, uint upFlag)
    {
        INPUT[] inputs =
        [
            new INPUT { Type = InputMouse, Data = new InputUnion { Mouse = new MOUSEINPUT { DwFlags = downFlag } } },
            new INPUT { Type = InputMouse, Data = new InputUnion { Mouse = new MOUSEINPUT { DwFlags = upFlag } } }
        ];
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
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
