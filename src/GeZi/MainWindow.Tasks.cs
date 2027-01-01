// GeZi —— 多网盘下载器 (Multi-cloud downloader)

// MainWindow partial（2026-10-24）

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;   // ToggleButton（续传列表的真复选框）
using System.Windows.Data;                  // Binding（同上）
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;   // RenderTargetBitmap（主题切换的双快照）
using System.Windows.Threading;
using GeZi.Core.Api;
using GeZi.DownloadEngine;
using GeZi.Core.Models;
using GeZi.Core.Support;
using GeZi.Services;
using System.Text.RegularExpressions;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;
using SelectionMode = System.Windows.Controls.SelectionMode;
using MessageBox = System.Windows.MessageBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Run = System.Windows.Documents.Run;
using TextTrimming = System.Windows.TextTrimming;
using DiagClock = System.Diagnostics.Stopwatch;
using GeZi.Providers;
using GeZi.Providers.Quark;
using GeZi.Providers.Uc;
using GeZi.Providers.Aliyun;
using GeZi.Providers.Xunlei;
using GeZi.Providers.Shared;
using GeZi.Providers.Qr;
using ShapePath = System.Windows.Shapes.Path;   // 避免与 System.IO.Path 撞名

namespace GeZi
{
    public partial class MainWindow : Window
    {

        /// <summary>把所有在跑的任务**汇总成一行**写进日志。</summary>
        private void LogAggregateProgress()
        {
            try
            {
                // 仍计入会出现「删完日志仍报下载中」。
                var active = _tasks.Where(t => t.State == JobState.Downloading
                                            || t.State == JobState.Queued
                                            || t.State == JobState.Paused).ToList();
                if (active.Count == 0)
                {
                    _lastProgressLog = null;   // 这一批结束了，下次重新开始
                    return;
                }

                // 🚨2026-11-07：总速度用平滑；Phase 非空不计。
                // 2026-12-26：暂停/排队任务残留的 DisplaySpeed 不能计入总速度。
                double speed = active.Where(t => t.State == JobState.Downloading && string.IsNullOrEmpty(t.Phase))
                                     .Sum(t => t.DisplaySpeed);
                long done = active.Sum(t => t.Done);
                long total = active.Sum(t => t.Total);
                int running = active.Count(t => t.State == JobState.Downloading);

                // 🚨2026-11-08：总进度向下截断。
                string pct = total > 0
                    ? (Math.Floor(done * 1000.0 / total) / 10.0).ToString("F1") + "%"
                    : "—";
                // 分链速度按链求和。
                double[] linkSum = null;
                foreach (var t in active)
                {
                    double[] ls = t.LinkSpeeds;
                    if (ls == null) continue;
                    if (linkSum == null) linkSum = new double[ls.Length];
                    int n = Math.Min(ls.Length, linkSum.Length);
                    for (int i = 0; i < n; i++) linkSum[i] += ls[i];
                }

                string linkText = "";
                if (linkSum != null)
                {
                    var parts = new List<string>(linkSum.Length);
                    for (int i = 0; i < linkSum.Length; i++)
                    {
                        // 主链（索引0）恒列；备用链无流量不占版面。
                        if (i > 0 && linkSum[i] <= 0) continue;
                        parts.Add("链" + (i + 1) + " " + Util.FormatSize((long)linkSum[i]) + "/s");
                    }
                    if (parts.Count > 1) linkText = string.Join(" / ", parts) + "，";
                }

                string line = string.Format("下载中：{0} 个任务（{1} 个在跑），{4}总速度 {2}/s，总进度 {3}",
                    active.Count, running,
                    Util.FormatSize((long)speed), pct, linkText);

                if (line == _lastProgressLog) return;   // 没变化就不重复打
                _lastProgressLog = line;
                // 每秒进度属噪音，算专业级。
                LogDetail(line);
            }
            catch
            {
                // 仅拼一行写 Detail；失败不影响下载，下次刷新重生成。
            }
        }

        /// <summary>文件列表筛选框变化：只按名称包含关键字过滤，不改动底层集合。</summary>
        internal void OnFileFilterChanged(object sender, TextChangedEventArgs e)
        {
            _fileFilter = (_downloadPage.FileFilterBox.Text ?? "").Trim();
            try { _filesView?.Refresh(); } catch { /* 筛选词已写入 _fileFilter，Refresh 只负责立即重排视图；失败时下一次集合变化或再次输入会按同一谓词重筛。 */ }
        }

        /// <summary>2026-12-26（用户：「搜索按钮刚开始只是一个搜索的图标，点击搜索的时候才会把后面的输入框也显示」「打开之后没有动画特别丑」）：
        /// 点击放大镜宽度动画展开输入框并聚焦；失焦且为空时动画收回图标。</summary>
        internal void OnFileFilterHostClick(object sender, MouseButtonEventArgs e)
        {
            try
            {
                if (_downloadPage.FileFilterHost == null) return;
                // 2026-12-26 第二十轮（用户：「搜索框展开的时候再点击搜索图标会导致动画重复播放逻辑不对」）：
                // 已展开时再点图标只聚焦输入框，不重播展开动画。
                if (_downloadPage.FileFilterBox.Visibility == Visibility.Visible)
                {
                    _downloadPage.FileFilterBox.Focus();
                    e.Handled = true;
                    return;
                }
                _downloadPage.FileFilterBox.Visibility = Visibility.Visible;
                var anim = new DoubleAnimation(32, 190, TimeSpan.FromMilliseconds(160))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                };
                _downloadPage.FileFilterHost.BeginAnimation(FrameworkElement.WidthProperty, anim);
                _downloadPage.FileFilterBox.Focus();
                e.Handled = true;
            }
            catch
            {
                // 展开失败保持原样
            }
        }

