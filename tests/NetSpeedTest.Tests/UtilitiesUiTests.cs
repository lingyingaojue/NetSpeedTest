using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Xml.Linq;
using NetSpeedTest.Services;
using NetSpeedTest.ViewModels;
using NetSpeedTest.Views;
using Xunit;

namespace NetSpeedTest.Tests;

public class UtilitiesUiTests
{
    [Fact]
    public void Current_port_refreshes_the_displayed_url_without_starting_a_server()
    {
        // 仅测试两个显示属性之间的通知，不运行服务构造函数或更改网络设置。
        var vm = (WebServerViewModel)RuntimeHelpers.GetUninitializedObject(typeof(WebServerViewModel));
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        vm.CurrentPort = 8091;
        Assert.Contains(nameof(WebServerViewModel.Url), changes);
        Assert.Equal("http://127.0.0.1:8091", vm.Url);
    }

    [Fact]
    public void Server_controls_retain_their_commands_and_address_scope()
    {
        var root = XDocument.Parse(ReadmeAssertions.ReadSourceFile(Path.Combine("Views", "WebServerPage.xaml")));
        var commands = root.Descendants().Where(e => e.Attribute("Command") != null).ToList();
        foreach (var name in new[] { "ApplyPort", "OpenBrowser", "CopyUrl", "OpenWwwRoot", "CopyLanAddresses", "Close" })
            Assert.Single(commands, e => (string?)e.Attribute("Command") == $"{{Binding {name}Command}}");

        foreach (var name in new[] { "CopySubnetAddresses", "CopyLanAddress" })
        {
            var copy = Assert.Single(commands, e => ((string)e.Attribute("Command")!)
                .StartsWith($"{{Binding DataContext.{name}Command,", StringComparison.Ordinal));
            Assert.Equal("{Binding}", (string?)copy.Attribute("CommandParameter"));
        }

        foreach (var name in new[] { "Enabled", "AllowLanAccess" })
            Assert.Single(root.Descendants(), e => (string?)e.Attribute("IsChecked") == $"{{Binding {name}, Mode=TwoWay}}");
        Assert.Single(root.Descendants(), e => (string?)e.Attribute("Text") == "{Binding Url, Mode=OneWay}");
    }
}

public partial class ThemeIntegrationTests
{
    // 仅在内存中布局和切换，不调用任何工具命令或实际网络服务。
    [Theory]
    [InlineData("zh-CN", ThemeMode.Dark)]
    [InlineData("en-US", ThemeMode.Light)]
    public void Utility_tabs_bind_their_own_inputs_commands_and_results_in_compact_layout(string locale, ThemeMode theme)
    {
        var tools = new (string Header, string Command, string Result)[]
        {
            ("Ping", "StartPing", "Ping"), ("Dns", "StartDns", "Dns"), ("Http", "StartHttp", "Http"),
            ("Traceroute", "StartTrace", "Trace"), ("Port", "StartPort", "Port"), ("Mtu", "StartMtu", "Mtu"),
            ("DnsCompare", "StartDnsComp", "DnsComp"), ("Geo", "StartGeo", "Geo"), ("PublicIp", "CheckPublicIp", "PublicIp"),
            ("Ssl", "CheckSsl", "Ssl"), ("Header", "CheckHeaders", "Header"), ("Subnet", "CalcSubnet", "Subnet"),
            ("Bandwidth", "CalcBandwidth", "Bw"), ("Timestamp", "ConvertTimestamp", "Ts"), ("Hash", "CalcHash", "Hash"),
            ("Base64", "EncodeBase64", "B64"), ("Uuid", "GenUuid", "Uuid"), ("Nat", "DetectNat", "Nat")
        };

        _wpf.Run(() =>
        {
            var language = new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/NetSpeedTest;component/Languages/Strings.{locale}.xaml")
            };
            _wpf.Application.Resources.MergedDictionaries.Insert(0, language);
            try
            {
                ThemeService.Apply(theme);
                using var client = new HttpClient();
                var vm = new MoreViewModel(client);
                var page = new MorePage { DataContext = vm };
                page.Measure(new Size(744, 452));
                page.Arrange(new Rect(0, 0, 744, 452));
                var tabs = Assert.Single(FindVisualChildren<TabControl>(page));
                Assert.Equal(tools.Length, tabs.Items.Count);
                for (var i = 0; i < tools.Length; i++)
                {
                    var (key, command, result) = tools[i];
                    var sample = $"{key} / {i}";
                    typeof(MoreViewModel).GetProperty(result + "Result")!.SetValue(vm, sample);
                    vm.SelectedTab = i;
                    page.Measure(new Size(744, 452));
                    page.Arrange(new Rect(0, 0, 744, 452));
                    page.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    page.UpdateLayout();

                    var tab = Assert.IsType<TabItem>(tabs.SelectedItem);
                    Assert.Equal(language["Tool_" + key], tab.Header);
                    var action = Assert.Single(FindVisualChildren<Button>(tabs), b => b.GetBindingExpression(Button.CommandProperty) != null);
                    Assert.Same(typeof(MoreViewModel).GetProperty(command + "Command")!.GetValue(vm), action.Command);
                    Assert.False(string.IsNullOrWhiteSpace(action.Content as string));
                    Assert.True(action.ActualWidth > 0 && action.TranslatePoint(new Point(action.ActualWidth, 0), page).X <= 745);
                    var output = Assert.Single(FindVisualChildren<TextBox>(tabs), box => box.IsReadOnly);
                    Assert.Equal(sample, output.Text);
                    Assert.True(output.ActualHeight >= 100, key + " 结果区被挤压");
                    Assert.All(FindVisualChildren<TextBox>(tabs).Where(box => !box.IsReadOnly), box =>
                    {
                        Assert.True(box.ActualWidth > 80, key + " 输入区被挤压");
                        Assert.NotNull(box.GetBindingExpression(TextBox.TextProperty));
                    });
                }
            }
            finally
            {
                _wpf.Application.Resources.MergedDictionaries.Remove(language);
                ThemeService.Apply(ThemeMode.Dark);
            }
        });
    }
}
