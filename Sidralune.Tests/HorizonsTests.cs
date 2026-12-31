using System;
using Sidralune.Core;
using Sidralune.Core.Coordinates;
using Sidralune.Core.Ephemeris;
using Sidralune.Core.Mathematics;
using Sidralune.Core.Time;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Sidralune.Tests.Checks;

namespace Sidralune.Tests
{
    /// <summary>Analytic ephemeris vs JPL Horizons astrometric geocentric RA/Dec (0h TT).</summary>
    [TestClass]
    public class HorizonsTests : TestBase
    {
        // jd, ra, dec
        private static readonly double[,] Saturn = {
            {2447892.5,287.03993,-22.22028},{2451696.5,51.27283,16.62827},{2455256.5,183.50621,1.24099},{2458362.5,272.50102,-22.69987},
            {2461331.5,10.13988,1.42016},{2464448.5,121.05937,20.87328},{2467981.5,244.93650,-19.64623}};
        private static readonly double[,] Jupiter = {
            {2447892.5,95.81940,23.21442},{2451696.5,51.33508,17.83080},{2455256.5,341.63463,-8.78699},{2458362.5,224.69734,-16.06955},
            {2461331.5,144.61571,14.77290},{2464448.5,28.09387,10.43002},{2467981.5,312.45086,-18.40040}};

        private static double SepArcsec(Body b, double jd, double raDeg, double decDeg)
        {
            var e = EphemerisManager.Position(Body.Earth, jd);
            Vec3 d = Vec3.Zero; double tau = 0;
            for (int i = 0; i < 4; i++) { d = EphemerisManager.Position(b, jd - tau) - e; tau = d.Length * AstroMath.LightTimeAU_days; }
            var eq = Equatorial.FromVector(d);
            return AstroMath.Separation(eq.Ra, eq.Dec, raDeg * AstroMath.Deg2Rad, decDeg * AstroMath.Deg2Rad) * AstroMath.Rad2ArcSec;
        }

        private static double Rms(Body b, double[,] t)
        {
            double s = 0; int n = t.GetLength(0);
            for (int i = 0; i < n; i++) { double x = SepArcsec(b, t[i, 0], t[i, 1], t[i, 2]); s += x * x; }
            return Math.Sqrt(s / n);
        }

        [TestMethod]
        public void TestAnalyticVsHorizons()
        {
            double j = Rms(Body.Jupiter, Jupiter), sa = Rms(Body.Saturn, Saturn);
            Info(string.Format("Jupiter rms {0:0.0}\"  Saturn rms {1:0.0}\"", j, sa));
            CheckTrue("Jupiter rms < 150\"", j < 150);
            CheckTrue("Saturn rms < 330\"", sa < 330);
        }

        // perigees and apogees from Horizons' geometric distances between the centres (DE441): jd (TT), km
        private static readonly double[,] MoonApsides = {
            {2461398.85595,356650.2},{2461412.83945,406607.0},{2461427.40921,357283.2},{2461440.06401,406189.5},{2461812.33111,356679.1},{2462225.73680,356663.1}};
        // the Moon's distance from Greenwich in Horizons: UTC year, month, day, hour, km
        private static readonly double[,] MoonFromGreenwich = {
            { 2026, 12, 31, 9, 386202.1 }, { 2026, 12, 31, 21, 395137.6 }, { 2027, 1, 1, 9, 391362.3 }, { 2027, 1, 1, 21, 400524.8 } };

        [TestMethod]
        public void TestMoonDistanceVsHorizons()
        {
            if (!EphemerisManager.HasHighPrecision) MoonDistance("Built-in", 12, 10);
            // with DE440s (a copy of the one installed for Sidralune, when there is one) perigee and apogee use it too
            bool loadedHere = EclipseGeometryTests.UseInstalledDe440();
            try
            {
                if (EphemerisManager.HasHighPrecision) MoonDistance("DE440", 0.2, 0.5);
                else Info("No DE440s installed: only the built-in theory checked");
            }
            finally { if (loadedHere) EphemerisManager.UnloadSpk(); }
        }

        private static void MoonDistance(string source, double km, double minutes)
        {
            for (int i = 0; i < MoonApsides.GetLength(0); i++)
            {
                double jd = MoonApsides[i, 0];
                string tag = source + ", " + AstroTime.FromTT(jd).ToDateTimeUtc().ToString("yyyy-MM-dd") + ": ";
                var found = Events.MoonDistanceExtremes(jd - 3, jd + 3);
                CheckTrue(tag + "one perigee or apogee", found.Count == 1, found.Count + " found");
                if (found.Count != 1) continue;
                CheckTrue(tag + "the right one", found[0].Kind == (MoonApsides[i, 1] < 380000 ? EventKind.Perigee : EventKind.Apogee), found[0].Kind.ToString());
                Check(tag + "its distance (km)", found[0].Value, MoonApsides[i, 1], km);
                Check(tag + "its time (min)", (found[0].Time.JdTT - jd) * 1440, 0, minutes);
            }
            // the distance Tonight shows is from the site, which can be 6,400 km from that between the centres
            var greenwich = new Observer();
            for (int i = 0; i < MoonFromGreenwich.GetLength(0); i++)
            {
                var t = new DateTime((int)MoonFromGreenwich[i, 0], (int)MoonFromGreenwich[i, 1], (int)MoonFromGreenwich[i, 2], (int)MoonFromGreenwich[i, 3], 0, 0, DateTimeKind.Utc);
                Check(source + ", from Greenwich " + t.ToString("yyyy-MM-dd HH:mm") + " (km)", new SkyContext(greenwich, AstroTime.FromDateTime(t)).BodyPlace(Body.Moon).Distance * AstroMath.AU_km, MoonFromGreenwich[i, 4], km);
            }
        }
    }
}
