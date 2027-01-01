// GeZi —— 多网盘下载器 (Multi-cloud downloader)

using System;
using System.Collections.Generic;
using GeZi.Core.Models;
using GeZi.Core.Api;
using GeZi.Core.Support;

namespace GeZi.Providers.Shared
{
    /// <summary>多网盘条目与界面既有条目类型之间的转换。</summary>
    public static class PanEntryMapper
    {
        /// <summary>多网盘条目 → 界面/引擎使用的条目类型。</summary>
        public static QuarkFileEntry ToQuarkEntry(PanFileEntry src)
        {
            if (src == null)
                return new QuarkFileEntry { Fid = "", Name = "", Size = 0, IsDir = false, Token = "" };

            return new QuarkFileEntry
            {
                Fid = src.Fid ?? "",
                Name = src.Name ?? "",
                Size = src.Size,
                IsDir = src.IsDir,
                Token = src.Token ?? "",
                ModifiedAtUtc = src.ModifiedAtUtc,
            };
        }

        /// <summary>批量转换； 为 null 时返回空列表而不是 null。</summary>
        public static List<QuarkFileEntry> ToQuarkEntries(IEnumerable<PanFileEntry> src)
        {
            var result = new List<QuarkFileEntry>();
            if (src == null)
                return result;

            foreach (var e in src)
                result.Add(ToQuarkEntry(e));
            return result;
        }

        /// <summary>界面条目 → 多网盘条目（取直链时把 fid/name/token 带回去）。</summary>
        public static PanFileEntry ToPanEntry(QuarkFileEntry src)
        {
            if (src == null)
                return new PanFileEntry { Fid = "", Name = "", Size = 0, IsDir = false, Token = "" };

            return new PanFileEntry
            {
                Fid = src.Fid ?? "",
                Name = src.Name ?? "",
                Size = src.Size,
                IsDir = src.IsDir,
                Token = src.Token ?? "",
                ModifiedAtUtc = src.ModifiedAtUtc,
            };
        }

        /// <summary>批量转换；null 返回空列表。</summary>
        public static List<PanFileEntry> ToPanEntries(IEnumerable<QuarkFileEntry> src)
        {
            var result = new List<PanFileEntry>();
            if (src == null)
                return result;

            foreach (var e in src)
                result.Add(ToPanEntry(e));
            return result;
        }
    }
}