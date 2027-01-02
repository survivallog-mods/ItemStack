using System;
using System.Collections.Generic;
using System.Text;

namespace SurvivalLog.ItemStack;

public readonly struct HotkeyBinding
{
    public readonly bool Valid;
    public readonly bool IsNone;
    public readonly bool Ctrl;
    public readonly bool Alt;
    public readonly bool Shift;
    public readonly string MainKeyName;
    public readonly string Canonical;

    public bool IsMiddleMouse =>
        Valid && !IsNone && string.Equals(MainKeyName, "Mouse2", StringComparison.Ordinal);

    private static readonly Dictionary<string, string> AllowedMainKeys = BuildAllowedMap();

    public HotkeyBinding(
        bool valid,
        bool isNone,
        bool ctrl,
        bool alt,
        bool shift,
        string mainKeyName,
        string canonical)
    {
        Valid = valid;
        IsNone = isNone;
        Ctrl = ctrl;
        Alt = alt;
        Shift = shift;
        MainKeyName = mainKeyName ?? "";
        Canonical = canonical ?? "None";
    }

    private static Dictionary<string, string> BuildAllowedMap()
    {
        var keys = new[]
        {
            "A","B","C","D","E","F","G","H","I","J","K","L","M",
            "N","O","P","Q","R","S","T","U","V","W","X","Y","Z",
            "Alpha0","Alpha1","Alpha2","Alpha3","Alpha4","Alpha5","Alpha6","Alpha7","Alpha8","Alpha9",
            "Keypad0","Keypad1","Keypad2","Keypad3","Keypad4","Keypad5","Keypad6","Keypad7","Keypad8","Keypad9",
            "F1","F2","F3","F4","F5","F6","F7","F8","F9","F10","F11","F12",
            "BackQuote","Minus","Equals","LeftBracket","RightBracket","Semicolon","Quote",
            "Comma","Period","Slash","Backslash","Tab","Space",
            "Insert","Delete","Home","End","PageUp","PageDown",
            "UpArrow","DownArrow","LeftArrow","RightArrow",
            "Mouse2","Mouse3","Mouse4"
        };
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in keys) map[k] = k;
        for (int i = 0; i <= 9; i++) map[i.ToString()] = "Alpha" + i;
        map["~"] = "BackQuote";
        map["`"] = "BackQuote";
        map["-"] = "Minus";
        map["="] = "Equals";
        map["["] = "LeftBracket";
        map["]"] = "RightBracket";
        map[";"] = "Semicolon";
        map["'"] = "Quote";
        map[","] = "Comma";
        map["."] = "Period";
        map["/"] = "Slash";
        map["\\"] = "Backslash";
        map["MiddleMouse"] = "Mouse2";
        return map;
    }

    public static HotkeyBinding Parse(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new HotkeyBinding(true, true, false, false, false, "", "None");

        var trimmed = raw.Trim();
        if (string.Equals(trimmed, "None", StringComparison.OrdinalIgnoreCase))
            return new HotkeyBinding(true, true, false, false, false, "", "None");

        bool ctrl = false, alt = false, shift = false;
        string main = null;
        foreach (var part in trimmed.Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = part.Trim();
            if (p.Length == 0) continue;
            if (string.Equals(p, "Ctrl", StringComparison.OrdinalIgnoreCase)
                || string.Equals(p, "Control", StringComparison.OrdinalIgnoreCase))
            { ctrl = true; continue; }
            if (string.Equals(p, "Alt", StringComparison.OrdinalIgnoreCase))
            { alt = true; continue; }
            if (string.Equals(p, "Shift", StringComparison.OrdinalIgnoreCase))
            { shift = true; continue; }

            if (main != null)
                return default;
            if (!AllowedMainKeys.TryGetValue(p, out main))
                return default;
        }

        if (main == null)
            return default;

        var sb = new StringBuilder(24);
        if (ctrl) sb.Append("Ctrl+");
        if (alt) sb.Append("Alt+");
        if (shift) sb.Append("Shift+");
        sb.Append(main);
        return new HotkeyBinding(true, false, ctrl, alt, shift, main, sb.ToString());
    }

    public static string NormalizeOrNone(string raw)
    {
        var b = Parse(raw);
        return b.Valid ? b.Canonical : "None";
    }
}
