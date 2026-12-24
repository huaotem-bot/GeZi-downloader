# GeZi 当前待办｜夸克优先

更新于 2026-12-24。以 [fork 的 P0 提交 4587ae1](https://github.com/IMSX3D/GeZi-downloader/commit/4587ae1f7a79617c146f5edb7979d27253c21195) 为准。

GeZi 的首个公开版是 Windows 夸克下载器。当前优先做好夸克这条主线，把大文件完整下到本地，让暂停、退出后可以接着下，并缩短整批文件的完成时间。健康时保留已有速度，性能验收看整批耗时、重复传输和电脑响应。共用引擎按对夸克的影响排期。迅雷、UC、阿里云盘的专项放进维护队列。[首个公开版](https://github.com/huaotem-bot/GeZi-downloader/releases/tag/v2.0.0)

## 已完成与待验证

- GZ-001～006 已实现并本地部署。诊断摘要、慢尾竞速、重试预算、暂停断开在途请求、续传与退出收尾、内存背压已有实现。第 11 轮自测记录为 664 PASS / 0 FAIL，完整 WPF Release 构建 0 错误、5 个既有警告。已有真实引擎入口的回环集成测试。[P0 状态](P0-STATUS.md) · [实施报告](P0-IMPLEMENTATION-REPORT.md)
- 源码已同步到 [fork 的 main](https://github.com/IMSX3D/GeZi-downloader/tree/4587ae1f7a79617c146f5edb7979d27253c21195)。已查到的成功 Actions 对应 `a29952d`，`4587ae1` 尚无运行或检查记录。fork 的 v2.4.5 发布标签仍在 P0 前的 `fce2718`。[Actions](https://github.com/IMSX3D/GeZi-downloader/actions/runs/43698473452) · [下载页](https://github.com/IMSX3D/GeZi-downloader/releases/tag/v2.4.5)
- 夸克实际网络下的提速、用真实旧断点续完的哈希，以及断电持久性仍待验证。旧 v1 断点缺少 `durable 1` 标记时会保守回退重下，任务和源指纹仍保留。

## 1. 夸克完整交付与候选包（GZ-012，下一项）

- 先用已知内容和哈希的隔离测试文件加定向用例。覆盖共用写入、暂停后退出重启、写入失败或排队未排空、收尾时目标打不开，以及旧断点的保守回退。无源哈希的用例也要从测试端校验最终内容，并断言未完成时仍能找到任务和可用断点。
- 当前续传快照取已确认写入的连续前缀，无哈希的最终覆盖检查仍看分片接收进度。预分配文件即使存在未写区间也能有预期长度。外层目标路径校验之前，引擎已有清断点的成功路径。这些是源码上的风险点，当前版尚未复现静默损坏。先用故障用例判断哪些路径需要修，收尾按确认写入与覆盖、验证目标、记录完成、清断点的顺序处理。失败提示要与实际保留的恢复信息一致。[覆盖与清理](../src/GeZi.DownloadEngine/Framework/DownloadService.cs) · [外层收尾](../src/GeZi.DownloadEngine/Fusion/FusionDownloader.cs)
- 确认进程退出和重启的保存边界。共享数据流目前调用普通 `Flush()`，快照文件用 `Flush(true)`。按相应场景检验两者的保存顺序和恢复结果。[共享写入](../src/GeZi.DownloadEngine/Framework/ConcurrentStream.cs) · [快照保存](../src/GeZi.DownloadEngine/Resume/FileResumeStore.cs)
- 用同一候选提交跑 Windows CI、构建、自测并验包，记录提交、Actions 链接和包 SHA-256。给改过的下载包独立版本或预发布标签。上游同名 v2.4.5 与 fork 的源码基线不同，读上游反馈时先核对 fork 路径。
- 共用回归样本可借用上游迅雷的 100% 后文件不可读和 UC 的预览响应用例。fork 的换链条件已经要求实际长度非负，迅雷报告中的 `actualLen=-1` 重下条件无需照搬。覆盖检查应分别用可信列表长度、响应长度、实际写入范围，有可信哈希时再校验内容。[#56](https://github.com/huaotem-bot/GeZi-downloader/issues/56) · [#44](https://github.com/huaotem-bot/GeZi-downloader/issues/44)

## 2. 夸克实网掉速与慢尾对照（GZ-001、GZ-002 的现场验证）

- 上游 #57 标题描述大文件开局高速，随后长期低于约 500 KB/s，调并发也没改善。此前本机看到的是最后只剩个位数连接，以约 19 KB/s 缓慢推进。把全程掉速、少数分片拖尾和本地写盘排队分别归类，现有样本还不足以确认服务端限流。[#57](https://github.com/huaotem-bot/GeZi-downloader/issues/57)
- 给现有竞速加可回退的对照开关。用同一受控夸克样本交替开启和关闭，记录任务有效吞吐、活跃连接、重试、首字节延迟、待写量及刷盘等待。优先比较末段耗时、整批耗时、重复流量和电脑响应，保留失败样本。诊断记录省略直链和凭据。
- 现有策略先关慢流，再向同一 URL 发多个 Range 请求。如果数据表明是一两条坏连接拖尾，再试保留原流并延迟加一个候补，持久写入由唯一一条路径提交。只有测得稳定净收益才提高实验优先级。[当前竞速入口](../src/GeZi.DownloadEngine/Framework/ChunkDownloader.cs)

## 3. 夸克批量任务的恢复与去重

- 现有入队路径会去重活动任务。已完成文件仍可能经 `UniquePath` 生成副本。区分有可靠完成证据、能接着下和未知同名三种情况。复用前核对源身份和本地目标，只有同名或同大小时交给用户选择。已有匹配断点时支持继续原任务。[#59](https://github.com/huaotem-bot/GeZi-downloader/issues/59)
- 复用 `TaskGroupId` 做「只重试这组失败项」。把 GZ-010、011、013、015 合成一个恢复体验待办，统一待续、暂停、失败、已完成及各处提示。恢复入口显示可保留的进度，以及接下来会续传还是重下。取消「默认勾选恢复」的独立需求，自动继续留给明确开启的偏好。[#49](https://github.com/huaotem-bot/GeZi-downloader/issues/49)

## 有数据再排期

| 项目 | 重排决定 |
|---|---|
| GZ-007 弹性连接与新一轮慢尾算法 | 等夸克样本显示现有分配是瓶颈。更细切片、新链竞速、扩充候补和逐连接图撤出当前计划。 |
| GZ-008 断点 I/O | 先验证保存正确性。有实际写盘干扰再考虑合并或跳过无变化快照，并测量恢复回退量。 |
| GZ-009 日志 | 重试分类已有。保留同步追加的开销复核，只在现场证据指向文件日志时改造。 |
| GZ-014 设置生效范围 | 移出近期排期。出现设置操作影响活跃下载的复现时再排。 |
| GZ-016 状态与文档 | 本次对齐旧状态。以后改动涉及的档位或测试说明随对应改动更新。 |
| 资源自适应 | 保留已做的内存和写队列护栏。有慢盘或 UI 卡顿数据时再评估磁盘档位和长时压测。 |
| 其他网盘和跨平台 | 迅雷临时转存清理、UC 登录、新网盘与跨平台暂缓。涉及共用数据正确性或公开发布的凭证隔离问题按影响处理。[#63](https://github.com/huaotem-bot/GeZi-downloader/issues/63) · [#65](https://github.com/huaotem-bot/GeZi-downloader/issues/65) · [#58](https://github.com/huaotem-bot/GeZi-downloader/issues/58) |

[旧版基线复核与原排期](https://github.com/IMSX3D/GeZi-downloader/blob/4587ae1f7a79617c146f5edb7979d27253c21195/docs/GEZI-OPTIMIZATION-BACKLOG.md)保留在 Git 历史中。
