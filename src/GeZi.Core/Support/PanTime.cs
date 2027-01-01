// GeZi —— 多网盘下载器 (Multi-cloud downloader)

using System;
using System.Globalization;

namespace GeZi.Core.Support
{
    /// <summary>各网盘时间字段归一化为 UTC。缺失、非法、越界一律 null，不伪造时间。</summary>
    public static class PanTime
    {
        private static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);
        private const long MaxUnixSeconds = 253402300799L;          // 9999-12-31T23:59:59Z
        private const long MaxUnixMilliseconds = 253402300799999L;  // 9999-12-31T23:59:59.999Z

        /// <summary>Unix 时间戳（秒或毫秒；数字或数字串，≥1e11 视为毫秒）。</summary>
        public static DateTime? FromUnix(object value)
        {
            string s = TextOf(value);
            if (s == null) return null;
            decimal num;
            if (!decimal.TryParse(s,
                    NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                    CultureInfo.InvariantCulture, out num))
                return null;
            if (num <= 0) return null;

            if (num >= 100000000000m)
            {
                if (num > MaxUnixMilliseconds) return null;
                return FromUnixMilliseconds((long)decimal.Truncate(num));
            }
            if (num > MaxUnixSeconds) return null;
            return FromUnixSeconds((long)decimal.Truncate(num));
        }

        private static DateTime? FromUnixSeconds(long seconds)
        {
            if (seconds < 1 || seconds > MaxUnixSeconds) return null;
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds);
        }

        private static DateTime? FromUnixMilliseconds(long milliseconds)
        {
            if (milliseconds < 1 || milliseconds > MaxUnixMilliseconds) return null;
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(milliseconds);
        }

        /// <summary>ISO 8601 时间串；必须带 Z 或 ±hh:mm 偏移，否则视为未知。</summary>
        public static DateTime? FromIso(object value)
        {
            string s = TextOf(value);
            if (s == null || !HasExplicitOffset(s)) return null;
            return ParseIso(s);
        }

        /// <summary>文本时间：带偏移的 ISO 8601、北京时间 "yyyy-MM-dd HH:mm:ss"、139 的 "yyyyMMddHHmmss"。</summary>
        public static DateTime? FromText(object value)
        {
            string s = TextOf(value);
            if (s == null) return null;

            if (HasExplicitOffset(s))
                return ParseIso(s);

            DateTime dt;
            if (s.Length == 14 && IsAsciiDigits(s))
            {
                if (!DateTime.TryParseExact(s, "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out dt))
                    return null;
                return FromBeijing(dt);
            }
            if (DateTime.TryParseExact(s, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out dt))
                return FromBeijing(dt);
            return null;
        }

        private static DateTime? ParseIso(string s)
        {
            DateTimeOffset dto;
            if (!DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out dto))
                return null;
            return dto.UtcDateTime;
        }

        private static DateTime? FromBeijing(DateTime local)
        {
            try
            {
                var dto = new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), BeijingOffset);
                return dto.UtcDateTime;
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }

        private static string TextOf(object value)
        {
            if (value == null) return null;
            string s = value as string ?? Convert.ToString(value, CultureInfo.InvariantCulture);
            if (s == null) return null;
            s = s.Trim();
            return s.Length == 0 ? null : s;
        }

        private static bool HasExplicitOffset(string s)
        {
            char last = s[s.Length - 1];
            if (last == 'Z' || last == 'z') return true;
            int t = s.IndexOf('T');
            return t > 0 && (s.IndexOf('+', t) > 0 || s.IndexOf('-', t) > 0);
        }

        private static bool IsAsciiDigits(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c < '0' || c > '9') return false;
            }
            return true;
        }
    }
}
