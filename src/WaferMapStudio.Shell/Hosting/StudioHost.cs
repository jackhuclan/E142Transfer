using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace WaferMapStudio.Shell.Hosting;

/// <summary>
/// 两个独立入口共用的宿主生命周期：构建/启动 Host、按类型解析服务、优雅停机。
/// 入口类只需传入自己的 DI 注册表，并从容器取出自己的主窗口，
/// 从而把 Host 装配的样板代码收敛到共享模块，避免两个入口各写一份。
/// </summary>
public sealed class StudioHost : IDisposable
{
    private IHost? _host;

    /// <summary>用入口提供的注册表构建并启动宿主（顺序无关，依赖由容器解析）。</summary>
    public void Start(Action<IServiceCollection> configureServices)
    {
        ArgumentNullException.ThrowIfNull(configureServices);

        var builder = Host.CreateApplicationBuilder();
        configureServices(builder.Services);

        _host = builder.Build();
        _host.Start();
    }

    /// <summary>从容器解析入口主窗口（每个宿主只注册自己的主窗口类型）。</summary>
    public T Resolve<T>() where T : notnull
    {
        if (_host is null)
        {
            throw new InvalidOperationException("宿主尚未启动，无法解析服务。");
        }

        return _host.Services.GetRequiredService<T>();
    }

    /// <summary>停止并释放宿主；超时 2 秒，避免退出时卡住。</summary>
    public void Dispose()
    {
        if (_host is null)
        {
            return;
        }

        _host.StopAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        _host.Dispose();
        _host = null;
    }
}
