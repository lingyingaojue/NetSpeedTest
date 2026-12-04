using System;
using Microsoft.Extensions.DependencyInjection;
using NetSpeedTest.Services.Contracts;

namespace NetSpeedTest.Services.Factories;

/// <summary>
/// <see cref="ISpeedTestServiceFactory"/> 的默认实现：从 DI 容器取瞬时的 <see cref="SpeedTestService"/>。
/// 每次调用都拿到新实例，因此每次测速的引擎状态互不影响（与旧代码 GetRequiredService 行为一致）。
/// </summary>
public sealed class SpeedTestServiceFactory : ISpeedTestServiceFactory
{
    private readonly IServiceProvider _services;

    public SpeedTestServiceFactory(IServiceProvider services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    public SpeedTestService Create() => _services.GetRequiredService<SpeedTestService>();
}
