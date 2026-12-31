using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace LpsBasic
{
    /// <summary>The battery of a notebook while it shows the photos (the same rules as the Android edition, Battery.kt).
    /// On its charger all is well. On battery, two levels of [Battery] warn in time to connect the charger:
    /// page_warning on the settings page, screen_warning also on the screen, in a blinking box with the state of the
    /// battery and what to do. A PC without a battery shows nothing.</summary>
    public sealed class BatteryReading
    {
        public int Level;          // percent, 0 - 100
        public bool Plugged;       // on the charger
        public bool Charging;
        public int MinutesLeft = -1;   // from Windows, -1 = unknown

        /// <summary>Running down: on battery (on the charger the notebook runs from it, charging or not).</summary>
        public bool Discharging { get { return !Plugged && !Charging; } }

        /// <summary>The reading from GetSystemPowerStatus, or null without a battery (a desktop PC) or when unknown.
        /// ac: 0 battery, 1 charger, 255 unknown; flag: 8 charging, 128 no battery, 255 unknown; percent: 255 unknown;
        /// seconds: -1 unknown.</summary>
        public static BatteryReading FromPowerStatus(int ac, int flag, int percent, int seconds)
        {
            if (flag == 255 || (flag & 128) != 0 || percent > 100 || percent < 0) return null;
            BatteryReading r = new BatteryReading();
            r.Level = percent;
            r.Plugged = ac == 1;
            r.Charging = (flag & 8) != 0;
            r.MinutesLeft = seconds >= 0 && ac == 0 ? seconds / 60 : -1;
            return r;
        }
    }

    public static class BatteryAdvice
    {
        public static bool PageLow(BatteryReading r, Config cfg)
        {
            return r != null && r.Discharging && cfg.BatteryPageWarning > 0 && r.Level <= cfg.BatteryPageWarning;
        }

        public static bool ScreenLow(BatteryReading r, Config cfg)
        {
            return r != null && r.Discharging && cfg.BatteryScreenWarning > 0 && r.Level <= cfg.BatteryScreenWarning;
        }

        /// <summary>One line, for example "Battery 14%, running down: about 40 minutes left."</summary>
        public static string State(BatteryReading r, int minutesLeft)
        {
            if (r.Charging) return "Battery " + r.Level + "%, charging.";
            if (r.Plugged) return "Battery " + r.Level + "%, on the charger.";
            string left = minutesLeft < 0 ? "" : minutesLeft >= 90 ? " about " + (minutesLeft + 30) / 60 + " hours left"
                : minutesLeft <= 1 ? " about 1 minute left" : " about " + minutesLeft + " minutes left";
            return "Battery " + r.Level + "%, running down" + (left.Length > 0 ? ":" + left + "." : ".");
        }

        /// <summary>What to do, one advice per line (empty on the charger).</summary>
        public static List<string> Advice(BatteryReading r)
        {
            List<string> list = new List<string>();
            if (!r.Discharging) return list;
            list.Add("Connect the charger of the notebook (its own power adapter, plugged into the wall).");
            list.Add("Lower the screen brightness, and choose the best power efficiency in Windows (Settings > System > Power & battery).");
            list.Add("When the battery is empty, the notebook goes to sleep or turns off and the photos stop.");
            return list;
        }

        /// <summary>/api/battery: the same fields as on Android.</summary>
        public static Dictionary<string, object> Report(BatteryReading r, int minutesLeft, Config cfg)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            if (r == null)
            {
                d["error"] = "this PC has no battery";
                d["page_warning"] = cfg.BatteryPageWarning; d["screen_warning"] = cfg.BatteryScreenWarning;
                return d;
            }
            d["level"] = r.Level; d["plugged"] = r.Plugged; d["charging"] = r.Charging; d["full"] = r.Plugged && !r.Charging;
            d["hot"] = false; d["discharging"] = r.Discharging;
            d["minutes_left"] = minutesLeft >= 0 ? (object)minutesLeft : null;
            d["page_warning"] = cfg.BatteryPageWarning; d["screen_warning"] = cfg.BatteryScreenWarning;
            d["low"] = PageLow(r, cfg); d["screen_low"] = ScreenLow(r, cfg);
            d["state"] = State(r, minutesLeft);
            List<object> advice = new List<object>();
            foreach (string a in Advice(r)) advice.Add(a);
            d["advice"] = advice;
            return d;
        }
    }

    /// <summary>The time left when Windows does not tell it: how fast the level went down in the last hour (at least
    /// 2% over at least 5 minutes). Starts again on the charger.</summary>
    public sealed class BatteryEstimate
    {
        private readonly List<KeyValuePair<long, int>> samples = new List<KeyValuePair<long, int>>();
        private const long WindowMs = 60 * 60000L;

        public void Add(BatteryReading r, long nowMs)
        {
            lock (samples)
            {
                if (r == null || !r.Discharging) { samples.Clear(); return; }
                if (samples.Count > 0 && samples[samples.Count - 1].Value < r.Level) samples.Clear();
                if (samples.Count == 0 || samples[samples.Count - 1].Value != r.Level) samples.Add(new KeyValuePair<long, int>(nowMs, r.Level));
                while (samples.Count > 2 && nowMs - samples[0].Key > WindowMs) samples.RemoveAt(0);
            }
        }

        public int MinutesLeft(long nowMs)
        {
            lock (samples)
            {
                if (samples.Count < 2) return -1;
                long t0 = samples[0].Key, t1 = samples[samples.Count - 1].Key;
                int drop = samples[0].Value - samples[samples.Count - 1].Value;
                long ms = Math.Max(nowMs, t1) - t0;
                if (drop < 2 || ms < 5 * 60000L) return -1;
                return (int)(samples[samples.Count - 1].Value * ms / drop / 60000L);
            }
        }
    }

    /// <summary>When the box on the screen shows: a minute (time to notice it, come closer and read), then two minutes
    /// hidden so that the photos are seen again; again at once when the level falls another 5%, always at 5% or
    /// below. Inside the minute it blinks, the text always readable.</summary>
    public sealed class BatteryAlertSchedule
    {
        public const long ShowMs = 60000, HideMs = 120000, BlinkMs = 700;
        public const int Critical = 5;
        private long since = -1;
        private int levelAtStart;

        public bool Visible(bool low, int level, long nowMs)
        {
            if (!low) { since = -1; return false; }
            if (since < 0 || level <= levelAtStart - 5) { since = nowMs; levelAtStart = level; }
            if (level <= Critical) return true;
            return (nowMs - since) % (ShowMs + HideMs) < ShowMs;
        }

        public static bool BlinkOn(long nowMs) { return (nowMs / BlinkMs) % 2 == 0; }
    }

    /// <summary>Reads the battery of this PC (GetSystemPowerStatus). For tests without a notebook, the environment
    /// variable LPS_BASIC_TEST_BATTERY = "level,ac" (for example "12,0") replaces it.</summary>
    public static class BatteryWatch
    {
        private static readonly BatteryEstimate estimate = new BatteryEstimate();
        private static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

        [StructLayout(LayoutKind.Sequential)]
        private struct SystemPowerStatus
        {
            public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
            public int BatteryLifeTime, BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

        /// <summary>The battery now (null without one), with the minutes left: from Windows, or estimated.</summary>
        public static BatteryReading Read()
        {
            BatteryReading r = null;
            string test = Environment.GetEnvironmentVariable("LPS_BASIC_TEST_BATTERY");
            if (!string.IsNullOrEmpty(test))
            {
                string[] p = test.Split(',');
                int level, ac;
                if (p.Length == 2 && int.TryParse(p[0], out level) && int.TryParse(p[1], out ac))
                    r = BatteryReading.FromPowerStatus(ac, ac == 1 ? 8 : 0, level, -1);
            }
            else
            {
                SystemPowerStatus s;
                try { if (GetSystemPowerStatus(out s)) r = BatteryReading.FromPowerStatus(s.ACLineStatus, s.BatteryFlag, s.BatteryLifePercent, s.BatteryLifeTime); }
                catch (Exception) { }
            }
            long now = clock.ElapsedMilliseconds;
            estimate.Add(r, now);
            if (r != null && r.MinutesLeft < 0) r.MinutesLeft = estimate.MinutesLeft(now);
            return r;
        }

        /// <summary>True when this PC has a battery (a notebook).</summary>
        public static bool Present() { return Read() != null; }
    }
}
