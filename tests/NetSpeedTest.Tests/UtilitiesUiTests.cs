using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Xml.Linq;
using NetSpeedTest.Models;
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
    [Theory]
    [InlineData(0, "PingCount")]
    [InlineData(16, "UuidCount")]
    public void Invalid_quantity_does_not_reuse_previous_value_and_corrected_input_works(int index, string property)
    {
        _wpf.Run(() =>
        {
            using var client = new HttpClient();
            var probes = 0;
            var vm = new MoreViewModel(client)
            {
                SelectedTab = index, PingCount = 1, UuidCount = 1,
                PingProbe = _ =>
                {
                    probes++;
                    return Task.FromResult((System.Net.NetworkInformation.IPStatus.Success,
                        (System.Net.IPAddress?)System.Net.IPAddress.Loopback, 1L, (int?)64));
                }
            };
            var page = new MorePage { DataContext = vm };
            void Render()
            {
                page.Measure(new Size(744, 452));
                page.Arrange(new Rect(0, 0, 744, 452));
                page.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                page.UpdateLayout();
            }
            Render();
            var input = Assert.Single(FindVisualChildren<TextBox>(page),
                box => box.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path == property);
            var action = Assert.Single(FindVisualChildren<Button>(page), b => b.Command != null);
            var output = Assert.Single(FindVisualChildren<TextBox>(page), box => box.IsReadOnly);
            void Run(string value)
            {
                input.SetCurrentValue(TextBox.TextProperty, value);
                Render();
                Assert.True(action.IsEnabled);
                action.Command.Execute(action.CommandParameter);
                Render();
                Assert.True(action.IsEnabled);
            }
            foreach (var value in new[] { "", "abc", "1.5", "9999999999999" })
            {
                Run(value);
                Assert.Equal(0, probes);
                Assert.Contains("整数", output.Text);
            }
            Run("1");
            Assert.Equal(index == 0 ? 1 : 0, probes);
            Assert.Contains(index == 0 ? "已接收=1" : "×1", output.Text);
        });
    }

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
                page.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                page.UpdateLayout();
                var tabs = Assert.Single(FindVisualChildren<TabControl>(page));
                Assert.Equal(tools.Length, tabs.Items.Count);
                var empty = Assert.IsType<StackPanel>(tabs.Template.FindName("EmptyOutput", tabs));
                var copy = Assert.IsType<Button>(tabs.Template.FindName("CopyOutput", tabs));
                var hint = Assert.IsType<TextBlock>(tabs.Template.FindName("ToolDescription", tabs));
                Assert.Equal(Visibility.Visible, empty.Visibility);
                Assert.Equal(Visibility.Collapsed, copy.Visibility);
                Assert.Contains(FindVisualChildren<TextBlock>(empty), label => label.Text == (string)language["Util_NoResult"]);
                var busyProperties = new Dictionary<string, string>
                {
                    ["Ping"] = nameof(vm.IsPinging), ["Dns"] = nameof(vm.IsResolving),
                    ["Http"] = nameof(vm.IsHttpTesting), ["Traceroute"] = nameof(vm.IsTracing),
                    ["Port"] = nameof(vm.IsPortTesting), ["Mtu"] = nameof(vm.IsMtuProbing),
                    ["DnsCompare"] = nameof(vm.IsDnsComparing), ["Geo"] = nameof(vm.IsGeoQuerying),
                    ["PublicIp"] = nameof(vm.IsCheckingPublicIp), ["Ssl"] = nameof(vm.IsSslChecking),
                    ["Header"] = nameof(vm.IsHeaderChecking), ["Nat"] = nameof(vm.IsNatDetecting)
                };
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
                    // 固定服务器延迟对比不使用域名，不能展示一个不会生效的域名输入框。
                    if (key == "DnsCompare")
                        Assert.DoesNotContain(FindVisualChildren<TextBox>(tabs), box => !box.IsReadOnly);
                    Assert.False(string.IsNullOrWhiteSpace(hint.Text));
                    Assert.Equal(tab.ToolTip, hint.Text);
                    Assert.Equal(Visibility.Collapsed, empty.Visibility);
                    Assert.Equal(Visibility.Visible, copy.Visibility);
                    Assert.Equal(sample, copy.CommandParameter);
                    Assert.Equal(language["Util_CopyResult"], copy.Content);
                    var action = Assert.Single(FindVisualChildren<Button>(tabs), b => b.GetBindingExpression(Button.CommandProperty) != null);
                    Assert.Same(typeof(MoreViewModel).GetProperty(command + "Command")!.GetValue(vm), action.Command);
                    Assert.False(string.IsNullOrWhiteSpace(action.Content as string));
                    Assert.True(action.IsEnabled, key);
                    if (busyProperties.TryGetValue(key, out var property))
                    {
                        var busy = typeof(MoreViewModel).GetProperty(property)!;
                        busy.SetValue(vm, true);
                        page.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                        Assert.False(action.IsEnabled, key);
                        Assert.Contains(FindVisualChildren<TextBlock>(action), label => label.Text == (string)language["Util_Busy"]);
                        busy.SetValue(vm, false);
                        page.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                        Assert.True(action.IsEnabled, key);
                        Assert.Contains(FindVisualChildren<TextBlock>(action), label => label.Text == (string)action.Content);
                    }
                    Assert.True(action.ActualWidth > 0 && action.TranslatePoint(new Point(action.ActualWidth, 0), page).X <= 745);
                    var output = Assert.Single(FindVisualChildren<TextBox>(tabs), box => box.IsReadOnly);
                    Assert.Equal(sample, output.Text);
                    Assert.True(output.ActualHeight >= 100, key + " 结果区被挤压");
                    Assert.All(FindVisualChildren<TextBox>(tabs).Where(box => !box.IsReadOnly), box =>
                    {
                        Assert.True(box.ActualWidth > 80, key + " 输入区被挤压");
                        Assert.NotNull(box.GetBindingExpression(TextBox.TextProperty));
                    });
                    // 模拟上一个结果的反馈；不调用剪贴板。切换工具后应恢复“复制结果”。
                    copy.SetResourceReference(ContentControl.ContentProperty, "Util_Copied");
                }
            }
            finally
            {
                _wpf.Application.Resources.MergedDictionaries.Remove(language);
                ThemeService.Apply(ThemeMode.Dark);
            }
        });
    }

    [Theory]
    [InlineData("zh-CN", "light")]
    [InlineData("en-US", "dark")]
    public void Server_page_validates_custom_ports_and_keeps_lan_actions_scoped_to_their_rows(string locale, string theme)
    {
        _wpf.Run(() =>
        {
            using var host = HomeHost("1000x563", theme, locale);
            var vm = new ServerPageSample();
            var page = new WebServerPage { DataContext = vm };
            host.Stub.CurrentPage = page;
            host.Layout();

            Button ActionFor(MetricsPreviewCommand command) =>
                Assert.Single(FindVisualChildren<Button>(page), b => ReferenceEquals(b.Command, command));
            var scroll = Assert.IsType<ScrollViewer>(page.FindName("ServerScroll"));
            var port = Assert.IsType<TextBox>(page.FindName("PortInput"));
            var mode = Assert.Single(FindVisualChildren<ComboBox>(page));
            var apply = ActionFor(vm.ApplyPortCommand);
            var copyAll = ActionFor(vm.CopyLanAddressesCommand);
            Assert.False(port.IsEnabled);
            Assert.False(copyAll.IsEnabled);
            Assert.False(ActionFor(vm.OpenBrowserCommand).IsEnabled);
            AssertHittable(mode, host.Root);
            AssertHittable(apply, host.Root);
            Assert.Contains(FindVisualChildren<TextBlock>(page), t => t.Text == (string)page.FindResource("WebServer_NoBindings"));

            mode.SelectedIndex = 1;
            host.Layout();
            Assert.Equal(1, vm.PortModeIndex);
            AssertHittable(port, host.Root);
            void EnterPort(string value)
            {
                port.SetCurrentValue(TextBox.TextProperty, value);
                port.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
                host.Layout();
            }
            foreach (var invalid in new[] { "", "abc", "1023", "65536" })
            {
                EnterPort(invalid);
                Assert.True(Validation.GetHasError(port));
                Assert.False(apply.IsEnabled);
                Assert.Equal(8080, vm.CustomPort);
                Assert.Contains(FindVisualChildren<TextBlock>(page), t =>
                    t.Text == (string)page.FindResource("Util_PortRange") && IsEffectivelyVisible(t, host.Root));
            }
            mode.SelectedIndex = 0;
            host.Layout();
            Assert.True(apply.IsEnabled);
            mode.SelectedIndex = 1;
            host.Layout();
            EnterPort("65535");
            Assert.True(apply.IsEnabled);
            Assert.Equal(65535, vm.CustomPort);

            var address = new AdapterAccessBinding
            {
                AdapterName = new string('W', 120), IPAddress = "192.0.2.24", PrefixLength = 24, Url = "http://192.0.2.24:8080"
            };
            var group = new AdapterSubnetGroup { Subnet = "192.0.2.0/24", Bindings = [address] };
            vm.LanSubnetGroups.Add(group);
            host.Layout();
            Assert.True(copyAll.IsEnabled);
            Assert.Same(group, ActionFor(vm.CopySubnetAddressesCommand).CommandParameter);
            Assert.Same(address, ActionFor(vm.CopyLanAddressCommand).CommandParameter);
            Assert.Equal(0, scroll.ScrollableWidth);
            Assert.True(scroll.ScrollableHeight > 0);
            scroll.ScrollToEnd();
            host.Layout();
            AssertHittable(ActionFor(vm.OpenWwwRootCommand), host.Root);
        });
    }

    // 不初始化 WebServerService，不修改端口、剪贴板或本地文件。
    private sealed class ServerPageSample : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
    {
        private int _portModeIndex;
        public int PortModeIndex { get => _portModeIndex; set => SetProperty(ref _portModeIndex, value); }
        public int CustomPort { get; set; } = 8080;
        public int CurrentPort => 8080;
        public string Url => "http://127.0.0.1:8080";
        public string WwwRootPath => new string('W', 160);
        public bool Enabled { get; set; }
        public bool AllowLanAccess { get; set; }
        public string StatusText => "Stopped";
        public string LanStatusText => "Disabled";
        public string CopyResultText => "";
        public string[] ApiEndpoints => ["GET /api/status"];
        public ObservableCollection<AdapterSubnetGroup> LanSubnetGroups { get; } = new();
        public MetricsPreviewCommand ApplyPortCommand { get; } = new();
        public MetricsPreviewCommand OpenBrowserCommand { get; } = new();
        public MetricsPreviewCommand CopyUrlCommand { get; } = new();
        public MetricsPreviewCommand OpenWwwRootCommand { get; } = new();
        public MetricsPreviewCommand CopyLanAddressesCommand { get; } = new();
        public MetricsPreviewCommand CopySubnetAddressesCommand { get; } = new();
        public MetricsPreviewCommand CopyLanAddressCommand { get; } = new();
        public MetricsPreviewCommand CloseCommand { get; } = new();
    }
}
