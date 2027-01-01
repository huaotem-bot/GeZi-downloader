// GeZi —— 多网盘下载器 (Multi-cloud downloader)

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace GeZi
{
    public partial class DownloadPage : UserControl
    {
        public DownloadPage()
        {
            InitializeComponent();
        }

        private MainWindow Host
        {
            get { return Window.GetWindow(this) as MainWindow; }
        }

        private void OnClearLinkBox(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnClearLinkBox(sender, e);
        }

        private void OnDeleteSelectedFiles(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnDeleteSelectedFiles(sender, e);
        }

        private void OnDownloadAll(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnDownloadAll(sender, e);
        }

        private void OnDownloadSelected(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnDownloadSelected(sender, e);
        }

        private void OnDownloadSelectedNoSave(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnDownloadSelectedNoSave(sender, e);
        }

        private void OnFavoriteButtonClick(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnFavoriteButtonClick(sender, e);
        }

        private void OnFavoriteFileClick(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnFavoriteFileClick(sender, e);
        }

        private void OnFavoriteLinkClick(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnFavoriteLinkClick(sender, e);
        }

        private void OnFetchLinks(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnFetchLinks(sender, e);
        }

        private void OnFileContextMenuOpened(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnFileContextMenuOpened(sender, e);
        }

        private void OnFileFilterChanged(object sender, TextChangedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnFileFilterChanged(sender, e);
        }

        private void OnFileFilterHostClick(object sender, MouseButtonEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnFileFilterHostClick(sender, e);
        }

        private void OnFileFilterLostFocus(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnFileFilterLostFocus(sender, e);
        }

        private void OnFileListDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnFileListDoubleClick(sender, e);
        }

        private void OnFileListRightClick(object sender, MouseButtonEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnFileListRightClick(sender, e);
        }

        private void OnLinkBoxPasting(object sender, DataObjectPastingEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnLinkBoxPasting(sender, e);
        }

        private void OnListPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnListPreviewMouseDown(sender, e);
        }

        private void OnModeChanged(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnModeChanged(sender, e);
        }

        private void OnParseClick(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnParseClick(sender, e);
        }

        private void OnRefresh(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnRefresh(sender, e);
        }

        private void OnScanQrClick(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnScanQrClick(sender, e);
        }

        private void OnShareHistoryButtonClick(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnShareHistoryButtonClick(sender, e);
        }

        private void OnSortByName(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnSortByName(sender, e);
        }

        private void OnSortBySize(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnSortBySize(sender, e);
        }

        private void OnSortByModified(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnSortByModified(sender, e);
        }

        private void OnUp(object sender, RoutedEventArgs e)
        {
            var h = Host;
            if (h != null) h.OnUp(sender, e);
        }
    }
}
