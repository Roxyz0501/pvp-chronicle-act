using System;
using System.Globalization;

namespace PvPChronicle
{
    // One parse for both attribution and totals. Keep the original line as the
    // duplicate key, including for attacks between two other players.
    internal struct CombatLogLine
    {
        internal string Raw, Type, ActionId, ActionName;
        internal string[] Fields;
        internal DateTimeOffset Time;
        internal uint Source, Target;
        internal long Damage;

        internal static bool TryParse(string line, uint player, out CombatLogLine result)
        {
            result = default;
            if (string.IsNullOrEmpty(line) || line.Length > 32768) return false;
            var separator = line.IndexOf('|');
            if (separator < 0) return false;
            var end = line.IndexOf('|', separator + 1);
            if (end < 0 || !DateTimeOffset.TryParse(line.Substring(separator + 1, end - separator - 1),
                CultureInfo.InvariantCulture, DateTimeStyles.None, out result.Time)) return false;

            result.Raw = line;
            if (separator != 2) return true;
            result.Type = line.Substring(0, 2);
            switch (result.Type)
            {
                case "21": case "22":
                    if (player != 0) result.ReadAttack(end + 1, player);
                    break;
                case "01": case "02": case "24": case "25":
                    result.Fields = line.Split('|');
                    break;
            }
            return true;
        }

        private void ReadAttack(int start, uint player)
        {
            var fields = new FieldReader(Raw, start);
            if (!Hex(fields.Next(), out Source)) return;
            fields.Skip(); // Source name
            var actionStart = fields.Position;
            fields.Skip();
            fields.Skip();
            if (!Hex(fields.Next(), out Target) || (Source != player && Target != player)) return;
            fields.Skip(); // Target name

            // Require all eight effect pairs, even if an earlier pair dealt damage.
            long total = 0;
            bool reflected = false;
            for (int i = 0; i < 8; i++)
            {
                var flagText = fields.Next();
                var value = fields.Next();
                if (value == null) return;
                if (!Hex(flagText, out var flags)) continue;
                var type = flags & 0xff;
                if (type == 0x1d) reflected = true;
                if (!reflected && (type == 3 || type == 5 || type == 6) && (flags & 0x80000000) == 0 &&
                    FfxivAmountDecoder.TryDecode(value, out var amount)) total += amount;
            }
            Damage = total;
            if (total > 0 && Source == player)
            {
                var action = new FieldReader(Raw, actionStart);
                ActionId = action.Next();
                ActionName = action.Next();
            }
        }

        private static bool Hex(string text, out uint id) =>
            uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out id);

        private struct FieldReader
        {
            private readonly string line;
            internal int Position;
            internal FieldReader(string line, int start) { this.line = line; Position = start; }
            internal void Skip()
            {
                if (Position > line.Length) return;
                int end = line.IndexOf('|', Position);
                Position = end < 0 ? line.Length + 1 : end + 1;
            }
            internal string Next()
            {
                int start = Position;
                if (start > line.Length) return null;
                Skip();
                return line.Substring(start, Position - start - 1);
            }
        }
    }
}
