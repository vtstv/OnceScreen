// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using OnceScreen.App.ViewModels;
using OnceScreen.Core.Services;
using OnceScreen.App.Services;

namespace OnceScreen.App;

public partial class App : Application
{
    private ServiceProvider? _serviceProvider;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args is [UpdateInstaller.WorkerArgument, ..])
        {
            Shutdown(await UpdateInstaller.RunWorkerAsync(e.Args) ? 0 : 1);
            return;
        }

        ThemePalette.Start();

        var services = new ServiceCollection();
        ConfigureServices(services);
        _serviceProvider = services.BuildServiceProvider();

        var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        var mainViewModel = _serviceProvider.GetRequiredService<MainViewModel>();
        var settingsService = _serviceProvider.GetRequiredService<ISettingsService>();
        mainWindow.DataContext = mainViewModel;
        // The coordinator detaches itself when its owning window closes.
        _ = new UpdateDialogCoordinator(mainWindow, mainViewModel.Settings);
        await mainViewModel.InitializeAsync();
        mainWindow.AttachSettingsPersistence(settingsService, await settingsService.LoadAsync());
        mainWindow.Show();
        UpdateInstaller.NotifyReady(e.Args);
        _ = mainViewModel.Settings.CheckForUpdatesCommand.ExecuteAsync(null);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ThemePalette.Stop();
        _serviceProvider?.Dispose();
        base.OnExit(e);
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IProcessGuardService, ProcessGuardService>();
        services.AddSingleton<IGameDetectorService, GameDetectorService>();
        services.AddSingleton<IImageOptimizerService, ImageOptimizerService>();
        services.AddSingleton<IPhotoSlotService, PhotoSlotService>();
        services.AddSingleton<IBackupService, BackupService>();
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<IScreenReplacerService, ScreenReplacerService>();
        services.AddSingleton<IUpdateService, GitHubUpdateService>();
        services.AddSingleton<CollectionService>(_ => new CollectionService());
        services.AddSingleton<AppliedCollectionTracker>(_ => new AppliedCollectionTracker());
        services.AddSingleton<BatchScreenService>();

        services.AddSingleton<ReplacerViewModel>();
        services.AddSingleton<BackupsViewModel>();
        services.AddSingleton<CollectionsViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<AboutViewModel>();
        services.AddSingleton<MainViewModel>();

        services.AddSingleton<MainWindow>();
    }
}
