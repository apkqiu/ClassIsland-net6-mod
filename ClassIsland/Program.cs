using ClassIsland.Models;
using System;
using System.CommandLine.NamingConventionBinder;
using System.CommandLine;
using System.Threading;
using System.Threading.Tasks;
using ClassIsland;
using ClassIsland.Services;
using ClassIsland.Shared.IPC;
using ClassIsland.Shared.IPC.Abstractions.Services;
using dotnetCampus.Ipc.CompilerServices.GeneratedProxies;

Thread.CurrentThread.SetApartmentState(ApartmentState.Unknown);
Thread.CurrentThread.SetApartmentState(ApartmentState.STA);

AppDomain.CurrentDomain.UnhandledException += DiagnosticService.ProcessDomainUnhandledException;

var command = new RootCommand
{
    new Option<string>(["--updateReplaceTarget", "-urt"], "更新时要替换的文件"),
    new Option<string>(["--updateDeleteTarget", "-udt"], "更新完成要删除的文件"),
    new Option<string>(["--uri"], "启动时要导航到的Uri"),
    new Option<bool>(["--waitMutex", "-m"], "重复启动应用时，等待上一个实例退出而非直接退出应用。"),
    new Option<bool>(["--quiet", "-q"], "静默启动，启动时不显示Splash，并且启动后10秒内不显示任何通知。"),
    new Option<bool>(["-prevSessionMemoryKilled", "-psmk"], "上个会话因MLE结束。"),
    new Option<bool>(["-disableManagement", "-dm"], "在本次会话禁用集控。"),
    new Option<string>(["-externalPluginPath", "-epp"], "外部插件路径"),
    new Option<bool>(["--enableSentryDebug", "-esd"], "启用 Sentry 调试"),
    new Option<bool>(["--verbose", "-v"], "启用详细输出"),
    new Option<bool>(["--showOssWatermark", "-ossw"], "显示开源地址水印"),
    new Option<bool>(["--recovery", "-r"], "启动时进入恢复模式"),
    new Option<bool>(["--diagnostic", "-d"], "启用诊断模式"),
    new Option<bool>(["--safe", "-s"], "启用安全模式"),
};
command.Handler = CommandHandler.Create((ApplicationCommand c) => { App.ApplicationCommand = c; });
command.Invoke(args);

if (App.ApplicationCommand.Diagnostic)
{
    AllocConsole();
}

var mutex = new Mutex(true, "ClassIsland.Lock", out var createNew);

if (!createNew)
{
    if (App.ApplicationCommand.WaitMutex)
    {
        try
        {
            mutex?.WaitOne();
        }
        catch
        {
            // ignored
        }
    }
    else
    {
        if (!string.IsNullOrWhiteSpace(App.ApplicationCommand.Uri))
        {
            await ProcessUriNavigationAsync();
        }
    }
}

var app = new App()
{
    Mutex = mutex,
    IsMutexCreateNew = createNew,
    IsSentryEnabled = false
};
app.InitializeComponent();
app.Run();
return;
static async Task ProcessUriNavigationAsync()
{
    try
    {
        var client = new IpcClient();
        await client.Connect();
        var uriSc = client.Provider.CreateIpcProxy<IPublicUriNavigationService>(client.PeerProxy!);
        uriSc.Navigate(new Uri(App.ApplicationCommand.Uri));
        Environment.Exit(0);
    }
    catch
    {
        // ignored
    }
}