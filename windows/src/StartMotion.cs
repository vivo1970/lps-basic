using System;

namespace LpsBasic
{
    /// <summary>
    /// Movement of the start screen, against burn-in of screens that show it for a long time. The logo scrolls
    /// without stopping through the band at the top: it leaves on the right and comes back on the left. Below it the
    /// text and the QR code move up and down in steps (a pause, then a slow move), in opposite directions, from one
    /// end of their space to the other and back. The same numbers on Android and the Raspberry Pi (motion.py).
    /// </summary>
    public static class StartMotion
    {
        public const double LogoCrossSeconds = 40;   // for the logo to cross the band
        public const double PauseSeconds = 8;        // still between two moves
        public const double MoveSeconds = 4;         // one move
        public const int Steps = 4;                  // moves from one end to the other
        private const double SegmentSeconds = PauseSeconds + MoveSeconds;

        /// <summary>Left edge of the logo at t seconds: from the middle to the right, then in again from the left.</summary>
        public static double LogoX(double t, double bandWidth, double logoWidth)
        {
            double span = bandWidth + logoWidth;
            if (span <= 0) return 0;
            double phase = Frac(0.5 + t / LogoCrossSeconds);   // 0.5 = in the middle at the start
            return -logoWidth + phase * span;
        }

        /// <summary>0 = the two QR blocks together in the middle (the start), 1 = apart as far as they go, one to the right and
        /// the other to the left; follows the up and down steps.</summary>
        public static double Spread(double t)
        {
            return Math.Abs(2.0 * VerticalFraction(t) - 1.0);
        }

        /// <summary>0 = the text at the top of its space (QR code at the bottom), 1 = the other way round; 0.5 at the start.</summary>
        public static double VerticalFraction(double t)
        {
            double u = t / SegmentSeconds + Steps / 2.0;     // starts in the middle, with a pause
            int k = (int)(Math.Floor(u) % (2 * Steps));
            double within = Frac(u) * SegmentSeconds;
            double progress = within < PauseSeconds ? 0 : Smooth((within - PauseSeconds) / MoveSeconds);
            if (k < Steps) return (k + progress) / Steps;
            return 1 - (k - Steps + progress) / Steps;
        }

        /// <summary>Top of an element of the given size in its space: 0 .. space - size. Taller than its space
        /// (negative range): it scrolls, so that its hidden part shows too.</summary>
        public static double Offset(double fraction, double space, double size)
        {
            return fraction * (space - size);
        }

        private static double Frac(double x) { return x - Math.Floor(x); }

        private static double Smooth(double x)
        {
            x = Math.Min(1, Math.Max(0, x));
            return x * x * (3 - 2 * x);
        }
    }
}
