using System;

namespace Crew.UI
{
    /// <summary>Reads and compares Crew version tags ("0.9.8", "v0.9.8").</summary>
    public static class Versions
    {
        /// <summary>0 when either can't be read.</summary>
        public static int Compare(string a, string b)
        {
            if (!TryParse(a, out var va) || !TryParse(b, out var vb)) return 0;
            return va.CompareTo(vb);
        }

        public static bool TryParse(string tag, out Version v)
        {
            v = null;
            if (string.IsNullOrEmpty(tag)) return false;
            string s = tag.Trim().TrimStart('v', 'V');
            int dash = s.IndexOfAny(new[] { '-', '+' });
            if (dash >= 0) s = s.Substring(0, dash);
            if (!Version.TryParse(s, out var parsed)) return false;
            v = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0));
            return true;
        }
    }
}
