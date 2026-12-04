namespace NetSpeedTest.Services.Contracts;

/// <summary>
/// 测速引擎工厂（P1-5）：MainViewModel 每次测速要一个全新的 <see cref="SpeedTestService"/>，
/// 但不需要、也不应该持有整个 DI 容器。
/// </summary>
public interface ISpeedTestServiceFactory
{
    /// <summary>创建一次测速要用的引擎实例（组件注册为 Transient）。</summary>
    SpeedTestService Create();
}
