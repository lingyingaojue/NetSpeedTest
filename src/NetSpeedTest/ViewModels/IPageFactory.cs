namespace NetSpeedTest.ViewModels;

/// <summary>
/// 子页面（页面 ViewModel）工厂（P1-5）：MainViewModel 打开页面时按需创建，
/// 这样它就不必持有 <c>IServiceProvider</c> 去服务定位。
/// 实现方在构造时不得解析任何页面，必须拖到对应方法被调用时才创建。
/// </summary>
public interface IPageFactory
{
    HistoryViewModel CreateHistory();

    SettingsViewModel CreateSettings();

    WebServerViewModel CreateWebServer();

    MoreViewModel CreateMore();

    ProfileViewModel CreateProfile();
}
