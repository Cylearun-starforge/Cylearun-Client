using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Cylearun.Core.Security;
using Cylearun.Pack;

namespace Cylearun.Render;

internal static partial class Program
{
    private static void InspectResourcePack(string output)
    {
        string package = Path.Combine(output, "配色方案.cypak");
        CyPackArchive.PackToFile(package, new Dictionary<string, byte[]>
        {
            ["Fonts/标题.otf"] = new byte[] { 5 },
            ["Home/轮播/海岸.PNG"] = new byte[] { 1, 2 },
            ["Home/轮播/雪原.png"] = new byte[] { 3, 4 }
        }, "演示");
        var window = new PackWindow(package);
        T Find<T>(string name) where T : FrameworkElement => (T)window.FindName(name);
        var list = Find<ListBox>("Entries");
        var unlock = Find<Button>("Unlock");
        var workspace = Find<Grid>("Workspace");
        var password = Find<PasswordBox>("OpenPhrase");
        var lines = new List<string> { $"等待输入 {unlock.IsEnabled} / {list.Items.Count}" };
        password.Password = "演示";
        var frame = new DispatcherFrame();
        workspace.IsEnabledChanged += (_, _) => { if (workspace.IsEnabled) frame.Continue = false; };
        window.Dispatcher.Invoke(() => unlock.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        if (!workspace.IsEnabled) Dispatcher.PushFrame(frame);
        lines.Add($"打开 {list.Items.Count} / 口令长度 {password.Password.Length}");
        File.WriteAllLines(Path.Combine(output, "AssetPack.txt"), lines);
        var search = Find<TextBox>("EntrySearch");
        var filtered = new List<string>();
        if (search != null)
        {
            list.SelectedIndex = 0;
            search.Text = @" home\轮播 ";
            filtered.Add($"目录 {list.Items.Count} / 选中 {list.SelectedIndex} / 预览 {Find<TextBlock>("PictureName").Text.Length}");
            search.Text = "海岸.png";
            filtered.Add($"名称 {list.Items.Count} / {Find<TextBlock>("EntryCount").Text}");
            search.Text = "无匹配";
            filtered.Add($"无结果 {list.Items.Count} / {Find<TextBlock>("NoMatch").Visibility}");
            Find<Button>("ClearSearch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            filtered.Add($"清空 {list.Items.Count} / {Find<TextBlock>("EntryTotal").Text}");
            search.Text = "雪原";
            Find<Button>("ViewPack").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            filtered.Add($"离开 {search.Text.Length} / {list.Items.Count}");
        }
        File.WriteAllLines(Path.Combine(output, "AssetSearch.txt"), filtered);
        window.Close();
    }
}
