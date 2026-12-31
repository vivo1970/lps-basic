using System;
using System.Collections.Generic;

namespace LpsBasic.Tests
{
    public static partial class TestMain
    {
        private static void BatteryTests()
        {
            List<string> e = new List<string>();
            Config c = Config.Parse("[Services]\nftp_server = builtin\n", e);
            Check(c.BatteryPageWarning == 30 && c.BatteryScreenWarning == 15, "[Battery] defaults 30% and 15%");
            Config d = Config.Parse(WebSettings.DefaultText(), e = new List<string>());
            Check(e.Count == 0 && d.BatteryPageWarning == 30 && d.BatteryScreenWarning == 15, "[Battery] in the default file");
            Config c2 = Config.Parse("[Services]\nftp_server = builtin\n[Battery]\npage_warning = 40\nscreen_warning = 0\n", e = new List<string>());
            Check(e.Count == 0 && c2.BatteryPageWarning == 40 && c2.BatteryScreenWarning == 0, "[Battery] read");
            Check(Has(Errors("[Services]\nftp_server = builtin\n[Battery]\npage_warning = 101\n"), "[Battery] page_warning = 101 must be between 0 and 100"), "[Battery] range");

            // GetSystemPowerStatus: no battery (desktop PC) or unknown = nothing; on battery, on the charger, charging
            Check(BatteryReading.FromPowerStatus(1, 128, 255, -1) == null && BatteryReading.FromPowerStatus(255, 255, 255, -1) == null, "no battery: null");
            BatteryReading onBattery = BatteryReading.FromPowerStatus(0, 2, 14, 2400);
            Check(onBattery != null && onBattery.Level == 14 && onBattery.Discharging && onBattery.MinutesLeft == 40, "on battery, 40 minutes from Windows");
            BatteryReading charger = BatteryReading.FromPowerStatus(1, 0, 80, -1);
            Check(!charger.Discharging && charger.MinutesLeft == -1, "on the charger, not charging (held at 80%): not running down");
            BatteryReading charging = BatteryReading.FromPowerStatus(1, 8, 10, 5000);
            Check(charging.Charging && !charging.Discharging && charging.MinutesLeft == -1, "charging: not running down, no time left");

            Check(!BatteryAdvice.PageLow(BatteryReading.FromPowerStatus(0, 0, 31, -1), c) && BatteryAdvice.PageLow(BatteryReading.FromPowerStatus(0, 0, 30, -1), c) &&
                !BatteryAdvice.ScreenLow(BatteryReading.FromPowerStatus(0, 0, 16, -1), c) && BatteryAdvice.ScreenLow(BatteryReading.FromPowerStatus(0, 0, 15, -1), c), "levels: at or below");
            Check(!BatteryAdvice.ScreenLow(charging, c) && !BatteryAdvice.PageLow(null, c), "charging or no battery: no warning");
            Check(!BatteryAdvice.ScreenLow(BatteryReading.FromPowerStatus(0, 0, 1, -1), c2), "0 = never");
            Check(BatteryAdvice.State(onBattery, 40) == "Battery 14%, running down: about 40 minutes left.", "state: " + BatteryAdvice.State(onBattery, 40));
            Check(BatteryAdvice.State(onBattery, -1) == "Battery 14%, running down." && BatteryAdvice.State(onBattery, 0) == "Battery 14%, running down: about 1 minute left." &&
                BatteryAdvice.State(onBattery, 150) == "Battery 14%, running down: about 3 hours left.", "state without estimate, a minute, hours");
            Check(BatteryAdvice.State(charging, -1) == "Battery 10%, charging." && BatteryAdvice.State(charger, -1) == "Battery 80%, on the charger.", "state on the charger");
            List<string> advice = BatteryAdvice.Advice(onBattery);
            Check(advice.Count == 3 && advice[0].StartsWith("Connect the charger of the notebook") && advice[1].Contains("brightness"), "advice on battery");
            Check(BatteryAdvice.Advice(charging).Count == 0, "no advice on the charger");
            Dictionary<string, object> rep = BatteryAdvice.Report(onBattery, 40, c);
            Check((bool)rep["low"] && (bool)rep["screen_low"] && (int)rep["level"] == 14 && (int)rep["minutes_left"] == 40 && (int)rep["page_warning"] == 30, "report");
            Check(BatteryAdvice.Report(null, -1, c).ContainsKey("error"), "report without a battery");

            BatteryEstimate est = new BatteryEstimate();
            long min = 60000;
            est.Add(BatteryReading.FromPowerStatus(0, 0, 50, -1), 0);
            est.Add(BatteryReading.FromPowerStatus(0, 0, 49, -1), 5 * min);
            est.Add(BatteryReading.FromPowerStatus(0, 0, 48, -1), 10 * min);
            Check(est.MinutesLeft(10 * min) == 240, "estimate: 2% in 10 minutes, 48% left = 240 minutes");
            est.Add(charging, 11 * min);
            Check(est.MinutesLeft(11 * min) == -1, "estimate starts again on the charger");

            BatteryAlertSchedule s = new BatteryAlertSchedule();
            Check(!s.Visible(false, 50, 0), "not low: hidden");
            Check(s.Visible(true, 15, 1000) && s.Visible(true, 15, 60000) && !s.Visible(true, 15, 62000) && s.Visible(true, 15, 182000), "a minute shown, two hidden, again");
            Check(s.Visible(true, 10, 100000), "5% lower: shown at once");
            Check(s.Visible(true, 5, 10000000) && s.Visible(true, 3, 10100000), "at 5% or below: always");
            Check(BatteryAlertSchedule.BlinkOn(0) && !BatteryAlertSchedule.BlinkOn(700), "blinks every 0.7 s");
        }
    }
}