        internal void OnFileFilterLostFocus(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_downloadPage.FileFilterHost == null) return;
                if (!string.IsNullOrEmpty(_downloadPage.FileFilterBox.Text)) return;
                var anim = new DoubleAnimation(_downloadPage.FileFilterHost.ActualWidth, 32, TimeSpan.FromMilliseconds(140))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                };
                anim.Completed += (s, a) =>
                {
                    try
                    {
                        _downloadPage.FileFilterHost.BeginAnimation(FrameworkElement.WidthProperty, null);
                        _downloadPage.FileFilterHost.Width = 32;
                        _downloadPage.FileFilterBox.Visibility = Visibility.Collapsed;
                    }
                    catch
                    {
                        // 收回失败保持原样
                    }
                };
                _downloadPage.FileFilterHost.BeginAnimation(FrameworkElement.WidthProperty, anim);
            }
            catch
            {
                // 收回失败保持原样
            }
        }

        /// <summary>把网盘返回的条目映射成列表项（排序统一由 FileSortComparer 处理）。</summary>
        private static List<ShareFileItem> MapDirEntries(IList<QuarkFileEntry> items)
        {
            return items
                .Select(it => new ShareFileItem
                {
                    Fid = it.Fid, Name = it.Name, Size = it.Size,
                    IsDir = it.IsDir, Token = it.Token,
                    ModifiedAtUtc = it.ModifiedAtUtc,
                })
                .ToList();
        }

        // ---- 文件列表排序（#43）：两模式八家共用同一列表，目录恒在前 ----

        private enum FileSortKey { Name, Size, Modified }

        private FileSortKey _fileSortKey = FileSortKey.Name;
        private bool _fileSortAscending = true;
        private FileSortComparer _fileSortComparer;

        /// <summary>展示排序器：默认视图（CustomSort）与 _curDir.Items 共用，保证展示顺序与揭示顺序一致。</summary>
        private sealed class FileSortComparer : IComparer<ShareFileItem>, System.Collections.IComparer
        {
            public FileSortKey Key;
            public bool Ascending;

            int System.Collections.IComparer.Compare(object x, object y)
            {
                return Compare(x as ShareFileItem, y as ShareFileItem);
            }

            public int Compare(ShareFileItem a, ShareFileItem b)
            {
                if (ReferenceEquals(a, b)) return 0;
                if (a == null) return 1;
                if (b == null) return -1;

                // 目录恒在前，不随升降翻转。
                int d = (a.IsDir ? 0 : 1).CompareTo(b.IsDir ? 0 : 1);
                if (d != 0) return d;

                if (Key == FileSortKey.Modified)
                {
                    var am = a.ModifiedAtUtc;
                    var bm = b.ModifiedAtUtc;
                    // 修改时间未知（null）两种方向都排末尾，不以创建时间顶替。
                    if (am == null || bm == null)
                    {
                        if (am != null) return -1;
                        if (bm != null) return 1;
                    }
                    else
                    {
                        int c = am.Value.CompareTo(bm.Value);
                        if (!Ascending) c = -c;
                        if (c != 0) return c;
                    }
                }
                else
                {
                    int c = Key == FileSortKey.Size
                        ? a.Size.CompareTo(b.Size)   // 原始字节数，不按格式化文案
                        : StringComparer.CurrentCultureIgnoreCase.Compare(a.Name ?? "", b.Name ?? "");
                    if (!Ascending) c = -c;
                    if (c != 0) return c;
                }

                // 同值：名称升序，再按 Fid 兜底，保证次序确定。
                int n = StringComparer.CurrentCultureIgnoreCase.Compare(a.Name ?? "", b.Name ?? "");
                if (n != 0) return n;
                return StringComparer.Ordinal.Compare(a.Fid ?? "", b.Fid ?? "");
            }
        }

        internal void OnSortByName(object sender, RoutedEventArgs e) { SetFileSort(FileSortKey.Name); }
        internal void OnSortBySize(object sender, RoutedEventArgs e) { SetFileSort(FileSortKey.Size); }
        internal void OnSortByModified(object sender, RoutedEventArgs e) { SetFileSort(FileSortKey.Modified); }

        /// <summary>点当前键翻转升降；点其他键：名称默认升序，大小/修改时间默认降序。</summary>
        private void SetFileSort(FileSortKey key)
        {
            if (_fileSortKey == key)
                _fileSortAscending = !_fileSortAscending;
            else
            {
                _fileSortKey = key;
                _fileSortAscending = key == FileSortKey.Name;
            }
            ApplyFileSort();
            UpdateSortButtons();
        }

        /// <summary>按当前排序键/方向重排：默认视图用同一比较器；_curDir.Items 同步排好，_files 用增删差集同步到排序后的前缀并保留已选对象。</summary>
        private void ApplyFileSort()
        {
            var cmp = _fileSortComparer;
            if (cmp == null) return;
            cmp.Key = _fileSortKey;
            cmp.Ascending = _fileSortAscending;

            var list = _downloadPage.FileList;
            var selected = new List<ShareFileItem>();
            if (list != null)
            {
                foreach (object o in list.SelectedItems)
                {
                    var f = o as ShareFileItem;
                    if (f != null) selected.Add(f);
                }
            }

            if (_curDir != null)
            {
                SortDirItems(_curDir.Items);
                // 已选对象必须仍在已展示前缀里，必要时只扩展到其位置；默认仍按原 RevealCount。
                int target = ExtendTargetForSelected(Math.Min(_curDir.RevealCount, _curDir.Items.Count));
                var fresh = TrimFilesToPrefix(target);
                var freshDirs = new List<ShareFileItem>();
                foreach (var it in fresh)
                {
                    _files.Add(it);
                    if (it.IsDir) freshDirs.Add(it);
                }
                _curDir.RevealCount = target;
                QueueDirSizeScan(freshDirs);
            }

            // 比较器字段已变：刷新默认视图（会触发 Reset），随后按对象恢复选中态。
            try { if (_filesView != null) _filesView.Refresh(); } catch { /* 视图下次集合变化会按同一比较器重排 */ }

            if (list != null)
            {
                foreach (var f in selected)
                {
                    if (_files.Contains(f) && !list.SelectedItems.Contains(f))
                    {
                        try { list.SelectedItems.Add(f); } catch { /* 单项恢复失败不影响其余已选对象 */ }
                    }
                }
            }
        }

        /// <summary>_curDir.Items 与默认视图共用同一比较器。</summary>
        private void SortDirItems(List<ShareFileItem> items)
        {
            if (_fileSortComparer != null && items != null) items.Sort(_fileSortComparer);
        }

        /// <summary>从 _files 移除不在 _curDir.Items 前 target 条里的项（增删差集，不清空）；返回前 target 条里尚未加入的条目（按当前排序）。</summary>
        private List<ShareFileItem> TrimFilesToPrefix(int target)
        {
            var items = _curDir.Items;
            if (target > items.Count) target = items.Count;
            if (target < 0) target = 0;

            var want = new HashSet<ShareFileItem>();
            for (int i = 0; i < target; i++) want.Add(items[i]);
            for (int i = _files.Count - 1; i >= 0; i--)
                if (!want.Contains(_files[i])) _files.RemoveAt(i);

            var have = new HashSet<ShareFileItem>(_files);
            var fresh = new List<ShareFileItem>();
            for (int i = 0; i < target; i++)
            {
                var it = items[i];
                if (!have.Contains(it)) fresh.Add(it);
            }
            return fresh;
        }

        /// <summary>已选对象必须留在已展示前缀里，必要时扩展到最末一个已选对象的位置。</summary>
        private int ExtendTargetForSelected(int target)
        {
            var list = _downloadPage.FileList;
            if (list == null || _curDir == null || list.SelectedItems.Count == 0) return target;
            var items = _curDir.Items;
            foreach (object o in list.SelectedItems)
            {
                var f = o as ShareFileItem;
                if (f == null) continue;
                int idx = items.IndexOf(f);
                if (idx >= target) target = idx + 1;
            }
            return Math.Min(target, items.Count);
        }

        /// <summary>同步排序按钮的指示箭头：仅当前键显示，降序翻转朝下。</summary>
        private void UpdateSortButtons()
        {
            try
            {
                SetSortIndicator(_downloadPage.SortByNameArrow, _fileSortKey == FileSortKey.Name, _fileSortAscending);
                SetSortIndicator(_downloadPage.SortBySizeArrow, _fileSortKey == FileSortKey.Size, _fileSortAscending);
                SetSortIndicator(_downloadPage.SortByModifiedArrow, _fileSortKey == FileSortKey.Modified, _fileSortAscending);
            }
            catch
            {
                // 指示器只是视觉反馈，失败不影响排序本身。
            }
        }

        private static void SetSortIndicator(ShapePath arrow, bool active, bool ascending)
        {
            if (arrow == null) return;
            arrow.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            arrow.RenderTransform = active && !ascending
                ? new RotateTransform(180)
                : Transform.Identity;
        }

        /// <summary>UiHost 用的确定性自检：排序按钮真实路由 + 视图顺序 + 已选保留 + 分页续载；失败抛异常。</summary>
        internal void FileSortingSelfTest()
        {
            var prevCurDir = _curDir;
            var prevFiles = _files.ToList();
            var prevKey = _fileSortKey;
            var prevAsc = _fileSortAscending;
            var prevFilter = _fileFilter;
            var list = _downloadPage.FileList;
            try
            {
                _fileFilter = "";
                try { _downloadPage.FileFilterBox.Text = ""; } catch { }
                _fileSortKey = FileSortKey.Name;
                _fileSortAscending = true;
                _curDir = null;
                list.SelectedItems.Clear();
                _files.Clear();
                ApplyFileSort();   // 同步比较器为名称升序

                var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                var t2 = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
                var t3 = new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc);

                var dirB = SelfTestItem("d-b", "DirB", true, 0, t2);
                var dirA = SelfTestItem("d-a", "DirA", true, 0, null);
                var fB = SelfTestItem("f-b", "b.txt", false, 300, t3);
                var fA = SelfTestItem("f-a", "a.txt", false, 300, null);
                var fC = SelfTestItem("f-c", "c.bin", false, 100, t1);

                // 13 条 > DirRevealSize(10)：先露 10 条，验证排序不默认全量揭示。
                var all = new List<ShareFileItem> { dirB, dirA, fB, fA, fC };
                for (int i = 0; i < 8; i++)
                    all.Add(SelfTestItem("x-" + i, "x" + i + ".dat", false, 50 + i, null));

                _curDir = new DirCacheEntry { Items = all, NextPage = 2, HasMore = false, RevealCount = 0 };
                SortDirItems(_curDir.Items);
                RevealNextBatch();
                UpdateSortButtons();

                SelfTestExpect(_files.Count == DirRevealSize && _curDir.RevealCount == DirRevealSize,
                    "初始只应露出 " + DirRevealSize + " 条");
                SelfTestOrder("默认名称升序",
                    "DirA", "DirB", "a.txt", "b.txt", "c.bin", "x0.dat", "x1.dat", "x2.dat", "x3.dat", "x4.dat");

                // 点「大小」：切到大小降序（真实按钮 Click 经 DownloadPage.Host 路由）。
                ClickSortButton(_downloadPage.SortBySizeBtn);
                SelfTestExpect(_fileSortKey == FileSortKey.Size && !_fileSortAscending, "点大小应切到大小降序");
                SelfTestOrder("大小降序",
                    "DirA", "DirB", "a.txt", "b.txt", "c.bin", "x7.dat", "x6.dat", "x5.dat", "x4.dat", "x3.dat");
                SelfTestExpect(_files.Count == DirRevealSize, "排序不应默认全量揭示");

                // 选中小文件与大文件：再点「大小」翻升序，已选对象必须仍在视图与选中态里。
                list.SelectedItems.Add(dirB);
                list.SelectedItems.Add(fA);
                ClickSortButton(_downloadPage.SortBySizeBtn);
                SelfTestExpect(_fileSortKey == FileSortKey.Size && _fileSortAscending, "再点大小应翻成升序");
                SelfTestExpect(list.SelectedItems.Contains(dirB) && list.SelectedItems.Contains(fA),
                    "排序后已选对象应保留选中");
                SelfTestOrder("大小升序（含已选扩展）",
                    "DirA", "DirB", "x0.dat", "x1.dat", "x2.dat", "x3.dat", "x4.dat", "x5.dat", "x6.dat", "x7.dat", "c.bin", "a.txt");
                SelfTestExpect(_files.Count == 12 && _curDir.RevealCount == 12,
                    "为容纳已选对象只应扩展到第 12 条");

                // 点「修改时间」：切到修改时间降序；未知修改时间（null）两种方向都排末尾。
                ClickSortButton(_downloadPage.SortByModifiedBtn);
                SelfTestExpect(_fileSortKey == FileSortKey.Modified && !_fileSortAscending, "点修改时间应切到降序");
                SelfTestOrder("修改时间降序（未知在末尾）",
                    "DirB", "DirA", "b.txt", "c.bin", "a.txt", "x0.dat", "x1.dat", "x2.dat", "x3.dat", "x4.dat", "x5.dat", "x6.dat");
                SelfTestExpect(list.SelectedItems.Contains(dirB) && list.SelectedItems.Contains(fA),
                    "修改时间排序后已选对象应保留选中");

                ClickSortButton(_downloadPage.SortByModifiedBtn);
                SelfTestExpect(_fileSortKey == FileSortKey.Modified && _fileSortAscending, "再点修改时间应翻成升序");
                SelfTestOrder("修改时间升序（未知仍在末尾）",
                    "DirB", "DirA", "c.bin", "b.txt", "a.txt", "x0.dat", "x1.dat", "x2.dat", "x3.dat", "x4.dat", "x5.dat", "x6.dat");

                // 点「名称」：切回名称升序。
                ClickSortButton(_downloadPage.SortByNameBtn);
                SelfTestExpect(_fileSortKey == FileSortKey.Name && _fileSortAscending, "点名称应切到名称升序");
                SelfTestOrder("名称升序",
                    "DirA", "DirB", "a.txt", "b.txt", "c.bin", "x0.dat", "x1.dat", "x2.dat", "x3.dat", "x4.dat", "x5.dat", "x6.dat");
                ClickSortButton(_downloadPage.SortByNameBtn);
                SelfTestOrder("名称降序（目录仍优先）",
                    "DirB", "DirA", "x7.dat", "x6.dat", "x5.dat", "x4.dat", "x3.dat", "x2.dat", "x1.dat", "x0.dat", "c.bin", "b.txt", "a.txt");
                SelfTestExpect(list.SelectedItems.Contains(fA), "名称降序后仍须保留末尾已选对象");
                ClickSortButton(_downloadPage.SortByNameBtn);

                // 筛选共存：只筛名称，仍按当前排序显示。
                _downloadPage.FileFilterBox.Text = "b";
                SelfTestOrder("筛选 b", "DirB", "b.txt", "c.bin");
                _downloadPage.FileFilterBox.Text = "";

                // 分页合并：新到一页后整体重排，按差集续露下一批。
                _curDir = new DirCacheEntry { Items = all.Take(DirRevealSize).ToList(), NextPage = 2, HasMore = false, RevealCount = 0 };
                list.SelectedItems.Clear();
                _files.Clear();
                SortDirItems(_curDir.Items);
                RevealNextBatch();
                SelfTestExpect(_files.Count == DirRevealSize, "合并前应只露 " + DirRevealSize + " 条");
                _curDir.Items.Add(SelfTestItem("z-0", "0first.bin", false, 1, t3));
                SortDirItems(_curDir.Items);
                RevealNextBatch();
                SelfTestExpect(_curDir.Items.Count == DirRevealSize + 1 && _files.Count == DirRevealSize + 1,
                    "新页合并后应续露新增条目");
                SelfTestOrder("合并后整体排序",
                    "DirA", "DirB", "0first.bin", "a.txt", "b.txt", "c.bin", "x0.dat", "x1.dat", "x2.dat", "x3.dat", "x4.dat");

                // 在其他目录切换排序后返回旧缓存，首批也必须按新规则选出。
                var cached = new DirCacheEntry { Items = new List<ShareFileItem>(all), HasMore = false };
                _curDir = null;
                _files.Clear();
                ClickSortButton(_downloadPage.SortBySizeBtn);
                ApplyDirView(cached);
                SelfTestExpect(_files.Count == DirRevealSize, "缓存恢复仍应只揭示首批");
                SelfTestOrder("返回缓存按当前大小降序揭示",
                    "DirA", "DirB", "a.txt", "b.txt", "c.bin", "x7.dat", "x6.dat", "x5.dat", "x4.dat", "x3.dat");
            }
            finally
            {
                try { list.SelectedItems.Clear(); } catch { }
                _curDir = prevCurDir;
                _fileSortKey = prevKey;
                _fileSortAscending = prevAsc;
                _fileFilter = prevFilter;
                try { _downloadPage.FileFilterBox.Text = prevFilter ?? ""; } catch { }
                _files.Clear();
                foreach (var f in prevFiles) _files.Add(f);
                try { ApplyFileSort(); } catch { }
                UpdateSortButtons();
            }
        }

        private static ShareFileItem SelfTestItem(string fid, string name, bool isDir, long size, DateTime? modifiedAtUtc)
        {
            return new ShareFileItem
            {
                Fid = fid, Name = name, IsDir = isDir, Size = size, ModifiedAtUtc = modifiedAtUtc,
                DirSize = isDir ? (long?)0 : null,
            };
        }

        private static void SelfTestExpect(bool cond, string msg)
        {
            if (!cond) throw new InvalidOperationException("文件排序自检失败: " + msg);
        }

        private static void ClickSortButton(Button btn)
        {
            if (btn == null) throw new InvalidOperationException("文件排序自检失败: 排序按钮不存在");
            btn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, btn));
        }

        private void SelfTestOrder(string label, params string[] expectedNames)
        {
            var view = _filesView.Cast<ShareFileItem>().ToList();
            var actual = view.Select(f => f.Name).ToArray();
            if (actual.Length != expectedNames.Length || !actual.SequenceEqual(expectedNames))
                throw new InvalidOperationException("文件排序自检失败[" + label + "]: 期望 "
                    + string.Join(",", expectedNames) + " 实际 " + string.Join(",", actual));
        }

        /// <summary>「顺次取链 + 顺次下载」的批次上下文。</summary>
        private sealed class ChainRun
        {
            private int _chunksLeft;     // 还没启动的块数
            private int _chunksActive;   // 已启动但还没跑完的块数
            private readonly object _sync = new object();

            public readonly List<DownloadJob> AllJobs = new List<DownloadJob>();
            public readonly int TotalFiles;

            public ChainRun(int totalChunks, int totalFiles)
            {
                _chunksLeft = totalChunks;
                TotalFiles = totalFiles;
            }

            /// <summary>某一块已经启动（开始下载）。</summary>
            public void ChunkStarted()
            {
                lock (_sync)
                {
                    if (_chunksLeft > 0) _chunksLeft--;
                    _chunksActive++;
                }
            }

            /// <summary>这一块没有可取的文件（跳过），只减少待启动计数。</summary>
            public void SkipChunk()
            {
                lock (_sync) { if (_chunksLeft > 0) _chunksLeft--; }
            }

            /// <summary>返回 true 表示所有块都已彻底结束。</summary>
            public bool NotifyChunkDone()
            {
                lock (_sync)
                {
                    if (_chunksActive > 0) _chunksActive--;
                    return _chunksLeft == 0 && _chunksActive == 0;
                }
            }

            /// <summary>取链提前结束（取消/异常）时把没启动的块作废；返回 true 表示可以立刻收尾。</summary>
            public bool AbortRemaining()
            {
                lock (_sync)
                {
                    _chunksLeft = 0;
                    return _chunksActive == 0;
                }
            }
        }

        /// <summary>取某个目录所在盘的可用空间（字节）。</summary>
        private static long FreeSpaceOn(string dir)
        {
            try
            {
                string root = System.IO.Path.GetPathRoot(dir);
                if (string.IsNullOrEmpty(root)) return 0;
                var drive = new System.IO.DriveInfo(root);
                return drive.IsReady ? drive.AvailableFreeSpace : 0;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>下载前检查目标磁盘剩余空间（2026-11-22）。</summary>
        private bool EnsureDiskSpaceForJobs(List<DownloadJob> jobs)
        {
            try
            {
                if (jobs == null || jobs.Count == 0) return true;

                // 大小由 PendingInfo 记入，此处直读。
                long needed = 0;
                foreach (DownloadJob j in jobs)
                {
                    if (j == null || j.Pending == null) continue;
                    if (j.Pending.Size <= 0) continue;
                    // 🚨2026-12-03（T02）：文件已预分配。
                    long done = 0;
                    TaskItem row = _tasks.FirstOrDefault(t => t != null && t.Job == j);
                    if (row != null && row.Done > 0) done = row.Done;
                    long remain = j.Pending.Size - done;
                    if (remain > 0) needed += remain;
                }
                if (needed <= 0) return true;   // 大小未知 → 不拦

                string dir = null;
                foreach (DownloadJob j in jobs)
                {
                    if (j == null || string.IsNullOrEmpty(j.Dest)) continue;
                    dir = System.IO.Path.GetDirectoryName(j.Dest);
                    if (!string.IsNullOrEmpty(dir)) break;
                }
                if (string.IsNullOrEmpty(dir)) return true;

                // 2026-11-22：恒共写，1 倍空间。
                const bool sequential = false;
                long required = DownloadSizing.RequiredDiskBytes(needed, sequential);

                long free = FreeSpaceOn(dir);
                if (free <= 0) return true;     // 查不到（UNC / 未就绪）→ 不拦
                if (free >= required) return true;

                string drive = System.IO.Path.GetPathRoot(dir) ?? dir;
                string needLine = "这批文件需要：" + Util.FormatSize(needed);
                string text =
                    "目标磁盘空间不足，按现在的空间很可能下到一半就失败。" + Environment.NewLine
                    + Environment.NewLine
                    + needLine + Environment.NewLine
                    + "磁盘 " + drive + " 剩余：" + Util.FormatSize(free) + Environment.NewLine
                    + "还差：" + Util.FormatSize(required - free) + Environment.NewLine
                    + Environment.NewLine
                    + "建议先清理磁盘，或把下载目录换到空间更大的盘。" + Environment.NewLine
                    + "仍然开始下载吗？";

                System.Windows.MessageBoxResult r = AppDialog.Show(
                    this, text, "磁盘空间不足",
                    System.Windows.MessageBoxButton.YesNo,
                    System.Windows.MessageBoxImage.Warning,
                    System.Windows.MessageBoxResult.No);

                if (r == System.Windows.MessageBoxResult.Yes)
                {
                    Log("磁盘空间不足（需要 " + Util.FormatSize(required)
                        + "，剩余 " + Util.FormatSize(free) + "），用户选择仍然下载。");
                    return true;
                }

                // 取消：清掉新加行，免留僵尸。
                foreach (DownloadJob j in jobs)
                {
                    if (j == null) continue;
                    TaskItem item = _tasks.FirstOrDefault(t => t != null && t.Job == j);
                    if (item != null) RemoveTaskRow(item);
                }
                Log("已取消下载：目标磁盘空间不足（需要 " + Util.FormatSize(needed)
                    + "，剩余 " + Util.FormatSize(free) + "）。");
                return false;
            }
            catch
            {
                return true;   // 检查本身出问题绝不能挡住下载
            }
        }

        private async void RunJobs(List<DownloadJob> jobs)
        {
            await RunJobsCoreAsync(jobs, null).ConfigureAwait(true);
        }

        /// <summary>下载一批任务的核心。 为 null = 一次性整批（老路径，跑完即收尾）； 非 null = 「顺次取链 + 顺次下载」里的一个块，收尾要等所有块都跑完。</summary>
        private async Task RunJobsCoreAsync(List<DownloadJob> jobs, ChainRun chain)
        {
            // 🚨2026-11-22：磁盘不足原只在下半程 IOException 才失败。
            if (!EnsureDiskSpaceForJobs(jobs))
                return;

            var progress = new Progress<JobUpdate>(OnJobUpdate);
            // scheduler 存局部。
            var scheduler = _scheduler;
            System.Threading.Interlocked.Increment(ref _batchRunningCount);
            // 入队→按钮即「暂停全」。
            UpdatePauseAllButton(force: true);
            // 即保活，勿等 30 秒定时器。
            RefreshSleepGuard();
            try
            {
                await scheduler.RunAllAsync(jobs, progress, CancellationToken.None);
            }
            catch (ObjectDisposedException ex)
            {
                // 兜底：勿让用户看到「已释放该信号量」英文异常。
                LogDetail("下载被中断：下载器被重新初始化（请重新开始该任务，已下载部分会续传）。" + ex.Message);
            }
            catch (Exception ex)
            {
                Log("下载异常: " + ex.Message);
            }
            finally
            {
                System.Threading.Interlocked.Decrement(ref _batchRunningCount);
            }
            LogDetail("本块下载结束");

            // 🚨2026-12-03（T04）：收尾须在 try 内。
            try
            {
                if (chain == null)
                    await FinishBatchAsync(jobs).ConfigureAwait(true);
                else if (chain.NotifyChunkDone())
                    await FinishBatchAsync(chain.AllJobs).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log("收尾异常: " + ex.Message);
            }
        }

        /// <summary>整批收尾：汇总日志 + 清理网盘中转文件。</summary>
        private async Task FinishBatchAsync(List<DownloadJob> jobs)
        {
            // 整批结束汇总一次（原托盘通知已移除）。
            try
            {
                // ⚠️不在任务列表的（更新包）不参与汇总，否则误报「下载失败」。
                int ok = 0, fail = 0, skipped = 0;
                foreach (var j in jobs)
                {
                    var t = FindTaskRow(j);
                    if (t == null) continue;
                    if (t.State == JobState.Completed) ok++;
                    // 去重跳过非失败。
                    else if (t.State == JobState.Skipped) skipped++;
                    else fail++;
                }
                string skipNote = skipped > 0
                    ? string.Format("（另有 {0} 个重复任务已跳过）", skipped) : "";
                if (ok + fail + skipped == 0)
                {
                    // 全不在列表→不汇总
                }
                else if (ok > 0 && fail == 0)
                    Log(string.Format("全部完成：{0} 个文件已下载完成。", ok) + skipNote);
                else if (ok > 0)
                    Log(string.Format("下载结束：{0} 个完成，{1} 个未完成。", ok, fail) + skipNote);
                else if (fail > 0)
                    Log(string.Format("下载失败：{0} 个文件未能完成，请查看任务列表。", fail) + skipNote);
                else
                    Log(string.Format("已跳过 {0} 个重复任务（同一文件已在下载中）。", skipped));
            }
            catch
            {
                // 批末汇总仅日志；清理仍执行。
            }

            // 2026-12-20：有**失败/暂停**的任务就保留中转副本（续传要复用）。
            // 主动取消不在保留之列 —— 用户明确要求取消时把转存删掉。
            bool keepForResume = false;
            foreach (var j in jobs)
            {
                var t = FindTaskRow(j);
                if (t == null) continue;
                if (t.State == JobState.Failed || t.State == JobState.Paused)
                {
                    keepForResume = true;
                    break;
                }
            }
            if (keepForResume)
            {
                LogDetail("有未完成任务，保留网盘中转副本以便续传（下完或删除任务时再清）。");
                return;
            }

            await CleanupTransferredAsync().ConfigureAwait(true);
        }

        /// <summary>往任务列表加一行，并同步 Job→行 的反查索引。</summary>
        private TaskItem AddTaskRow(TaskItem item)
        {
            _tasks.Add(item);
            if (item != null && item.Job != null)
                _taskByJob[item.Job] = item;
            return item;
        }

        /// <summary>批量往任务列表加行。</summary>
        private void AddTaskRows(IList<TaskItem> items)
        {
            if (items == null || items.Count == 0) return;

            // 单条不挂副作用
            if (items.Count == 1)
            {
                AddTaskRow(items[0]);
                return;
            }

            bool prev = _suppressTaskSync;
            _suppressTaskSync = true;
            try
            {
                // AddTaskRow 维护 Job→行索引。
                for (int i = 0; i < items.Count; i++)
                    AddTaskRow(items[i]);
            }
            finally
            {
                _suppressTaskSync = prev;
            }

            // 外层批量则由最外层同步。
            if (!prev)
                SyncTaskSideEffects();
        }

        /// <summary>任务集合变更后的三项副作用：空态插画、分类 Tab 计数、未完成任务落盘。</summary>
        private void SyncTaskSideEffects()
        {
            try
            {
                UpdateEmptyStates();
                UpdateTaskFilterCounts();
                SyncPending();
            }
            catch
            {
                // 三项皆 _tasks 派生；SyncPending 自带 catch 并落盘。
            }
        }

        /// <summary>按 Job 找任务行：先查字典（O(1)），查不到才退回线性兜底。</summary>
        private TaskItem FindTaskRow(DownloadJob job)
        {
            if (job == null) return null;
            TaskItem hit;
            if (_taskByJob.TryGetValue(job, out hit))
                return hit;
            // 兜底：漏走 AddTaskRow 时线性补索引，免丢进度。
            var item = _tasks.FirstOrDefault(t => t.Job == job);
            if (item != null)
                _taskByJob[job] = item;
            return item;
        }

        /// <summary>移除一行任务，并同步索引。</summary>
        private void RemoveTaskRow(TaskItem item)
        {
            if (item == null) return;
            _tasks.Remove(item);
            if (item.Job != null)
                _taskByJob.Remove(item.Job);
        }

        /// <summary>按下标移除一行任务，并同步索引。</summary>
        private void RemoveTaskRowAt(int index)
        {
            if (index < 0 || index >= _tasks.Count) return;
            var item = _tasks[index];
            _tasks.RemoveAt(index);
            if (item != null && item.Job != null)
                _taskByJob.Remove(item.Job);
        }

        private void OnJobUpdate(JobUpdate u)
        {
            var item = FindTaskRow(u.Job);
            if (item == null)
                return;

            // 🚨用户删+引擎停=真删；Cancelled/Failed 已停。
            if (item.DeletePending
                && (u.State == JobState.Cancelled
                    || u.State == JobState.Failed
                    || u.State == JobState.Skipped
                    || u.State == JobState.Completed))
            {
                FinishDelete(item);
                return;
            }

            // ⚠️用户暂停、收尾中：忽略 Downloading。
            // 2026-12-22（PR #45）：判据加引擎真实暂停状态 —— 脏标志残留时不能把 Downloading 帧全部丢掉。
            bool keepPaused = item.PauseRequested && u.State == JobState.Downloading
                && item.Job != null && item.Job.Pause.IsPaused;
            if (!keepPaused)
            {
                // 2026-12-04：失败打时间戳；离开即清，免沿用旧时间。
                if (u.State == JobState.Failed && item.State != JobState.Failed)
                {
                    item.FailedAtUtc = DateTime.UtcNow;
                }
                else if (u.State != JobState.Failed)
                {
                    item.FailedAtUtc = DateTime.MinValue;
                }

                item.State = u.State;

                // 2026-12-20：磁盘写满补弹窗。
                if (u.State == JobState.Failed && !item.SpaceWarned && !string.IsNullOrEmpty(u.Error)
                    && (u.Error.IndexOf("not enough space", StringComparison.OrdinalIgnoreCase) >= 0
                        || u.Error.IndexOf("disk full", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    item.SpaceWarned = true;
                    AppDialog.Show(this,
                        "磁盘空间不足，写入失败。换一个空间够的下载目录后点「重试下载」即可继续，已下部分不会重下。",
                        "磁盘空间不足",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }

                // 终态/恢复时清暂停标志。
                if (u.State != JobState.Paused)
                    item.PauseRequested = false;
            }
            // 🚨界面人话，日志原文。
            string rawError = u.Error ?? "";
            item.Error = rawError.Length == 0 ? "" : ErrorText.DescribeDownloadError(rawError);
            if ((u.State == JobState.Failed || u.State == JobState.Cancelled) && rawError.Length > 0)
            {
                // 2026-12-04：须说明「还能接着下」。
                Log("[" + item.Name + "] " + (u.State == JobState.Failed ? "失败" : "取消") + ": " + rawError
                    + (item.Error != rawError ? "（" + item.Error + "）" : "")
                    + (u.State == JobState.Failed
                        ? "（不是终局：右键「重试下载」会重新取链并从断点继续，已下载部分不会重下）"
                        : ""));
            }
            if (u.Progress != null)
            {
                // 🚨🚨2026-11-03 修「暂停后进度仍变」：
                if (!keepPaused)
                {
                    // 🚨🚨2026-11-22「界面瞬间归零」：service 重建后新实例
                    if (u.Progress.Total > 0)
                    {
                        item.Percent = u.Progress.Percent;
                        item.Done = u.Progress.Done;
                        item.Total = u.Progress.Total;
                    }
                    item.Speed = u.Progress.Speed;
                    // 🚨界面平滑，水位读 item.Speed。
                    item.DisplaySpeed = u.Progress.DisplaySpeed;
                    // 分链明细仅供日志。
                    item.LinkSpeeds = u.Progress.LinkSpeeds;
                    // 风控参谋：记本次峰值速度，终态采样用（收尾帧近 0）。
                    item.TrackPeak(u.Progress.DisplaySpeed);
                }

                // 🚨2026-11-02：Total 首正即落 Pending。
                bool totalBecameKnown = item.Total <= 0 && u.Progress.Total > 0;
                if (!keepPaused)
                    item.Total = u.Progress.Total;
                if (totalBecameKnown)
                    _pendingLightSig = -1;
                // 阶段说明（如「正在合并分片」）；非下载态清空。
                item.Phase = u.State == JobState.Downloading ? u.Progress.Phase : null;
            }

            // Completed不带Progress；校验通过（失败InvalidDataException）。
            if (u.State == JobState.Completed)
            {
                item.Percent = 100.0;
                if (item.Total > 0) item.Done = item.Total;
            }

            // ---- 历史：终态一条 ----
            if (!item.HistoryRecorded
                && (u.State == JobState.Completed || u.State == JobState.Failed
                    || u.State == JobState.Cancelled || u.State == JobState.Skipped))
            {
                item.HistoryRecorded = true;
                string status = u.State == JobState.Completed ? "完成"
                    : u.State == JobState.Failed ? "失败"
                    : u.State == JobState.Skipped ? "已跳过" : "已取消";
                long sizeBytes = item.Total > 0 ? item.Total : item.Done;
                HistoryStore.AddHistory(item.Name, Util.FormatSize(sizeBytes), item.Job.Dest, status);

                // 仅「真正跑起来过」才记——刚点即取消/失败，
                RecordAdvisorSample(item, u.State == JobState.Completed);

                // · 失败 → **保留**，用户续传时直接复用（原来连失败也删，续传才被迫重新转存）。
                if (u.State == JobState.Completed || u.State == JobState.Cancelled)
                {
                    string destForCleanup = item.Job.Dest;
                    // 🚨2026-12-20：续传任务不经过 StartDownloadFromItems，没有 dest→item 登记，
                    var pend = item.Job.Pending;
                    string savedFid = pend == null ? null : pend.SavedFid;
                    PanKind savedKind = pend == null ? PanKind.Quark : (PanKind)pend.PanKind;
                    // 只对「分享下载」补删：自有网盘任务里的 SavedFid 可能是历史残留，
                    // 照删会误删用户自己网盘里的文件。
                    bool savedProvider = pend != null && pend.FromShare
                        && LinkRoutePolicy.IsProviderKind(savedKind);
                    Dispatcher.BeginInvoke(new Action(async () =>
                    {
                        await CleanupStoredForDestAsync(destForCleanup);
                        if (savedProvider && !string.IsNullOrEmpty(savedFid))
                            await CleanupStoredByKindAsync(savedKind, new[] { savedFid });
                    }));
                }
            }

            // ---- 未完成记录：仅状态变化时同步 ----
            SyncPending();

            // 合并按钮随任务状态：有在跑→暂停全。
            UpdatePauseAllButton();

            // 水位（2026-10-31）：每帧判队列将空。
            PumpWatermark();

        }

        // 原因：原仅全暂停/恢复/取消，慢任务

        /// <summary>右键按下时把光标下的任务选中，这样菜单动作能对准用户真正点的那一行。</summary>
        internal void OnTaskListRightClick(object sender, MouseButtonEventArgs e)
        {
            var lbi = FindListBoxItem(e.OriginalSource as DependencyObject);
            if (lbi == null) return;

            // 先单选中该行，免右键未选中却影响别行。
            if (lbi.IsSelected) return;
            _tasksPage.TaskList.SelectedItems.Clear();
            lbi.IsSelected = true;
        }

        /// <summary>右键菜单弹出前，先确认光标真的落在一个任务行上；点在列表空白处 就 e.Handled = true 拦住，菜单不弹（用户反馈「右键空白位置也出现右键选项」）。</summary>
        internal void OnTaskListContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            // 菜单由右击ListBoxItem定；null即空白。
            var lbi = FindListBoxItem(e.OriginalSource as DependencyObject);
            if (lbi == null)
                e.Handled = true;
        }

        // ⚠️双击不再打开文件。

        /// <summary>右键菜单打开时按选中任务的**实际状态**决定显示哪些项、文案是什么。</summary>
        internal void OnTaskContextMenuOpened(object sender, RoutedEventArgs e)
        {
            var list = TasksFromMenu(sender);
            if (list.Count == 0) return;

            // 中=占 worker；暂停亦算（可恢复）。
            var live = list.Where(x => x.State == JobState.Downloading
                                    || x.State == JobState.Queued
                                    || x.State == JobState.Paused
                                    || x.State == JobState.Cancelling).ToList();
            bool anyLive = live.Count > 0;

            // 全暂停→恢复；有在跑→暂停。
            bool allPaused = live.Count > 0 && live.All(x => x.State == JobState.Paused);
            _tasksPage.TaskPauseResumeItem.Header = allPaused ? "恢复" : "暂停";
            _tasksPage.TaskPauseResumeIcon.Data = allPaused
                ? (Geometry)FindResource("IconPlay")
                : (Geometry)FindResource("IconPause");

            _tasksPage.TaskPauseResumeItem.Visibility = anyLive ? Visibility.Visible : Visibility.Collapsed;
            _tasksPage.TaskCancelItem.Visibility = anyLive ? Visibility.Visible : Visibility.Collapsed;

            // 🚨重试仅含失败时现（SyncPending）。
            bool anyFailed = list.Any(x => x.State == JobState.Failed);
            _tasksPage.TaskRetryItem.Visibility = anyFailed ? Visibility.Visible : Visibility.Collapsed;

            // 播放：选中有一能播即显示。
            _tasksPage.TaskPlayItem.Visibility = list.Any(x => x.CanPlay)
                ? Visibility.Visible : Visibility.Collapsed;

            // 分隔条随可见性，免双横线/末尾横线。
            _tasksPage.TaskMenuSep1.Visibility = (_tasksPage.TaskPlayItem.Visibility == Visibility.Visible
                                       || _tasksPage.TaskCancelItem.Visibility == Visibility.Visible
                                       || _tasksPage.TaskRetryItem.Visibility == Visibility.Visible)
                ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>「重试下载」：让失败的任务从断点接着下。</summary>
        internal void OnTaskRetry(object sender, RoutedEventArgs e)
        {
            var list = TasksFromMenu(sender);
            if (list.Count == 0) return;
            foreach (var t in list)
            {
                if (t.State != JobState.Failed) continue;
                ResumeTask(t);
            }
        }

        /// <summary>「暂停 / 恢复」合并后的入口：选中里还有在跑的就暂停，全暂停了就恢复。</summary>
        internal void OnTaskPauseResume(object sender, RoutedEventArgs e)
        {
            var list = TasksFromMenu(sender);
            if (list.Count == 0) return;
            bool allPaused = list.All(x => x.State == JobState.Paused);
            foreach (var t in list)
            {
                if (allPaused) ResumeTask(t);
                else if (t.State != JobState.Completed && t.State != JobState.Failed
                         && t.State != JobState.Cancelled && t.State != JobState.Skipped) PauseTask(t);
            }
        }

        private void OnTaskPause(object sender, RoutedEventArgs e)
        {
            foreach (var t in TasksFromMenu(sender)) PauseTask(t);
        }

        /// <summary>任务行上那个**图标式播放/暂停切换按钮**（图标会随状态互换）。</summary>
        internal void OnTaskTogglePause(object sender, RoutedEventArgs e)
        {
            var t = (sender as System.Windows.Controls.Button)?.Tag as TaskItem;
            if (t == null) return;
            if (t.State == JobState.Paused) ResumeTask(t);
            else PauseTask(t);
        }

        internal void OnTaskCancel(object sender, RoutedEventArgs e)
        {
            foreach (var t in TasksFromMenu(sender)) CancelTask(t);
        }

        // ⚠️「仅移除记录」已删。

        /// <summary>「删除本地文件」：清掉目标文件 + 分片目录 + .qmeta。</summary>
        /// <summary>「删除本地文件」= **不要这个任务了**：先取消下载，再删掉本地文件与分片。</summary>
        internal void OnTaskDeleteLocal(object sender, RoutedEventArgs e)
        {
            var list = TasksFromMenu(sender)
                .Where(x => x?.Job != null && !string.IsNullOrEmpty(x.Job.Dest))
                .ToList();
            if (list.Count == 0) return;

            string body = list.Count == 1
                ? list[0].Job.Dest
                : string.Join("\n", list.Take(8).Select(x => "· " + x.Name))
                  + (list.Count > 8 ? "\n…" : "");
            // 2026-12-05（T57）：确认框走接缝；无宿主恒 true，免卡模态。
            string confirmText = string.Format(
                "确定删除{0}本地文件吗？\n\n{1}\n\n" +
                "（正在下载的会先取消；本地进度与续传信息一并清理，不可撤销）",
                list.Count == 1 ? "以下" : list.Count + " 个任务的", body);
            if (!UiSeams.ConfirmDeleteLocalFiles(this, confirmText))
                return;

            foreach (var t in list)
            {
                string dest = t.Job.Dest;
                string name = t.Name;

                // 🚨🚨2026-12-03（P0-2）：同路径另有活任务时勿删文件。
                if (HasOtherLiveTaskForDest(dest, t, list))
                {
                    t.KeepLocalFiles = true;
                    Log("同一路径还有别的任务在使用，只移除任务行，本地文件与续传信息保留：「" + name + "」");

                    bool live = t.State == JobState.Downloading || t.State == JobState.Queued
                                || t.State == JobState.Paused || t.State == JobState.Cancelling;
                    if (live)
                    {
                        // 仍取消本任务，但收尾不删文件。
                        t.Job.DeleteAndRemoveRequested = true;
                        try { t.Job.CancelJob(); } catch { /* DeleteAndRemoveRequested 已先置位，CancelJob 只是发取消信号；信号没发出去时 ScheduleDeleteWatchdog 会在超时后强制摘行，文件按「只摘行」策略保留。 */ }
                        t.State = JobState.Cancelling;
                        t.DeletePending = true;
                        ScheduleDeleteWatchdog(t);
                    }
                    else
                    {
                        RemoveTaskRow(t);
                    }
                    continue;
                }

                // 🚨2026-11-07：先标已删除，须在 SyncPending 前。
                MarkPendingDeleted(dest);

                // 「还活着」=下载器仍攥着，须取消并等停。
                bool alive = t.State == JobState.Downloading || t.State == JobState.Queued
                             || t.State == JobState.Paused || t.State == JobState.Cancelling;

                if (alive)
                {
                    // 🚨先置位再取消：收尾抢「不写快照」判定（2026-11-07）。
                    t.Job.DeleteAndRemoveRequested = true;
                    try { t.Job.CancelJob(); } catch { /* DeleteAndRemoveRequested 先于取消置位；取消信号失败由 ScheduleDeleteWatchdog 的 DeleteWaitTimeoutMs 兜底摘行，不会永久卡在「正在删除…」。 */ }
                    t.State = JobState.Cancelling;

                    t.DeletePending = true;
                    ScheduleDeleteWatchdog(t);
                    // 原等任务真停，实测删活任务等 20 秒。
                    FinishDelete(t);
                    continue;
                }

                // 终态（完成/失败/取消）：无物可等，立删，免多等一周期。
                RemoveTaskRow(t);
                DeleteLocalFilesAsync(dest, name);
                // 右键删任务亦删转存。
                string cleanupDestWhenDone = dest;
                Dispatcher.BeginInvoke(new Action(async () =>
                {
                    await CleanupStoredForDestAsync(cleanupDestWhenDone);
                }));
            }

            // 删完即同步 pending。
            SyncPending();
            RefreshPendingEntry();
        }

        /// <summary>删除等待上限（毫秒）。正常取消几百毫秒就结束，等满这个数说明下载器卡死了。</summary>
        private const int DeleteWaitTimeoutMs = 30000;

        /// <summary>删除流程的**真正收尾**：移除任务行 + 后台删本地文件 + 同步 pending 记录。</summary>
        private void FinishDelete(TaskItem item)
        {
            if (item == null || !item.DeletePending) return;

            item.DeletePending = false;
            string dest = item.Job?.Dest;
            string name = item.Name;
            RemoveTaskRow(item);
            // 活任务被删后终态帧提前 return，故转存清理在此补（仅 StoredId）。
            string cleanupDestWhenStopped = dest;
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                await CleanupStoredForDestAsync(cleanupDestWhenStopped);
            }));
            // 同路径则只摘行。
            if (!item.KeepLocalFiles)
                DeleteLocalFilesAsync(dest, name);
            SyncPending();
            RefreshPendingEntry();
        }

        /// <summary>同一落盘路径上是否还有**别的活任务**（下载中/排队/暂停/取消中）。</summary>
        private bool HasOtherLiveTaskForDest(string dest, TaskItem self, List<TaskItem> alsoIgnored)
        {
            if (string.IsNullOrEmpty(dest) || _tasks == null) return false;

            foreach (var t in _tasks)
            {
                if (t == null || ReferenceEquals(t, self)) continue;
                if (alsoIgnored != null && alsoIgnored.Contains(t)) continue;
                if (t.Job == null || string.IsNullOrEmpty(t.Job.Dest)) continue;
                if (!string.Equals(t.Job.Dest, dest, StringComparison.OrdinalIgnoreCase)) continue;

                if (t.State == JobState.Downloading || t.State == JobState.Queued
                    || t.State == JobState.Paused || t.State == JobState.Cancelling)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>后台删本地文件。 为什么不卡 UI：文件可能很大，被外部程序（播放器、资源管理器预览）占用时还要等句柄释放。</summary>
        private void DeleteLocalFilesAsync(string dest, string name)
        {
            if (string.IsNullOrEmpty(dest)) return;

            _ = Task.Run(() =>
            {
                try
                {
                    DeleteLocalFiles(dest, name);
                }
                catch (Exception ex)
                {
                    // 删除失败仅记日志，不升级任务失败。
                    try { Dispatcher.BeginInvoke(new Action(() => Log("删除本地文件失败: " + ex.Message))); }
                    catch
                    {
                        // 失败已入日志；此处切回 UI；Dispatcher 关则免。
                    }
                }

                try
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try { SyncPending(); RefreshPendingEntry(); } catch { /* SyncPending 内部自带 catch 并会刷新「未完成」入口，这里只是后台删完文件后的补刷新；失败时下一次任务变化仍会重算。 */ }
                    }));
                }
                catch
                {
                    // 仅投递 SyncPending+刷新；Dispatcher 关则无所谓。
                }
            });
        }

        /// <summary>删除的兜底看门狗： 内没等到终态，就把行放掉。</summary>
        private void ScheduleDeleteWatchdog(TaskItem item)
        {
            if (item == null) return;

            var captured = item;
            Task.Delay(DeleteWaitTimeoutMs).ContinueWith(_ =>
            {
                try
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!captured.DeletePending) return;   // 正常收尾已经处理过

                        Log("删除超时（" + (DeleteWaitTimeoutMs / 1000) + " 秒没等到下载器停下），"
                            + "任务行已移除，后台收尾与本地清理继续：「" + captured.Name + "」");
                        FinishDelete(captured);
                    }));
                }
                catch
                {
                    // 看门狗切回 UI 摘行；BeginInvoke 抛=退出中，窗口已无。
                }
            });
        }

        /// <summary>分类过滤谓词（供 ICollectionView 调用）。</summary>
        private bool TaskFilterPredicate(object o)
        {
            var t = o as TaskItem;
            if (t == null) return false;
            switch (_taskFilter)
            {
                case "active":
                    return t.State == JobState.Queued || t.State == JobState.Downloading
                        || t.State == JobState.Paused;
                case "failed":
                    return t.State == JobState.Failed || t.State == JobState.Cancelled
                        || t.State == JobState.Skipped;
                case "done":
                    return t.State == JobState.Completed;
                default:
                    return true;
            }
        }

        /// <summary>分类 Tab 切换。只改过滤器 + Refresh， 不重建集合 —— 保证滚动位置、选中项、绑定都不受影响。</summary>
        internal void OnTaskFilterChanged(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_tasksPage.TaskFilterActive == null) return;   // 初始化期间控件尚未就绪
                if (_tasksPage.TaskFilterAll.IsChecked == true) _taskFilter = "all";
                else if (_tasksPage.TaskFilterActive.IsChecked == true) _taskFilter = "active";
                else if (_tasksPage.TaskFilterFailed.IsChecked == true) _taskFilter = "failed";
                else _taskFilter = "done";
                if (_taskView != null) _taskView.Refresh();
                UpdateTaskFilterCounts();
                // 2026-12-26：切 Tab 后空态按筛选结果重算，避免「有任务还显示暂无下载任务」。
                UpdateEmptyStates();
            }
            catch
            {
                // 纯筛选：失败保留上次结果，任务/状态不变。
            }
        }

        /// <summary>更新分类 Tab 右侧的计数（"共 N 条"），让用户不用切过去就知道有几条。</summary>
        private void UpdateTaskFilterCounts()
        {
            try
            {
                if (_tasksPage.TaskFilterCountText == null) return;
                int n = 0;
                foreach (var t in _tasks)
                {
                    if (t == null) continue;
                    bool hit;
                    switch (_taskFilter)
                    {
                        case "active":
                            hit = t.State == JobState.Queued || t.State == JobState.Downloading
                               || t.State == JobState.Paused; break;
                        case "failed":
                            hit = t.State == JobState.Failed || t.State == JobState.Cancelled
                               || t.State == JobState.Skipped; break;
                        case "done":
                            hit = t.State == JobState.Completed; break;
                        default:
                            hit = true; break;
                    }
                    if (hit) n++;
                }
                _tasksPage.TaskFilterCountText.Text = n > 0 ? "共 " + n + " 条" : "";
            }
            catch
            {
                // 计数仅 Tab「共 N 条」；失败保留旧文本。
            }
        }

    }
}
