using System.Windows;
using Microsoft.AspNetCore.Builder;
using Microsoft.Web.WebView2.Core;
using SQLDiff.Api.Services;

namespace SQLDiff.Desktop;

public partial class MainWindow : Window
{
    private WebApplication? _webApp;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DesktopSession _session = new();
    private bool _shutdownComplete;
    private bool _closing;
    public MainWindow() { InitializeComponent(); Loaded += Initialize; }

    private async void Initialize(object sender, RoutedEventArgs e)
    {
        try
        {
            _webApp = SQLDiff.Api.Program.CreateWebApplication(Array.Empty<string>(), _session, noticesArchive: ThirdPartyNotices.Read());
            await _webApp.StartAsync(_lifetime.Token);
            var origin = _webApp.Urls.Single();
            var userData = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SQLDiff", "WebView2");
            var environment = await CoreWebView2Environment.CreateAsync(null, userData);
            await webView.EnsureCoreWebView2Async(environment);
            if (_closing) return;
            webView.CoreWebView2.Settings.AreDevToolsEnabled = false;
            webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            webView.CoreWebView2.Settings.IsPasswordAutosaveEnabled = false;
            webView.CoreWebView2.Settings.IsGeneralAutofillEnabled = false;
            webView.CoreWebView2.AddWebResourceRequestedFilter(origin + "/api/*", CoreWebView2WebResourceContext.All);
            webView.CoreWebView2.WebResourceRequested += (_, args) =>
            {
                if (Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var uri) && uri.GetLeftPart(UriPartial.Authority) == origin && uri.AbsolutePath.StartsWith("/api/", StringComparison.Ordinal))
                    args.Request.Headers.SetHeader(DesktopSession.Header, _session.Token);
            };
            webView.CoreWebView2.NavigationStarting += (_, args) =>
            {
                if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri) || uri.GetLeftPart(UriPartial.Authority) != origin) args.Cancel = true;
            };
            webView.CoreWebView2.NewWindowRequested += (_, args) => args.Handled = true;
            webView.Source = new Uri(origin);
            loadingOverlay.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception)
        {
            MessageBox.Show("SQLDiff could not start. Check the WebView2 runtime and application data permissions.", "SQLDiff startup", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
    }

    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_shutdownComplete) { base.OnClosing(e); return; }
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        _lifetime.Cancel();
        try
        {
            if (_webApp != null)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await _webApp.StopAsync(timeout.Token);
                await _webApp.DisposeAsync();
            }
        }
        catch (Exception) { MessageBox.Show("Shutdown did not complete cleanly. Review deployment history before retrying any migration.", "SQLDiff shutdown", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { webView.Dispose(); _lifetime.Dispose(); _shutdownComplete = true; Close(); }
    }
}
