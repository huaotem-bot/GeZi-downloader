// GeZi —— 多网盘下载器 (Multi-cloud downloader)

namespace GeZi.Core.Models
{
    /// <summary>目录/文件条目，经过 _norm 归一化后的形态。</summary>
    public class QuarkFileEntry
    {
        public string Fid { get; set; }
        public string Name { get; set; }
        public long Size { get; set; }
        public bool IsDir { get; set; }
        /// <summary>分享场景下的 share_fid_token，取直链时需要。</summary>
        public string Token { get; set; }
        /// <summary>最后修改时间（UTC）。服务端未提供/非法为 null。</summary>
        public System.DateTime? ModifiedAtUtc { get; set; }
    }
}
