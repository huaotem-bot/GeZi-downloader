// GeZi —— 多网盘下载器 (Multi-cloud downloader)

using System;
using System.Collections.Generic;
using GeZi.Core.Api;
using GeZi.Core.Support;

namespace GeZi.Providers.C139
{
    /// <summary>139 的判据与字段映射（纯函数，自检覆盖）。</summary>
    public static class C139Rules
    {
        // 登录失效业务码集合（wenxi）。04000005 刻意不在内：YunX 实测为缺渠道头，不是失效。
        private static readonly HashSet<string> ExpiredCodes = new HashSet<string>(StringComparer.Ordinal)
        {
            "401", "403", "1809111401", "200000401", "200000413", "1909011501",
            "200050432", "1010010002", "200000415", "01000003", "01000002", "04510001",
        };

        public static bool IsSuccess(string code)
        {
            return code == "0" || code == "0000" || code == "200";
        }

        /// <summary>转存根目录固定叫 GeZi（用户要求，与迅雷/阿里根目录一致）。</summary>
        public const string TempRootFolderName = "GeZi";

        /// <summary>分享列表根目录口径：界面传 "0" 时 139 要的是 "root"。</summary>
        public static string NormalizeShareParentId(string parentFid)
        {
            return string.IsNullOrEmpty(parentFid) || parentFid == "0" ? "root" : parentFid;
        }

        public static bool IsLoginExpiredCode(string code)
        {
            return code != null && ExpiredCodes.Contains(code);
        }

        /// <summary>分享提取码错/缺（可用 getOutLinkGeneral 回吐的 passwd 自动补）。</summary>
        public static bool IsPasscodeError(string code)
        {
            return code == "9188";
        }

        /// <summary>请求构造错误（缺 hcy-cool-flag/设备头/排序分页字段），不是风控也不是失效。</summary>
        public static bool IsConstructError(string code)
        {
            return code == "9530";
        }

        /// <summary>翻页游标终止：真 null、空串、以及字符串 "null" 陷阱。</summary>
        public static bool CursorEnded(string next)
        {
            return string.IsNullOrEmpty(next)
                || string.Equals(next, "null", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>个人云异步任务完成判据（宽判：状态字或进度满）。</summary>
        public static bool TaskFinished(string status, long progress)
        {
            if (progress >= 100)
                return true;
            if (status == null)
                return false;
            string s = status.ToLowerInvariant();
            return s == "success" || s == "succeed" || s == "completed" || s == "done" || s == "2";
        }

        public static bool TaskFailed(string status)
        {
            if (status == null)
                return false;
            string s = status.ToLowerInvariant();
            return s == "failed" || s == "error" || s == "cancelled" || s == "3" || s == "4";
        }

        /// <summary>转存任务完成：status==2 且进度满（与个人任务判据不同）。</summary>
        public static bool TransferFinished(string status, long progress)
        {
            return status == "2" && progress >= 100;
        }

        public static bool TransferFailed(string status)
        {
            return status == "3" || status == "4" || status == "5";
        }

        /// <summary>分享列目录：caLst（文件夹）+ coLst（文件，coType==2/isdir 也是文件夹）必须合并。</summary>
        public static List<PanFileEntry> MergeShareEntries(object caLst, object coLst)
        {
            var list = new List<PanFileEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (object o in PanJson.AsArray(caLst) ?? new object[0])
            {
                string id = PanJson.AsString(PanJson.Get(o, "caID"));
                if (string.IsNullOrEmpty(id) || !seen.Add(id))
                    continue;
                list.Add(new PanFileEntry
                {
                    Fid = id,
                    Name = PanJson.AsString(PanJson.Get(o, "caName")) ?? "",
                    Size = 0,
                    IsDir = true,
                    Token = id,
                    ModifiedAtUtc = PanTime.FromText(PanJson.Get(o, "udTime")),
                });
            }
            foreach (object o in PanJson.AsArray(coLst) ?? new object[0])
            {
                string id = PanJson.AsString(PanJson.Get(o, "coID"));
                if (string.IsNullOrEmpty(id) || !seen.Add(id))
                    continue;
                bool dir = PanJson.AsBool(PanJson.Get(o, "isdir"))
                           || PanJson.AsInt(PanJson.Get(o, "coType")) == 2;
                list.Add(new PanFileEntry
                {
                    Fid = id,
                    Name = PanJson.AsString(PanJson.Get(o, "coName")) ?? "",
                    Size = PanJson.AsLong(PanJson.Get(o, "coSize")),
                    IsDir = dir,
                    Token = id,
                    ModifiedAtUtc = PanTime.FromText(PanJson.Get(o, "udTime")),
                });
            }
            return list;
        }

        /// <summary>个人云条目映射（type=folder 或 isFolder 布尔）。</summary>
        public static PanFileEntry MapOwnEntry(object item)
        {
            bool dir = string.Equals(PanJson.AsString(PanJson.Get(item, "type")), "folder",
                           StringComparison.OrdinalIgnoreCase)
                       || PanJson.AsBool(PanJson.Get(item, "isFolder"));
            string id = PanJson.AsString(PanJson.Get(item, "fileId")) ?? "";
            return new PanFileEntry
            {
                Fid = id,
                Name = PanJson.AsString(PanJson.Get(item, "name")) ?? "",
                Size = PanJson.AsLong(PanJson.Get(item, "size")),
                IsDir = dir,
                Token = id,
                ModifiedAtUtc = PanTime.FromText(PanJson.Get(item, "updatedAt")),
            };
        }
    }
}