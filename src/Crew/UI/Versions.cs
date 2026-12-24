using System;

namespace Crew.UI
{
    public static class Versions
    {
        // 0 when either can't be read
        public static int Compare(string a, string b)
        {
            if (!TryParse(a, out Version va) || !TryParse(b, out Version vb)) return 0;
            return va.CompareTo(vb);
        }

        public static bool TryParse(string tag, out Version v)
        {
            v = null;
            if (string.IsNullOrEmpty(tag)) return false;
            string s = tag.Trim().TrimStart('v', 'V');
            int dash = s.IndexOfAny(new[] { '-', '+' });
            if (dash >= 0) s = s.Substring(0, dash);
            if (!Version.TryParse(s, out Version parsed)) return false;
            v = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0));
            return true;
        }
    }
}
