using System;
using System.Collections.Generic;
using System.Linq;

namespace Kasanie
{
    /// <summary>Мелкие расчёты, общие для анализа.</summary>
    internal static class Calc
    {
        public static double Part(double[] sorted, double p) => sorted[Math.Min(sorted.Length - 1, (int)Math.Floor(sorted.Length * p))];
        public static double[] Sorted(IEnumerable<double> a) { var s = a.ToArray(); Array.Sort(s); return s; }

        /// <summary>Звено фильтра Баттерворта второго порядка.</summary>
        public static double[] Section(bool high, double f, double rate)
        {
            double w = 2 * Math.PI * f / rate, c = Math.Cos(w), q = Math.Sin(w) / Math.Sqrt(2), k = high ? (1 + c) / 2 : (1 - c) / 2, a = 1 + q;
            return new[] { k / a, (high ? -2 : 2) * k / a, k / a, -2 * c / a, (1 - q) / a };
        }
    }
}
