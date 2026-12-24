using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Studio;

public partial class WelcomeWindow : Window
{
    private readonly DesktopSetupPreferences preferences;
    private CancellationTokenSource? active;
    private string? checkedKey;
    private RouterModelCatalog? modelCatalog;
    internal RouterModelCatalog? VerifiedCatalog => modelCatalog;
    private bool closed;
    internal string VerifiedKey { get; private set; } = "";

    public WelcomeWindow() : this(new DesktopSetupPreferences()) { }

    internal WelcomeWindow(DesktopSetupPreferences preferences)
    {
        this.preferences = preferences;
        InitializeComponent();
        MaxHeight = Math.Min(MaxHeight, SystemParameters.WorkArea.Height - 24);
        MinHeight = Math.Min(MinHeight, MaxHeight);
        SourceInitialized += (_, _) => StudioWindow.DarkCaption(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        Loaded += Restore;
        Closed += (_, _) => { closed = true; active?.Cancel(); Secret.Clear(); checkedKey = null; };
    }

    private async void Restore(object sender, RoutedEventArgs e)
    {
        Loaded -= Restore;
        if (preferences.TermsAccepted) await RunAsync(LoadSettings);
        else AcceptButton.Focus();
    }

    private async void AcceptTerms(object sender, RoutedEventArgs e)
    {
        await RunAsync(async cancellation =>
        {
            preferences.AcceptTerms();
            await LoadSettings(cancellation);
        });
    }

    private async Task LoadSettings(CancellationToken cancellation)
    {
        SwitchStep(KeyStep);
        Secret.Password = preferences.LoadKey();
        Remember.IsChecked = Secret.Password.Length > 0;
        LoginStatus.Text = "";
        if (Secret.Password.Length == 0) { Secret.Focus(); return; }
        await CheckProvider(Secret.Password, true, cancellation);
    }

    private async void VerifyKey(object sender, RoutedEventArgs e) =>
        await RunAsync(cancellation => CheckProvider(Secret.Password.Trim(), false, cancellation));

    private async Task CheckProvider(string key, bool autoOpen, CancellationToken cancellation)
    {
        if (key.Any(c => c < 33 || c > 126))
        {
            LoginStatus.Text = "Paste only the OpenRouter key, without spaces or line breaks.";
            return;
        }
        if (key.Length == 0)
        {
            LoginStatus.Text = "Enter your OpenRouter API key.";
            return;
        }
        LoginStatus.Text = "Verifying your key and loading models from OpenRouter…";
        await RouterAccess.Verify(key).WaitAsync(cancellation);
        var catalog = new RouterModelCatalog(await RouterAccess.Models(key).WaitAsync(cancellation));
        if (!catalog.HasBuildModels) throw new IOException("OpenRouter did not list models that support Build for this key.");

        var previous = preferences.ReadModels();
        checkedKey = key;
        modelCatalog = catalog;
        BrowseAllModels.IsChecked = false;
        CatalogSearchRow.Visibility = Visibility.Collapsed;
        CatalogSearch.Clear();
        UpdateModelOptions(catalog.CanUse(previous.Chat, build: false) ? previous.Chat : "",
            catalog.CanUse(previous.Build, build: true) ? previous.Build : "");
        SwitchStep(ModelsStep);
        LoginStatus.Text = "";
        if (autoOpen && catalog.Validate(ModelPicker.Selection(ChatChoice, BuildChoice)) == null)
            FinishSetup();
        else ChatChoice.Focus();
    }

    private void BrowseModels(object sender, RoutedEventArgs e)
    {
        bool browseAll = BrowseAllModels.IsChecked == true;
        CatalogSearchRow.Visibility = browseAll ? Visibility.Visible : Visibility.Collapsed;
        UpdateModelOptions();
        if (browseAll) CatalogSearch.Focus();
    }

    private void FilterModels(object sender, TextChangedEventArgs e) => UpdateModelOptions();

    private void UpdateModelOptions(string? currentChat = null, string? currentBuild = null)
    {
        if (modelCatalog == null) return;
        bool browseAll = BrowseAllModels.IsChecked == true;
        var chat = modelCatalog.Options(build: false, browseAll, CatalogSearch.Text);
        var build = modelCatalog.Options(build: true, browseAll, CatalogSearch.Text);
        ModelPicker.Update(ChatChoice, chat, currentChat);
        ModelPicker.Update(BuildChoice, build, currentBuild);
        CatalogHelp.Text = browseAll
            ? $"{chat.Length} Chat models · {build.Length} Build models"
            : "Recommended models for your key. Build requires tool calling.";
    }

    private void ChangeKey(object sender, RoutedEventArgs e)
    {
        if (active != null) return;
        checkedKey = null;
        modelCatalog = null;
        Secret.Clear();
        LoginStatus.Text = "";
        SwitchStep(KeyStep);
        Secret.Focus();
    }

    private async void Finish(object sender, RoutedEventArgs e) =>
        await RunAsync(_ =>
        {
            FinishSetup();
            return Task.CompletedTask;
        });

    private void FinishSetup()
    {
        if (checkedKey is not { } key || modelCatalog == null) return;
        var selection = ModelPicker.Selection(ChatChoice, BuildChoice);
        if (modelCatalog.Validate(selection) is { } problem) { LoginStatus.Text = problem; return; }
        preferences.SaveModels(selection);
        if (Remember.IsChecked == true) preferences.Remember(key); else preferences.ForgetKey();
        VerifiedKey = key;
        DialogResult = true;
    }

    private void SwitchStep(Panel step)
    {
        TermsStep.Visibility = step == TermsStep ? Visibility.Visible : Visibility.Collapsed;
        KeyStep.Visibility = step == KeyStep ? Visibility.Visible : Visibility.Collapsed;
        ModelsStep.Visibility = step == ModelsStep ? Visibility.Visible : Visibility.Collapsed;
        KeyButton.IsDefault = step == KeyStep;
        OpenButton.IsDefault = step == ModelsStep;
    }

    private async Task RunAsync(Func<CancellationToken, Task> work)
    {
        if (active != null) return;
        using var operation = new CancellationTokenSource();
        active = operation;
        AcceptButton.IsEnabled = KeyStep.IsEnabled = ModelsStep.IsEnabled = false;
        try { await work(operation.Token); }
        catch (OperationCanceledException) when (closed || operation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException or CryptographicException or JsonException or OperationCanceledException)
        {
            if (!closed) LoginStatus.Text = ex is IOException ? ex.Message : "Setup could not continue. Check the connection and try again.";
        }
        finally
        {
            active = null;
            if (!closed) AcceptButton.IsEnabled = KeyStep.IsEnabled = ModelsStep.IsEnabled = true;
        }
    }
}
