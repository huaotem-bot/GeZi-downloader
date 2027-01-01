// GeZi —— 多网盘下载器 (Multi-cloud downloader)

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using GeZi.Core.Models;

namespace GeZi.Core.Api
{
    /// <summary>支持解析与下载的网盘种类。</summary>
    public enum PanKind
    {
        /// <summary>夸克网盘（pan.quark.cn / drive.quark.cn）。</summary>
        Quark = 0,
        /// <summary>UC 网盘（drive.uc.cn）。</summary>
        Uc = 1,
        /// <summary>阿里云盘（aliyundrive.com / alipan.com）。</summary>
        Aliyun = 2,
        /// <summary>迅雷云盘（pan.xunlei.com）。</summary>
        Xunlei = 3,
        /// <summary>中国移动云盘（yun.139.com / caiyun.139.com，前身和彩云）。</summary>
        C139 = 4,
        /// <summary>115 网盘（115.com / 115cdn.com / 115rc.com）。</summary>
        Pan115 = 5,
        /// <summary>天翼云盘（cloud.189.cn / api.cloud.189.cn）。</summary>
        Tianyi = 6,
        /// <summary>PikPak（mypikpak.com，境外接口）。</summary>
        PikPak = 7,
    }

    /// <summary>从分享链接/文案里解析出来的引用。</summary>
    public sealed class PanShareRef
    {
        public PanKind Kind { get; set; }

        /// <summary>分享 ID。夸克/UC 是 /s/ 后面那串； 阿里是 /s/ 后面的 share_id；迅雷是 /s/ 后面的 share_id。</summary>
        public string ShareId { get; set; } = "";

        /// <summary>提取码/访问码。没有密码的分享为空串。</summary>
        public string Passcode { get; set; } = "";

        /// <summary>链接里带的子目录 fid（夸克/UC 的 /s/xxx/fid 形态）。</summary>
        public string StartFid { get; set; } = "0";

        /// <summary>原始输入（诊断与日志用，可能含提取码，展示前要脱敏）。</summary>
        public string RawUrl { get; set; } = "";

        public bool HasPasscode
        {
            get { return !string.IsNullOrEmpty(Passcode); }
        }

        public override string ToString()
        {
            return Kind + ":" + ShareId;
        }
    }

    /// <summary>统一后的文件条目。各网盘字段名不同（fid/file_id/id、file_name/name）， 在这里归一化，上层只认这一种。</summary>
    public sealed class PanFileEntry
    {
        public string Fid { get; set; }
        public string Name { get; set; }
        public long Size { get; set; }
        public bool IsDir { get; set; }

        /// <summary>分享场景下取直链所需的附加令牌 （夸克/UC 的 share_fid_token、阿里的 file_id 本身、迅雷的 file_id）。</summary>
        public string Token { get; set; }

        /// <summary>分享列表里**自带**的直链（可空）。</summary>
        public string DirectUrl { get; set; }

        /// <summary>服务端给的内容哈希（有就带上，用于下载完成后校验）。</summary>
        public string Md5 { get; set; }
        public string Sha1 { get; set; }
        public string Sha256 { get; set; }

        /// <summary>最后修改时间（UTC）。服务端未提供/非法为 null，绝不以创建时间替代。</summary>
        public DateTime? ModifiedAtUtc { get; set; }

        public PanFileEntry Clone()
        {
            return (PanFileEntry)MemberwiseClone();
        }
    }

    /// <summary>各网盘的能力差异。UI 据此决定显示/隐藏哪些按钮， 避免"按钮能点但点了必然失败"。</summary>
    public sealed class PanCapabilities
    {
        /// <summary>是否支持免转存（不保存到自己网盘直接取直链）。</summary>
        public bool TransferFree { get; set; }

        /// <summary>是否需要图形验证码（极验滑块等）才能取链。</summary>
        public bool NeedsCaptcha { get; set; }

        /// <summary>是否需要额外的请求签名头（x-signature / x-canary 之类）。</summary>
        public bool NeedsSignature { get; set; }

        /// <summary>分享是否支持提取码。</summary>
        public bool SupportsPasscode { get; set; } = true;

        /// <summary>是否支持浏览分享内的子目录。</summary>
        public bool SupportsSubFolder { get; set; } = true;

        /// <summary>是否需要登录态才能取直链（三个网盘都是 true）。</summary>
        public bool RequiresLogin { get; set; } = true;

        /// <summary>给用户看的一句话说明（含已知限制）。</summary>
        public string Note { get; set; } = "";
    }

    /// <summary>自有网盘的容量信息（账号卡片上那条进度条的数据来源）。</summary>
    public sealed class PanSpaceInfo
    {
        /// <summary>总容量（字节）。0 表示这家没返回，界面按"未知"处理。</summary>
        public long Total { get; set; }

        /// <summary>已用容量（字节）。</summary>
        public long Used { get; set; }
    }

    /// <summary>分享「是否还有效」的探测结论。</summary>
    public enum ShareProbeStatus
    {
        /// <summary>还没探过 / 探不出结论。</summary>
        Unknown = 0,

        /// <summary>链接还有效（能换到凭证、能列出目录）。</summary>
        Alive = 1,

