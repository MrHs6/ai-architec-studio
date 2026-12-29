using System.Windows;

namespace Studio;

internal sealed class StudioApplication : Application
{
    LauncherWindow? launcher;

    internal StudioApplication()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Appearance.Current.FollowWindows(this);
        Startup += (_, _) => OpenOnboarding();
        Exit += (_, _) => CloseWorkspace();
    }

    void OpenOnboarding()
    {
        var welcome = new WelcomeWindow();
        MainWindow = welcome;
        if (welcome.ShowDialog() != true)
        {
            Shutdown();
            return;
        }

        var workspace = new StudioWindow(welcome.VerifiedKey, welcome.VerifiedCatalog);
        workspace.KeyChangeRequested += () =>
        {
            CloseWorkspace();
            Dispatcher.InvokeAsync(OpenOnboarding);
        };
        launcher = new LauncherWindow(workspace, () =>
        {
            CloseWorkspace();
            Shutdown();
        });
        MainWindow = launcher;
        launcher.Show();
    }

    void CloseWorkspace()
    {
        var current = launcher;
        launcher = null;
        current?.CloseWorkspaceAndLauncher();
    }
}
