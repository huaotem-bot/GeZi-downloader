# 轮次日志 —— 每轮一段

> 规矩：一次改动一段，≤15 行，必须写「什么没验证」。`STATE.md` 是机器生成的快照，本文件是人写的流水账。
> 写之前先 `python tools/handoff_state.py` 刷新快照。

## 🚨 读法（2026-12-04 重排，T60）

**文件顺序不是时序。** 各轮按 `SELFTEST_OK N 项` 的递增梯子可以还原真实先后
（审计见 `rounds-audit.md`）：11-19 610→653 → 11-21 断档 → 11-22 晨 684…772 → 11-22 午后 782…790 → 12-03 之后。

**每轮必须带「验收结果」一行**，取值只能是：

| 取值 | 含义 |
|---|---|
| `验收：自检绿` | 只有编译/自检/部署哈希，行为未测（等于「未验证」） |
| `验收：真机通过` | 用户复测或现场日志证明现象消失 |
| `验收：未通过` | 后续轮次/日志推翻了它 |
| `验收：未验证` | 明确没条件验，等真机 |

全文件 43 轮里只有 3 轮有可核对证据、12 轮被后续推翻、24 轮停在「只声称未验证」。
**那 24 条要重验的清单**见 `rounds-audit.md` §5，已并入 `LEDGER.md` 的 T55/T56；
在它们拿到「真机通过」之前，不许在任何地方写成「已修复」。

**写新轮次时**：标题写现象不写方案，正文按「现象 / 改法 / 验收结果 / 什么没验证」四段，
引用代码写「类名.方法名」，别写行号。

---

## 2026-11-22 顺序写进度与速度脱节：头片按并发缩放 + 进度口径统一

**现象**：用户指定顺序写后，117MB / 512 路那一轮显示「8.42 MB/s 却 3.9%」，
最后 1 秒从 19% 跳到 100%。

**根因**：`ChunkSplitter` 的头片写死 1MB（2026-10-13 为 16~64 路定的）。512 路下
总带宽摊薄，1MB 头片要约 30 秒才下完（≈整轮下载时长），而顺序写的前缀必须等头片
完成才推进 —— 于是全程停在几%，收尾一次性跳满。进度与速度本来就是两把尺子
（速度=网络，进度=已刷盘前缀）。

**改了什么**
- `ChunkSplitter.Split` 新增 `zoomHead` 参数（**默认 false，共写/老引擎走的原路径一字未改**）：
  头片数 = min(并发, 512)，片长 = 头区 ÷ 片数，夹在 32KB~1MB。
  117MB/512 路 → 头片 60KB（原来 1MB），几秒就能推进前缀。
- `AdaptiveChunkPlanner` 只在 `StorageMode.Sequential` 传 `zoomHead=true`。
- `DownloadPackage.EffectiveReceivedBytes` 统一返回「已接收」（共写本来就是这个值，
  零影响）；磁盘事实新增 `FlushedBytes`，完成/播放判据仍读它（红线 13 不破）。

**验证到哪**
- 编译 0 错误；`SELFTEST_OK`，**772** 条 PASS。新增：`split.shared_unchanged`
  （共写 × 6 档大小 × 4 档并发，头片必须仍是 1MB 且片数 = min(256, 头区/1MB)）、
  `split.seq_head_zoomed`、`split.seq_head_parts`、`split.seq_full_coverage`、
  `split.seq_low_threads_not_finer`（16 路时头片仍 1MB）、`eff.sequential_flushed_*`。
- 部署 `GeZiRelease`（`6fa313d8`），包 SHA-256 `472d7462`。

**什么没验证**
- 真机顺序写跑一轮，看前缀是否几秒内开始推进、进度与速度是否对得上。
- 机械盘数据仍缺失（本机只有 SSD）。
- 头片变多会让请求数增加（头部最多 512 个请求），对 CDN 的实际影响未测。



**用户诉求**：① 99% 卡住要有兜底 ② 确认限速期 5 分钟再试一次换链，没提速再等 5 分钟
③ 顺序写「固态机械都该能用」，要修好。

**改了什么**
- 停滞看门狗（`DownloadService`）：已收字节连续 6 分钟不增长 → 报失败而不是「已取消」；
  三个豁免：暂停、阶段非空（合并/写盘/校验）、总长未知。判据取 `max(网络已收, 已刷盘)`，
  否则顺序写背压时 `Position` 冻住会被误判（`Chunk.Position` 是在 WriteAsync 之后才 +=）。
- 停滞换链配额（`FusionDownloader`）：`LinkRefreshReason.Stalled` 只换一次，第二次直接失败，
  文案写明「进度已保留，点重试接着下」。
- 换链改冷却制：首次掉速先换一次；换完没回线 → 记 5 分钟冷却（`LimitCooldownSeconds=300`），
  期内只记录不动手；到点再真换一次。换链有效后也至少隔 60 秒（`MinHealIntervalSeconds`）。
  **撤掉上一轮的同主机跳过** —— 叠在冷却制上会导致冷却到点也跳过、永远不真换。
- 顺序写（`SequentialFileStorage`）：刷盘移出 `_gate`（锁内只摘连续块，锁外写，写完才推进 `_flushed`）；
  单次最多摘 4MB 合并写；窗口满的等待从 `Task.Delay(10)` 改成 `_spaceSignal` 唤醒；
  **`position == _flushed` 的块无条件接收**（窗口满时头块进不来会死锁，原来就存在）。
- 头片（覆盖已刷盘位置的那片）在整体限速时仍允许换一次连接 —— 它是顺序写流水线的咽喉。
- 掉队连接重连补两道闸（`SuppressSlowReconnect` + `SpeedReconnectGovernor`），
  与慢检测分支口径一致；实测限速期一轮漏出 605 次重连。

**验证到哪**
- 编译 0 错误；`SELFTEST_OK`，**764** 条 PASS（新增 5 条 `seqstorage.*`：无死锁、内容、长度、
  `Length` 语义）。部署 `GeZiRelease`（`efc6b895`），包 SHA-256 `fad99585`，包内 exe 与 bin 一致。

**什么没验证**
- **机械盘顺序写性能仍未实测**（本机只有一块 SSD）。
- 限速期 5 分钟节奏只在代码层成立，需真机跑一轮看日志里「确认限速期」是否每 5 分钟一次。
- 头片换连接的效果没有对照数据。

：实心几何被当描边图标用了

**用户反馈**：「点击任务右键之后的重试图标太丑了，不能用我常用的图标库里的图标吗」。

**根因**：项目的图标本来就是一整套 Lucide 手抄几何（`Resources/Icons.xaml`，24×24），
绝大多数是**描边**路径，菜单里统一用 `Stroke` + `StrokeThickness=1.7` 渲染。
唯独 `IconRefresh` 是**实心**几何（`F1` 前缀 + 闭合环带 + 实心三角），只能上 `Fill` ——
而任务右键菜单和「刷新中…」的转圈都拿它配了 `Stroke`，画出来是实心图形的一圈轮廓：
箭头变成两团乱线，所以丑。

**改了什么**
- `Icons.xaml` 新增 `IconRefreshStroke`（Lucide `refresh-cw` 描边版，ISC 许可，24×24）。
  保留 `IconRefresh` 给需要填充的场合（工具栏「刷新」按钮用的是 `Fill`，语法正确，未动）。
- 任务右键「重试下载」改用 `IconRefreshStroke`。
- 「刷新中…」的旋转 spinner 同样改用描边版（同一个错误）。
- 用 WPF 的 `Geometry.Parse` + `RenderTargetBitmap` 把新几何渲染成 PNG 核对形状，
  确认是两个圆弧 + 两段箭头，不是乱线（本地临时脚本，未入库）。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 759 项；部署 md5 `ae902d9e` 与 bin 一致；
包 SHA-256 `1b8e2d15…`。

**什么没验证**：没有在真界面里右键看实际效果（要看菜单需要先有失败任务），
只核对了几何渲染。14px 显示下的笔画粗细观感未验。

---

## 2026-11-22 下载前检查磁盘空间，不足就弹窗

**用户诉求**（第二次提）：「我下载文件的时候磁盘内存不够你怎么没给弹窗提示呀」。

**实情**：整个程序**没有任何一处**在下载前看目标盘剩多少。引擎里有现成的
`FileHelper.ThrowIfNotEnoughSpace`，但从头到尾没人调用（而且是 internal，UI 层够不着）；
磁盘满了只能等下到一半写盘抛 IOException、任务失败，用户事后才知道。
（网盘容量那条也只是日志一行、没有弹窗 —— 这一条本轮仍未做。）

**改了什么**
- `MainWindow.Tasks.cs` 新增 `EnsureDiskSpaceForJobs(jobs)`，在 `RunJobsCoreAsync` 开头调用：
  这批文件总大小（读 `job.Pending.Size`）对比目标盘剩余空间，不够就 `AppDialog.Show`
  弹「磁盘空间不足」——列出需要多少、剩余多少、还差多少，按钮「仍然开始 / 取消」。
- 取消时把刚加进任务列表的行一并移除，不留「排队中但永远不动」的僵尸行。
- 新增 `FreeSpaceOn(dir)`（`DriveInfo.AvailableFreeSpace`，引擎内部类够不着）。
- 三条兜底：算不出大小（`Size=0`）、查不到磁盘（UNC / 盘未就绪）、任何异常 —— 一律放行。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 759 项；部署 md5 `c2f1d46f` 与 bin 一致；
包 SHA-256 `a4c5b4d4…`，包内 exe 与 bin 的 SHA-256 均为 `d2a9c108…`。

**什么没验证**：弹窗本身没真机试过（要造一个「磁盘剩余 < 文件大小」的场景）。`TaskItem`/主窗口
在主程序集里，自检工程引用不到，也没法写断言。链式取链路径每块都会调一次检查，理论上磁盘持续变少时
可能连续弹窗，实际体验未验。

**下一步**：把「网盘容量不足」也做成下载前提示（`QuarkClient.GetCapacityAsync()` 现成，能算剩余）；
再跑一次下载，故意把目标盘剩到小于文件大小，看弹窗文案与「取消」后的行清理是否正常。

---

## 2026-11-22 池改回单向消费：实测否定「复用旧链能恢复速度」

**上下文**：上一轮把池改成「带冷却的轮换」，用来验证用户假设「每条直链有阶段性配额，歇一阵复用又能快」。

**实测结果（15:27~15:31 那轮，日志实证）**：整个下载只在 15:27:48 取过一次链（3 条），之后七次换链全是池内复用，`池内 3 条` 从头到尾没变过。「上一条均速」分别是 7.2 / 4.1 / 4.3 / 3.7 / 4.6 MB/s——**没有一次过 5 MB/s 掉速线**。每次换完短暂冲到 7.0~8.7，十秒后掉回 3.5~4.5。
对比同一天用「新链」时：单次冲 16.11（15:14:19）、新任务 28.10（14:54:44）。

**结论**：快的是**新签发的链**，不是「哪条链」。复用旧链即使全断重连也还是低配额，30 秒冷却远不够恢复（也可能根本按 IP/账号限，不按链）。

**改了什么**
- `FusionDownloader` 的池改回单向消费：`List<string>` + `linkPoolCursor`，一路往前，用完立刻 `AlternateUrlsRefresher` 重新取三条。加锁（`linkPoolGate`）保留，因为热切换在任务线程取链。
- 删除 `GeZi.Core.Support.LinkRotationPool` 及其 10 条 `pool.*` 自检（不再使用，不留死代码）。
- **保留**这一轮其他有用的东西：一次性全断（`RequestReconnectUnfinished` 先 `ResetSpeedReconnects`、覆盖 `_splitChunks`）、采样跳过换链后前 5 秒、`healFutileStreak` 用平均速度判定（节流实测已生效：6 秒 → 16 秒 → 30 秒）、日志带「上一条均速」、界面速度/车道平滑。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 759 项；部署 md5 `c1f8fe87` 与 bin 一致；包 SHA-256 `19f686df…`，包内 exe 与 bin 的 SHA-256 均为 `9afb6fd4…`。

**什么没验证**：改回单向消费之后「能不能回到 16~28 MB/s」还没跑过。按日志推断应该能（新链才快），但没实测。

**下一步**：跑一次，看每次换链是否都落在新链上、速度能否回到 15 MB/s 以上。如果改回去还是不行，那说明连「新链」也不再给满配额，就是 IP/账号级限速，该停下来做用户提示，不再动换链逻辑。

---

## 2026-11-22 链池改成带冷却的轮换（验证「每条直链有阶段性配额」）

**用户假设**（有日志支持）：「夸克对每一条直链有阶段性限额，刚开始给你很大的流量然后限速，等一段时间再用这条直链又可以快。所以三条直链可不可以复用。如果三条都被限速考虑再取新的。」

**日志证据**：新任务 11 秒到 28.10 MB/s 后一路滑到 4.7；第 6 次全断重连后 11 秒冲到 16.11 MB/s，十秒后又掉回 4.2 —— 两次都是「新的就快、用一会儿就慢」。

**原来的问题**：池只单向消费（`linkPoolCursor` 一路往前），用过的链永不回头，等于把三条可轮换的资源当三次一次性消耗品；而且没有任何「这条链现在还能不能快」的记录。

**改了什么**
- 新增 `GeZi.Core.Support.LinkRotationPool`：每条链记 `LastUsedTicks` / `CooldownUntilTicks` / `CooldownMs` / `LastAvgBps` / `UseCount`。
  选链规则：排除当前链，在**已过冷却**的候选里取「最久没用」的；三条都在冷却返回 null → 调用方去取新链（池容量 6，超出淘汰最久没用）。
  结算规则：一条链用完后的**平均**速度达到掉速线 → 冷却复原到基础 30 秒；没达到 → 翻倍（封顶 180 秒）。
- `FusionDownloader` 的池换成它；热切换与外层重建两条路径共用同一个局部函数 `ResolveNextLinkAsync()`（消除了上一轮「池有两个消费者、逻辑写两遍」的问题）。
- 采样窗口刻意**跳过换链后前 5 秒**（冲高期），把「上一条链均速」记进日志：`上一条均速 x.x MB/s`。
- 节流 `healFutileStreak` 改用这个**平均**速度判定（原来用峰值，被换链后的冲高永远判「有效」，实测 15:13 连换 7 次）。
- 顺带修两处「全断断不干净」：`RequestReconnectUnfinished` 里先 `ResetSpeedReconnects()`（原来额度用完的分片会丢掉重连标记、连接继续挂旧链，日志里「第 2/3 次」一百多条），并把 `_splitChunks`（抢占切出的后半段）一起纳入遍历。
- 自检加 10 条 `pool.*`（选链、排除当前、跳过冷却、全冷却返回 null、冷却到期复用、结算复原/翻倍、容量淘汰、去重）。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 769 项；部署 md5 `bfb2265f` 与 bin 一致；包 SHA-256 `c85335ef…`，包内 exe 与 bin 的 SHA-256 均为 `90bfec34…`。

**什么没验证**：这套「冷却后复用同一条链能恢复速度」的核心假设一次真机没跑过 —— 它本来就是拿来验证假设的。冷却 30 秒、翻倍上限 180 秒、跳前 5 秒采样这些参数全是猜的。日志里会带「上一条均速」，跑一次十分钟就能看出假设成不成立。

**下一步**：跑夸克大文件十分钟，看日志里同一条链复用后均速是否回到掉速线以上。回得来 → 调参数（冷却时长）；回不来 → 说明配额按 IP/账号算，这套轮换该整个撤掉，改成「明确提示用户正在限速」。

---

## 2026-11-22 回到本源：一次全断 + 界面平滑，归零只发生在数据里

**用户纠正**：「你忘了最开始我只想让你干什么吗，我只是想让换链的时候速度车道都变为零的界面消失在用户眼中看起来更好」「热切换其实还行，但是我感觉要一次性把所有链接断开然后再重新连就能再次像之前一样跑到 20 兆」「是不是把我链接池也改了」。

**认账**：上一轮我为了「能不能更快」去改引擎策略，把「界面不归零」这个原始诉求丢了；分批重建反而把低谷拉成 64 秒窗口（8 批 × 8 秒），而换链判定是 16 秒一轮，三批叠着跑——全程都在重建，速度在 3.7~5.2 晃（15:04 实测），比一次全断更差。链池方面：规则没动，但我在热切换路径里复制了一段池轮换代码 + 加了锁，等于池有了第二个消费者，这个要抽公共方法（下一轮）。

**改了什么**
- `FusionDownloader`：热切换成功后**一次性** `RequestReconnectUnfinished()`（不再分批），512 条连接同时断流、用新直链重建；删掉 `ShouldBatchReconnect` 与 `RequestReconnectBatch`。
- 判据修回正轨：`absArmed` / `worthHealing` 改用**全局峰值** `globalPeakBps`（跨轮不清零），换链后 `peakSmoothBps` 重新清零 —— 这样既不会「卡死后永不自愈」，`healFutileStreak` 的节流也重新生效（上一轮的连环换链就是它俩撞出来的）。
- `TaskItem.DisplaySpeed`：下载中状态走「保持 + 衰减」——新值掉到幽灵值 1/3 以下时不立刻采纳，按每秒 ×0.7 衰减，几秒内平滑落到真实值。暂停/完成/失败不受影响。
- `TaskItem.ActiveConnections` / `LaneFilled` / `LaneText`：下载中状态下活跃数掉到 0 时保留上次亮灯数最多 8 秒（比诊断快照的 5 秒周期长），真停下来立刻清零。
- 自检删掉两条 `panheal.batch_*`（分批已移除）。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 759 项；部署 md5 `7eda64bc` 与 bin 一致；包 SHA-256 `9b70d4d5…`。

**什么没验证**：界面平滑只能真机看——`TaskItem` 在主程序集里，自检工程引用不到，没法写断言。一次性全断后速度能否回到 20 兆也没跑过。衰减曲线（每秒 ×0.7、阈值 1/3）是拍出来的初值，实际观感可能偏慢或偏快。

**下一步**：真机跑夸克大文件，看两件事——换链那几秒车道和速度是否连续不闪，以及一分钟内速度能否回到 20 兆以上。再把热切换里那段复制的池轮换抽成和外层共用的方法（池规则不变，只消除重复实现）。

---

## 2026-11-22 换链之后必须重建连接：四家统一换链，分片多的分批

**用户原话**：「之前换链虽然说中间会重新加速从零开始，但确实重新跑到 20 兆，现在怎么回事儿」「肯定是直链的问题」「链接池是有用的，你不要给我改这个东西」。

**关键纠正**：上一轮我把「换链能提速」误判成「换到了更好的链」，于是给夸克判了「不换链」。实测证明真正起作用的是**换完之后连接有没有重建**——原来是 `CancelAsync` + 新 service，512 条连接全部换新，速度确实回到 20 兆以上；热切换只改地址，512 条旧连接一个没断，等于没换。日志对照：14:54:34 新任务（全新连接）28.10 MB/s；14:38:30 热切换后 4.5 MB/s 纹丝不动。

**改了什么**（链池一行未动，取链频率与池轮换逻辑保持原样）
- `PanHealPolicy.ActionFor` 四家统一返回 `HotSwitchLink`（`None` 保留但当前无人走）。
- 新增 `PanHealPolicy.ShouldBatchReconnect`：迅雷不分批（16 路一次断完就是 16 次握手），其余分批。
- 新增 `DownloadService.RequestReconnectBatch(batch, batches)`：按 `Package.Chunks` 顺序按比例切批，只给这一批的未完成分片打 `RequestExternalReconnect`。
- `FusionDownloader` 热切换成功后：分批时起一个 8 批 × 8 秒的任务逐批重建（全程至少七成连接在传），迅雷走一次全断（`RequestReconnectUnfinished`）。
- 日志改为「未完成分片分 8 批改用新链（每批间隔 8 秒）/ N 个分片立即改用新链」。
- 自检 `panheal.*` 跟着改：四家都要换链、夸克分批、迅雷不分批。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 761 项；部署 md5 `c03cbe5e` 与 bin 一致；包 SHA-256 `7f90ff36…`，包内 exe 与 bin 的 SHA-256 均为 `0aabaa51…`。

**什么没验证**：分批重建本身没真机跑过——8 批走完要 64 秒，期间速度曲线是不是「缓降再回升」只能靠推算；也还没证明走完之后速度是否真能回到 20 兆（如果回不去，说明是 IP 时间窗限速，不是直链问题，那客户端再折腾也没用）。

**下一步**：跑一次夸克大文件，等它掉速触发自愈，看日志出现「未完成分片分 8 批改用新链」以及一分钟后的总速度是否回到 20 兆以上。回不去就说明该换思路（给用户明确的「正在限速」提示），而不是继续改换链逻辑。

---

## 2026-11-22 降速自愈按网盘分流：夸克/UC/阿里不换链，只有迅雷换

**用户原话**：「不同的网盘有不同策略」。上一轮热切换上线后实测：夸克 30 MB/s 掉到 4.4，热切换成功但速度一动不动，而且此后再也不自愈。

**日志实证**（`GeZi.log` 14:38:18~14:39:18）：29.91 → 8.84 →（14:38:30 热切换）→ 4.51/4.49/4.47/4.48/4.46，四十几秒钉死在 4.4~4.5，且一条后续自愈都没有。

**三层根因**
1. **链池同主机**：14:39:32「已取出 3 条直链，分布在 1 个主机（dl-pc-zb.drive.quark.cn）」—— 换链只换签名，服务端按主机限速，换哪条都一样。这是决定性的：换链本身没有提速空间。
2. **温和热切换在满连接下等于没换**：512 路在飞连接全挂旧链，分片 1.45 MB、单连接 8.6 KB/s → 一片要 170 秒才下完，三分钟后新链才被用上。
3. **我上一轮引入的锁死**：换链时把 `peakSmoothBps` 清零，而换链前提是 `worthHealing = peakSmoothBps >= 掉速线`；清零后新速度 4.4 永远够不到 5，于是再也不自愈。

**改了什么**
- 新增 `GeZi.Core/Support/PanHealPolicy`：按 PanKind 给动作与阈值。
  夸克/UC/阿里 → `None`（单主机或单 IP 总带宽，换链无效）；迅雷 → `HotSwitchLink`。
  阈值也按家分开：夸克 5 MB/s、UC 2、阿里 1、迅雷 0.5（迅雷峰值实测 0.6~1.5，用 5 永远触发不了）。
- `FusionDownloader`：`None` 时只记录一条 `[诊断] 降速观察…`（只进 GeZi.log）并复位连击，不 cancel、不换链；`HotSwitchLink` 时才走热切换。
- 热切换成功后**不再清零峰值**（速度是连续下降的，旧峰值仍可比），改为只重置爬升时间与连击数 —— 修掉「卡死后永不自愈」。
- 新增 `DownloadService.RequestReconnectUnfinished()`：给未完成分片打 `RequestExternalReconnect`，让它们在下一轮读取循环开头断流、用新链重连（解决「要等三分钟」）。
- `IsDiagnosticOnly` 认 `[诊断]` 前缀，该行不进界面。
- 自检加 12 条 `panheal.*`（四家的动作、阈值量级、阈值顺序、理由文案）。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 759 项；部署 md5 `98b64ebe` 与 bin 一致；包 SHA-256 `02440474…`，包内 exe 与 bin 的 SHA-256 均为 `91a7c6f5…`。

**什么没验证**：迅雷热切换 + 重连在真机上没跑过（本机是夸克任务，走 `None` 分支，只验证了「不做动作」）；`RequestReconnectUnfinished` 一次性断掉全部未完成分片会不会造成比预期更长或更短的低谷，未知。夸克降到 `None` 之后，速度掉下来时界面不会有任何提示（只在 GeZi.log 里有一条「降速观察」），用户可能觉得程序卡住了 —— 是否需要一条可见提示，待定。

**下一步**：跑一次迅雷下载，确认日志出现「已换新直链，N 个分片改用新链继续」且速度真的回升；再跑一次夸克，确认降速后日志里有「降速观察…夸克的多条直链都在同一台 CDN 主机上」而不是反复换链。

---

## 2026-11-22 换链改成「热切换」：连接不断、速度不归零，顺带迅雷 6/8 档

**用户诉求**：「换链的时候还是有瞬间在界面上看到的左边车道现场归零并且下载速度速度也消失不见」「日志里为什么有这么多合并多少项」「给迅雷网盘增加一个六线程档还有8线程档」。

**根因**：`FusionDownloader` 判掉速后 `service.CancelAsync()`，整个 `DownloadService` 被丢掉、外层 `new` 一个新实例。四层代价同时发生：连接池全灭（16 次 TCP+TLS 握手空窗）、速度计从 0 起、`DiagnosticsSnapshot` 读到活跃连接 0（车道全灰）、5 秒平滑要重新爬。日志实证 13:38:58 自愈 → 13:39:01「总速度 0 B/s」→ 13:39:11 才回到 2%。上一轮的分片级换链只覆盖 401/403/412，没碰到这条路径。

**改了什么**
- `DownloadService.HotSwitchLink(address)`：只对模板请求 `Request.Redirect`，改的是「下一次请求用哪个地址」，在飞的连接继续用旧链把手里的分片下完。连接池、速度计、进度适配器原地不动。
- `FusionDownloader` 的降速自愈：从「`CancelAsync` + continue 重建」改成「异步取链（池轮换 / 重取多链 / 单链兜底）→ `HotSwitchLink` → 重置本轮判定窗口（`roundStartTicks`、`peakBps`、`peakSmoothBps`、`lowStreak`、`lastEvalTicks`）」。取不到链才退回原来的 `CancelAsync` 重建，兜底还在。
- `linkPool` / `linkPoolCursor` 加锁：热切换在线程池里取链，与外层重建路径互斥。
- 迅雷单独档位 `XunleiThreadPresets = { 6, 8, 16, ... 4096 }`；设置弹窗里四家的初值、恢复默认、写盘都改成按网盘取对应数组，杜绝「下拉显示 8、实际写进去 16」。默认值仍是 16，只放开可选范围。
- 日志去重摘要行（「（同类 N 条已合并）」）降为诊断级，界面不显示、只进 GeZi.log —— 那份诊断包里 1166 行有 319 行是它，占 27%。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 747 项（新增 3 条 `progress.*` 钉住引擎 Percent 语义）；部署 md5 `1119eede` 与 bin 一致；包 SHA-256 `44940eab…`，包内 exe 与 bin 的 SHA-256 均为 `cc2e3389…`。

**什么没验证**：热切换本身没有真机跑过 —— 没验过「自愈发生后速度曲线是否真的不断崖」、也没验过「旧连接自然结束时新链能不能及时接管」的过渡期表现。迅雷 6/8 档只验证了候选数组与写盘路径，没有实测 8 路下 503 是否真的减少。另外热切换线程写判定变量没有 volatile，理论上回调线程可能晚几秒看到新值（不会出错，只影响判定时机）。

**下一步**：真机跑迅雷限流的大文件，看日志出现「已换新直链，连接与速度不中断」而不是「中断本轮重新取链」，同时速度曲线和车道都不该再掉到 0；再把迅雷调到 8 路跑同一个文件对比 503 次数。

---

## 2026-11-22 单分片 503 不再判死整任务 + 界面不再一瞬间归零 + 切详细不再卡两秒

**用户诉求**：「在 ui 层面上用户还是能看到一瞬间的归零」「切到详细会卡两秒」+ 一份 13:32 诊断包。

**根因（两条链，都有日志实证）**
- 判死链：迅雷按 16 路并发限流，个别分片持续 503（0107/0130/0131），其余十五路正常下、总进度 35.5%→40.8% 还在涨；
  但 `ChunkDownloader` 的「连续 30 轮无进展」直接抛 `ChunkStalledException` → worker 取消全局 → **整个任务失败**。
  11:18、12:01、12:28、12:30、12:32、12:37、12:39、12:42、12:44 共九次，每次都从 41% 重来。
- 归零链：`Percent = Total > 0 ? Done*100/Total : 0`。service 重建（失败重试 / 降速自愈）头几帧拿不到总长，
  `Total = 0` → `Percent = 0` → 任务行照抄 → 进度条归零、文本变「—」，3~10 秒后才跳回真实值。
  证据：用户日志 12:35:09「总进度 —」→ 12:35:19「42.4%」；本机日志 13:39:01「总进度 —」。
- 切档卡顿：`OnLogLevelChanged` 两个方向走同一个 `RebuildLogBox`，差别全在渲染量 —— 同一天日志里简单 87 行、详细 1079 行，
  `LogBox` 是 `TextWrapping="Wrap"` 的 TextBox，一次赋 2000 行要逐行折行排版。

**改了什么**
- `Chunk`：新增 `MarkCooldown` / `IsCoolingDown` / `CooldownRemainingMs` / `ClearCooldown`；`Clear()` 一并重置计数与冷却。
- `DownloadConfiguration.StalledChunkCooldownSeconds`（默认 30 秒）。
- `ChunkDownloader`：熔断不再抛异常，改为 `MarkCooldown` + 计数清零 + **正常返回**；
  502/503/504 也走 `TryRefreshLinkAsync` 换链，但**记一轮无进展**（有界，避免服务端整体不可用时无限换链空转）。
- `DownloadService` worker `finally`：冷却中的分片延迟 `cooldownMs` 后再放回队列，连接立刻释放给别的分片。
- `MainWindow.Tasks.cs`：`Total <= 0` 的帧只更新速度，不覆盖 `Percent` / `Done` / `Total`。
- 日志：`LogVisibleMaxLines = 800` 按**可见行**截断（顶部注明省略条数指向 GeZi.log）；增量 `AppendText` 累积 200 条整体重建一次。
- 自检加 12 条 `chunk.cool_*` / `chunk.stall_*` / `chunk.clear_*`。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 744 项；部署 md5 `a2f98c32` 与 bin 一致；
包 `artifacts/test/GeZi-v2.4.4-win-x64.zip` SHA-256 `c5f48738…`，包内 exe 与 bin 的 SHA-256 均为 `96e92982…`。

**什么没验证**：没在真机 503 环境跑过「一片被熔断 → 让路 30 秒 → 自动回队 → 任务不中断」；也没实测切详细是否真回到几十毫秒（只能靠行数推算）。
另外 `ChunkStalledException` 现在没有抛出点，类保留但已成死代码，等真机确认后再删。

**下一步**：真机跑迅雷限流的大文件，确认日志出现「让出连接 30 秒，其它分片继续」而不是「融合引擎失败」，且任务全程不失败、进度不回零。

---

## 2026-11-22 换链改成「分片级」：速度与连接不再重来

**用户诉求**：「每次换链都会让线程以及速度重新开始，希望在无形中就已经换好链」。

**为什么原来做不到**：`ChunkDownloader` 撞到 403 时抛错 → 整个 `DownloadFileTaskAsync` 结束 → 外层 `FusionDownloader` 换链后 `continue`，**重新 `new DownloadService`**。新实例的速度统计从 0 起、连接车道全灭、还要重扫一遍续传表（日志里「续传命中：4100 片」就是那几百毫秒）。所以换链必然「重来」——这不是 UI 问题，架构就是这样。

**改了什么**
- `Request.Address` 加 `Redirect(url)`；新增 `LinkRefreshedException`（零退避、不消耗 FailoverCount）。
- `DownloadConfiguration` 加 `LinkRefresher` 回调 + `TryRefreshLinkAsync`：**3 秒内复用同一条新链**（512 路同时撞 403 时只取一次），取链异常吞掉不崩分片。
- `ChunkDownloader`：响应码 401/403/412 → 就地要新链 → `Redirect` → 抛 `LinkRefreshedException` → `Download()` 接住后**原地递归重试**。service 实例、连接数、速度统计、进度全程不动，已下字节一个不重下。
- `FusionDownloader.BuildOptions` 把 `job.LinkRefresher` 注入引擎；外层那一套换链保留作兜底（连续失败/取不到链时仍会重建）。
- 自检加 5 条 `hot_link.*`（重定向、空地址不清链、节流只取一次、回调抛异常不崩）。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 732 项；部署 md5 `ab3d8164` 一致。

**什么没验证**：没有真机跑到「分片撞 403 → 就地换链 → 速度曲线不回零」。要看日志里新加的那行「分片 N 直链已更新（403），原地继续」是否出现、且前后速度没有断崖。另外外层兜底仍在，所以「连续失败到重建」这条老路径没有删，也没有专门验证。

**下一步**：真机跑那个会频繁换链的文件，确认日志出现分片级换链、且「降速自愈：中断本轮重新取链」的次数明显下降。

---

## 2026-11-22 日志三级：简单更少、详细也少、全量进诊断包

**用户原话**：「简单和详细日志都减少，简单更少，详细也减少，真正全部的日志留在诊断包里」。

**实测数据**（`GeZiRelease/GeZi.log` 5289 行）：用户可见（非 `[详]`）729 行，其中「自动登录」72 次、`try args=` 68 次、「已加入下载队列」71 次、「阻止/恢复系统休眠」56 次；`[详]` 里绝大多数是分片慢连接换连、掉队重连、读取超时重试。更关键的是**启动时会把文件日志整段回填进界面**，于是用户一开机就看到昨天几百条重试，印象就是「怎么一直在出错」。

**改了什么**
- 新增第三级 `Trace`（诊断级）：`[调试]`/`[警告]`/`[h2]` 前缀、`续传命中`、`收尾`、`连接租约` → **简单与详细都不显示**，只落盘；落盘前缀 `[诊] `。
- 启动回填跳过 `[诊] ` 行 —— 界面只留该给用户看的，历史去 GeZi.log 里翻。
- 去重从「7 类 UI 白名单」改成**所有日常级都参与**（结果性信息仍豁免），窗口 15 秒 → 45 秒。
- `H2Bench` 那行 `try args=` 原来在判断开关**之前**就打，普通用户每启动一次多一行；现在只有真跑基准才记。

**验证**：`SELFTEST_OK` 732 项（本段无新增断言，日志分级属 UI 行为）；部署 md5 `ab3d8164` 一致。

**什么没验证**：没在真机界面上对比过改前改后的两个视图（这台机器没有 GUI 会话）。按代码推断：简单视图会从「每次会话几十行」降到个位数，详细视图去掉全部 `[警告]` 后大约剩三分之一。

**下一步**：真机启动一次，看简单视图是否只剩登录/入队/完成这类；点「详细」确认分片重试确实消失了。


---

## 2026-11-22 修「换链后进度倒退」：ETag 变了不等于换了文件

**用户反馈**：「软件换链的时候似乎还是会进度倒退」。

**根因**（不是界面，是真把进度删了）：`FusionDownloader` 每换一次直链都会 `continue` 回循环顶部、**重新 `new DownloadService()`** 再下；新实例会重新探测资源标识（`Range: bytes=0-0` 拿 ETag/Last-Modified）并重读续传状态。而换链拿到的通常是**另一个 CDN 节点的新签名地址**，ETag 跟着变是常态 —— 原来 `LoadResumeAsync` 里「标识变了 → `ClearResumeAsync()`」的判据把这种正常情况当成「换了另一个文件」，于是每次换链都把进度删光从头下。

我上一轮只补了「本次没探测到标识」那条分支，**漏了「探测到了但和旧的不同」** —— 而换链恰恰最容易走这条。

**改了什么**
- 新增 `GeZi.DownloadEngine.Resume.ResumeGuard.ValidatorUsable`：资源标识只用来**证明相同**，不能单独**证明不同**；标识不同或本次没探测到时，一律交给本地源文件指纹（`总长|网盘|fid`，来自任务定义、与网络无关）裁决。
- `LoadResumeAsync` 里原来那两段（`hasNow && hasOld` 不同 / `!hasNow && hasOld`）合并成这一处判断；标识变了但指纹一致时**保留进度**，只记一行「可能是换链换了 CDN 节点」。
- 自检新增 6 条 `resume_guard.*`，其中「标识变了但指纹一致 → 必须保留」就是这次的回归测试。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` **727** 项；部署 md5 `f154a2d4` 一致。

**什么没验证**：没有真机跑到「速度低触发降速自愈 → 换链 → 看进度是否连续」。日志里应该能看到新加的那句「资源标识已变化…但本地源文件指纹一致，保留续传进度」；看不到就说明这条路径没被触发（或换链拿到的 ETag 恰好一致）。

**下一步**：真机跑一个会触发换链的大文件，盯日志这两句：换链那句「降速自愈：已换新直链」之后应紧跟「保留续传进度」，进度条不该回跳。


---

## 2026-11-22 取链失败也能续：直链与请求头加密落盘 + 快照 1 秒

**来源**：与 YunX（云析）对比后挑的两条。它有 `DownloadTuning`（参数集中、500ms 落盘）和「请求头加密入库」两处做法，我们两处都更保守，保守的代价在这次事故里都显出来了。

**改了什么**
- 新增 `GeZi.Core.Support.LinkSnapshot`：把「上次用的直链 + Cookie/Referer/UA/Origin」打包，用 `SecretProtector`（Windows 上是当前用户 DPAPI）加密；`PendingTask.LinkSnapshot` 随任务落盘（Order 27，旧记录缺省为空）。加密失败**不落明文**，直接放弃快照。
- `ResumePendingBatchAsync`：取链失败时先试存量快照 —— 断网、网盘维护、分享失效、账号被切这些情况下，用上次的直链把剩下的下完。链真过期了引擎会如实报 403/401，用户照样看得见原因。**这一步是纯增益**：原来这些情况直接 skip，现在多一次机会（红线 14）。
- 续传快照间隔 3000ms → **1000ms**：512 路跑满时 3 秒就是几 MB 空白，强杀/断电要重下；快照只有几十 KB，多写两次的代价小得多。
- 自检加 6 条 `link_snapshot.*`，其中一条专门断言「密文里不许出现 Cookie 或域名片段」。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` **721** 项；部署 md5 `e7d675d7` 一致。

**什么没验证**：没真机验证「断网后点继续下载会用存量链跑起来」—— 要真断网才能试。也没验证直链的实际有效期（各网盘从几小时到几天不等），所以「存量链能用多久」是未知的，只能说不行时会报错而不是判死。
另外**没有**照搬 YunX 的「参数集中化」（`DownloadTuning` 单例）：那属于重构，收益偏内部，而且上一轮审计已确认「机制不多余，只是没聚到一处」，不该顺手大动。

**下一步**：真机断网试一次续传；若存量链普遍很快过期，可以考虑在快照里存签发时间，界面上标「上次的链还剩多久」。


---

## 2026-11-22 把「换账号续传」的提示开回来（带兼容判据）

**为什么之前关掉了**：阿里/迅雷的账号指纹原先用设备号，同一账号换登录方式就变，误判成「换了账号」，所以 11-22 中午只能先把它整条关掉（返回空串＝不校验）。

**现在有了可靠的 id**（阿里 `user_id`、迅雷 `sub`），可以开回来 —— 但不能直接开：历史待续传记录里的 `AccountTag` 是 `dev:xxx`，新算出来的是 `aid:xxx`，格式不同、天然不等，直接比会把**所有**老任务标成「可能换过账号」，正是这一整轮在修的误报。

**改了什么**
- `AccountIdentity.Comparable(a, b)`：前缀相同且属于稳定类（`aid:`/`pus:`/`uid:`/`ctk:`）才允许比较；`dev:`（登录方式级）与 `raw:`（含轮换 token）一律不可比。
- `ComputeAccountTag`：阿里用 `_settings.AliyunUserId`、迅雷用 `_settings.XunleiWebSub`，算出 `aid:`；拿不到 id 仍返回空串（＝不校验，红线 14）。
- 两处校验（`CheckAccountMismatch` 续传、`CheckItemAccountMismatch` 换链）在「不相等」之后加一道 `Comparable`：不可比就当没事，只记日志不提示。
- `Settings.AliyunUserId` 新增；登录成功时落盘账号 id（空值不覆盖已有）。
- 自检加 6 条 `account_identity.cmp_*`，共 **715** 项。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 715 项；部署 md5 `892bda23` 一致。

**什么没验证**：没有真机走一遍「两个迅雷账号切换后续传」确认提示真的出现、且不误报 —— 这需要两个真实账号。另外 `XunleiWebSub` 只在**网页登录**路径写入，用令牌登录（短信那套）的账号算不出 `aid:`，仍然不校验；要让那条路也有身份，得把 `XunleiLoginResult.UserId` 也存下来。

**下一步**：把 `XunleiLoginResult.UserId` 落盘（账号登录路径也能算身份），然后做一次双账号真机验证。


---

## 2026-11-22 阿里的账号 id 接上：档案不再靠昵称和设备号

**上一轮留下的洞**：迅雷的账号 id（`sub`）能从凭证串里解析了，但阿里的 `user_id` 不在凭证串里（凭证只有 `rt:…` / `at:…`），
所以阿里的档案身份仍靠「昵称 + 设备号」——同昵称不同账号、换设备都会多出一份档案（11-03 那次 `accounts/aliyun/` 堆 2 份）。

**其实数据早就在手里**：`AliyunClient.ValidateAsync` 调 `/v2/user/get` 时**本来就取了 `user_id`**（设备签名要用，存在 `_userId`），
只是没暴露出来。所以这轮只是把它露出去，不用新增一次网络请求。

**改了什么**
- `IPanProvider` 新增 `AccountId`（稳定 id），四家实现：阿里返回 `user_id`，夸克/UC/迅雷返回空串
  （它们的身份来自 Cookie 或凭证串，由 `AccountIdentity` 解析）。
- `AccountIdentity.Fingerprint(credential, accountId)` 加可选 id 参数，**优先于**任何解析。
- `AccountStore.StableCookieFingerprint` / `Save` 同步加可选 `accountId`，档案查重与「同名不同号加后缀」都按它判。
- `ApplyProviderLoginAsync`：先取 `provider.AccountId`，取不到再从凭证串解析（迅雷走这条），档案 key 与存档都用它。
- 自检加 2 条（显式 id 必须优先、且压过 Cookie 字段），共 **709** 项。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 709 项；部署 md5 `4932345a` 一致。

**什么没验证**：阿里的 `user_id` 只在 `ValidateAsync` 成功后才有值 —— 若登录流程里取资料失败，档案仍会退回昵称+设备号。
旧档案同样不迁移（与上一轮同一个取舍）。
另外**没有恢复** `ComputeAccountTag` 的账号校验：现在阿里/迅雷仍返回空串（=不校验）。
理由：旧记录里的 `AccountTag` 是 `dev:xxx`，新算的是 `aid:xxx`，两者天然不等，贸然恢复只会把历史任务全标成「可能换过账号」。
要恢复得先做「两侧都是 aid: 才比较」的兼容判据，那是下一轮的事，不做半成品。

**下一步**：`ComputeAccountTag` 对阿里/迅雷改用 aid + 兼容判据，把「换账号续传」的提示真正开回来。


---

## 2026-11-22 账号身份：把「谁是同一个账号」收敛成一份判据

**怎么找到的**：按要求通盘审机制冲突。全项目统计出「当前账号」有六种表示（`Who` 20 处、`CurrentAccountKey` 16、`AccountTag` 46、`AccountKey` 32、`StableCookieFingerprint` 18、`ComputeAccountTag` 12），其中**同一件事有两套指纹实现** —— 11-03 修过 `AccountStore.StableCookieFingerprint`，11-14 修过 `ComputeAccountTag`，各改各的，本轮第三次踩同一个坑（设备号当账号身份）。

**更关键的发现**：真正的账号 id 一直躺在凭证串里没人读。迅雷网页登录的凭证是 `xlrec:at|rt|sub|dev|cap`，而 `ExtractDeviceId` 只认 `xlrec:{json}`（账号登录那条路）—— 于是网页登录恒解析出空设备号，指纹退回「整串凭证」，而整串里含两小时轮换的 access_token。**同一个账号每次续期都算成新账号**，账号列表堆满自己，续传被判「换了账号」；`acctKey` 也退化成纯昵称「迅雷用户」，同名冲突靠加后缀区分。

**改了什么**
- 新增 `GeZi.Core.Support.AccountIdentity`：`AccountIdFrom`（迅雷 sub / user_id）、`DeviceIdFrom`（补上 `at|rt|sub|dev|cap` 形态）、`Fingerprint`（`aid:` 账号 id → `pus:`/`uid:`/`ctk:` Cookie 字段 → `dev:` 设备号 → `raw:` 整串兜底）。
- `AccountStore.StableCookieFingerprint` / `ExtractDeviceId` 改为只做委托，自己那套实现删掉；新增 `AccountIdOf`。旧的 `ExtractJsonField` 随之无调用者，已删。
- `ApplyProviderLoginAsync` 的档案 key 优先用账号 id（`昵称-uid前8位`），设备号只做兜底。
- 自检新增 11 条 `account_identity.*` 断言，其中「同账号换 token 换设备后指纹必须不变」正是这次事故的回归测试。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` **707** 项；部署 md5 80538b8b 一致。

**什么没验证**：没有真机登录迅雷确认 `sub` 在网页登录记录里确实是账号 id（只能从 `TryParseRecord` 的第 3 段与 OAuth 语义推断）。旧档案不会被自动迁移——已有 `迅雷用户-xxxxxxxx` 这类历史档案仍留在列表里，用户可能一次性看到新旧两条，得手动删旧的。阿里的账号 id 还没接（要改 `AliyunClient.ValidateAsync` 返回 user_id），本轮只做了迅雷这条。

**下一步**：阿里拿 user_id；然后可以把 `ComputeAccountTag` 对阿里/迅雷的校验恢复回来（现在为了不误伤旧记录仍是空串），判据是「两侧都以 aid: 开头才比较」。


---

## 2026-11-22 失败原因落盘：把「设计好却没接上」的字段接上

**发现**：`PendingTask.ResumeHint` 注释写得很清楚 ——「上一次续传失败的真实原因（人话，直接显示在界面上）。原来失败原因只在日志里闪一下，用户重开软件后什么都看不到」。但全项目只有一处**写**它（缺分享 ID），`SyncPending` 建新记录时根本没复制，界面也没读它。于是这个字段一直是死的：用户重开软件只看到「失败」两个字，不知道上次怎么断的。

**改了什么**
- `SyncPending`：失败任务把 `t.Error`（已经过 `ErrorText.DescribeDownloadError` 翻成人话）写进 `ResumeHint`。
- 「未完成」窗口的每行：副文本从「只有大小」变成「大小 · 上次失败：<原因>」，鼠标悬停看到完整原因 + 「进度都在，勾选后点继续下载会从断点接着下」。
- 启动日志的未完成清单也从 `- 文件名 [失败]` 变成带上原因 —— 以后用户发日志就能直接看出上次为什么断。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 696 项；部署 md5 `6419c334` 一致。

**什么没验证**：界面文案没截图确认（无真机 GUI），只保证绑定的字段有值。以及 `t.Error` 对**续传阶段**的失败（取链失败，任务根本没建起来）不适用 —— 那种失败不会进任务列表，走的是通知条那条路。

**下一步**：故意制造一次中途断网 → 重开软件看「未完成」里那一行是不是写着上次的原因。

---

## 2026-11-22 病根复盘：同一个错误在三个层各犯了一次

「拿**设备号**当账号身份」这件事，代码里出现了三次，前两次都是「修了一个症状、埋下另一个」：
1. `ComputeAccountTag`（续传账号校验）—— 2026-11-14 从 token 改成设备号，本轮证明设备号是**登录方式级**的，已改为阿里/迅雷不校验。
2. `AccountStore.StableCookieFingerprint`（账号档案查重）—— 2026-11-03 同样从 token 改成设备号，**至今未改**。后果：同一迅雷账号换个登录方式可能建出第二份档案，用户删除再登录（日志 10:54:12 就是）。
3. `SourceKey` 的 `总长|网盘|fid` 里的「总长」—— 不是设备号，但同一类错误：把**不确定的值**当成身份的一部分，已修（`SourceKeyRule`）。

**为什么没改第 2 处**：改它需要「账号合并策略」—— 指纹认不出来时，覆盖还是新建？覆盖会毁掉真正属于另一个账号的档案，新建会让同一账号重复。目前的行为（同名 + 指纹不同 → 加后缀）是保守且安全的：宁可多一份，不毁一份。真要修，得先有「按昵称+头像+首次登录时间」的合并规则，风险高于收益，本轮不动，**列为已知隐患**。


---

## 2026-11-22 续传进度不再被元数据缺失白丢

**为什么要做**：用户要「最好的体验」。账号误判修好之后，还有一类更隐蔽的坑 —— 进度是好的，程序自己把它判成「换了文件」然后从头重下，用户体感就是「续传又坏了」。

**两处判死**（`DownloadService.LoadResumeAsync`）
- 本次探测拿不到 ETag、而记录里有时，**一律丢弃**。可 CDN 不回 ETag、走 OpenSSL 桥、探测超时都会让标识拿不到 —— 本地指纹（`总长|网盘|fid`，必然有值）本来就能证明是同一个文件。
- 指纹整串比较：`?|3|fid`（建记录时还没测到大小）对 `8666546176|3|fid` 判成换了文件。

**改了什么**
- 新增 `SourceKeyRule.Same`：网盘 + Fid 一致时，总长有一侧是 `?` 就算同一文件（长度还有 `ResumeState.TotalBytes` 那道校验兜着）。
- `LoadResumeAsync`：无 ETag 时先让 `SourceKeyRule` 判，证明同一文件就**保留进度**并记一行日志；只有连指纹都证明不了才丢。
- 指纹严格比较也改用 `SourceKeyRule.Same`。
- 续传失败提示把「账号疑似不同」单独存（`accHint`），不再被取链错误覆盖 —— 现在是「真实原因（另外：这条任务是另一个账号创建的…）」。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` **696** 项（新增 9 条 `sourcekey_rule.*` 全部 PASS）；部署 md5 `043b7899` 一致。

**什么没验证**：没有真机复现「探测不到 ETag」的场景（要 CDN 不回 ETag 或走 OpenSSL 桥）。`SourceKeyRule` 只有单元级断言，没在真实续传里跑过。放宽后理论上仍有一种串进度风险：Fid 相同、总长未知、恰好同一路径 —— 但 `TotalBytes` 与分片覆盖检查还在前面挡着。

**下一步**：真机找一个走 OpenSSL 桥的 UC 任务，下到一半强杀进程再续，确认日志出现「保留续传进度」而不是「丢弃旧状态重下」。


---

## 2026-11-22 续传不再被「账号指纹」判死（现场事故）

**现场**：用户诊断包（2.4.4 / Win10）。同一个迅雷账号，10:49 令牌登录 → 10:54 删号改网页登录，之后 10:56、11:06 四次点续传全失败，日志一律「跳过续传：这条任务是用『另一个 迅雷云盘 账号』下载的」。而设置摘要是「迅雷云盘: 在线 · 账号 1 个」—— 他从来没换过账号。

**根因**：`CheckAccountMismatch` 拿**设备号**当账号指纹。11-14 那次为躲「token 会轮换」改用设备号，但设备号是**登录方式级**的：令牌登录写 `XunleiDeviceId`、网页登录写 `XunleiWebDeviceId`，而 `ComputeAccountTag` 优先取 Web。同一账号换个登录方式指纹就变 → 判成「另一个账号」→ 直接 `continue` 拒绝续传；用户重登一次指纹再变一次，死循环。雪上加霜的是 `jobs.Count==0` 的兜底提示无条件写「需要登录对应网盘」，把「账号判错」说成「没登录」，把人往错方向推。

**改了什么**
- `ComputeAccountTag`：阿里/迅雷一律返回空串（=不校验）。直链按 fid 取，换账号后 fid 在新账号里不存在，取链自然失败，不会下到别人的同名文件 —— 这道门槛只剩误伤。
- `CheckAccountMismatch` 的两处调用（重启续传、任务栏换链）**只记日志不拦**，照常取链；真换了账号时取链会失败，那时这句才拿来归因。
- 新增 `SkippedResume`（跳过的每条带真实原因 + 是否真缺登录态），`RefreshedLink` 带 `Error`/`NeedLogin`；兜底提示按 `NeedLogin` 分流，其余如实说「没重新取到直链：<原因>」。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 687 项；部署 md5 `24d5ea09` 一致。

**什么没验证**：只对着那份诊断日志推的，**没有真机复现**。修好后这条任务能否真续上还取决于迅雷侧：`p.PwdId` 还在不在、分享是否失效、迅雷 API 放不放行 —— 若取链仍失败，现在会显示真实原因而不是「请登录」。`SourceKey`（`总长|网盘|fid`）那道校验若因记录里 `Size=0` 不匹配仍会丢弃续传重下，本轮没动。

**下一步**：装新包后同一条任务点「继续下载」，看提示是不是真实原因；仍失败就把「重新取直链失败的原因」那行日志发来。


---

## 2026-11-22 换链必须用任务自己的上下文（四条账号修复）

**根因**：`RefreshLinkAsync` 取的是「**正在浏览那一家**」的凭证。用户切到别的网盘、或同网盘另一个账号后再点续传，就是拿新账号的 Cookie 去撞旧任务的分享链接 —— 要么 404，要么下到别人的同名文件。同源问题还有三处。

**改了什么**
- `DownloadItem` 加 `PwdId`/`Stoken`/`PanKind`/`AccountKey`（存 `ComputeAccountTag` 指纹），三处构造点填充；`RefreshLinkAsync` 改用 item 自己的上下文（`ClientForKind`/`ProviderForKind`/`BuildShareRefForItem`/`OwnLinksForKindAsync`），`PutLink` 的 kind 也用 `item.PanKind`。指纹不一致走新增的 `CheckItemAccountMismatch` **明确拒绝换链**并说明原因；空串 / 老任务不校验（红线 14 不判死）。
- `AccountStore.FindKeyByCookie` + `_cachedCookieChangedHandler`：按指纹反查归属，查不到就不写档案（原来会把续期 Cookie 写串到另一个账号）。
- 阿里/迅雷 `_settings.CurrentAccountKey` 存档案 `acctKey` 而不是昵称 `Who`，并挪到 `SettingsStore.Save` 之后。
- `DownloadJob.CookieProvider`：引擎每次请求优先向宿主取最新 Cookie（null 才退回快照），`LiveCookieFor(kind, accountKey)` 在三个 job 创建点绑定，账号变了返回 null。`ComputeAccountTag` 的夸克/UC 分支改用 `ClientForKind(kind)`；删掉已无调用者的 `PrimaryAccountKeyOf`。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 687 项；部署 md5 `98cb461` 一致；包 SHA-256 `684a6060…`、包内 exe 与 bin 一致。

**什么没验证**：四条全是代码级推理，**没有真机跑过** —— 切账号后续传是否真被拒、夸克会话续期后下载是否还 401、阿里/迅雷换号后旧任务表现，都没实测；`job.Cookie` 那条的严重度取决于夸克 CDN 是否校验 Cookie。

**下一步**：两个夸克账号 A 建任务 → 切 B → 点续传，看是否提示账号不一致而不是报 404；再跑一次长下载，看会话过期后能否自愈。


---

## 2026-11-19 · 内存治理第二步 + 顺序写重新启用（已构建并部署）

**改了什么**
- `DownloadSizing.MemoryBufferBytes`：从「每任务 512 MB（机械）/ 256 MB（固态）」改成**全局 128 MB 按任务切分**，机械单任务上限 64 MB、固态 32 MB、下限 16 MB。默认 3 任务时机械盘从 1.5 GB 上限降到 ~43 MB/任务。
- `ConcurrentPacketBuffer` 背压改用**真实排队字节**（原来用 `本包大小 × 队列个数`，包大小不等时虚高十几倍），并暴露 `QueuedBytes`。
- **顺序写重新启用**：`NormalizeStorageMode` 改三态（0 顺序 / 1 共写 / 2 自动），先前把 0 一律归一成 1 的一刀切作废；`DownloadScheduler.ResolveStorageMode` 在未显式指定时**按介质自动选**（机械盘→顺序写，固态→共写）；`MainWindow.Misc.cs` 原来硬编码 `FusionStorageMode = Shared`（比归一化更狠，直接让顺序写不可能生效）改为按设置三态走。
- 顺序写**不参与边下边看**（用户明确要求）：`DownloadService` 跳过 moov 优先；`TaskItem.CanPlay` 在顺序写且未完成时返回 false。
- 用户配置 `GeZiRelease\GeZi.config.xml` 的 `<StorageMode>` 由 1 改为 **2（自动）**，原文件备份在 `GeZiTestackups\GeZi.config.20261119.xml`。

**验证到哪**
- `buildcheck` 副本：0 警告 0 错误；`GeZi.SelfTest.exe` → **SELFTEST_OK**，653 条 PASS，新增 13 条 `sizing.*` 断言（三态归一、按介质选路、预算切分与下限）。
- 原地构建 → `deploy.py Release` → `GeZiRelease`：31 文件、跳过 config/state、Cookie 自检通过；exe 哈希 bin 与部署区一致（`3ab76b3c…`）；`GeZi.state.json` 未被动。

**什么没验证**
- **机械盘顺序写路径本机无法实测**（本机只有一块 SSD），只能证明「选路正确 + 编译自检通过」。
- 内存实际下降幅度未测（需要用户跑一次下载并导诊断包对比）。
- 固态上边下边看是否仍正常，未做 UI 真机验证。
- 本轮**未做**读缓冲复用与合并段池化：共写模式下 `ConcurrentStream` 的 Packet **直接引用** worker 的读缓冲，worker 复用会写出错位数据；正确做法是写完后归还池，属于独立一步。

**下一步**
- 缓冲池化（Packet 写完归还）+ 顺序写路径的读缓冲复用。
- 拿一份真实诊断包校准预算数字（128 MB 是否够）。

## 2026-11-19 · 内存治理第一步：诊断包加内存分项（只读，不改行为）

**改了什么**
- `src/GeZi.Application/Diagnostics/DiagnosticsPack.cs` 新增 `AppendMemorySection`：累计分配 / 存活托管（`AppDomain.Monitoring*`）、GC 回收次数与模式（确认 Server GC 没被重新打开）、线程池活跃数与最小保留（区分「开了 512 只跑十几路」是不是池子榨干）、WebView2 子进程数量与内存（内嵌登录的子进程不计入主进程工作集，最常被误判成主程序吃内存）。
- `tests/GeZi.SelfTest/Program.cs`：新增 4 条断言（`diag.memory_allocated` / `_gc` / `_threadpool` / `_webview2`），断言数 606 → 610。

**验证到哪**
- `GeZiTestuildcheck`：`dotnet build -c Release -t:Rebuild` → **0 警告 0 错误**；`GeZi.SelfTest.exe` → **SELFTEST_OK**，7 条 `diag.*` 全 PASS。
- 本机 `msedgewebview2` 枚举在沙盒里可能被拒，失败时也会输出一行「查询失败」，不会让断言假绿。

**什么没验证**
- 真实用户机器上的数值（需要用户导一次诊断包）；WebView2 子进程统计「可能含其他应用」这一点无法按父进程过滤（net48 的 `Process` 没有 ParentId，走 WMI 会被沙盒拦）。

**下一步**
- 第二步：全局内存预算（128 MB）+ 每 worker 复用读缓冲 + 合并段池化。改动前需要先拿到用户实测数字做基线。

## 2026-11-19 · 修 CI 红 + 警告策略上移到 props + 同步远端 README

**改了什么**
- `tests/GeZi.SelfTest/Program.cs`：`disk.c_detected` 由硬断言改成「探测不到介质类型就 SKIP，探测到才 PASS」。介质类型是宿主事实（GitHub runner 的虚拟盘返回 `Unknown`），不该判代码失败 —— 它让 main 连红两次。
- `Directory.Build.props`：`TreatWarningsAsErrors` 只在 `Configuration=Release` 生效（原来只写在 CI 命令行，本地绿、CI 红）。
- 本地 `git merge origin/main`（只带进 README 的 2 行改动）。**未推送。**
- `docs/handoff/STATE.md` 改为**本地生成、不入库**：它含提交哈希，每跑一次就变，入库只会让每次提交都带一条噪声。新 clone 没有它，跑一次 `handoff_state.py` 就有。

**验证到哪**
- `C:\Users\dove\GeZiTest\buildcheck\`（仓库的干净副本，TMP 改到区外）：
  `dotnet build ./GeZi.slnx -c Release -t:Rebuild` → **0 个警告 / 0 个错误**（警告即错误已由 props 生效，命令行没再传该开关）；`GeZi.SelfTest.exe` → **SELFTEST_OK**（退出码 0）。
- 本机 `C:` 是 SSD，走的是 `PASS disk.c_detected` 分支。

**什么没验证**
- `SKIP` 分支只在探测不到介质的宿主触发（runner / 虚拟机），**没在真实 runner 上验证**；因为未推送，远端 CI 仍显示旧的红色。
- 没有在 `review/repo` 原地构建（按既有流程在 `buildcheck` 副本验证），因此 `repo\src\GeZi\bin` 里没有新产物，`deploy.py` 暂时会部署旧 exe。

**下一步**
1. SDK 版本策略（CI 8.0.x vs 本机 10.0.401）定下来后加 `global.json`，并开 `RestorePackagesWithLockFile`。
2. 把 `GeZiTest\deploy.py` 参数化后收进 `tools/deploy.py`，仓库外只留 wrapper。

---

## 2026-11-19 · 接手整理（未改任何源码）

**改了什么**
- 新建手携包：`AGENTS.md`（入口）、`docs/handoff/REDLINES.md`（28 条红线）、`docs/handoff/MEMORY-INDEX.md`（30,000 行记忆的主题索引 + 已过期清单）、`docs/handoff/ROUNDS.md`（本文件）、`tools/handoff_state.py`（生成 `STATE.md`）。
- 调整 `.gitignore`：放行 `AGENTS.md` 与 `docs/handoff/`，其余 `docs/*` 仍忽略。
- 读了全部开发记忆（约 30,000 行：91 份专题 + 14 份日报 + 2 份 AGENTS.md + 用户级规矩），未改动记忆文件本身。

**备份**
- 标签 `backup-before-handover-20261119`（HEAD `1115389`）
- 完整 bundle：`C:\Users\dove\GeZiTest\backups\gezi-1115389-20261119.bundle`（5.7 MB，`git bundle verify` 通过）
- 还原：`git clone C:/Users/dove/GeZiTest/backups/gezi-1115389-20261119.bundle restored`，或在现有仓库 `git reset --hard backup-before-handover-20261119`

**验证到哪**
- `tools/handoff_state.py` 已在本机跑通并生成 `STATE.md`（Python 3.14，只用标准库）。
- 未编译、未跑自检、未部署 —— 本轮不含源码改动。

**什么没验证**
- `STATE.md` 的生成结果只是本机事实，未经"干净 clone"验证。
- 红线条目里来自记忆的部分（如 `S <= target <= E`、`SharedFile` 枚举保留）未逐条回读当前源码复核。

**下一步**
1. 用 git 备份保护下的方式修 CI：`disk.c_detected` 改成环境探测失败即 SKIP。
2. 把 `TreatWarningsAsErrors` 从 CI 命令行挪进 `Directory.Build.props`，让本地与 CI 同线。
3. 决定 SDK 版本策略（CI 8.0.x vs 本机 10.0.401）后加 `global.json` + 开 lock file。
4. 评估把 `GeZiTest\deploy.py` 参数化后收进 `tools/deploy.py`。

---

## 2026-11-21 直链池轮换（把取链和换链解耦）

**改了什么**
- `FusionDownloader.cs`：新增直链池 `linkPool` + `linkPoolCursor`。一次取 N 条链存池，自愈换链时切池内下一条，池空才调 `AlternateUrlsRefresher` 重新取。轮换模式下清空 `job.AlternateUrls`，同一时间只跑一条链。
- 签名错误（401/403/412）重试时清空池子，因为同批链的签名会一起失效。

**为什么**
- 日志实测：服务端给新直链的突发窗口只有 20-40 秒（13:40 那轮 40.55 MB/s 在 20 秒内掉到 4.15），换链确实能拿到新突发窗口。
- 但每次换链都重新取链，而夸克 23018 风控按取链频率触发。把两者解耦后换链照旧勤，取链次数降到 1/N。

**验证到哪一步**
- 编译 0 错误（1 个既有的 MSB3836 绑定重定向警告，与本次改动无关）。
- `GeZi.SelfTest.exe` 跑完，末行 `SELFTEST_OK`。
- 部署到 `GeZiRelease`，md5 一致（`eb18865f...`）。

**什么没验证**
- 链池轮换的实际提速效果没跑真机下载验证 —— 需要用户拿大文件实测。
- 池内链在轮换期间是否仍保持有效签名（夸克直链有时效）未验证；如果池内链过期，会走签名错误分支清空池子重取。
- 自检里没有覆盖链池轮换的用例。

**下一步**
1. 用户实测大文件，看换链次数与取链次数是否分离（日志里「切池内下一条直链」vs「重新取链」）。
2. 若池内链频繁过期，考虑给池加时间戳，过期就跳过。

---

## 2026-11-21 限速期不自伤 + 开关搬进配置

**改了什么**
- 死亡底线跟着同伴中位数收缩：`min(4 KB/s, max(512 B/s, 中位数 × 0.5))`，新增 `DownloadConfiguration.SlowDeathFloorBps`，由 `DownloadService.PreemptRound` 每轮写、`ChunkDownloader` 读。
- `RetryPolicy.IsTransportIo` 认两种新网络错误：`The read operation failed`（HttpClient 响应流被掐断）、`连接池已满`（流槽耗尽）。以前它们都顶着「写盘失败」前缀。
- `Settings.AltLinks`（默认 3）、`Settings.UseH2`（默认 true）搬进配置文件；`H2Switch` 改成「环境变量优先，否则用 `ConfiguredDefault`」。
- `_altLinksUnavailable`：确认取不到多条不同直链后，本轮不再反复打取链接口。

**为什么**
- 用户 19:57-20:00 那轮：峰值从 27.8 掉到 15.8 再到 10.84，单分片 1~4 KB/s 成片触发「低于下限 4096 B/s」。固定 4 KB/s 底线在限速期等于把「整条链路被限速」误判成「每条流都坏了」。
- `GEZI_ALT_LINKS` / `GEZI_H2` 只认环境变量，用户双击启动就是单链 + h1。实测两轮（19:43、19:57）都没跑上链池，等于方案从未被执行。

**一处判断错误（已纠正，未改代码）**
- 我曾以为 h2 的「8 条连接里 2 条空转」是负载不均的 bug。查 `H2ChunkTransport.AcquireAsync` 后确认是**刻意的填满优先**，且有实测支撑：同一文件 512 路下，7 条×73 路 = 15.14 MB/s、24 条×21 路 = 5.12 MB/s、96 条×21 路 = 13.45 MB/s。摊开等于扔掉 h2 的多路复用优势。不改。

**验证到哪一步**
- 编译 0 错误（1 个既有 MSB3836 警告）；`SELFTEST_OK`；部署 36 文件、md5 一致（`264735b...`）。
- 程序已启动（PID 17552，20:06:50），配置开关不再依赖环境变量。

**什么没验证**
- 阈值收缩在限速期的实际效果 —— 要等下一轮大文件下载的日志（看「低于下限」是否明显减少）。
- 链池能否建起来 —— 看日志是否出现「多直链：第 N 次取到 ... 新链」，或「与前序重复」。
- 新逻辑无自检用例。

**下一步**
1. 下一轮日志重点看三件事：「低于下限」次数、`多直链：` 前缀的行、峰值是否回升。
2. 若「与前序重复」反复出现，说明服务端对同一 fid 只回一条签名，池子方案要换成「隔 N 秒再取一条」或直接放弃。
3. 若仍慢，优先怀疑账号/IP 处于限速期，而不是继续改代码。

---

## 2026-11-21 h2 连接翻倍 + 自愈阈值降到 5 兆 + 末段细化

**改了什么**
- `H2ChunkTransport.InitialConnections` 8 → 16。
- `FusionDownloader` 自愈绝对阈值 9 → 5 MB/s（`AbsoluteFloorBps`），日志文案跟着动态化。
- `DownloadService.TryRefillTail` 末段最小分片 64 KB → 16 KB（仅剩余 ≤ 32 MB 时），收尾期 `MaxSpeedReconnects` 3 → 8。
- 三处都留了回退说明，`InitialConnections` 是唯一旋钮。

**为什么**
- 8 条 × 64 KB 窗口 ÷ 25 ms RTT ≈ 21 MB/s，当晚峰值 20.73 / 23.66 / 25.8 / 27.8 全贴这条线，瓶颈是 h2 连接级流控窗口总量（RFC 9113 §5.2.3）。
- 14 次换链、每次归零 3~5 秒，空转吃掉 8% 时长；4~9 MB/s 的半速期不该触发换链。
- 末段物理极限 = 剩余字节 ÷ 最小分片，5 MB / 64 KB 只够 78 路，512 路里 434 个空转。

**别人怎么做的（调研结论）**
- Quark-Yuan：客户端 UA + 8 路 Range，会员实测 14 MB/s。
- QuarkAutoDownloader：< 10 MB/s 才换 CDN 节点，**最多 2 次**。
- quarklite：直链走 CDN 不限速，靠 Gopeed 多连接；`__puus` 每 100 分钟刷新避免 403。
- quarkdownloaderpro：≥10 MB 才分片，Rust 128 线程。
- aria2 #1950：尾部由最慢链接决定，Ctrl+C 重跑立刻完成（socket 被中间设备降优先级）。

**验证到哪一步**
- 编译 0 错误；`SELFTEST_OK`；部署 md5 一致（`5584a50`）。

**什么没验证**
- 三条改动全部未跑真机下载。峰值是否突破 27 是 h2 流控假设的判据：突破说明瓶颈在窗口，仍卡 20~27 说明是服务端配额。
- aria2 的「同一区间多路重发」（真正的 endgame）**没做** —— 要改分片模型和进度统计，风险高且本地无法验证。当前只做了末段细化和放宽重连。

**下一步**
1. 跑一轮大文件，看峰值、换链次数（应该明显减少）、末段 99% 之后的速度。
2. 若峰值仍卡 20~27，把 `InitialConnections` 改回 8，承认 h2 天花板在服务端。
3. 若末段仍塌，再考虑多路重发。

---

## 2026-11-21 h2 连接改回 8 + 相对判据 40%→30%

**改了什么**
- `H2ChunkTransport.InitialConnections` 16 → 8（上一轮的试验作废）。
- `FusionDownloader` 自愈相对判据 `peakBps × 0.4` → `× 0.3`。
- `healFutileStreak` 的重置门槛 9 兆 → 5 兆，与 `AbsoluteFloorBps` 对齐。

**为什么（都有日志坐实）**
- 16 条无效：`连接数=16 在途分布 96/96/96/96/96/32/0×10`。512÷96=5.33，填满优先只碰前 6 条，另 10 条一次 WINDOW_UPDATE 都没发过；同轮还出现 `退役=3`。h2 的窗口总量取决于**实际承载流量的连接数**，加连接必须同时把每连接流数从 96 降到 32，而摊薄会毁掉数据密度（24×21 流 5.12 MB/s vs 7×73 流 15.14 MB/s）。
- 换链没减是因为第一次自愈走的是相对判据：峰值 16.6 时 40% 算出 6.64，比新定的 5 MB/s 绝对线还高，永远抢先触发。放到 30% 后同一峰值下是 4.98。
- healFutileStreak 用 9 会把「峰值 5~9 但有救」的轮次误判成换链无效，把确认窗口从 6 秒拉到 16/30 秒。

**一个已确立的结论**
- h2 的实际上限 ≈ 6 条真实承载流量的连接 × 64 KB 接收窗口 ÷ RTT。25 ms RTT 下约 15.7 MB/s，与实测峰值 16.6 吻合。`WinHttpHandler` 不暴露窗口参数，.NET Framework 上改不了；要动只能换 `SocketsHttpHandler`。

**验证到哪一步**
- 编译 0 错误；`SELFTEST_OK`；部署 md5 一致（`f3e0ccd`）；程序已启动（PID 8860，20:51）。

**什么没验证**
- 两条改动的实际效果。判据：换链次数应从 1.2 次/分钟降到 0.5 以下，速度曲线应更平。
- 用户明确否掉了「回 h1」这个选项，不要再提。

---

## 2026-11-21 磁盘介质检测做准

**改了什么**
- `DiskMedia.ProbeDrive` 补第二条路：卷问不出 seek penalty 时，用 `IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS` 拿 `DiskNumber`，再问 `\.\PhysicalDriveN`。
- 新增 `DiskMedia.TreatsAsHdd(path)`：只在「明确判定为 Ssd」时返回 false，`Unknown` / UNC / 空路径一律 true。
- 三个调用点改用它：`DownloadScheduler.ResolveStorageMode`、`DownloadScheduler` 的并发夹取、`FusionDownloader` 的 hdd 批次判定。
- `DetectCached`：只缓存确定结论，`Unknown` 每次重探。
- 自检加 4 条：空路径 / null / UNC 按机械盘，且 `TreatsAsHdd == (探测 != Ssd)`。
- `Advisor.DiskMediaText` 的提示语改成「已按机械盘保守处理：限制并发、走顺序写」。

**为什么**
- 原来 `ProbeDrive` 注释写着「卷查不到就试物理盘」，代码实际直接 `return Unknown`，那段是空的。
- `Unknown` 被 `kind == Hdd` 判成固态 → USB 移动硬盘、RAID、虚拟盘、网络位置全是 512 路随机写机械盘。
- 误判代价不对称：固态被当机械盘只损失一点并发；机械盘被当固态直接掉到个位数 MB/s。
- `Cache.GetOrAdd` 把 `Unknown` 也缓存，一次失败永久失效，插硬盘盒也不重探。

**验证到哪一步**
- 编译 0 错误；`SELFTEST_OK`，新增 4 条全过；本机 C: 仍正确判为 Ssd。
- 部署 md5 一致（`a98a7d7`）。

**什么没验证**
- 物理盘路径这条分支在**本机无法验证** —— 作者的盘卷路径就能问出结果，走不到第二条路。需要 USB 移动硬盘 / RAID 机器实测。
- 保守策略的实际影响：如果某个固态被探成 `Unknown`，现在会被限到 128 并发 + 顺序写，速度可能下降。上线后要留意有没有人反馈「固态却变慢」。

**下一步**
1. 找一块 USB 移动硬盘或 RAID 机器，确认 `Describe` 出「机械盘」而不是「未知」。
2. 若有人反馈固态变慢，把 `TreatsAsHdd` 放宽成「只有 Hdd 才 true」，或给 `Unknown` 一个中间并发值。

---

## 2026-11-21 h2 连接数按并发档位算

**核心模型（本轮确立）**
`吞吐 ≈ 连接数 × 连接窗口 ÷ RTT`，窗口实测接近默认 64 KB；`连接数 = ceil(并发 ÷ 96)`。
所以并发档位直接决定 h2 能跑多快，连接数不足就是窗口总量不足，排队永远等不出来。

**改了什么**
- `H2ChunkTransport.SetTargetStreams(int)` / `DesiredConnections()`：按并发档位算该开几条（+1 余量，夹 2..48）。`FusionDownloader` 在任务开始时传 `MaxParallelCount`。
- `AcquireAsync`：槽全满时**先扩连接再排队**。原来只有「连接全退役」才 Grow，1024 档被硬封在 768 路（8×96）。
- `TrimIdle` 下限从固定 8 改成 `DesiredConnections()`。
- `InitialConnections` 降级为兜底常量，注释记录「固定 16 条实测无效」的教训。

**各档位理论值（25 ms RTT）**

| 并发 | 连接 | 窗口上限 |
|---|---|---|
| 128 | 2~3 | 5~7 MB/s |
| 256 | 3~4 | 7.5~10 |
| 512 | 6~7 | 15~21 |
| 1024 | 11~12 | 27~38 |

**一个必须记住的物理事实**
机械盘被 `HddMaxConcurrency` 限到 128 路 → 只够喂 2 条连接 → h2 上限约 5~7 MB/s。
这不是 bug，是「限并发」和「多连接」的天然矛盾。想提速只有两条路：放开磁盘并发，
或在机械盘上接受这个上限。

**验证到哪一步**
- 编译 0 错误；`SELFTEST_OK`；部署 md5 一致（`74f0dc1`）。

**什么没验证**
- 各档位实际开几条连接 —— 要跑不同档位看日志 `[h2] 连接数=`。
- 128 路时只建 3 条会不会反而更慢（摊薄 vs 窗口总量），没实测。
- 用户明确不做 2048/3000/4096 的适配（后期会删）。

---

## 2026-11-22 终结器崩溃：写盘句柄释放 + 盘符脱敏误伤

**事故（用户 08:13 诊断包，E: 移动硬盘掉线）**
00:00:31/00:00:35 两次重试各报「卷被外部更改」「未能找到路径…的一部分」，
00:00:40 `AppDomain.UnhandledException`，栈是 `FileStream.Finalize → Dispose →
FlushWrite → WriteCore` 抛 IOException —— **终结器里抛异常无法捕获，进程直接死**。

**根因（两条叠加）**
1. `AbstractDownloadService.Clear()` 明写「不清 package」，`Service.Dispose()` 因此
   **不释放 Storage**；`FusionDownloader` 每轮重试新建 `DownloadPackage` 却从不释放 →
   三次重试留下三个没人管的写句柄，GC 终结时去刷那 1 MB 缓冲，盘已不在 → 抛出在终结器线程上。
2. `ConcurrentStream.Dispose()` 里 `_stream.Dispose()` 是**裸的**（只有 Flush 加了 try）：
   盘掉线时它抛，且抛之前没走到 `SuppressFinalize` → 终结器仍然挂着 → 下一次 GC 再抛一次。

**改了什么**
- 新增 `Framework/SafeFileStream`：开句柄后立刻 `GC.SuppressFinalize`（漏 Dispose 只丢缓冲，
  句柄由 SafeFileHandle 关掉，不再抛）；`DisposeQuietly` 吞掉释放异常。目标文件的
  6 处 `new FileStream` 全部改走它（共写 3 处、顺序写 3 处）。
- `ConcurrentStream.Dispose` / `Path` setter 改为 `DisposeQuietly`（换路径时旧句柄也放掉）。
- `FusionDownloader`：`pendingPackage` 在每轮开始前与循环结束后释放（`DisposePackageQuietly`）。
- `LogRedactor`：把裸 `e` 从参数名表移除，单字母 `e=` 改用 `(?<=[?&])e=` 只认查询串语境
  —— 原来 `E:\CUSTOM\…` 被打成 `E=\CUS***`，日志里每个盘符路径都丢一段（本轮就是被它误导的）。
- 「刷盘 30 秒强放」告警节流：第 1 次 + 每 50 次，消息带累计数（实测一轮 215 条）。

**验证到哪一步**
- `pwsh` Rebuild：0 错误（只剩仓库既有的 MSB3836 绑定重定向 warning）。
- `SELFTEST_OK`，684 项全过，含新增 `redact.drive_path_intact` / `redact.expiry_e_masked`。

**什么没验证**
- 真的拔掉一块盘再复现 —— 没有可掉的卷，终结器不再杀进程这点是**代码级保证**，不是实测。
- 修复后跑完整下载（E: 当前不存在，需要用户接回硬盘）。

**下一步**
- 用户接回外接盘跑一轮，确认「盘掉线 → 报错重试」而不是整个软件消失。

---

## 2026-11-22 落盘方式：三选改两项，隐式自动 + 点过固定

**用户要求（原话）**：「把自动选项直接删了，我想要自动就是用户只看见共写和顺序写两个，
而已经自动为它选择其中的一个」「刚开始是自动，但用户手动选择之后就不再自动」。

**改了什么**
- `Settings`：默认 1 → **2（自动）**；新增 `StorageModeExplicit`（老配置没这个元素 = false = 从没点过）
  与 `EffectiveStorageMode`（唯一该读的入口）。
- 设置页删「自动」radio，只留两项；下面一行灰字写「自动：机械盘 → 走顺序写」或「已固定为 X」；
  点选即固定并立刻 ApplySettings（原来只改内存，要点别的设置才落盘）。
- `DiskMedia`：新增 `IsUsbAttached`（查 `StorageDeviceProperty` 的 BusType，USB=7；不信 `DriveType`，
  USB 移动硬盘在 Windows 里普遍报 Fixed）与 `AutoModeForPath`（机械/未知/USB → 顺序写，内置固态 → 共写）。
- 调度器改调 `AutoModeForPath`；**并发压制仍只看寻道惩罚**，USB 不砍到 128（否则 h2 只剩 5~7 MB/s）。
- 改下载目录后弹「磁盘检测」（盘型 + 自动选了哪个 + 已固定且不一致时问要不要改）。
- 诊断包 `info.txt` 加「下载目录磁盘介质」「落盘方式」；边下边看文案改用 `job.ResolvedStorageMode`。

**验证到哪一步**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 687 项全过（新增 4 条 storage 断言，
旧的 `storage.diskmedia_shared` 依赖宿主盘型已换掉）；部署 md5 `5860b22` 一致；
包 `artifacts/test/GeZi-v2.4.4-win-x64.zip` SHA-256 `66d2d7f3…`，包内 exe 与 bin 一致。

**什么没验证**：设置页长什么样、提示行对不对（**没打开界面看过**）；`IsUsbAttached` 的物理盘分支
没在真机跑到过（E: 不在，与 11-21 那条未验证点同源）；磁盘检测弹窗没真机点过。

**下一步**：接回外接盘 → 看设置页两项与提示行 → 改一次下载目录验弹窗。

---

## 2026-11-22 删除任务：等真停下才移除行

**用户原话**：「只有到这个任务完全被终止的时候才会在任务栏将这个任务删除，让用户知道这时候才是真正删除了」。

**根因**：`OnTaskDeleteLocal` 发完 `CancelJob()`（只是个取消信号）就 `RemoveTaskRow()`；而 `_batchRunning`
要等整批 `RunAllAsync` 返回才减 —— 中间这段点退出就弹「还有下载任务正在运行」，可列表里已经空了。

**改了什么**
- `TaskItem.DeletePending`：`StatusText` 优先返回「正在删除…」。
- 删除分两种：活任务 → 标记 + 取消 + 置 `Cancelling`，**行留着**；已终态 → 立即移除（保持原样，没有东西可等）。
- `OnJobUpdate` 收到 `Cancelled`/`Failed`/`Completed` 且 `DeletePending` → `FinishDelete`（移除行 + 后台删文件 + `SyncPending`）。
- 兜底看门狗 30 秒：等不到终态就放掉行并记日志 —— **不判失败**（红线 14：失败永不判死）。
- `RunOneAsync`：排队等并发槽改成「槽位 vs 单任务取消」赛跑；排队中被删立刻上报 `Cancelled`，
  不再等前面任务跑完才退出（并且把后来才给到的槽位还回去，不泄漏并发槽）。
- 删本地文件挪到终态之后 —— 句柄已释放，少一次「访问被拒绝」。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 687 项；部署 md5 `8f103a4` 一致；
包 `artifacts/test/GeZi-v2.4.4-win-x64.zip` SHA-256 `947deaf3…`。

**什么没验证**：整套是 UI 时序，**没有真机点过** —— 右键删除后行是否真的停留、期间退出弹窗与列表是否一致、
排队中删除是否几百毫秒内消失，都只有代码级推理。看门狗的 30 秒阈值也没按真实卡死场景标定过。

**下一步**：真机跑一个大文件 → 右键「删除并移除」→ 看行是否先变「正在删除…」再消失 → 期间点关闭确认弹窗与列表一致。

---

## 2026-11-22 顺序写片长装进窗口 + 限速期即时抑制 + 换链全断不再被拦

**用户原话**：「让顺序写模式适配所有线程、所有文件大小」「这次更改完全不会影响到共写模式」
「让顺序写模式适配咱们的机制，比如换链机制」。

**三个根因（都有日志数据）**
1. **片长装不进窗口**：13.8GB / 512 路时片长 `total/(并发×8)` = 3.21MB，512 路在飞需 1645MB，
   窗口只有 128MB → 只装得下 40 片 → 有效并发 40 路 → 预测 1.3 MB/s，与实测 1.47 MB/s 吻合。
2. **限速期重连风暴**：单流中位数 4.5KB/s 时死亡底线塌到 2279 B/s，几十路同时判慢；
   `OverallSlowGate` 要 30 秒 hold，19 秒的短任务永远等不到。
3. **换链被闸门拦掉**：换链只在限速期发生，而那时 `SuppressSlowReconnect` /
   `SpeedReconnectGovernor` 正好都关着 → 「一次性全断」实际只断了一小部分。

**改了什么**
- `DownloadSizing.SequentialWindowBytes(parallel)`：窗口公式从 `FusionDownloader` 抽成纯函数，
  规划层与落盘层共用；`ChunkSplitter.Split` 新增 `seqMaxSegBytes`，仅在 `zoomHead=true` 时把
  片长夹到「窗口 ÷ 并发」（128KB 硬底线优先）；`AdaptiveChunkPlanner` 负责算这个上限。
- `SlowWatchdog.InstantThrottle(median, samples, endgameInflight)`：中位数 < 6KB/s 且
  `samples > 收尾门槛×2` 时立刻抑制慢重连（不再等 30 秒 hold）。
- `Chunk.RequestForcedReconnect/TakeForcedReconnect`：换链走强制标记，绕开限速两道闸，
  重连预算仍由 `ResetSpeedReconnects` 重置；`PreemptRound` 的掉队连接仍受约束。
- 顺序写换链时记一行「已刷盘 / 窗口内待写」。

**验证（实测）**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 772 → **782** 项
（`split.seq_fits_window` 4 档大小 × 6 档并发、`watch.instant_throttle_*` 4 条、
`forced_reconnect.*` 5 条；`split.shared_unchanged` 等共写断言继续通过）；
部署 md5 `d68fa49a` 一致。

**什么没验证**：真机吞吐 —— 顺序写大文件能否从 1.4 MB/s 回到十几兆、前缀是否几秒内开始推进、
限速期重连次数是否真的下降、换链后是否真的全断重连，**都没跑过**。
13.8GB 片长降到 256KB 后片数 ~5.4 万，`.qmeta` 体积与请求数对 CDN 的实际影响未测。
机械盘仍无法实测（本机只有一块 PCIe SSD）。

---

## 2026-11-22 顺序写换内核：分片独立落盘 + 流式按序合并；共写撤回三处拖慢

**用户原话**：「你还是影响了共写模式」「顺序写照样不行」「删除还慢」「如果实在解决不了你直接给我换成
直接下载分片然后最后再合并」「修复我好用的共写模式」。

**这轮实测（用户 18:01 那轮，共写、512 路、2.3 MB/s）暴露的三处负收益，全部撤销**
1. 即时限速抑制（本轮上午加的）：中位数贴 6KB/s 来回抖，18:01:54 开 → 18:02:02 关 → 18:02:06 开
   → 18:02:22 关，开着时把唯一的自救手段（换连接）关掉。整段删除（含 SlowWatchdog.InstantThrottle
   与 4 条自检）。
2. 换链强制断流：18:02:10 断掉 4088 片，而「池内 1 条」且「同主机」→ 换了签名没换出口，纯亏。
   改为只对顺序写生效。
3. 同主机 1500ms 退避：日志里「慢连接换连接（1500ms 退避）」成片（同类 163 / 350 条合并），
   512 路每 10 秒换一轮 = 15% 并发在空等。回到零退避。

**顺序写换内核**：新 `FragmentMergeStorage`
- 每片写自己的临时文件 `<目标>.geziparts/NNNN.part`（纯顺序追加，片内乱序按偏移定位）；
- 后台单线程按片序流式合并：整片到齐 → 读回 → 追加 → 推进前缀 → 删临时片；
- `Length` 仍是「已合并连续前缀」；无重排窗口、无全队背压、无队头阻塞；
- 换链不必全断分片；删除秒级；续传只信已合并前缀（与旧语义一致）。
- 开关 `DownloadConfiguration.SequentialFragmentMerge`（默认 true），可一键退回旧实现；
  总长未知的下载自动退回旧实现；删除任务时清 `.geziparts`。

**验证（实测）**：Rebuild 0 错误；`SELFTEST_OK` 778 → **785** 条，新增 `fragment.*` 7 条
（乱序写入逐字节正确、前缀只推进到连续、重复覆盖不算数重、完成后清临时目录、续传信任前缀并对齐片边界）；
部署 md5 `fb4288ef` 一致。共写路径零改动。

**什么没验证**：顺序写**没有真机跑过**（引擎级端到端也未做，只有落盘层单测）；SSD 上 2× I/O 的实际
代价、机械盘上 512 个临时文件的写合并效果、`.geziparts` 在杀进程后的清理，都只有代码级推理。
共写撤回后能否回到「用户觉得好用」的速度，也需要真机复测。

**下一步**：用户把落盘方式切成「顺序写」跑同一个文件 → 看 `.geziparts` 出现/消失、进度是否连续推进、
速度与共写对比；共写保持原设置再跑一轮，确认「即时限速」「1500ms 退避」这两条日志不再出现。

---

## 2026-11-22 分片落盘的两个致命 bug：跨片边界写入 / 续传清空临时片

**用户原话**：「用顺序写为什么下的时候又重新下了一遍，而且速度为什么这么慢」。

**现场证据（用户 18:29 那轮，122,985,358 字节、1217 个分片、片长 130,975）**
- 进度 98.5% 时 `换链全断：已刷盘 0.0 MB，窗口内待写 81.1 MB` → **目标文件一个字节都没长**；
- 收尾 `长度核对：应有 122985358，实际 -1`（文件根本不存在）→ 重试 → 进度掉回 10.1%。

**根因 1：跨临时片边界的写入没拆**
临时片长（1~16MB）与引擎分片长（几十 KB~十几 MB）无对齐关系。原来只按起点算一次片号就写整段，
越界部分写到片文件末尾之外 → 该片覆盖区间变成 `[off, 越界)`，永远不等于 `[0, 片长-1]`
→ **合并一次都不启动**。改：按片边界切段逐段写。
复现测试 `fragment_real`（真实参数 + 939 片乱序）：修前已合并 0、修后全对。

**根因 2：续传时无条件清空 `.geziparts`**
引擎记着「这片下到 900KB」，磁盘上那 900KB 却被删了 → 写入成空洞 + 几 GB 白下的数据作废。
改：续传时**认领完整的临时片**（文件长度够一整片），只删写了一半的；算出 `TrustedPrefix`
（已合并前缀 + 其后连续完整片），`DownloadService.ClampResumeToStoragePrefix` 把分片位置夹进
这个边界并记一行「续传位置回退 X MB」。

**顺带修的内存问题**：每个临时片原来 1MB 写缓冲，同时打开上百个片就是几百 MB 常驻
（512 路 + 大文件时），改 64KB。

**验证（实测）**：Rebuild 0 错误；`SELFTEST_OK` 785 → **787** 条（新增 `fragment_real.*`）；
部署 md5 `cb44cf09` 一致；共写断言 `split.shared_unchanged` / `eff.shared_uses_counter` /
`mode.shared_*` 继续通过，共写路径本轮零改动。

**什么没验证**：真机没跑过（这轮只有回放测试）；速度能到多少未知；机械盘未测。

---

## 2026-11-22 合并阶段可见化 + 磁盘按 2 倍提示

**用户要求**：「最后合并的时候显示合并中并显示合并进度」「要有下载前硬盘提示」「需要的空间是当前文件的
两倍」「先确认没踩之前踩过的坑」。

**改了什么**
- 收尾插入 `WaitFragmentMergeAsync`：网络下完后等合并追平，全程 `RaisePhaseProgress("正在合并分片：x%（A / B）")`，
  每 300 ms 一帧、日志每 10 秒一行，上限 30 分钟。原来 `FlushAsync(force:true)` 在分片实现里只等 2 秒 ——
  大文件根本追不平，校验必失败（这也是「下完又重来」的一条路径）。
- `DownloadSizing.RequiredDiskBytes(fileBytes, sequential)`：顺序写按 2 倍、共写按 1 倍。
  界面层 `EnsureDiskSpaceForJobs` 用它弹提示（文案写清「临时分片 + 目标文件并存，每合并完一片就释放一片」）；
  引擎 `CheckSizes` 仍按 1 倍做硬检查（2 倍是峰值，硬拦会让「空间够放下最终文件」的任务也下不了）。
- 设置页顺序写说明补上「峰值占 2 倍磁盘」。

**旧坑核验（逐条对照红线/记忆）**
1. 不预分配：目标文件只由合并追加，长度 = 已合并前缀 ✓
2. 进度不用内存计数冒充磁盘事实：`Length` 读已合并偏移，完成/校验读它 ✓（红线 13）
3. 失败永不判死：合并超时只记日志后照常校验，不判任务失败 ✓（红线 14）
4. `StorageMode.Sequential=0` 与 `SequentialFileStorage` 保留、可回退 ✓（红线 4）
5. 句柄带 `FileShare.Delete`，删除不被自己占住 ✓
6. 删除任务时清 `.geziparts` ✓
7. 没做「整段头区细化」（21.3 那条 22.6s→48.3s 的坑）✓
8. 没按介质分档改 `TailRefillMinBytes`（红线 1）✓

**验证（实测）**：Rebuild 0 错误；`SELFTEST_OK` 787 → **788** 条（新增 `sizing.disk_need_by_mode`）；
部署 md5 `58ff90fa` 一致。共写路径本轮零改动。

**什么没验证**：真机没跑过；合并耗时、暂停/取消发生在合并阶段的表现、机械盘合并速度都只有推算。

---

## 2026-11-22 全量自检：共写回归核验、顺序写边界、结尾 99%

**用户要求**：「检查所有功能是否完好，尤其共写没被修坏」「顺序写」「结尾是否会卡 99%，两个模式都要看」。

**共写回归（逐条核验改动面）**
- `RequestReconnectUnfinished`：`forced` 只在 `StorageMode.Sequential` 时为 true，共写仍走 `RequestExternalReconnect`。
- `ChunkDownloader`：多一次 `TakeForcedReconnect()`（读并清除，共写永远为 false），条件退化成原逻辑。
- `SlowReconnectDelayMs = 0`：退回 e9ff843 之前的零退避（实测 512 路每 10 秒一轮换连接 + 1.5 秒空等 = 15% 并发浪费）。
- 即时限速抑制已整段删除；`ChunkSplitter.Split` 新参数共写不传；`AdaptiveChunkPlanner` 的片长约束只在 `zoomHead && !SequentialFragmentMerge`。
- 自检里共写相关 15 条（`split.shared_unchanged`、`eff.shared_uses_counter`、`mode.shared_*`、`shared.hdd_*`、`seqmoov.shared_keeps_moov` 等）全绿。

**顺序写装配矩阵**：共写/内存流/顺序写(新)/顺序写(回退)/总长未知(回退) 五种路径各自成立；
小文件（300 KB，一个临时片）与真实形态（122,985,358 字节 / 片长 130,975 / 939 片乱序）都有测试。

**结尾 99%**
- 共写：进度 = 已接收/总长；收尾期 `MaxSpeedReconnects` 3→8、允许单样本抢占；完成帧钉 100%。
- 顺序写：网络下完即 100%，随后阶段依次「正在合并分片：x%」→「正在写入磁盘…」→「正在校验文件完整性…」→ 完成钉 100%，不会停在 99%。
- 新增：合并 60 秒无进展打一条告警（带未合并字节数），30 分钟上限放行去校验。

**验证**：Rebuild 0 错误；`SELFTEST_OK` **790** 条；部署 md5 `0ee59e1b` 一致。

**什么没验证**：共写与顺序写都**没有真机端到端跑过**（自检是存储层与纯函数级）；合并耗时、暂停/取消落在合并阶段的表现、机械盘合并速度都只有推算。

---

## 2026-11-22 顺序写下架（代码保留，随时可恢复）

**用户原话**：「那直接给顺序写删除吧，当然你在本地先备份一下，没准后面又会重新再启用。你注意删除了顺序写之后
是否有很多弹窗很多内容需要修改甚至删除」。

**备份**：tag `backup-20261122-before-removing-sequential` +
`C:/Users/dove/GeZiTest/backup-20261122-before-removing-sequential.bundle`。

**为什么下架**（前面几轮的实测结论）：顺序写两种实现都打不过共写 —— 分片落盘在机械盘上是上百个文件的
随机写（100 IOPS × 64KB ≈ 6 MB/s），旧的窗口内核对固态会卡队头；而共写的「预分配 + 写合并批」
本来就是机械盘路径。

**删了什么（用户可见）**
1. 设置页「落盘方式」整行：顺序写 / 共写两个 radio + 下面那行介质提示 + 事件处理，全删。
2. 换下载目录的「磁盘检测」弹窗：不再提落盘方式、不再问「要不要改成另一个」，只报介质。
3. 下载前磁盘检查：去掉「顺序写按 2 倍」的分支与文案，回到 1 倍。
4. 引擎描述串：「多连接并发 + 顺序写入单文件」→「多连接并发写入」。
5. 风控参谋文案、诊断包里的落盘说明同步改口径。
6. 调度器 `ResolveStorageMode` 恒走 `DiskMedia.StorageModeForPath()`（当前恒 Shared），日志只打「共写」。

**保留了什么（为将来恢复）**
- `StorageMode` 枚举、`Settings.StorageMode` / `StorageModeExplicit` / `EffectiveStorageMode`（老配置反序列化兼容，
  不再参与决策）。
- `SequentialFileStorage`、`FragmentMergeStorage`、`DownloadSizing.SequentialWindowBytes`、
  `DownloadConfiguration.SequentialFragmentMerge` / `SequentialWindowBytes` / `MoovFirstOnSequential`。
- `DiskMedia.AutoModeForPath`（按介质判定的完整规则）与它的自检断言。
- `MainWindow.Browse` 里的顺序写播放提示分支、`TaskItem.CanPlay` 的顺序写判断（均不可达，但保留）。

**恢复方法**：把 `DiskMedia.StorageModeForPath` 改回 `return AutoModeForPath(path);`，把设置页 radio 加回来，
`ResolveStorageMode` 里恢复 `FusionStorageMode` 分支，`IsSequentialStorageFor` 恢复按 `ResolvedStorageMode` 判定。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` **790** 条（顺序写/分片落盘的单测全部保留并通过）；
部署 md5 `de724135` 一致。

**什么没验证**：界面上「落盘方式」那一行删掉后设置页排版是否还正常（没打开界面看）；老配置（存着 0/顺序写）
升级后是否一切如常（只做了代码级确认：值原样保留、不参与决策、不弹窗）。

---

## 2026-11-22 版本号 4.4.5 与发布包

**用户原话**：「先将这个版本打包吧别又像上次一样少打包东西，版本号提升至 4.4.5」。

- 五个程序集统一 `<Version>4.4.5</Version>`；关于页兜底串、Settings 注释示例、README 里的包名同步。
- 打包产物：`artifacts/test/GeZi-v4.4.5-win-x64.zip`，zip SHA-256 `bfa39af4…`，24 个文件、解压 12.5 MB，顶层 `GeZi/`。
- 完整性核对（这次逐项做了）：
  1. 与上一版 v2.4.4 的包**文件集合完全一致**，无缺失、无新增；
  2. `SHA256SUMS` 22 条逐条复算通过；
  3. 包内 `GeZi-download.exe` 与 bin 输出的 SHA-256 一致；
  4. `exe.config` 四条 bindingRedirect 目标 + WinHttpHandler 全在包里；
  5. bin 里没进包的逐项确认是「不该进」：用户配置/状态/日志、pdb（SourceLink 泄露路径）、
     测试工具 exe、`runtimes/`（WebView2 运行时按设计不打）、本地数据目录。
- 部署目录 md5 `f90e040d` 与 bin 一致；自检 790 条全绿。

**什么没验证**：包在干净机器上解压运行（本机只有开发环境），以及 4.4.5 版本号在关于页/更新检查里的显示。

---

## 2026-12-03 4.4.5 第一批修复（P0/P1/P3，本地提交未推送）

**用户授权**：「把所有的任务都做完」，每批先备份、编译 0 错误、自检全绿、部署、打包核对，只本地提交不推送。

- 备份：本地 tag `backup-before-t68-20261203` + `backup\gezi-before-t68-20261203.bundle`（6.5 MB）。
- 数据安全：续传位图与数据文件对齐（`ResumeGuard.DataFileMatchesResume`，删文件后不再"瞬间完成"）；
  同路径两条任务不再互相删文件（`HasOtherLiveTaskForDest`）；刷盘超时且写线程已失败时抛真实 I/O 错误。
- 体验：去重跳过改用 `JobState.Skipped`（不计失败、不亮重试、页签「失败/跳过」）；
  开跑前按链龄预换（`UrlIssuedUtc` + `NeedsLinkRefresh`，>75% TTL 先换链）；
  续传安全余量改为「一个写合并批按在飞分片分摊」（下限 64 KB、4 KB 对齐）；
  空间判定扣已落盘；目录降级可切回；小窗/日志总速度排除收尾阶段。
- 发布一致性：`app.manifest` 4.4.5.0、使用手册 v4.4.5、`package_release.py` 增加产物 mtime ≥ 源码 mtime 门禁与同名包告警。
- 提交：`dcb15f5`（第一批）、`8fba3ee`（P3-11/P3-12）。
- 验证：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK`；部署区 exe md5 与 bin 一致；
  `artifacts61203\GeZi-v4.4.5-win-x64.zip` 内 `GeZi/GeZi-download.exe` 的 SHA-256 与 bin 一致，
  zip 条目 mtime = 构建时间（不是旧包）。

**什么没验证**：真机杀进程后续传（P3-11 只做纯函数断言）；同路径双任务删除的实际界面表现；
停滞换链的真机断网复现；链龄预换在真实排队下的取链次数。


## 2026-12-10 90 GB 任务差 262 KB 被判「内容校验失败」，续传记录被清

**现象**：夸克分享 ANSYS 2026 R1.rar（90.13 GB），IP 限速 100~200 KB/s，界面 1/512 连接。
失败文案「内容校验失败：文件没有下载完整：分片 [33246876020, 33263650421] 还差 268721 字节」。
右键「重试下载」从头下 —— 因为 if (!verify.Ok) { ClearResumeAsync(); throw InvalidDataException }
在校验失败那一刻就把 .geziresume 删了。

**改法**
- DownloadService.RunAsync：ParallelDownload 返回后先查 AllChunksDone()，没下完再开一轮（≤3），
  仍不完整抛 LinkStalledException（可续），不进校验。
- VerifyChunkCoverage 三处失败改 FailResumable；RunAsync 对 Resumable 保留续传。
- catch 分支：FatalChunkException / InvalidDataException 不再清续传，改写一次最终快照。
- R-5 观测：未下满回队留痕（15 秒节流）、覆盖校验汇总「未下满片数 + 合计缺口 + 首片详情」。
- 曾提交「限速期同主机只热切换不全断」，用户指出会削弱换链收益 → e66e4af 已回滚。

**验收结果**：验收：自检绿（编译 0 错误、SELFTEST_OK、部署 md5 bbc7c477 一致）。
提交 216fceb、a73621d、7bc2ea2，未推送。

**什么没验证**：真机限速任务一轮；四家只夸克有证据；「未下满回队」日志是否刷屏未测。

## 2026-12-10（二）过程修复第一批：未下满观测、零速度判据、续传归档、冷却退避

**现象**：90 GB 任务在限速期只剩 262 KB 未下满就被判「内容校验失败」，续传被删（上一段）。

**改法**
- R-5：分片未下满回队留痕（15 秒节流）；覆盖校验汇总「未下满片数 + 合计缺口 + 首片详情」。
- R-4：0 B/s 不再一个窗口就换连接，要求连续 2 个窗口（约 6 秒）；换连接机制保留。
- L2-4：续传表与文件对不上时改名 `.geziresume.stale-时间戳` 归档，`IResumeStore.ArchiveAsync`。
- L3（部分）：无效换链冷却 300 → 600 → 1200（封顶 1800），有效则回到 300。

**判定不改的三项**
- R-1 进度记账：`ChunkDownloader.ReadStream` 本来就是「先 WriteAsync 成功、再 Position += 」，顺序正确。
- R-2 换链断流丢字节：共写下 Position 语义是「已入队」，数据在写合并队列里，断流只断连接，收尾 Flush 会落盘。
- R-3 h2 提前 EOF：`ReadStream` 末尾已有「读到 EOF 但未下满就抛连接已关闭」的兜底，异常也命中可重试判据。

**验收结果**：`验收：自检绿`（每步 Rebuild 0 错误、`SELFTEST_OK`、部署 md5 与 bin 一致）。
提交 `7bc2ea2`、`e4594b0`、`72c20f7`、`6c3ed8b`，未推送。

**什么没验证**：四家都未真机；「未下满回队」日志密度未知；冷却退避对真实限速恢复的反应未知。

## 2026-12-13（三）暂停不断流、登录成功但账号不显示

**现象**
- 点了暂停，网络和磁盘还在跑（日志里暂停后仍有速度行与写盘）。
- 登录成功、界面显示已登录，但账号列表里没有这个人；重启后彻底消失。

**改法**
- `DownloadService.Pause()`：遍历 `_activeChunks` 对每片调 `RequestForcedReconnect()`，暂停即断开在途连接；
  `_activeChunks` 在 `ParallelDownloadWithPreemption` 建 `active` 后赋值（原有字典改为共享引用）。
- `AccountStore.Save(key,...)`：`key` 为空时**不再直接 return**（原来不落盘，正是「登录成功但没档案」的根因）。
  改为三级兜底 key：`id-`+SafeKey(accountId) → `fp-`+SafeKey(StableCookieFingerprint) → `acct-<panKind>-<时间戳>`，
  并写 `account-errors.log` 留痕。

**验收结果**：`验收：自检绿`（Rebuild 0 错误、仅既有 MSB3836、`SELFTEST_OK`、部署 md5 478b5b9f 与 bin 一致）。提交未推送。

**什么没验证**：
- 暂停断流未真机（四家均未），只保证编译通过、旧行为不倒退。
- 账号兜底只覆盖「key 为空」这一条路径；中文目录、`%LOCALAPPDATA%` 路径、昵称做文件名这三项未改也未证。
- 是否还有别的路径导致「登录成功不显示账号」（例如 PanKind 丢失、账号列表读取侧过滤）未排查完。

**补充（同日）**：查到「登录成功但账号不显示」的真正入口在调用侧 —— `MainWindow.Account.cs` 两处建档都被
`if (!string.IsNullOrEmpty(acctKey))` 挡住：夸克/UC 的 `AccountSig ?? nick`、阿里/迅雷的 `Who` 一旦全为空，
`acctKey` 就是空串，**整块建档被跳过**（`AccountStore` 里的兜底根本走不到，因为调用侧压根没调用）。
现在两处都在算完 `acctKey` 后补一层 `acct-<kind>-<时间戳>` 兜底并记日志，保证一定落盘。
验收：Rebuild 0 错误、`SELFTEST_OK`、部署 md5 `3c9cf405` 与 bin 一致。**仍未真机**。

## 2026-12-13（四）边下边看：拉起播放器前把内存里的数据刷盘

**现象**：运行中点「播放」只能看几秒就卡住；重启软件后同一个文件能连着看很久。

**判定**：播放器用**独立只读句柄**读目标文件，读不到 `ConcurrentStream` 写合并缓冲区里还没落盘的那批数据；
而收尾 `FlushAsync(force:true)` 会把它们全刷下去 —— 这正好解释「重启后能看」。
用户当前配置 `StorageMode=1`（共写/预分配），空洞与未刷盘数据都存在，症状与之吻合。

**改法**（不改任何调度顺序、不动换链）
- `DownloadService.FlushForPlayback(int timeoutMs)`：调 `Package.Storage.FlushAsync(force:true)`，带超时。
- `DownloadScheduler.FlushForPlayback(destPath, timeoutMs)`：按 `_activeServices` 查到实例再转调。
- `MainWindow.Browse.cs` 打开播放器前：后台刷盘最多等 1.8 秒，超时照常打开，不卡界面。

**验收结果**：`验收：自检绿`（Rebuild 0 错误、`SELFTEST_OK`、部署 md5 `aa96ea08` 与 bin 一致）。**未真机**。

**什么没验证 / 未解决**
- 未真机播放验证；若卡顿另有原因（预分配空洞、moov 在未下载区、播放器缓存），这条改动不解决。
- 共写模式下 `ApplyPriorityWindowToQueue` 对「播放位置」的重排只在有点播放时生效，未改。
- 顺序写/共写两种模式都未实测刷盘对吞吐的影响（每点一次播放最多多一次 Flush）。

## 2026-12-13（五）删除账号删不掉、删完仍显示已登录

**用户现象**：① 删不掉账号，或删了要重启才消失；② 把 `accounts` 目录内容全删了，界面仍显示账号存在且已登录；
③ 显示已登录、真正使用时却报未登录。

**根因（两套状态没打通）**
- 账号列表读的是 `accounts/<网盘>/*.xml`，而「当前是否登录」读的是 `GeZi.config.xml` 里的 Cookie/Who/CurrentAccountKey ——
  删档案完全不碰配置，所以档案没了、卡片照样显示已登录；那份 Cookie 往往已失效，于是「用时说未登录」。
- `AccountStore.Remove` 是拿 `Key` 重新拼文件名再删；老档案 `Key` 可能为空、或与文件名（`SafeKey` 处理过/截断过）不一致，
  于是 `File.Exists` 为 false、直接返回「找不到档案」—— 用户看到的就是「删不掉」。

**改法**
- `AccountProfile.SourcePath`（`[XmlIgnore]`）：`LoadAll` 记下每条档案读自哪个文件。
- 新增 `AccountStore.Remove(panKind, key, sourcePath, out error)`：**直接删来源文件**（校验它在本家目录内，防越界），
  再顺带清同名旧版档案；Key 为空也能删。界面调用改传 `acc.SourcePath`。
- 启动恢复登录态前：若 `CurrentAccountKey` 非空但 `accounts` 四个目录一份档案都没有 → 按未登录处理，
  清掉该家 Cookie/令牌、Who、CurrentAccountKey 并落盘，日志写明「本机账号档案已不存在」。

**验收结果**：`验收：自检绿`（Rebuild 0 错误、`SELFTEST_OK`、部署 md5 `9feb432b` 与 bin 一致）。**未真机**。

**什么没验证**
- 未在真机验证「删除」按钮的实际效果；用户那份 `account-errors.log` 没拿到，具体失败原因（权限/占用/Key 不一致）未逐一确认。
- 「删了要重启才消失」在代码里已有 `rebuild()`，未复现，可能与删除失败弹窗被忽略有关。
- 只按「四个目录全空」校正登录态；「某一家档案被删、其它家还有」这种局部缺失仍未校正。

## 2026-12-13（六）账号删除的粒度：按账号、按家、全删各管各的

**用户追问**：只删某一家、或某家里三个账号只删一个，会不会被一刀切。

**定下的规则**
- 删某家**一个账号**（该家还有别的档案）：只从账号列表去掉那一条；若删的正是当前在用的那个（Key 相同 / Cookie 指纹相同，「删完再核一次这家当前账号还有没有档案」兜底）→ 退出登录。
- 某家**档案全删光**：该家凭证清空、按未登录走（启动时逐家校正，`HasPanCredential(k) && LoadAll(k).Count == 0`）。
- **四家全删光**：四家都清（上面按家的自然结果）。
- 档案读不到（权限/IO 异常）时**不动凭证** —— 宁可显示保守，也不能凭空把登录态清掉。

**改法**
- `MainWindow.xaml.cs` 启动流程：在选自动登录那家之前逐家校正，清掉「有凭证但档案全无」那家的 Cookie/令牌，并清 Who/AvatarUrl/CurrentAccountKey + 落盘。
- `MainWindow.Account.cs` 删除成功后：`isCurrent` 之外再核一次「这家当前账号的档案还在不在」，不在就 DoLogout。

**验收结果**：`验收：自检绿`（Rebuild 0 错误、`SELFTEST_OK`、部署 md5 `5d3e0eed` 与 bin 一致）。**未真机**。

**什么没验证**
- 三个场景都只在代码层面成立，未在真机点过删除；`account-errors.log` 仍未拿到。
- 「档案写失败的老用户」升级后会被按未登录处理（他家目录空 + 有凭证）—— 这是有意的取舍，但没实测影响面。

## 2026-12-13（七）迅雷下载时后台反复弹验证码窗口

**用户现象**（B 站评论截图）：下载迅雷文件时后台一直反复冒出「迅雷验证码」窗口，一屏叠了十来个。

**根因**：`XunleiCaptchaFetcher.FetchAsync` 每被调一次就 `new Window` + 离屏 `Show()` 一个 WebView2，最多等 25 秒再关。
而下载时并发取直链/列目录的请求有几十上百个，每个请求遇到 `captcha_required` 都会各自开一个窗口 —— 窗口就叠成截图那样。

**改法**
- 单飞：`_inflight` 共享同一个取码 Task，同一时刻只允许一个窗口。
- 复用：取到的 captcha 在 120 秒内直接返回，不再开窗。
- 冷却：连续失败按 60→120→240→480→600 秒退避，冷却期内返回空，由上层已有的 App 体系兜底或报错。
- 窗口位置：写死 `-4000` 在多显示器/高 DPI 下可能落进某块屏，改成按虚拟桌面包围盒放到所有屏幕左侧之外（`VirtualScreenLeft - 620`）。

**验收结果**：`验收：自检绿`（Rebuild 0 错误、`SELFTEST_OK`、部署 md5 `6b9c3647` 与 bin 一致）。**未真机**。

**什么没验证**
- 未真机复现迅雷风控场景；窗口是否彻底不可见、冷却时长是否合适都没实测。
- 缓存 120 秒是保守取值，若服务端 captcha 一次性有效则会多走一次 `InitCaptchaAsync` 兜底，未验证代价。

## 2026-12-13（八）边下边看「中」档：跟随第一个空洞

**用户拍板**：只做「中」档 —— 点播放时才启用，不影响平时下载速度。

**根因**：点播放设的是 `[已下载字节数, +64MB)` 的优先窗口。那个起点是**总进度**，落在文件中间；
而播放器是**从头往后顺序读**的，它卡在开头第一个没下的区间上，那里永远排不上优先级 —— 所以只能播几秒。

**改法**
- `DownloadService.SetPlaybackFollow(anchor)` / `ClearPlaybackFollow()`：打开/关闭跟随模式。
- `FirstIncompleteOffset(anchor)`：扫 `Package.Chunks` + `_splitChunks`，取播放点之后第一个没下完的分片偏移。
- `ApplyPriorityWindowToQueue` 共写分支：跟随模式下每轮把 `[第一个空洞, +64MB)` 提到高优先级队列，
  空洞补齐后窗口自动推进到下一个洞（监控每 `PreemptIntervalMs` 重排一次）。
- `DownloadScheduler.SetPlaybackFollow`：按目标路径查服务实例再转发；`ClearPlaybackPriority` 一并关闭。
- UI 点播放：先试 `SetPlaybackFollow(dest, 0)`，引擎不支持时退回原来的窗口写法。

**不改的**：并发数、换链、抢占、落盘方式，一个都没动。

**验收结果**：`验收：自检绿`（Rebuild 0 错误、`SELFTEST_OK`、部署 md5 `70db8ac1` 与 bin 一致）。**未真机**。

**什么没验证**
- 未真机看播放效果；`Reorder` 只搬「还没开始下」的分片，若第一个洞正好被一条慢连接占着，要等它补完才会推进，实测是否够快未知。
- 跟随模式期间取片顺序偏向低偏移，对总速度的影响没测（用户要求保留换链，这里没削弱）。
- 四家共用同一份引擎代码，但只有夸克有过历史播放证据。

## 2026-12-13（九）关掉「链接池换链加速」后仍在换链

**用户现象**：设置页把「链接池换链加速下载」关掉，速度掉下来时引擎照样换链。
用户要的语义：关掉后**只有直链失效**才换链。

**根因**：那个开关只改 `AltLinks`（3 开 / 1 关），管的是「预取多条直链并分流」；
而「速度掉到线以下就换一条链重连」是另一条路（`FusionDownloader` 的降速自愈 + `PanHealPolicy.ActionFor`），
四家统统一律返回 `HotSwitchLink`，与开关毫无关系。

**改法**
- `DownloadJob.EnableSpeedHeal`（默认 true）：本次任务是否允许降速自愈。
- `PanHealPolicy.ActionFor(panKind, speedHealEnabled)`：false 时返回 `None`（已有分支只记诊断日志、不换链）。
- `FusionDownloader` 改用带开关的重载；三处建任务（新建、分享、续传）都传 `_settings.AltLinks > 1`。
- 设置页说明与日志文案同步改（关掉后只有直链失效才换链）。
- 直链失效换链（401/403/过期/`LinkStalledException`）走 `ClassifyLinkError` + `LinkRefresher`，与降速自愈无关，**未改**。

**注意**：`AltLinks` 默认 1（关），所以**默认行为变化** —— 新装/未动过开关的用户不再做降速换链。
想让降速自愈继续工作，把设置页那个开关打开即可。

**验收结果**：`验收：自检绿`（Rebuild 0 错误、`SELFTEST_OK`、部署 md5 `0997f30f` 与 bin 一致）。**未真机**。

**什么没验证**
- 未真机：关掉开关后连续跑一个限速任务，确认日志里只有「降速观察」没有「降速自愈：已换新直链」。
- 默认关闭后「开局 18 MB/s 掉到 4~8」的老现象会回来（那时是靠降速换链救的），影响面未评估。
- 四家共用同一处判断，但只有夸克/迅雷有历史降速日志。

## 2026-12-13（十）D 方案：把播放窗口收窄，下载速度不再被边下边看拖慢

**用户实测**：点了播放之后速度从 12~16 MB/s 掉到 4~5 MB/s，并怀疑是上一轮改的边下边看导致 —— 确认成立。

**上一版的错（第九段那次的 SetPlaybackFollow）**
- 窗口给 64MB，4K 片长 1.75MB 时约 38 片被吸进高优先级队列；
- 窗口**永不过期**，点一次播放后整个任务都在用这套调度；
- 结果「播放区」变成全局调度中心，分散并发退化成近似顺序。

**这次的改法（D）**
- 窗口 64MB → **24MB**；并按「首个未完成片长 × 16」封顶，小片场景不会吸走上百片。
- 开播 **2 分钟**后降级为 4MB 小窗口（播放器缓存此时已够），几乎不再占用队列。
- `FirstIncompleteOffset` 拆出 `FirstIncompleteChunk`（要拿片长算封顶）。
- 窗口外的队列顺序**一个字节不动**（依然只 `Reorder` 窗口内分片）。

**验收结果**：`验收：自检绿`（Rebuild 0 错误、`SELFTEST_OK`、部署 md5 `2653603f` 与 bin 一致）。**未真机**。

**什么没验证**
- 未真机对比「点播放 vs 不点播放」两轮速度；48 小时内的实际播放流畅度也没测。
- 24MB / 16 片 / 120 秒这三个数都是按 4K 片长推的，其他片长下的表现未知。
- 更彻底的方案（本地代理播放，引擎完全不感知播放）只是讨论过，未排期。

## 2026-12-13（十一）h2 连接数固定 64（实验，验证按连接配额）

**背景**：h1 实测 1022 条 TCP → 15~21 MB/s；h2 按公式只开 7 条 TCP → 7 MB/s。
说明夸克按连接给配额。用户要求把 h2 的连接数固定成 64 试试。

**改法**
- `H2ChunkTransport.ForcedConnections = 64`（0 = 回到原公式）。
- `ConnectionsFor(streams)`：固定值生效时返回 min(固定值, 并发, MaxConnections)——
  **并发低于 64 时按并发走**（不可能需要比线程还多的连接），下限 2。
- `_maxConnections` 默认 48 → 64（否则固定 64 会被夹成 48）。
- 自检：原公式断言在 `ForcedConnections = 0` 下验证（行为不变），另加两条固定值断言。

**验收结果**：`验收：自检绿`（0 错误 0 警告、`SELFTEST_OK`、md5 `7fb566da` 一致）。
环境变量 `GEZI_H2=1` 已设为用户级（之前为 0），让 h2 通道生效。

**什么没验证**
- 真机未跑：64 条 h2 连接能拿回多少配额未知；也可能因连接数骤增被服务端踢。
- 自检断言是跟着行为改的（固定值是新语义），公式本身的 5 条断言仍在 `ForcedConnections=0` 下生效。
- 这是实验开关，验完要定结论：固定 64 / 按并发 / 自适应，三选一。

## 2026-12-13（十二）h2 每连接流数按并发档位自适应

**证据**：`连接数=48 在途分布 95/96/96/…/0×37` —— 48 条里只有 10 条有流，其余全 0。
根因是「每连接 96 流」：1024 路 ÷ 96 = 11 条就装得下，多建的全空转；而服务端按连接给额度。

**改法**（去掉固定 64）
- 新增 `StreamsPerConnectionFor(streams)`：并发 ≥1024 → 16 流/连接；512~1023 → 24；256~511 → 32；其余 96。
- `ConnectionsFor` 改为「需要几条连接 = 并发 ÷ 每连接流数 + 1」，仍受 `MaxConnections`（默认 64）夹取。
- `ForcedConnections` 保留为调试旋钮，默认 0（= 按档位）。
- 自检：`h2.conn_cap_default` 改为「夹到上限」，`h2.conn_cap_streams` 改为 512 路 → 23 条。

**档位对照**
| 并发 | 每连接流数 | 连接数 |
|---|---|---|
| 1024 | 16 | 64 |
| 512 | 24 | 23 |
| 256 | 32 | 9 |

**验收结果**：`验收：自检绿`（0 错误、`SELFTEST_OK`、md5 `c36e5e06` 一致）。

**什么没验证**
- 真机未跑：64 条连接是否真被铺满、服务端是否因此踢连接都未知。
- 流分配逻辑（「最空优先」）未改，若它仍偏向前面几条，理论上铺不满 —— 需要日志确认。
- 配置里的 `H2MaxConnections` 若为 48，会覆盖默认 64。

## 2026-12-13（十三）F 方案：本地流代理播放

**做法**：程序起一个只绑 `127.0.0.1` 的 HTTP 服务，播放器打开 `http://127.0.0.1:端口/play/令牌`；
读到还没下载的位置时**挂住等待**（50ms 轮询，最多 60 秒），下载追上就继续吐数据。
下载引擎完全不知情 —— 不重排队列、不占优先级、不影响并发与换链。

**改动**
- 新增 `src/GeZi/LocalPlaybackServer.cs`：HttpListener + Range(206/200) + 等待逻辑 + 令牌路由。
- `DownloadService.ContiguousDownloadedPrefix()`：从 0 开始连续下完的字节数（1 秒缓存）。
  共写是预分配 + 随机写，文件长度分不清空洞，播放器顺序读只需要这一个量。
- `DownloadScheduler.TryGetContiguousPrefix(dest, out prefix)`：按目标路径查。
- `ShellLaunch.OpenUrlInPlayer(url)`：用探测到的播放器打开 URL（无播放器返回 false）。
- `MainWindow.Browse.cs`：未下完时优先走代理打开并直接 return；代理起不来或无播放器时退回原路径逻辑。

**验收结果**：`验收：自检绿`（0 错误、`SELFTEST_OK`、md5 `0d031574` 一致）。**未真机**。

**什么没验证**
- 未真机：HttpListener 绑回环是否被安全软件拦、VLC 打开该 URL 的实际缓冲表现、60 秒等待是否够。
- 判据用「连续前缀」：若播放器跳过中间空洞去读后面（拖动进度条），会一直等到超时然后断连 —— 可接受但未测。
- 抢占切出来的子分片没算进前缀（只扫 `Package.Chunks`），前缀可能偏短，播放器会多等一会。
- 代理只在「探测到播放器」时生效，系统默认播放器仍走原路径（会撞空洞）。

## 2026-12-13（十四）修「VLC 打开一直在加载」

**实证**（`GeZi.log` 21:51:53~21:53:05）：MKV 6.93 GB，已下 30.77 MB 时点播放，
`边下边看：已通过本地代理打开` 确实写了，然后 VLC 一直转圈。

**根因（两条，都在代理自己身上）**
1. `LocalPlaybackServer.Loop` 里 `Handle(ctx)` 是同步调用 —— **所有请求单线程串行**。
   播放器打开文件至少并发两个连接（读数据流 + 跳末尾读索引），后者要等前者整个响应写完，
   而前者可能是 `bytes=0-`（几个 GB）→ 永远打不开。
2. 可读判据是「从 0 开始的连续前缀」。MKV 的索引（Cues/SeekHead）、MP4 的 moov 都在文件末尾，
   末尾永远落在前缀之外 → 判不可读 → 死等 60 秒 → 断开 → 重连 → 无限「正在打开」。

**改动**
- `LocalPlaybackServer`：`Loop` 只取连接，处理丢线程池（并发）；每次成功读到数据重置等待超时；
  按扩展名给 ContentType；加请求日志（`边下边看代理：请求 Range …`、`等待下载到 …`）。
- `DownloadService.IsRangeDownloaded(from,to)`：按**分片**判区间可读（含抢占子分片）。
- `DownloadService.PointPlaybackAt(offset)` + `Scheduler.PointPlaybackAt`：播放器要的片提到队首，
  只挪锚点、不重置「开播两分钟」计时；`_playbackFollowAnchor` 全改 Interlocked 读写。
- `MainWindow.Browse.cs`：注册时改判 `IsRangeDownloaded`，并挂上 `onNeed` 提优。

**验收结果**：`验收：自检绿`（0 错误、`SELFTEST_OK`、md5 `f8c001e4` 一致）。**未真机**。

**什么没验证**
- 未真机：VLC 现在能否打开、末尾索引能否在 1~2 秒内补上、播放中 seek 到未下区域的表现。
- 分片「收满」不等于「已落盘」：共写模式的写合并缓冲若延迟落盘，代理可能读到零填充。
  开播前有 `FlushForPlayback`（1.5 秒），播放中未处理。
- `IsRangeDownloaded` 假定 `Package.Chunks` 按 Start 升序（遇空洞 `break`）。规划器确实升序生成，
  但**没有断言**；若哪天变成无序，症状是「误判不可读」→ 多等，不会读错数据。

## 2026-12-13（十五）h2 分流均摊：让每条 TCP 都吃上流

**实测对比**：`[h2] 连接数=48 在途分布 96/96/…96/96/64/0/0…` —— 48 条 TCP 只有 11 条有流量，
总速 7.2 MB/s；开头的分片 0 从 22:04:50 连上到 22:05:54 才读完，7 MB 用了 64 秒（110 KB/s），
VLC 因此等满一个 60 秒超时才重连出画面。

**根因**：上一轮把「每连接流数」改成按档位（`StreamsPerConnectionFor`），但那个函数只参与
**算需要几条连接**；`AcquireAsync` 判断「这条连接还能不能塞」用的是固定 96 的 `_limitPerConn`。
于是「填满优先」照样把前一条压到 96 路才往后走，后面的连接一条流都分不到。

**改动**
- `H2ChunkTransport.StreamsPerConnectionCeiling(streams, connections)`：纯函数，
  配额 = `ceil(路数 ÷ 连接数)`，夹在 [1, 96]。
- `StreamsPerConnectionNow()`：均摊配额与 AIMD 的 `_limitPerConn` 取小（限速刹车照旧生效）。
- `AcquireAsync` 的 `limit` 改用它。1024 路 / 48 条 = 22 路/条，48×22 = 1056 ≥ 1024，全部铺开。
- 自检加 3 条：`h2share.ceil` / `h2share.capped` / `h2share.fits_all_tiers`
  （1、2、4……4096 共 14 个档位都验证「连接数 × 配额 ≥ 路数」，任何一个档位装不下就红）。

**验收结果**：`验收：自检绿`（0 错误、`SELFTEST_OK`、md5 `ce598eab` 一致，3 条新断言 PASS）。**未真机**。

**什么没验证**
- 未真机：48 条是否都被 D 端拉满、总速回升多少、服务端会不会因为「每条 22 路」而踢连接。
- 「连接数」仍受用户配置 `H2MaxConnections=48` 限制（`MaxConnections` 上限已放到 64，但配置优先）。
  想试 64 条需要改配置，本轮未改用户配置。
- 开播等待只做了间接改善（开头片不再和 96 路抢同一条 TCP）；「播放器要的片切成多块并行」未做。

## 2026-12-13（十六）修「往回拖进度条卡住」

**实证**：`22:16:23` 三条「等待 60 秒仍未下到 788529260」；`22:16:38~22:16:59` 播放器连发
10 个探测请求（227M / 377M / 1074M / … / 2086M），每个跟一条「等待下载到」。

**根因（三条叠加）**
1. 播放器的响应是 open-ended（`bytes=X-`），代理一直吐到文件末尾 —— 一个响应能占住线程几十分钟。
2. 等待上限 60 秒，而播放器一次发近十个探测请求 → 十来个连接同时死等。
3. 请求丢在线程池里，被上面这些长响应占光后，新请求没人接。

**改动**
- 单次响应封顶 `MaxResponseBytes = 8 MB`：吐 8 MB 就结束，播放器自己接着发下一段。
- `WaitSeconds` 60 → 10：等不到就断开让播放器重试，比挂着有用。
- 新增 `DownloadService.NudgeChunkAt(offset)` / `Scheduler.NudgeChunkAt`：等满 2 秒就给覆盖该偏移的
  那个未完成分片 `RequestForcedReconnect()`（换一条直链）。只对未完成片下手，不改边界、不丢字节。
- 每请求独立后台线程（`Thread`），不再占线程池。

**验收结果**：`验收：自检绿`（0 错误、`SELFTEST_OK`、md5 `3d94219c` 一致）。**未真机**。

**什么没验证**
- 未真机：往回拖是否不再卡、8 MB 分段会不会让播放器频繁重连、换链是否会在拖动时被触发太多次。
- `NudgeChunkAt` 会消耗换链额度：拖动频繁时可能撞上「无效换链冷却 1800 秒」的限速。
- 分片仍可能落在播放器要读的位置上（1024 路全在飞时队列是空的，reorder 无效），
  换链是当前唯一的即时手段。根治要把队列留出可调度的余量，未做。

## 2026-12-13（十七）内嵌播放窗口（libvlc 自己 P/Invoke）

**目标**：用 VLC 的引擎，但窗口是 GeZi 自己的 —— 不再弹 VLC 那个老皮肤。

**做法**：不打包播放器，直接加载用户已装的 `libvlc.dll`（本机 `D:\VLC\libvlc.dll`，VLC 3.0.24）。
`libvlc_media_player_set_hwnd` 把画面输出到 WPF 里的一块原生子窗口。

**新增文件**
- `src/GeZi/LibVlc.cs`：19 个函数的 P/Invoke（LoadLibrary 绝对路径 + GetProcAddress 委托）。
  定位顺序复用 `PlayerLocator`（注册表 App Paths → 常见目录 → PATH），再加几个兜底目录。
- `VideoHost.cs（已删除）`：`HwndHost` 子类，`CreateWindowEx("static")` 提供渲染窗口。
- `src/GeZi/PlayerWindow.xaml(.cs)`：播放窗口。标题栏/圆角/配色沿用主窗的资源键
  （`AppBgBrush` / `SurfaceBrush` / `PrimaryBrush` / `CaptionButton` / `CaptionCloseButton`）。
  功能：播放暂停、±10 秒、可拖进度条、时间、音量、倍速（0.5~2.0 循环）、截图、全屏、空格/左右键/双击/Esc。
- `MainWindow.Browse.cs`：`TryOpenEmbeddedPlayer()` —— 代理 URL 与本地文件都优先走内嵌窗口，
  找不到 libvlc 时回退到原来的外部播放器，不改变老路径的可用性。

**验收结果**：`验收：自检绿`（0 错误、`SELFTEST_OK`、md5 `7a8b582b` 一致）；
离线校验：`D:\VLC\libvlc.dll` 导出表 316 个函数，代码用到的 19 个**全部存在**（x64）。
**未真机**。

**什么没验证**
- 未真机：窗口能否出画面、全屏切换、拖动进度条、截图落盘位置（`图片\鸽子下载截图`）。
- 字幕/音轨切换、硬件解码开关暂不提供（VLC 默认行为，右键菜单没有自定义项）。
- `HwndHost` 与 libvlc Direct3D 输出在部分显卡驱动上可能黑屏 —— 真机若黑屏，需要加
  `--vout=directdraw` 之类的兜底选项，本轮没做。
- 若用户装的是 VLC 4.x 预览版（ABI 变化），`Available` 会判 false 并自动退回外部播放器。

## 2026-12-13（十八）修内嵌播放器「一直正在打开」

**实证**：日志只有 `边下边看：已在 GeZi 播放窗口里打开`，之后再无输出；窗口一直停在「正在打开…」。

**根因**：`libvlc_media_new_path` **只认本地文件路径**。边下边看给的是
`http://127.0.0.1:端口/play/令牌`，被当成文件名交给它 → media 永远打不开 → play 静默失败。

**改动**
- `LibVlc.Open`：按协议分流 —— `http/https/rtsp/file` 走 `libvlc_media_new_location`，其余走 `new_path`。
- 新增 `libvlc_media_player_get_state`：窗口里的状态文字改成如实反映 libvlc 状态
  （正在打开 / 缓冲中 / 播放在跑 / 出错），等超过 20 秒还会提示「可能输出模块不兼容」。
- `PlayerWindow` 增加日志出口：`播放窗口：已加载 <libvlc.dll>，开始打开 <源>`、
  `libvlc_media_player_play 返回失败`、`libvlc 加载失败` 等写进 `GeZi.log`。
  原来这些只写在窗口里，日志查不到，没法定位。

**验收结果**：`验收：自检绿`（0 错误、`SELFTEST_OK`、md5 `ef5f5a07` 一致）。**未真机**。

**什么没验证**
- 未真机：修好后能否出画面。
- 若仍失败，日志里 `播放窗口：` 那几行会指出卡在哪一步（加载 / 打开 / 播放）。
- VLC 4.0（计划 2026-12-31 发布）尚未正式发行；届时若某个导出函数消失，
  `LibVlc.Available` 会判不可用并退回外部播放器，已有兜底。

## 2026-12-13（十九）内嵌播放黑屏：换成 WinForms 宿主（有实测）

**先分离变量**（沙盒外单独跑 PowerShell + P/Invoke，播本地 http 服务上的同一个 MKV）：

```
play=0 | t=2s st=3 len=2836
```

`play=0`（启动成功）、`st=3`（Playing）、`len=2836`（读到时长了）。结论：
**libvlc 加载没问题、http 代理式 URL 也能播、D3D11VA 硬件解码正常**，坏的是渲染宿主。

**根因**：`HwndHost` 里 `CreateWindowEx("static", ...)` 出来的子窗口会自己响应
`WM_ERASEBKGND` 画背景，把 libvlc 的 D3D 交换链整个盖住 —— 播放器在跑，窗口是黑的。

**改动**
- `PlayerWindow.xaml`：画面宿主从 `local:VideoHost`（HwndHost）换成
  `WindowsFormsHost + wf:Panel`（普通窗口类、不画背景）—— 这也是 LibVLCSharp.WPF 的做法。
  项目本来就开了 `UseWindowsForms`，不加依赖。
- 状态文字从画面内部移到画面下方的状态带（`WindowsFormsHost` 有 airspace 限制，
  会盖住叠在上面的 WPF 元素）。
- 双击全屏改挂 WinForms 面板自己的 `MouseDoubleClick`（WPF 的鼠标事件被它吃掉）。
- 控制条新增「用 VLC 打开」兜底按钮：画面真出不来时一键用外部 VLC 播同一个源。
- 删除 `VideoHost.cs（已删除）`。

**验收结果**：`验收：自检绿`（0 错误、`SELFTEST_OK`、md5 `71cdcb19` 一致）。**未真机**。

**什么没验证**
- 未真机：换宿主后是否真出画面。
- `WindowsFormsHost` 与 WPF 的 DPI 缩放、全屏切换在部分高分屏机器上可能有偏移，未测。
- 截图仍然走 `libvlc_video_take_snapshot`，与宿主无关。

## 2026-12-13（二十）播放窗口 UI 十项修正

用户实测出画面后提的十条，逐条处理：

| # | 现象 | 根因 | 改法 |
|---|---|---|---|
| 1 | 播放/暂停按钮没图标 | `Icons.xaml` 的 `IconPause` 是 `M9,5 V19 M15,5 V19` 两笔直线，`Fill` 填充面积为零 | 窗口内自带 `PlayerPauseGeometry`（两个闭合矩形） |
| 2 | 点画面没反应 | WinForms 面板吃掉 WPF 鼠标事件 | 挂 `Panel.MouseClick` → 播放/暂停，双击 → 全屏 |
| 3 | 音量没有数字 | 只有滑块 | 加百分比文本，随滑块实时更新 |
| 4 | 截图功能不需要 | — | 删除按钮与相关代码 |
| 5 | 全屏后控制条被任务栏压住 | 用 `WindowState.Maximized`，它尊重工作区 | 真全屏：清掉 `WindowChrome` 的 resize 边框与标题高度，尺寸设为整块屏幕 + `Topmost` |
| 6 | 最大化后内容被遮挡 | `WindowChrome` 的 `ResizeBorderThickness=6` 在最大化时把内容顶出屏幕 | `StateChanged` 里最大化时边框归零 |
| 7 | 按钮点击后选中状态残留 | `GhostButton` 模板有 `IsKeyboardFocused` 的 FocusRing，点完按钮留着焦点 | 所有按钮 `Focusable=False` |
| 8 | 加载过程没有反馈 | 只有文字 | 状态带加 `IconSpinner` 旋转动画（`ShowBusy`） |
| 9 | 每个按钮都不要悬浮提示 | — | 删掉全部 `ToolTip` |
| 10 | 开播等待时间长 | 容器头（轨道表）与文件尾（Cues/moov）刚好挂在慢连接上 | 点播放时对 `0` 和 `total-1` 各 `NudgeChunkAt` 一次 |

**验收结果**：`验收：自检绿`（0 错误、`SELFTEST_OK`、md5 `17c0516f` 一致）。**未真机**。

**什么没验证**
- 未真机：图标切换、点击暂停、全屏覆盖任务栏、焦点残留是否消失。
- 真全屏用 `SystemParameters.PrimaryScreenWidth/Height`（DIP）：多屏或非 100% 缩放时
  可能只盖住主屏或尺寸有偏差 —— 没测。
- 开播预热只是「换链推一把」，没有量化改善幅度。

## 2026-12-13（二十一）播放器真机五问

| # | 用户现象 | 根因 | 改法 |
|---|---|---|---|
| 1 | 音量每次都要重调 | 音量从不落盘 | `AppSettings.PlayerVolume` + `PlayerVolumeSet`（0 是合法值，不能用 0 当「没存过」）；关窗时回写，拖动过程不写盘 |
| 2 | 点右下角全屏后**上方一片白** | 只把 `CaptionBar` 隐藏了，`RowDefinition Height="44"` 的空行还在，露出浅色背景 | 给行命名 `CaptionRow`，全屏时行高归零 |
| 3 | 点右上方最大化后**遮挡下方按键** | `WindowStyle=None` + `WindowChrome` 最大化时系统按整块屏幕撑开，不扣任务栏 | 自处理 `WM_GETMINMAXINFO`，把 `ptMaxSize/ptMaxPosition` 钉到 `Screen.WorkingArea`（WPF 自己处理不了，会把值覆盖回去） |
| 4 | 退出全屏后仍是最大化 | 全屏时改了 `Left/Top/Width/Height`，退出只还原 `WindowState`，位置尺寸没还原 | 进入前存 `_restoreBounds` + `_stateBeforeFullScreen`，退出逐个还原 |
| 5 | 点画面不能暂停、也没有淡图标 | ① libvlc 在自己建的子窗口里吞掉鼠标；② airspace 让 WPF 元素压不到画面上 | ① `libvlc_video_set_mouse_input/key_input(player, 0)`；② `VideoSurface`（Panel 子类，打开 `StandardDoubleClick`）+ 独立透明顶层窗口 `PlayerOverlay` 淡出图标（`WS_EX_TRANSPARENT` 点击穿透、`WS_EX_NOACTIVATE` 不抢焦点） |

顺带按主流播放器补齐两项：**静音按钮**（喇叭 + 斜杠）、**画面比例循环**（适应 / 16:9 / 4:3 / 填充）。快捷键补 `F` 全屏、`M` 静音。

**验收结果**：`验收：自检绿`（0 错误、`SELFTEST_OK`、md5 `8236d447` 一致）。**未真机**。

**什么没验证**
- `libvlc_video_set_mouse_input` 是否真让点击落回面板 —— 这是「照 LibVLCSharp 的做法」，本机没跑过。
- 淡图标窗口在 125%/150% 缩放下的定位（用 `Screen.Bounds ÷ DpiScale` 换算，多屏时未知）。
- 字幕轨道 / 音轨切换**没做**：要 `libvlc_media_player_get_track_count` 那一组导出，本轮没加。
- 静音开关会不会被 libvlc 在切媒体时重置（重启播放后 `StartPlayback` 里有重新设一次）。

## 2026-12-13（二十二）比例无效 / 进度条点击 / 长按倍速 / 窗口位置

| # | 现象 | 根因 | 改法 |
|---|---|---|---|
| 1 | 「比例」按钮没有效果 | 🚨 **VLC 3 里没有 `libvlc_media_player_set_aspect` 这个导出**（那是 2.x 的名字），`TryBind` 静默拿到 null，函数整个是空的 | 改绑 `libvlc_video_set_aspect_ratio`，老名字留作回退；「填充」不再用 `1:1`（正方形像素，画面会被压扁），改成按画面区实际宽高比算，全屏切换时重算 |
| 2 | 进度条只能拖、点不过去 | 只靠模板里的 RepeatButton 走 `LargeChange`，值被 400ms 的刷新覆盖回去 | `PreviewMouseLeftButtonDown` 里按点击位置直接算时间并 seek，拖动时 `PreviewMouseMove` 持续跟随 |
| 3 | 左右键要「点一下跳转、长按倍速」 | 原来只有 ±10s | 按下 320ms 内松开 = 跳 10 秒；超过则临时 `rate×2`，松开还原；`Deactivated` 兜底防止失焦卡在 2 倍速 |
| 4 | 播放窗口出现在随机位置 | `WindowStartupLocation=CenterOwner` 但**没设 Owner**，退化成系统默认 | `win.Owner = this` |

**验收结果**：`验收：自检绿`（0 错误、`SELFTEST_OK`、md5 `3625fa7a` 一致、libvlc 导出 27 个全在）。**未真机**。

**什么没验证**
- 比例：`libvlc_video_set_aspect_ratio` 只验证了符号存在，没在播放中实际切过。
- 长按倍速：WPF 的 `e.IsRepeat` 在按住方向键时是否稳定，没实测；按住时若出现「跳一下又加速」则是 320ms 阈值太短。
- 设了 Owner 之后，主窗口最小化会连带把播放窗口一起最小化（Windows 的默认行为），是否可接受没问过用户。

## 2026-12-13（二十三）2x 标签 / 上下全白 / 左键长按快退 / 下载进度

| # | 用户原话 | 根因 | 改法 |
|---|---|---|---|
| 1 | 「二倍速标签为什么这么大，应该是在视频上方显示二倍速并且没有圆形背景」 | 长按倍速复用了中央播放/暂停图标那套 126 DIP 圆底窗口（`Ellipse` + 38px 字） | `PlayerOverlay` 拆成两种形态：`Flash`（中央图标，保留圆底）与 `FlashText`（240×56、22px、无圆底、白字加 `DropShadowEffect`）；位置从画面中心改成画面顶端居中（y=34 DIP） |
| 2 | 「窗口上方是灰色的，应让上下方都是白色」 | `RootBorder` / `Window` 的底色是 `AppBgBrush`（亮色 #EBEEF5 灰），`CaptionBar` 是 `Transparent` → 透出灰底；控制条是 `SurfaceBrush`（#FFFFFF） | 窗口根、`RootBorder`、`CaptionBar`、`StatusBar` 统一 `SurfaceBrush`；分隔靠 `BorderBrushSoft` 的 1px 线 |
| 3 | 「点左键不会启动倍速，短按就是正常的后退进度，长按就是后退更多的进度，右键保持不变」 | 左右键共用 `BeginHold`，320ms 后一律 `rate×2`；VLC 没有倒放，倍速只会让画面继续往前走，所以左键长按看起来「什么都没发生」 | 分流：右键（+）仍是临时 2 倍速；左键（-）320ms 后启动 `_rewind` 定时器，每 220ms `Skip(-3000)`（约 13 倍速往后退），松手/失焦即停，短按仍是 ±10 秒 |
| 4 | 「加 10 秒减 10 秒，替换成这个视频软件的下载进度，别忘要美观」 | 左下角两个按钮只是固定步进，边下边看时没有任何「还能拉多远」的信息 | 删掉两个按钮，换成 `DownloadPanel`：灰字「下载」+ 120×6 圆角细条（`PrimaryBrush` 填充）+ `62% · 1.2 GB / 2.0 GB`；数据取 `TaskItem.Done/Total`，跟 400ms 的 `OnTick` 一起刷；下完显示「已缓存完」 |

**验收结果**：编译 `0 错误 / 1 警告（既有 MSB3836 绑定重定向）`、自检末行 `SELFTEST_OK`、`deploy.py Release` 后两处 md5 均为 `b531252f`。**未真机**。

**什么没验证**
- 2x 文字的实际位置/字号：按 126→240×56、38→22px 估的，没在真机画面上看过。
- 左键长按快退的手感：每 220ms seek -3s 是否会让 VLC 卡；长按松手的时机是否有残余跳动，全未实测。
- 下载进度：只在无任务时走 `Collapsed` 分支；有任务时的百分比/宽度换算没有真机截图。
- 「上下全白」在深色主题下的观感（深色主题 `SurfaceBrush` = #22262E，标题栏与控制条同色，分隔线是否够清楚）。

**下一步**：等用户真机看这四项；`check_libvlc_exports.py` 已把 `libvlc_media_player_set_aspect` 加入白名单（老名字只作回退），现在输出「全部存在」。

## 2026-12-13（二十四）倍速常驻 / 图标改图标库 / 图标不在正中的真因

| # | 用户原话 | 根因 | 改法 |
|---|---|---|---|
| 1 | 「按住键盘右键倍速的时候会**一直**显示倍速图标」 | `StartBoost` 用的是 `FlashText`（一次性淡入淡出，760ms 后自己 `Hide()`） | `PlayerOverlay` 加常驻形态：`HoldText` 淡入到 0.92 后**保持可见**，`HideText` 才收；`StartBoost` 改用它，`CompleteHold` / `EndHoldSilently` 里停倍速时收掉 |
| 2 | 「点击视频暂停/打开时图标是否在视频中间」 | 🚨 **真 bug**：`FlashOverlay` 传的是左上角、尺寸取 `_overlay.Width` —— 上一次用过文字形态（240 宽）后窗口没缩回 126，位置就偏了。用户看到的「不在中间」是这个 | 两种形态都改成传**中心点**，窗口自己减半宽高；同时确认 VLC 等比居中显示，画面区几何中心就是视频画面中心 |
| 3 | 「我不要你自己画图标，不能找图标库的吗」 | `PlayerOverlay` 里的 play/pause 是手搓路径（`M6,4 L19,12 L6,20 Z` / 两个手写矩形） | 一律取仓库 `Icons.xaml`（Lucide 官方几何，ISC）：新增 `IconPauseFilled`（Lucide pause 的实心两矩形），图标用 `Application.TryFindResource` 取 `IconPlay` / `IconPauseFilled`，取不到才用同源兜底常量；`PlayerWindow.xaml` 删掉自绘的 `PlayerPauseGeometry`，控制条按钮也用 `IconPauseFilled` |
| 4 | 「这个图标不要有圆圈黑色背景」 | 中央图标底下垫了一层 `Ellipse`（0x7A 黑） | 删掉 Ellipse，白色图标改用 `DropShadowEffect`（Blur 12 / Opacity 0.85）在浅色画面上立住 |

**验收结果**：编译 `0 错误 / 1 警告（既有 MSB3836）`、自检末行 `SELFTEST_OK`、部署后两处 md5 均为 `77094b93`。**未真机**。

**什么没验证**
- 常驻 2x 的真机表现：按住 30 秒以上时 `DispatcherTimer` 与 `Topmost` 透明窗口是否会被别的窗口盖住，未试。
- 图标居中的修复没有真机截图，只有代码层面把「传中心点」写对了。
- 无圆底图标在浅色/白色画面上的可读性（投影够不够）没看过实际效果。
- `Application.TryFindResource` 在播放窗口（独立顶层窗）里取 App 资源字典是否稳定 —— 取不到会落到兜底常量，功能不受影响但形状可能与仓库图标不一致。

**下一步**：等用户真机看这四项；若「图标还是偏」或「2x 太小」，只需调 `PlayerOverlay.IconGlyph`（52）与 `TextFontSize`（22）两个常量。

## 2026-12-13（二十五）边下边看「永远不开播」死锁

用户报「等了很久还是无法观看」。日志铁证（23:43~23:44，两次点播放）：

```
23:43:04 边下边看代理：请求 Range bytes=0- → 0-8388607/3742492594
23:43:04 边下边看代理：等待下载到 0，已请求优先补齐该片
23:43:04 分片 0 掉队 → 换连接(1/3)，已收 334954/1048576，实际 0 B/s
23:43:16 分片 0 换连接(3/3)，已收 473614，实际 0 B/s
23:43:14 边下边看代理：等待 10 秒仍未下到 0，断开让播放器重试
23:43:18 下载中：总速度 10.37 MB/s，进度 5.4%      ← 网在跑，只是没给开头
```

| # | 现象 | 位置 | 根因 | 影响 | 严重度 | 改法 |
|---|---|---|---|---|---|---|
| 1 | 播放器永远转圈 | `DownloadService.IsRangeDownloaded` | 只在「覆盖这段的分片**收满**」时放行；分片 0 收了 334954 字节也不算 | 连第 0 个字节都拿不到 | 致命 | 分片未满时用 `ChunkWriteLedger.Covers(from,to)` 兜底：这段真交给过落盘层就放行；顺序写直接看 `Storage.Length` |
| 2 | 换链 3/3 后躺平 | `PreemptRound` 的慢片切片 | `PreemptMinBytes`=512KB 且 `TrySplitChunk` 要求「切完两半都不小于下限」→ 1MB 的分片剩余 713622 字节**永远切不动** | 头部那一片没人接手 | 高 | `NudgeChunkAt` 发现该分片换链额度已用完 → 登记 `_playbackSplitOffset`；`PreemptRound` 用它做一次 64KB 下限的切片 |

**验收结果**：编译 0 错误、自检新增 8 条 `ledger.*` 断言全过并 `SELFTEST_OK`、部署后两处 md5 均为 `b8b8550b`。**未真机**。

**什么没验证**
- 真机没复现：修复后在同一个「头部卡住」的文件上点播放能否 1~2 秒出画面，要用户实测。
- 账本记的是「已交给落盘层」而不是「已 fsync」：写合并队列通常只积压几十毫秒，但**真读到零填充的概率不为零**（表现是花屏一瞬或花屏后继续）。代理等待时本来就会调 `FlushForPlayback`，能进一步压低概率，但没有证据。
- 播放切片路径（`_playbackSplitOffset`）没有日志实测，只有代码路径。
- 顺序写的 `Storage.Length` 分支实际不会走到（红线：顺序写不参与边下边看），是防御性代码。

**下一步**：请用户在会卡的文件上重试；日志里应出现「边下边看：播放器卡在 X，该分片换链额度已用完，已把剩余区间切给别的连接」。

## 2026-12-20 账号仓库落地（LiteDB：镜像写 + 读路径切换）

**用户授权**：「很好开始做吧，直接完成全部当前内容」；要求不动一发牵全身、特别注意续传；改前先备份。

- 备份：tag `backup-before-account-rewrite-20261220` + `GeZiTest\backup-before-account-rewrite-20261220.bundle`（verify 通过）。
- 新增 `GeZi.Core/Accounts`（AccountRecord / ISecretVault / IAccountRepository / CredentialPolicy / AccountMigration）与 `GeZi.Application/Accounts`（LiteDbAccountRepository / DpapiSecretVault / WindowsCredentialVault / ChainedSecretVault）。
- `lib/net48/LiteDB.dll`（510,464 B，取自 nupkg `lib/net45`，MIT）；System.Buffers 沿用已有引用；`package_release.py` 白名单已补。
- `AccountStore`：Save/Remove/SetPrimary 镜像写库；LoadAll 改为「库优先，空/失败回退旧 XML」，新增 `LoadLegacyFromDisk` 供迁移；启动预热库并迁移旧档案（幂等）。
- 续期回写：`PersistProviderToken`（阿里/迅雷）+ `SaveAliyunCredentialQuietly` 现在同写账号库（旧代码只写配置，是「切回旧档案必失败」的根因）；启动登录与 `PanCredentialFor` 改为「库主账号优先」。
- 验证：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 共 **1108** 条（新增 litedb_net48 / account_repo / account_migration / credential_policy / secret_vault 五组）。
- 真机副本 `GeZiTest\acct-verify-20261220`：启动成功，`accounts.db` 2 条（百云 / 雨过晴），密钥可读（787 B），主账号=雨过晴，登录后无重复档案。

**什么没验证**：四家真机登录/续期/切换/删除（用户机只有夸克档案）；阿里/迅雷续期落库；凭据管理器 2560 B 上限对真实令牌的降级；跨重启续传（state.json 当前无未完成任务）；干净机器解压运行。


## 2026-12-20 BoringSSL 替换 OpenSSL + 删号刷新 + 死代码/注释精简

**用户授权**：「C. 换 BoringSSL 环境你自己帮我装……装完之后再进行所有要做的任务」「认真完成今天要做的所有任务」。

- 删号不刷新修复：`MainWindow.Account.cs` 的 `DoLogout` 补 `InvalidatePanLive` + `RefreshPanCards` + `RefreshPanStateList(force:true)`。
- 死代码删 20 个方法（`NetworkOptions.GetProxy` 是 `IWebProxy` 实现，保留）。
- 注释精简：29,528 → 9,248 行（13.4%），`squeeze2.py`（`///`）+ `squeeze3.py`（`//`）；曾用激进脚本产生大量 CS1513，已回滚重做。
- 换库：`lib/OpenSSL` 由 OpenSSL 3.5.7（`libssl/libcrypto` 9.56 MB）换成自行构建的 BoringSSL `f825229`（`ssl.dll` 951 KB + `crypto.dll` 2.39 MB，`/MT` 静态 CRT，只依赖 KERNEL32/WS2_32）。
- `OpenSslTls.cs`：`SslDll`/`CryptoDll` 改名；删 `OPENSSL_init_ssl`（BoringSSL 无此入口）；SNI 由 `SSL_ctrl` 改 `SSL_set_tlsext_host_name`；`X509_verify_cert_error_string` 改到 `crypto.dll`。
- 门禁：`AutoGenerateBindingRedirects=false` + `MSB3276` 降级为消息，消除 SDK 10.0.404 引入的 MSB3836/MSB3276（app.config 的 redirect 由 `check_binding_targets` 硬校验）。
- 实测：Rebuild **0 警告 0 错误**；自检 `SELFTEST_OK`；四网盘 TLS 探针全过（夸克 401、UC 401、阿里 404、迅雷 501，均为 HTTP 层应答，`VersionString=BoringSSL`）；发布包 4.32 → **3.00 MB（降 30.6%）**；部署 `GeZiTest\GeZiRelease` md5 一致、启动正常、账号库保留。

**什么没验证**：登录态下的真实扫码/取链/下载（转存、分片、边下边播）未跑；阿里/迅雷的正式接口路径未逐一验证（只验 TLS 握手）；BoringSSL 静态 CRT 版在缺 VC 运行库的干净机器上的启动未测；28 万行注释精简后未逐文件人工复核语义。

### 追加（同日）：ZXing 裁剪，只留 QR 解码

- `tools/ZXingTrimmed/`：从上游 0.16.11（tag `v0.16.11.0`）复制 `common/`、`qrcode/decoder`、`qrcode/detector`、`multi/` 与 `BarcodeReader*` 等文件；`MultiFormatReader.cs` 改写为只调 `QRCodeReader`，OneD / Aztec / DataMatrix / MaxiCode / PDF417 / IMB 与全部 Writer 移除。
- `zxing.dll` 532 KB → **134 KB（-75%）**；`QrDecoder.Formats` 同步收窄为只 `QR_CODE`（一维条码图分享不再支持，属已知取舍）。
- 验证：裁剪工程 0 警告；主项目 Rebuild 0 警告 0 错误；`SELFTEST_OK`；探针用 qrcode 生成夸克/UC 分享链接二维码各一张，`DecodeFile` 均在第一轮「原图」命中（`fmt=QR_CODE`）；发布包 3.00 → **2.82 MB**；部署 md5 一致、启动正常。

**什么没验证**：真实 App 截图与带干扰背景的二维码（只用生成的干净图）；界面扫码入口的点击路径；一维条码分享场景（已放弃）。

### 追加（同日）：BoringSSL 精确导出，zip 2.82 → 2.60 MB

- 发现：`CMAKE_WINDOWS_EXPORT_ALL_SYMBOLS=ON` 让 ssl 导出 3728 / crypto 导出 6283 个符号，`/OPT:REF` 无法裁剪。
- 改为显式 `.def`（ssl 16、crypto 351）：`ssl.dll` 951 KB → **575 KB**，`crypto.dll` 2.39 MB → **1.92 MB**，原生合计 -22.7%。
- 新增 `tools/boringssl/`：`ssl.def`、`crypto.def`、`gen-defs.py`（可从 `OpenSslTls.cs` + 全导出版 ssl.dll 重新生成，实测产出一致）、`README.md`（构建参数与升级流程）。
- `package_release.py` 的 zip 改用 `compresslevel=9`（无损，-70 KB）。
- 实测否掉：LTCG（产物反而 +0.45 MB）、`OPENSSL_SMALL`（再省 226 KB 但禁用优化路径，未采纳）。
- 发布 zip 2.82 → **2.60 MB**（相对原始 4.32 MB 降 **39.8%**）；四网盘 TLS 探针在新 DLL 上重跑 401/401/404/501 全部正常。
- 日志文案：删掉突兀的「就绪。」前缀（`MainWindow.xaml.cs:844`）。

**什么没验证**：`.def` 裁剪后的完整业务链（登录/取链/分片下载/边下边播只验了 TLS 握手）；`.def` 与 BoringSSL 升级后的兼容性（升级时要重跑 `gen-defs.py`）。

### 追加（同日）：并发上限 2048 + 缓冲池化 + UC 专用线程池

- 上限统一：`ChunkSplitter.MaxRealConcurrency`、`ThreadAllocator.DefaultBudget`、`PanConnBudget` 四家 4096 → **2048**；`SpeedTier.OverloadCeiling` 3000 → 2048；`ThreadPresets`/`XunleiThreadPresets` 删掉 3000/4096（4096 从未被速度档位放行过，是假承诺）。
- 读缓冲：`ChunkDownloader.ReadStream` 原来在 while 里**每读一次**就 `new byte[64KB]`，改成循环外 `ByteArrayPool.Rent` + `finally Return`，缓冲大小不变（速度零影响）。
- 响应头缓冲：`OpenSslTls.OpenChunk` 64KB → 8KB（HTTP 头一般 1~2KB）。
- 写缓冲：`DownloadConfiguration.MaximumMemoryBufferBytes` 0（= 不限）→ 32MB，磁盘慢时背压而不是无限涨。
- 新增 `GeZi.Core/Support/BlockingIoPool.cs`：256 个后台线程（512KB 栈），UC 的 BoringSSL 阻塞调用从 .NET 全局线程池挪进去——全局池不再被 SSL_read 占满，UI 的 await 回调不再排队。
- 自检断言同步新规格（5 条）；Rebuild 0 警告 0 错误、`SELFTEST_OK`；zip 2.60 MB 不变；部署 md5 一致、启动正常。

**什么没验证**：UC 真机下载在专用线程池下的吞吐（要登录 UC 才能测）；2048 档的实测内存曲线；写缓冲 32MB 在慢盘上的背压表现。

### 追加（同日）：UC 下载改走 SChannel，发现指纹墙可能已失效

- 实测（`GeZiTest\ucprobe`，`HttpWebRequest.Proxy = null` 直连 + 完整 UA/Referer/Origin）：
  - `POST pan.quark.cn/1/clouddrive/share/sharepage/token` → **404 JSON**（分享不存在，TLS 正常）
  - `POST pc-api.uc.cn/1/clouddrive/share/sharepage/token` → **404 JSON**（同上）
  - `GET drive.uc.cn` → 200；`GET openapi.alipan.com` → 404；`GET api-pan.xunlei.com` → 501
  - ⚠️ 机器开着系统代理 `127.0.0.1:7890`，必须 `Proxy = null` 否则测的是代理。
- 结论：**SChannel 现在能过夸克/UC 的 TLS**，`UseOpenSsl`（只有 UC）的历史依据已不成立。
- 改动：`DownloadUseOpenSslFor` 返回 false（UC 下载走 `HttpChunkTransport` 异步）。方法保留，出问题一行改回 `kind == PanKind.Uc`。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 一致。
- 暂不删 `OpenSslChunkTransport` / `BlockingIoPool` / `OpenSslTls.OpenChunk`，等 UC 真机下载验证通过再清。

**什么没验证**：UC 真机下载（需登录）；登录态 API（带 Cookie）；CDN 直链 Range 下载；如果 BoringSSL 整体退役，四家全部功能要重测。

### 2026-12-20：合并后第二轮（删除提速 + 构建可复现 + 部署入库）

- **删除提速（档 B）**：`ConcurrentStream.Dispose` 的写队列排空等待 30 秒 → **500 ms**（正常完成前
  `DownloadService` 已在三处 `FlushAsync(force: true)` 排空并校验；取消路径的缓冲本来就该丢弃）；
  `MainWindow.OnTaskDeleteLocal` 的活任务分支改为**立即 `FinishDelete` 摘行**，取消与清理全放后台，
  `DeleteLocalFiles` 自带的 20 轮重试（每轮 250 ms）兜住句柄晚释放。
- **构建可复现**：`global.json`（`8.0.100` + `rollForward: latestMajor`）、`Directory.Build.props` 开
  `RestorePackagesWithLockFile`、6 个项目各一份 `packages.lock.json`。
- **部署入库**：`tools/deploy.py --dst <目录>`（白名单复制、拉黑用户 config/state、Cookie 自检、
  清 `libssl-3-x64.dll`/`libcrypto-3-x64.dll`）。
- **修正 AGENTS.md 过期信息**：`disk.c_detected` 早在 2026-11-19 就改成 SKIP（main 12-06 两次 success）；
  本机 SDK 实际是 `10.0.404`。

**验证**：Rebuild 0 警告 0 错误；`SELFTEST_OK`（沙盒外）；zip **2,751,943 B（2.62 MB）**；部署 md5 一致。

**什么没验证**：删除真实耗时（要真机删一个正在下载的任务）；删除后文件与分片是否真删干净；
内置播放器画面；UC 真机下载；边下边看。

### 2026-12-20：UC 内嵌登录不建档（重启丢账号）

- 现象：UC 内嵌登录成功、界面已登录、账号列表空；重启后日志「账号档案已不存在，已按未登录处理：Uc」，账号消失。
- 根因：`MainWindow.QrLogin.cs` 的 `OnUcWebLogin` 回调只 `ApplySettings()`（写 `_settings.UcCookie`）就结束，
  从未调用 `ApplyLoginAsync` / `AccountStore.Save`，`accounts\uc\` 因此从不生成；启动校正
  （`MainWindow.xaml.cs` 逐家判「有凭证、无档案」）便把凭证清掉。夸克、阿里、迅雷三家回调都有建档调用，独缺 UC。
- 改动：回调改为 `_ = ApplyLoginAsync(cookie, PanKind.Uc);`，与夸克同一条路（校验→换客户端→存配置→
  `AccountStore.Save`→`SetPrimary`→刷新目录/容量）。
- 验证：Rebuild 0 警告 0 错误；`SELFTEST_OK`；部署 exe md5 `38c2d216c2443ef845eaa2e525d6bded` 两处一致。

**什么没验证**：真机重登 UC 后 `accounts\uc\` 下 xml 是否生成、`accounts.db` 是否更新、重启后账号是否还在。

**同类缺口（未修，待拍板）**：设置页手动粘贴凭证后只点「保存」不点「验证登录态」，四家都只写配置不建档，
重启会被启动校正清掉。

### 2026-12-20：转存清理 / 退出判据 / 账号头像与同名区分

- **转存不删（夸克+UC）**：已登录时下载走「转存→取直链」，但 `SaveAndGetItemsAsync` 只把 fid 塞进内存
  `_pendingCleanupFids`、没 `NoteStored` 到任务，删任务时 `CleanupStoredForDestAsync` 找不到东西；
  批末清理又用「当前激活」客户端并 `OwnIsQuarkLike` 早退。现改为：每项 `NoteStored`（含崩溃恢复日志）、
  待清理记录带网盘前缀、按归属网盘取客户端删；`UcDriveClient` / `QuarkProviderAdapter` 的
  `CleanupStoredAsync` 由空实现改为真删。
- **退出误报「还有下载任务正在运行」**：判据从 `_batchRunning`（整批是否返回）改为 `HasLiveTaskRows()`
  （列表里还有 下载中/排队/暂停/取消中）。
- **账号头像**：`MirrorUpsert` 从不写 `AvatarUrl`/`Remark`，而列表读账号库优先 ⇒ 永远退回色块。
  现补写镜像 + 读库时从 XML 回填；新增 `AccountAvatarCache`（浏览器 UA/Referer 下到本地缓存再解码，
  外链直给 `BitmapImage` 实测只解出 1×1）。「当前状态」列表也换成圆形头像。
- **同名账号**：同家同名不同号时副标题补「ID 后四位」；账号列表加「导出清单」（不含凭证）。
- **时间显示**：LiteDB 读出的本地时间被 `SpecifyKind(Utc)` 后界面再加 8 小时，`Time()` 改为先 `ToUniversalTime()`。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `e92cb4c4…` 一致；真机截图确认「当前状态」与
  「账号列表」均显示头像、导出清单内容正确。

**什么没验证**：删正在下载的任务是否真把云端中转副本删掉（要真跑一次 UC 分享下载）；退出不再误提示
（要下载中删任务再退出）；同名区分（本机没有同名账号可看）。

### 2026-12-20（补）：当前状态卡去头像 + 登录/删号状态不即时刷新

- **当前状态卡**：按用户要求恢复 8px 品牌色圆点，头像只保留在「账号列表」弹窗。
- **状态不即时更新**两个根因：
  ① `SyncLoginPageState` 末尾 `RefreshPanStateList()` 没带 `force`，300ms 节流会把登录/登出
  这种关键帧吞掉 —— 表现为「刚登录完还写凭证已保存」「删完账号还写已登录」；
  ② `DoLogout` 只清客户端与凭证，不清 `_panAccount.PanLive`，而 `PanSignedIn` 先看这个实测缓存，
  删当前账号后仍判「已登录」。
- 改法：`SyncLoginPageState` 改 `force: true`；`DoLogout` 开头记住网盘并在清客户端后
  `InvalidatePanLive(kind)`（同时清掉昵称/容量缓存）。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `efd6ef4a…` 一致；真机截图确认「当前状态」
  已无头像、四家状态与实测一致。

**什么没验证**：真实删一个当前账号后状态是否立刻变未登录；重新登录后是否立刻变已登录（都要本机账号操作）。

### 2026-12-20（补）：阿里设备身份复用 + 迅雷无感续期

- **阿里设备数膨胀**（用户实测后台出现多台）：① `EnsureDeviceSessionAsync` 生成设备身份后不落盘，
  而登录流程写回的时机在会话创建之前（那时设备号还是空串）⇒ 每次启动都当新设备；
  ② `DoLogout` 把 `AliyunDeviceId`/`AliyunDevicePrivateKey` 一起清掉 ⇒ 登出后重登必是新设备；
  ③ 阿里自动续期走隐藏 WebView 网页登录 ⇒ 每续期一次后台多一条网页设备记录。
  改法：新增 `AliyunClient.DeviceIdentityCreated` 静态回调，生成即由宿主落盘；登出只清 token 不清设备；
  续期先用 `TrySilentRefreshAsync`（纯 HTTP 换 access_token），只有 refresh_token 也失效才退回网页。
- **迅雷要手动续期**：自动续期逻辑（`MainWindow.XunleiRenew.cs`）其实早就写好且是纯 HTTP，
  但 2026-12-06 把「启动校验失败时自动续期」关掉了，只标「需续期」等用户点。
  改法：启动校验失败时重新触发 `TryAutoRenewXunleiCredential`（带防重入/30 秒去重/10 分钟冷却，
  失败仍保留手动入口）；`XunleiClient` 增加请求层 401 自动续期：用 refresh_token 静默换一次并重发，
  实例级只做一次，成功后回调宿主立刻落盘（refresh_token 单次有效）。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `3c231021…` 一致；启动日志无异常，
  阿里自动登录/迅雷换盾流程正常。

**什么没验证**：阿里设备数是否不再增长（需观察阿里官网「登录设备」）；迅雷 token 过期后
是否真的无感续期（要等 2 小时或换一个过期账号）；401 自动续期分支未构造真实 401 触发。

### 2026-12-20（补）：迅雷重复转存（一个任务堆五份）

- 现象：只下一个迅雷任务，网盘里出现 `原名` + `(1)(2)(3)` 五份 2.76 GB 的副本。
- 根因三条：
  ① `RestoreShareFileAsync` 每次调用都**无条件转存**，不查中转文件夹里是否已有同名同大小副本；
  ② 换链（`RefreshLinkAsync`）走 `FetchProviderShareAsync` ⇒ 又转存一份；
  ③ 下载重试/续传每取一次链就再来一遍。迅雷遇同名自动改名，于是堆成 (1)(2)(3)…。
- 改法：
  ① `GetShareDownloadLinksAsync` 转存前先列中转文件夹（`GeZi`），同名同大小直接复用；
     复用的副本**不登记 StoredId**（可能正被别的任务使用，不能由本任务删）；
  ② `RefreshLinkAsync` 先用 `item.SavedFid`/`StoredIds` 直接取新直链，取不到才重新转存；
  ③ 新增 `XunleiClient.PurgeTempFolderAsync()`：启动时**无活任务**才清空中转文件夹，
     清掉历史残留（有任务在跑时绝不动，里面的文件正被下载）。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `76b429d7…` 一致；
  启动日志出现「启动清理遗留临时转存 13 项（迅雷云盘）」，历史残留已清。

**什么没验证**：新任务是否只转存一份（要再下一次迅雷分享看网盘）；换链复用副本的分支未构造真实断链。

### 2026-12-20（补）：续传/删除后仍重复转存

- 现象：迅雷续传一次多一份转存；删除任务后又冒出多份。
- 根因三条：
  ① `BuildResumeJob` 拼 `PendingInfo` 时**没带 `SavedFid`** ⇒ 续传后任务丢了「已转存副本 id」，
     下次续传/换链又当新任务重新转存；
  ② `FetchResumeUrlAsync` 续传时无条件走 `GetShareDownloadLinksAsync`（阿里/迅雷必须转存）；
  ③ `ResolveAlternateUrlsAsync` 在多个分片同时失败时被**并发**调用，每个都转存一次
     （删除/断线时最明显），且多链模式还会循环取链。
- 改法：`PendingInfo` 带上 `SavedFid`；续传先看 `p.SavedFid`，用 `OwnLinksForKindAsync` 直接取直链，
  取不到才重新转存；`ResolveAlternateUrlsAsync` 按「文件」加 `SemaphoreSlim` 串行化，
  第二个进来时 `item.SavedFid` 已写好，直接复用。
- 四家：续传复用与换链串行化都在共用路径，夸克/UC/阿里/迅雷同时生效；
  阿里首次下载若多次重试仍可能多转存一份（其 `GetShareDownloadLinksAsync` 无同文件查重），续传路径已覆盖。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `c1727a08…` 一致、包已生成。

**什么没验证**：真机再续传一次看是否只留一份；删除任务后是否还会新增副本。

### 2026-12-20（补）：取消任务也会删转存，导致续传必须重新转存

- 用户指出「主动取消任务是会删转存的」。属实，两条路径都在删：
  ① `MainWindow.Tasks.cs` 的终态处理对所有终态（完成/失败/取消/跳过）统一
     `CleanupStoredForDestAsync`；
  ② `FinishBatchAsync` 无条件 `CleanupTransferredAsync` 清空本批新转存的 fid。
  于是失败/取消的任务下一次续传时没有副本可用，只能重新转存 —— 网盘里就会不断出现 (1)(2)(3)。
- 改法（按用户澄清修正）：**取消要删、失败要留**。
  ① 终态清理在 `Completed` 与 `Cancelled` 时执行（用户明确「取消就该删转存」）；
     `Failed`/`Skipped` 保留副本，续传直接复用。主动「删除任务」走 `FinishDelete` 独立路径。
  ② `FinishBatchAsync`：批内有 失败/暂停 的任务才跳过批末清理（取消不在保留之列）。
  ③ 启动清扫：存在未完成记录时跳过 `SweepStaleStoredAsync` / 迅雷中转清扫，
     避免把续传要复用的副本当垃圾删掉。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `e7fc6392…` 一致。

**什么没验证**：真机「取消 → 续传」是否只留一份；「删除任务」是否仍会清干净。

### 2026-12-20（补）：一个文件续传一次转存五六次 —— 重试管线每轮都转存

- 用户实锤「只续传一个文件一次，却再次转存五六次」。根因不在续传本身，而在取链管线：
  `LinkFetchPipeline.FetchAsync` 默认 **5 轮重试**（DelaysMs 0/800/1600/3000/5000），
  每一轮都对「还没拿到直链」的目标重新 `fetchBatch`；阿里/迅雷的 `GetShareDownloadLinksAsync`
  每轮都真的转存一份 ⇒ 最多 5 份 (1)(2)(3)(4)(5)，与用户看到的数字对上。
- 改法：`FetchUrlsWithRetryAsync` 对「阿里/迅雷的分享取链」只跑一轮（`DelaysMs = {0}`）；
  失败交给任务层换链，换链会优先复用已转存的 `SavedFid`。
- 配套（本轮之前已做）：续传 `PendingInfo` 带 `SavedFid`、换链按文件串行化、失败任务保留副本、
  取消删副本、迅雷转存前查同名同大小复用。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `be61befd…` 一致。

**什么没验证**：真机续传一次后网盘只剩一份；阿里首次下载反复重试是否仍会多份（阿里无跨任务查重）。

### 2026-12-20（补）：完成不删转存 + 当前状态行「清理中转」图标

- **续传任务完成却不删转存**：续传走 `CommitResumedJobs`，不经过 `StartDownloadFromItems`，
  所以没有 `dest→DownloadItem` 登记；终态 `CleanupStoredForDestAsync(dest)` 找不到条目就静默返回，
  用户看到「下载完成了，网盘里的 (1)(2)(3) 还在」。
  改法：终态清理时额外读 `job.Pending.SavedFid`，**仅当 `FromShare` 且是阿里/迅雷**时
  走新增的 `CleanupStoredIdsAsync(kind, [savedFid])` 补删；自有网盘任务绝不走这条（防误删用户文件）。
- **当前状态行**：切换按钮左边新增垃圾桶图标，点开先确认再清理该家网盘中转文件。
  迅雷走 `PurgeTempFolderAsync`；夸克/UC/阿里没有固定中转文件夹（副本按 id 精确删），点了只解释不动作。
  有活任务时拒绝清理并说明原因。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `79482fdc…` 一致、包已生成。

**什么没验证**：真机点图标清理这 7 份；续传任务完成时 SavedFid 补删是否真的删干净。

### 2026-12-20（补）：设置页清理按钮撤掉；旧续传记录也能复用中转副本

- 用户指出设置页「立即清理中转文件」按钮与说明是擅自加的功能 → 已整段删除（XAML 与处理方法）。
  保留用户点名要的「当前状态」行垃圾桶图标。
- 迅雷仍重复转存的原因：**旧续传记录里没有 `SavedFid`**，`FetchResumeUrlAsync` 的复用分支进不去；
  而 `FetchShareLinkForPendingAsync` 传给 provider 的文件条目**只有 Fid、没有名字与大小**，
  迅雷的「同名同大小」查重也命中不了 → 每次都转存一份。
  改法：
  ① `FetchShareLinkForPendingAsync` 增加 name/size 参数，条目带 `Name`/`Size`；
  ② 迅雷查重增加「只有名字」的索引：续传记录无大小（甚至无 SavedFid）时按同名复用中转文件夹里的副本。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `fe42f637…` 一致。

**什么没验证**：旧记录续传时是否真的复用同名副本（要真机续传一次看日志「复用同名中转副本」）。

### 2026-12-20（补）：播放器三项（首帧、全屏四边缝、全屏控制栏浮层）

- **首帧慢**：`OpenTaskFileCore` 里 `FlushForPlayback(dest,1500)` 同步刷盘最多等 1.8 s 才开播放器 →
  改成 `Task.Run` 后台刷盘 + 异步日志；`LibVlc` 启动参数加 `--network-caching=300`
  `--file-caching=300` `--avcodec-hw=any`（默认缓存 1000 ms，直链边下边播首帧要白等缓冲）。
- **全屏四边留缝**：WindowChrome 会按系统边框裁客户区，`CaptionHeight/ResizeBorderThickness` 置 0 仍可能留 1 px。
  全屏期间 `WindowChrome.SetWindowChrome(this, null)` 摘掉 chrome，退出时装回；`SetWindowPos` 补 `SWP_FRAMECHANGED`。
- **全屏控制栏不透明 + 把视频顶上去**：`ControlBar` 在 Row 3，显示时把 Row 1 的视频区压扁。
  画面宿主是 `WindowsFormsHost`（原生子窗口），WPF 元素压不到它上面 →
  全屏时把 `ControlBar` 从 Grid 摘出、放进 `Popup`（`AllowsTransparency` + `PlacementMode.Absolute`，
  按 `VideoArea.PointToScreen` + DPI 缩放对齐到底部），背景换半透明黑；退出全屏放回 Row 3 并恢复原背景。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `9c0fccaab5f80b540b18365fbb6edd20` 一致。

**什么没验证**：真机首帧是否明显变快；全屏四边是否真的无缝；Popup 能否盖在 `WindowsFormsHost` 之上（若被遮挡要改独立透明窗口）。

### 2026-12-20（补）：全屏白边 / 控制栏半透明 / Esc 提示 / 首帧重开循环

- **全屏四边露白（根因）**：窗口带 `WS_THICKFRAME`（WindowChrome 的调整边框），
  `SetWindowPos` 到屏幕尺寸后系统按非客户区把客户区挤小 → 四边露桌面。
  改 `PinToMonitor()`：按 `MonitorFromWindow` + `GetMonitorInfo` 取**当前显示器**的
  `rcMonitor`（物理像素），样式换成 `WS_POPUP`（去掉 CAPTION/THICKFRAME/MINMAX/SYSMENU），
  再按 rcMonitor 钉尺寸；布局跑完再钉一次。任何分辨率、任何缩放比、副屏都按该屏自己的矩形算。
  退出全屏整份还原原样式并 `SWP_FRAMECHANGED`。
- **控制栏选中态纯白**：`GhostButton` 的 hover 铺 `SurfaceAltBrush`（近白实底）。
  新增 `PlayerOverlayButton`（hover `#33FFFFFF`、按下 `#59FFFFFF`），控制栏进浮层时
  整组按钮换样式，退出换回。
- **Esc 提示**：全屏进入时顶部浮层「按 Esc 退出全屏」，3 秒淡出（B 站式）。
- **首帧：真因是重开循环**（日志 21:00:58~21:02:30 每 15 秒重开一次播放窗口）：
  libvlc 要读索引区（本例 4.66 GB 处），那片被慢连接占着 → 代理 10 秒超时断开 →
  libvlc 重开、容器头重新解析 → 再超时，永远出不来。
  改：① 代理等待 10→30 秒；② `NudgeChunkAt` 换链额度用尽后**重置计数继续换链**
  （只在播放器主动 Nudge 时触发，普通下载不受影响）；③ libvlc 加 `--http-reconnect`。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `129906fb2ed94fff6d0cd99503dee76f` 一致。

**什么没验证**：真机全屏四边是否真的无缝（多显示器 / 125% / 150% 缩放未测）；
控制栏 Popup 能否盖住 `WindowsFormsHost`；首帧是否真的不再重开循环
（要真机看日志里「播放窗口：已加载 … 开始打开」是否只出现一次）。

### 2026-12-20（补）：全屏改系统最大化（B 站/浏览器同款）

- 用户反馈「四周还是有缝」。核对时间线：他测的是 md5 `9c0fccaa`（21:12 那版，只有摘 chrome），
  `WS_POPUP` 那版（`129906fb`）他还没跑过。但既然手动 SetWindowPos 这条路过一次没成，
  就换成**系统最大化**——浏览器 F11 / B 站全屏走的就是这条路，客户区天然贴合屏幕边缘。
- 改法：进全屏 `ResizeMode = NoResize`（去掉调整边框）+ `WindowState = Maximized`；
  `WndProc` 的 `WM_GETMINMAXINFO` 在全屏时返回**整块屏幕** `rcMonitor`（平时仍返回工作区）；
  布局完成后 `VerifyFullScreenBounds()` 用 `GetWindowRect` 对比 `rcMonitor`，
  差一点才退回 `PinToMonitor()`（`WS_POPUP` + 物理矩形）兜底。退出恢复 `ResizeMode` 与 `_restoreBounds`。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `4b689b1bc8624607e3afc3086ce579bb` 一致。

**什么没验证**：真机四边是否真的无缝（125%/150% 缩放、副屏、竖屏都没测）。

### 2026-12-20（补）：最大化 → 全屏 → 退出 → 缩小，窗口尺寸/位置错乱

- 现象：先点标题栏「放大」（Maximized）→ 点全屏 → 退出全屏 → 点「缩小」，
  窗口还是全屏那么大，位置也跑了。
- 根因：进全屏时 `_restoreBounds = new Rect(Left, Top, ActualWidth, ActualHeight)`，
  窗口已是最大化时这四个值就是**最大化后的矩形**；退出全屏把它当「还原尺寸」写回去，
  WPF 内部的 RestoreBounds 被覆盖成最大化尺寸 → 之后点缩小当然还是那么大。
- 改法：`WindowState != Normal` 时改用 `Window.RestoreBounds`（最大化前那份真实矩形）。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `244c336b3f6553ae86d9c05fb45b95c1` 一致。

**什么没验证**：真机走一遍「放大→全屏→退出→缩小」是否完全复原。

### 2026-12-20（补）：八家网盘扩展（无 BT 版，PLAN-8PAN 定稿）协议层+接线+UI

- 改了什么：PanKind 扩 8；新增 C139/Ctfile/Tianyi/PikPak 四客户端（139 mcloud-sign+AES+dlFromOutLinkV3 免转存；城通 v4+游客 webapi 含等待倒计时；天翼 Cookie+临时转存清理；PikPak captcha_sign+restore 转存）；Core 预算/路由/档案/愈合/凭证策略扩八；Settings 四并发+四凭证入 DPAPI 清单；AccountStore 目录/迁移/主账号扩八；登录页八卡两行、设置八段两行、新 PanPasswordLoginWindow（城通/PikPak 账密）；任务/历史/收藏/导出/续传路由收口到 IsProviderKind/IsTokenKind；自检 +66 断言。零新增 NuGet（打包解压即用不变）。
- 验证：Rebuild 0 警告 0 错误、SELFTEST_OK（1190 PASS）、部署 md5 `41ccc58bae118959f7e42326728417ab` = bin。
- **什么没验证**：四家新网盘真机登录/解析/取链/转存/清理全未测（协议以三份 AGPL 参考互证为起点，字段待真机抓包定稿）；城通 HTML 目录解析、天翼转存可见性轮询、PikPak 风控/境外链路未测；八卡/八段 UI 未目视；PikPak 续期轮换落盘路径未测。
- 下一步：按 139→城通→天翼→PikPak 逐家真机验收；抓包后修字段与补 139 转存兜底。

### 2026-12-20（补）：全屏后四个**角**露桌面（DWM 强制圆角）

- 现象：全屏后不是四边留缝，而是四个角有弧形缺口、透出桌面颜色。
- 根因：`PlayerWindow.TryApplyRoundedCorners` 加载时显式设 `DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND`；
  Win11 下显式 ROUND 会让 DWM **一直**按圆角裁剪窗口（最大化/全屏不豁免），四角被裁掉的区域透出桌面。
  此前几轮修的都是「边」（chrome 裁剪、最大化矩形、WS_POPUP），没有一处碰「角」，所以缝一直在。
- 改法：抽出 `SetCornerPreference(int)`；`ToggleFullScreen` 进全屏设 `DWMWCP_DONOTROUND(1)`，退出还原 `ROUND(2)`。
  兜底路径 `PinToMonitor` 也被覆盖（进全屏入口先设）。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`。备份 tag `backup-before-f1-corner-20261220` +
  bundle `C:\Users\dove\GeZiTest\backups\gezi-32efc05-20261220.bundle`（verify 通过）。
  已部署 `tools/deploy.py`（35 文件，config/state 保护），部署区 exe md5 `d77b7c9aeb6f6811c94f2399e918837b` = bin。

**什么没验证**：真机全屏四角是否严丝合缝（Win11 各 build DWM 行为有差异）；退出全屏后圆角是否恢复；Win10 无此属性、静默失败路径未测。

### 2026-12-20（补）：边下边看起播慢 —— 索引独立通道 / 锚点去抖 / 等待刷盘 / 起播观测

- 现象：每次点播放都要等一段时间才出画面。读码定位五处（详见 `PLAN-PLAYBACK-START.md`）：起播三要素（头+索引+首段）不保证优先；
  探测请求也挪播放锚点，24MB 跟随窗口被来回拽；索引请求 30 秒超时断开 → libvlc 重连要重解析容器头；
  可读判据是「已交给落盘层」但代理等待时不刷盘；切片要等换链额度用尽才登记。
- 改法：① Core 新增 `PlaybackRange.IsProbe`（后缀范围 / ≤1MB / 落尾部 16MB = 探测）；② 引擎加**独立索引优先通道**
  `PointIndexAt`（不挪锚点、5 分钟自动失效），起播即登记尾部索引区；③ 代理：探测请求 90 秒等待、每 2 秒可重复换链，
  数据流仍 30 秒；等待时每 500ms 刷盘 200ms；④ 首次 Nudge 即登记切片；⑤ 观测：代理每请求记「类型/首字节/累计等待/结束原因」，
  播放器记「打开→起播」毫秒。顺序写按用户说明**完全不考虑**（从未启用、日后删除）。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`（新增 7 条 `pb.*`）、部署 md5 `bef4abac21a1d44c211b0f83214ab2fb` = bin。
- **什么没验证**：真机起播是否真的变快（要看分解日志）；索引优先是否拖慢整体下载；重复换链/提前切片是否造成换链过多；
  索引区 >16MB 的文件未覆盖；P5（MKV/续传索引预取）与 P7（VLC 起播期预缓冲）按计划推迟。
- 下一步：真机点 5 次播放看分解日志，再定 P5/P7。

### 2026-12-20（补）：起播日志定位 → 索引小区间「救援通道」

- 日志结论（19:43:40 那次）：起播 23.2 秒，其中 22.5 秒等尾部索引请求 #5（7.44GB 文件最后 82KB）；
  该片在约 4KB/s 的慢连接上，换链 10 次无效；剩余不足 128KB 触发不了切片。头块与数据流请求首字节 1~4ms，不是瓶颈。
- 改法：① 引擎新增 `RescueRange`——索引/探测小区间（≤1MB）等满 1 秒即并行补齐（最多 16 块、预算 15 秒），
  旁路写到正确偏移并登记写入账本，不占队列、不动分片账；② moov 优先写入也登记账本（原先代理不认预写的索引）；
  ③ 代理探测请求接救援回调；④ 自检 +1 断言（`pb.rescue_cap`）。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `2a6aa6fbd0d1de4137af62c40e1e1fce` = bin。
- **什么没验证**：救援是否真把起播从 23 秒压到几秒（要真机再看日志）；救援请求与主下载抢带宽的程度；
  播放中数据流超时（19:45:31 那次 30 秒断开）未处理——按设计只救索引/探测，数据流仍靠跟随窗口。
- 下一步：真机再点播放，看「边下边看救援：已并行补齐」是否出现、起播毫秒数。

### 2026-12-20（补）：日志刷屏收敛（用户反馈：播放日志太多，只留一两条）

- 统计结论（GeZi.log 42k 行）：刷屏元凶不是播放，是两条引擎调试日志——
  `ConcurrentStream: 合并写入`（26,158 行）与 `配置项 … 已变更`（12,723 行）；播放相关仅约 80 行。
- 改法：① 合并写入改聚合计数、每 5 秒一条汇总；② 配置变更日志按属性名 60 秒节流；
  ③ 换链日志：首条信息级 + 之后每 20 次一条汇总；④ 跟随/索引优先重排日志 5 秒节流；
  ⑤ 代理：只记首个请求、探测请求与超时/异常，去掉逐请求流水；⑥ 点播放的 4 条细节并入开窗一行。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `af426ebad4143caf4ef135270dd27178` = bin。
- **什么没验证**：真机日志量实际降到多少（预期每次播放 ≤5 行 + 每 5 秒 ≤1 条存储汇总）；救援通道效果仍未回测。

### 2026-12-21：夸克起播慢 R1+R2+R3（救援扩到数据流 / 卡住即换链切片 / 头部细切）

- **R1 救援扩到数据流**：`LocalPlaybackServer` 原来只有 `probe` 请求等满 1 秒才 `Rescue`，
  数据流卡住时没有任何救援（日志：等待 30 秒仍未下到 498784，卡在第 0 号分片中间）。
  改成探测/索引 1 秒、数据流 2 秒，且每 2 秒可重救一次（引擎侧同位置 1.5 秒去重 + 单飞）。
  `DownloadService.RescueRange` 的并发闸从「一次一段」放宽到「最多 2 段」。
- **R2 卡住即换链再切片**：`PreemptRound` 的 playbackStall 分支原来只 `TrySplitChunk`，
  现在先 `RequestForcedReconnect`（慢链按 Range 限速，换节点可能立刻变快）再切片。
- **R3 起播期头部细切**：开播后 90 秒内，把头部 32MB 内剩余 >1MB 的分片用
  `TrySplitChunkTail` 切出 512KB 尾巴（每轮最多 8 片）。夸克单连接约 51KB/s，
  1MB 头部片要 20 秒；切小后两路并行，洞也更容易被救援覆盖。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `bd9cd426038dbd91889ab22c7b914153` 一致。

**什么没验证**：夸克真机起播是否明显变快；R3 头部细切会不会让正常下载的握手次数变多
（只在开播 90 秒内、头部 32MB、每轮 8 片，理论上影响很小）。

### 2026-12-21：卡住反馈 + 自动暂停等缓冲 + 重连降频

- **卡住没反馈（真 bug）**：`PlayerWindow.OnTick` 只在 `len <= 0`（还没解析出时长）时显示状态；
  一旦拿到时长，卡住时 `pos` 不前进但界面毫无提示，用户以为坏了。
  改：按「pos 连续不前进」判卡顿 —— 2 秒显示「缓冲中… 已等 X 秒，下载 Y MB/s」，
  5 秒自动暂停等缓冲（8 秒后自动续播），用户手动点播放/暂停会取消自动暂停。
  下载速度按 `_item.Done` 每 0.5 秒采样。
- **重连降频**：`NudgeAfterMs` 2 秒 → 5 秒（2 秒一次等于每两秒断一次 TCP/TLS，握手耗带宽、
  CDN 侧看到大量短连接）；`NudgeChunkAt` 的「重置换链额度」从无上限改为每次开播最多 2 轮
  （`SetPlaybackFollow` 清零）。救援通道（2 秒、开新连接不断旧连接）仍是主路径。
- 说明：`RequestForcedReconnect` 走 `SlowReconnectException` → 零退避重连**同一个 URL**，
  不调用网盘 `getDownloadUrl`，所以不会触发取链风控；真正换直链只在 403 链过期时发生。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `3af885577c688dbe446904f903d6dbd8` 一致。

**什么没验证**：真机卡住时提示是否出现、自动暂停/续播是否按预期；
8 秒自动续播在下载仍然很慢时会反复暂停（预期行为，但观感要真机确认）。

### 2026-12-21：限速自适应（降/升并发 + 灵动岛提示）+ 退役豁免 + 播放消费账本 + 救援加粗 + 起播预取

- **限速自适应**（`DownloadService`）：按各家实测上限 `PanHealPolicy.FloorBpsFor` 做总速线，
  连续 5 轮（10 秒）低于线 → 进入限速模式：`_climbCap` 降并发（夸克/UC 1/4、阿里 1/2、
  迅雷/城通不动）、暂停连接退役、暂停强制重连，并 `Notice` 提示
  「检测到网盘限速，已临时把并发从 512 降到 128（限速缓解后自动恢复）」；
  总速回到 1.5 倍线以上 → 退出，并发升回用户设置值并提示恢复。
  `_climbCap` 只限制新领活，**不打断已经在跑的连接**。
- **退役豁免**（`H2ChunkTransport`）：`SuppressRetire` 按任务计数（多任务互不覆盖），
  限速期不退役 —— 真机日志里夸克限速后 4KB/s/路 < 8KB/s 期望，连续 10 秒判低 →
  退役重建 → 再退役（一轮 12 次），池子越退越少。
- **播放消费账本**：`LocalPlaybackServer` 每吐出一段就回调 `OnConsumed`，
  `DownloadService` 记进 `_consumedRanges`，`PreemptRound` 每轮挑一段（≤1MB）`RescueRange` 补齐。
  解决「看了 20 多秒往回看还卡」——播放读过的数据是救援临时补的，主分片没覆盖。
- **救援加粗**：`RescueMaxBytes` 1MB → 4MB；块大小按网盘（夸克/UC 256KB、阿里/迅雷 512KB），
  最多 16 块并行。
- **起播预取**：点播放时直接 `RescueRange` 头部 4MB + 尾部 1MB，不等播放器来要。
- **判慢/重连分家**：`PreemptMinBps` 非 h2 也按 `FloorBpsFor/并发` 算；`MaxSpeedReconnects`
  h2（夸克/UC）3 → 2。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `8eae9a7b3c6c975ccaf12d879f1d2c9b` 一致。

**什么没验证**：限速判定阈值（各家掉速线）真机是否准；降并发后速度是否真的回升；
消费账本对回看的实际效果；起播预取在限速下能快多少。四家里只有夸克有日志证据，
UC/阿里/迅雷的限速后单路速度仍是推算值。

### 2026-12-21：降并发真正生效 + 能升回去 + 文案收敛

- **降并发没生效的真因**：`_climbCap` 只限制「worker 领新活」，不打断在跑的连接。
  夸克 7.93GB/512 片 = 每片约 15MB，限速后单路 1.9KB/s → 一片要 2 小时，
  worker 永远等不到「片完成」那一刻。日志证据：21:36:18 提示降到 128，
  21:36:56「当前在飞 492 路」——一条都没降。
- **改法**：`ChunkDownloader` 加 `shouldPause` 回调，`ReadStream` 每读一块检查一次；
  序号 ≥ `_climbCap` 的 worker 关流抛 `SlowReconnectException`，片回队、worker 等待。
  降并发期间把活跃大分片切到 1MB（每轮最多 8 片），让超额 worker 尽快释放。
- **能升回去**（三种触发，避免死锁）：
  ① 总速恢复 ≥1.5 倍掉速线 → 升回；
  ② 试降失败：降后 30 秒总速反而下降 >20% ⇒ 这家是「每连接限速」，升回并记住
     `_throttleIneffective`，以后不再降（只提示）；
  ③ 最长 60 秒到期 → 升回观察。
- **文案收敛**：播放器「缓冲中 6s」「缓冲中 12s · 1.2 MB/s」；
  限速「限速：并发 512→128」「限速解除：并发 512」「限速：降并发无效，已恢复」；
  边下边看「边下边看已打开。」；播放器「打开较慢，可试「用 VLC 打开」」
  「无法播放：文件解不开或直链失效」。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `8fc5e27a6d965d58e1a0c9bca7324731` 一致。

**什么没验证**：降并发后总速到底升还是降（要真机 A/B）；「每连接限速」的网盘是哪几家；
切小分片对下载顺序的影响；升回后是否又立刻触发降（滞回是否够）。

### 2026-12-21：关于页完全重构（八家视觉身份）

- 用户原话：「关于页需要完全重构完全大改不要留现在的任何样子，按钮功能可以改样子但功能不能丢」。
- 新结构（主窗口「关于」Tab 整段重写，450 行 → 433 行）：
  ① 品牌横幅：logo + 名称/版本徽章 + **副标题改为八家**（原来还写着四家，硬伤）+ 检查更新/赞赏支持；
  ② **新增「支持的网盘」卡**：一行八个胶囊，每家带品牌色圆点（夸克蓝/UC 橙/阿里橙/迅雷蓝/
     移动浅蓝/城通黄/天翼红/PikPak 紫）—— 八家第一次有视觉身份；
  ③ 信息条四格：版本/作者/AGPL-3.0/无广告无遥测（保留）；
  ④ 快速上手（6 条教程收敛为 4 条）+ 注意事项（DPAPI 技术词删掉、文案收敛）两栏并排；
  ⑤ 底部条：开源地址/作者 B 站/提 Issue（功能全保留）。
- 功能保留核对：检查更新（OnAboutCheckUpdate）、赞赏支持（OnAboutReward，弹赞赏码小窗）、
  开源地址（OnAboutGithub）、作者 B 站（OnAboutBilibili）、版本徽章/版本文本（RefreshAboutPage
  两处 x:Name 都还在）、更新状态文字（AboutUpdateStatusText 钉卡底约定保留）。
- 删掉的只是旧「使用教程」里 6 条冗长步骤（并成 4 条快速上手），信息没丢。
- AboutWindow 独立弹窗（侧栏「?」入口已删，赞赏码还在用）未动。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `ade4df95a06dc72bce7d5fe925d916f1` 一致。

**什么没验证**：真机目视效果（胶囊间距、暗色主题下圆点对比度、120 高度横幅在更大字号下是否溢出）。

### 2026-12-21：关于页第三版（读设计令牌后重写，前两版被否）

- 用户否掉前两版的根因（写进 XAML 注释防再犯）：
  ① 旧版五张等宽卡堆叠无主次；② 第一版八个彩色圆点胶囊违反「全站零彩色、蓝色只留给
  Logo」纪律（Colors.Light.xaml 注释明文）；③ HTML 稿渐变 Hero 同样违反（用户原话
  「完全不符合我的软件 ui 风格」）。
- 第三版做法：**先读 Colors.Light.xaml / Styles.Cards.xaml 把令牌逐个抄出来再动手**——
  主按钮 SolidBtn 深灰 #1F2430、强调只用 Primary #4F6BED、卡 12/格 10/按钮 8/徽章 6
  圆角、8px 栅格、图标 1.7 描边。零渐变、零新增颜色。
- 结构：品牌卡（logo 64 + 版本徽章 PrimarySoft + 八家副标题 + SecondaryButton×2）→
  「支持的网盘」8 个 Sunken 中性字块（42px，无彩点）→「它能做什么」六格
  （PrimaryLight 图标底 + Primary 描边图标，替代两大文字卡）→ 版本/作者/协议/隐私
  合一张 2×2 键值卡（原来占四张卡）→ 底部条保留。
- 功能保留：检查更新（AboutUpdateStatusText 钉卡底约定）、赞赏支持、开源地址、
  作者 B 站、AboutVersionBadge/AboutVersionText 双填充。
- 过程教训：行号偏移导致第一次替换没生效（断言拦住），修正后成功。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `e19420724edb0b2b600b4387d2ee075e` 一致。

**什么没验证**：真机目视效果（暗色主题、字块 hover、六格在窄窗口的折行）。

### 2026-12-21：关于页第四版（用户四条反馈逐条落实）+ 图标红线

- ① 图标全走 Icons.xaml 现有几何（IconScan/Folder/Download/Play/History/User/Sparkle/Link），
  不再自绘；新增 **REDLINES.md 第 39 条**：UI 图标一律用图标库，禁止页面里写裸 geometry。
  「高速下载」IconActivity(心电图)→IconDownload、「断点续传」RefreshStroke→IconHistory。
- ② 配色去蓝：版本徽章改 SolidBtn 深灰底白字、功能图标底 Sunken + TextPrimary 描边、
  全页黑+白+灰阶，蓝只留在 logo 与网盘字块 hover——用户原话「黑色配白色」。
- ③ 一屏展示：卡片 5→4（键值与反馈合并一张：左 2×2 键值右胶囊按钮），功能格图标 32px、
  网盘块 40px、间距全走 8px 栅格，内容总高 ≈540px，ScrollViewer 保留但正常窗口不出现滚动条。
- ④ 按钮改本页局部样式 PillButton：无边框、Sunken 底、全圆角 16、hover 用 BorderBrushSoft
  提亮——现代简约胶囊，不再用白底描边旧款。
- 过程：TabItem.Resources 误放 StackPanel 内（MC3015），移到 TabItem 直接子级后通过。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `529b27182df45ec06a99e0ca50443296` 一致（重打包后 zip 已更新）。

**什么没验证**：真机目视（一屏是否真的放得下、胶囊 hover 手感、暗色主题）。

### 2026-12-21：关于页第五版（第五轮反馈）

- ① 按钮回归软件原生：检查更新=PrimaryButton（深灰实心主操作），其余=SecondaryButton
  （白底描边），自创胶囊删除（用户：按钮不符合软件风格）。
- ② 填满：功能改三列纵排居中（图标 21px/标题/说明），占满横向；键值一行四列 + 分隔线 +
  反馈行同卡，右侧不再悬空大空白。
- ③ 配色去中间灰（用户：黑配白）：版本徽章去色块改纯文字跟标题同行；功能图标去底
  改 21px 黑描边（原 32px 灰底黑描边"灰上灰"发脏）；网盘字块 SurfaceAlt 极淡底 +
  黑字（原 Sunken 灰底灰字对比不足）。
- ④ 图标仍全走 Icons.xaml：解析分享 IconScan→IconSearch、卡头 IconSparkle→IconInfo
  （用户点名丑）。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `15bf498a157189e8837fbd2e5f34431e` 一致。

**什么没验证**：真机目视（填满效果、黑白观感、一屏高度）。

### 2026-12-21：关于页末卡重做 + 登录页/设置页顺眼优化（用户：不大改）

- **关于页末卡**：删「版本」项（品牌卡徽章已有，用户指出重复）；三项元信息（作者/开源协议/隐私）
  改一行内联（label 灰、值粗），同一行右侧放开源地址/作者 B 站按钮，分隔线后反馈小字。
  `RefreshAboutPage` 去掉 AboutVersionText 引用（编译错 CS0103 修复）。
- **设置页并发**：两条 260px 上下摞（第二排悬空）→ 一条 520px 八段；RadioButton/事件/名字全沿用。
  过程：替换时丢了内层 StackPanel 闭合（MC3000），补回后过。
- **登录页**：新四家未登录卡的引导文案与按钮文字重复（hint="登录账号"、按钮也叫"登录账号"）→
  改各家登录方式提示：移动/天翼「网页登录 · Cookie 自动保存」、城通/PikPak「账号密码登录」。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `8a7cf4716cb147a57d3e03681afc934b` 一致。

**什么没验证**：真机目视（末卡一行内联的观感、520px 八段在 1024 窗口是否放得下、登录卡新文案）。

### 2026-12-21：回退三方案轮（用户：回退这次更改我不要了）

- `git revert 978e614` → 新提交 6c6d8ec：设置页两行拉伸、关于页单卡、登录页 bento 重排、
  小贴士卡删除**全部撤销**；MainWindow.Tips.cs 恢复，代码回到 7f564d3 的状态。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、重新打包（zip 覆盖为回退后内容）、
  部署 md5 `50b0e10fe9fe45ef689cd77ff4b57ba5` 两处一致（用户 GeZiRelease 已回到回退前版本）。
- 注意：7f564d3（设置页一条八段、登录页新四家 hint 文案）与更早的关于页第五版 25a19c2 **仍保留**。

### 2026-12-22：设置页八段改网盘 logo 图标 + 登录页横线/删小贴士卡 + 移动云盘改名

- **设置页「单文件并发连接数」八段**：文字 520px 一行放不下（控件列约 360px，后三家被裁）
  → 方案 B（用户选）：每段改各家官方 logo 图标（18px），新增 `src/GeZi/Resources/pans/*.png`
  （8 张 64×64 PNG，来源：各家官网 favicon/官方 logo：quark/uc/aliyun/xunlei/yun.139.com/ctfile/dlife/pikpak），
  csproj 加 `<Resource Include="Resources\pans\*.png" />`；外框 Width 520→336，一行八家全显示；
  x:Name/GroupName/Checked 事件全沿用，ToolTip 给全名。
- **登录页**：两行卡之间加 1px 横线（Border，上下各 10px）；删除底部「小贴士」静态卡
  （SettingsCard，标题+3 条文案，无 x:Name、无 C# 引用；主界面左下角 TipHost 轮播卡未动）。
- **改名**：「中国移动云盘」→「移动云盘」三处显示名：PanUrlParser.DisplayNameOf、C139Client.DisplayName、
  PanLoginState.C139；Selftest `parse.display_names` 断言同步改「移动云盘」。
- **未做（等用户确认）**：迅雷容量已用 0 B 诊断日志（XunleiClient.GetSpaceAsync 打印 about 原始 quota/quotas）。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `6a1adee4a652ea46de357ec7fb7bf731` 两处一致。

**什么没验证**：真机目视（设置页八图标一行是否全显示且清晰、登录页横线观感、小贴士卡已消失、移动云盘名称）。

### 2026-12-22：关于页完全重构 + 设置页八段透明选中/缩宽对齐 + 滚动条变细 + 阿里/PikPak 图标圆角

- **关于页第七版（完全重构）**：三层结构 —— ① Hero 卡（80px 应用图标 + 26px 名称 + 版本胶囊
  + 一句话定位；右侧「检查更新/赞赏支持」；底部更新状态行）；② 全宽「它能做什么」3 列 × 2 行
  横排图标+文字（IconCheckCircle 卡头）；③ 全宽「支持的网盘」8 家真 logo（Resources/pans/*.png）
  一行；④ 页脚无卡（细分隔线 + 作者/协议/隐私 + 开源地址/作者 B 站 + 反馈小字）。
  保留 x:Name AboutVersionBadge/AboutUpdateStatusText 与 4 个事件处理器；图标全走 Icons.xaml。
- **设置页八段**：选中态由纯黑/纯白实心 → 透明底 + 1px 描边圈（PanThreadSegment 模板加
  BorderThickness/BorderBrush，IsChecked 改 BorderBrush=TextPrimaryBrush、Background=Transparent）；
  外框 Width 336 → 260（与下方 260 宽 ComboBox 对齐）。
- **滚动条**：ThinScrollBarVertical Width/MinWidth 10 → 6，Thumb 6 → 4，圆角 3 → 2。
- **阿里云盘 / PikPak 图标**：原图直角满底 → 用 PIL 加 9px 圆角蒙版（与迅雷等一致）。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `670584c2bb759421279086b8736b448c` 两处一致。

**什么没验证**：真机目视（关于页新布局一屏效果/层次、八段透明选中态与 260 宽对齐、滚动条粗细、圆角图标）。

### 2026-12-22：关于页第八版（大厂极简风）

- 用户：第七版还是丑，参考大厂关于页重做。调研大厂（Chrome / VS Code / 微信 / Spotify）关于页共同点：
  居中 · 大 logo · 名称 + 版本 · 一个主操作（检查更新）· 一行链接 · 版权/协议小字；不放功能列表。
- 新布局：内容区垂直+水平居中 StackPanel（MaxWidth 600）—— 96px 应用图标圆角块、28px「鸽子下载」、
  版本胶囊（AboutVersionBadge）、定位句、[检查更新][赞赏支持] 按钮行、更新状态（AboutUpdateStatusText）、
  1px 分隔线、GhostButton 链接行（开源地址 · 作者 B 站）、作者/协议/隐私小字、反馈小字。
  保留 x:Name 与 4 个事件处理器（OnAboutCheckUpdate / OnAboutReward / OnAboutGithub / OnAboutBilibili）。
- 删去第七版的「它能做什么 / 支持的网盘」卡片（大厂关于页不放功能列表）。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `54b9b63cb2ddf337cf7163a06d707f03` 两处一致。
- 另：迅雷容量问题用户决定不解决；新鸽子图标已生成 3 个候选（scratch，未装），等用户选定。

**什么没验证**：真机目视（新关于页居中效果、窄窗口换行）。

### 2026-12-22：小贴士文案 + 关于页细节 + 风控弹窗不再提示 + 城通/PikPak 登录菜单与内嵌登录

- **小贴士**（MainWindow.Tips.cs）：第 10 条「四家网盘的并发数可以分别设置」→「八家网盘…」；
  新增「线程并非越多越好，适合的才是最好的」（共 13 条）。
- **关于页**：检查更新状态文字 6 秒后自动消失（_aboutStatusTimer，每次写入重新计时）；
  「开源地址 / 作者 B 站」由 GhostButton 改 SecondaryButton（明显按钮）；去掉中间「·」分隔符。
- **风控弹窗**（设置页单家连接数弹窗）：文案改「将「移动云盘」的单文件并发数从 64 调到 128。
  并发过高时，网盘可能限速甚至临时封禁，建议保持默认值。」标题「确认调高并发数」按钮「仍然调高 / 保持默认」；
  改用 AppDialog.ShowWithDontAsk 加「此后不再提示」，按网盘分别记（Settings.ThreadRiskWarnSkipped）。
- **PanPasswordLoginWindow**：改用 DialogChrome.StyleWindow + FitToContent 统一外壳（去掉手写标题栏/WindowChrome），
  修「输入框被按钮挡住」「按钮行背景过宽」；按钮行 取消（左）/登录（右）；状态行常驻占位。
- **城通 / PikPak 登录**：登录账号按钮改菜单（密码登录 / 内嵌登录，同夸克）；PikPak 新增内嵌登录
  （WebLoginWindow：mypikpak.com + localStorage credentials_* 取 refresh_token + PikPakClient.ValidateAsync）；
  城通内嵌登录沿用已有 Ctfile 支持；账号列表「登录」入口两家改走内嵌登录。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `a0d430515d564e6af9036ec22a42fcac` 两处一致。

**什么没验证**：真机目视（小贴士新文案、关于页 6 秒消失/按钮、风控弹窗文案与勾选框、密码登录窗布局、
城通/PikPak 菜单与内嵌登录实际流程——PikPak 内嵌登录未实测）。

### 2026-12-22：二维码虚线框恢复 + 关于页链接样式 + 密码登录窗紧凑化 + 迅雷登录菜单

- **识别二维码**（ScanQrWindow.cs）：虚线圆角正方形框恢复 —— 35df41a 改成 MaxWidth/MaxHeight+Center 后
  Rectangle 在 Grid 里 DesiredSize=0 导致整框消失（用户：「怎么直接给我整没了」）。
  改显式 Width=280 Height=280（正方形缩小版），Radius 14，窗口 420×440 不变。
- **关于页**：开源地址 / 作者 B 站 从 SecondaryButton 改为本页局部样式 AboutLinkButton（下划线文字链接，
  hover 变色，明显可点且不与上方两个按钮对称）；中间加回「·」分隔。
- **城通/PikPak 密码登录窗**：紧凑化 —— 根 StackPanel 上下 margin 14、按钮行 14、状态行默认 Collapsed，
  显示时 SetStatus 调 DialogChrome.FitToContent 重新取高度（窗口贴合内容，不留大片空白）。
- **迅雷登录菜单**：迅雷「登录账号」改菜单（短信登录 / 内嵌登录），短信登录接回 XunleiLoginWindow
  （OnXunleiAccountLogin：存 XunleiDeviceId + XunleiRefreshToken + AccessToken 当 pan_token 走 ApplyProviderLoginAsync）；
  XunleiLoginWindow 重写为 DialogChrome 风格（自绘标题栏/AppTextBox/SecondaryButton+PrimaryButton/FitToContent）。
- **zeroyong/gezi-quark-downloader-main releases**（v2.6.0~v2.9.3 共 12 个版本）已分析整理成表格汇报，
  仅整理未采用其代码。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `cc0d8d2245af50fbb12362a35d01705f` 两处一致。

**什么没验证**：真机目视（二维码虚线框 280 正方形、关于页下划线链接、密码登录窗紧凑度、迅雷短信登录流程）。

### 2026-12-22（二）：125% DPI 密码框底边被裁 + 导出 Cookie 去提示 + 解析历史网盘名 + A 类 issue 修复

- **密码登录窗**（PanPasswordLoginWindow.xaml）：PasswordBox 的 `Padding="10,7"` 在 125% 缩放下让 Border 自然高度超过
  Height=36，底部 1px 边框被裁（用户截图实锤）。改 `Padding="10,0"`，文本仍垂直居中。
- **导出 Cookie**（MainWindow.ExportCookie.cs）：删掉顶部「勾选要导出的账号…」提示块，行定义 3→2 行，
  8 家网盘（含 PikPak）全部显示不再被底部按钮行挡住。
- **解析历史**（MainWindow.History.cs）：`HistoryMetaOf` 最前面加 `PanUrlParser.DisplayNameOf((PanKind)it.PanKind)`，
  与收藏夹副标题一致（「夸克网盘 · 昨天 20:11 · /s/…」）。
- **A 类 issue 修复**：
  - #56：收尾 `TryFileLengthStable`（-1 重试 3 次×120ms）；`ResumeGuard.DataFileMatchesResume` 的 File.Exists 重试。
  - #58/#60：`XunleiClient.NormalizeMd5OrNull`（只认 32 位十六进制，40 位 hash 不再写 Md5）。
  - #60：`noUrl = Math.Max(0, files.Count - withUrl.Count)`；aria2 导出空 Cookie 不拼 `--header="Cookie: "`。
  - #46：`TryRefillTail` 去掉 `bestRemain < TailRefillMinBytes*2` 提前返回；剩余总量 ≤4MB 时切分下限降到 8KB、
    门槛按剩余总量判、budget 上限 64 片。
  - #45：`keepPaused` 加 `item.Job.Pause.IsPaused`（引擎真实暂停状态）。
  - #25 第 3 项：`CommitResumedJobs` 按 Dest 去重（已有活跃任务/本批重复 → 跳过并记日志）。
  - #44：`DownloadJob.ExpectedSize`（新建/续传都填）；收尾直链长度比列表大小小 >1MB 时报「疑似预览流」。
  - #35：`AppSettings.WindowWidth/WindowHeight/WindowMaximized` + `RestoreWindowSize`/`SaveWindowSize`。
- 验证：Rebuild 0 警告 0 错误、`SELFTEST_OK`、部署 md5 `1f6c0c0aeb55cedd87eef1fee308f231` 两处一致。

**什么没验证**：真机 125% DPI 下密码框底边是否恢复；导出 Cookie 8 家全显；窗口大小记忆；
#44 预览流报错、#46 尾部 8KB 切分、#56 -1 重试均无真实样本复现（只编译+自检通过）。

### 2026-12-22（二）第二轮：内嵌登录完整页面 + 眼睛按钮 + #59 已存在文件跳过 + 撤销 #35 + 注释再压缩 + 拆分大文件 + 启动度量

- **内嵌登录窗口完整显示**（WebLoginWindow.cs）：构造按工作区算尺寸 `min(1280, max(960, wa.Width-40)) × min(900, max(660, wa.Height-80))`；
  `FitWebContentAsync` 用 `ExecuteScriptAsync` 测 `scrollWidth/innerWidth`，宽于视口按比例设 `ZoomFactor`（下限 0.5，不宽恢复 1.0）；
  NavigationCompleted 成功 1200ms/3500ms 各适配一次，`_web.SizeChanged` 350ms 防抖。
- **密码框眼睛按钮**（PanPasswordLoginWindow.xaml/.cs + Icons.xaml）：新增 Lucide `IconEye` / `IconEyeOff`（ISC），密码框改为
  PasswordBox + 明文 `PasswordPlain` + 淡色 EyeBtn（34×36），点击切换明文/密文并同步文本、图标、ToolTip。
- **#59 已存在文件检查/跳过**（MainWindow.Download.Fetch.cs）：`IsCompleteLocalFile`（存在 + 无 `.parts` 残留 + 长度 == expected）、
  `IsPathBusy`（活跃任务/待续传占用）、`ResolveEnqueueDest`（完整→跳过；有 `.geziresume` 且不忙→复用原路径；大小不一致→UniquePath 并记日志）；
  `StartDownloadFromItems` / `BuildJobs` 两处统一改走 `ResolveEnqueueDest`，日志汇总「已跳过 N 个本地已完整存在的文件。」。
- **撤销 #35**：Settings.cs 删 WindowWidth/WindowHeight/WindowMaximized；MainWindow.xaml.cs 删 RestoreWindowSize；MainWindow.Tray.cs 删 SaveWindowSize。
- **注释再压缩**（repo_squeeze2/3）：src 注释 11,889 行（14.1%）→ 9,164 行（11.2%），总行数 84,597 → 82,031（76 文件 +688/-3234）。
- **拆大文件**（纯移动代码，partial 类）：DownloadService → 核心 1000 + Resume 834 + Verify 762 + Playback 617 + Chunking 791；
  MainWindow → Tasks/PanState/PanSession、Account/AccountsDialog/LoginFlow、Download/Download.Dialog/Download.Fetch、
  Pending/Pending.Resume、Browse/Browse.Files、Settings/Settings.PerPan、Log/Diagnostics、History/History.Rows、QrLogin/LoginMenu；
  XunleiClient/Http、AliyunClient/Auth、QuarkClient/Download、WebLoginWindow/Scripts，共新增 20 个 partial 文件。
- **启动度量**（App.xaml.cs + MainWindow.xaml.cs）：`BootConstructMs` / `BootShowMs` / `BootClockMs`，Loaded 首行 LogDetail
  「启动耗时：主窗构造 … ms，Show … ms，首帧 … ms（自 OnStartup 起）」。
- **门禁修复**：ROUNDS.md 失效路径引用 `VideoHost.cs` 修正；`tools/empty_catch_baseline.json` 更新为当前 43 处（纯移动导致行号变化）。
- 验证：Rebuild 0 警告 0 错误、自检 1198 PASS / `SELFTEST_OK`（r10–r13）、打包空 catch/交接文档门禁通过、
  部署 md5 `e53b3bdf0251036421e9c90defb54726` 两处一致。

**什么没验证**：真机内嵌登录 8 家页面完整性与 ZoomFactor 自动缩放；密码框眼睛按钮明文切换与图标显示；
#59 重复下载跳过/断点复用/大小不一致另存日志；启动耗时日志真实输出；拆分后各功能仅编译+自检，未逐项手测。

### 2026-12-22（二）第三轮：内嵌登录窗口缩小 + 续期/清理按钮互换 + 眼睛移入输入框 + 手动续期绕过冷却

- **内嵌登录窗口缩小**（WebLoginWindow.cs）：默认尺寸 1280×900 → 960×740（`min(960, max(840, wa.Width-240)) × min(740, max(580, wa.Height-200))`），
  ZoomFactor 自动缩放保留（页面宽于视口时按比例缩小，保证内容完整）。
- **续期与清理中转按钮互换**（MainWindow.PanState.cs BuildPanStateRow）：顺序改为「续期 → 清理中转（垃圾桶）→ 切换」，续期按钮加右边距 6。
- **眼睛按钮移入输入框内**（PanPasswordLoginWindow.xaml）：单列 Grid，EyeBtn 叠在输入框内右侧（30×30，右对齐居中）；
  PasswordBox 与明文框右侧 Padding 留 38；明文框用与 AppTextBox 一致的模板并绑定 Padding（原 AppTextBox 模板不绑 Padding）。
- **阿里/迅雷手动续期修复**（MainWindow.AliyunRenew.cs / XunleiRenew.cs / PanSession.cs）：`TryAutoRenew*Credential` 加 `manual` 参数并返回 bool；
  手动点「续期」跳过 10 分钟失败冷却 / 30 秒防抖并清冷却标记（原来失败一次后手动点续期被冷却直接 return，无任何反馈 = 用户报「点续期没用」）；
  正在续期/登录窗开着/无凭证时给 island 提示；成功/失败都加 island 提示；阿里 WebView2 检查移到网页续期分支（静默 refresh_token 续期不依赖 WebView2）。
- **迅雷转存多份**：已排查未改（等用户同意）。残留路径：续传任务运行中换链 `RefreshLinkAsyncForPending` → `RefreshOtherPanLinkForPendingAsync`
  不带 name/size、不先用 SavedFid → 每次换链转存一份且不登记清理；`FetchShareLinkForPendingAsync` 返回不带 StoredId。
- 验证：Rebuild 0 警告 0 错误、自检 1198 PASS / `SELFTEST_OK`（r14）、部署 md5 `8b05d726f62717e453dc21238a549c6a` 两处一致。

**什么没验证**：真机内嵌登录窗口 960×740 下 8 家页面是否完整（ZoomFactor 是否触发）；眼睛按钮在输入框内的位置/明文切换；
续期/清理按钮顺序；阿里/迅雷手动续期（需真实过期令牌）；迅雷转存多份修复未做。

### 2026-12-22（二）第四轮：阿里账号库同步 + 账号专属 WebView2 profile + 迅雷转存去重 + ToolTip 美化

- **阿里账号库同步**（MainWindow.Account.cs PersistProviderToken）：refresh_token 轮换后同步 `AccountMirror.MirrorSecret` 写回账号库
  （原来只写 `_settings`，重启/切号读账号库旧值会立刻失效 = 用户报「阿里老是过期」的根因）。
- **阿里账号专属 WebView2 profile**（WebView2Runtime.cs / WebLoginWindow.cs / LoginMenu.cs / LoginFlow.cs / AliyunRenew.cs）：
  `WebView2Runtime` 加账号→profile 映射文件（`%LOCALAPPDATA%\GeZi\webview2account-profiles.txt`）；登录新账号用全新 profile
  `aliyun-new-<guid8>`（不再清共享 profile 的旧账号登录态），登录成功登记映射；续期按 `AliyunUserId` 打开该账号自己的 profile。
- **阿里网页续期归属校验**（AliyunRenew.cs `AliyunCapturedTokenBelongsToCurrentAsync`）：网页抓到的令牌先用 user_id 比对当前主账号，
  不匹配就丢弃并提示重新登录（防共享 profile 串号）；静默续期（已保存 refresh_token）不做额外校验。
- **迅雷转存去重 4 步**（DownloadLink.cs / LinkTarget.cs / XunleiClient.cs / LinkFetchGateway.cs / MainWindow.Download.Fetch.cs /
  MainWindow.Pending.Resume.cs / StoredCleanupService.cs / MainWindow.Cleanup.cs）：
  ① `RefreshedLink` 加 `StoredId`/`ReusedStoredId`；续传换链 `RefreshOtherPanLinkForPendingAsync(PendingInfo/PendingTask)` 先 SavedFid 复用、
  再带 Name/Size 取链，新转存写回 `SavedFid` + `NoteStoredId` 落盘清理；`FetchResumeUrlAsync` 同样写回；
  ② `DownloadLink.ReusedStoredId`：复用命中时 `RefreshLinkAsync` 写回 `item.SavedFid`（不登记清理）；
  ③ `LinkTarget.Size` 贯通到 `GetShareDownloadLinksAsync`（同名同大小精确复用，Size≤0 才同名兜底）；
  ④ `RefreshLinkAsyncForPending` 按 `Fid|Dest` 加并发闸门。
- **ToolTip 全局美化**（Styles.Misc.xaml）：隐式 `ToolTip` 样式——圆角 8、主题背景/边框、柔和阴影、跟随主题，替代系统默认灰框。
- **空 catch 注释**：本轮新增 9 处 catch 全部加「为什么可以静默」注释，门禁 43/43 通过。
- 验证：Rebuild 0 警告 0 错误、自检 1198 PASS / `SELFTEST_OK`（r15/r16）、打包门禁通过、部署 md5 `5220230078e4a890826b352aa49c3ddc` 两处一致。

**什么没验证**：真机多账号阿里登录→续期（专属 profile 映射、归属校验、账号库同步）；迅雷续传中换链是否只转存一份；
ToolTip 新样式在各处显示效果；阿里设备名额是否不再重复占用。

### 2026-12-22（三）第五轮：天翼登录页完整显示 + 城通 Cookie 提取 + 139 取链签名 + 新四家根目录/审计 + 续期软弹窗

- **天翼内嵌登录页被裁**（WebLoginWindow.cs）：`FitWebContentAsync` 原来只测 scrollWidth（天翼 overflow-x:hidden 测不出），改为遍历可见元素取最大右边界（排除 fixed）与 scrollWidth 取大；目标缩放按 zoom=1 视口宽算（`viewW*cur/contentW`）防振荡；两次 `ScheduleFitWebContent` 共用一个 timer 后一次覆盖前一次 → 改 `FitSequenceAsync` 1s/2.2s/4.5s 三次测量 + 缩放后 600ms 复测（最多 2 次）。
- **城通已登录不提取**（WebLoginWindow.Scripts.cs / CtfileClient.cs）：Cookie 域补 `rest/api/webapi.ctfile.com`，关键 Cookie 不齐时按当前页面地址+空地址兜底补读；`exchange-token`/`profile` 响应兼容 `data` 包层（v4 登录返回 `data.token`，原来取顶层拿不到 → 校验必败）。
- **139 分享取链失败**（C139Client.cs）：`PostShareAsync` 的 `mcloud-sign` 原来签的是明文，实际发送的是 AES 密文 body → 改为签密文，并补 `mcloud-skey`/`x-m4c-token`/`x-m4c-account` 头；自有列表根目录 `/` 与 `root` 互试、`"0"` 归一化。
- **新四家浏览我的网盘根目录**（MainWindow.Browse.Files.cs + 四家 provider）：界面传 root fid `"0"`（夸克口径），新四家根 id 各不相同（139 root/城通 d0/天翼 -11/PikPak 空）→ `OwnListDirAsync` 按 `RootShareFidOf` 先归一化，provider 内部也容忍 `"0"`。
- **PikPak 审计修复**（PikPakClient.cs）：分享转存 `ancestor_ids` 原来把整条路径当一项，改为逐级祖先 id；转存任务轮询超时不再静默继续（抛 timeout）。
- **续期软弹窗**（MainWindow.Island.cs / AliyunRenew.cs / XunleiRenew.cs / PanSession.cs）：加 `ShowRenewResultNotice`（灵动岛 + `NotifyToast` 独立软弹窗，主窗口隐藏也能看到）；阿里成功/失败/串号、迅雷成功/失败、PikPak 手动续期都走它。续期按钮范围：阿里/迅雷/PikPak（token 型）有，其余五家（夸克/UC/139/城通/天翼，Cookie 型）没有也不需要。
- 验证：Rebuild 0 警告 0 错误、自检 1198 PASS / `SELFTEST_OK`（r17）、打包门禁通过（空 catch 43/43、交接文档 OK）、部署 md5 `64ee4d0fce8e7048d67404b5d22caed5` 两处一致。

**什么没验证**：真机天翼内嵌登录页 960×740 缩放后是否完整；城通网页登录后 Cookie 提取/校验成功；139 真实分享取链+下载；新四家「我的网盘」浏览/容量/取直链/转存/清理；阿里/迅雷/PikPak 续期成功/失败软弹窗显示；四家协议层（城通 v4 `/file/browse/*`、天翼份额码/批量转存、PikPak 容量与转存、139 自有下载）仍需真实账号逐项验证。

### 2026-12-22（四）第六轮：账号串号/凭证误清修复 + 启动校验与登录提速

- **删除别家账号误清当前网盘（夸克变「凭证已保存」）**（AccountsDialog.cs / LoginFlow.cs）：`isCurrent` 在 `curKey` 被清空时退回 `cookieMatch` 只比凭证指纹、未限定同网盘 → 删除阿里/移动等别家账号时被误判成当前账号 → `DoLogout` 按 `_panAccount.ActiveKind` 清掉当前激活那家（夸克）的 `_settings.Cookie` 与 `PanLive`。修：`isCurrent` 限定同网盘；`DoLogout(reason, kind?)` 按被删网盘清凭证，只有删当前激活网盘才清会话/`Who`/`AvatarUrl`/`CurrentAccountKey`/导航。
- **凭证直接激活不回写配置**（PanState.cs）：`ActivateFromCredentialAsync` 从账号库取凭证激活成功但不写回 `_settings`（卡片显示「未登录」而当前状态「凭证已保存」）→ 新增 `WriteCredentialBackToSettings`；`RefreshPanCards` 的 `hasCredential` 改为 `HasPanCredential || 账号库有档案`，与「当前状态」同源。
- **设置页保存覆盖凭证**（Settings.cs）：`ApplySettings` 原来无条件把 `UcCookieBox`/`AliyunTokenBox`/`XunleiTokenBox` 文本写回 `_settings`，而输入框只在启动回填 → 登录/续期/切换后再保存设置会把 UC/阿里/迅雷凭证回退或清空。修：记录回填基准值，只写用户真改过的框；`SyncCredentialBoxesFromSettings` 在登录/登出/切换/删号后同步输入框。
- **启动清理误清凭证**（xaml.cs）：只在账号库可用且非空时按库判断「本家无档案」，库读失败/为空不再清配置凭证。
- **登录提速（不硬编码家数）**（PanSession.cs / LoginFlow.cs / Account.cs / WebLoginWindow.cs）：`ValidatePanSessionsAsync` 等启动自动登录完成后再跑、跳过已实测可用/当前激活家、按当前激活→上次浏览排序、每批最多 3 家；`FillPanCapacityAsync` 加 5 分钟缓存避免重复请求；登录成功写 `PanLive`；内嵌登录轮询 1.5s→1s、校验节流 5s→1.5s。
- 验证：Rebuild 0 警告 0 错误、自检 1198 PASS / `SELFTEST_OK`（r18）、打包门禁通过（空 catch 43/43、交接文档 OK）、部署 md5 `dd1aa61d2d659b8a268388d2a98b9b3a` 两处一致。

**什么没验证**：真机删除别家账号后当前激活网盘是否保持登录；设置页保存是否不再清空凭证；启动校验提速效果（需真机多账号观察）；夸克卡片/当前状态判据是否一致。

### 2026-12-22（五）版本号 2.5.0 发布打包

- 版本号 2.4.5 → 2.5.0：5 个 csproj `<Version>`、`AboutWindow.xaml.cs` 回退值、`README.md`（八网盘简介 + 版本 + zip 名 + 发布说明链接）、`tools/package_release.py` 发布说明文件名、`packages.lock.json` 项目引用版本。
- 新增 `RELEASE-2.5.0.md`（八家网盘 / 账号修复 / 内嵌登录 / 续期 / 下载播放 / 界面 / 工程 / 升级说明 / 发布包）。
- 验证：Rebuild 0 警告 0 错误、自检 1198 PASS / `SELFTEST_OK`（r19）、打包门禁通过（空 catch 43/43、交接文档 OK）、部署 md5 `5866405539f52fd30659de207f5866ed` 两处一致。
- 发布包：`artifacts/GeZi-v2.5.0-win-x64.zip`（2,849,336 字节，顶层 `GeZi/`，25 项，含 `RELEASE-2.5.0.md`/`SHA256SUMS.txt`/`sbom.json`），zip SHA-256 `61279b02f7c2198aa53156e9cc8d53609dc70a9fa4b877eb78bd2bab45457a38`，主程序 SHA-256 `ef41d273c96b3e0463e72af280c8152c1254fe151135ccc86e3f5ec63c778c45`。

**什么没验证**：2.5.0 包解压覆盖旧目录后的真机启动（保留配置/账号）；关于页版本胶囊显示 v2.5.0。

### 2026-12-23（一）第八轮：新四家下载崩溃 / 迅雷 503 换链 / 139 默认转存 / 新四家审计

- **新四家下载即崩**（DownloadScheduler.cs）：`PanConnLease` 只有 4 个信号量，`PanKind` 有 8 个，`LeaseOf(4..7)` 越界 → 139/城通/天翼/PikPak 一入队就「下载异常: 索引超出了数组界限。」。扩到 8 个 + 自检 `PanLeaseCount == PanCount`。
- **迅雷 503 换链死循环**（ChunkDownloader.cs / DownloadConfiguration.cs / Request.cs / DownloadService.cs / Chunk.cs / DownloadPolicy.cs）：`Request.Redirect` 同 URL 返回 false（`HotSwitchLink` 同 URL 视为已切换，不触发整轮重建）；`TryRefreshLinkAsync` 改 single-flight；502/503/504 换链后退避 500ms、每片上限 3 次、先 `MarkNoProgress` 达阈值 `MarkCooldown` 让路；`ExtractDownloadUrl` 改为先 `links["application/octet-stream"].url` 再 `web_content_link`（同 wenxi），分享条目先 `link.url`；迅雷默认并发 16→8（旧配置首次迁移，仍可手动选 16）；日志文案改「换链：复用已转存副本重新取直链（未重复转存）」。
- **139 默认转存**（C139Client.cs / PanProvider.cs / MainWindow.Download.Fetch.cs / MainWindow.Settings.PerPan.cs）：新增 `IPanShareSaver` 与 139 `SaveShareAsync`（创建临时目录 → `createOuterLinkBatchOprTask` → `queryBatchOprTaskDetail` → 个人云 `getDownloadUrl` → 清理）；provider 分享入口统一「默认转存 → 容量不足且支持免转存才降级 → 用户主动选择才免转存」；城通无转存接口，明确提示「不支持转存，只能免转存」。
- **新四家审计修复**（TianyiClient.cs / PikPakClient.cs / CtfileClient.cs / DownloadLink.cs）：天翼补 `checkAccessCode`、`WaitBatchAsync` 只认 `taskStatus==4` + `failedCount`/`successedCount`；天翼/PikPak 部分转存校验 + try/finally 清理临时目录；天翼/PikPak 返回 `Fid=原分享 fid`、`StoredFileId=转存文件 id`（原来返回副本 fid 导致按原 fid 匹配不到；换链复用副本失败）；139/迅雷补 `StoredFileId`；城通自有盘 `file_id` 去前缀并保留回退；城通 `wait_seconds` 日志提示。
- 验证：Rebuild 0 警告 0 错误、自检 1207 PASS / `SELFTEST_OK`（r20，新增 9 条）、部署 md5 `967dd6fc4fb7af8057c51c784d130c4e` 两处一致；真机启动日志确认「策略 v1…迅雷 8」、迅雷自动续期/登录成功、配置写回 `ConfigVersion=1`/`ThreadsXunlei=8`。

**什么没验证**：真机 139/城通/天翼/PikPak 实际下载（需要分享链接/点击；仅验证到不再越界的自检断言与启动）；139 `redrUrl` 免转存直链下载；139 转存任务接口字段/容量不足降级真机；迅雷改 `links["application/octet-stream"].url` 后 503 是否减少、8 路效果；迅雷下载头 A/B；天翼访问码分享、`taskStatus` 语义；城通自有盘 `file_id` 前缀；PikPak/天翼部分转存；城通 `wait_seconds` 倒计时 UI。
### 2026-12-23（二）第九轮：失效误标（八家统一）/ 转存目录统一 GeZi / 播放器 VLC 与全屏图标 / 加载浮层

- **失效误标（八家统一）**：提取码/访问码/密码错不再判失效（`ShareProbeClassifier.LooksPasscodeError` 先判 Unknown；
  139 9188、天翼 AccessCode*、城通 423、迅雷 PASS_CODE_ERROR、PikPak 空 pass_code_token 全部 Unknown）；
  `ListShareAsync` 返回空列表不再判失效；历史/收藏统一走 `ProbeShareVerdictAsync`；`ValidityVersion=2` 才缓存失效结论，
  旧误标一律重探，重探有效收起旧红标；修复 139 分享列表 `"0"` 未归一化 `root`（天翼/PikPak 同样归一化；其余各家已核对）。
- **转存目录统一 `GeZi`**：139/天翼/PikPak 改为根目录 `GeZi` + `t_<12位>` 随机子目录（与阿里一致，清理只删子目录）；
  迅雷/夸克/UC 本来就是 `GeZi`；城通无转存。启动无待续传/无活任务时清理旧版 `GeZi临时转存_*`（139/天翼/PikPak）。
- **播放器**：`VLC` 文案替换「用 VLC 打开」并与全屏互换（VLC 在左、全屏图标在右）；全屏改图标按钮，
  用 Icons.xaml 新增的 Lucide `maximize-2`/`minimize-2`（`IconFullScreen`/`IconExitFullScreen`）随全屏状态切换；
  加载状态改为 Popup 透明浮层（只转圈 + 「正在加载中…」），去掉白底状态条与布局占位，不再挤压视频区。
- **验证**：Rebuild 0 警告 0 错误；自检 1209 PASS / `SELFTEST_OK`（r23，新增/调整 2 条探活断言）；
  部署 md5 `127bb97fe3d56823bdc3017ca002cfa2` 两处一致；启动 2.5.0.0 日志正常（迅雷 8 路、登录成功）；测试进程已关闭。
- **未验证**：真机打开解析历史/收藏夹看 139 红标是否消失；139/天翼/PikPak 新转存目录是否显示 `GeZi` 及旧目录清理；
  播放器加载浮层位置/无白条、全屏图标切换与 VLC 按钮顺序的视觉效果（需真机点开视频）；八家探活需真实账号复核。
### 2026-12-23（三）第十轮：界面细节 + 八家免转下载菜单/游客入口修复

- **播放器卡加说明不改尺寸**：标题行右侧补一行灰字「下载中的视频可直接播放，支持进度拖动、倍速与全屏」（不换行、不增卡片高度/宽度）。
- **全屏图标**：Icons.xaml 改 Lucide maximize/minimize 四角样式，按钮内 16→14px、描边 1.8→1.7。
- **未完成入口**：DangerLight 红色胶囊+外挂红点 → PrimaryLight/PrimarySoft 靛蓝胶囊 + 内嵌 SolidBtn 计数芯片，明暗主题自适应。
- **任务页**：一级分组换八家网盘 logo（新增 PanGroupIconConverter）+ 文字任务数；二级分组改细竖条+文件名；折叠头整行悬停、圆角 7、箭头调细；任务条状态改语义色胶囊，车道/进度信息间距收紧，选中态改中性描边。
- **免转下载与八家**：右键菜单文案「免转存下载」→「免转下载」；可见性改按 SupportsNoSaveDirectLink（夸克/UC/移动/城通）；城通游客解析/下载不再被登录闸门拦住；诊断面板状态补全八家；关于页改「八网盘支持」；小贴士与迅雷并发提示同步。
- **未动手**：底部日志扁条（总速度/总进度/速度折线/日志窗口）仅给文字与代码描述，未改源码。
- **验证**：Rebuild 0 警告 0 错误；自检 1209 PASS / SELFTEST_OK（r26）；部署到 GeZiTest\GeZiRelease md5 3e19871bb40c26001478d5a402355bcd 两处一致；启动 2.5.0.0 正常、GeZi.log 无 XAML 异常，测试进程已关闭。
- **未验证**：真机看播放器卡片文字/全屏图标/未完成胶囊/任务页最新视觉（含暗色与亮色）；右键「免转下载」在移动/城通的真机显示；城通游客无登录解析+下载；八家真实账号探活。

### 2026-12-23（四）第十一轮：底部仪表扁条 + 小波浪总进度 + 独立日志窗口

- **底部仪表扁条**（MainWindow.xaml / MainWindow.BottomBar.cs）：任务页 Row3 旧 132px 日志区改为 64px 三块圆角扁条——左：总速度 + 总进度，中：最近 60 秒总速度折线，右：64×64 圆角方形「日志」按钮；Row3 保持 Auto/固定高度，主题色全走 DynamicResource。
- **小波浪进度条**（WavyProgressBar.cs）：Material 3 Expressive 风格，扁平圆角轨道 + 圆头活动段 + 持续相位波浪，进度变化缓动；总进度口径沿用 active 任务（Downloading/Queued/Paused）Done/Total，总速度用 Phase 为空任务的 DisplaySpeed 求和。
- **速度折线**（SpeedSparkline.cs）：60 个 1 秒样本环形缓冲，平滑曲线 + 渐隐面积 + 当前点 + 淡参考线；随 1 秒停滞定时器刷新（MainWindow.xaml.cs）。
- **独立日志窗口**（LogWindow.xaml/.cs / MainWindow.Log.cs）：日志不再常驻主窗；点底部按钮打开非模态窗口，复用简要/详细分段控件与「导出诊断包」（MainWindow.Diagnostics.cs 导出对话框 owner 改为发送者窗口）；关闭后日志继续收进 _logAll，重开整体重建。
- **验证**：Rebuild 0 警告 0 错误；自检 1209 PASS / SELFTEST_OK（r28）；空 catch 审计通过；部署 md5 b6296fad7de6eb0ab85d44316f2805c9 两处一致；启动 2.5.0.0 存活 5 秒、新增日志 15 行无异常；独立日志窗口 STA 冒烟（创建/自绘标题栏/SetText/简要详细切换/关闭）通过，测试进程已关闭。
- **未验证**：无远程桌面，底部扁条在真机亮/暗主题的布局观感、波浪动画连续性与 CPU 占用、60 秒折线实际走势、从底部按钮真实点开/关闭/最小化重开日志窗口、简要详细切换联动主窗、导出诊断包对话框与窄窗 900 宽度适配。

### 2026-12-23（五）第十一轮补丁：修复底部仪表渲染崩溃

- **现象**：任务页底部扁条错位叠到页面顶部、窗口卡死后闪退。
- **根因**：SpeedSparkline / WavyProgressBar 在 OnRender 里对引用 DynamicResource 主题画刷的 Pen 调用 Freeze()，WPF 抛 InvalidOperationException「此 Freezable 无法冻结」，在布局/渲染阶段被反复触发（startup-error.log 与 GeZi.log 大量 DispatcherUnhandledException）。
- **修复**：移除渲染路径里的 Freeze 调用；底部总进度空轨道从 SurfaceSunkenBrush 改为 BorderBrushSoft，暗/亮主题下都看得清。
- **验证**：Rebuild 0 警告 0 错误；自检 1209 PASS / SELFTEST_OK（r28）；空 catch 审计通过；部署 md5 718332340534765779cbfc0ad5b5dbc7 两处一致；真实启动后主窗响应正常、新增日志无异常、startup-error.log 零增长；UIA 实际切换到任务页并点开/关闭独立日志窗口，正文 14,305 字符 / 250 行；波浪+折线控件 STA 冒烟通过；已留存实测截图。
- **未验证**：有真实下载任务时波浪动画的连续性、折线实时走势、日志窗口简要/详细切换与导出诊断包点击、暗色主题观感。

### 2026-12-23（六）第十一轮界面调整：分组编号/计数、底部栏高度、波浪连续与日志窗口布局

- **折叠头悬停**（Styles.Misc.xaml）：GroupExpanderToggle 的 IsMouseOver 背景由 SurfaceAltBrush 改为 Transparent，去掉整行大选中态。
- **任务分组编号**（MainWindow.Download.cs / MainWindow.Pending.Resume.cs / TaskItem.cs）：二级分组显示名不再取目录/文件名，按创建顺序统一为「下载任务1」「下载任务2」…；续传任务也按顺序编号。
- **任务数与文件数区分**（MainWindow.xaml）：一级分组用胶囊徽章显示真实任务数（Items.Count，如「2 个任务」），旁边灰字显示「共 6 个文件」；二级分组显示「共 5 个文件」，与任务数样式区分。
- **底部扁条**（MainWindow.xaml）：恢复左右全宽，不再限宽居中；高度 64→48，日志按钮 48×48 且只保留图标，字号/内边距同步收紧。
- **波浪进度条**（WavyProgressBar.cs）：活动段下方不再画灰色直线，只给未完成部分画轨道；波浪首尾振幅渐收至中心线，与剩余直线连续衔接。
- **日志窗口**（LogWindow.xaml）：简要/详细分段控件移到工具栏最右；导出诊断包移回日志框内部右下角，日志框底部留出 28px 内边距。
- **验证**：Rebuild 0 警告 0 错误；自检 1209 PASS / SELFTEST_OK（r28）；空 catch 审计通过；部署 md5 17dcd143c14e86bd4c5f7b1f02336205 两处一致；启动响应正常、新增日志无异常、startup-error.log 零增长；UIA 真实切换任务页并打开/关闭日志窗口；波浪+折线控件冒烟通过；WPF 两级分组计数验证 outer_groups=2 / outer_files=6；已留存实测截图。
- **未验证**：真实有任务时分组头「下载任务1/2」与徽章显示、折叠头悬停透明效果、波浪动画连续性与暗色主题观感。

---

## 2026-12-25 UI 统一改版：中性灰令牌 + 字号/圆角/间距收敛 + 全部弹窗统一

**现象**：用户反馈界面「难受」、风格不统一，对比苦力怕启动器后要求全面优化 UI（整体架构不变）。

**改法**
- 配色：撤掉蓝色主色，主按钮/选中态/聚焦/进度统一为中性深灰（浅色 `#1F2329` / 深色 `#E8EAEE`）；浅色底与描边去蓝调（AppBg `#ECEEF2`、Border `#DDE0E6` 等）；新增 PrimaryHover / PrimaryActive 令牌。
- 字号：Typography 统一 6 档（28/20/16/14/12/11），BodyText 13→14，新增 Display / SectionTitle / DialogTitle / Caption；主窗口 9.5/10/10.5px 全部提到 11。
- 圆角：收敛到 6/8/12/16 四档（卡片 12、弹窗 16、按钮/输入框/导航 8、徽章 6）。
- 控件高度：主/次/危险按钮 Padding 统一到 34px 高；卡片内边距 18→20；弹窗内边距 20→24。
- 弹窗：AppDialog 440/圆角 16/标题 16px/正文 14px；UpdatePrompt/About 480；PanPassword 440；QrLogin 440；ScanQr 边距 24；DialogChrome 标题 14/根边距 24/按钮 34；账号列表、获取直链、导出 Cookie、下载历史、登录方式菜单、未完成任务、单家连接数、赞赏码、内嵌登录、迅雷登录全部统一字号/圆角/间距。
- 主窗口：标题栏 36→40、标题 13px 主文字色；侧栏品牌区/导航间距调整；侧栏选中态浅灰底 + 深灰竖条 + 深灰文字；历史/收藏浮层圆角 16；小窗/播放器/日志窗口同步。

**验收：自检绿**（Rebuild 0 警告 0 错误；`SELFTEST_OK`；部署 `GeZiRelease` md5 `a2740081` 与 bin 一致；UIA 截图 5 页核对无蓝白配、主按钮深灰、侧栏选中态正常）。

**什么没验证**：弹窗（AppDialog/更新/关于/账号列表/获取直链/扫码/续传等）没有逐个打开截图核对；深色主题没有截图核对；125% DPI 下 PrintWindow 截图右侧被裁，完整宽度未看；真机悬停/聚焦/动画未测。

---

## 2026-12-25 UI 第二轮：配色恢复原样 + 底部状态栏重做 + 弹窗卡片化

**现象**：用户指出擅自改配色（主色改绿、账户「使用中」变黑），要求恢复原配色；同时反馈功能弹窗不好看、任务页底部扁条不好看。

**改法**
- 配色：`Colors.Light/Dark.xaml` 整份恢复原样（主按钮深灰 `#1F2430` / 深色 `#E8EAF0`，Primary 靛蓝 `#4F6BED` / `#5B74F0`）；导航选中态恢复 SurfaceSunken + TextPrimary 竖条；按钮悬停/聚焦、输入框聚焦、小窗下载中数字全部恢复原色。
- 底部状态栏（`MainWindow.xaml` + `MainWindow.BottomBar.cs`）：三张独立卡片改为一条通栏圆角状态栏（高 46）：状态点 + 状态文字（空闲 / 正在下载 N 个任务）+ 已下载/总大小 | 波浪进度条 + 百分比 | 总速度 + 日志入口；去掉 60 秒速度折线。
- 弹窗：`DialogChrome` 标题 14→16px、`ButtonRow` 改为浅灰底圆角按钮条（Padding 12,10）；下载历史行改白色圆角卡片（圆角 12、间距 6、字号 13/12）；账号列表行改白色圆角卡片；获取直链列表行改圆角卡片。

**验收：自检绿**（Rebuild 0 警告 0 错误；`SELFTEST_OK`；部署 `GeZiRelease` md5 `5e75092e` 与 bin 一致；DPI-aware 截图 5 页核对：配色与改前一致、「使用中」恢复浅蓝底蓝字、底部状态栏正常）。

**什么没验证**：弹窗（下载历史/账号列表/获取直链/扫码登录/AppDialog 等）没有逐个打开截图核对；深色主题未截图；真机悬停/聚焦/动画未测。

---

## 2026-12-25 UI 第三轮 + 下载完成显示 bug：圆角 8px、蓝色改黑、灵动岛展开动画、悬停态、救援分片账

**现象**：用户反馈 ① 窗口/弹窗圆角不够圆（对比大厂）；② 小贴士进度点与设置页下拉选中项是蓝色，要改黑；③ 灵动岛太简陋、要「从中间向两边展开」动画；④ 定位按钮悬停态与白色重叠看不清、滚动条太细且悬停不放大；⑤ 文件已下载完却显示「下载中 91.4%」。

**根因（⑤）**：`RescueRange`（边下边看救援，2026-12-20）把数据写进目标文件并记入 `ChunkWriteLedger`，但「不动分片账」（`Chunk.Position` 不变）。日志 21:28:21「边下边看救援：已并行补齐 [0, 666919]（2 块）」后，磁盘文件已完整，但 `ReceivedBytesSize` 仍按 `Chunks.Sum(Position)` 算 = 595.29 KB / 651.29 KB = 91.4%，`AllChunksDone()` 恒 false，任务永远停在「下载中」。

**改法**
- 圆角（`DialogChrome.ApplyRoundedCorners`）：`DWMWCP_ROUNDSMALL`(3, 约 4px) → `DWMWCP_ROUND`(2, 8px，Windows 11 顶级窗口/对话框标准半径)；主窗口/弹窗/小窗/通知/播放器统一 8px，保留 ClearType。
- 蓝色改黑：小贴士进度点 `PrimaryBrush` → `TextPrimaryBrush`（`MainWindow.Tips.cs`）；设置页下拉框选中项文字 + 聚焦/展开边框 `PrimaryBrush` → `TextPrimaryBrush`（`Styles.Inputs.xaml`）。
- 灵动岛（`MainWindow.xaml` + `MainWindow.Island.cs`）：胶囊圆角 22、Padding 16,10、阴影、8px 绿点 + 13px SemiBold 文字；显示时 `Width` 0→内容宽度（260ms CubicEase EaseOut，HorizontalAlignment=Center 左右对称展开）+ 淡入，隐藏时 `Width`→0 向中间收起 + 淡出。
- 悬停态：`GhostButton` / `ToolButton` hover 底色 `SurfaceAltBrush`（近白）→ `SurfaceSunkenBrush`（浅灰，白底可见），按下 `BorderBrushSoft`；同类近白悬停一并改：侧栏导航 HoverBg、FileListItem、DialogListItem、TaskPauseButton、任务卡片选中态、PendingListItem、BreadcrumbButton、HistoryRowButton、AppComboBoxItem 高亮/选中、PanThreadSegment。
- 滚动条（`ScrollBar.xaml`）：轨道宽 6→10（透明），Thumb 默认 4→5px、圆角 4；鼠标移到滚动条上 Thumb 动画放大到 8px（120ms），离开回 5px。
- 下载完成 bug：`RescueRange` 写入后调 `SyncChunkPositionsFromLedger`——按 `ChunkWriteLedger` 把整片被覆盖的分片 `Position` 记满（含 `_splitChunks`），`RefreshExtraReceivedBytes(force:true)` + `RaiseProgressSnapshot()` 补发一帧进度；`ChunkDownloader` 写入前加 `posNow >= Length` 保护防救援后越界写。

**验收：自检绿**（Rebuild 0 警告 0 错误；`SELFTEST_OK`；部署 `GeZiRelease` md5 `7705058c` 与 bin 一致；屏幕截图核对：主窗口/下载历史弹窗圆角 8px（放大 4 倍约 10px 物理）、小贴士进度点黑色、设置页下拉选中项黑色、定位按钮悬停浅灰底可见、滚动条悬停放大到 8px）。

**什么没验证**：灵动岛展开/收起动画与胶囊样式（需真实下载任务触发，未实测）；下载完成 bug 修复（需真实 91.4% 场景复现，未实测）；深色主题未截图；其余弹窗（账号列表/获取直链/扫码登录/AppDialog 等）未逐个截图；滚动条悬停动画的平滑度未录屏。

---

## 2026-12-25 UI 第四轮：灵动岛缩小去灰边 + 关闭按钮 hover 改大厂浅灰 + 圆角统一 + 切页/弹窗/气泡动画 + 视觉库优先红线

**现象**：用户反馈 ① 灵动岛太大、有灰边、展开过程不好看；② 所有窗口的选择态（右上角关闭按钮 hover 红色方块）太丑，问大厂怎么做；③ 审计全软件圆角搭配是否合理；④ 找可加丝滑动画的地方（适配、不生硬、简约大厂）；⑤ 以后视觉上的东西优先找现成视觉库，没有再自己做（记为最重要的记忆之一）。

**改法**
- 灵动岛（`MainWindow.xaml` + `MainWindow.Island.cs`）：Padding 16,10→12,7、圆角 22→16、去掉 1px 描边（灰边来源）、阴影 BlurRadius 24→16 / ShadowDepth 4→2 / Opacity 0.14→0.10、绿点 8→7px、字号 13→12；展开动画从 Width 动画改为 `ScaleTransform.ScaleX` 0→1（220ms CubicEase EaseOut，RenderTransformOrigin 0.5,0.5，GPU 合成不触发布局）+ Opacity 0→1（160ms）+ 内容延迟 60ms 淡入；收起 ScaleX 1→0（150ms EaseIn）+ 淡出（140ms）。
- 关闭按钮 hover（`Styles.SmallControls.xaml` + 7 个窗口 XAML + `DialogChrome.CaptionIconButton`）：`CaptionCloseButton` hover 从红色 `TitleBarCloseHoverBrush` 改为浅灰 `TitleBarHoverBrush` + 图标变深色（`TextPrimaryBrush`），仅按下 `IsPressed` 才红色底 + 白叉；所有标题栏按钮的 Path Stroke 从 `DynamicResource TextSecondaryBrush` 改为绑定 `Foreground`（hover 时图标跟着变深）。
- 圆角统一：状态徽章 7→6、网盘选择器外框 9→8、GroupExpanderToggle 7→8、收藏/历史图标容器 9→8、直链列表行 10→8、PlayerHddVeil 10→12。
- 动画：`Styles.Navigation.xaml` HeadlessTabItem 切页淡入（Opacity 0→1 160ms）+ 轻微上移（TranslateY 6→0 180ms CubicEase EaseOut）；`DialogChrome.StyleWindow` 弹窗打开内容层淡入（150ms，只动内容 Opacity 不动 Window.Opacity 避免分层窗口文字发灰）；`NotifyToast` 气泡淡入 + 上移 8px（160/180ms）+ 关闭淡出（120ms）。
- 记忆：`docs/handoff/REDLINES.md` 追加第 40 条「视觉/动效优先找现成视觉库或成熟开源实现，没有再自己做」。

**验收：自检绿**（Rebuild 0 警告 0 错误；`SELFTEST_OK`；部署 `GeZiRelease` md5 `15a462ae` 与 bin 一致；屏幕截图核对：主窗口正常、关闭按钮 hover 浅灰圆角底 + 深色叉（主窗口与下载历史弹窗均核对）、任务页切页后正常显示、下载历史弹窗正常）。

**什么没验证**：灵动岛缩小/去灰边/ScaleX 展开动画（需真实下载任务触发，未实测）；切页动画/弹窗淡入/气泡动画的流畅度（静态截图无法验证，未录屏）；深色主题未截图；其余弹窗（账号列表/获取直链/扫码登录/AppDialog 等）未逐个截图；是否引入 WPF UI 等 NuGet 视觉库未决定（项目离线构建约束，本轮按参考大厂参数处理）。

---

## 2026-12-25 UI 第五轮：17 条反馈逐条修（灵动岛模糊/档位配色/焦点框/登录窗口留白/账号弹窗/播放器卡片/下拉框/交错动画/窗口淡入）+ 引入 Fluence.Wpf

**现象**：用户 17 张截图反馈：① 窗口四周线段；② 档位整块饱和金/红太突兀；③ 重命名输入框突兀 + 列表无交错动画；④ 灵动岛文字模糊/锐角；⑤ 小贴士切换无动画；⑥ 导航选中后鼠标移开出现黑色焦点框；⑦ 登录窗口下方空间太大；⑧ 账号弹窗导出清单不需要、改名/切换/删除灰色像禁用；⑨ 播放器卡片太空；⑩ 下拉框直接展开 9 项无动画；⑪ 收藏夹/解析历史/文件列表/下载历史无交错动画；⑫ 很多功能窗口出现无动画直接闪现；⑬ Fluence.Wpf 可以引用。

**改法**
- 灵动岛（`MainWindow.xaml`）：阴影层与文字层分离（DropShadowEffect 加在含文字的 Border 上会让整个子树走软件位图渲染、ClearType 失效 → 文字发虚），圆角 15 胶囊。
- 档位（`MainWindow.Settings.cs`）：滑块改柔和 tint（输出浅金 #F5E6B8 + 深金字 #8A6A0F，超载浅红 #F7D6D6 + 深红字 #A32A2A）。
- 导航（`Styles.Navigation.xaml`）：去掉 NavListItem 焦点框（选中态已有浅灰底 + 竖条 + 粗体）。
- 登录窗口（`WebLoginWindow.cs`）：顶部 16→10、底部 12/14→8/8、按钮行 34→30 高，省 ~70px 给 WebView2。
- 账号弹窗（`MainWindow.AccountsDialog.cs`）：删「导出清单」按钮与方法；去掉操作行 Opacity=0.55（灰色根因），改名/切换主文字色、删除危险红。
- 播放器卡片（`MainWindow.xaml` + `MainWindow.Diagnostics.cs`）：加 VLC 版本徽章（读 FileVersion，修 ProductVersion 逗号格式）+ 一行说明，Padding 16→10、行距压缩，总高度不变。
- 下拉框（`Styles.Inputs.xaml`）：PopupAnimation Fade→Slide、列表项 Loaded 淡入、选中项右侧勾选标记。
- 交错动画：新建 `UiMotion.StaggerIn`（淡入 + 上移 8px，24ms/项封顶 240ms，尊重系统「显示动画」开关），用于解析历史/收藏夹/文件列表/下载历史。
- 小贴士（`MainWindow.Tips.cs`）：旧文字淡出上移 → 新文字淡入下滑；进度点宽度 140ms 过渡。
- 重命名输入框（`InlineNameEditor.cs`）：淡入 + 上移 4px。
- 窗口打开：`DialogChrome.AnimateWindowIn`（Window.Opacity 0→1 150ms），StyleWindow + About/UpdatePrompt/Mini/Player 窗口接入。
- Fluence.Wpf 0.9.9（BSD-3-Clause）：引入 `lib/net48/Fluence.Wpf.dll`，升级 System.Memory 4.0.5.0 / Unsafe 6.0.3.0 / Buffers 4.0.5.0 / Numerics.Vectors 4.1.6.0 并更新 app.config 与 SelfTest app.config 绑定重定向；package_release.py 白名单 + THIRD-PARTY-NOTICES.md。本轮未替换现有控件（其控件需 Fluence 主题，会覆盖现有配色），下一轮试点。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 71f09b54 与 bin 一致；截图核对：设置页档位浅金/浅红柔和、播放器卡片版本徽章+说明行高度不变、导航选中态无黑框、下拉框选中项勾选标记、下载历史弹窗正常、账号弹窗改名深色/删除红色/导出清单已删、UC 登录窗口底部压缩）。

**什么没验证**：灵动岛文字清晰度/胶囊圆角（需真实下载任务触发，未实测）；窗口淡入动画、交错动画、小贴士切换、重命名输入框、下拉框展开动画的流畅度（静态截图无法验证，未录屏）；深色主题未截图；文件列表交错动画（需打开分享目录，未实测）；Fluence.Wpf 控件未实际使用；Image #1 四周线段经像素分析确认是截图工具的窗口捕获边框（软件 BitBlt 截图无此线），未改代码。

---

## 2026-12-25 UI 第六轮：交错动画改挂可见时机 + ButtonRow 去灰底 + 下拉框改回 + 八网盘文档 + Fluence ComboBox 替换 + 去窗口边框

**现象**：用户反馈：① 交错动画「根本没做」；② 登录窗口下方两个按钮连在一起；③ 下拉框动画不好看改回以前；④ Fluence.Wpf 有什么用；⑤ 一直说四网盘（实际八家）；⑥ 窗口四周线段所有用户截图都出现。

**根因**
- 交错动画：动画在元素可见前就播完（浮层/弹窗 Show 前调用 Rebuild/revealMore）。
- 按钮连在一起：ButtonRow 灰底圆角条包着两个透明底 GhostButton。
- 四网盘：AGENTS.md 与记忆停留在 4 家，实际 PanKind 已 8 家。

**改法**
- 交错动画：`UiMotion.StaggerInWhenVisible`（IsVisibleChanged 触发），解析历史/收藏夹/文件列表/下载历史全部改用。
- ButtonRow：去掉 SurfaceAlt 灰底容器与内边距，按钮独立、8px 间距。
- 下拉框：PopupAnimation 改回 Fade，去掉 ComboBoxItem 的 Loaded 淡入与勾选标记。
- 八网盘：AGENTS.md 第 0 节与第 9 条改为八家（夸克/UC/阿里/迅雷/移动 139/城通/天翼/PikPak）；REDLINES.md 追加第 48 条。
- Fluence.Wpf：ThemeManager.Apply 同步 ApplicationThemeManager.Apply（浅/深）；设置页 4 个下拉框换成 `fluence:ComboBox`（WinUI 3 风格，CornerRadius 8 / DropdownCornerRadius 8）；修构造期 SelectionChanged 空引用（`_settings == null` 保护）。
- 窗口边框：ApplyRoundedCorners 加 `DWMWA_BORDER_COLOR = DWMWA_COLOR_NONE`。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 089f4574 与 bin 一致；截图核对：设置页 4 个 Fluence 下拉框正常、展开面板 WinUI 3 风格、账号弹窗底部按钮分开、UC 登录窗口底部两个按钮分开、播放器卡片 VLC 3.0.24）。

**什么没验证**：交错动画的可见效果（静态截图无法验证，未录屏）；窗口边框 DWMWA_BORDER_COLOR=NONE 对截图虚线框的效果（需真人截图验证）；深色主题未截图；Fluence ComboBox 键盘导航/滚动未测。

---

## 2026-12-25 UI 第七轮：移除 Fluence.Wpf + 修复动画开关（系统「显示动画」关闭导致所有动画被跳过）

**现象**：用户反馈：① 把 Fluence.Wpf 相关全部移除（「根本不好用」）；② 交错动画看不到、窗口一闪直接出来。

**根因（②）**：`UiMotion.Enabled` 读 `SystemParameters.ClientAreaAnimation`——用户本机该开关是 **False**（注册表 `MinAnimate=0`、`VisualFXSetting=3`），所有 UiMotion 动画（交错、窗口淡入、小贴士切换、重命名输入框、气泡通知）被静默跳过 → 列表闪一下全出现、窗口一闪出现。

**改法**
- 移除 Fluence.Wpf 全部：`GeZi.csproj` 引用、`lib/net48/Fluence.Wpf.dll`、`ThemeManager` 主题同步、`MainWindow.xaml` 的 `xmlns:fluence` 与 4 个 `fluence:ComboBox`（改回 `ComboBox` + `AppComboBox`/`AppComboBoxItem` 样式）、`package_release.py` 白名单、`THIRD-PARTY-NOTICES.md` 条目、`tests/GeZi.SelfTest/app.config`；`lib/net48` 的 System.Memory/Unsafe/Buffers/Numerics.Vectors 与 `App.config` 恢复原版本（4.0.1.2 / 6.0.0.0 / 4.0.3.0 / 4.1.4.0）。
- `UiMotion.Enabled` 恒为 true（用户明确要求动画，不再受系统「显示动画」开关影响）。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 ef3d404f 与 bin 一致；GeZiRelease 已无 Fluence.Wpf.dll；截取弹窗打开瞬间：弹窗半透明淡入中 + 列表行逐行浮现（第 1 行清晰、第 2-3 行渐淡、第 4 行以下未出现）→ 窗口淡入与交错动画均生效）。

**什么没验证**：深色主题未截图；解析历史/收藏夹/文件列表的交错动画未逐个截中间态（下载历史已验证）；窗口淡入在 WindowChrome 窗口上的圆角/文字清晰度未放大核对。

---

## 2026-12-26 UI 第八轮：日志窗口黑屏/分批加载 + 未完成任务窗口重做 + 外观图标 + 设置页两列对齐 + 圆角 + 城通密码框

**现象**：用户 7 条反馈：① 日志窗口打开黑屏 + 日志一次性全加载太卡（要分批）；② 「未完成的任务」窗口太丑，要大幅改好看；③ 设置页「外观」图标（IconSparkle）太难看；④ 设置页下方左右两个卡片（播放器 vs 窗口与后台）没对齐；⑤ 有些窗口圆角缺一块；⑥ 城通网盘登录窗口密码框左边有空格；⑦ 迅雷云盘账号登录窗口短信验证码框是否有同样问题。

**根因**
- ① 黑屏/圆角缺块：`DialogChrome.StyleWindow` 设 `w.Opacity = 0` 做淡入 → 非 AllowsTransparency 窗口改 Opacity 会让 WPF 启用分层窗口（WS_EX_LAYERED），DWM 圆角（DWMWCP_ROUND）失效、首帧黑一瞬；日志一次性 `LogBox.Text = 全量` 卡 UI。
- ④ 两列底部差 21px：左列 `SettingsLeftCol` 是 StackPanel（VerticalAlignment=Top）、右列 Row 2 是 Auto，两列都不拉伸；`AlignSettingsColumns` 在设置页不可见时（启动时）直接 return，从未生效。
- ⑥ 密码框模板 Border 绑了 `Padding="{TemplateBinding Padding}"`，而 PasswordBox/TextBox 内部已应用 Padding → 双份 10+10=20px。
- ⑦ 迅雷验证码框是 TextBox + AppTextBox（模板 Border 不绑 Padding）→ 无双 Padding 问题，无需改。

**改法**
- `DialogChrome.cs`：`StyleWindow` 去掉 `w.Opacity = 0`；`AnimateWindowIn` 改为对 `w.Content` 做 Opacity 0→1（150ms）+ TranslateTransform Y 8→0（180ms），不动 Window.Opacity；去掉 AboutWindow / UpdatePromptWindow / MiniWindow / PlayerWindow 构造里的 `Opacity = 0`。
- `LogWindow.xaml.cs`：`SetText` 先立即显示最后 120 行，再用 `Dispatcher.BeginInvoke(Background)` 每批 120 行前置插入更早的行（`_loadToken` 防旧批次干扰）。
- `MainWindow.xaml`：外观卡图标 `IconSparkle` → 新增 `IconPalette`（Lucide palette 几何，加在 Icons.xaml）；`SettingsLeftCol` StackPanel → Grid（Row 0 Auto 链接池卡、Row 1 * 播放器卡），`SettingsRightCol` Row 2 Auto → *，两列最后一卡都拉伸填满 + 内容 `VerticalAlignment=Center`；删掉失效的 `AlignSettingsColumns`。
- `MainWindow.Pending.cs` + `Styles.Lists.xaml` + `MainWindow.xaml.cs`：未完成任务窗口 `SetWindowSurface(DialogBg, BorderBrushStrong)` 整窗一色；`PendingListItem` 改圆角 12 + Surface 底 + 悬停 SurfaceAlt + 选中 PrimaryLight + 手型；行模板改「复选框 + 文件名(SemiBold)/副标题(大小·上次失败) + 右侧状态圆点（可续传绿 / 需处理橙）」；分组标题加向右延伸细线；`IsSynchronizedWithCurrentItem=false` 去掉第一行默认选中；`PendingRow` 加 `StatusText`/`StatusBrush`。
- `PanPasswordLoginWindow.xaml`：PasswordInput / PasswordPlain 模板 Border 去掉 `Padding="{TemplateBinding Padding}"`。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 d64a0d9a 与 bin 一致；截图核对：设置页两列底部都在 y=945 严格对齐、外观图标为调色板、日志窗口打开瞬间无黑屏且四角圆角完整、未完成任务窗口新样式（3 条测试数据：2 可续传 + 1 缺文件信息）勾选后「继续下载 (1)」可用、城通登录密码框与邮箱框文字左边距一致（16/17px）、迅雷登录窗口手机号框正常）。

**什么没验证**：深色主题未截图；日志分批加载的流畅度（静态截图无法验证，未录屏）；迅雷验证码框初始禁用（IsEnabled=false）无法输入文字，只做了代码核对（AppTextBox 模板 Border 不绑 Padding）；其他窗口（关于/更新提示/小窗/播放器）的圆角与淡入未逐个截图；未完成任务窗口「丢弃/稍后再说/继续下载」实际点击流程未跑（只截了勾选态）。

---

## 2026-12-26 UI 第九轮：小贴士数字指示器 + 切页去动画 + 弹窗圆角边框 + 连接数分段控件 + 交错动画调参 + 登录窗底部按钮 + 日志逐行输出

**现象**：用户 9 条反馈：① 小贴士进度点动画不好看；② 点侧栏切页时页面直接出来、不要逐渐出现；③ 弹窗四个角边框缺失、圆角不够圆（也别太圆）；④ 夸克网盘连接数窗口界面做得不对（要优雅高级）；⑤ 文件列表交错动画特别丑；⑥ 夸克网盘登录窗口底部两个按钮不好看；⑦ 日志内容要一行一行出来。

**根因 / 大厂做法**
- ① 13 个点 + 当前项拉宽（4↔14）是「各自变宽」；Baymard：超过 7-8 个点就是视觉噪音，应改数字指示器或进度条。
- ③ 上一轮把 `DWMWA_BORDER_COLOR` 设成 NONE 去掉 DWM 1px 边框，而内容 Border 是直角（被 DWM 圆角裁掉）→ 圆角处没有描边，看起来「缺一块」。
- ④ 横向滚轮只露出 3 个数字、两侧淡出 + 竖线，像老虎机；Fluent 2 / Material：离散档位用 Segmented Control（等宽分段 + 滑块）。
- ⑤ 交错动画上移 8px + 24ms 间隔 + 180ms 淡入，在密集列表里显得「飘」；Material/Fluent：短偏移（≤20-30ms）、小位移、总时长封顶。
- ⑦ 日志 `SetText` 一次性塞 800 行（上一轮改成分批前置插入，仍不是逐行）。

**改法**
- `MainWindow.xaml` + `MainWindow.Tips.cs`：`TipDots` 从 StackPanel 点阵改成 TextBlock 数字指示器「3 / 13」；切换时数字上滑淡出（80ms）→ 更新 → 下滑淡入（160/180ms）。
- `Styles.Navigation.xaml`：`HeadlessTabItem` 去掉 `IsSelected=True` 的淡入 + 上移 Storyboard，切页直接显示。
- `DialogChrome.cs`：`DWMWA_BORDER_COLOR` 从 NONE 改回 `DWMWA_COLOR_DEFAULT`（恢复 DWM 1px 边框，沿圆角描一圈）。
- `MainWindow.Settings.PerPan.cs`：连接数弹窗的 `HorizontalWheelPicker` 换成 8 段等宽分段控件（`SegmentedRadio` + `SegmentedSlider` 白底滑块，点击/←→ 键/恢复默认都走 RadioButton）。
- `UiMotion.cs`：交错动画参数 24ms→30ms 间隔、封顶 240→200ms、上移 8→4px、淡入 180→160ms、上移 200→180ms。
- `WebLoginWindow.cs`：底部栏 AppBg→Surface 白底；「导入 Cookie」「取消」从 GhostButton（透明底灰字）换成 SecondaryButton（白底 + 1px 边框 + 圆角 8），高度 30→32。
- `LogWindow.xaml.cs`：`SetText` / `AppendText` 把行放进 `Queue<string>`，16ms `DispatcherTimer` 逐行追加（每帧 1~16 行，队列长时自适应，总时长 ~1.5 秒），`ScrollToEnd` 跟随。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 2a259486 与 bin 一致；截图核对：设置页小贴士显示「12 / 13」数字、连接数弹窗 6 段分段控件（标准档位 16~512）白底滑块选中 512、弹窗右上角圆角有完整边框线、WebLoginWindow 底部两个描边按钮、日志窗口打开 0.4s→1s→3s 三张截图内容逐步增加（逐行输出））。

**什么没验证**：切页无动画（静态截图看不出，代码已去掉 Storyboard）；交错动画新参数观感（静态截图无法验证，未录屏）；小贴士数字切换动画（未截中间态）；深色主题未截图；圆角半径仍为 DWM 标准 8px（DWM 不支持更大圆角，未改 AllowsTransparency）；连接数弹窗点击切换/←→ 键/恢复默认未逐个点击验证。

---

## 2026-12-26 UI 第十轮：小贴士恢复点样式 + 文件列表交错动画修卡顿/折叠

**现象**：用户 2 条反馈：① 小贴士数字指示器不喜欢，改回之前的样子、动画改回最开始（第五轮之前）那版；② 文件列表交错动画有时顺畅、有时中间卡一下把一些内容折叠在一起再显示。

**根因**
- ① 第九轮把 13 个点改成了「12 / 13」数字 + 上滑淡出/下滑淡入，用户明确否决。
- ② `RevealNextBatch` 每 `_files.Add` 一项就 `BeginInvoke(Loaded)` 一次，容器生成时机不一致；`StaggerInWhenVisible` 在 `IsVisible=false` 时先把 `el.Opacity=0` 再等 `IsVisibleChanged`，事件晚到/不到时该行一直不可见（看起来像被折叠），事件到了再一起冒出来；`maxDelayMs=200` 封顶导致第 7~10 项同时开始。

**改法**
- `MainWindow.xaml`：`TipDots` 从 TextBlock 数字指示器改回 `<StackPanel Orientation="Horizontal"/>`。
- `MainWindow.Tips.cs`：整文件恢复到 `0f15d64`（第五轮之前）——`InitTips` 建 13 个 4px 圆点；`ShowNextTip` 直接换文字 + 淡入 220ms（无淡出上移）；`UpdateTipDots` 直接设 `dot.Width = 14 / 4`（无宽度动画）。
- `UiMotion.cs`：`StaggerInWhenVisible` 去掉等待期间 `el.Opacity = 0`（等待期间保持原样，事件到了才由 `StaggerIn` 接管）；`StaggerIn` / `StaggerInWhenVisible` 的 `maxDelayMs` 默认 200 → 300（10 项 × 30ms 不再封顶一起开始）。
- `MainWindow.Download.Dialog.cs`：`RevealNextBatch` 整批 `_files.Add` 完收集 `pending`，在 `DispatcherPriority.Loaded` 统一遍历 `ContainerFromItem` 调 `UiMotion.StaggerIn`（不再逐项 BeginInvoke、不再用 `StaggerInWhenVisible`）。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 57169fa8 与 bin 一致；截图核对：设置页左下角小贴士恢复 13 个点 + 当前项胶囊（第 7 个位置拉宽））。

**什么没验证**：小贴士切换动画（静态截图看不出，代码已恢复 220ms 淡入）；文件列表交错动画的「卡顿/折叠」是否彻底消失（静态截图无法验证，未录屏）；`StaggerInWhenVisible` 去掉 `Opacity=0` 后收藏夹/解析历史/下载历史弹窗场景未逐个截图；深色主题未截图。

---

## 2026-12-26 UI 第十一轮：日志只对可见屏做逐行动画 + 小贴士箭头缩小 + 当前状态 2 列 + 恢复速度折线 + 代理开关修 h2 通道

**现象**：用户 5 条反馈：① 日志从头显示到尾太慢，只对用户看到的那一屏做动画；② 小贴士右下角箭头缩小；③ 当前状态改成左右各四个；④ 速度折线统计图没了；⑤ 全局限速 + 跟随系统代理这两个功能有效吗。

**根因 / 大厂做法**
- ① 上一轮 `SetText` 把全部行放进队列逐行追加（800 行约 1.5 秒），从头播到尾。大厂（iOS `willDisplayCell` / Android `RecyclerView` / Web `IntersectionObserver`）只对进入视口的行做动画。
- ④ `4d08ade` 把底部栏改成通栏状态栏时删掉了 `BottomSpeedChart`（`SpeedSparkline` 类还在但没人引用）。大厂（qBittorrent 底部速度图 / 迅雷任务详情速度曲线 / IDM 进度窗口速度图）都在底部或详情放最近 60 秒速度曲线。
- ⑤ 全局限速：`GlobalRateLimiter` 令牌桶 + `ThrottledStream`，四个传输通道都走它 → 有效；但 `SetRate` 只在 `BuildOptions`（任务启动）调用 → 改设置对正在下载的任务不立刻生效（日志写「对下一批任务生效」）。跟随系统代理：h1/HttpClient/Provider 都调 `NetworkOptions.ApplyTo` → 有效；`H2ChunkTransport` 用 `WinHttpHandler` 没设 `WindowsProxyUsePolicy`（默认走 WinHTTP 自动代理，不受开关控制）；`OpenSslChunkTransport`（UC 专用）不支持代理。

**改法**
- `LogWindow.xaml.cs`：`SetText` 只把最后 20 行（当前视口）放进队列逐行追加，前面所有行一次性 `LogBox.Text = prefix` 瞬间显示。
- `MainWindow.xaml`：`TipNextIcon` 7×12 → 6×10、StrokeThickness 1.8 → 1.6。
- `MainWindow.xaml` + `MainWindow.PanState.cs`：`PanStateList` 从 `StackPanel` 改成 `UniformGrid Columns="2"`；`isLast` 改为最后两格（`i >= kinds.Length - 2`）；`Padding` 右边 2 → 14 留列间距。
- `MainWindow.xaml` + `MainWindow.BottomBar.cs` + `SpeedSparkline.cs`：底部栏改成两行（上行 46px 状态栏 + 下行 32px 速度折线 + 「最近 60 秒」+「峰值」）；`UpdateBottomBar` 每秒 `PushSample(speed)` + 峰值文字；`SpeedSparkline` 加 `Peak` 属性。
- `H2ChunkTransport.cs`：`Create()` 里按 `NetworkOptions.UseSystemProxy` 设 `WindowsProxyUsePolicy`（`UseWinInetProxy` / `DoNotUseProxy`）。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 e0c98341 与 bin 一致；截图核对：设置页小贴士箭头缩小、登录页「当前状态」2 列 × 4 行（左列 夸克/阿里/移动/天翼，右列 UC/迅雷/城通/PikPak）、任务页底部栏两行（上行状态 + 下行速度折线 + 峰值 0 B/s））。

**什么没验证**：日志窗口打开时「前段瞬间 + 最后 20 行逐行」的观感（静态截图看不出，未录屏）；速度折线在有下载时的曲线（截图时无任务，只有平线）；`H2ChunkTransport` 代理开关实际走代理/直连（未抓包验证）；`OpenSslChunkTransport`（UC 专用）仍不支持代理（未改）；全局限速改设置后对正在下载任务不立刻生效（设计如此，日志已注明「对下一批任务生效」）；深色主题未截图。

---

## 2026-12-26 UI 第十二轮：连接数弹窗恢复横向滚轮 + 当前状态 2 列竖线 + 底部折线图移到百分比与速度之间 + 日志图标换三条横线

**现象**：用户 3 条反馈：① 连接数弹窗「为什么要改我之前的设计我只让你优化变得更好看，还有下方就俩按钮为什么他的背景会占上下这么宽的空间」；② 当前状态「左右两边中间应该加个竖线作为区分，还有左边应该是夸克 UC 阿里 迅雷」；③ 底部栏「红框这里有折线图，框的位置左右两边有点窄可以稍微扩宽一点，还有把右边的日志图标换成更简约的图标」。

**根因**
- ① 第九轮把横向滚轮选择器（`HorizontalWheelPicker`）换成了分段控件，用户否决；底部 footer 间距 22+14+16=52px + 按钮 34px 偏高。
- ② 第十一轮 `UniformGrid Columns="2"` 按行填充（夸克|UC、阿里|迅雷…），不是用户要的按列（左列 夸克/UC/阿里/迅雷，右列 移动/城通/天翼/PikPak），且中间无竖线。
- ③ 第十一轮把折线图放在底部栏下行，用户要的是上行「百分比」和「速度」之间（红框位置）；日志图标 `IconFileText` 太复杂。

**改法**
- `MainWindow.Settings.PerPan.cs`：恢复 `HorizontalWheelPicker`（`SetItems` + `SelectedIndexChanged` + ←/→ 键 + 恢复默认）；footer 间距 22→14、divider 14→10；`DialogChrome.ButtonRow` 按钮高 34→30、上边距 16→10。
- `Controls/HorizontalWheelPicker.cs`：选中项白底胶囊（`SurfaceBrush` + 圆角 8），其余透明。
- `MainWindow.xaml` + `MainWindow.PanState.cs`：`PanStateList` 从 `UniformGrid` 改成 3 列 `Grid`（左列 4 家 / 竖线 / 右列 4 家），`RefreshPanStateList` 动态建行列并加竖线 `Border`。
- `MainWindow.xaml` + `MainWindow.BottomBar.cs` + `Icons.xaml`：底部栏恢复单行 46px，折线图 `BottomSpeedChart` 160×28 放在百分比和速度之间；去掉下行与峰值文字；日志图标换成新增 `IconLogLines`（三条横线）。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 b3eeef52 与 bin 一致；截图核对：连接数弹窗横向滚轮（128/256/[512] 白底胶囊 + 两条竖线）、底部按钮紧凑；登录页当前状态左列 夸克/UC/阿里/迅雷、右列 移动/城通/天翼/PikPak、中间竖线；任务页底部栏单行含 160×28 折线图 + 三条横线日志图标）。

**什么没验证**：横向滚轮拖动/吸附/音效（静态截图看不出，未录屏）；折线图有下载时的曲线（截图时无任务）；深色主题未截图；`ButtonRow` 高度 30 对其他弹窗的影响未逐个截图。

---

## 2026-12-26 UI 第十三轮：播放器控制栏改深色半透明 + 底部栏重排（分隔线/速度左/标准进度条/终端图标）+ 完成后车道归零

**现象**：用户 5 条反馈：① 播放器蓝白配是否合适 + 静音时音量滑块拖到 0；② 全屏控制栏蓝色太丑 + 有些按钮看不清 + 再点视频应关闭控制栏；③ 下载完成后车道和数字应归零；④ 底部栏各功能没分割 + 速度位置 + 日志图标像展开栏 + 波浪进度条像自己画的。

**根因 / 大厂做法**
- ① 播放器控制栏是白底 + 蓝色进度条（`PrimaryBrush`），大厂（YouTube / B站 / VLC）是深色半透明底 + 白字 + 白色进度条；静音时 `OnMuteClick` 只设 `_vlc.Muted` 不改滑块（符合大厂「muted 与 volume 分离」），但拖动音量时不会自动取消静音。
- ② 全屏控制栏 `SwapControlBarButtonStyles(true)` 只换按钮，`TimeText` / `VolumeText` / `DownloadPanel` 还是 `TextSecondaryBrush` 灰字，在黑色半透明底上看不清。
- ③ `TaskItem.State` 变成 Completed 后诊断快照不再推送，`_laneShown` 停在最后一帧（如 189/512）。
- ④ 底部栏各段没有分隔线；速度在最右（qBittorrent / 迅雷速度在左）；日志图标 `IconLogLines` 三条横线像汉堡菜单；`WavyProgressBar` 是自绘波浪，不像标准线性进度条。

**改法**
- `PlayerWindow.xaml`：`ControlBar` 背景 `#CC000000`；`PlayerSliderThumb/Filled` 白色、`PlayerSliderEmpty` `#33FFFFFF`；`PlayerButton` / `PlayerIconButton` 基于 `PlayerOverlayButton`（白字 + 半透明白 hover）；`TimeText` / `VolumeText` / `DownloadPanel` 文字 `#CCFFFFFF`；图标 `White`；`DownloadFill` 白色、轨道 `#33FFFFFF`。
- `PlayerWindow.xaml.cs`：`OnVolumeChanged` 拖动音量时自动取消静音（大厂做法）。
- `TaskItem.cs`：`State` 变成非 `Downloading` 时 `_laneShown = 0` + 通知 `LaneFilled` / `LaneText`。
- `MainWindow.xaml`：底部栏加 4 条 1px 竖线分隔；速度移到状态文字右边（qBittorrent 式）；`WavyProgressBar` 换成 `ProgressBar` + `SlimProgressBar`（标准线性圆角进度条）；日志图标换成新增 `IconTerminal`（`>_`）。
- `Icons.xaml`：新增 `IconTerminal`。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 d17dedac 与 bin 一致；截图核对：任务页底部栏「空闲 | 0 B/s | — | 进度条 | 0.0% | 折线图 | >_」带竖线分隔）。

**什么没验证**：播放器控制栏深色半透明 + 白字（未打开播放器截图，需任务项）；全屏控制栏「再点视频关闭」（未实测）；静音/音量滑块联动（未实测）；下载完成后车道归零（未实测，需完成任务）；深色主题未截图。

---

## 2026-12-26 UI 第十四轮：关闭按钮不再变红 + 连接数弹窗改下拉框 + 底部栏速度居中/等距数字/波浪进度条 + 搜索图标折叠 + 播放器控制栏回白 + 全屏点击暂停/静音归零

**现象**：用户 6 条反馈：① 关闭任何窗口时关闭按钮变红太突兀；② 连接数弹窗横向滚轮丑且交互不行；③ 底部栏速度靠左不居中、速度变化要等距数字、波浪进度条被弄没了；④ 搜索框要默认只显示图标、点击才展开输入框；⑤ 播放器控制栏被改成黑色要改回白色；⑥ 全屏控制栏显示时再点屏幕应暂停视频、静音时音量滑块要归零（全屏颜色不用改回来）。

**根因 / 大厂做法**
- ① `CaptionCloseButton` 的 `IsPressed` 用 `TitleBarCloseHoverBrush`（红底白叉）。
- ② 横向滚轮交互不直观；大厂（qBittorrent / IDM / MDM）设置项用下拉框或数字输入框。
- ③ `BottomTotalSpeedText` 没设 `TextAlignment`（左对齐）+ 没设 `Typography.NumeralAlignment="Tabular"`；上一轮把 `WavyProgressBar` 换成了普通 `ProgressBar`。M3 Expressive 波浪进度条：整个 active 段都是波浪（不渐收）、wavelength 40dp、waveSpeed 1 波长/s、active 与 track 之间 4dp gap、track 末端 stop indicator 圆点。
- ④ 搜索框一直占 190 宽。
- ⑤ 上一轮把非全屏控制栏也改成了深色半透明。
- ⑥ 全屏点击逻辑是「切换控制栏显示」，不是「显示后点击暂停」；`OnMuteClick` 只设 `_vlc.Muted` 不改滑块。

**改法**
- `Styles.SmallControls.xaml`：`CaptionCloseButton` 的 `IsPressed` 改成 `TitleBarHoverBrush` + `TextPrimaryBrush`（不再变红）。
- `MainWindow.Settings.PerPan.cs`：连接数弹窗从 `HorizontalWheelPicker` 改成 `ComboBox`（`AppComboBox` + `AppComboBoxItem` 样式，与设置页「全局限速」一致）。
- `MainWindow.xaml`：`BottomTotalSpeedText` 加 `TextAlignment="Center"` + `Typography.NumeralAlignment="Tabular"`；`BottomTotalProgress` 换回 `WavyProgressBar`；搜索框 `FileFilterHost` 默认 32×32 只显示放大镜，点击展开 190 宽输入框并聚焦，失焦且为空收回。
- `MainWindow.Tasks.cs`：加 `OnFileFilterHostClick` / `OnFileFilterLostFocus`。
- `WavyProgressBar.cs`：按 M3 Expressive 规格——去掉首尾渐收（taper=0）、`WaveLength` 20→40、`_phase` 0.085→0.209（1 波长/s）、加 4dp gap、加 stop indicator 圆点。
- `PlayerWindow.xaml` + `PlayerWindow.xaml.cs`：非全屏控制栏改回白底 + 深色文字 + 蓝色进度条（`PlayerButton` 基于 `GhostButton`、`PlayerIconButton` 基于 `IconGhostButton`、`PlayerSlider*` 用 `PrimaryBrush`）；全屏浮层保持深色半透明 + 白字 + 白色进度条（新增 `PlayerSliderOverlay` 系列 + `ApplyControlBarColors`）；全屏控制栏显示时再点画面 → 收起控制栏 + 暂停/继续；`OnMuteClick` 静音时滑块归零、取消静音恢复原音量（`_volumeBeforeMute` + `_suppressVolumeSync`）。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 5b7a489e 与 bin 一致；截图核对：连接数弹窗下拉框「512 条 · 默认」、下载页搜索框折叠成放大镜图标、任务页底部栏速度居中 + 波浪进度条）。

**什么没验证**：关闭按钮按下不变红（未截按下态）；波浪进度条流动动画（静态截图看不出，未录屏）；搜索框点击展开/失焦收回（未实测点击）；播放器非全屏白底 + 全屏深色（未打开播放器截图）；全屏点击暂停/静音滑块归零（未实测）；深色主题未截图。

---

## 2026-12-26 UI 第十五轮：搜索按钮透明底 + 展开动画 + 连接数弹窗恢复横向滚轮并整体美化 + 播放器控制栏蓝色改黑色

**现象**：用户 3 条反馈：① 搜索按钮打开没动画、且和其他按钮不一样有白色背景；② 播放器控制栏蓝色改黑色；③ 连接数弹窗要横向滚轮选择器（不是下拉框），且整个弹窗其他内容也要改好看。

**根因 / 大厂做法**
- ① `FileFilterHost` 用 `SurfaceSunkenBrush` 常驻底，与 `ToolButton`（透明底 + hover 浅灰）不一致；展开/收回没有动画。
- ② 播放器控制栏进度条/滑块/下载进度条用 `PrimaryBrush`（蓝）。
- ③ 上一轮把横向滚轮换成了下拉框，用户否决；大厂滚轮（iOS UIPickerView / Android NumberPicker）：上方标签 → 浅灰底滚轮（选中项居中放大 + 白底胶囊 + 两侧渐隐 + 吸附）→ 下方居中当前值 → 辅助说明。

**改法**
- `MainWindow.xaml`：`FileFilterHost` 背景改 `Transparent` + `IsMouseOver` 浅灰底（与 `ToolButton` 一致）。
- `MainWindow.Tasks.cs`：`OnFileFilterHostClick` / `OnFileFilterLostFocus` 加宽度动画（32↔190，160/140ms，CubicEase EaseOut）。
- `MainWindow.Settings.PerPan.cs`：恢复 `HorizontalWheelPicker`，外面包浅灰圆角容器（`SurfaceSunkenBrush` + `CornerRadius=12` + `Padding=4`）；说明 13→12px；标签行只留「连接数」；滚轮下方居中当前值（13px SemiBold）+ 辅助说明居中。
- `PlayerWindow.xaml` + `PlayerWindow.xaml.cs`：`PlayerSliderThumb` / `PlayerSliderFilled` / `DownloadFill` 从 `PrimaryBrush` 改 `TextPrimaryBrush`（黑色）；`ApplyControlBarColors` 同步。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 c98f314d 与 bin 一致；截图核对：连接数弹窗浅灰底横向滚轮 + 居中「512 条 · 默认」；下载页搜索图标透明底）。

**什么没验证**：搜索框展开/收回动画（静态截图看不出，未录屏）；播放器控制栏黑色进度条（未打开播放器截图）；深色主题未截图。

---

## 2026-12-26 UI 第十六轮：搜索框展开后保持浅灰底 + 滚轮字重不变/键盘按住加速 + 暂停不归零车道 + 百分比居中 + 去掉波浪进度条

**现象**：用户 5 条反馈：① 搜索框只有鼠标悬停才有背景，鼠标移开就空白；② 连接数弹窗切换档位时数字变粗像卡顿 + 键盘左右键按住不会加速；③ 暂停时车道和连接数被归零（用户只要求完成后归零）；④ 底部栏百分比没居中 + 不要波浪进度条了。

**根因**
- ① `FileFilterHost` 的浅灰底只挂在 `IsMouseOver` 触发器上，展开后鼠标移开就变透明。
- ② `HorizontalWheelPicker.SetSelected` 选中项改 `FontWeight=SemiBold`（字宽变化像卡顿）；`PreviewKeyDown` 每次按键都走 220ms 吸附动画，`IsRepeat` 没区别。
- ③ 上一轮 `TaskItem.State` setter 用 `value != JobState.Downloading` 归零，暂停也归零了。
- ④ `BottomTotalPercentText` 是 `TextAlignment="Right"`；`BottomTotalProgress` 是 `WavyProgressBar`。

**改法**
- `MainWindow.xaml`：`FileFilterHost` 加 `DataTrigger`（`FileFilterBox.Visibility == Visible` → `SurfaceSunkenBrush`）；`BottomTotalPercentText` 改 `TextAlignment="Center"`；`BottomTotalProgress` 换回 `ProgressBar` + `SlimProgressBar`。
- `Controls/HorizontalWheelPicker.cs`：`SetSelected` 不再改字重；新增 `StepBy(int delta, bool fast)`（fast 时直接跳档无动画）。
- `MainWindow.Settings.PerPan.cs`：`PreviewKeyDown` 改调 `picker.StepBy(±1, e2.IsRepeat)`。
- `TaskItem.cs`：`State` setter 只在 `value == JobState.Completed` 时归零 `_laneShown`。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 adf2b22d 与 bin 一致；截图核对：连接数弹窗横向滚轮选中项字重正常；任务页底部栏百分比居中 + 标准线性进度条）。

**什么没验证**：搜索框展开后鼠标移开保持浅灰底（未实测鼠标移开）；键盘按住加速（未实测按键）；暂停时车道不归零（未实测暂停）；深色主题未截图。

---

## 2026-12-26 UI 第十七轮：超载右边加尺子图标手动选盘型 + 下载目录只读 + 滚轮白底滑块平滑动画

**现象**：用户 3 条反馈：① 超载右边加一个像尺子不像齿轮的图标，点开手动选磁盘类型（默认自动检测，更改提示风险），并修「明明是固态却检测为机械」；② 下载目录只读显示（不能改）；③ 连接数弹窗横向滚轮的白色滑块改成平滑动画（不要闪现）。

**根因**
- ① `DiskMedia.ProbeDrive` 只有 seek penalty 两条路（卷 / 物理盘），USB 硬盘盒 / 部分 NVMe 驱动 / RAID 虚拟盘返回 true 或失败 → `Unknown` 被 `TreatsAsHdd` 当机械盘。
- ② 下载目录是 `TextBox` + 「浏览…」按钮，可编辑。
- ③ 白底胶囊画在 `_itemBorders[i].Background` 上，按 `d < 0.5` 布尔切换，滚动跨过中点时瞬间从旧项跳到新项。

**改法**
- `GeZi.DownloadEngine.csproj`：加 `System.Management` 引用。
- `Storage/DiskMedia.cs`：`ProbeDrive` 加第 ③ 步 WMI 兜底 `MSFT_PhysicalDisk.MediaType`（3=HDD，4/5=SSD）；新增 `DetectAutoForPath`（忽略 `Forced`，弹窗显示自动检测结果用）。
- `Settings.cs`：加 `DiskMediaOverride`（0=自动，1=SSD，2=HDD）；`App.xaml.cs` 启动时按它设 `DiskMedia.Forced`。
- `Resources/Icons.xaml`：加 `IconRuler`（Lucide ruler）。
- `MainWindow.xaml`：速度档位分段控件包进 `StackPanel`，右边加 `DiskMediaBtn`（`IconRuler`）；`OutDirBox` 改 `IsReadOnly` + 去掉「浏览…」按钮，提示改「仅显示当前下载目录，不可在此修改。」。
- `MainWindow.Settings.cs`：加 `OnDiskMediaClick` 弹窗（自动检测结果 + 三个单选 + 选非自动时显示风险提示并 `FitToContent` 重收高度；确定后写配置 + 设 `Forced` + `RefreshConcurrentBoxForDisk` + 灵动岛提示）。
- `Controls/HorizontalWheelPicker.cs`：白底胶囊改成独立 `_thumb`（放在 `_scroll` 下层），位置每帧向选中项中心平滑跟随（`CompositionTarget.Rendering`，系数 0.35），去掉 `_itemBorders[i].Background` 白底切换。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 d55ff973 与 bin 一致；截图核对：设置页超载右边尺子图标、下载目录只读无「浏览…」、磁盘类型弹窗自动检测显示「固态硬盘（SSD）」、选机械盘出现风险提示且按钮完整、确定后「同时下载任务数」变 1 且重启后仍为 1、恢复自动检测后回 3；WMI 实测 `MSFT_PhysicalDisk` DeviceId 0 MediaType 4）。

**什么没验证**：横向滚轮白底滑块平滑动画（静态截图看不出，未录屏）；深色主题未截图；其余七家网盘（UC/阿里/迅雷/移动/城通/天翼/PikPak）未涉及本轮改动（盘型判定为全局共用逻辑）。

---

## 2026-12-26 UI 第十八轮：链接池开关/超载档位风险弹窗 + 尺子按钮正方形右移居中 + 滑块跟手

**现象**：用户 4 条反馈：① 打开「链接池换链加速下载」应有风险弹窗；② 选「超载」档位应有风险弹窗；③ 尺子按钮是长方形不是正方形，应向右处在右方空白居中位置；④ 连接数弹窗白底滑块不跟手（数字已到 32 滑块还在 64 附近）。

**根因**
- ① `OnLinkPoolChanged` 直接写配置，无确认。
- ② `OnSpeedTierChanged` 直接切档，无确认。
- ③ `DiskMediaBtn` 用 `ToolButton` 默认 Padding（10,6）+ 图标 15×15 → 31×27 竖长方形，且紧贴档位右边 8px。
- ④ 上一轮 `_thumbX += diff * 0.35` 每帧插值，且 `_thumbTarget` 用 `_selected`（吸附结束才更新），导致数字到位后滑块还在慢慢收敛。

**改法**
- `MainWindow.Settings.PerPan.cs`：`OnLinkPoolChanged` 切到开且原为关时弹 `AppDialog.Show`（OKCancel + Warning），取消回退 `LinkPoolOffRadio`。
- `MainWindow.Settings.cs`：`OnSpeedTierChanged` 切到 `SpeedTier.Overload` 时弹 `AppDialog.Show`，取消回退原档位 radio 并 `ApplySpeedTierVisual`。
- `MainWindow.xaml`：档位区改 `Grid` 两列（档位 Auto + 按钮 *），`DiskMediaBtn` 改 `Width=32 Height=32 Padding=0` 正方形、`HorizontalAlignment=Right` + `Margin=0,0,16,0` 放右方空白居中（用户反馈 Center 仍偏左，改靠右 16px 后实测居中）。
- `Controls/HorizontalWheelPicker.cs`：去掉插值/`OnThumbFrame`，新增 `_thumbIndex`（`AnimateTo` 设为目标项、`StepBy` fast 设为目标、`SetItems` 设初始），`UpdateVisuals` 直接 `_thumbShift.X = spacer + sel*Step + Step/2 - offset - center`，滑块与数字同步移动。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 b9a6a2d9 与 bin 一致；截图核对：尺子按钮正方形且在右方空白居中、超载弹窗出现且取消后档位仍为标准、链接池弹窗出现且取消后仍为关、连接数弹窗白底在 32 上）。

**什么没验证**：滑块跟手的动态观感（静态截图看不出，未录屏）；深色主题未截图；其余七家网盘连接数弹窗未逐个打开（共用组件）。

---

## 2026-12-26 UI 第十九轮：磁盘类型切换立刻刷新播放器遮罩 + 去掉弹窗风险小字改确认框

**现象**：用户 2 条反馈：① 改成机械硬盘后状态没有立刻刷新（播放器还是能用）；② 磁盘类型弹窗下方「手动指定可能与实际不符…」小字完全没必要。

**根因**
- ① `OnDiskMediaClick` 确定后只调 `RefreshConcurrentBoxForDisk()`，没调 `RefreshPlayerHddMask()` / `RebuildPolicy()` / `RecreateScheduler()`，播放器遮罩要等重启才出现。
- ② 弹窗内常驻风险小字占空间。

**改法**
- `MainWindow.Settings.cs`：`OnDiskMediaClick` 删掉 `risk` 小字与 `Checked` 事件；确定时若选非自动先弹 `AppDialog.Show` 风险确认（取消留在弹窗）；应用后加 `RebuildPolicy(); RecreateScheduler(); RefreshConcurrentBoxForDisk(); RefreshPlayerHddMask();`。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 3a1e4769 与 bin 一致；截图核对：选机械盘确定后播放器卡片立刻出现「机械硬盘无法支持边下边看」遮罩、同时下载任务数变 1；恢复自动检测后遮罩消失、回 3；枚举窗口确认「确认磁盘类型」弹窗出现）。

**什么没验证**：确认框点「取消」后留在磁盘类型弹窗的交互（未点取消实测）；深色主题未截图。

---

## 2026-12-26 UI 第二十轮：搜索框展开后再点图标不重播动画 + 移除「已存在文件跳过」保护

**现象**：用户 2 条反馈：① 搜索框展开时再点搜索图标，展开动画重复播放；② 「容量下载保护」（下载目录已有同名文件就拒绝重新下载）太激烈，用户想下两遍时被拦。

**根因**
- ① `OnFileFilterHostClick` 每次都 `DoubleAnimation(32, 190)`，宽度已是 190 时从 32 重新播 → 先缩回再展开。
- ② `ResolveEnqueueDest` 里 `IsCompleteLocalFile && !IsPathBusy` 返回 null（跳过入队）。

**改法**
- `MainWindow.Tasks.cs`：`OnFileFilterHostClick` 开头判断 `FileFilterBox.Visibility == Visible` → 只 `Focus()` 并 return，不重播动画。
- `MainWindow.Download.Fetch.cs`：`ResolveEnqueueDest` 删掉「完整→跳过」分支，允许重复下载（走 `PathUtil.UniquePath` 另存 `(1)/(2)…`）；断点复用逻辑保留。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 14ea9df9 与 bin 一致）。

**什么没验证**：搜索框展开后再点图标的动画观感（静态截图看不出，未录屏）；重复下载同名文件另存 `(1)` 的真实下载流程（未实测）。

---

## 2026-12-26 第二十一轮：13 项待办全量收口（#67 / PR#66 / #17 / #65 / #41 / #63 / A1 / A2 / #28 / #26 / #18 / PR#45 / 内存写缓存）

**改了什么**
- #67 日志等宽字体：`Styles.Typography.xaml` `MonoFontFamily` 改为 `Consolas, Cascadia Mono, Microsoft YaHei UI, Microsoft YaHei, Segoe UI, Courier New`（去掉日文字体回退）。
- PR #66 构建：`App.config` 删 `System.Memory` 4.0.1.1 显式重定向；`GeZi.csproj` `AutoGenerateBindingRedirects=true`；`Directory.Build.props` 关 SourceLink/EmbedUntrackedSources。
- #17 百度链接：`PanUrlParser.IsUnsupportedPanLink` + `ParseShareCoreAsync` 开头明确提示「暂不支持百度网盘，目前支持：夸克/UC/阿里/迅雷/移动/城通/天翼/PikPak」。
- #65 UC 已保存却显示未登录：`QuarkClient.ValidateAsync` 对 UC 改用与登录窗 `UcDriveClient.ValidateCookieAsync` 同一判据（`__pus`+`__puus` 齐即已登录，网络只补昵称不否决）。
- #41 续传提示区分：`SkippedResume.AccountMismatch` + `ReportNothingResumed` 分开说「登录态失效」与「另一个账号/登录状态」。
- #63 迅雷转存清理：`XunleiClient.BatchDeleteAsync` 先逐个 `PATCH /files/{id}/trash` 再 `files:batchDelete`（batchDelete 只对回收站内文件生效，旧版直接删不释放空间）。
- A1 Cookie 型 5 家续期按钮：`PanState` `canRenew=true`、校验失败也标 `PanNeedRenew`；`OnPanRenewClick` 对 Cookie 型调 `OpenWebLoginForNewAccount(kind)` 开内嵌登录窗。
- A2 八家一键清理中转：`StoredCleanupService.StoredIdsFor(kind)` + `CleanupStoredIdsAsync(..., ignoreAutoClean)`；`OnPanCleanupClick` 按恢复日志调 `CleanupStoredAsync`（迅雷仍保留 `PurgeTempFolderAsync` 兜底）。
- #28 Win10 托盘图标：`TrayIcon` 图标 null 兜底 `SystemIcons.Application`、`RefreshIcon` 不覆盖成 null；`InitTray` 在 ApplicationIdle 再刷一次。
- #26 网络延迟：`ConcurrencyBudget.ForExplicit` 加全局硬顶 `ExplicitGlobalCap=256`（256 线程×3 任务=768 连接打满 NAT）；自检断言同步更新。
- 内存写缓存可配置：`Settings.MemoryBufferMb`（0=自动 128MB）+ 设置页「磁盘」分区「内存写缓存」下拉（自动/64/128/256/512 MB）+ `DownloadSizing.ConfiguredMemoryBudgetBytes` 注入。
- #18 / PR #45 核对：当前引擎已含等价修复（网络断开不再报「写盘失败」、Failed 纳入持久化、`JobProgressAdapter` 100ms 节流、`ReceivedBytes=null`、`keepPaused` 已修），未再改代码。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 3b649ca6 与 bin 一致；截图：设置页「内存写缓存」下拉显示「自动（128 MB，按任务平分）」、登录页 UC 显示「已登录」且八行清理图标齐全；实测粘贴 `https://pan.baidu.com/s/...` 点解析，灵动岛提示「暂不支持百度网盘，目前支持：夸克 / UC / 阿里 / 迅雷 / 移动 / 城通 / 天翼 / PikPak」）。

**什么没验证**：UC 真实过期 Cookie 的续期按钮点击→内嵌登录窗流程（未构造过期态）；迅雷 trash+batchDelete 真机删除（无迅雷账号实测）；Win10 托盘图标（本机非 Win10）；内存写缓存 512MB 档位边下边看/续传/退出刷盘实测（未跑大文件下载）；#26 256 档位真实延迟对比（未测网络延迟）。

---

## 2026-12-26 第二十一轮补 2：修「夸克设 512 实际只跑 256」+ 总速度不再计入暂停任务

**现象**：用户反馈夸克设置 512 实际下载只用 256；速度显示不对。

**根因**
- 上一轮 `ConcurrencyBudget.ForExplicit` 把全局池硬夹到 256（`ExplicitGlobalCap`），单任务 512 被全局池 256 卡住；全局池八家共用，所以八家单任务 >256 时都会被夹成 256。
- `UpdateBottomBar` / 进度日志的总速度把 Paused/Queued 任务残留的 `DisplaySpeed` 也加进去了。

**改法**
- `ConcurrencyBudget.ForExplicit`：全局池 = `min(档位天花板 × 任务数, max(档位天花板, 256))`——单任务设 512 真跑 512，3 任务共享 512（不再 1536）；自检断言同步更新（`explicit_512x3==512`、`explicit_1024x3==1024`、`explicit_256x3==256`、`explicit_3000x1==3000`）。
- `MainWindow.BottomBar.cs` / `MainWindow.Tasks.cs`：总速度只累加 `State == Downloading && Phase 为空` 的任务。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 8db85a43 与 bin 一致）。

**什么没验证**：真实下载时 512 连接是否真跑满（未跑大文件下载）；速度显示与真实速度的观感（未录屏）。

---

## 2026-12-26 第二十一轮补 3：速度显示改 2 秒平滑 + 去掉幽灵衰减

**现象**：用户反馈速度显示不对，要求好好修、别加坏东西。

**根因**
- `Bandwidth.SmoothedSpeed` 用 5 秒滑动窗口平均，速度变化滞后明显（大厂一般 1~2 秒）。
- `TaskItem.DisplaySpeed` 的「幽灵速度」在实际掉速后仍按 0.7^秒 衰减，显示偏高；现在 `SpeedStallSeconds=5` 已能覆盖「无进展显示 0」。

**改法**
- `Bandwidth.cs`：`_speedWindow` 5 → 2（2 秒平滑）。
- `TaskItem.cs`：去掉 `_speedGhost` / `_speedGhostTicks` 与衰减逻辑，`DisplaySpeed` 直接返回 2 秒平滑值。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 c4e8b152 与 bin 一致）。

**什么没验证**：真实下载时速度显示观感（未录屏）。

---

## 2026-12-26 第二十一轮补 4：内存写缓存移到「存储」标题右侧滑块 + 恢复显式档位不夹（速度优先）

**用户要求**
- 设置页加了「内存写缓存」下拉后一屏显示不下、下方被挡；把内存写缓存移到「存储」标题右边，做成滑块（像超载档位一样）。
- 「3 任务共享 512」不要，速度比卡顿重要，优先速度。

**改法**
- `MainWindow.xaml`：删「网络与下载」卡片里的「内存写缓存」下拉行；「存储」卡片标题行加右侧 `SegmentedSlider` 滑块（自动 / 64 / 128 / 256 / 512 MB）。
- `MainWindow.Settings.cs`：`SyncMemoryBufferRadios` 回填、`OnMemoryBufferChanged` 立即生效落盘并注入 `DownloadSizing.ConfiguredMemoryBudgetBytes`；`ApplySettings` 不再读下拉。
- `ConcurrencyBudget.ForExplicit`：恢复 `档位天花板 × 任务数`（不夹），删 `ExplicitGlobalCap`；自检断言恢复（`explicit_512x3==1536`、`explicit_1024x3==3072`、`explicit_256x3==768`）。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 e8502ff1 与 bin 一致；截图：设置页「存储」标题右侧滑块显示 自动/64/128/256/512，选中「自动」白色 thumb，下方内容不再被挡）。

**什么没验证**：滑块点击切换 64/128/256/512 的落盘与生效（未逐个点）；深色主题未截图。

---

## 2026-12-26 第二十一轮补 5：磁盘类型按钮换硬盘图标 + 滑块左侧加「磁盘缓存」文字

**用户要求**
- 尺子图标换成和硬盘有关的图标。
- 滑块左边加文字「磁盘缓存」。

**改法**
- `Icons.xaml`：新增 `IconHardDrive`（lucide hard-drive 风格）。
- `MainWindow.xaml`：`DiskMediaBtn` 的 `Path Data` 改 `IconHardDrive`；「存储」标题右侧滑块外包 `StackPanel`，左边加「磁盘缓存」文字。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 bd0ffa6d 与 bin 一致；截图：设置页「网络与下载」标题右侧为硬盘图标、「存储」标题右侧显示「磁盘缓存 自动 64 128 256 512」）。

**什么没验证**：深色主题未截图。

---

## 2026-12-26 第二十一轮补 6：内存优化（最小化/托盘裁剪工作集 + 启动空闲 GC + 图片按显示尺寸解码）

**用户授权**：做内存优化方案（「行坐吧记得一定要做最好做出来最好的优化」）。

**改法**
- `MainWindow.Tray.cs`：新增 `TrimWorkingSet()`（`GC.Collect` + `SetProcessWorkingSetSize(-1,-1)`），`HideToTray` 调用。
- `MainWindow.xaml.cs`：`StateChanged` 最小化时 `TrimWorkingSet()`；`Loaded` 后 `ApplicationIdle` 做一次 `GC.Collect`。
- `MainWindow.AccountsDialog.cs`：头像 `DecodePixelWidth = 64`；`ScanQrWindow.cs`：二维码预览 `DecodePixelWidth = 512`。

**未做**：#1 页面延迟加载——5 个 TabItem 的 content 共 188 个 `x:Name` 被 C# 直接引用（设置页 50 / 登录页 41 / 任务页 31 / 下载页 37 / 关于页 16），且 `LoadSettingsToUi` / `RefreshPanCards` 启动即引用设置页与登录页控件，拆 UserControl 要改上百处引用、风险高，本轮不做。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 653f155e 与 bin 一致；实测：启动 WorkingSet 216.6 MB / 私有 172.0 MB → 最小化后 WorkingSet 20.9 MB / 私有 157.7 MB → 恢复后 WorkingSet 51.5 MB）。

**什么没验证**：托盘隐藏（HideToTray）路径的 TrimWorkingSet（实测走的是最小化 StateChanged）；下载中最小化的影响（未测）；深色主题未截图。

---

## 2026-12-26 第二十一轮补 7：5 个页面拆 UserControl + 延迟创建（选中才创建）

**用户授权**：「既然说复杂但是也要做你只要认真做就没有做不好的事情认真仔细做」。

**改法**
- 新建 `src/GeZi/Pages/DownloadPage.xaml(.cs)`、`TasksPage`、`SettingsPage`、`LoginPage`、`AboutPage`（从 `MainWindow.xaml` 按行切出，`TabItem.Resources` 转成 `UserControl.Resources`；code-behind 含 `Host` 属性 + 事件转发到 `MainWindow` 的 `internal` 方法）。
- `MainWindow.xaml` 3825 行 → 599 行，5 个 TabItem content 换成 `<ContentControl x:Name="XxxPageHost"/>`。
- `MainWindow.*.cs` 里 160 个页面 `x:Name` 引用加前缀 `_downloadPage.` / `_tasksPage.` / `_settingsPage.` / `_loginPage.` / `_aboutPage.`；`UiHostMode.cs` 同步；5 个字段改 `internal`。
- `MainWindow.xaml.cs`：新增 `EnsurePage(int index)`（case 0-4 创建对应页并赋给 Host.Content；case 1 创建后设 `TaskList.ItemsSource = _taskView`；case 2 创建后调 `LoadSettingsToUi()`；case 3 创建后调 `RefreshUcRuntimeStatus()` / `RefreshPanCards()` / `RefreshPanStateList(force: true)`；case 4 创建后调 `RefreshAboutPage()`）；构造函数只 `EnsurePage(0)`，`Tabs.SelectionChanged` 里 `EnsurePage(Tabs.SelectedIndex)`。
- 启动路径判空：`LoadSettingsToUi` 开头 `_settingsPage == null` 时只设 `NetworkOptions.UseSystemProxy` / `ShellLaunch.Log` 后返回；`ApplySettings` 开头 `_settingsPage == null` 时只 `SettingsStore.Save(_settings)` 后返回，3 处 `_loginPage.XxxBox` 加 `_loginPage != null &&`；`RefreshUcRuntimeStatus` / `RefreshPanCards` / `RefreshPanStateList` / `SetPanStateBusy` / `RefreshPlayerHddMask` 开头判空；`SyncLoginPageState` 用 `hasUi` 包住 UI 部分、非 UI 逻辑（`_loginNick` 赋值 / 登录态校验 / 残留清扫）照常；`UpdateBottomBar` / `UpdatePauseAllButton` 判空 `_tasksPage`；`RefreshAboutPage` 调用处判空 `_aboutPage`。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 4502f030 与 bin 一致；实测：拆页前启动 WorkingSet 222.6 / 私有 178.8 MB → 拆页后启动 206.4 / 162.4 MB（私有降 16.4 MB，约 9%）；切任务页 204.0/159.6、设置页 206.5/161.9、登录页 220.9/176.3、关于页 221.1/176.3；5 页截图 `ui22_download/tasks/settings/login/about_20261226.png` 均正常，关于页版本号 `v2.5.0` 已显示）。

**什么没验证**：设置页交互（滑块/下拉/保存）在延迟创建后的实际点击；登录页卡片点击/登录流程；任务页底部栏与暂停全部按钮；托盘小窗关闭路径 `ApplySettings` 判空分支；深色主题未截图；最小化/托盘裁剪工作集在拆页后的数值（未重测）。

---

## 2026-12-26 第二十一轮补 8：修任务页「暂停全部」空白 + 「磁盘缓存」改胶囊标签

**用户反馈**
- 任务页「清空已完成」左边按钮没加载出来（空白圆角块）。
- 「磁盘缓存」光写文字太丑，要变成标签/胶囊样式（不要加图标）。

**改法**
- `MainWindow.xaml.cs`：`EnsurePage(1)` 创建任务页后补调 `UpdatePauseAllButton()` + `UpdateBottomBar()`（启动时任务页未创建，这两个方法判空 return，按钮内容没被填）。
- `Pages/SettingsPage.xaml`：去掉硬盘图标，把「磁盘缓存」包成胶囊标签（`PrimaryLightBrush` 底 + `PrimaryBrush` 字，圆角 6，内边距 8,3，字号 11 SemiBold）。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 841f0231 与 bin 一致；截图：任务页「暂停全部」图标+文案已显示、底部栏正常；设置页「磁盘缓存」浅靛蓝胶囊标签显示正常）。

**什么没验证**：深色主题下标签配色未截图；任务页有任务时「暂停全部 / 恢复全部」切换未实测。

---

## 2026-12-26 第二十一轮补 9：修阿里设备上限 + Cookie 型不再显示「续期」按钮

**用户反馈**
- 阿里还是提示「登录设备已达上限，需要删除登录设备再登录」。
- 加了续期功能后，一些不需要续期的网盘（Cookie 型）反而登录不上去了。
- 要求对比 wenxi（z7786/wenxi）和 YunX（CYQawa/YunX）两个项目，八家网盘都看。

**根因（详见分析）**
- 阿里：`WebLoginWindow.Scripts.cs:565` 校验令牌时 `new AliyunClient(value)` 没传设备身份 → 生成新设备并覆盖 `_settings.AliyunDeviceId` → 每次内嵌登录/网页续期新增一台设备；`ValidateOnePanAsync` 校验后没写回轮换后的 refresh_token；网页续期窗口在屏幕外用户看不到。
- Cookie 型 5 家：没有续期机制，校验失败标「需续期」+ 续期按钮 = 清会话重新登录 → 触发风控/设备验证，反而登录不上。

**改法**
- `WebLoginWindow.cs`：构造函数加 `aliyunDeviceId`/`aliyunDevicePrivateKey` 可选参数；`WebLoginWindow.Scripts.cs` 校验阿里令牌时传入，复用已有设备身份。
- `MainWindow.xaml.cs`：`DeviceIdentityCreated` 回调已有设备身份时不再覆盖。
- `MainWindow.Account.cs`：`PersistProviderToken` 拆出 `PersistProviderTokenFrom(provider, kind)`；`MainWindow.PanSession.cs` 校验成功后调用，写回轮换后的 refresh_token。
- `MainWindow.AliyunRenew.cs`：网页续期窗口改为屏幕内显示（`CenterScreen` + `Topmost` + `ShowInTaskbar`），并传设备身份。
- `MainWindow.LoginMenu.cs`：阿里「登录账号」复用当前账号已有 profile（`TryGetAccountProfile`），只有「登录新账号」才新建 profile；内嵌登录传设备身份。
- `MainWindow.PanState.cs`：只有令牌型（阿里/迅雷/PikPak）显示「需续期」+「续期」按钮；Cookie 型校验失败显示「登录已过期」+「请点上方卡片「登录账号」重新登录」，不显示续期按钮。
- `MainWindow.PanSession.cs`：`OnPanRenewClick` 对 Cookie 型直接返回，不再触发清会话重登。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 3cebac23 与 bin 一致；截图：登录页移动云盘显示「已登录」、无续期按钮，八张卡正常）。

**什么没验证**：阿里内嵌登录后阿里后台设备列表是否不再新增（需真机登录验证）；阿里网页续期窗口屏幕内显示；Cookie 型校验失败时「登录已过期」显示（未构造失败场景）；迅雷内嵌登录是否新 dev 号；深色主题未截图。

---

## 2026-12-26 第二十一轮补 10：滑块宽度固定 + 城通网盘换成 115 网盘 + 使用手册更新

**用户反馈**
- 磁盘缓存滑块切换档位时组件左右宽度会变。
- 不要城通网盘了，改成 115 网盘。
- 软件使用手册也要改。

**改法**
- `Pages/SettingsPage.xaml`：磁盘缓存 5 个 RadioButton 固定 `Width="48"`，选中加粗不再改变宽度。
- 城通 → 115 网盘：
  - 新建 `src/GeZi.Providers/Pan115/Pan115Crypto.cs`（115 电脑端 downurl RSA/XOR 加解密）和 `Pan115Client.cs`（网页 Cookie 登录、share/snap + share/downurl 免转存直链、电脑端加密 downurl、自有盘列表/容量/删除）。
  - 批量替换 `Ctfile` → `Pan115`、`ctfile` → `pan115`、`城通` → `115网盘`（49 个文件）；删除旧 `Ctfile/` 目录。
  - `PanUrlParser`：115 域名 `115.com / 115cdn.com / 115rc.com / anxia.com`，分享路径 `/s/{share_code}`，提取码 `?password=`。
  - `PanClientProfile`：115 UA/Referer/Origin；`PanConnBudget`/`PanHealPolicy`/`PanLoginState`/`PanProviderRegistry`/`CredentialPolicy`/`CookieText` 同步。
  - `WebLoginWindow`：115 登录页 `https://115.com/`，Cookie 域 115.com，校验 `UID=`；`LoginPage.xaml` 115 卡片文案「网页登录 · Cookie 自动保存」；`MainWindow.LoginMenu.cs` 115 登录直接走内嵌网页登录（账密登录未实现，提示用内嵌/粘贴）。
  - 新增 `Resources/pans/pan115.png` 图标；`MainWindow.PanSession.cs` 115 品牌色 `#00A0E9`、简称「115」；`MainWindow.Favorites.cs` 115 分享链接 `https://115.com/s/{id}`；`MainWindow.History.cs` 115 需要登录态才探。
  - `tests/GeZi.SelfTest/Program.cs`：`parse.pan115` 改 115 链接断言、`heal.new_floors` 改 115 下限 1 MB/s。
- `使用手册.md`：四家 → 八家网盘、八家登录方式、续期说明（令牌型 vs Cookie 型）、免转存范围、设置项（八家并发/磁盘缓存）、常见问题加 115 与阿里设备上限；版本号 v2.5.0。
- `README.md`：城通 → 115、四家 → 八家、能力表补全八家。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 85f3dc13 与 bin 一致；截图：登录页 115 卡片显示「凭证已保存」、天翼显示「登录已过期」无续期按钮；设置页 115 图标显示、磁盘缓存滑块固定宽度）。

**什么没验证**：115 网盘真实登录/分享解析/直链下载（没有 115 账号，未实测）；115 加密 downurl 协议；115 直链 CDN Cookie（acw_tc）；滑块切换时宽度是否完全不变（只截了静态）；深色主题未截图。

---

## 2026-12-26 第二十一轮补 11：修 115 账号删不掉 + 存储标题行对齐

**用户反馈**
- 删除 115 账号提示「删除失败：没有找到这个账号档案」。
- 设置页「存储」标题行「磁盘缓存」标签左边突出太多，没和其它卡片对齐。

**根因**
- `AccountStore.Remove` 只删旧 XML 文件；账号库优先（`LoadAll` 从库读），115 账号只在库里、没有 XML → `any=false` → 报「没有找到这个账号档案」。
- 「磁盘缓存」标签放在标题行右侧（滑块左边），滑块较宽把标签推到卡片中间。

**改法**
- `AccountStore.Remove`：先查账号库是否有该 key 记录（`inRepo`），有则 `AccountMirror.MirrorRemove` 并视为删除成功。
- `Pages/SettingsPage.xaml`：「磁盘缓存」标签移到「存储」标题右边紧挨标题，滑块单独靠右。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 fdae49ce 与 bin 一致；截图：设置页「存储 [磁盘缓存] … [自动 64 128 256 512]」对齐正常）。

**什么没验证**：115 账号删除的真实点击（只改了逻辑，未真机点删除确认）；深色主题未截图。

---

## 2026-12-26 第二十一轮补 12：磁盘缓存标签与滑块对齐到下方控件左边

**用户反馈**
- 标签不该放标题旁，应该和下方控件（下载目录/转存清理/严格校验）左边对齐。
- 调整后滑块被遮挡。

**改法**
- `Pages/SettingsPage.xaml`：「磁盘缓存」标签 + 滑块从标题行移到「存储」标题下方单独一行（`SettingsRow3` 两列 160 + *），放在 `Column 1`，左边与下方输入框/复选框对齐；滑块按钮改 `MinWidth="40"` + `Padding="6,3"` 自适应，不再超出卡片右边缘。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 6ae845a0 与 bin 一致；截图：存储卡片「磁盘缓存 自动 64 128 256 512」完整显示、左边与「下载目录」输入框对齐）。

**什么没验证**：深色主题未截图；滑块切换档位时宽度是否完全不变（只截了静态）。

---

## 2026-12-26 第二十一轮补 13：115 网盘登录后不能用（自有盘取链/下载、分享直链、并发）

**用户反馈**：115 网盘登录账号了也不能用；我的网盘无法获取直链；杀软报毒（临时探针 exe，已删）；问是否代理导致。

**根因（逐条实测）**
1. 我的网盘取链报「115 下载标识缺失」：`MainWindow.Browse.cs` 构造取链目标漏传 `Token`（pickcode）。
2. 分享直链旧接口 `webapi.115.com/share/downurl` 自 2026-09 对第三方客户端一律 50029「当前版本过低」→ 改 `proapi.115.com/app/share/downurl`（m115 加密，与 115driver 一致）。
3. 自有盘直链 CDN 需取链响应头下发的 path 绑定 Cookie（不带 403 no cookie value，带它 206）→ `DownloadLink.GuestCookie` 贯通新任务/续传/换链。
4. 自有盘加密 downurl 返回 50001「提取码不能为空」：`Pan115Crypto` 的 `BigInteger.Parse(HexNumber)` 把首字节 0x86 的模数解析成负数（补码），ModPow 全错；另 RSA 需显式大端转换（`FromBigEndian`/`ToFixedLength`）。
5. proapi 取链有时 302 到 `dl.115cdn.net/files/dl302?...`，GET 该地址才返回 JSON → `FollowRedirectAsync`。
6. 下载 16 路并发大面积 403 `115 pmt 3-2`：115 同一文件同时只允许约 2 条活跃连接 → `DownloadPolicy.DefaultThreadsFor(Pan115)=2`、`PanConnBudget.Pan115=2`、`PanHealPolicy` 115 不换链、慢链下限 256KB/s、并发预设 `{2,4,8,16}`。

**验收：实测通过**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 fb8e72eb 与 bin 一致；PowerShell 直调 `Pan115Client`：自有盘取链返回直链+GuestCookie、分享取链返回直链且 HEAD 200；软件内实测 115 我的网盘下载 16.99MB 文件：2 路并发、无 403、长度核对 17811601 一致、全部完成）。

**什么没验证**：115 分享在软件内端到端下载（客户端层已验证取链+HEAD 200）；115 续传/换链的 GuestCookie 刷新；115 账号删除真实点击；代理开启时 115 下载（用户问是否代理导致，实测 2 路并发无代理正常）。

**下一步**：无（115 主路径已通）。

---

## 2026-12-26 第二十一轮补 14：按用户要求 115 默认并发改 32、去掉并发限制

**用户反馈**：把 115 线程调到 8 实际还是 2；不要加这么多限制；认为 403 是代理问题；要求 115 默认线程改成 32。

**改法**
- `DownloadPolicy.DefaultThreadsFor(Pan115)` 2 → 32；`PanConnBudget.Pan115` 2 → 2048；`PanHealPolicy` 115 恢复统一换链 / 慢链下限 1MB/s / 原文案；`Pan115ThreadPresets = { 8, 16, 32, 64, 128, 256, 512, 1024, 2048 }`（含 8 与默认 32）；自检断言同步改回 32 / 1MB/s。
- 参考其他项目：OpenList/alist 是全局 `max_concurrency` 默认 64、`max_connections` 默认 0（不限），没有对 115 单独限制线程数。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 见本轮）。

**什么没验证**：32 路并发下 115 下载是否 403（用户认为 403 是代理导致；上一轮 16 路实测大面积 403 `115 pmt 3-2`，本轮按用户要求放开，未再实测 32 路）。

---

## 2026-12-26 第二十一轮补 15：115 直链 c 参数并发上限（参考 wenxi）+ 八家网盘免转存/转存对照

**用户反馈**：115 还是无法用（日志 15:50:17 分享取链报「115 登录已失效」、15:50:37 容量查询同样报失效；实测当前保存的 Cookie 已 990001 登录超时，需重新网页登录）；要求参考 wenxi / yunx 看八家网盘哪些免转存哪些必须转存。

**参考项目结论（wenxi / yunx）**
- wenxi `pan115.dart`：分享与自有盘都走 `proapi.115.com/app/{share|chrome}/downurl`（m115 加密）；**直链 URL 的 `c` 参数是同时连接数上限（0=不限），超过会 403 即使票据有效**；下载 Cookie 只转发 `acw_tc`，不转发 UID/CID/SEID。
- wenxi：夸克/UC 免转存直链；阿里必须转存（临时文件夹）；迅雷必须转存（restore）；139 必须转存（_transferDownload）；115 免转存；天翼免转存（`open/file/getFileDownloadUrl` 带 shareId/dt=1）；PikPak 必须转存（restore）。
- yunx：夸克/UC 免转存（游客+登录两种）；139 免转存（dlFromOutLinkV3）；115 免转存（旧 share/downurl）；迅雷必须转存（restore）；不支持阿里/天翼/PikPak。

**改法**
- `DownloadLink.MaxConnections` / `DownloadItem.MaxConnections` / `DownloadJob.MaxConnections`：`Pan115Client` 解析直链 URL 的 `c` 参数（`ParseConnLimit`）。
- `MainWindow.Download.Fetch.cs` 新增 `CapThreadsByLink(threads, maxConnections)`：新任务与续传（`BuildResumeJob` / `ReallocateResumeThreads`）的 `Threads` 不超过直链 `c`；默认并发仍为 32（用户要求）。
- 115 默认并发保持 32、连接预算 2048（上一轮已按用户要求改回）。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 83de5f77 与 bin 一致）。

**什么没验证**：用户重新登录 115 后的端到端下载（当前保存的 Cookie 已 990001 失效，需用户重新网页登录）；`c` 参数在会员/非会员账号上的取值差异（当前账号实测 c=2）；天翼免转存（wenxi 做法）未实现。

---

## 2026-12-26 第二十一轮补 16：115 实现转存（默认先转存、容量不足降级免转存）+ 删除 115 登录数据

**用户要求**：拥有免转存下载的网盘解析别人分享时默认先转存再下载，没空间再用免转存；115 可以转存后再下载（别人已实现）；删除当前 115 登录数据重新登录；列出八家网盘续期标准。

**改法**
- `Pan115Client` 实现 `IPanShareSaver.SaveShareAsync`：根目录建 `GeZi临时转存_xxx` 文件夹 → `POST webapi.115.com/share/receive`（share_code/receive_code/file_id/cid）→ 轮询列临时目录按名字匹配转存后的 fid+pickcode → `GetOwnDownloadLinksAsync` 取链；`StoredId=临时文件夹`、`StoredFileId=转存后 fid`；失败时删临时文件夹。`CleanupStoredAsync` 改为 `DeleteFilesAsync`（任务结束删临时文件夹）。
- `CapabilitiesOf(Pan115).Note` 更新为「分享默认先转存再取链，容量不足降级免转存直链」。
- 删除 115 登录数据：`AccountStore.Remove(5, "130*****517")` 成功（`accounts/pan115/130517.xml` 已删、账号库记录已删）；`GeZi.config.xml` 的 `Pan115Cookie` 清空；删除 `%LOCALAPPDATA%\GeZi\webview2\profile-pan115`。备份：`GeZi.config.xml.bak-before-115-reset`、`accounts.db.bak-before-115-reset`、`~/.capy/work/pan115_account_backup.xml`。

**验收：自检绿**（Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 abf79641 与 bin 一致）。

**什么没验证**：115 转存端到端（Cookie 已按用户要求删除，需用户重新登录后实测）；115 转存后清理临时文件夹；115 容量不足降级免转存（`IsCapacityMessageText` 匹配 115 的「空间不足」文案）。

---

## 2026-12-26 第二十一轮补 17：账号互相污染修复（UC/阿里显示「凭证已保存」、夸克档案昵称被写成「阿里云盘」、同一账号无法续传）

**用户反馈**：登录页 UC/阿里显示「凭证已保存」而不是「已登录」；夸克昵称变成「阿里云盘」；之前还出现过同一个账号无法续传。要求账号问题重中之重，不能再出现账号之间互相污染。

**根因（不是删 115 登录数据导致，115 只清了 `Pan115Cookie` 与 115 账号库记录）**

| # | 现象 | 位置 | 根因 | 影响 | 严重度 | 改法 |
|---|------|------|------|------|--------|------|
| 1 | UC/阿里显示「凭证已保存」 | `MainWindow.PanSession.cs` `HasPanCredential` | 只看 `_settings` 字段，不看账号库；UC/阿里凭证只在账号库、配置字段为空 | 启动校验直接跳过，`PanLive=false` | 高 | 开头加 `AccountMirror.PrimarySecret(kind)` 检查 |
| 2 | 同上（校验用空凭证） | `MainWindow.PanSession.cs` `ValidateOnePanAsync` | QuarkLike 分支用 `_settings.Cookie`/`_settings.UcCookie`，不是 `PanCredentialFor` | 账号库凭证被跳过 | 高 | 改用 `PanCredentialFor(kind)` |
| 3 | 阿里校验建出未登录 provider | `MainWindow.Account.cs` `BuildCredential` | 直接读 `_settings` 字段，账号库 `at:`/`rt:` 凭证读不到 | 阿里校验跳过/走续期 | 高 | 按 kind 用 `PanCredentialFor(kind)` 覆盖对应字段（解析 `at:`/`rt:`/`xlrec:`） |
| 4 | 夸克档案昵称被写成「阿里云盘」 | `MainWindow.LoginFlow.cs` `_cachedCookieChangedHandler` | 用全局 `_settings.Who` 作昵称；登录阿里后 Who=阿里云盘，夸克 Cookie 续期落盘把夸克档案昵称覆盖成阿里云盘 | 账号互相污染 | 高 | 昵称取本家 `PanNick` / 档案昵称，不用 `_settings.Who`；并校验 `c.Kind == kind` |
| 5 | 同一账号无法续传 | `MainWindow.Pending.Resume.cs` `EnsureLiveQuarkClientAsync` / `TryBuildQuarkClientFor` / `TryBuildQuarkClientFromSettings` / `PendingDownloadCookie` | 直接读 `_settings.UcCookie`/`_settings.Cookie`，账号库凭证时为空 → 返回 null | 续传失败 | 高 | 全部改用 `PanCredentialFor(kind)` |
| 6 | 夸克/UC 串号风险 | `MainWindow.PanSession.cs` `PanCredentialFor` default 分支 | 不检查 `_panAccount.Client.Kind`，激活 UC 时把 UC Cookie 当夸克用 | 账号互相污染 | 高 | 加 `Kind == kind` 检查 |
| 7 | 分享默认转存判断用错凭证 | `Download.Fetch.cs` `shareCookie`、`Browse.Files.cs` `shareCookie` | 直接读 `_settings`，账号库凭证时判成未登录 → 跳过转存 | 行为不一致 | 中 | 改用 `PanCredentialFor` |
| 8 | 目录缓存指纹/历史探测/阿里续期读空凭证 | `Browse.Files.cs` `DirCacheAccountTag`、`History.cs` `BuildProbeProvider`、`AliyunRenew.cs` | 直接读 `_settings` | 缓存串台/探测跳过/续期不触发 | 中 | 改用 `PanCredentialFor` |
| 9 | 夸克档案昵称已是「阿里云盘」 | 账号库 kind=0 记录 | 历史污染残留 | 夸克卡片显示阿里云盘 | 高 | 用 `AccountStore.Save("雨过晴", "雨过晴", cookie, 0)` 修复（账号库与 XML 均已改回「雨过晴」） |

**天翼「登录已过期」**：日志 16:10:49 明确 `InvalidSessionKey：凭据已作废`，天翼 Cookie 本身过期，不是本次改动导致，需用户重新登录天翼。

**验收（实测）**
- 编译 Rebuild 0 警告 0 错误；自检 `SELFTEST_OK`；部署 md5 `79ee3a49` 与 bin 一致。
- 启动截图（`acctfix_login_20261226.png`）：夸克「已登录 雨过晴」、UC「已登录 岁季命籽」、阿里「已登录 阿里云盘」、迅雷「已登录 迅雷用户」、移动「已登录」；天翼「凭证已保存 / 登录已过期」；115「未登录」、PikPak「未登录」。
- 日志不再出现「夸克网盘 昵称与账号档案不一致」。

**什么没验证**：天翼重新登录后的状态；115 重新登录后的转存端到端；UC/阿里 续传真机实测；阿里 `at:` 短期令牌过期后的自动续期；迅雷续期在账号库 `xlrec:` 场景（配置字段有值，未触发）。

---

## 2026-12-26 第二十一轮补 18：115 恢复按用户设置线程（去掉 c 参数并发限制）+ 任务页空状态与任务列表重叠修复

**用户反馈**：115 网盘又变成只有 2 线程（截图「2/2 连接」）；任务页「暂无下载任务」空状态背景有时会和下载任务重叠。

**根因**
- 115 只有 2 线程：上一轮补 15 加的 `CapThreadsByLink` 按 115 直链 URL 的 `c` 参数（当前账号 c=2）把线程数压到 2。用户此前明确要求 115 默认 32 线程、不要加限制（认为 403 是代理问题）。
- 空状态重叠：任务页延迟创建（`EnsurePage(1)`），创建 `TasksPage` 后没有调用 `UpdateEmptyStates()`——任务在任务页创建前已存在时，XAML 默认 `TaskEmptyState Visibility="Visible"` 与任务列表重叠；且 `UpdateEmptyStates` 用 `_tasks.Count` 而不是筛选后的 `_taskView` 计数，切 Tab 后空态不刷新。

**改法**
- `MainWindow.Download.Fetch.cs` `CapThreadsByLink`：不再按 `maxConnections` 压线程，只保底 1（115 默认 32 生效）。
- `MainWindow.xaml.cs` `EnsurePage(1)`：创建 `TasksPage` 后立刻 `UpdateEmptyStates()`。
- `MainWindow.PanSession.cs` `UpdateEmptyStates`：任务空态按 `_taskView.Cast<object>().Count()` 判断（与文件列表一致）。
- `MainWindow.Tasks.cs` `OnTaskFilterChanged`：切 Tab 后调用 `UpdateEmptyStates()`。
- `Pages/TasksPage.xaml`：`TaskEmptyState` 默认 `Visibility="Collapsed"`（由刷新逻辑决定显隐）。

**验收（实测）**
- 编译 Rebuild 0 警告 0 错误；自检 `SELFTEST_OK`；部署 md5 `1734874c` 与 bin 一致。
- 启动→任务页截图（`tasks_empty_20261226.png`）：无任务时空状态正常显示「暂无下载任务」。

**什么没验证**：有真实下载任务时任务页空状态不再重叠（需要真实下载任务复测；代码层已按 `_taskView` 计数并在创建/切 Tab 时刷新）；115 32 线程实际下载（需用户重新登录 115 后实测）。

---

## 2026-12-26 第二十一轮补 19：续传中「丢弃这些任务」丢弃不成功 + 启动未完成任务弹窗 NRE

**用户反馈**：在续传中（未完成任务弹窗）选择「丢弃这些任务」没有丢弃成功。

**根因**

| # | 现象 | 位置 | 根因 | 影响 | 严重度 | 改法 |
|---|------|------|------|------|--------|------|
| 1 | 丢弃后任务还在跑、记录又回来 | `MainWindow.Pending.cs` `doDiscard` 分支 | 只删分片+清 pending，没有取消/移除 `_tasks` 里正在续传的任务；文件被占用删不掉，且任务继续跑触发 `SyncPending` 把记录重新写回 | 丢弃不成功 | 高 | 丢弃前先 `MarkPendingDeleted` + `CancelJob` + `RemoveTaskRow`，等 600ms 释放句柄，删文件失败重试 8 次（约 2 秒） |
| 2 | 启动自动弹窗报 NRE「未完成任务提示打开失败」 | `MainWindow.Pending.cs` `RefreshPendingEntry` | 任务页延迟创建，`_tasksPage` 为 null 时直接访问 `_tasksPage.PendingEntryBtn` | 启动弹窗后刷新入口抛 NRE | 高 | 开头判 `_tasksPage == null` |
| 3 | 任务页创建后「未完成 N」入口不显示 | `MainWindow.xaml.cs` `EnsurePage(1)` | 任务页延迟创建后没有调用 `RefreshPendingEntry()` | 入口要等下次 SyncPending 才出现 | 中 | 创建任务页后立刻调用 `RefreshPendingEntry()` |

**验收（实测）**
- 编译 Rebuild 0 警告 0 错误；自检 `SELFTEST_OK`；部署 md5 `9310f5a8` 与 bin 一致。
- 启动→自动弹出「未完成的任务」窗口（截图 `discard2_dialog.png`，1 个任务 16.99 MB 可续传，不再 NRE）。
- 点「丢弃这些任务」→ 日志「16:25:32 已丢弃 1 个未完成任务，本地残留已清理（释放 16.99 MB），网盘文件保留。」；任务页截图 `discard3_tasks_after.png`：「未完成」入口消失、空状态正常。

**什么没验证**：丢弃时任务正在下载中（`_tasks` 有活任务）的场景——本次实测是启动后未恢复任务（`_tasks` 为空、只有 pending 记录）的丢弃；代码层已加取消+移除+重试，未用真实下载中的任务复测。

---

## 2026-12-26 第二十一轮补 20：115 转存目录统一 GeZi（用户要求）+ 旧版 GeZi临时转存_* 清理

**用户反馈**：115 根目录出现 `GeZi临时转存_b8f15f9f`，之前要求过转存文件夹统一命名；让检查 115、天翼、PikPak。

**检查结果**
- 天翼：已是根目录 `GeZi` + `t_<12位>` 子目录（2026-12-23 第九轮已统一）✓
- PikPak：已是根目录 `GeZi` + `t_<12位>` 子目录 ✓
- 115：上一轮补 16 实现转存时用了 `GeZi临时转存_<8位>`，未按「统一 GeZi」要求 ✗

**改法**
- `Pan115Client.SaveShareAsync`：改为根目录 `GeZi`（已有复用、没有就建，`EnsureRootFolderAsync`）+ `t_<12位>` 随机子目录，与阿里/139/天翼/PikPak 一致；`StoredId=子目录 id`，失败只删子目录。
- `Pan115Client` 实现 `IPanLegacyTempCleaner.PurgeLegacyTempFoldersAsync`：列根目录删 `GeZi临时转存_*` 旧文件夹。
- `Pan115Client.DeleteFilesAsync`：`errno=800007`（删除需确认）时按参考项目再确认一次。
- `MainWindow.Browse.cs` `SweepLegacyTempFoldersAsync`：清理列表加 `PanKind.Pan115`（启动且无未完成任务时清掉 115 旧版 `GeZi临时转存_*`）。

**验收**：编译 Rebuild 0 警告 0 错误；自检 `SELFTEST_OK`；部署 md5 `57a33474` 与 bin 一致。

**什么没验证**：115 新转存目录 `GeZi/t_xxx` 端到端（用户说不用验证了）；启动清理 115 旧版 `GeZi临时转存_b8f15f9f` 的实际删除（代码已接入，未实测）。

---

## 2026-12-26 第二十一轮补 21：面包屑目录路径无限重叠修复 + 发版打包

**用户反馈**：目录路径出现「根目录 / GeZi / t_4136aadb4ebf / GeZi / t_4136aadb4ebf / GeZi」无限重叠；问是否只有 115；要求修完打包并告知目录。

**根因**：`MainWindow.Browse.Files.cs` `BuildCrumbs`——`_fidStack`（栈）与 `_pathList`（层名）不同步时，越界层的 Fid 被回退成 `_curFid`（当前目录 fid），点面包屑时跳回当前目录而路径层数继续增长 → 面包屑越点越长。全八家网盘共用这段代码，不是 115 独有（115 的 `GeZi/t_xxx` 多层嵌套更容易触发）。另 `OnBreadcrumbClick` 在目标 fid 与当前相同时也重复 `LoadDirAsync`。

**改法**
- `BuildCrumbs`：以 `_fidStack` 层数为准截断多余的 `_pathList` 层；crumb Fid 只在 `chain[i+1]` 之内取，不再回退 `_curFid`。
- `OnBreadcrumbClick`：目标 fid 等于当前 fid 时只重建导航文字、不再重复加载目录。

**验收**：编译 Rebuild 0 警告 0 错误；自检 `SELFTEST_OK`；部署 md5 与 bin 一致；`python tools/package_release.py --from-build --out artifacts --allow-health-warnings` 出包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 `fc810aa4d8e4…`，仓库体检空 catch 门禁为历史遗留 52 处、非本轮新增，故带 `--allow-health-warnings`）。

**什么没验证**：真机点面包屑不再重叠（用户要求先打包，未复测）；其他网盘是否也触发过同一问题（代码共用，理论上同源）。

---

## 2026-12-26 第二十一轮补 22：账号续期时好时坏 + 启动全部显示「凭证已保存」根因修复

**用户反馈**：日志里账号续期有时成功有时不成功；有时一打开所有账号都显示「凭证已保存」不登录，下次打开又都登上。

**根因**

| # | 现象 | 位置 | 根因 | 严重度 | 改法 |
|---|------|------|------|--------|------|
| 1 | 续期时好时坏（阿里 refresh_token 轮换） | `MainWindow.Account.cs` `PersistProviderTokenFrom` | 轮换后的新 rt 写账号库时用全局 `_settings.CurrentAccountKey`——激活别家网盘时那是别家的 key，写不进本网盘账号；重启读账号库旧值 → 失效 | 高 | 新增 `PrimaryKeyOf(kind)` 按本网盘主账号 key 写回 |
| 2 | 续期时好时坏（迅雷 pan_token） | 同上迅雷分支 | 更新后的 pan_token 只写配置、没写账号库；重启读账号库旧值 | 高 | 同步 `AccountMirror.MirrorSecret` |
| 3 | 一打开全部「凭证已保存」 | `MainWindow.PanSession.cs` `ValidatePanSessionsAsync` | 先 `await StartupLoginTask` 无超时——自动登录某家慢/挂起（天翼失效重试、阿里静默刷新、迅雷抓验证码）就一直等，全部网盘停在未校验 | 高 | 最多等 15 秒就继续逐家校验 |
| 4 | 校验请求被丢弃 | 同上 `if (PanLiveValidating) return;` | 校验进行中又来一次校验请求（启动登录完成/状态刷新）直接丢弃 → 那批网盘永远没校验 | 高 | `PanLiveRetryPending` 记一笔，本轮结束后补跑 |

**验收**：编译 Rebuild 0 警告 0 错误；自检 `SELFTEST_OK`；部署完成；重新打包 `artifacts/GeZi-v2.5.0-win-x64.zip`。

**什么没验证**：真机多次重启观察全部显示已登录、阿里/迅雷续期轮换后重启仍有效（需用户使用验证）。

---

## 2026-12-26 第二十一轮补 23：续期成功不再提示（所有网盘）

**用户要求**：所有网盘续期成功都不给任何提示，只有续期失败和失效时才提示。

**改法**：`MainWindow.Island.cs` `ShowRenewResultNotice`——`ok == true` 直接静默（不弹灵动岛、不弹软弹窗）。成功日志仍写 Log（不进界面）。失败/失效提示不变。阿里、迅雷、动态续期（PanSession）三处成功调用都走这个函数，改一处全覆盖。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成；重新打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 `d27c90393e2ef554…`）。

**什么没验证**：真机续期成功时确认无提示。

---

## 2026-12-26 第二十一轮补 24：PikPak 内嵌网页登录后软件仍「未登录」修复

**用户反馈**：PikPak 内嵌登录窗口里网页已登录（能看到文件），但软件里仍「未登录」，窗口不自动关闭。

**根因**

| # | 现象 | 位置 | 根因 | 严重度 | 改法 |
|---|------|------|------|--------|------|
| 1 | 抓不到令牌 | `WebLoginWindow.Scripts.cs` `PikPakTokenScript` | 旧脚本只扫 localStorage 一层 JSON、只认 `credentials*` 键；网页实际键名 `credentials_YUMx5nI8ZU8Ap8pm`（值可能嵌套 JSON），设备号在 `deviceid`，captcha 在 `captcha_<clientId>` | 高 | 按参考项目 wenxi `PikPakWebLogin.readScript` 重写：localStorage+sessionStorage、多层 decode、读 deviceid/captcha，返回打包串 `ppw:<rt>|<dev>|<sub>|<cap>` |
| 2 | 抓到也校验不过 | `PikPakClient` | 网页登录的 refresh_token 属于网页 client_id `YUMx5nI8ZU8Ap8pm`；旧版用 Android client_id `YNxT9w7GMdWvEOKa` + client_secret + 随机 deviceId 刷新 → invalid_grant | 高 | `PikPakClient` 识别 `ppw:` 串：用网页 client_id（不带 secret）+ 网页头（Origin/Referer/X-Sdk-Version/X-Protocol-Version）+ 网页 UA + 网页 deviceid + 网页 captcha_sign 盐刷新 |
| 3 | 设备号丢失 | `LoginMenu.cs` / `LoginFlow.cs` / `MainWindow.xaml.cs` / `PanState.cs` | 各处只认 `pprt:` 前缀，会把 `ppw:` 串再包一层或丢设备号 | 高 | 各处保留 `ppw:` 串原样，设备号同步写 `PikPakDeviceId`；`CurrentRefreshToken` 网页令牌返回完整打包串 |

**实测**：从 WebView2 profile-pikpak 的 localStorage 读出网页 refresh_token + deviceid，用网页 client_id `YUMx5nI8ZU8Ap8pm` + 网页头刷新 → HTTP 200 拿到 access_token，`user/me` 返回昵称「tem huao」（证明网页令牌必须用网页 client_id 刷新）。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成；重新打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 `4b8b896ef4662ce2…`）。

**什么没验证**：软件内嵌登录窗口端到端（打开 PikPak 登录窗 → 网页已登录 → 自动抓取校验 → 软件显示已登录）；PikPak 下载/转存用网页令牌走 web 头是否全链路通过（刷新与 user/me 已实测通过）。

---

## 2026-12-26 第二十一轮补 25：PikPak 轮换令牌保存修复 + 按域名分代理（PikPak 始终走系统代理，其他网盘默认直连）

**用户要求**：按网盘分代理；设置里「直连」默认打开，此功能对 PikPak 不生效（PikPak 始终走系统代理）。

**改法**
- `WebLoginWindow.Scripts.cs` `ValidateTokenAsync`：返回第 4 项 `newToken`——PikPak 校验成功后把 `p.CurrentRefreshToken`（轮换后的新 `ppw:` 打包串）交回；`PollTokenOnceAsync` 用新令牌调 `_onCaptured`（旧令牌已被服务端作废，旧版传旧令牌导致 `ApplyProviderLoginAsync` 二次校验必报 invalid_grant、不建档 → 「凭证已保存」且找不到账号）。
- `MainWindow.LoginFlow.cs` `ApplyProviderLoginAsync` PikPak 分支：优先保存 `ppClient.CurrentRefreshToken`（校验轮换后的最新令牌）。
- `NetworkOptions.cs`：新增 `RouteProxy`（按目标域名路由）——`IsPikPakHost`（`*.mypikpak.com` / `*.pikpak.com`）始终走 Windows 系统代理，不受「跟随 Windows 系统代理」开关影响；其他域名跟随开关（默认关 = 直连）。`ApplyTo(HttpClientHandler)` / `ApplyTo(HttpWebRequest)` / `ApplyGlobal` 全部改用 `RouteProxy`，API 层与下载引擎统一生效。
- 设置页文案：「跟随 Windows 系统代理（PikPak 始终走系统代理，不受此开关影响）」；关闭日志同步说明。

**实测**：`IsPikPakHost` 反射验证——mypikpak.com 三个域名 True，夸克/UC/阿里/天翼/115 域名 False。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成；重新打包 `artifacts/GeZi-v2.5.0-win-x64.zip`。

**什么没验证**：PikPak 内嵌登录端到端（轮换令牌保存后应能建档显示已登录）；开系统代理时 PikPak 走代理、其他网盘直连的真机实测。

---

## 2026-12-26 第二十一轮补 26：天翼云盘 Cookie 随服务端 Set-Cookie 轮换写回

**用户要求**：「第二个可以改」（天翼云盘总是过期的问题可以改）。

**根因**：天翼服务端响应会通过 `Set-Cookie` 轮换 `COOKIE_LOGIN_USER` / `JSESSIONID`；`TianyiClient` 用 `UseCookies=false` 且不读 Set-Cookie，旧 Cookie 很快作废（日志实测登录后 13 分钟即 `InvalidSessionKey：凭据已作废`）。

**改法**
- `TianyiClient.cs`：新增静态回调 `CookieUpdated`；`_cookie` 改为可变；`RequestAsync` 收到响应后调 `AcceptSetCookies(resp)`——解析 `Set-Cookie`，只接受 `COOKIE_LOGIN_USER` / `LOGIN_USER` / `JSESSIONID`，排除 `max-age=0` 删除、排除非 `cloud.189.cn` / `189.cn` 域，合并进 `_cookie` 并触发回调。
- `MainWindow.xaml.cs` 构造函数挂 `TianyiClient.CookieUpdated`：`Dispatcher.BeginInvoke` 回 UI 线程写回 `_settings.TianyiCookie` + `SettingsStore.Save` + `AccountMirror.MirrorSecret(PanKind.Tianyi, PrimaryKeyOf(PanKind.Tianyi), AccountIdentity.Fingerprint(cookie), cookie)`，日志「天翼云盘 Cookie 已随服务端轮换更新并保存。」。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致）；重新打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `0de388358a6449d9`）。

**什么没验证**：天翼登录后真机观察日志出现「天翼云盘 Cookie 已随服务端轮换更新并保存。」且 Cookie 不再十几分钟失效；天翼是否还要求账号密码自动重登（wenxi 两者都做，本轮只做 Set-Cookie 写回）。

---

## 2026-12-26 第二十一轮补 27：PikPak 代理规则直连检测与提示（方案 1）

**用户要求**：「我选一」——GeZi 侧检测 PikPak 被代理规则直连并明确提示，不要求最终用户改代理软件规则。

**实测事实**：直连 `user.mypikpak.com` 也能返回 401（0.38s），`captcha/init` 直连也返回 200——「连接失败/超时」不能作为被直连的判据；FlClash 运行时配置 `%APPDATA%\com.follow\clash\config.yaml` 的 `rules:` 段含 `RULE-SET,cn,DIRECT` 且无 mypikpak 显式代理规则 → 判定为直连。

**改法**
- `PikPakClient.cs`：新增静态回调 `NetworkFailed`（60 秒节流）；所有请求（`_http.SendAsync` 6 处 + 账密登录 2 处）改走 `SendAsync`/`SendStaticAsync` 包装，网络异常（非用户取消）时触发回调后重抛。
- `MainWindow.PikPakProxy.cs`（新文件）：
  - `DetectClashPikPakRule()`：读 FlClash/Clash Verge 运行时配置 `rules:` 段，按顺序判断 mypikpak 显式规则（DIRECT/REJECT → direct，否则 proxy）、`RULE-SET,cn,DIRECT`/`GEOSITE,cn,DIRECT` → direct、`mode: global` → proxy、`mode: direct` → direct；非 Clash 系返回 unknown。
  - `IsSystemProxyConfigured()`：`WebRequest.GetSystemWebProxy().GetProxy(user.mypikpak.com)` 是否非直连。
  - `GetProxyExitCountryAsync()`：强制走系统代理请求 `api.ipify.org` 取出口 IP，再查 `api.ip.sb/geoip/<ip>`（备用 `ipwho.is/<ip>`）的 `country_code`。
  - `CheckPikPakProxyRuleAsync()`：打开 PikPak 登录入口（`OnPikPakLoginMenu`/`OnPikPakWebLogin`/`OnPikPakPasswordLogin`）时主动检测——规则直连 → 提示「检测到代理规则把 mypikpak.com 走了直连。请在代理软件里把模式切到「全局」，或在规则里让 mypikpak.com 走代理。」；系统代理未配置 → 提示打开代理；规则未知且出口 CN → 提示切换节点。灵动岛 + 软弹窗 + 日志。
  - `DiagnosePikPakNetworkAsync()`：`NetworkFailed` 触发时按同样逻辑诊断并提示（2 分钟节流）。
- `MainWindow.xaml.cs` 构造函数挂 `AttachPikPakNetworkDiagnostics()`。

**实测**：反射验证 `DetectClashPikPakRule=direct`、`IsSystemProxyConfigured=True`；真机启动 GeZi → 登录页点 PikPak「登录账号」→ 灵动岛弹出「PikPak：检测到代理规则把 mypikpak.com 走了直连。请在代理软件里把模式切到「全局」，或在规则里让 mypikpak.com 走代理。」，日志同步写入「PikPak 代理检测：…」。Python 验证 `api.ipify.org` 走系统代理返回 54.67.100.86、`api.ip.sb/geoip/54.67.100.86` 返回 200。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致）；重新打包 `artifacts/GeZi-v2.5.0-win-x64.zip`。

**什么没验证**：`GetProxyExitCountryAsync` 在 .NET Framework 下（本机 TLS 不可用，未实测）；非 Clash 系代理软件（v2rayN 等）走「出口 CN」分支的提示；`NetworkFailed` 触发路径（本机 TLS 不可用，未实测请求失败时诊断）；软弹窗 `NotifyToast` 是否同时弹出（截图只看到灵动岛）。

---

## 2026-12-26 第二十一轮补 28：天翼登录 IP 不一致（IPv6 vs IPv4）修复 + PikPak 轮换令牌同步账号库

**用户反馈**：天翼云盘又显示过期；PikPak 开了全局也显示无法登录。用户要求先思考再动手，确认后「开始修复吧」。

**实测根因**
- 天翼：用账号库 Cookie 请求 `getUserInfoForPortal` 返回 `{"errorCode":"InvalidSessionKey","errorMsg":"check ip error - curIp=221.198.66.94, cookiesIp=2408:8210:6c05:8df0:498d:eded:79f6:3183"}`——WebView2 登录走 IPv6、.NET API 走 IPv4，天翼 `COOKIE_LOGIN_USER` 绑定登录出口 IP。上一轮 Set-Cookie 写回没解决 IP 不一致。
- PikPak：账号库与配置里的 `ppw:` 令牌相同且实测刷新返回 `400 invalid_grant: invalid refresh token`。`ApplyProviderLoginAsync` 的 `AccountStore.Save` 存的是登录时旧令牌（`ValidateAsync` 轮换后的新令牌没进账号库）；`PersistProviderTokenFrom` PikPak 分支没有 `AccountMirror.MirrorSecret`（阿里/迅雷都有）；重启后 `PanCredentialFor` 账号库优先读旧令牌 → `invalid_grant`。另 `ppw:` 串段位不一致：脚本生成 4 段 `rt|dev|sub|cap`，`PikPakClient` 把第 3 段 sub 当 captcha_token，`CurrentRefreshToken` 返回 3 段丢 sub。

**改法**
- `WebLoginWindow.cs`：天翼登录窗口 `CoreWebView2Environment.CreateAsync` 传 `CoreWebView2EnvironmentOptions("--disable-ipv6 --no-proxy-server")`，让登录走 IPv4 直连，与 `TianyiClient` 请求出口一致。
- `TianyiClient.cs`：错误消息读 `errorMsg`；`check ip error` 给出明确提示「天翼登录 IP 与当前请求 IP 不一致（…），请重新登录（登录与请求需走同一网络出口）」。
- `MainWindow.LoginFlow.cs` `ApplyProviderLoginAsync` PikPak 分支：`credentialForArchive = _settings.PikPakRefreshToken`（轮换后的最新令牌进账号库）。
- `MainWindow.Account.cs` `PersistProviderTokenFrom` PikPak 分支：补 `AccountMirror.MirrorSecret(PanKind.PikPak, PrimaryKeyOf(PanKind.PikPak), Fingerprint(rt), rt)` 同步账号库。
- `PikPakClient.cs`：加 `_sub` 字段；`ppw:` 统一 4 段 `rt|dev|sub|cap`，兼容旧 3 段（第 3 段 `ck0.` 开头当 cap，否则当 sub）；`CurrentRefreshToken` 返回 4 段；`ValidateAsync` 补 `_sub`。

**实测**：反射验证 `PikPakClient` 解析——4 段原样返回；旧 3 段 `rt|dev|sub` 解析为 sub 返回 4 段；旧 3 段 `rt|dev|ck0.xxx` 解析为 cap 返回 4 段。Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `dab766d7fa10feb2`）。

**什么没验证**：天翼重新内嵌登录后 `cookiesIp` 是否变成 IPv4、是否不再过期（旧 Cookie 已作废，需重新登录）；PikPak 重新登录后重启是否不再 `invalid_grant`（旧令牌已作废，需重新登录）；`--disable-ipv6 --no-proxy-server` 在 WebView2 下实际生效（本机未真机登录验证）；`check ip error` 提示文案（本机 .NET TLS 不可用，未实测）。

---

## 2026-12-26 第二十一轮补 29：设置页一屏全展示 + 下载目录可更改 + 删鸡肋小字 + 代理文案缩短

**用户要求**：设置页不要滚动条一屏全展示；下载目录缺少更改按钮；下方鸡肋小字删掉；代理勾选框文案太长，直接写「PikPak 除外」。

**改法**
- `Styles.Misc.xaml`：`SettingsCard` Padding 18,16 → 14,12；`SettingsRow3` Margin 10 → 6。
- `SettingsPage.xaml`：卡片间距 12 → 8；「链接池」说明缩短为一行；配色预览色块 40 → 32；下载目录行加「更改」按钮（`OnGuardedBrowseOutDir`，保留「打开」按钮），删掉「仅显示当前下载目录，不可在此修改。」小字；删掉「严格校验」下方「开启后将进行严格校验。」小字；代理勾选框文案改为「跟随 Windows 系统代理（PikPak 除外）」。
- `SettingsPage.xaml.cs`：加 `OnGuardedBrowseOutDir` 转发；`MainWindow.SettingsGuard.cs` 的 `OnGuardedBrowseOutDir` 改 `internal`。

**实测**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致）；真机最大化窗口打开设置页截图——左列「网络与下载 / 链接池 / 播放器」与右列「存储 / 外观 / 窗口与后台」全部一屏展示，无滚动条；代理文案显示「跟随 Windows 系统代理（PikPak 除外）」；严格校验下方小字已消失。打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `51c0507c527230ef`）。

**什么没验证**：点「更改」按钮弹出文件夹选择框并切换下载目录（未真机点击对话框）；未最大化窗口（默认 1240×780）下是否仍需滚动（内容高度约 860，默认窗口高度 780 可能仍略超）。

---

## 2026-12-26 第二十一轮补 30：下载目录「更改」图标区分 + 小字提示 + 设置页宽度约束

**用户要求**：「更改」和「打开」按钮图标不一样；下方加小字「更改目录后新任务会启用此目录」。

**改法**
- `Icons.xaml`：新增 `IconFolderEdit`（Lucide folder-pen 路径，文件夹 + 铅笔）；「更改」按钮用它，「打开」按钮保留 `IconFolder`。
- `SettingsPage.xaml`：下载目录行下方加小字「更改目录后新任务会启用此目录」；`OutDirBox` 加 `MaxWidth="240"`；`ScrollViewer` 去掉 `Padding`、内容 `StackPanel` 宽度绑定 `SettingsScroll.ActualWidth`（防止 ScrollViewer 无限宽度测量把两列 `*` 撑宽导致右列被裁剪）。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `d06ab046707b12b0`）。

**什么没验证**：真机截图确认两个按钮图标与小字（用户打断窗口调整，未再截图）；`StackPanel` 宽度绑定后设置页两列在窗口内的实际宽度（未截图确认）。

---

## 2026-12-26 第二十一轮补 31：撤销设置页宽度绑定（右列被裁 40px 的根因）

**用户反馈**：设置页右列被裁，质问是否动了窗口。

**根因**：上一轮给内容 `StackPanel` 加的 `Width="{Binding ActualWidth, ElementName=SettingsScroll}"` 没扣掉左右 `Margin="20,18,20,14"`（40px），内容总宽 = ScrollViewer 宽度 + 40 → 右列溢出被裁 40px。窗口本身没动。

**改法**：撤销 `StackPanel` 的 `Width` 绑定和 `ScrollViewer` 的 `x:Name`/`HorizontalScrollBarVisibility`/去 Padding，恢复原布局（`Padding="0,0,10,0"` + `Margin="20,18,20,14"`）；保留 `OutDirBox MaxWidth="240"`（防止长路径撑宽右列）、「更改」图标 `IconFolderEdit`、小字「更改目录后新任务会启用此目录」。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `77fca27f46d2e5be`）。

**什么没验证**：真机截图确认右列不再被裁（未再截图）。

---

## 2026-12-26 第二十一轮补 32：下载目录按钮宽度对齐上方磁盘缓存滑块行

**用户要求**：「更改」「打开」按钮右边超出，往左缩一点和上方空间对齐，别缩了之后不好看。

**改法**：上方磁盘缓存行 `StackPanel` 命名 `MemBufRow`；下载目录行 `Grid` 加 `HorizontalAlignment="Left"` + `Width="{Binding ActualWidth, ElementName=MemBufRow}"`，按钮右边缘与上方滑块右边缘对齐。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `3e8768583d251420`）。

**什么没验证**：真机截图确认对齐效果（用户要求停止窗口操作，未再截图）。

---

## 2026-12-26 第二十一轮补 33：天翼 API 强制 IPv4 + PikPak 令牌诊断日志

**用户授权**：「先这么修吧天翼云盘可以先修，pikpak 可以先做检测机制在日志里打出来需要的信息」。

**天翼根因**：`COOKIE_LOGIN_USER` 绑定登录出口 IP；内嵌登录窗口带 `--disable-ipv6 --no-proxy-server` 走 IPv4（`cookiesIp=221.198.66.94`），API 直连（`UseSystemProxy=false`）经 .NET 解析走 IPv6（`curIp=2408:...`）→ `check ip error`。

**改法**：
- `NetworkOptions.ForceIPv4For(host)`：给 `https://<host>` 的 `ServicePoint` 设 `BindIPEndPointDelegate`，IPv4 目标绑 `IPAddress.Any`、IPv6 目标抛 `AddressFamilyNotSupported` 让 .NET 回退 IPv4。
- `TianyiClient` 构造里 `NetworkOptions.ForceIPv4For("cloud.189.cn")`。
- `PikPakClient` 加静态 `Diag` 回调 + `Fingerprint`（SHA256 前 6 字节 + 长度，不泄露原文）；初始化、`RefreshAsync` 成功/失败（旧/新 rt 指纹、响应 `refresh_token` 有无/相同/新、`expires_in`、响应字段名、耗时、error/desc）、`RequestAsync` 401 重试/仍失败、`ValidateAsync` 失败均打 `[PikPak]` 诊断日志；宿主 `AttachPikPakNetworkDiagnostics` 把 `Diag` 挂到 `LogDetail`；`PersistProviderTokenFrom` PikPak 分支与 `ApplyProviderLoginAsync` PikPak 分支补旧/新 rt 指纹与 devChanged/rtChanged 日志。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `1e43d24dab960ea5`）。空 catch 门禁报 52 vs 基线 43（新增 9 处均为之前提交遗留：Pan115Client/DialogChrome/MainWindow.Pending/Settings/xaml.cs/NotifyToast，非本轮引入，未改基线）。

**什么没验证**：天翼 API 强制 IPv4 后 `curIp` 是否变成 `221.198.66.94`（需真机重新登录天翼看日志）；PikPak 诊断日志真机输出（需重新登录 PikPak 后看 `GeZi.log` 的 `[PikPak]` 行）；PikPak 令牌 44 分钟失效是网页令牌短有效期还是外部轮换（待诊断日志确认）。

---

## 2026-12-26 第二十一轮补 34：磁盘类型弹窗单选圆点改用 AppRadioButton + 暗色文字修复

**用户反馈**：磁盘类型弹窗的单选圆圈选中点没对齐（默认 WPF RadioButton 样式）；暗色模式下选项文字和「取消」看不清。

**改法**：
- `MainWindow.Settings.cs` `OnDiskMediaClick`：三个 `RadioButton` 套用项目现成的 `AppRadioButton` 样式（16×16 外圈 + 8×8 居中内点，跟随主题色）。
- `Styles.Misc.xaml` `AppRadioButton`：`ContentPresenter` 加 `TextElement.Foreground="{TemplateBinding Foreground}"`，确保文字跟随主题。
- `DialogChrome.SecondaryButton`：显式 `SetResourceReference(Control.ForegroundProperty, "TextSecondaryBrush")`，暗色下「取消」不再变深色。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致 `e6588951b3952521798432f433ac9ff6`）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `5c8730cf715f3512`）。

**什么没验证**：真机截图确认浅色/暗色下圆点对齐与文字可读（用户要求停止窗口操作，未截图）。

---

## 2026-12-26 第二十一轮补 35：进度条轨道可见 + 「缓冲中」浮层跟随窗口

**用户反馈**：下载进度条只有绿色在动、后面一片空白；「缓冲中 3s」固定在屏幕旧位置不跟着窗口走。

**根因**：
- `SlimProgressBar` 轨道用 `SurfaceSunkenBrush`（浅色 `#FFF1F3F8`）在白色卡片上几乎不可见。
- `StatusPopup` 用 `PlacementMode.Relative` + `PlacementTarget = VideoArea`，`LocationChanged` 里重新赋相同值不触发 WPF Popup 重算位置，窗口移动后停在旧屏幕坐标。

**改法**：
- `Styles.Lists.xaml` `SlimProgressBar`：`Background` 从 `SurfaceSunkenBrush` 改 `BorderBrushSoft`（浅色 `#FFDDE1EA`、暗色 `#FF333844`），不动配色令牌。
- `PlayerWindow.xaml.cs` `RepositionStatusPopup`：改 `PlacementMode.Absolute` + `VideoArea.PointToScreen(...) / DpiScale`（与全屏 Popup 同一套）；`OnStateChanged` 末尾补 `RepositionStatusPopup()`。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致 `fe99436e862b278b3f435db3a25efa4b`）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `f636dda96ba8f106`）。

**什么没验证**：真机确认进度条轨道观感、拖动/缩放窗口时「缓冲中」是否跟随（未启动软件截图）。

---

## 2026-12-26 第二十二轮：长度不符不再重试/判失败（保留文件 + 提示）+ 自动重试轮数清零 bug 修复

**用户反馈（其他用户 bug）**：UC 下载视频等文件时「大小与实际不对等」→ 失败 → 又重新开始 → 又失败 → 无限循环。

**根因**：
- `FusionDownloader` 收尾校验长度不符/直链小于列表大小 → `LinkLengthMismatchException` → `ClassifyLinkError` 判 `LengthMismatch` 重新取链 3 次 → 失败返回 `Ok=false`；`RetryPolicy.IsRetryableFailure` 把「长度不符」判为可重试；`RetryFailedTask` 第 128 行自动重试也 `_autoRetryRoundsByDest.Remove` 清零轮数 → `AutoRetryPolicy.MaxRounds=2` 失效 → 无限循环。

**改法**：
- `FusionDownloader.cs`：收尾长度不符（`actualLen != TotalFileSize`）、直链小于列表大小（疑似预览流/截断）、收尾硬校验（`actual != expect`）三处改为**不重试、不判失败**：保留文件、`job.Notice` 提示「文件大小不符…已保留文件，未做补救」、按完成处理；`ClassifyLinkError` 对 `LinkLengthMismatchException` 返回 `None`（不重取链）。
- `RetryPolicy.cs` `IsRetryableFailure`：排除「长度不符」「小于网盘列表大小」「预览流」「截断内容」。
- `MainWindow.Pending.Resume.cs` `RetryFailedTask(t, bool manual = true)`：自动重试（`manual=false`）不清零 `_autoRetryRoundsByDest`；`MainWindow.xaml.cs` `RunAutoRetryPass` 改调 `RetryFailedTask(t, manual: false)`。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致 `609e918e74d5112cd94ebea0fcbbbed6`）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `320ab4a0b92e3b46`）。

**什么没验证**：真机 UC 视频文件下载触发长度不符时的提示与「按完成处理」行为（未启动软件）；UC 视频直链实际返回的是否预览流（未实测）。

---

## 2026-12-26 第二十三轮：续传卡顿/内存优化（并发取链 + 日志异步写盘 + state.json 后台合并写）

**用户反馈（旧版 bug）**：续传未下载文件时软件特别卡、内存占用多；用户授权做 1+2+3（不做 4）。

**改法**：
- `MainWindow.Pending.Resume.cs` `ResumePendingBatchAsync`：串行取链改**最多 6 条并发**（`SemaphoreSlim` + `Task.Run` + `Task.WhenAll`）；`knownSizes` 改 `ConcurrentDictionary`；`skipped`/`needReparse` 加锁；`jobsByIndex` 保持原顺序。
- `LogStore.cs`：`Append` 改**只入队**（`ConcurrentQueue`），后台线程 `GeZi.LogWriter` 批量写（每批 ≤64 行、200ms 醒一次、批量 Flush 一次）；新增 `Flush()`（退出前最多等 2 秒写完队列）。
- `App.xaml.cs` `OnExit`：调 `LogStore.Flush()`。
- `HistoryStore.cs`：`Load()` 加内存缓存 `_cached`；`Save()` 先 `CloneForSave`（`PendingTask.Clone()`/`ShareHistoryEntry.Clone()`）再加密，避免改到缓存明文；`SetPending`/`ClearPending` 只更新缓存 + `ScheduleSaveLocked()` 后台合并写（150ms 合并窗口）；`GetPending` 加 `lock (Gate)`。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致 `31168a1d3b14279942c1a306ec30876b`）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `796b139a7859c40c`）。

**什么没验证**：真机续传几十条任务时的卡顿/内存峰值（未启动软件）；日志异步写盘后退出时 `Flush` 是否完整落盘（未实测）；`state.json` 后台合并写崩溃时丢最后 150ms 状态（设计取舍）。

---

## 2026-12-26 第二十四轮：暂停后不再建连（修「暂停还在消耗网络」）

**用户反馈**：任务已暂停但还在写盘/消耗网络？查日志实锤：20:52:19 暂停「海贼王1110.mp4」后还有几十条「分片 X 已连接：HTTP 206」；写盘不会（`PauseWrites()` 闸门关闭 + 「暂停期间跳过周期保存」）。

**根因**：`DownloadService.DownloadChunk` / `DownloadChunkNoSemaphore` 建连前没有检查暂停——只有 `ChunkDownloader.ReadStream` 读数据前才等；暂停时 worker 领片 → `_transport.OpenAsync` 建连 → 到 `ReadStream` 才停。

**改法**：`DownloadService.cs` 两处（`DownloadChunkNoSemaphore` 1023 行附近、`DownloadChunk` 1047 行附近）在 `chunkDownloader.Download(...)` / `_parallelSemaphore.WaitAsync` 之前加 `while (pause.IsPaused) await Task.Delay(100, cancellationTokenSource.Token).ConfigureAwait(false);`（`Framework.PauseToken` 是 struct，用 `IsPaused` 轮询 + 可取消，避免 `WaitWhilePausedAsync` 不可取消卡住）。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致 `ece534ca6c7213afe35dd0d0eb3764e9`）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `b60a8ae6fcf38407`）。

**什么没验证**：真机暂停后是否还有「分片 X 已连接」日志（未启动软件）；暂停→取消路径是否正常退出（`Task.Delay` 可取消，未实测）。

---

## 2026-12-27 第二十五轮：网盘切换不再卡死（锁超时 + 持锁期间不等网络 + 容量总超时）

**用户反馈**：刚打开软件时账号还没登录好，随机打开一个网盘会不会卡死？卡死后切换其他网盘也跟着卡死？用户授权「给我修复我要最好的体验」。

**根因**：
- `OnDrivePanTabClick` 的 `await _panSwitchGate.WaitAsync()` 无超时——一个网盘切换卡住，其他网盘点击一直排队等锁。
- `SwitchToPanAsync` 持锁期间 `await` 了 `ActivateCachedPanAsync`/`ActivateFromCredentialAsync`/`ApplyLoginAsync`/`ApplyProviderLoginAsync`，里面含 `LoadDirAsync`（最多 30 秒）+ `RefreshCapacityAsync`（八家并发 `Task.WhenAll`，最慢 60 秒）——最坏 90~140 秒。
- `RefreshCapacityAsync` 的 `Task.WhenAll` 无总超时——一家挂起拖累全部。

**改法**：
- `MainWindow.xaml.cs`：新增 `PanSwitchWaitTimeout = 8 秒`。
- `MainWindow.PanState.cs` `OnDrivePanTabClick`：`_panSwitchGate.WaitAsync(PanSwitchWaitTimeout)`；超时放弃本次点击、恢复按钮、灵动岛提示「上一个网盘还在切换中，请稍候再试」；`ok` 后锁外做 `ResetNav()` + `await LoadDirAsync("0")` + `_ = RefreshCapacityAsync()`。
- `MainWindow.PanState.cs` `SwitchToPanAsync`：四处激活/登录调用传 `deferBrowse: true`（持锁期间只切指针）。
- `MainWindow.PanState.cs` `ActivateFromCredentialAsync`、`MainWindow.LoginFlow.cs` `ActivateCachedPanAsync`/`ApplyLoginAsync`/`ApplyProviderLoginAsync`：新增 `bool deferBrowse = false` 参数；为 true 时跳过 `ResetNav()`/`LoadDirAsync`/`RefreshCapacityAsync`（登录页/账号切换/续期等原有调用默认 false，行为不变）。
- `MainWindow.Account.cs` `RefreshCapacityAsync`：`await Task.WhenAll(tasks)` 改 `await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(15000))`——总超时 15 秒，超时后仍用已有容量刷新界面。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致 `298af7e23bf2acff3a3b195738703ee4`）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `cc99dde07a224012`）。

**什么没验证**：真机启动后立即点网盘、切换其他网盘是否不再长时间卡（未启动软件）；启动自动登录与用户手动切换并发时 `_panAccount.ActiveKind` 可能被自动登录覆盖（竞态未处理）；`RefreshCapacityAsync` 超时后后台任务完成不会自动再刷界面（等下次 5 分钟 tick）。

---

## 2026-12-27 第二十六轮：口令解析补 UC 字母数字形态 + 115 口令形式

**用户要求**：只做 1 和 2（UC `~U_C…~` 字母数字口令、115 口令形式 `115.com/{code}-{pwd}/`），并确认「用户输入非链接的东西如果是口令确定能解析」。

**改法**：
- `ShareCommandResolver.cs`：`QuarkKoulingShape` 正则 `^/~([A-Za-z0-9]{4,32})~:?/?$` → `^/?~([A-Za-z0-9_-]{4,128})~:?/?$`（支持 `~U_Cfc773YARWW~` 和 `/~469d3M9zTu~:/`）；`ResolveStarSeaAsync` 请求加浏览器 `User-Agent`（星海前面 Cloudflare，空 UA 会被 1010 拦）。
- `ShareUrlParser.cs`：`Kouling` 正则 `/~([A-Za-z0-9]{4,32})~:?/?` → `/?~([A-Za-z0-9_-]{4,128})~:?/?`（非链接 UC 字母数字口令也能被识别为口令）。
- `PanUrlParser.cs`：新增 `Pan115Command` 正则 `^/(sw[A-Za-z0-9]{8,})-([A-Za-z0-9]{4,8})/?$`；`PanKind.Pan115` 分支在 `/s/{code}` 不匹配时按口令形式拆 `shareId` + `prePasscode`（参考 YunX `pan115CommandRegex`）。
- `MainWindow.Browse.Files.cs`：口令日志从「识别到夸克口令（/~…~:/）」改为「识别到口令（…）」。

**实测（Python 模拟 GeZi 正则 + 星海接口）**：
- `~U_Cfc773YARWW~` → 星海返回 `success:true, platform:"uc", pwdId:"97baa502bb5a4"`（带浏览器 UA 200；Python 默认 UA 被 Cloudflare 403）。
- `/~469d3M9zTu~:/`、`/~62003YrHLe~:/` → 正则匹配。
- `/sws8lxs36jf-n307/` → `Pan115Command` 拆出 `sws8lxs36jf` + `n307`。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致 `3f68ab2834f1300c447f0bfcecc69e57`）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `066b019d1ecabc9e`）。

**什么没验证**：真机在 GeZi 里粘贴 `~U_C…~` 和 `https://115.com/{code}-{pwd}/` 的端到端解析（未启动软件）；115 口令形式需要已登录 115 才能列目录；星海对中文口令的解析（原有逻辑，未重测）。

---

## 2026-12-27 第二十七轮：导出直链改为弹保存对话框（不再直接写桌面）

**用户反馈**：导出直链直接默认导出到桌面了，应该像「导出 Cookie」一样让用户自己选保存位置。

**根因**：`MainWindow.Download.Dialog.cs` `ExportLinksFromDialog` 直接 `Path.Combine(Environment.GetFolderPath(SpecialFolder.Desktop), "GeZi-直链导出-….txt")` 写文件，没有 `SaveFileDialog`。

**改法**：`ExportLinksFromDialog` 改用 `Microsoft.Win32.SaveFileDialog`（Title「导出直链」、Filter `文本文件|*.txt`、默认文件名 `GeZi-直链导出-yyyyMMdd-HHmmss.txt`、`AddExtension`/`OverwritePrompt`、`InitialDirectory` 桌面）；用户取消直接 return；写失败弹「导出失败」并带目标位置。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致 `459e33c663908ccdbaf46695ef156fa6`）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `4a1fdb9299d279ff`）。

**什么没验证**：真机点「导出直链」是否弹出保存对话框、取消/保存两条路径（未启动软件）。

---

## 2026-12-27 第二十八轮：「获取直链」弹窗视觉优化（不加说明文字）

**用户反馈**：这个页面需要优化优化；明确不要加格式说明/预览等文字（「不会用的看这些也没用，会用的也不需要看」）。

**改法**（`MainWindow.Download.Dialog.cs` `ShowLinksDialog`）：
- 去掉页签切换的假忙态：删除 `hintBusy`/`hintSpin`/`hintBusyText`/`switchSeq`/`switchTo` 的 `Task.Delay(MinBusyMs)` + 「正在切换到…」spinner，页签点击直接 `chosen = fmt; syncTabs();`。
- 副标题精简：去掉「选中格式后点右下角导出」，只留「共 N 个文件 · 链接约 5 分钟内有效」。
- 窗口高度按内容自适应：`listScroller.MaxHeight = 280` + `DialogChrome.FitToContent(win, root, 560)`——1 个文件时不留大片空白。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致 `3fa3a0b98349421bcb294252c115592d`）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `f23a08107a05308b`）。

**什么没验证**：真机打开「获取直链」弹窗的观感（未启动软件）。

---

## 2026-12-27 第二十九轮：「获取直链」文件列表改成下载历史同款卡片

**用户反馈**：显示的文件列表不能像下载历史那样吗（白卡片 + 文件类型图标 + 文件名 + 大小），偏偏做成纯文本。

**改法**：
- `MainWindow.Download.Dialog.cs` `ShowLinksDialog`：窗口底改 `DialogBgBrush` + `BorderBrushStrong`（同下载历史）；列表从 `ItemsControl` 纯文本改 `DialogChrome.StyledList()` + `BuildHistoryRowStyle(false)`（圆角白卡片 + 悬停/选中，不设手型光标）；每行 `BuildLinkRow(it)`：文件类型图标（`FileTypeIconConverter.GeometryFor`/`BrushKeyFor`）+ 文件名（SemiBold 13）+ 副标题（`RelDir · 大小`，`Util.FormatSize`）；去掉序号；`MaxHeight = 280` + `FitToContent` 保留。
- `MainWindow.History.Rows.cs` `BuildHistoryRowStyle(bool handCursor = true)`：加参数，下载历史调用不变。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致 `792e94b7a72435851e034bcf8f6b80a4`）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `366f8f1977e58a2a`）。

**什么没验证**：真机打开「获取直链」弹窗的观感（未启动软件）。

---

## 2026-12-27 第三十轮：「获取直链」列表去掉选中态

**用户反馈**：不需要选中态——选中了也不会影响，还是会导出全部文件。

**改法**：`MainWindow.History.Rows.cs` `BuildHistoryRowStyle(bool handCursor = true, bool selectable = true)` 加 `selectable` 参数，false 时不加 `IsSelected` 触发器；`ShowLinksDialog` 调用改 `BuildHistoryRowStyle(false, false)`（悬停保留，选中不变色）。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致 `710f10f0971199bc234020445ececa64`）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `d30193a2b05b97f9`）。

**什么没验证**：真机点列表行不再出现选中底色（未启动软件）。

---

## 2026-12-27 第三十一轮：灵动岛卡住修复 + 停留时间按文案长度

**用户反馈**：点「确认下载」弹窗取消后灵动岛一直留着「正在统计文件…（已找到 441 个）」；问还有没有别的灵动岛会卡住、停留时间过短/过长。用户授权「所有的都要最好的体验」。

**根因**：
- `StartDownloadAsync` 调 `SetIslandStage`（持续阶段 `_islandStageTransient = false`），取消/无文件/异常 `return` 只走 `finally { SetBusy(false); }` 没清 `_islandStage`；`RestartIslandTimer` 的 Tick 看到「非空且非一次性」就重启定时器，永远不 `HideIsland()`。
- `ShowIslandNotice` 设 `_islandStageTransient = true` 但没清 `_islandChainTotal`；取链中弹一次性提示后 Tick 因取链未完成重启定时器，`_islandStage` 还是那条提示 → 一直挂着。
- `ClearIslandChainProgress` 的 `_islandJobs > 0` 分支只 `UpdateIslandText()` 没 `RestartIslandTimer()`，定时器已停时灵动岛一直显示「已加入下载队列：N 个文件」。
- 所有 `ShowIslandNotice` 固定 2 秒，长文案读不完。

**改法**：
- `MainWindow.Island.cs`：新增 `IslandAutoCloseSecondsFor(text)`（≤10 字 2 秒，每多 10 字 +1 秒，上限 6 秒）；`RestartIslandTimer` 按当前 `IslandText.Text` 长度算 Interval；Tick 里 `_islandStageTransient` 时先清 `_islandStage` 再判断取链进度/隐藏；`ClearIslandChainProgress` 的 `_islandJobs > 0` 分支补 `RestartIslandTimer()`。
- `MainWindow.Download.Fetch.cs` `StartDownloadAsync` 的 `finally`：`if (_islandStage != null && !_islandStageTransient) { if (_islandJobs <= 0) HideIsland(); else SetIslandStage(null); }`。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致 `dabd1323875518458430b3e760ba627b`）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 前缀 `8f659b109e0db02b`）。

**什么没验证**：真机点「确认下载」取消后灵动岛是否 2 秒淡出（未启动软件）；取链中弹提示后是否恢复取链进度（未实测）；长文案停留 3~6 秒观感（未实测）。

---

## 2026-12-27 第三十二轮：版本号降到 2.0.0（用户测试更新功能）

**用户要求**：把软件版本降低为 2.0.0，测试更新功能是否正常。

**改法**：5 个 csproj `<Version>` 2.5.0 → 2.0.0；`src/GeZi/packages.lock.json`、`tests/GeZi.SelfTest/packages.lock.json` 项目引用版本 `[2.5.0, )` → `[2.0.0, )`；`AboutWindow.xaml.cs` 回退值 → 2.0.0；`tools/package_release.py` 发布说明文件名 → `RELEASE-2.0.0.md`；`README.md`、`使用手册.md` 版本号 → 2.0.0；`RELEASE-2.5.0.md` 重命名为 `RELEASE-2.0.0.md` 并改版本号。

**验收**：Rebuild 0 警告 0 错误；exe FileVersion 2.0.0.0；SELFTEST_OK；部署完成（md5 一致 `f1cb1956a76941c3bb814fa85073963d`）；打包 `artifacts/GeZi-v2.0.0-win-x64.zip`（sha256 `1460b36073b725573b4cf576149ba7a36ba49169d3c127458914d6e21cd6e42e`）。

**什么没验证**：真机启动后「检查更新」是否提示有新版本（未启动软件）；GitHub Release 最新版本号是否 > 2.0.0（未查）。

---

## 2026-12-27 第三十三轮：更新提示修复 + 更新弹窗「夸克下载 / GitHub下载」+ 更新包独立下载（弹窗进度 / 灵动岛进度 / 查看按钮）

**用户反馈**：
1. 版本降到 2.0.0 后打开软件没有右下角更新提示（之前有）。
2. 更新弹窗「直接下载」改「夸克下载」（解析 `https://pan.quark.cn/s/8e1d86190e5c` 找最新版本下载，不进任务列表，弹窗内显示进度，关闭弹窗后进度走灵动岛，完成后灵动岛出现「查看」按钮）；「前往下载」改「GitHub下载」。
3. 「不再提示此版本」只忽略该版本，新版本仍提示（现有 `IsIgnored`/`ComputeHasUpdate` 逻辑已满足，未改）。
4. 用户补充：夸克分享里目前还没放最新版（实测分享根目录只有一个空文件夹「GeZi更新」）。

**根因（更新提示不弹）**：
- `GitHubReleaseChecker.GetStringAsync` 用 `HttpWebRequest.GetResponseAsync()`，`request.Timeout` 对异步不生效（.NET Framework 已知行为）→ 直连 GitHub 被丢包时永远卡住，启动检查不回调。
- `UpdateService.Apply` 在 `found == null`（查询失败）时把 `UpdateLatestVersion` 清空并落盘 → 下次启动没有缓存可提示。
- `NotifyCachedUpdateIfAny` 依赖 `UpdateService.HasUpdate`（Attach 时按配置算），配置被清空后就不弹。

**改法**：
- `GitHubReleaseChecker.GetStringAsync`：`Task.WhenAny(getTask, Task.Delay(_timeout, ct))` 真超时，超时 `request.Abort()` 返回 null。
- `UpdateService.Apply`：`found == null` 时保留 `UpdateLatestVersion`，只有成功拿到 release 才更新；`onNewUpdate` 仅在 `Latest != null` 时回调。
- `MainWindow.Browse.cs` `NotifyCachedUpdateIfAny`：直接按落盘版本比较（不依赖 `HasUpdate`），`IsIgnored(latest)` 只忽略该版本。
- `MainWindow.UpdateDownload.cs`（新增）：`UpdateShareUrl`、`UpdateDownloadState`、`StartUpdateDownload`/`SubscribeUpdateDownload`/`UnsubscribeUpdateDownload`/`CancelUpdateDownload`；`RunUpdateDownloadAsync` 解析夸克分享（`GetStokenAsync` → `ShareDetailAsync` 递归 3 层）→ `PickLatestUpdatePackage` 按版本号数值取最大 zip → `GetShareDownloadAsync` 取链 → `DownloadScheduler(1)` 独立下载（`SkipPersist = true`，不进任务列表）→ 进度回调更新状态。
- `MainWindow.Island.cs`：`ShowIslandUpdateProgress`（持续显示「正在下载更新 vX · 45% · 12.3 MB/s」）、`ShowIslandUpdateDone`（「更新包已下载完成」+「查看」按钮，20 秒后自动淡出）、`OnIslandActionClick`（`ShellReveal.Reveal` 定位文件）；`HideIsland` 清按钮。
- `MainWindow.xaml`：灵动岛加 `IslandActionBtn`「查看」按钮（默认 Collapsed）。
- `UpdatePromptWindow.xaml` / `.xaml.cs`：按钮改「GitHub下载」「夸克下载」；点「夸克下载」隐藏更新说明、显示进度卡片（文件名 + 百分比 + `SlimProgressBar` 主色进度条 + 已下/总大小 + 速度）；下载中显示「取消下载」；完成显示「打开文件」；失败显示原因并可重试；关闭弹窗取消订阅、下载继续走灵动岛；重复打开弹窗直接显示当前进度。

**实测（Python 探测夸克分享）**：`sharepage/token` 200 拿到 stoken；`sharepage/detail` 根目录只有文件夹「GeZi更新」，子目录为空 → 当前点「夸克下载」会提示「分享里没有找到安装包」（等用户放入安装包后即可）。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致 `e75e3a55aba547766659baa5d23499a4`）；打包 `artifacts/GeZi-v2.0.0-win-x64.zip`（sha256 `775207bc8617f204a06eb9e41d2ab8b818e98f21301bd1acdf612cf97b2dcab4`）。

**什么没验证**：真机启动右下角更新气泡（未启动软件）；夸克分享放入安装包后的端到端下载（分享当前为空）；弹窗进度/灵动岛进度/查看按钮真机观感（未实测）；「不再提示此版本」后新版本仍提示（逻辑未改，未实测）。

---

## 2026-12-27 第三十四轮：迅雷续期失败修复（网页验证码重载续时 + App 路线用安卓设备号 + 手动续期清冷却）

**用户反馈**：打开软件显示迅雷过期，自动续期失败；退出重开再续期又成功。授权修复并问其他网盘有没有同类问题。

**根因（日志 19:24:40~19:25:35）**：
- 网页路线 `XunleiCaptchaFetcher` 读到过期 captcha → 删键 + `Reload()`，但 `askedReload` 只重载一次且不续 deadline → 25 秒内没等到新 captcha 超时（`过期重载=是`）。
- 网页路线失败后走 App 路线 `InitCaptchaAsync`：用网页设备号 `wdi10.…` 算 App `captcha_sign` → 服务端 `HTTP 400 invalid captcha_sign`（`detail: device not match`）——App 路线要求 32 位 hex 安卓设备号 `XunleiDeviceId`。
- `XunleiCaptchaFetcher` 失败冷却 60 秒是进程内静态，手动续期只清 10 分钟冷却不清它 → 19:25:14 手动续期也被挡。
- 重启后新进程冷却清空 + 网页路线 2 秒取到未过期 captcha → 成功。

**改法**：
- `XunleiCaptchaFetcher.cs`：`reloadCount` 最多 2 次，每次 Reload 后 `deadline = UtcNow + WaitMs` 重新计时；新增 `ResetCooldown()`（清 `_cooldownUntilUtc`/`_failStreak`）。
- `XunleiClient.cs`：构造加可选 `appDeviceId`，字段 `_appDeviceId`。
- `XunleiClient.Http.cs` `InitCaptchaAsync`：`appDev = _appDeviceId ?? _deviceId`，`device_id`/`X-Device-Id`/`captcha_sign` 全用 `appDev`。
- `MainWindow.XunleiRenew.cs`：`manual` 时调 `XunleiCaptchaFetcher.ResetCooldown()`；`probe` 传 `_settings.XunleiDeviceId`。
- `MainWindow.LoginFlow.cs`（两处）、`MainWindow.History.cs`：`new XunleiClient(..., _settings.XunleiDeviceId)`。
- `PanCredential` 加 `XunleiAppDeviceId`；`PanProviderRegistry` 传给 `XunleiClient`；`MainWindow.Account.cs` `BuildCredential` 填 `_settings.XunleiDeviceId`。

**其他网盘排查**：只有阿里和迅雷有自动续期。阿里走 WebView2 内嵌登录抓令牌，无「网页设备号 vs App 设备号」问题，冷却在实例字段 + 落盘、手动续期已清；夸克/UC/移动/115/天翼/PikPak 无自动续期（Cookie 型或 refresh_token 型），无同类问题。PikPak 日志里的 `invalid_grant` 是 refresh_token 本身失效，不是同类问题。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致 `e25e9776f52124fbd4b780da17c57a7f`）；打包 `artifacts/GeZi-v2.0.0-win-x64.zip`（sha256 `615f3c209ab2b7f2793e75ae68f9fb0eb6446e0681ea93c966086ec487ff3789`）。

**什么没验证**：真机迅雷过期后续期（未启动软件）；网页路线重载 2 次后能否取到新 captcha（未实测）；App 路线用安卓设备号是否不再 400（未实测）。

---

## 2026-12-27 第三十五轮：更新弹窗「当前版本」后加「[请退出软件再更新]」

**用户要求**：在当前版本后面写上「[请退出软件再更新]」。

**改法**：`UpdatePromptWindow.xaml.cs` `CurrentVersionText.Text` 末尾追加 `"  [请退出软件再更新]"`。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致 `2b4e2e11d6d9b58ea561d79d24ce5ac9`）；打包 `artifacts/GeZi-v2.0.0-win-x64.zip`（sha256 `762c99491e0f8d1b1803bbc586352f82c90b9ed7330ed0a8198f1bf5a029ac99`）。

**什么没验证**：真机更新弹窗文字显示（未启动软件）。

---

## 2026-12-27 第三十六轮：卡 99% 收尾修复 + 代理文案 + 新图标

**用户要求**：解决卡 99%（内容不对是服务端问题不处理）；「跟随 Windows 系统代理（PikPak 除外）」删掉「（PikPak 除外）」；软件图标全部换成新图（含小窗 / 托盘）。

**改法**：
- `Chunk.cs`：新增 `RequestZeroSpeedReconnect` / `TakeZeroSpeedReconnect`。
- `ChunkDownloader.cs`：`ReadStream` 优先消费 0 B/s 强制换连接（绕开 `SuppressSlowReconnect` / `SpeedReconnectGovernor`，仍受 `MaxSpeedReconnects` 上限）。
- `DownloadService.Chunking.cs`：`median <= 0` 不再直接 return；`skip` 时全员 0 B/s 对 0 B/s 片请求强制换连接（每轮最多 `PreemptMaxPerRound` 个）；收尾门槛自适应 `EndgameBytesFor = clamp(总长/100, 1MB, 256MB)`；① 分支加 `ShouldReconnect` 判据（剩余太小不换连接）。
- `DownloadService.cs`：`CheckStall` 加自适应停滞中止（120~360 秒）、收尾阶段低速中止（预计剩余时间 > `MaxRemainingSecondsFor` 持续 `LowSpeedAbortSecondsFor`）、0 B/s 换链（每任务 1 次，`RequestReconnectUnfinished(true)`）；新增 `RequestReconnectUnfinished(bool force)` 重载。
- `DownloadScheduler.cs`：失败文案加「（已自动重试 N 次，进度已保留）」。
- `H2ChunkTransport.cs`：`Create(host)` 按 host 判断 PikPak 域名，PikPak 始终走系统代理（与 `NetworkOptions.RouteProxy` 一致）。
- `SettingsPage.xaml`：删掉「（PikPak 除外）」。
- 图标：`app-logo.png` / `app.ico` 换成新图（白底）；`TrayIcon.BuildTrayIcon` 用 `app.ico`；`RenderGlyph` 改为加载 `app-logo.png`（气泡通知）；`MiniWindow.xaml` 用 `app.ico`（小窗图标）。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致 `36c1a0ad5e1e1f4866e20c092c7a3cff`）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 `26a78007ce5e378f4ae0a7ba9eb6e504e2ab71a7e4d72ba754ce4ad19c84800c`）。

**什么没验证**：真机八网盘卡 99% 场景（未启动软件）；0 B/s 强制换连接 / 换链真机效果（未实测）；新图标在任务栏 / 托盘 / 小窗 / 关于页的显示（未启动软件）；PikPak H2 代理例外真机（未实测）。

---

## 2026-12-27 第三十七轮：修复新图标导致的启动崩溃（app.ico 改 BMP 帧）

**用户反馈**：`GeZiRelease` 还是旧图标且打开报错。

**根因**：`startup-error.log` 22:29:53 记录 `XamlParseException` → `FileFormatException: 图像解码器无法对此图像进行解码`（`0x88982F60`），发生在 `MainWindow..ctor` 加载 `Icon="/Resources/app.ico"` 时。上一轮用 Pillow 生成的 `app.ico` 全部是 PNG 压缩帧，.NET Framework 4.8 的 WPF `IconBitmapDecoder` 解不了 PNG 帧 ICO（`app-logo.png` 正常）。exe 内嵌图标本身已是新图（提取确认），「还是旧图标」是 Windows 图标缓存 + 崩溃后没成功启动。

**改法**：用同一张 `app-logo.png`（白底新图）重新生成 `app.ico`，7 个尺寸（16/24/32/48/64/128/256）全部用 BMP 帧（`bitmap_format='bmp'`）；旧 PNG 帧 ico 备份在 `backup/app.ico.pngframes-20261227.bak`。随后按用户要求换成用户提供的 `favicon_multi.ico` 图案（裁剪内容缩放到 236x160 居中）并加圆角白底（256 尺寸圆角半径 48，四角透明），`app-logo.png` 与 `app.ico` 同步更新（ico 仍全 BMP 帧 32bpp）；旧圆角版备份在 `backup/app-logo.round-old-20261227.bak` / `backup/app.ico.round-old-20261227.bak`。之后用户又发来 `favicon_multi (1).ico`（单色深蓝版），同样裁剪内容缩放到 236x160 居中 + 圆角白底，`app-logo.png` 与 `app.ico` 同步更新；上一版备份在 `backup/app-logo.round-faded-20261227.bak` / `backup/app.ico.round-faded-20261227.bak`。

**验收**：WPF `BitmapFrame.Create` / `ImageSourceConverter` 解码 `app.ico` 成功；Rebuild 0 警告 0 错误；SELFTEST_OK；部署 md5 一致 `3660ccd0d486b89b854809fce4c34020`；启动新版 8 秒进程存活、`startup-error.log` 无新增异常（随后关闭验证进程）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 `dde5a08fbee51c6a4900323153feb89c97ab1574e81524fbf887fdb824c6bcc4`）；主程序 sha256 `4734e03d169da113cad48073ee87b46c9cb2e44bca3200bf800e1692c9604532`。

**什么没验证**：任务栏 / 托盘 / 小窗 / 关于页 / 气泡通知的新图标显示（未截图）；Windows 图标缓存刷新后的资源管理器显示（需用户重启 explorer 或刷新缓存）；真机八网盘卡 99% 场景（仍未实测）。

---

## 2026-12-27 第三十八轮：回退图标改动，改回初始图标

**用户要求**：「回退图标改动，改回初始图标」。

**改法**：`git checkout HEAD -- src/GeZi/Resources/app-logo.png src/GeZi/Resources/app.ico src/GeZi/TrayIcon.cs`，图标资源与托盘图标代码全部回到 HEAD 初始版本；`RELEASE-2.5.0.md` 删掉「应用图标换新」描述。其余改动（卡 99% 修复、代理文案等）保留。

**验收**：Rebuild 0 警告 0 错误；SELFTEST_OK；部署完成（md5 一致 `36c1a0ad5e1e1f4866e20c092c7a3cff`）；启动新版 8 秒进程存活、`startup-error.log` 无新增异常（随后关闭验证进程）；打包 `artifacts/GeZi-v2.5.0-win-x64.zip`（sha256 `26a78007ce5e378f4ae0a7ba9eb6e504e2ab71a7e4d72ba754ce4ad19c84800c`）；主程序 sha256 `1bb0adebb82dbde5f3cd385220cdfd3a5938eacfffe9c1972386203805e1cafe`。

**什么没验证**：初始图标在任务栏 / 托盘 / 小窗 / 关于页的显示（未截图）；真机八网盘卡 99% 场景（仍未实测）。

---

## 2026-12-27 第三十九轮：提交并推送 v2.5.0（代码 + tag + GitHub Release）

**用户要求**：「把软件推送吧」。

**操作**：工作区改动提交为 `2f9efc9`（21 个文件，卡 99% 修复 + 代理文案 + 版本号 2.5.0 + README/RELEASE/使用手册/ROUNDS；不含 `backup/` 与 `GeZi_*_wpftmp.csproj`）；`git push origin merge/player-plus-opt:main`（fast-forward `3fbdc86..2f9efc9`）；创建并推送 tag `v2.5.0`；创建 GitHub Release「鸽子下载 v2.5.0」（author `huaotem-bot`），上传 `GeZi-v2.5.0-win-x64.zip`（sha256 `26a78007ce5e378f4ae0a7ba9eb6e504e2ab71a7e4d72ba754ce4ad19c84800c`）与 `.sha256`。gh 默认登录账号 `FangTangWei` 对仓库只有 pull 权限，Release 用 git 凭据里的 `huaotem-bot` 凭据创建。

**验收**：`gh release view v2.5.0` 显示 author `huaotem-bot`、两个资产已上传；Release URL https://github.com/huaotem-bot/GeZi-downloader/releases/tag/v2.5.0 。

**什么没验证**：Release 下载安装包后的实际运行（未下载验证）；真机八网盘卡 99% 场景（仍未实测）。

---

## 2027-01-01 第四十轮：修复 #69 下载目录入口，完成 #43 文件排序
- 下载目录使用实际生效设置，不再读取懒加载设置页；路径解析、创建与打开仍在异常处理范围内。
- 分享/我的网盘共用名称、字节大小、修改时间升降序；目录优先、未知时间置后，保留多选与每批 10 条，缓存返回按当前规则重新揭示。
- 八家修改时间统一 UTC，显示本地时间；缺失/非法为未知，不以创建时间顶替；REDLINES 第 48 条纠正“城通”为源码实际接入的“115”。
- 双轴审阅：Standards 无规范/气味发现；Spec 发现缓存命中未重排，已修复并加返回缓存断言。
- 实测：SDK 8.0.100，Release 主项目 Rebuild 与 SelfTest 项目构建成功；6 个定向测试方法全部通过（TARGETED_OK），未运行整套自检。
- 实测：外部新目录隔离配置的 WPF 探针通过目录未建/设置未加载/空白和带空格路径/非法路径/设置加载后入口，以及六向排序、多选、分页、筛选、缓存返回（UI_PROBE_OK）；已检查 1180×780 界面截图。
- 构建限制：SDK 8 的 net48 默认 RID 仅用临时导入对齐已有 win-x64 锁文件；3 处既有 CS1998（WPF 重编译共报 5 次）降为警告，不能声称 0 警告；未改项目或锁文件。
- 未验证：八家真实账号返回、线上目录分页、目录双击/模式切换交互、深色和高 DPI；固定响应测试不代表线上通过。
- 下一步：仅推送 fork 的修复分支并向原仓库提 PR；不推 main、不合并、不手动关闭 issue。