        /// <summary>链接**确定**失效：服务端明确说了「链接无效 / 提取码错 / 已取消」。</summary>
        Invalid = 2,
    }

    /// <summary>一次分享探测的结果（状态 + 给界面看的一句话原因）。</summary>
    public sealed class ShareProbeResult
    {
        public ShareProbeStatus Status { get; set; } = ShareProbeStatus.Unknown;

        /// <summary>原因（失效时给用户看；网络故障时写「网络没通」之类）。</summary>
        public string Reason { get; set; } = "";

        public bool IsAlive
        {
            get { return Status == ShareProbeStatus.Alive; }
        }

        public bool IsInvalid
        {
            get { return Status == ShareProbeStatus.Invalid; }
        }
    }

    /// <summary>分享文件转存到自己网盘（默认转存路线）。 不实现它的 provider（如 115 网盘）只能免转存直链。</summary>
    public interface IPanShareSaver
    {
        /// <summary>把分享文件转存到自己网盘并取直链；返回的 StoredId 供任务结束清理。</summary>
        Task<IReadOnlyList<DownloadLink>> SaveShareAsync(
            PanShareRef shareRef, IList<PanFileEntry> files, CancellationToken cancel = default);
    }

    /// <summary>清理旧版本留在根目录的临时转存文件夹（只处理本程序生成的旧命名，不碰用户目录）。</summary>
    public interface IPanLegacyTempCleaner
    {
        Task<int> PurgeLegacyTempFoldersAsync(CancellationToken cancel = default);
    }

    /// <summary>网盘能力的统一契约。 设计原则：**只抽"取直链"这一条链路**，不碰下载引擎。</summary>
    public interface IPanProvider : IDisposable
    {
        /// <summary>这个实现对应的网盘。</summary>
        PanKind Kind { get; }

        /// <summary>展示名（"夸克网盘"/"UC网盘"/…）。</summary>
        string DisplayName { get; }

        /// <summary>能力声明。</summary>
        PanCapabilities Capabilities { get; }

        /// <summary>是否已具备可用登录态。没有就应提示用户先登录。</summary>
        bool IsLoggedIn { get; }

        /// <summary>当前账号标识（昵称或 uid），未登录返回空串。</summary>
        string AccountName { get; }

        /// <summary>当前账号的**稳定 id**（接口给的 user_id / uid），拿不到返回空串。</summary>
        string AccountId { get; }

        /// <summary>账号头像 URL。拿不到（或该账号根本没设头像）返回空串， 界面回退成"昵称首字"的彩色圆形头像 —— 不留空白圆圈。</summary>
        string AvatarUrl { get; }

        /// <summary>用分享引用换出根目录条目。</summary>
        /// <exception cref="QuarkApiException">网盘返回错误（密码错、链接失效等）。</exception>
        Task<IReadOnlyList<PanFileEntry>> ListShareAsync(
            PanShareRef shareRef, string parentFid, CancellationToken cancel = default);

        /// <summary>免转存取直链：不保存到自己网盘，直接拿下载地址。</summary>
        Task<IReadOnlyList<DownloadLink>> GetShareDownloadLinksAsync(
            PanShareRef shareRef, IList<PanFileEntry> files, CancellationToken cancel = default);

        /// <summary>取自己网盘内文件的直链（已转存/自有文件）。</summary>
        Task<IReadOnlyList<DownloadLink>> GetOwnDownloadLinksAsync(
            IList<PanFileEntry> files, CancellationToken cancel = default);

        /// <summary>清理「为了取直链而转存」到自己网盘的临时文件/目录。</summary>
        /// <param name="storedIds">取自 的 id 列表。</param>
        Task CleanupStoredAsync(IList<string> storedIds, CancellationToken cancel = default);

        /// <summary>把文件**从用户网盘删除**（进回收站）。</summary>
        Task DeleteFilesAsync(IList<string> fileIds, CancellationToken cancel = default);

        // ---------------- 自有网盘浏览 ----------------

        /// <summary>最近一次 失败的原因（成功时为空串）。</summary>
        string LastError { get; }

        /// <summary>校验登录态是否仍然有效，并取回昵称（拿不到真名时返回兜底值）。</summary>
        Task<(bool ok, string nick)> ValidateAsync(CancellationToken cancel = default);

        /// <summary>列出自己网盘里某个目录下的条目。</summary>
        /// <remarks>
        /// 返回的 <see cref="Models.QuarkFileEntry"/> 是全应用统一的条目模型
        /// （Fid/Name/Size/IsDir/Token），界面和下载引擎都只认它，
        /// 所以各网盘只要把响应映射成这个模型即可，不需要各写一套列表 UI。
        /// </remarks>
        Task<IReadOnlyList<Models.QuarkFileEntry>> ListOwnDirAsync(
            string parentId, CancellationToken cancel = default);

        /// <summary>查自己网盘的容量用量（账号卡片上的剩余空间）。</summary>
        Task<PanSpaceInfo> GetSpaceAsync(CancellationToken cancel = default);

        /// <summary>**轻量**探测一个分享还有没有效 —— 只换凭证，不列目录。</summary>
        Task<ShareProbeResult> ProbeShareAsync(
            PanShareRef shareRef, CancellationToken cancel = default);
    }
}