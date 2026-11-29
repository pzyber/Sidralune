using System;
using System.Collections.Generic;
using Sidralune.Core.Ephemeris;
using Sidralune.Core.Mathematics;

namespace Sidralune.Science.SolarSystem
{
    /// <summary>
    /// The longitude on a planet's central meridian as seen from the Earth, and when a longitude (a feature such as
    /// Jupiter's Great Red Spot) is on it. Jupiter has three systems: I for its equatorial belts, II for the rest, and
    /// III for its magnetic field; the others have one.
    /// </summary>
    public static class CentralMeridians
    {
        /// <summary>The central meridian's longitude (west longitude, degrees); system 1, 2 or 3 for Jupiter, ignored for the others.</summary>
        public static double At(Body b, int system, double jdTT)
        {
            var earth = EphemerisManager.Position(Body.Earth, jdTT);
            double tau = 0;
            var d = Vec3.Zero;
            for (int i = 0; i < 3; i++)
            {
                d = EphemerisManager.Position(b, jdTT - tau) - earth;
                tau = d.Length * AstroMath.LightTimeAU_days;
            }
            if (b == Body.Jupiter)
            {
                double s1, s2, s3;
                PlanetPhysics.JupiterCentralMeridians(jdTT, d, tau, out s1, out s2, out s3);
                return system == 1 ? s1 : system == 3 ? s3 : s2;
            }
            double cm, lat, pa;
            PlanetPhysics.Orientation(b, jdTT, d, tau, out cm, out lat, out pa);
            return cm;
        }

        /// <summary>
        /// When the longitude is on the central meridian between jdTT and jdTT + days, in TT Julian days: the central
        /// meridian is followed every 10 minutes, and each crossing refined to a fraction of a second.
        /// </summary>
        public static List<double> Transits(Body b, int system, double lonDeg, double jdTT, double days)
        {
            var list = new List<double>();
            Func<double, double> off = jd => Math.IEEERemainder(At(b, system, jd) - lonDeg, 360);
            const double step = 1.0 / 144;
            double t0 = jdTT, f0 = off(t0);
            for (double t1 = jdTT + step; t1 <= jdTT + days + 1e-9; t1 += step)
            {
                double f1 = off(t1);
                // the longitude comes onto the meridian: the offset rises through 0 (not the wrap at ±180°)
                if (f0 < 0 && f1 >= 0 && f1 - f0 < 180)
                {
                    double a = t0, fa = f0, c = t1, fc = f1, t = t1;
                    for (int i = 0; i < 4; i++)
                    {
                        t = a - fa * (c - a) / (fc - fa);
                        double ft = off(t);
                        if (Math.Abs(ft) < 1e-5) break;
                        if (ft < 0) { a = t; fa = ft; } else { c = t; fc = ft; }
                    }
                    list.Add(t);
                }
                t0 = t1; f0 = f1;
            }
            return list;
        }
    }
}
