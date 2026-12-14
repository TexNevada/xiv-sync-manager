using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using XivSyncManager.Windows;

namespace XivSyncManager;

public sealed class Plugin : IAsyncDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static INotificationManager Notifications { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;

    private static DateTime nextAttentionNotification;
    internal static void NotifyAttention()
    {
        // A shared failure can affect many pairs at once; avoid a toast for every pair.
        if (DateTime.UtcNow < nextAttentionNotification) return;
        nextAttentionNotification = DateTime.UtcNow.AddSeconds(30);
        Notifications.AddNotification(new Notification
        {
            Title = "XIV Sync Manager",
            Content = "A sync needs attention. Open /syncmanager to review its status.",
            Type = NotificationType.Warning,
        });
    }

    private static DateTime nextInfoNotification;
    internal static void NotifyInfo(string message)
    {
        if (DateTime.UtcNow < nextInfoNotification) return;
        nextInfoNotification = DateTime.UtcNow.AddSeconds(30);
        Notifications.AddNotification(new Notification
        {
            Title = "XIV Sync Manager",
            Content = message,
            Type = NotificationType.Info,
        });
    }

    private const string CommandName = "/syncmanager";
    private const string CommandAlias = "/xsm";
    private readonly WindowSystem windows = new("XIV Sync Manager");
    private readonly MainWindow mainWindow;
    public Configuration Configuration { get; }
    public SyncCoordinator Coordinator { get; }

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new();
        Configuration.Priority = [.. (Configuration.Priority ?? []).Where(p => Enum.IsDefined(p)).Distinct()];
        Configuration.PreferredProviders ??= new(StringComparer.Ordinal);
        Configuration.SectionExpanded ??= new(StringComparer.Ordinal);
        Configuration.ManualPauses ??= new(StringComparer.Ordinal);
        Configuration.AutomaticExceptions ??= new(StringComparer.Ordinal);
        Configuration.ObservedCharacters ??= new(StringComparer.Ordinal);
        Configuration.CharacterIndexActivity ??= new(StringComparer.Ordinal);
        if (!Enum.IsDefined(Configuration.StaleIndexRetention)) Configuration.StaleIndexRetention = IndexRetention.None;
        Configuration.OwnedPauses ??= new(StringComparer.Ordinal);
        Configuration.DuplicateCharacters ??= new(StringComparer.Ordinal);
        Configuration.CharacterPauses ??= new(StringComparer.Ordinal);
        Configuration.LateMediaChanges ??= new(StringComparer.Ordinal);
        Configuration.LatePauseChanges ??= new(StringComparer.Ordinal);
        // Move the previous default to RoseQuartz once; keep other saved theme choices.
        if (!Enum.IsDefined(Configuration.Theme)
            || (Configuration.Version < 3 && Configuration.Theme == SyncTheme.ForestGreen))
            Configuration.Theme = SyncTheme.RoseQuartz;
        Configuration.Version = 3;
        foreach (var provider in XivSyncManager.Configuration.DefaultPriority)
            if (!Configuration.Priority.Contains(provider)) Configuration.Priority.Add(provider);

        Coordinator = new(Configuration);
        // Migrations and defaults are not restoration records; write them off the load path.
        if (!Coordinator.StartupSaved) Configuration.SaveBackground();
        mainWindow = new(this);
        windows.AddWindow(mainWindow);
        PluginInterface.UiBuilder.Draw += DrawWindows;
        PluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;
        PluginInterface.UiBuilder.OpenConfigUi += ToggleSettingsUi;
        Framework.Update += Coordinator.Update;
        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open XIV Sync Manager to manage duplicate characters, service priority, and themes.",
        });
        CommandManager.AddHandler(CommandAlias, new CommandInfo(OnCommand)
        {
            HelpMessage = "Alias for /syncmanager. Use /xsm config to open settings, /xsm selftest for a read-only capability check, /xsm dev for developer view.",
        });
        Log.Info("[Lifecycle] Loaded version {Version}; automatic management {Management}; {IndexedCharacters} indexed duplicates.",
            typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "unknown", Configuration.AutomaticManagement,
            Configuration.DuplicateCharacters.Count);
    }

    public Task LoadAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        Log.Info(Configuration.RestorePausesOnUnload
            ? "[Lifecycle] Unloading; requesting restoration of manager pauses."
            : "[Lifecycle] Unloading; leaving provider pauses in place.");
        await Framework.RunOnFrameworkThread(() =>
        {
            Framework.Update -= Coordinator.Update;
            PluginInterface.UiBuilder.Draw -= DrawWindows;
            PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;
            PluginInterface.UiBuilder.OpenConfigUi -= ToggleSettingsUi;
            CommandManager.RemoveHandler(CommandName);
            CommandManager.RemoveHandler(CommandAlias);
            windows.RemoveAllWindows();
            mainWindow.Dispose();
        }).ConfigureAwait(false);
        try { await Coordinator.StopAsync().ConfigureAwait(false); }
        catch (Exception exception) { Log.Warning(exception, "[Lifecycle] Cleanup failed; saved restoration records will be retried on reload."); }
        finally { await Configuration.FlushSavesAsync().ConfigureAwait(false); }
        Log.Info("[Lifecycle] Unloaded; {PendingRestorations} restoration records retained.", Configuration.OwnedPauses.Count);
    }

    private void DrawWindows()
    {
        if (!mainWindow.IsOpen) return;
        lock (Coordinator.SyncRoot)
        {
            using var theme = ThemeCatalog.Push(Configuration.Theme);
            windows.Draw();
        }
    }

    private void OnCommand(string command, string args)
    {
        var argument = args.Trim();
        if (argument.Equals("config", StringComparison.OrdinalIgnoreCase)) ToggleSettingsUi();
        else if (argument.Equals("selftest", StringComparison.OrdinalIgnoreCase)) RunSelfTest();
        else if (argument.Equals("dev", StringComparison.OrdinalIgnoreCase))
        {
            var developer = Configuration.ViewLevel != ViewLevel.Developer;
            Coordinator.SetViewLevel(developer ? ViewLevel.Developer : ViewLevel.Advanced);
            Chat.Print(developer ? "[XSM] Developer view on. Diagnostics are in Settings." : "[XSM] Developer view off.");
        }
        else ToggleMainUi();
    }

    private void RunSelfTest()
    {
        var checks = Coordinator.RunSelfTest();
        Chat.Print("[XSM] Self-test (read-only; nothing is paused or changed):");
        foreach (var check in checks.Where(c => c.Result != SelfTestResult.Pass)) Chat.Print($"[XSM] {SelfTest.Format(check)}");
        Chat.Print($"[XSM] {checks.Count(c => c.Result == SelfTestResult.Pass)} passed, " +
            $"{checks.Count(c => c.Result == SelfTestResult.Warn)} warnings, {checks.Count(c => c.Result == SelfTestResult.Fail)} failed, " +
            $"{checks.Count(c => c.Result == SelfTestResult.Skip)} skipped. Full report: /xsm config → Diagnostics.");
        foreach (var check in checks) Log.Info("[SelfTest] {Check}", SelfTest.Format(check));
        mainWindow.ShowSelfTest(checks);
    }

    public void ToggleMainUi() => mainWindow.Toggle();

    public void ToggleSettingsUi()
    {
        if (mainWindow.IsOpen) mainWindow.IsOpen = false;
        else mainWindow.OpenSettings();
    }
}
