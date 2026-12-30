using System.IO;
using System.Windows.Controls;
using System.Xml.Linq;
using NetSpeedTest.Views;
using Microsoft.Data.Sqlite;
using NetSpeedTest.Models;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class ProfileEditorTests
{
    [Fact]
    public void Name_field_edits_a_draft_until_save_is_clicked()
    {
        var root = XDocument.Parse(ReadmeAssertions.ReadSourceFile(Path.Combine("Views", "ProfileConfigWindow.xaml")));
        Assert.Single(root.Descendants(), e =>
            (string?)e.Attribute("Text") == "{Binding ProfileName, UpdateSourceTrigger=PropertyChanged}");
    }

    [Fact]
    public void Replacing_the_list_preserves_selection_when_the_view_clears_it_during_rebinding()
    {
        using var ctx = new WebApiTestContext();
        var vm = new ProfileViewModel(ctx.Profiles);
        var selectedId = vm.SelectedProfile!.Id;
        ctx.Profiles.SaveProfile(new SpeedTestProfile { Name = "new" });
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.Profiles)) vm.SelectedProfile = null;
        };
        vm.LoadProfiles();
        Assert.Equal(selectedId, vm.SelectedProfile?.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Failed_edit_keeps_saved_data_selection_and_drafts_for_retry(bool download)
    {
        using var ctx = new WebApiTestContext();
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(ctx.Temp.Path, "api.db"), Pooling = false }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TRIGGER fail_edit BEFORE UPDATE ON SpeedTestProfiles
            BEGIN SELECT RAISE(ABORT, 'save failed'); END;
            """;
        cmd.ExecuteNonQuery();
        var errors = new List<string>();
        var vm = new ProfileViewModel(ctx.Profiles) { ReportSaveError = errors.Add };
        var old = vm.SelectedProfile!;
        var name = old.Name;
        const string url = "https://192.0.2.10/test";
        vm.ProfileName = "  新名称  ";
        vm.SaveProfileNameCommand.Execute(old);
        Assert.Equal(name, vm.SelectedProfile?.Name);
        Assert.Equal("  新名称  ", vm.ProfileName);
        if (download) vm.NewDownloadUrl = url;
        else vm.NewUploadUrl = url;
        var add = download ? vm.AddDownloadUrlCommand : vm.AddUploadUrlCommand;
        var remove = download ? vm.RemoveDownloadUrlCommand : vm.RemoveUploadUrlCommand;
        List<string> Urls(SpeedTestProfile p) => download ? p.DownloadUrls : p.UploadUrls;
        var initial = Urls(old).ToArray();
        add.Execute(old);
        remove.Execute(initial[0]);
        Assert.Equal(3, errors.Count);
        Assert.Equal(url, download ? vm.NewDownloadUrl : vm.NewUploadUrl);
        Assert.Equal(initial, Urls(vm.SelectedProfile!));
        Assert.Equal(initial, Urls(Assert.Single(ctx.Profiles.GetAllProfiles())));

        cmd.CommandText = "DROP TRIGGER fail_edit";
        cmd.ExecuteNonQuery();
        add.Execute(vm.SelectedProfile);
        Assert.Contains(url, Urls(vm.SelectedProfile!));
        Assert.Equal("", download ? vm.NewDownloadUrl : vm.NewUploadUrl);
        // 保存地址不应顺带提交或丢弃尚未确认的名称。
        Assert.Equal("  新名称  ", vm.ProfileName);
        Assert.Equal(name, Assert.Single(ctx.Profiles.GetAllProfiles()).Name);
        vm.SaveProfileNameCommand.Execute(vm.SelectedProfile);
        Assert.Equal("新名称", vm.ProfileName);
        Assert.Equal("新名称", Assert.Single(vm.Profiles).Name);
        remove.Execute(url);
        Assert.Equal(old.Id, vm.SelectedProfile!.Id);
        Assert.Equal(initial, Urls(vm.SelectedProfile));
        Assert.Equal("新名称", Assert.Single(ctx.Profiles.GetAllProfiles()).Name);
        Assert.Equal(3, errors.Count);
    }

    [Fact]
    public void Blank_name_is_rejected_and_switching_profiles_updates_the_name_field()
    {
        using var ctx = new WebApiTestContext();
        var errors = new List<string>();
        var vm = new ProfileViewModel(ctx.Profiles) { ReportSaveError = errors.Add };
        var original = vm.SelectedProfile!;
        vm.ProfileName = "   ";
        vm.SaveProfileNameCommand.Execute(original);
        Assert.Single(errors);
        Assert.Equal(original.Name, Assert.Single(ctx.Profiles.GetAllProfiles()).Name);
        vm.CreateProfileCommand.Execute(null);
        Assert.NotEqual(original.Id, vm.SelectedProfile!.Id);
        Assert.Equal(vm.SelectedProfile.Name, vm.ProfileName);
        vm.SelectedProfile = vm.Profiles.Single(p => p.Id == original.Id);
        Assert.Equal(original.Name, vm.ProfileName);
    }
}

public partial class ThemeIntegrationTests
{
    [Fact]
    public void Real_profile_editor_keeps_selection_and_draft_across_address_edits()
    {
        using var ctx = new WebApiTestContext();
        _wpf.Run(() =>
        {
            var vm = new ProfileViewModel(ctx.Profiles) { ReportSaveError = Assert.Fail };
            var page = new ProfileConfigPage { DataContext = vm };
            ArrangeManagementPage(page);
            var list = Assert.Single(FindVisualChildren<ListBox>(page));
            var id = vm.SelectedProfile!.Id;
            TextBox Field(string name) => Assert.Single(FindVisualChildren<TextBox>(page),
                t => t.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path == name);
            void Invoke(System.Windows.Input.ICommand command)
            {
                var button = Assert.Single(FindVisualChildren<Button>(page), b => b.Command == command);
                Assert.True(button.IsEnabled);
                Assert.Equal(vm.SelectedProfile, button.CommandParameter);
                command.Execute(button.CommandParameter);
                ArrangeManagementPage(page);
                Assert.Same(vm.SelectedProfile, list.SelectedItem);
                Assert.Equal(id, vm.SelectedProfile?.Id);
            }

            const string url = "https://192.0.2.25/qa";
            Field("ProfileName").SetCurrentValue(TextBox.TextProperty, "测试名称");
            Field("NewDownloadUrl").SetCurrentValue(TextBox.TextProperty, url);
            Invoke(vm.AddDownloadUrlCommand);
            Assert.Contains(url, vm.SelectedProfile!.DownloadUrls);
            Assert.Equal("测试名称", Field("ProfileName").Text);
            Assert.NotEqual("测试名称", Assert.Single(ctx.Profiles.GetAllProfiles()).Name);
            Invoke(vm.SaveProfileNameCommand);
            Assert.Equal("测试名称", Assert.Single(ctx.Profiles.GetAllProfiles()).Name);
            Assert.Contains(FindVisualChildren<TextBlock>(list), label => label.Text == "测试名称");
        });
    }
}
