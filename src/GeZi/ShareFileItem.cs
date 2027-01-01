// GeZi —— 多网盘下载器 (Multi-cloud downloader)

using System;
using System.ComponentModel;
using System.Globalization;
using GeZi.Providers;
using GeZi.Providers.Quark;
using GeZi.Providers.Uc;
using GeZi.Providers.Aliyun;
using GeZi.Providers.Xunlei;
using GeZi.Providers.Shared;
using GeZi.Providers.Qr;

using GeZi.Services;
namespace GeZi
{
    /// <summary>分享文件条目（供列表展示与下载）。</summary>
    public class ShareFileItem : INotifyPropertyChanged
    {
        public string Fid { get; set; }
        public string Token { get; set; }
        public string Name { get; set; }

        /// <summary>文件自身的字节数。**文件夹恒为 0** —— 夸克列表接口对目录不返回大小。</summary>
        public long Size { get; set; }

        public string RelDir { get; set; } = "";
        public bool IsDir { get; set; }

        /// <summary>网盘返回的修改时间（UTC）；未知为 null，不用创建时间顶替。</summary>
        public DateTime? ModifiedAtUtc { get; set; }

        /// <summary>列表显示的修改时间（转本地时间）；未知显示「—」。</summary>
        public string ModifiedAtText
        {
            get
            {
                if (ModifiedAtUtc == null) return "—";
                return ModifiedAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            }
        }

        private long? _dirSize;
        private bool _dirSizeFailed;

        /// <summary>文件夹的**递归总大小**（后台算出来后填进来）。</summary>
        public long? DirSize
        {
            get { return _dirSize; }
            set
            {
                _dirSize = value;
                Raise(nameof(DirSize));
                Raise(nameof(SizeText));
            }
        }

        /// <summary>该文件夹大小算失败了（接口报错/被取消）→ 显示「—」，不显示误导性的 0 B。</summary>
        public bool DirSizeFailed
        {
            get { return _dirSizeFailed; }
            set
            {
                _dirSizeFailed = value;
                Raise(nameof(DirSizeFailed));
                Raise(nameof(SizeText));
            }
        }

        /// <summary>列表右侧显示的大小文案。</summary>
        public string SizeText
        {
            get
            {
                // 🚨🚨 2026-11-04：**必须走 Util.FormatSize**，不许再有自己的实现。
                if (!IsDir)
                    return Util.FormatSize(Size);
                if (_dirSizeFailed)
                    return "—";
                if (_dirSize == null)
                    return "计算中…";
                return Util.FormatSize(_dirSize.Value);
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void Raise(string name)
        {
            var h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(name));
        }

        // 2026-11-04：私有 FormatSize 已删除。
    }
}
