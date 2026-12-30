using System.IO;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using NetSpeedTest.Models;
using NetSpeedTest.Models.Web;
using NetSpeedTest.Views;
using NetSpeedTest.Services;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

// 使用与 ApiInitiatedPersistenceTests 相同的隔离方式，避免启动网卡监控、数据库和真实测速。
public sealed class DesktopLaunchTests
{
    private static MainViewModel BareModel() =>
        (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));

    private static MainViewModel ReadyModel()
    {
        var vm = BareModel();
        vm.AdapterSelectionItems = [new AdapterSelectionItem()];
        vm.SelectedProfile = new SpeedTestProfile { DownloadUrls = ["https://download.example/"] };
        return vm;
    }

    [Fact]
    public void An_uninitialized_picker_does_not_flash_errors_or_enable_start()
    {
        var vm = BareModel();
        Assert.Null(vm.AdapterError);
        Assert.Null(vm.ProfileError);
        Assert.False(vm.StartSelectedTestCommand.CanExecute(null));
    }

    [Fact]
    public void Adapters_notify_for_checkboxes_and_collection_changes_but_not_for_detached_items()
    {
        var vm = ReadyModel();
        var notifications = new List<string?>();
        vm.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);
        var old = vm.AdapterSelectionItems;
        var adapter = old.Single();
        Assert.Equal(1, vm.SelectedAdapterCount);
        Assert.True(vm.StartSelectedTestCommand.CanExecute(null));
        adapter.IsSelected = false;
        Assert.Equal(0, vm.SelectedAdapterCount);
        Assert.Equal(LocalizationService.Get("Launch_SelectAdapter"), vm.AdapterError);
        Assert.Contains(nameof(vm.SelectedAdapterCount), notifications);
        Assert.Contains(nameof(vm.AdapterError), notifications);
        Assert.False(vm.StartSelectedTestCommand.CanExecute(null));

        vm.AdapterSelectionItems = [];
        Assert.Equal(LocalizationService.Get("Launch_NoAdapters"), vm.AdapterError);
        notifications.Clear();
        adapter.IsSelected = true;
        old.Add(new AdapterSelectionItem());
        Assert.Empty(notifications);

        vm.AdapterSelectionItems.Add(adapter);
        Assert.True(vm.StartSelectedTestCommand.CanExecute(null));
        Assert.Null(vm.AdapterError);
        vm.AdapterSelectionItems.Clear();
        notifications.Clear();
        adapter.IsSelected = false;
        Assert.Empty(notifications);
        Assert.False(vm.StartSelectedTestCommand.CanExecute(null));
    }

    [Fact]
    public void Selection_routes_to_the_existing_commands_and_obeys_single_sided_fallback()
    {
        var vm = ReadyModel();
        Assert.Same(vm.StartDownloadTestCommand, vm.GetStartCommand(vm.SelectedMode));
        vm.SelectedMode = TestMode.Upload;
        Assert.Same(vm.StartUploadTestCommand, vm.GetStartCommand(vm.SelectedMode));
        Assert.Equal(LocalizationService.Get("Launch_NoUpload"), vm.ProfileError);
        Assert.False(vm.StartSelectedTestCommand.CanExecute(null));
        vm.SelectedMode = TestMode.Full;
        Assert.Same(vm.StartFullTestCommand, vm.GetStartCommand(vm.SelectedMode));
        Assert.Null(vm.ProfileError);
        Assert.True(vm.StartSelectedTestCommand.CanExecute(null));
        vm.UrlSelectionItems.Single().IsSelected = false;
        Assert.Equal(LocalizationService.Get("Launch_NoUrls"), vm.ProfileError);
        Assert.False(vm.StartSelectedTestCommand.CanExecute(null));
        vm.SelectedProfile = new SpeedTestProfile { UploadUrls = ["https://upload.example/"] };
        Assert.Null(vm.ProfileError);
        Assert.True(vm.StartSelectedTestCommand.CanExecute(null));
        vm.SelectedMode = TestMode.Download;
        Assert.Equal(LocalizationService.Get("Launch_NoDownload"), vm.ProfileError);
        vm.SelectedProfile = null;
        Assert.Equal(LocalizationService.Get("Launch_SelectProfile"), vm.ProfileError);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelling_preparation_never_starts_or_persists_a_test_even_if_preparation_finishes(bool fromApi)
    {
        var vm = ReadyModel();
        var states = new List<bool>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.IsBusy)) states.Add(vm.IsBusy); };
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = default;
        var preparing = vm.PrepareAndStartAsync(1, TestMode.Download, ct => { token = ct; return done.Task; });
        Assert.True(vm.IsBusy);
        Assert.True(vm.IsTestStartPending);
        Assert.False(vm.IsTesting);
        Assert.False(vm.StartSelectedTestCommand.CanExecute(null));
        Assert.False(await vm.PrepareAndStartAsync(1, TestMode.Upload, _ => throw new InvalidOperationException("duplicate")));
        if (fromApi) vm.RequestTestStopForTest();
        else vm.CancelTestCommand.Execute(null);
        Assert.True(token.IsCancellationRequested);
        done.SetResult(); // 模拟服务忽略取消并正常返回最后一帧进度。
        Assert.False(await preparing);
        Assert.False(vm.IsTesting);
        Assert.False(vm.IsBusy);
        Assert.False(vm.HasRecentResult);
        Assert.Equal(LocalizationService.Get("Launch_Cancelled"), vm.StatusText);
        Assert.Equal(new[] { true, false }, states);
        Assert.True(vm.StartSelectedTestCommand.CanExecute(null));
    }

    [Fact]
    public async Task Api_validation_failure_releases_the_marker_without_waiting_for_a_later_test()
    {
        var vm = ReadyModel();
        var rejected = vm.StartApiCommandAsync(() => Task.CompletedTask, default);
        Assert.Equal(WebTestStartOutcome.DidNotStart, await rejected.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.False(vm.ConsumeApiInitiatedTest());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Api_confirmation_belongs_to_one_preparation_even_when_cancellation_is_ignored(bool cancelRequest)
    {
        var vm = ReadyModel();
        using var cts = new CancellationTokenSource();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>? preparation = null;
        var confirmation = vm.StartApiCommandAsync(() => preparation = vm.PrepareAndStartAsync(1,
            TestMode.Download, _ => done.Task, (_, _) => vm.IsTesting = true), cts.Token);
        Assert.True(MainWindow.CanCancelFromTray(vm));
        Assert.False(confirmation.IsCompleted);
        Assert.Equal(WebTestStartOutcome.AlreadyRunning, await vm.StartApiCommandAsync(() => Task.CompletedTask, default));
        if (cancelRequest) cts.Cancel(); else vm.RequestTestStopForTest();
        Assert.Equal(WebTestStartOutcome.DidNotStart, await confirmation.WaitAsync(TimeSpan.FromSeconds(2)));
        done.SetResult();
        Assert.False(await preparation!);
        Assert.False(MainWindow.CanCancelFromTray(vm));
        Assert.False(vm.ConsumeApiInitiatedTest());

        var next = vm.StartApiCommandAsync(() => vm.PrepareAndStartAsync(1, TestMode.Download,
            _ => Task.CompletedTask, (_, _) => vm.IsTesting = true), default);
        Assert.Equal(WebTestStartOutcome.RunningConfirmed, await next.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(vm.ConsumeApiInitiatedTest());
        Assert.False(vm.ConsumeApiInitiatedTest());
    }

    [Fact]
    public async Task Preparation_failure_releases_the_launch_action_and_keeps_running_false()
    {
        var vm = ReadyModel();
        var started = await vm.PrepareAndStartAsync(1, TestMode.Download,
            _ => throw new InvalidOperationException("offline"));
        Assert.False(started);
        Assert.False(vm.IsTesting);
        Assert.False(vm.IsBusy);
        Assert.True(vm.StartSelectedTestCommand.CanExecute(null));
        Assert.Equal(string.Format(LocalizationService.Get("Launch_StartFailed"), "offline"), vm.StatusText);
    }

    [Fact]
    public void The_home_action_is_not_available_from_another_page_or_while_running()
    {
        var vm = ReadyModel();
        vm.CurrentPage = new object();
        Assert.False(vm.StartSelectedTestCommand.CanExecute(null));
        vm.CurrentPage = null;
        vm.IsTesting = true;
        Assert.True(vm.IsBusy);
        Assert.False(vm.StartSelectedTestCommand.CanExecute(null));
        vm.IsTesting = false;
        Assert.True(vm.StartSelectedTestCommand.CanExecute(null));
    }

    [Fact]
    public void Preparation_dialog_has_keyboard_cancellation_and_matched_bilingual_strings()
    {
        var view = XDocument.Parse(ReadmeAssertions.ReadSourceFile(Path.Combine("Views", "PreparingWindow.xaml")));
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var cancel = Assert.Single(view.Descendants(wpf + "Button"), button => (string?)button.Attribute("IsCancel") == "True");
        Assert.Equal("Cancel_Click", (string?)cancel.Attribute("Click"));
        Assert.Single(view.Descendants(wpf + "ProgressBar"));
        string[] Keys(string locale) => XDocument.Parse(ReadmeAssertions.ReadSourceFile(
            Path.Combine("Languages", "Launcher", locale + ".xaml"))).Root!.Elements()
            .Where(item => !string.IsNullOrWhiteSpace(item.Value)).Select(item => (string)item.Attribute(xaml + "Key")!).Order().ToArray();
        var keys = Keys("zh-CN");
        Assert.Contains("Launch_Cancelled", keys);
        Assert.Contains("Launch_Ready", keys);
        Assert.Equal(keys, Keys("en-US"));
    }
}
