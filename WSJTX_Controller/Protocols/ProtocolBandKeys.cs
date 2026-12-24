using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // A hotkey on each chat-mode and WSPR band (Options > Chat Frequencies, Options > WSPR),
    // as the FT Frequencies rows have (Jim, 2026-12-24). A band key works only in its own window
    // and only for the protocol showing, so the same keys (Alt+1, Alt+2 ...) can be used in FT,
    // in each chat mode and in WSPR. Saved per profile; none by default.
    internal static class ProtocolBandKeys
    {
        internal static string ChatKey(ChatMode m, int band) => $"chatBandKey.{m.Key}.{band}";
        internal static string WsprKey(int band) => $"wsprBandKey.{band}";

        internal static Keys Read(Func<string, string> read, string key) =>
            int.TryParse(read?.Invoke(key), out int v) && v > 0 ? (Keys)v : Keys.None;

        // The band whose key this is, or -1.
        internal static int BandFor(Keys keyData, IEnumerable<int> bands, Func<int, string> keyOf, Func<string, string> read)
        {
            if (keyData == Keys.None) return -1;
            foreach (int b in bands)
                if (Read(read, keyOf(b)) == keyData) return b;
            return -1;
        }

        // Why a key cannot go on a band, or null. Checks what works in that window: its own keys,
        // the main keys that work there, and the protocol's other bands.
        internal static string Problem(Keys keys, HotkeyWindow window, Func<HotkeyAction, Keys> keyOf,
            IEnumerable<(string Name, Keys Key)> otherBands)
        {
            if (keys == Keys.None) return null;
            string keyStr = HotkeyConfig.FormatKeys(keys);
            if (HotkeyConfig.IsReserved(keys)) return $"{keyStr} is a reserved system shortcut and cannot be assigned.";
            if (!HotkeyConfig.IsValid(keys)) return $"{keyStr} is not a valid shortcut.\r\n\r\nUse a combination with Alt or Ctrl, or a function key (F1-F24).";
            foreach (HotkeyAction a in Enum.GetValues(typeof(HotkeyAction)))
                if (HotkeyConfig.WorksIn(a, window) && keyOf(a) == keys)
                    return $"{keyStr} is already assigned to {HotkeyConfig.DisplayNames[a]}.";
            foreach (var o in otherBands)
                if (o.Key == keys) return $"{keyStr} is already on {o.Name}.";
            return null;
        }
    }
}
