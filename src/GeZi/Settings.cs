// GeZi —— 多网盘下载器 (Multi-cloud downloader)

using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Serialization;
using GeZi.Core.Support;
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
    public class AppSettings
    {
        /// <summary>配置迁移版本（0=旧配置；1=2026-12-23 迅雷旧默认 16→8 迁移后）。</summary>
        public int ConfigVersion { get; set; } = 0;

        /// <summary>单任务下载线程数（= 单文件最大并发连接）。</summary>
        /// <summary>单文件并发连接数。 依据 `docs/CDN并发阈值-实测.md` 的实测拐点： ``` 并发 总速中位 单连接速 64 4.00 MB/s 64.0 KB/s 128 7.98 MB/s 63.8 KB/s 256 …</summary>
        public int Threads { get; set; } = 256;

        /// <summary>速度档位（设置页「网络与下载」卡片标题右侧的三档滑块）。</summary>
        public int SpeedTier { get; set; } = 0;

        // 2026-11-05 四网盘并发：0＝未配置→回落 Threads；老配置无字段即 0。
        // 非 0 由 MainWindow.ThreadsFor(kind) 取，min 服务端上限（迅雷16/阿里64/UC256 实测），防自毁。
        public int ThreadsQuark { get; set; } = 0;
        public int ThreadsUc { get; set; } = 0;
        public int ThreadsAliyun { get; set; } = 0;
        public int ThreadsXunlei { get; set; } = 0;
        // 2026-12-20 八家扩展：0＝未配置→回落各家默认（DownloadPolicy.DefaultThreadsFor）。
        public int ThreadsC139 { get; set; } = 0;
        public int ThreadsPan115 { get; set; } = 0;
        public int ThreadsTianyi { get; set; } = 0;
        public int ThreadsPikPak { get; set; } = 0;

        // 2026-12-31 每网盘协议选择：0=自动（默认，按 host 自动识别），1=强制 H1，2=强制 H2。
        public int ProtocolQuark { get; set; } = 0;
        public int ProtocolUc { get; set; } = 0;
        public int ProtocolAliyun { get; set; } = 0;
        public int ProtocolXunlei { get; set; } = 0;
        public int ProtocolC139 { get; set; } = 0;
        public int ProtocolPan115 { get; set; } = 0;
        public int ProtocolTianyi { get; set; } = 0;
        public int ProtocolPikPak { get; set; } = 0;

        /// <summary>目标在机械盘时的连接数上限（= 同时进行的 Range 请求数）。</summary>
        /// <summary>机械盘（HDD）并发上限。</summary>
        public int HddMaxConcurrency { get; set; } = 32;

        /// <summary>2026-12-26：手动指定磁盘类型（0=自动检测，1=固态硬盘 SSD，2=机械硬盘 HDD）。</summary>
        public int DiskMediaOverride { get; set; } = 0;

        /// <summary>2026-12-26：内存写缓存（临时中转站）总预算 MB；0 = 自动（128 MB，单任务封顶 64 MB）。</summary>
        public int MemoryBufferMb { get; set; } = 0;

        /// <summary>每个 host 最多开几条 HTTP/2 连接（默认 48，与引擎侧的既有常量一致）。</summary>
        public int H2MaxConnections { get; set; } = 48;

        public int ConcurrentTasks { get; set; } = 3;
        public string OutDir { get; set; } = "";
        /// <summary>上一次因为「目录不可写」被临时降级时，用户原本选的目录。</summary>
        public string OutDirFallbackFrom { get; set; } = "";
        public bool AutoClean { get; set; } = true;


        /// <summary>全场总速上限（KB/s）。</summary>
        public int MaxTotalSpeedKb { get; set; } = 0;

        /// <summary>严格校验（下载完成后全量哈希比对）。</summary>
        public bool StrictVerify { get; set; } = false;

        /// <summary>大文件一次取几条直链存进池子（≥200 MB 才生效），默认 3。</summary>
        public int AltLinks { get; set; } = 1;

        /// <summary>用户是否动过「链接池换链加速」开关。</summary>
        public bool LinkPoolConfigured { get; set; }

        // ---- 取链（直链获取）与入队参数：全部可在 GeZi.config.xml 里手改，缺省/0 回落上游默认值 ----

        /// <summary>每轮取链重试前的等待（毫秒，逗号分隔）；数组长度 = 轮数，如 "0,800,1600,3000,5000"；"0" = 只跑一轮不重试。</summary>
        public string LinkFetchDelaysMs { get; set; } = "0,800,1600,3000,5000";

        /// <summary>单次批量取链请求包含的文件数（1–100）；0 = 默认 20。</summary>
        public int LinkFetchBatchSize { get; set; } = 20;

        /// <summary>同时进行的取链批次数（1–16）；0 = 默认 4。</summary>
        public int LinkFetchBatchConcurrency { get; set; } = 4;

        /// <summary>剩多少条以内才逐个单请求兜底（上限 500）；0 = 不做逐个兜底。</summary>
        public int LinkFetchSingleRetryMax { get; set; } = 30;

        /// <summary>逐个单请求之间的间隔（毫秒）；0 = 不等，负数回落默认 150。</summary>
        public int LinkFetchSingleRetryDelayMs { get; set; } = 150;

        /// <summary>连续多少轮「整轮被限流/鉴权拒绝（401/412/429）」后熔断中止取链（1–10）；0 = 不熔断。</summary>
        public int LinkFetchThrottleBreakRounds { get; set; } = 2;

        /// <summary>触发限流后的首次降温等待（毫秒，连续触发按 2 倍递增）；0 = 不额外等待，负数回落默认 3000。</summary>
        public int LinkFetchThrottleCooldownMs { get; set; } = 3000;

        /// <summary>本轮出现过限流后，逐个兜底最多再试几个（上限 500）；0 = 跳过逐个兜底，负数 = 沿用 LinkFetchSingleRetryMax。</summary>
        public int LinkFetchThrottleSingleRetryMax { get; set; } = 0;

        /// <summary>逐个兜底阶段连续多少次限流后中止（默认 2）；0 = 不中止。</summary>
        public int LinkFetchThrottleSingleBreak { get; set; } = 2;

        /// <summary>重复下载同一目录时，本地已存在且完整（同大小、无断点残留）的同名文件是否直接跳过；默认 false = 另存为 (1)/(2)…。</summary>
        public bool SkipExistingComplete { get; set; } = false;

        /// <summary>【已废弃，仅保留字段兼容旧配置】「未完成」入口静音标志（2026-11-03 引入，2026-11-04 废弃）。</summary>
        [System.Obsolete("2026-11-04 废弃：静音会让「未完成」入口永久消失，改用「有条数就显示」。", false)]
        public bool PendingReminderMuted { get; set; }

        /// <summary>【已废弃，仅保留字段兼容旧配置】见 。</summary>
        [System.Obsolete("2026-11-04 废弃，同 PendingReminderMuted。", false)]
        public string PendingMutedSignature { get; set; }

        /// <summary>是否跟随 Windows 系统代理（2026-10-11 新增）。</summary>
        public bool UseSystemProxy { get; set; }

        /// <summary>分片/续传元数据的根目录。</summary>
        public string PartsRoot { get; set; } = "";

        /// <summary>落盘方式：-1 = 自动，0 = 顺序写，1 = 共写。</summary>
        [XmlIgnore]
        public int StorageMode { get; set; } = 2;

        /// <summary>用户有没有**亲手点过**落盘方式（历史字段）。</summary>
        public bool StorageModeExplicit { get; set; }

        /// <summary>历史值：0 = 顺序写，1 = 共写，2 = 自动。</summary>
        [XmlIgnore]
        public int EffectiveStorageMode
        {
            get { return StorageModeExplicit ? StorageMode : 2; }
        }

        /// <summary>的序列化载体（映射到 XML 元素 StorageMode）。</summary>
        [XmlElement("StorageMode")]
        public string StorageModeText
        {
            get { return StorageMode.ToString(System.Globalization.CultureInfo.InvariantCulture); }
            set { StorageMode = ParseStorageMode(value); }
        }

        /// <summary>把配置里的落盘方式文本解析成 int。</summary>
        private static int ParseStorageMode(string raw)
        {
            // 2026-11-07：用户「不要顺序写」，归一抽 Core 纯函数（可自检）：
            // 旧值 0/-1/Sequential/Auto/未知→共写(1)，不抛，防毁其他字段。
            return GeZi.Core.Support.DownloadSizing.NormalizeStorageMode(raw);
        }

        /// <summary>曾经用过的分片根目录清单（最多 个，最近使用的在末尾）。</summary>
        public List<string> PartsDirsKnown { get; set; } = new List<string>();

        /// <summary>历史分片目录清单的长度上限（与 Python 版一致）。</summary>
        public const int PartsDirsMax = 20;

        /// <summary>登录 Cookie。内存里始终是明文（供 QuarkClient 使用）， 序列化到磁盘时由 Save/Load 做 DPAPI 加解密，字段本身不感知。</summary>
        public string Cookie { get; set; } = "";

        // ---- 多网盘凭证 ----
        // 三凭证同夸克 Cookie：内存明文、Save/Load DPAPI 加密；无扫码只能手贴，放 AppSettings，单账号足矣。

        /// <summary>UC 网盘登录 Cookie（需含 __puus）。</summary>
        public string UcCookie { get; set; } = "";

        /// <summary>当前启用的是哪个网盘的账号（PanKind 的整数值：0 夸克、1 UC）。</summary>
        public int ActivePanKind { get; set; } = 0;

        /// <summary>**上次浏览的是哪家网盘**（只影响启动时先打开哪一家）。</summary>
        public int LastBrowsePanKind { get; set; } = -1;

        /// <summary>阿里云盘 refresh_token。</summary>
        public string AliyunRefreshToken { get; set; } = "";

        /// <summary>阿里云盘短期 access_token（网页登录只给这个时使用）。</summary>
        public string AliyunAccessToken { get; set; } = "";

        /// <summary>迅雷云盘 pan_token（Authorization: Bearer 后面的那段）。</summary>
        public string XunleiPanToken { get; set; } = "";

        // ---- 2026-12-20 八家扩展凭证（内存明文、Save/Load DPAPI；设备 id 非秘密不加密） ----

        /// <summary>移动 139 网页 Cookie（含 authorization 或 auth_token+ORCHES-I-ACCOUNT-ENCRYPT）。</summary>
        public string C139Cookie { get; set; } = "";

        /// <summary>115网盘网页 Cookie（含 pan115_session）。</summary>
        public string Pan115Cookie { get; set; } = "";

        /// <summary>天翼网页 Cookie（含 COOKIE_LOGIN_USER 或 LOGIN_USER）。</summary>
        public string TianyiCookie { get; set; } = "";

        /// <summary>PikPak refresh_token（pprt: 前缀）。</summary>
        public string PikPakRefreshToken { get; set; } = "";

        /// <summary>PikPak 设备指纹（32 hex，登录时生成后永久保存，非秘密）。</summary>
        public string PikPakDeviceId { get; set; } = "";

        /// <summary>阿里云盘设备 ID（32 hex）。</summary>
        public string AliyunDeviceId { get; set; } = "";

        /// <summary>阿里云盘设备私钥（64 hex secp256k1），与 成对。</summary>
        public string AliyunDevicePrivateKey { get; set; } = "";

        /// <summary>阿里云盘的账号 id（/v2/user/get 的 user_id），登录/校验成功时写入。</summary>
        public string AliyunUserId { get; set; } = "";

        /// <summary>迅雷云盘的极验验证码 token（x-captcha-token），会过期，属于临时值。</summary>
        public string XunleiCaptchaToken { get; set; } = "";

        /// <summary>迅雷云盘 refresh_token（账号登录才有）。</summary>
        public string XunleiRefreshToken { get; set; } = "";

        /// <summary>迅雷云盘 refresh_token（**网页登录**那套，扫码 / 网页里登录得到的）。</summary>
        public string XunleiWebRefreshToken { get; set; } = "";

        /// <summary>迅雷续期**连续被服务端拒绝（HTTP 400 / invalid_grant）的次数**。</summary>
        public int XunleiRefreshFailStreak { get; set; }

        /// <summary>网页登录的子账号标识（localStorage 的 current_sub）。</summary>
        public string XunleiWebSub { get; set; } = "";

        /// <summary>网页登录的设备标识（来自 Cookie 里的 deviceid）。</summary>
        public string XunleiWebDeviceId { get; set; } = "";

        /// <summary>迅雷账号登录用的设备标识（32 hex）。</summary>
        public string XunleiDeviceId { get; set; } = "";

        public string Who { get; set; } = "";

        /// <summary>旧版全局缓存键（已废弃：昵称/头像缓存改为 PanAccount.PanNick/PanAvatar/PanAccountKey 按网盘隔离）。</summary>
        public string WhoAccountKey { get; set; } = "";

        /// <summary>账号头像 URL（登录时从 account/info 探测到的）。</summary>
        public string AvatarUrl { get; set; } = "";

        /// <summary>**当前登录账号的档案 Key**（对应 accounts/{key}.xml 的文件名）。</summary>
        /// <remarks>
        /// 用来判断"账号列表里哪一行是当前账号"。
        /// 原来是用**整串 Cookie 做字符串比较**（`acc.Cookie == _panAccount.Client.CookieStr`），
        /// 但运行时 Cookie 会被重建/刷新（顺序、条目都可能变），所以永远比不中 ——
        /// 表现为「正在登录的那个账号，它的『切换』按钮居然还是可点的」（用户反馈）。
        /// 存 Key 就没有这个问题：Key 是夸克返回的 uid，稳定不变。
        /// </remarks>
        public string CurrentAccountKey { get; set; } = "";

        /// <summary>点主窗口「关闭」按钮时的行为。</summary>
        /// <remarks>
        /// 用户要求：「第一次时会询问用户，然后可以选择最小化托盘
        /// 或者是直接关闭程序，并且在这个弹窗的右下角可以勾选此后不再提示，在设置中可以修改」。
        /// ⚠️ 默认值必须是 0 = <see cref="CloseAction.Ask"/>：
        ///    XmlSerializer 反序列化**不会执行字段初始化器**，老配置文件里没有这个节点时
        ///    属性会保持 default(T) = 0 —— 正好就是"第一次要问"。
        /// </remarks>
        public CloseAction OnCloseButton { get; set; } = CloseAction.Ask;

        /// <summary>小窗左上角坐标。⚠️ 必须配 用： XmlSerializer 反序列化不跑字段初始化器，老配置里缺这个节点时值是 0 （而不是 NaN），光看 0 分不清"没摆过"还是"就摆在 (0,0)"。</summary>
        public double MiniLeft { get; set; }
        public double MiniTop { get; set; }

        /// <summary>小窗是否已经摆过位置（false = 首次打开，贴屏幕右下角）。</summary>
        public bool MiniPosSet { get; set; }

        /// <summary>复制到剪贴板的网盘分享链接是否**自动解析**（夸克/UC/阿里/迅雷）。</summary>
        public bool ClipboardAutoParse { get; set; } = true;

        /// <summary>是否已经落过盘。 🚨 XmlSerializer 反序列化**不执行字段初始化器**： 老配置文件里没有 ClipboardAutoParse 节点时，属性会保持 default(bool) = false —— 也就…</summary>
        public bool ClipboardAutoParseSet { get; set; }

        /// <summary>播放窗口记住的音量（0~100）。</summary>
        public int PlayerVolume { get; set; } = 80;

        /// <summary>播放音量是否已经落过盘。</summary>
        public bool PlayerVolumeSet { get; set; }

        /// <summary>外观主题（2026-10-04 新增）。</summary>
        public AppTheme Theme { get; set; } = AppTheme.System;

        // ---- 检查更新（2026-10-11） ----

        /// <summary>上次尝试检查更新的时刻（成功或失败都记录，本地时间）。</summary>
        public long UpdateLastCheckTicks { get; set; }

        /// <summary>上次查到的最新版本号（"4.4.5"）。</summary>
        public string UpdateLatestVersion { get; set; }

        /// <summary>用户点过「忽略此版本」的版本号。</summary>
        public string UpdateIgnoredVersion { get; set; }

        /// <summary>🚨 2026-11-07：上次「阿里自动续期失败」的时刻（UTC Ticks），0 = 从未失败。</summary>
        public long AliyunRenewFailedTicks { get; set; }

        /// <summary>🚨 2026-11-14：上次「迅雷自动续期失败」的时刻（UTC Ticks），0 = 从未失败。</summary>
        public long XunleiRenewFailedTicks { get; set; }

        /// <summary>2026-12-22：用户勾过「此后不再提示」的网盘（PanKind 枚举名，旧版按网盘记）。</summary>
        public List<string> ThreadRiskWarnSkipped { get; set; } = new List<string>();

        /// <summary>2027-01-01：勾过一次「此后不再提示」后，八家网盘统一不再弹线程风险提示。</summary>
        public bool ThreadRiskWarnSkippedAll { get; set; }
    }

    /// <summary>主窗口「关闭」按钮的行为。</summary>
    public enum CloseAction
    {
        /// <summary>弹一次询问框（默认）。用户勾了「此后不再提示」后会被改成下面两个之一。</summary>
        Ask = 0,
        /// <summary>隐藏到托盘，下载继续跑。</summary>
        MinimizeToTray = 1,
        /// <summary>直接退出程序。</summary>
        Exit = 2,
    }

    public static class SettingsStore
    {
        private static readonly XmlSerializer Ser = new XmlSerializer(typeof(AppSettings));

        /// <summary>配置文件读写的互斥锁。 🚨 Save 走的是"写 .tmp → 删原文件 → File.Move"， 而临时文件名是固定的（FilePath + ".tmp"）。</summary>
        private static readonly object IoLock = new object();

        private static string _filePath;
        private static bool _loaded;

        /// <summary>配置文件路径：优先 exe 同目录（绿色便携，数据随 U 盘走）； 同目录不可写（装在 Program Files、"受控文件夹访问" 拦截等）时 回退到 %LOCALAPPDATA%\鸽子下载\，保证任何情况下都能存…</summary>
        public static string FilePath
        {
            get
            {
                if (_loaded && !string.IsNullOrEmpty(_filePath))
                    return _filePath;

                _filePath = ResolveFilePath();
                _loaded = true;
                return _filePath;
            }
        }

        private static string ResolveFilePath()
        {
            string portable = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GeZi.config.xml");

            // exe 同目录有配置→无条件沿用（免设置搬家）
            try
            {
                if (File.Exists(portable))
                    return portable;
            }
            catch
            {
                // 探测失败→IsWritable 判据，仍选可写路径
            }

            // 真落文件确认可写
            if (Util.IsWritable(AppDomain.CurrentDomain.BaseDirectory))
                return portable;

            string fallbackDir = Util.GetLocalAppDataDir();
            try
            {
                Directory.CreateDirectory(fallbackDir);
            }
            catch
            {
                // 建目录失败仍返路径，Save 记 LastError
            }
            return Path.Combine(fallbackDir, "GeZi.config.xml");
        }

        /// <summary>上一次 Load/Save 是否踩到了异常（供 UI 提示用户设置未能持久化）。</summary>
        public static string LastError { get; private set; }

        /// <summary>读配置。加锁 —— 与 共用同一个 .tmp 路径，不能并发。</summary>
        public static AppSettings Load()
        {
            lock (IoLock) { return LoadCore(); }
        }

        private static AppSettings LoadCore()
        {
            LastError = null;
            var s = new AppSettings();
            try
            {
                if (File.Exists(FilePath))
                {
                    using (var fs = File.OpenRead(FilePath))
                    {
                        var loaded = Ser.Deserialize(fs) as AppSettings;
                        if (loaded != null)
                            s = loaded;
                    }
                }
                // 2026-12-05：不再跨位置互认。原便携目录无配置读 %LOCALAPPDATA%\鸽子下载\GeZi.config.xml，解压新夹继承旧设置；今无便携配置＝首启默认（下载目录＝系统「下载」\鸽子下载），带旧设置须复制旧配置到新目录。
                // exe 目录不可写时 FilePath 即 %LOCALAPPDATA% 那份。
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                // 2026-12-05：LastError 全网无人读，只记＝静默；读失败须并落 Detail，否则求助日志见不到「配置读不出来」。
                GeZi.FileLog.Write(GeZi.Core.Support.LogLevel.Detail,
                    "[state] 配置文件读失败: " + ex.GetType().Name + " " + ex.Message);
                // 2026-10-28：读失败须先挪坏文件为 .broken-时间戳再降级默认，原件可救 Cookie。
                // 原行为只记 LastError 即换新 AppSettings，下次 Save 默认值整份覆盖：设置全丢、9 凭证空、无 .bak 不可恢复。
                TryQuarantineBrokenConfig();
            }

            // 旧版明文 Cookie：解出原样用，下次 Save 加密
            s.Cookie = SecretProtector.Unprotect(s.Cookie);
            // 多网盘凭证同处理：能登账号者不明文落盘
            s.UcCookie = SecretProtector.Unprotect(s.UcCookie);
            s.AliyunRefreshToken = SecretProtector.Unprotect(s.AliyunRefreshToken);
            s.AliyunAccessToken = SecretProtector.Unprotect(s.AliyunAccessToken);
            s.XunleiPanToken = SecretProtector.Unprotect(s.XunleiPanToken);
            s.XunleiCaptchaToken = SecretProtector.Unprotect(s.XunleiCaptchaToken);
            s.XunleiRefreshToken = SecretProtector.Unprotect(s.XunleiRefreshToken);
            // refresh_token 同为长期凭证，同样加密
            s.XunleiWebRefreshToken = SecretProtector.Unprotect(s.XunleiWebRefreshToken);
            // 阿里设备私钥＝本机身份，可签设备会话，加密
            s.AliyunDevicePrivateKey = SecretProtector.Unprotect(s.AliyunDevicePrivateKey);
            // 2026-12-20 八家扩展凭证同处理
            s.C139Cookie = SecretProtector.Unprotect(s.C139Cookie);
            s.Pan115Cookie = SecretProtector.Unprotect(s.Pan115Cookie);
            s.TianyiCookie = SecretProtector.Unprotect(s.TianyiCookie);
            s.PikPakRefreshToken = SecretProtector.Unprotect(s.PikPakRefreshToken);
            // 并发上限同 MaxRealConcurrency；旧配置 512/8192 越界夹到范围。
            // 2026-11-07：降为「per-pan 未配置时回落基准」，非当前并发（全局下拉已删）；夹取保留，ThreadsFor 读它。
            if (s.Threads <= 0) s.Threads = 256;   // 与上面 Threads 的默认值保持一致
            if (s.Threads > GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency)
                s.Threads = GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency;
            // 机械盘上限：老配置无字段=0，须补默认，否则 0 连接下不动。
            if (s.HddMaxConcurrency <= 0) s.HddMaxConcurrency = 32;
            if (s.HddMaxConcurrency > GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency)
                s.HddMaxConcurrency = GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency;
            // 链接池默认关：老配置 AltLinks 旧默认 3→按 1。
            if (!s.LinkPoolConfigured) s.AltLinks = 1;
            if (s.AltLinks < 1) s.AltLinks = 1;
            if (s.AltLinks > 5) s.AltLinks = 5;
            if (s.H2MaxConnections <= 0) s.H2MaxConnections = 48;
            if (s.H2MaxConnections > 128) s.H2MaxConnections = 128;
            if (s.H2MaxConnections < 2) s.H2MaxConnections = 2;
            if (s.ConcurrentTasks <= 0) s.ConcurrentTasks = 3;
            // 2026-12-28：内存写缓冲只允许 0/64/128/256/512；非法值归 0（自动），避免界面显示 Auto 实际仍用非法值。
            if (s.MemoryBufferMb != 0 && s.MemoryBufferMb != 64 && s.MemoryBufferMb != 128
                && s.MemoryBufferMb != 256 && s.MemoryBufferMb != 512)
                s.MemoryBufferMb = 0;
            // 老配置无 ClipboardAutoParseSet→默认「开」，免 false 静默关功能（见属性注释）。
            if (!s.ClipboardAutoParseSet) s.ClipboardAutoParse = true;
            // 2026-12-31：协议选择只允许 0/1/2，非法值归自动。
            s.ProtocolQuark = PanProtocolPolicy.Normalize(s.ProtocolQuark);
            s.ProtocolUc = PanProtocolPolicy.Normalize(s.ProtocolUc);
            s.ProtocolAliyun = PanProtocolPolicy.Normalize(s.ProtocolAliyun);
            s.ProtocolXunlei = PanProtocolPolicy.Normalize(s.ProtocolXunlei);
            s.ProtocolC139 = PanProtocolPolicy.Normalize(s.ProtocolC139);
            s.ProtocolPan115 = PanProtocolPolicy.Normalize(s.ProtocolPan115);
            s.ProtocolTianyi = PanProtocolPolicy.Normalize(s.ProtocolTianyi);
            s.ProtocolPikPak = PanProtocolPolicy.Normalize(s.ProtocolPikPak);
            // 2026-12-23：迅雷旧默认 16 迁移到 8（16 路实测部分分片 503）。
            // 只在首次迁移时改：用户之后在设置里手动选 16 会写 ConfigVersion=1，不再被改回。
            if (s.ConfigVersion < 1)
            {
                if (s.ThreadsXunlei == 16) s.ThreadsXunlei = 8;
                s.ConfigVersion = 1;
            }
            return s;
        }

        /// <summary>把读不动的配置文件改名留档（GeZi.config.xml.broken-yyyyMMddHHmmss）。</summary>
        private static void TryQuarantineBrokenConfig()
        {
            try
            {
                if (!File.Exists(FilePath))
                    return;
                string dest = FilePath + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                // 同秒重复失败加序号，不覆盖留档
                int n = 1;
                while (File.Exists(dest))
                {
                    dest = FilePath + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss") + "-" + n;
                    n++;
                }
                File.Move(FilePath, dest);
                LastError = (LastError ?? "") + "；原配置已留档为 " + Path.GetFileName(dest);
            }
            catch
            {
                // 挪不动则罢，LastError 有原始异常
            }
        }

        /// <summary>写配置。加锁 —— 见 的说明（并发写会丢设置）。</summary>
        public static void Save(AppSettings s)
        {
            lock (IoLock) { SaveCore(s); }
        }

        private static void SaveCore(AppSettings s)
        {
            LastError = null;
            if (s == null)
                return;

            // 2026-12-05 Step 6：落盘用副本。旧法「改 s 的 9 凭证→序列化→finally 还原」两坑：
            AppSettings onDisk = CloneForSave(s);
            onDisk.Cookie = SecretProtector.Protect(s.Cookie);
            onDisk.UcCookie = SecretProtector.Protect(s.UcCookie);
            onDisk.AliyunRefreshToken = SecretProtector.Protect(s.AliyunRefreshToken);
            onDisk.AliyunAccessToken = SecretProtector.Protect(s.AliyunAccessToken);
            onDisk.XunleiPanToken = SecretProtector.Protect(s.XunleiPanToken);
            onDisk.XunleiCaptchaToken = SecretProtector.Protect(s.XunleiCaptchaToken);
            onDisk.XunleiRefreshToken = SecretProtector.Protect(s.XunleiRefreshToken);
            onDisk.XunleiWebRefreshToken = SecretProtector.Protect(s.XunleiWebRefreshToken);
            onDisk.AliyunDevicePrivateKey = SecretProtector.Protect(s.AliyunDevicePrivateKey);
            // 2026-12-20 八家扩展凭证同处理（设备 id 非秘密不加密）
            onDisk.C139Cookie = SecretProtector.Protect(s.C139Cookie);
            onDisk.Pan115Cookie = SecretProtector.Protect(s.Pan115Cookie);
            onDisk.TianyiCookie = SecretProtector.Protect(s.TianyiCookie);
            onDisk.PikPakRefreshToken = SecretProtector.Protect(s.PikPakRefreshToken);
            // 落过盘即置位：Load 区分「用户主动关」与「老配置无节点」（见 ClipboardAutoParseSet）；只置副本。
            onDisk.ClipboardAutoParseSet = true;

            string tmpPath = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                // 先临时文件再原子替换：免断电留半截 XML，致 Load 抛异常、设置全丢。
                using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    Ser.Serialize(fs, onDisk);
                    fs.Flush(true);
                }

                // 一次 Replace 取代先删后移：免断电丢旧配置。
                if (File.Exists(FilePath))
                    File.Replace(tmpPath, FilePath, null);
                else
                    File.Move(tmpPath, FilePath);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                // 2026-12-05：保存失败原只写 LastError（无人读），用户见「已保存」重开全丢；须落 Detail，写盘/权限/磁盘满可查。
                GeZi.FileLog.Write(GeZi.Core.Support.LogLevel.Detail,
                    "[state] 设置保存失败: " + ex.GetType().Name + " " + ex.Message
                    + " path=" + FilePath);
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { /* 清理写失败留下的临时文件；原配置未被替换，失败原因已记进 Detail 日志 */ }
            }
        }

        /// <summary>复制一份用于落盘的对象（XmlSerializer 往返，等同于逐字段深拷贝）。</summary>
        private static AppSettings CloneForSave(AppSettings s)
        {
            using (var ms = new MemoryStream())
            {
                Ser.Serialize(ms, s);
                ms.Position = 0;
                return (AppSettings)Ser.Deserialize(ms);
            }
        }
    }
}
