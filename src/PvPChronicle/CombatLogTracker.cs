using System;
using System.Collections.Generic;
using System.Globalization;

namespace PvPChronicle
{
    public sealed class HistoryEntry : EventArgs
    {
        public string Id { get; set; }
        public DateTimeOffset Timestamp { get; set; }
        public string Kind { get; set; }
        public uint PlayerId { get; set; }
        public string PlayerName { get; set; }
        public uint TargetId { get; set; }
        public string TargetName { get; set; }
        public uint KillerId { get; set; }
        public string KillerName { get; set; }
        public string ActionId { get; set; }
        public string ActionName { get; set; }
        public DateTimeOffset? ActionTimestamp { get; set; }
        public string Zone { get; set; }
        public int AssistWindowSeconds { get; set; }
        public bool KillerWasAlly { get; set; }
        public bool ShouldDisplay(bool recordAssists) => Kind == "Kill" || (Kind == "EstimatedAssist" && recordAssists && KillerWasAlly);
    }

    public sealed class CombatLogTracker
    {
        private readonly object gate = new object();
        private readonly Dictionary<uint, Attack> attacks = new Dictionary<uint, Attack>();
        private readonly Dictionary<uint, DateTimeOffset> deaths = new Dictionary<uint, DateTimeOffset>();
        private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);
        private readonly List<uint> expired = new List<uint>();
        private DateTimeOffset oldest = DateTimeOffset.MaxValue;
        private uint playerId;
        private string playerName = "", zone = "";
        private int assistWindowSeconds = 10;
        private bool recordAssists = true;
        private Func<uint, uint, bool> allyCheck;
        public bool RecordAssists { get { lock (gate) return recordAssists; } set { lock (gate) recordAssists = value; } }
        internal Func<uint, uint, bool> AllyCheck { set { lock (gate) allyCheck = value; } }
        public uint PlayerId { get { lock (gate) return playerId; } }
        public int AssistWindowSeconds { get { lock (gate) return assistWindowSeconds; } set { lock (gate) assistWindowSeconds = Math.Max(1, Math.Min(60, value)); } }
        public event EventHandler<HistoryEntry> Recorded;

        public void SetPlayer(uint id, string name)
        {
            lock (gate)
            {
                if (id != playerId) { attacks.Clear(); deaths.Clear(); oldest = DateTimeOffset.MaxValue; playerName = ""; }
                playerId = IsPlayer(id) ? id : 0;
                if (name != null) playerName = name;
            }
        }

        public bool ProcessLine(string line) => ProcessLine(line, null);

        internal bool ProcessLine(string line, SessionStats stats)
        {
            CombatLogLine parsed;
            HistoryEntry entry;
            uint player;
            bool handled;
            lock (gate)
            {
                if (!CombatLogLine.TryParse(line, playerId, out parsed)) return false;
                handled = Apply(parsed, out entry);
                player = playerId;
            }
            if (entry != null) Recorded?.Invoke(this, entry);
            stats?.Apply(parsed, player);
            return handled;
        }

        private bool Apply(CombatLogLine line, out HistoryEntry entry)
        {
            entry = null;
            var f = line.Fields;
            var time = line.Time;
            uint target, source;
            if (line.Type == "02" && f.Length >= 4 && Hex(f[2], out source)) { SetPlayer(source, f[3]); return true; }
            if (line.Type == "01" && f.Length >= 4) { zone = f[3]; attacks.Clear(); deaths.Clear(); oldest = DateTimeOffset.MaxValue; return true; }
            if (playerId == 0) return false;
            Expire(time);
            if (line.Type == "21" || line.Type == "22")
            {
                target = line.Target;
                if (line.Source != playerId || !IsPlayer(target) || target == playerId || line.Damage == 0) return false;
                DateTimeOffset died;
                if (deaths.TryGetValue(target, out died) && time <= died) return false;
                Attack previous;
                if (!attacks.TryGetValue(target, out previous) || time >= previous.Time)
                {
                    attacks[target] = new Attack { Time = time, Id = line.ActionId, Name = line.ActionName };
                    if (time < oldest) oldest = time;
                }
                return true;
            }
            if (line.Type != "25" || f.Length < 6 || !Hex(f[2], out target) || !IsPlayer(target) || target == playerId || !Hex(f[4], out source)) return false;
            DateTimeOffset lastDeath;
            if (deaths.TryGetValue(target, out lastDeath) && time - lastDeath <= TimeSpan.FromSeconds(2)) return false;
            Attack hit;
            attacks.TryGetValue(target, out hit);
            var recent = hit != null && time >= hit.Time && (time - hit.Time).TotalSeconds <= assistWindowSeconds;
            deaths[target] = time;
            if (time < oldest) oldest = time;
            if (hit == null || time >= hit.Time) attacks.Remove(target);
            // Player-to-player death attribution avoids counting PvE NPC kills and unrelated ally deaths.
            if (source != playerId && (!recordAssists || !recent || !IsPlayer(source) || source == target || !IsConfirmedAlly(source))) return false;
            entry = new HistoryEntry { Id = time.ToString("o") + ":" + playerId.ToString("X8") + ":" + target.ToString("X8"),
                Timestamp = time, Kind = source == playerId ? "Kill" : "EstimatedAssist", PlayerId = playerId, PlayerName = playerName,
                TargetId = target, TargetName = f[3], KillerId = source, KillerName = f[5], Zone = zone,
                ActionId = recent ? hit.Id : null, ActionName = recent ? hit.Name : null, ActionTimestamp = recent ? (DateTimeOffset?)hit.Time : null,
                AssistWindowSeconds = assistWindowSeconds, KillerWasAlly = source != playerId };
            return true;
        }

        // A replacement or removal may leave an earlier lower bound. Recompute
        // it on the next expiry scan. All valid timestamps advance expiry,
        // including unrelated logs and logs followed by out-of-order events.
        private void Expire(DateTimeOffset time)
        {
            if (time - oldest <= Lifetime) return;
            oldest = DateTimeOffset.MaxValue;
            foreach (var hit in attacks)
            {
                if (time - hit.Value.Time > Lifetime) expired.Add(hit.Key);
                else if (hit.Value.Time < oldest) oldest = hit.Value.Time;
            }
            foreach (var id in expired) attacks.Remove(id);
            expired.Clear();
            foreach (var death in deaths)
            {
                if (time - death.Value > Lifetime) expired.Add(death.Key);
                else if (death.Value < oldest) oldest = death.Value;
            }
            foreach (var id in expired) deaths.Remove(id);
            expired.Clear();
        }
        private static bool IsPlayer(uint id) => id >= 0x10000000 && id < 0x20000000;
        private bool IsConfirmedAlly(uint id) { try { return allyCheck != null && allyCheck(playerId, id); } catch { return false; } }
        private static bool Hex(string s, out uint value) => uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        private sealed class Attack { public DateTimeOffset Time; public string Id, Name; }
    }
}
