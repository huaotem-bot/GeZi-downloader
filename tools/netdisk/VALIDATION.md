# 2026-12-16 公开分享验收

目录检查只读；授权后的夸克验证将一个 1065 字节公开文本读入内存，没有落盘、运行、转存或删除样例文件，没有发送 QQ 消息。

| 能力 | 夸克 | UC | 阿里 | 迅雷 |
|---|---|---|---|---|
| 公开样例根目录 | 1 个文件夹 | 修复后 1 个文件夹 | 1 个文件夹 | 未成功；需继续辨别 HTTP 错误 |
| 子目录 | 7 个文件 | 修复后 1 个文件 | 2 个文件 | 未验证 |
| 无账号取链 | 实际请求返回需登录/验证 | 未验证 | 未验证 | 未验证 |
| 真实账号取链 | 已通过，实际内容 1065 字节 | 未验证 | 未验证 | 未验证 |
| 登录支持 | 官方扫码、确认、账号只读验证及加密存储通过 | 本适配无扫码入口 | 本适配无扫码入口 | 本适配无扫码入口 |

| 编号 | 现象 | 位置 | 根因 | 影响 | 严重度 | 修复 |
|---|---|---|---|---|---|---|
| 1 | UC 有效分享报清单缺失 | `core.py:list_directory` | v2 真实响应位于 `data.detail_info.list`、`metadata.detail_meta._total`，不是夸克的平铺结构 | UC 分享无法读取 | 高 | 独立解包 UC 层级，修改契约测试并实际核对根目录及子目录 |

公开来源：
- 夸克：[Python 潮流周刊作者文章](https://github.com/chinesehuazhou/python-weekly/blob/main/docs/2025-04-20-iweekly.md)，分享 `https://pan.quark.cn/s/8d2c3101def8`
- UC：[MatAnyone 打包作者仓库](https://github.com/aidayang/MatAnyone-OneClick)，分享 `https://drive.uc.cn/s/cbfb3132091d4?public=1`
- 阿里：[煮豆黑体介绍及下载](https://www.landian.news/download/92712.html)，分享 `https://www.aliyundrive.com/s/mfxP39cvm8U`
- 迅雷：[FxSound 发布介绍](https://www.mefcl.com/fxsound.html)，分享 `https://pan.xunlei.com/s/VO4-8H5bSgZrdGdKnnfUyu9eA1?pwd=kwje`

夸克样例：`Python猫资源分享总目录.txt`，列目录大小 1065 字节，实际 HTTPS 返回 200、1065 字节，
能解码为 UTF-8 并含 Python 文本，不是 HTML 错误页。签名链接和账号信息不入库。
`verify_quark.py` 使用 systemd 注入凭据，未手工解密或输出登录态。
其余三家不随夸克验证成功自动标记可用；Windows 桌面构建未执行，桌面代码未修改。
