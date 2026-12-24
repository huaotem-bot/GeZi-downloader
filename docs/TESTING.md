# 测试与质量门禁

自测用控制台断言宿主，默认使用本地数据和回环服务。完整构建需要还原 WebView2 NuGet 包。

## 一条命令跑完

```bash
dotnet build GeZi.slnx -c Release -t:Rebuild
dotnet run --project tests/GeZi.SelfTest/GeZi.SelfTest.csproj -c Release
```

- 退出码 `0` = 全部通过；`1` = 有失败（失败行以 `FAIL ` 前缀输出，便于 grep）。
- 输出末尾固定一行 `SELFTEST_OK` 或 `SELFTEST_FAILED count=N`。

## 当前覆盖范围

| 用例组 | 覆盖内容 | 为什么值得测 |
|---|---|---|
| `alloc.*` | `ThreadAllocator.Allocate` 的单文件上限、等大平分、下限保护、越界回填 | 连接预算是「256 路甜点」的核心，改一行就影响所有人 |
| `path.*` | 非法字符、Windows 保留名（`CON`/`NUL`/`COM1`…）、下载前预检 | 网盘文件名千奇百怪，落盘失败往往发生在几十分钟之后 |
| `lease.*` | 租约心跳、过期判定、旧格式兼容、释放 | 清扫器误删断点是「暂停 7 天后全没了」的元凶 |
| `secret.*` | DPAPI 加解密、旧明文兼容、幂等、字段级接口 | 登录态与取链凭证不能落明文 |
| `pending.*` | `*.gezi-deleting` 残留清理 | 取消下载时删不掉的文件必须能被下次启动收尾 |
| `scheduler.budget` | 全局连接预算上限与占用计数 | 多批次重叠时不能超开 |
| `diag.*` | 诊断包 zip 结构、设置摘要写入、不含机密 | 反馈问题时用户只需要点一个按钮 |
| `pan.*`（45 项） | 四网盘链接识别（含域名伪装拒绝、`pwd1234` 陷阱、子目录 fid）、能力声明、实例创建、未登录判定、迅雷缺验证码提示、夸克适配器、**夸克/UC 凭证不混用** | 新增网盘里唯一能「离线证明正确」的部分，必须扎实 |
| `map.*`（8 项） | `PanFileEntry` ↔ `QuarkFileEntry` 字段搬运、目录标记、令牌往返、null 容错 | 多网盘与现有 UI 之间唯一的接缝，错一个字段就表现为"文件夹点不进去" |
| `uc.*` / `ali.*` / `xl.*`（31 项） | **契约测试**：本地 mock 服务器扮演后端，验证请求路径、CSRF 头、share-token 头、captcha 头、`device_id`、请求体字段，以及响应解析成 `DownloadLink` 是否正确 | 不需要账号就能确定性地证明协议实现没写错 |
| P0 下载引擎 | 暂停中断在途读、恢复时的已写入范围、尾部请求竞速、内存压力保护、Fusion 下载入口的回环测试 | 验证共用下载路径的暂停、写入与收尾行为 |

### 契约测试是怎么做的

`MockHttpServer.cs` 用 `TcpListener` 起一个极简 HTTP/1.1 服务器
（**不用** `HttpListener` —— 它需要 URL ACL，非管理员注册不了，CI 里会挂）。
三个客户端都支持把 base URL 指向它，于是：

```csharp
using (var uc = new UcDriveClient("__puus=fake", server.BaseUrl))
{
    var files = uc.ListShareAsync(shareRef, null).GetAwaiter().GetResult();
    // 然后断言 server.Requests 里每个请求的路径/头/体
}
```

这套测试已经抓出过一个真 bug（UC 的 CSRF token 取法太脆弱，见 MULTI-PAN.md）。

## 真实账号探针（`pan-probe`）

自测不访问网盘。夸克用客户端验证分享解析、列表和取链，以下探针用于 UC、阿里云盘和迅雷。

```bash
GeZi.SelfTest.exe pan-probe uc     "<分享链接>" "<__puus 的值>"
GeZi.SelfTest.exe pan-probe aliyun "<分享链接>" "<refresh_token>"
GeZi.SelfTest.exe pan-probe xunlei "<分享链接>" "<pan_token>" "<x-captcha-token>"
```

退出码：`0` 成功 / `2` 参数错误 / `3` 识别或登录失败 / `4` 列目录失败 / `5` 取直链失败。
成功时末尾打印 `PROBE_OK`。分享输出前请删除凭据、链接片段和其他账号信息。

详见 [MULTI-PAN.md](MULTI-PAN.md)（含凭证从哪拿、以及各项的验证状态）。

## 本地环境注意事项

- 自测需要**可写的临时目录**：优先 `%TEMP%`，不可写时自动回退到当前工作目录。
- 受限沙箱里 `%LOCALAPPDATA%\GeZi` 可能不可写，此时 `SecretProtector` 会回退到内置熵
  （`secret.*` 用例仍会通过，只是不生成独立密钥文件）。
- 涉及真实网络与 CDN 的用例（吞吐、直链刷新、合并、各网盘取链）**不在自测里** —— 它们依赖账号与
  线上策略，适合放在手工回归清单与 `pan-probe` 中执行。

## 发版前回归顺序

1. 夸克大文件完成后核对已知哈希；接口未提供哈希时，通过受控源或另一可信来源核对内容。
2. 暂停、关闭程序、重启后续传，检查可恢复范围和最终内容，再做多任务批量下载。
3. 用同一夸克样本比较竞速策略启用和关闭时的有效吞吐、尾部耗时、整批完成时间、重复字节和本机响应。
4. 诊断包检查任务摘要与 summary.json，并确认不含 URL、Cookie 或目标路径。
5. 夸克分享解析、列表和取链回归。只有发布四网盘合集或改动对应适配器时，再按需测 UC、阿里云盘和迅雷。

当前自测入口注册了 59 个命名测试组。P0 验收记录为 664 条断言通过、0 条失败。[P0 状态](P0-STATUS.md)

## CI

`.github/workflows/build.yml` 在 windows-latest 上执行：

1. 还原依赖后执行 Release 重建，并将编译警告视为错误。
2. `dotnet run --project tests/GeZi.SelfTest/...`
3. `python tools/package_release.py --from-build --out artifacts`（产物随 workflow 上传）

本地 P0 验收有 5 个编译警告。候选包的 CI 结果、构建和产物记录见发布清单。[发布清单](RELEASE-CHECKLIST.md)
