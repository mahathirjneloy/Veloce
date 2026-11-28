using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Veloce
{
    public class BrowserTab : IDisposable
    {
        private static int _nextId = 1;

        public readonly int Id;
        private readonly MainForm _mainForm;
        private readonly CoreWebView2Environment _environment;
        private readonly AdBlocker _adBlocker;
        private readonly SecurityManager _securityManager;
        private readonly Settings _settings;
        private readonly WebView2 _webView;
        private readonly string _initialUrl;
        private readonly bool _isPrivate;

        private string _title = "New Tab";
        private string _currentUrl = "";
        private string _faviconUrl = "";
        private bool _isLoading;
        private bool _isPinned;
        private bool _isInitialized;
        private bool _isDisposed;
        private DateTime _backgroundSinceUtc = DateTime.MaxValue;

        // Tracks if the current navigation was an automatic http -> https upgrade
        private string _pendingHttpsUpgradeOriginalHttpUrl;
        private string _pendingHttpsUpgradeTargetHttpsUrl;

        public WebView2 Control
        {
            get { return _webView; }
        }

        public string Title
        {
            get { return string.IsNullOrEmpty(_title) ? "New Tab" : _title; }
        }

        public string CurrentUrl
        {
            get { return _currentUrl; }
        }

        public string FaviconUrl
        {
            get { return _faviconUrl ?? ""; }
        }

        public bool IsLoading
        {
            get { return _isLoading; }
        }

        public bool IsPinned
        {
            get { return _isPinned; }
            set { _isPinned = value; }
        }

        public bool IsPlayingAudio
        {
            get
            {
                try
                {
                    return _isInitialized && _webView.CoreWebView2 != null && _webView.CoreWebView2.IsDocumentPlayingAudio;
                }
                catch
                {
                    return false;
                }
            }
        }

        public bool IsMuted
        {
            get
            {
                try
                {
                    return _isInitialized && _webView.CoreWebView2 != null && _webView.CoreWebView2.IsMuted;
                }
                catch
                {
                    return false;
                }
            }
        }

        public bool CanGoBack
        {
            get
            {
                try
                {
                    return _isInitialized && _webView.CoreWebView2 != null && _webView.CoreWebView2.CanGoBack;
                }
                catch
                {
                    return false;
                }
            }
        }

        public bool CanGoForward
        {
            get
            {
                try
                {
                    return _isInitialized && _webView.CoreWebView2 != null && _webView.CoreWebView2.CanGoForward;
                }
                catch
                {
                    return false;
                }
            }
        }

        public BrowserTab(
            MainForm mainForm,
            CoreWebView2Environment environment,
            AdBlocker adBlocker,
            SecurityManager securityManager,
            Settings settings,
            string initialUrl,
            bool isPrivate,
            bool isPinned)
        {
            Id = _nextId++;
            _mainForm = mainForm;
            _environment = environment;
            _adBlocker = adBlocker;
            _securityManager = securityManager;
            _settings = settings;
            _isPrivate = isPrivate;
            _isPinned = isPinned;
            _initialUrl = string.IsNullOrWhiteSpace(initialUrl) ? MainForm.NewTabUrl : initialUrl;
            _currentUrl = _initialUrl;

            _webView = new WebView2();
            _webView.Dock = DockStyle.Fill;
            _webView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(27, 28, 31);
            _webView.AllowExternalDrop = false;
        }

        public async Task InitializeAsync()
        {
            try
            {
                if (_isPrivate)
                {
                    CoreWebView2ControllerOptions controllerOptions = _environment.CreateCoreWebView2ControllerOptions();
                    controllerOptions.IsInPrivateModeEnabled = true;
                    await _webView.EnsureCoreWebView2Async(_environment, controllerOptions);
                }
                else
                {
                    await _webView.EnsureCoreWebView2Async(_environment);
                }

                if (_isDisposed || _webView.CoreWebView2 == null)
                {
                    return;
                }

                _isInitialized = true;
                CoreWebView2 core = _webView.CoreWebView2;

                // Map local ui/ folder to https://app.browser/ and wallpaper folder to https://wallpaper.browser/
                string uiFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ui");
                if (Directory.Exists(uiFolder))
                {
                    core.SetVirtualHostNameToFolderMapping(
                        "app.browser",
                        uiFolder,
                        CoreWebView2HostResourceAccessKind.Allow);
                }

                string wallpaperFolder = Settings.GetWallpaperDirectory();
                if (Directory.Exists(wallpaperFolder))
                {
                    core.SetVirtualHostNameToFolderMapping(
                        "wallpaper.browser",
                        wallpaperFolder,
                        CoreWebView2HostResourceAccessKind.Allow);
                }

                // Apply security, tracking prevention, SmartScreen, GPC, and PDF toolbar settings
                await _securityManager.ApplyToWebViewAsync(core);

                // Initialize uBlock Origin Lite and fallback ad blocker
                await _adBlocker.EnsureInitializedAsync(core);
                _adBlocker.AttachToWebView(core);

                // Intercept keyboard shortcuts even when the web page has focus
                _webView.AcceleratorKeyPressed += OnAcceleratorKeyPressed;

                // Wire up browser events
                core.NavigationStarting += OnNavigationStarting;
                core.NavigationCompleted += OnNavigationCompleted;
                core.SourceChanged += OnSourceChanged;
                core.HistoryChanged += OnHistoryChanged;
                core.DocumentTitleChanged += OnDocumentTitleChanged;
                core.FaviconChanged += OnFaviconChanged;
                core.IsDocumentPlayingAudioChanged += OnAudioStateChanged;
                core.IsMutedChanged += OnAudioStateChanged;
                core.NewWindowRequested += OnNewWindowRequested;
                core.ContainsFullScreenElementChanged += OnContainsFullScreenElementChanged;
                core.DownloadStarting += OnDownloadStarting;
                core.ServerCertificateErrorDetected += OnServerCertificateErrorDetected;
                core.PermissionRequested += OnPermissionRequested;
                core.ContextMenuRequested += OnContextMenuRequested;
                core.WebMessageReceived += OnWebMessageReceived;

                Navigate(_initialUrl);
            }
            catch (Exception ex)
            {
                _mainForm.ShowStatusMessage("Tab initialization error: " + ex.Message);
            }
        }

        public void ApplyUpdatedSettings()
        {
            try
            {
                if (_isInitialized && _webView.CoreWebView2 != null)
                {
                    Task t = _securityManager.ApplyToWebViewAsync(_webView.CoreWebView2);
                }
            }
            catch
            {
            }
        }

        // Sends a JSON state message to internal pages (newtab.html, settings.html, warning.html)
        public void PostInternalJsonMessage(string json)
        {
            try
            {
                if (!_isInitialized || _webView == null || _webView.CoreWebView2 == null)
                {
                    return;
                }

                string src = _webView.CoreWebView2.Source ?? _currentUrl ?? "";
                if (src.StartsWith("https://app.browser/", StringComparison.OrdinalIgnoreCase))
                {
                    _webView.CoreWebView2.PostWebMessageAsJson(json);
                }
            }
            catch
            {
            }
        }

        // Navigates to a URL or searches with the selected search engine (Google, Yandex, Brave)
        public void Navigate(string rawInput)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(rawInput))
                {
                    return;
                }

                string targetUrl = ResolveInputToUrl(rawInput.Trim(), _settings);

                // Check HTTPS-First upgrade before navigating
                string upgradedUrl;
                string upgradeHost;
                if (_securityManager != null && _securityManager.ShouldUpgradeToHttps(targetUrl, out upgradedUrl, out upgradeHost))
                {
                    _pendingHttpsUpgradeOriginalHttpUrl = targetUrl;
                    _pendingHttpsUpgradeTargetHttpsUrl = upgradedUrl;
                    targetUrl = upgradedUrl;
                }
                else
                {
                    _pendingHttpsUpgradeOriginalHttpUrl = null;
                    _pendingHttpsUpgradeTargetHttpsUrl = null;
                }

                _currentUrl = targetUrl;

                if (_isInitialized && _webView.CoreWebView2 != null)
                {
                    _webView.CoreWebView2.Navigate(targetUrl);
                }
            }
            catch (Exception ex)
            {
                _mainForm.ShowStatusMessage("Navigation error: " + ex.Message);
            }
        }

        public static string ResolveInputToUrl(string input, Settings settings)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return MainForm.NewTabUrl;
            }

            // Local file path support (for Ctrl+O, drag-and-drop, or command-line PDF open)
            if (input.Length >= 3 && char.IsLetter(input[0]) && input[1] == ':' && (input[2] == '\\' || input[2] == '/') && File.Exists(input))
            {
                return new Uri(input).AbsoluteUri;
            }

            if (input.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                input.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                input.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) ||
                input.StartsWith("edge://", StringComparison.OrdinalIgnoreCase) ||
                input.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
                input.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                return input;
            }

            bool hasSpace = input.IndexOf(' ') >= 0;
            bool hasDot = input.IndexOf('.') > 0 && !input.EndsWith(".", StringComparison.Ordinal);
            bool isLocalhost = input.StartsWith("localhost", StringComparison.OrdinalIgnoreCase);

            IPAddress dummyIp;
            string hostPart = input;
            int slashIdx = hostPart.IndexOf('/');
            if (slashIdx > 0) hostPart = hostPart.Substring(0, slashIdx);
            int colonIdx = hostPart.IndexOf(':');
            if (colonIdx > 0) hostPart = hostPart.Substring(0, colonIdx);
            bool isIp = IPAddress.TryParse(hostPart, out dummyIp);

            if (!hasSpace && (hasDot || isLocalhost || isIp))
            {
                if (isLocalhost || isIp)
                {
                    return "http://" + input;
                }
                return "https://" + input;
            }

            if (settings != null)
            {
                return settings.GetSearchUrl(input);
            }

            return "https://www.google.com/search?q=" + Uri.EscapeDataString(input);
        }

        public void ToggleMute()
        {
            try
            {
                if (_isInitialized && _webView.CoreWebView2 != null)
                {
                    _webView.CoreWebView2.IsMuted = !_webView.CoreWebView2.IsMuted;
                    _mainForm.OnTabStateChanged(this);
                }
            }
            catch
            {
            }
        }

        public void OpenDevTools()
        {
            try
            {
                if (_isInitialized && _webView.CoreWebView2 != null)
                {
                    _webView.CoreWebView2.OpenDevToolsWindow();
                }
            }
            catch
            {
            }
        }

        public void OpenDefaultDownloadDialog()
        {
            try
            {
                if (_isInitialized && _webView.CoreWebView2 != null)
                {
                    _webView.CoreWebView2.OpenDefaultDownloadDialog();
                }
            }
            catch
            {
            }
        }

        public void GoBack()
        {
            try
            {
                if (CanGoBack)
                {
                    _webView.CoreWebView2.GoBack();
                }
            }
            catch
            {
            }
        }

        public void GoForward()
        {
            try
            {
                if (CanGoForward)
                {
                    _webView.CoreWebView2.GoForward();
                }
            }
            catch
            {
            }
        }

        public void Reload()
        {
            try
            {
                if (_isInitialized && _webView.CoreWebView2 != null)
                {
                    _webView.CoreWebView2.Reload();
                }
            }
            catch
            {
            }
        }

        public void Stop()
        {
            try
            {
                if (_isInitialized && _webView.CoreWebView2 != null)
                {
                    _webView.CoreWebView2.Stop();
                }
            }
            catch
            {
            }
        }

        public void AdjustZoom(double delta)
        {
            try
            {
                if (!_isInitialized || _webView == null)
                {
                    return;
                }

                double next = Math.Round(_webView.ZoomFactor + delta, 2);
                if (next < 0.25) next = 0.25;
                else if (next > 5.0) next = 5.0;

                _webView.ZoomFactor = next;
                _mainForm.ShowStatusMessage("Zoom: " + (int)Math.Round(next * 100) + "%");
            }
            catch
            {
            }
        }

        public void ResetZoom()
        {
            try
            {
                if (_isInitialized && _webView != null)
                {
                    _webView.ZoomFactor = 1.0;
                    _mainForm.ShowStatusMessage("Zoom: 100%");
                }
            }
            catch
            {
            }
        }

        public async Task ClearBrowsingDataAsync(string scope)
        {
            try
            {
                if (!_isInitialized || _webView.CoreWebView2 == null || _webView.CoreWebView2.Profile == null)
                {
                    return;
                }

                CoreWebView2Profile profile = _webView.CoreWebView2.Profile;
                if (string.Equals(scope, "cookies", StringComparison.OrdinalIgnoreCase))
                {
                    await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.Cookies);
                }
                else if (string.Equals(scope, "cache", StringComparison.OrdinalIgnoreCase))
                {
                    await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage);
                }
                else if (string.Equals(scope, "history", StringComparison.OrdinalIgnoreCase))
                {
                    await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.BrowsingHistory | CoreWebView2BrowsingDataKinds.DownloadHistory);
                }
                else if (string.Equals(scope, "cookies_cache", StringComparison.OrdinalIgnoreCase))
                {
                    await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.Cookies | CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage);
                }
                else
                {
                    await profile.ClearBrowsingDataAsync();
                }

                _mainForm.ShowStatusMessage("Browsing data cleared.");
            }
            catch (Exception ex)
            {
                _mainForm.ShowStatusMessage("Clear data error: " + ex.Message);
            }
        }

        public void SetActiveState(bool isActive)
        {
            try
            {
                if (isActive)
                {
                    _backgroundSinceUtc = DateTime.MaxValue;
                    if (_isInitialized && _webView.CoreWebView2 != null && _webView.CoreWebView2.IsSuspended)
                    {
                        _webView.CoreWebView2.Resume();
                    }
                }
                else
                {
                    if (_backgroundSinceUtc == DateTime.MaxValue)
                    {
                        _backgroundSinceUtc = DateTime.UtcNow;
                    }
                }
            }
            catch
            {
            }
        }

        // Suspends background tabs after 5 minutes of inactivity (skips tabs playing audio and pinned tabs)
        public async Task CheckAndSuspendIfIdleAsync()
        {
            try
            {
                if (_isPinned || !_isInitialized || _webView == null || _webView.CoreWebView2 == null)
                {
                    return;
                }

                CoreWebView2 core = _webView.CoreWebView2;
                if (core.IsSuspended || core.IsDocumentPlayingAudio)
                {
                    return;
                }

                if (_backgroundSinceUtc != DateTime.MaxValue &&
                    (DateTime.UtcNow - _backgroundSinceUtc).TotalMinutes >= 5.0)
                {
                    await core.TrySuspendAsync();
                }
            }
            catch
            {
            }
        }

        private void OnAcceleratorKeyPressed(object sender, CoreWebView2AcceleratorKeyPressedEventArgs e)
        {
            try
            {
                if (e == null)
                {
                    return;
                }

                if (e.KeyEventKind == CoreWebView2KeyEventKind.KeyDown ||
                    e.KeyEventKind == CoreWebView2KeyEventKind.SystemKeyDown)
                {
                    Keys keyData = (Keys)e.VirtualKey;
                    if ((Control.ModifierKeys & Keys.Control) == Keys.Control)
                        keyData |= Keys.Control;
                    if ((Control.ModifierKeys & Keys.Shift) == Keys.Shift)
                        keyData |= Keys.Shift;
                    if ((Control.ModifierKeys & Keys.Alt) == Keys.Alt)
                        keyData |= Keys.Alt;

                    if (_mainForm.HandleBrowserShortcut(keyData))
                    {
                        e.Handled = true;
                    }
                }
            }
            catch
            {
            }
        }

        private void OnNavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            try
            {
                if (e == null || string.IsNullOrEmpty(e.Uri))
                {
                    return;
                }

                // HTTPS-First upgrade check for clicked http:// links
                string upgradedUrl;
                string upgradeHost;
                if (_securityManager != null && _securityManager.ShouldUpgradeToHttps(e.Uri, out upgradedUrl, out upgradeHost))
                {
                    e.Cancel = true;
                    _pendingHttpsUpgradeOriginalHttpUrl = e.Uri;
                    _pendingHttpsUpgradeTargetHttpsUrl = upgradedUrl;
                    _currentUrl = upgradedUrl;
                    _webView.CoreWebView2.Navigate(upgradedUrl);
                    return;
                }

                _isLoading = true;
                _currentUrl = e.Uri;
                _mainForm.OnTabStateChanged(this);
            }
            catch
            {
            }
        }

        private void OnNavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            try
            {
                _isLoading = false;
                if (_webView.CoreWebView2 != null && !string.IsNullOrEmpty(_webView.CoreWebView2.Source))
                {
                    _currentUrl = _webView.CoreWebView2.Source;
                }

                // Check if an automatic HTTPS-First upgrade failed due to connection or SSL lack of support
                if (e != null && !e.IsSuccess && !string.IsNullOrEmpty(_pendingHttpsUpgradeOriginalHttpUrl))
                {
                    if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    {
                        string originalHttp = _pendingHttpsUpgradeOriginalHttpUrl;
                        _pendingHttpsUpgradeOriginalHttpUrl = null;
                        _pendingHttpsUpgradeTargetHttpsUrl = null;
                        ShowSecurityWarningPage("http", originalHttp, e.WebErrorStatus.ToString());
                        return;
                    }
                }

                _pendingHttpsUpgradeOriginalHttpUrl = null;
                _pendingHttpsUpgradeTargetHttpsUrl = null;

                // Push current settings to internal pages as soon as they finish loading
                if (_currentUrl != null && _currentUrl.StartsWith("https://app.browser/", StringComparison.OrdinalIgnoreCase))
                {
                    _mainForm.BroadcastSettingsToTab(this);
                }

                _mainForm.OnTabStateChanged(this);
            }
            catch
            {
            }
        }

        // Strict certificate handling: NEVER allow invalid certificates automatically
        private void OnServerCertificateErrorDetected(object sender, CoreWebView2ServerCertificateErrorDetectedEventArgs e)
        {
            try
            {
                if (e == null)
                {
                    return;
                }

                string requestUrl = e.RequestUri ?? _currentUrl ?? "";
                Uri uri;
                string host = "";
                if (Uri.TryCreate(requestUrl, UriKind.Absolute, out uri))
                {
                    host = uri.Host;
                }

                if (_securityManager != null && !string.IsNullOrEmpty(host) && _securityManager.IsCertificateErrorAllowedForHost(host))
                {
                    e.Action = CoreWebView2ServerCertificateErrorAction.AlwaysAllow;
                    return;
                }

                // Always cancel invalid certificates and show ui/warning.html
                e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
                _pendingHttpsUpgradeOriginalHttpUrl = null;
                _pendingHttpsUpgradeTargetHttpsUrl = null;

                string statusText = e.ErrorStatus.ToString();
                _mainForm.BeginInvoke(new Action(delegate
                {
                    ShowSecurityWarningPage("cert", requestUrl, statusText);
                }));
            }
            catch
            {
            }
        }

        private void ShowSecurityWarningPage(string kind, string targetUrl, string reason)
        {
            try
            {
                string host = "";
                Uri u;
                if (Uri.TryCreate(targetUrl, UriKind.Absolute, out u))
                {
                    host = u.Host;
                }

                string warnUrl = "https://app.browser/warning.html?kind=" + Uri.EscapeDataString(kind ?? "http") +
                                 "&url=" + Uri.EscapeDataString(targetUrl ?? "") +
                                 "&host=" + Uri.EscapeDataString(host ?? "") +
                                 "&error=" + Uri.EscapeDataString(reason ?? "");

                _currentUrl = warnUrl;
                if (_isInitialized && _webView.CoreWebView2 != null)
                {
                    _webView.CoreWebView2.Navigate(warnUrl);
                }
            }
            catch
            {
            }
        }

        private void OnPermissionRequested(object sender, CoreWebView2PermissionRequestedEventArgs e)
        {
            try
            {
                if (e == null)
                {
                    return;
                }

                string host = "";
                Uri uri;
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out uri))
                {
                    host = uri.Host;
                }

                // Allow our internal UI pages automatically
                if (string.Equals(host, "app.browser", StringComparison.OrdinalIgnoreCase))
                {
                    e.State = CoreWebView2PermissionState.Allow;
                    return;
                }

                string permKey = SecurityManager.MapPermissionKindToKey(e.PermissionKind);
                string savedDecision = (_settings != null) ? _settings.GetPermissionDecision(host, permKey) : null;

                if (string.Equals(savedDecision, "allow", StringComparison.OrdinalIgnoreCase))
                {
                    e.State = CoreWebView2PermissionState.Allow;
                    return;
                }

                if (string.Equals(savedDecision, "block", StringComparison.OrdinalIgnoreCase))
                {
                    e.State = CoreWebView2PermissionState.Deny;
                    return;
                }

                // Notifications are blocked by default unless explicitly allowed by the user
                if (e.PermissionKind == CoreWebView2PermissionKind.Notifications && string.IsNullOrEmpty(savedDecision))
                {
                    e.State = CoreWebView2PermissionState.Deny;
                    return;
                }

                // Show modern permission prompt in the sidebar using a deferral
                CoreWebView2Deferral deferral = e.GetDeferral();
                string label = SecurityManager.MapPermissionKindToDisplayName(e.PermissionKind);

                _mainForm.PromptSitePermission(host, permKey, label, delegate(bool allowed)
                {
                    try
                    {
                        e.State = allowed ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
                    }
                    catch
                    {
                    }
                    finally
                    {
                        try { deferral.Complete(); } catch { }
                    }
                });
            }
            catch
            {
            }
        }

        // Remove "Inspect" from the right-click menu so DevTools only open with F12
        private void OnContextMenuRequested(object sender, CoreWebView2ContextMenuRequestedEventArgs e)
        {
            try
            {
                if (e == null || e.MenuItems == null)
                {
                    return;
                }

                for (int i = e.MenuItems.Count - 1; i >= 0; i--)
                {
                    CoreWebView2ContextMenuItem item = e.MenuItems[i];
                    if (item != null && !string.IsNullOrEmpty(item.Name))
                    {
                        if (string.Equals(item.Name, "inspectElement", StringComparison.OrdinalIgnoreCase))
                        {
                            e.MenuItems.RemoveAt(i);
                        }
                    }
                    else if (item != null && !string.IsNullOrEmpty(item.Label))
                    {
                        string cleanLabel = item.Label.Replace("&", "").Trim();
                        if (cleanLabel.StartsWith("Inspect", StringComparison.OrdinalIgnoreCase))
                        {
                            e.MenuItems.RemoveAt(i);
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private void OnSourceChanged(object sender, CoreWebView2SourceChangedEventArgs e)
        {
            try
            {
                if (_webView.CoreWebView2 != null)
                {
                    _currentUrl = _webView.CoreWebView2.Source;
                }
                _mainForm.OnTabStateChanged(this);
            }
            catch
            {
            }
        }

        private void OnHistoryChanged(object sender, object e)
        {
            try
            {
                _mainForm.OnTabStateChanged(this);
            }
            catch
            {
            }
        }

        private void OnDocumentTitleChanged(object sender, object e)
        {
            try
            {
                if (_webView.CoreWebView2 != null && !string.IsNullOrWhiteSpace(_webView.CoreWebView2.DocumentTitle))
                {
                    _title = _webView.CoreWebView2.DocumentTitle;
                }
                _mainForm.OnTabStateChanged(this);
            }
            catch
            {
            }
        }

        private void OnFaviconChanged(object sender, object e)
        {
            try
            {
                if (_webView.CoreWebView2 != null)
                {
                    _faviconUrl = _webView.CoreWebView2.FaviconUri ?? "";
                }
                _mainForm.OnTabStateChanged(this);
            }
            catch
            {
            }
        }

        private void OnAudioStateChanged(object sender, object e)
        {
            try
            {
                _mainForm.OnTabStateChanged(this);
            }
            catch
            {
            }
        }

        // Pop-up blocking: only open new tabs if IsUserInitiated == true or if pop-ups are allowed for this host
        private void OnNewWindowRequested(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            try
            {
                if (e == null)
                {
                    return;
                }

                e.Handled = true;
                string targetUri = e.Uri ?? "";
                if (string.IsNullOrEmpty(targetUri))
                {
                    return;
                }

                string currentHost = "";
                Uri cur;
                if (Uri.TryCreate(_currentUrl, UriKind.Absolute, out cur))
                {
                    currentHost = cur.Host;
                }

                bool blockPopups = (_settings == null) || _settings.BlockPopups;
                bool isAllowedHost = (_securityManager != null) && _securityManager.ArePopupsAllowedForHost(currentHost);

                if (!blockPopups || e.IsUserInitiated || isAllowedHost)
                {
                    _mainForm.CreateNewTab(targetUri, true, false);
                }
                else
                {
                    _mainForm.NotifyPopupBlocked(currentHost, targetUri);
                }
            }
            catch
            {
            }
        }

        private void OnContainsFullScreenElementChanged(object sender, object e)
        {
            try
            {
                if (_webView.CoreWebView2 != null)
                {
                    _mainForm.SetVideoFullScreenMode(_webView.CoreWebView2.ContainsFullScreenElement);
                }
            }
            catch
            {
            }
        }

        private void OnDownloadStarting(object sender, CoreWebView2DownloadStartingEventArgs e)
        {
            try
            {
                if (e == null || e.DownloadOperation == null)
                {
                    return;
                }

                string fileName = Path.GetFileName(e.ResultFilePath);

                // Warn before dangerous executable/script downloads (.exe, .msi, .bat, .cmd, .ps1, .vbs, .scr)
                if ((_settings == null || _settings.WarnDangerousDownloads) &&
                    SecurityManager.IsDangerousDownloadFile(fileName))
                {
                    DialogResult dr = MessageBox.Show(
                        "\"" + fileName + "\"\n\nThis file type can harm your computer — download anyway?",
                        MainForm.BrowserName + " Security Warning",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2);

                    if (dr != DialogResult.Yes)
                    {
                        e.Cancel = true;
                        _mainForm.ShowStatusMessage("Blocked dangerous download: " + fileName);
                        return;
                    }
                }

                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string downloadsFolder = Path.Combine(userProfile, "Downloads");

                if (!string.IsNullOrEmpty(downloadsFolder) && Directory.Exists(downloadsFolder) && !string.IsNullOrEmpty(fileName))
                {
                    e.ResultFilePath = GetUniqueFilePath(downloadsFolder, fileName);
                }

                _mainForm.ShowStatusMessage("Downloading: " + fileName);
            }
            catch
            {
            }
        }

        private void OnWebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                string msg = e.TryGetWebMessageAsString();
                if (!string.IsNullOrEmpty(msg))
                {
                    _mainForm.HandleInternalPageMessage(this, msg);
                }
            }
            catch
            {
            }
        }

        private static string GetUniqueFilePath(string folder, string fileName)
        {
            string fullPath = Path.Combine(folder, fileName);
            if (!File.Exists(fullPath))
            {
                return fullPath;
            }

            string nameWithoutExt = Path.GetFileNameWithoutExtension(fileName);
            string ext = Path.GetExtension(fileName);
            int counter = 1;

            while (File.Exists(fullPath))
            {
                fullPath = Path.Combine(folder, nameWithoutExt + " (" + counter + ")" + ext);
                counter++;
            }

            return fullPath;
        }

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            try
            {
                if (_webView != null)
                {
                    _webView.Dispose();
                }
            }
            catch
            {
            }
        }
    }
}
