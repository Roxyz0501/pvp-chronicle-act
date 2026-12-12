using System;
using System.Globalization;

namespace PvPChronicle
{
    public static class FfxivAmountDecoder
    {
        public static bool TryDecode(string text, out long amount)
        {
            amount = 0;
            uint raw;
            if (string.IsNullOrWhiteSpace(text) || !uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out raw)) return false;
            var a = raw >> 24;
            var b = (raw >> 16) & 0xff;
            var c = (raw >> 8) & 0xff;
            var d = raw & 0xff;
            if ((c & 0x40) != 0)
                amount = (d << 16) | (a << 8) | (unchecked(b - d) & 0xFF);
            else
                amount = (a << 8) | b;
            return true;
        }
    }
}
