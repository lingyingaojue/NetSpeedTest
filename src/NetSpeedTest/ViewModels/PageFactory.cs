using System;
using Microsoft.Extensions.DependencyInjection;

namespace NetSpeedTest.ViewModels;

/// <summary>
/// <see cref="IPageFactory"/> 的默认实现：完全惰性，构造时不解析任何页面，
/// 只有对应 <c>Create*</c> 被调用时才从 DI 容器取一次（页面注册为 Transient，每次打开都是新实例）。
/// </summary>
public sealed class PageFactory : IPageFactory
{
    private readonly IServiceProvider _services;

    public PageFactory(IServiceProvider services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    public HistoryViewModel CreateHistory() => _services.GetRequiredService<HistoryViewModel>();

    public SettingsViewModel CreateSettings() => _services.GetRequiredService<SettingsViewModel>();

    public WebServerViewModel CreateWebServer() => _services.GetRequiredService<WebServerViewModel>();

    public MoreViewModel CreateMore() => _services.GetRequiredService<MoreViewModel>();

    public ProfileViewModel CreateProfile() => _services.GetRequiredService<ProfileViewModel>();
}
