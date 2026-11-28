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
    // One browser tab = one WebView2 control plus all of its page logic
    public class BrowserTab : IDisposable
    {
        private const string InternalPrefix = "https://app.browser/";
        private static int _nextId = 1;

        private readonly MainForm _owner;
        private readonly CoreWebView2Environment _environment;
        private readonly AdBlocker _adBlocker;
        private readonly SecurityManager _security;
        private readonly Settings _settings;
        private readonly bool _isPrivate;
        private readonly WebView2 _webView;

        private CoreWebView2 _core;
        private string _pendingUrl;
        private bool _started;
        private bool _disposed;
        private bool _isLoading;
        private bool _isActive;
        private bool _isSuspended;
        private DateTime _lastActiveUtc = DateTime.UtcNow;
        private string _faviconUrl = "";
        private string _lastNavigationUri = "";

        // HTTPS-First upgrade tracking
        private string _upgradeOriginalUrl;
        private string _upgradeHttpsUrl;
        private string _upgradeHost;
        private ulong _upgradeNavId;
        private bool _upgradeNavIdKnown;
        private bool _upgradeCertFailed;
        private string _lastUpgradedHost;

        public BrowserTab(
            MainForm owner,
            CoreWebView2Environment environment,
            AdBlocker adBlocker,
            SecurityManager security,
            Settings settings,
            string initialUrl,
            bool isPrivate,
            bool isPinned)
        {
            _owner = owner;
            _environment = environment;
            _adBlocker = adBlocker;
            _security = security;
            _settings = settings;
            _isPrivate = isPrivate;
            _pendingUrl = initialUrl;

            Id = _nextId++;
            IsPinned = isPinned;

            _webView = new WebView2();
            _webView.Dock = DockStyle.Fill;
            _webView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(27, 28, 31);
            _webView.Visible = false;
        }

        // ===================== Public properties =====================

        public int Id { get; private set; }

        public bool IsPinned { get; set; }

        public WebView2 Control
        {
            get { return _webView; }
        }

        public CoreWebView2 Core
        {
            get { return _core; }
        }

        public string CurrentUrl
        {
            get
            {
                try
                {
                    if (_core != null)
                    {
                        string src = _core.Source;
                        if (!string.IsNullOrEmpty(src) && src != "about:blank")
                        {
                            return src;
                        }
                    }
                }
                catch
                {
                }
                return _pendingUrl ?? "";
            }
        }

        public string Title
        {
            get
            {
                string u = CurrentUrl;
                if (u.StartsWith(MainForm.NewTabUrl, StringComparison.OrdinalIgnoreCase)) return "New Tab";
                if (u.StartsWith(MainForm.SettingsUrl, StringComparison.OrdinalIgnoreCase)) return "Settings";
                if (u.StartsWith(InternalPrefix + "warning.html", StringComparison.OrdinalIgnoreCase)) return "Security Warning";

                try
                {
                    if (_core != null)
                    {
                        string t = _core.DocumentTitle;
                        if (!string.IsNullOrWhiteSpace(t)) return t;
                    }
                }
                catch
                {
                }

                string host = HostOf(u);
                return string.IsNullOrEmpty(host) ? "New Tab" : host;
            }
        }

        public string FaviconUrl
        {
            get
            {
                if (IsInternalUrl(CurrentUrl)) return "";
                return _faviconUrl ?? "";
            }
        }

        public bool IsLoading
        {
            get { return _isLoading; }
        }

        public bool CanGoBack
        {
            get
            {
                try { return _core != null && _core.CanGoBack; } catch { return false; }
            }
        }

        public bool CanGoForward
        {
            get
            {
                try { return _core != null && _core.CanGoForward; } catch { return false; }
            }
        }

        public bool IsPlayingAudio
        {
            get
            {
                try { return _core != null && _core.IsDocumentPlayingAudio; } catch { return false; }
            }
        }

        public bool IsMuted
        {
            get
            {
                try { return _core != null && _core.IsMuted; } catch { return false; }
            }
        }

        // ===================== Startup =====================

        // Starts the tab (creates the WebView2) and loads its URL
        public async Task InitializeAsync()
        {
            if (_started || _disposed)
            {
                return;
            }
            _started = true;

            bool ok = await SetupCoreAsync();
            if (ok && !_disposed && !string.IsNullOrWhiteSpace(_pendingUrl))
            {
                NavigateRaw(_pendingUrl);
            }
        }

        // Background tabs load lazily: they only start when first shown (saves memory at startup)
        public void StartIfNeeded()
        {
            if (!_started && !_disposed)
            {
                Task t = InitializeAsync();
            }
        }

        // Used for pop-ups / "open in new window" so the opener page keeps its link to the new tab (needed for Google sign-in pop-ups)
        public async Task<bool> InitializeForNewWindowAsync()
        {
            if (_started)
            {
                return _core != null;
            }
            _started = true;
            _pendingUrl = null;
            return await SetupCoreAsync();
        }

        private async Task<bool> SetupCoreAsync()
        {
            try
            {
                if (_isPrivate)
                {
                    CoreWebView2ControllerOptions opts = _environment.CreateCoreWebView2ControllerOptions();
                    opts.IsInPrivateModeEnabled = true;
                    await _webView.EnsureCoreWebView2Async(_environment, opts);
                }
                else
                {
                    await _webView.EnsureCoreWebView2Async(_environment);
                }

                if (_disposed)
                {
                    return false;
                }

                _core = _webView.CoreWebView2;
                if (_core == null)
                {
                    return false;
                }

                MapLocalFolders(_core);

                if (_security != null)
                {
                    await _security.ApplyToWebViewAsync(_core);
                }

                if (_adBlocker != null)
                {
                    await _adBlocker.EnsureInitializedAsync(_core);
                    _adBlocker.AttachToWebView(_core);
                }

                if (_disposed)
                {
                    return false;
                }

                _core.NavigationStarting += OnNavigationStarting;
                _core.NavigationCompleted += OnNavigationCompleted;
                _core.SourceChanged += OnSimpleStateChanged;
                _core.HistoryChanged += OnSimpleStateChanged;
                _core.DocumentTitleChanged += OnSimpleStateChanged;
                _core.FaviconChanged += OnFaviconChanged;
                _core.IsDocumentPlayingAudioChanged += OnSimpleStateChanged;
                _core.IsMutedChanged += OnSimpleStateChanged;
                _core.ContainsFullScreenElementChanged += OnContainsFullScreenElementChanged;
                _core.NewWindowRequested += OnNewWindowRequested;
                _core.PermissionRequested += OnPermissionRequested;
                _core.ServerCertificateErrorDetected += OnServerCertificateErrorDetected;
                _core.DownloadStarting += OnDownloadStarting;
                _core.ContextMenuRequested += OnContextMenuRequested;
                _core.WebMessageReceived += OnWebMessageReceived;
                _core.ProcessFailed += OnProcessFailed;

                return true;
            }
            catch (Exception ex)
            {
                if (!_disposed && _owner != null)
                {
                    _owner.ShowStatusMessage("Tab error: " + ex.Message);
                }
                return false;
            }
        }

        // Maps our local UI pages (https://app.browser/) and the custom wallpaper folder (https://wallpaper.browser/)
        private static void MapLocalFolders(CoreWebView2 core)
        {
            try
            {
                string uiFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ui");
                if (Directory.Exists(uiFolder))
                {
                    core.SetVirtualHostNameToFolderMapping("app.browser", uiFolder, CoreWebView2HostResourceAccessKind.DenyCors);
                }
            }
            catch
            {
            }

            try
            {
                core.SetVirtualHostNameToFolderMapping("wallpaper.browser", Settings.GetWallpaperDirectory(), CoreWebView2HostResourceAccessKind.DenyCors);
            }
            catch
            {
            }
        }

        // ===================== Navigation commands =====================

        public void Navigate(string input)
        {
            NavigateRaw(ResolveInputToUrl(input, _settings));
        }

        private void NavigateRaw(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                url = MainForm.NewTabUrl;
            }

            if (_core == null)
            {
                _pendingUrl = url;
                StartIfNeeded();
                return;
            }

            try
            {
                _core.Navigate(url);
            }
            catch
            {
                try
                {
                    string fallback = (_settings != null) ? _settings.GetSearchUrl(url) : MainForm.NewTabUrl;
                    _core.Navigate(fallback);
                }
                catch
                {
                }
            }
        }

        // Navigates after the current WebView2 event has finished (avoids re-entrancy problems)
        private void NavigateLater(string url)
        {
            try
            {
                if (_owner != null && _owner.IsHandleCreated && !_owner.IsDisposed)
                {
                    _owner.BeginInvoke(new Action(delegate
                    {
                        if (!_disposed)
                        {
                            NavigateRaw(url);
                        }
                    }));
                }
            }
            catch
            {
            }
        }

        public void GoBack()
        {
            try { if (_core != null && _core.CanGoBack) _core.GoBack(); } catch { }
        }

        public void GoForward()
        {
            try { if (_core != null && _core.CanGoForward) _core.GoForward(); } catch { }
        }

        public void Reload()
        {
            try
            {
                if (_core != null) _core.Reload();
                else StartIfNeeded();
            }
            catch
            {
            }
        }

        public void Stop()
        {
            try { if (_core != null) _core.Stop(); } catch { }
            _isLoading = false;
            Notify();
        }

        public void ToggleMute()
        {
            try
            {
                if (_core != null) _core.IsMuted = !_core.IsMuted;
            }
            catch
            {
            }
        }

        public void OpenDefaultDownloadDialog()
        {
            try { if (_core != null) _core.OpenDefaultDownloadDialog(); } catch { }
        }

        public void OpenDevTools()
        {
            try { if (_core != null) _core.OpenDevToolsWindow(); } catch { }
        }

        public void AdjustZoom(double delta)
        {
            try
            {
                double z = _webView.ZoomFactor + delta;
                if (z < 0.25) z = 0.25;
                if (z > 5.0) z = 5.0;
                _webView.ZoomFactor = z;
            }
            catch
            {
            }
        }

        public void ResetZoom()
        {
            try { _webView.ZoomFactor = 1.0; } catch { }
        }

        public void SetActiveState(bool active)
        {
            _isActive = active;
            _lastActiveUtc = DateTime.UtcNow;
            if (active)
            {
                _isSuspended = false;
            }
        }

        // Re-applies privacy settings after the user changes them in Settings
        public void ApplyUpdatedSettings()
        {
            if (_core == null || _settings == null)
            {
                return;
            }

            try
            {
                bool strict = !string.Equals(_settings.TrackingPrevention, "balanced", StringComparison.OrdinalIgnoreCase) ||
                              _settings.BlockThirdPartyCookies;
                if (_core.Profile != null)
                {
                    _core.Profile.PreferredTrackingPreventionLevel = strict
                        ? CoreWebView2TrackingPreventionLevel.Strict
                        : CoreWebView2TrackingPreventionLevel.Balanced;
                }
            }
            catch
            {
            }

            try
            {
                CoreWebView2Settings s = _core.Settings;
                s.IsReputationCheckingRequired = _settings.SmartScreenEnabled;
                s.IsPasswordAutosaveEnabled = _settings.OfferSavePasswords;
                s.IsGeneralAutofillEnabled = _settings.AutofillForms;
            }
            catch
            {
            }
        }

        // Sends settings JSON ONLY to our own internal pages (never to websites)
        public void PostInternalJsonMessage(string json)
        {
            if (_core == null || _disposed || string.IsNullOrEmpty(json))
            {
                return;
            }

            if (!IsInternalUrl(CurrentUrl))
            {
                return;
            }

            try
            {
                _core.PostWebMessageAsJson(json);
            }
            catch
            {
            }
        }

        public async Task ClearBrowsingDataAsync(string scope)
        {
            try
            {
                if (_core == null || _core.Profile == null)
                {
                    return;
                }

                CoreWebView2BrowsingDataKinds kinds;
                string s = (scope ?? "all").ToLowerInvariant();

                if (s == "cookies")
                {
                    kinds = CoreWebView2BrowsingDataKinds.Cookies;
                }
                else if (s == "cache")
                {
                    kinds = CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage;
                }
                else if (s == "history")
                {
                    kinds = CoreWebView2BrowsingDataKinds.BrowsingHistory | CoreWebView2BrowsingDataKinds.DownloadHistory;
                }
                else if (s == "cookies_cache")
                {
                    kinds = CoreWebView2BrowsingDataKinds.Cookies |
                            CoreWebView2BrowsingDataKinds.DiskCache |
                            CoreWebView2BrowsingDataKinds.CacheStorage;
                }
                else
                {
                    // "Everything" except saved passwords and autofill data
                    kinds = CoreWebView2BrowsingDataKinds.AllSite |
                            CoreWebView2BrowsingDataKinds.DiskCache |
                            CoreWebView2BrowsingDataKinds.BrowsingHistory |
                            CoreWebView2BrowsingDataKinds.DownloadHistory;
                }

                await _core.Profile.ClearBrowsingDataAsync(kinds);

                if (_owner != null)
                {
                    _owner.ShowStatusMessage("Browsing data cleared.");
                }
            }
            catch (Exception ex)
            {
                if (_owner != null)
                {
                    _owner.ShowStatusMessage("Could not clear data: " + ex.Message);
                }
            }
        }

        // Suspends background tabs after 5 minutes (skips pinned tabs and tabs playing audio)
        public async Task CheckAndSuspendIfIdleAsync()
        {
            try
            {
                if (_disposed || _core == null || _isActive || IsPinned || _isSuspended)
                {
                    return;
                }

                if (IsPlayingAudio)
                {
                    return;
                }

                if ((DateTime.UtcNow - _lastActiveUtc).TotalMinutes < 5)
                {
                    return;
                }

                bool ok = await _core.TrySuspendAsync();
                _isSuspended = ok;
            }
            catch
            {
            }
        }

        // ===================== WebView2 event handlers =====================

        private void OnNavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            try
            {
                string uri = e.Uri ?? "";
                string httpsUrl;
                string host;

                if (_security != null && _security.ShouldUpgradeToHttps(uri, out httpsUrl, out host))
                {
                    e.Cancel = true;

                    // The HTTPS page redirected back to HTTP: the site does not support HTTPS, show the warning instead of looping
                    if (e.IsRedirected && string.Equals(host, _lastUpgradedHost, StringComparison.OrdinalIgnoreCase))
                    {
                        ClearUpgrade();
                        NavigateLater(BuildWarningUrl("http", host, uri, "RedirectedToHttp"));
                        return;
                    }

                    _upgradeOriginalUrl = uri;
                    _upgradeHttpsUrl = httpsUrl;
                    _upgradeHost = host;
                    _upgradeNavIdKnown = false;
                    _upgradeCertFailed = false;
                    _lastUpgradedHost = host;
                    NavigateLater(httpsUrl);
                    return;
                }

                if (_upgradeHttpsUrl != null)
                {
                    if (!_upgradeNavIdKnown && SameUrl(uri, _upgradeHttpsUrl))
                    {
                        _upgradeNavId = e.NavigationId;
                        _upgradeNavIdKnown = true;
                    }
                    else if (!_upgradeNavIdKnown || e.NavigationId != _upgradeNavId)
                    {
                        ClearUpgrade();
                    }
                }

                _lastNavigationUri = uri;
                _isLoading = true;
                Notify();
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

                if (_upgradeHttpsUrl != null && _upgradeNavIdKnown && e.NavigationId == _upgradeNavId)
                {
                    if (!e.IsSuccess && (_upgradeCertFailed || IsConnectionOrCertError(e.WebErrorStatus)))
                    {
                        string warn = BuildWarningUrl("http", _upgradeHost, _upgradeOriginalUrl, e.WebErrorStatus.ToString());
                        ClearUpgrade();
                        NavigateLater(warn);
                    }
                    else
                    {
                        ClearUpgrade();
                    }
                }

                if (IsInternalUrl(CurrentUrl) && _owner != null)
                {
                    _owner.BroadcastSettingsToTab(this);
                }

                Notify();
            }
            catch
            {
            }
        }

        private void OnSimpleStateChanged(object sender, object e)
        {
            Notify();
        }

        private void OnFaviconChanged(object sender, object e)
        {
            try
            {
                _faviconUrl = (_core != null) ? (_core.FaviconUri ?? "") : "";
            }
            catch
            {
                _faviconUrl = "";
            }
            Notify();
        }

        private void OnContainsFullScreenElementChanged(object sender, object e)
        {
            try
            {
                if (_core != null && _owner != null)
                {
                    _owner.SetVideoFullScreenMode(_core.ContainsFullScreenElement);
                }
            }
            catch
            {
            }
        }

        private async void OnNewWindowRequested(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            CoreWebView2Deferral deferral = null;
            try
            {
                string target = e.Uri ?? "";
                string pageHost = HostOf(CurrentUrl);

                bool blockPopups = (_settings == null) || _settings.BlockPopups;
                bool allowed = e.IsUserInitiated ||
                               !blockPopups ||
                               (_security != null && _security.ArePopupsAllowedForHost(pageHost));

                if (!allowed)
                {
                    e.Handled = true;
                    if (_owner != null)
                    {
                        _owner.NotifyPopupBlocked(pageHost, target);
                    }
                    return;
                }

                deferral = e.GetDeferral();

                BrowserTab newTab = (_owner != null) ? await _owner.CreateTabForNewWindowAsync() : null;
                if (newTab != null && newTab.Core != null)
                {
                    e.NewWindow = newTab.Core;
                }
                else
                {
                    e.Handled = true;
                    if (newTab != null)
                    {
                        newTab.Navigate(target);
                    }
                    else if (_owner != null)
                    {
                        _owner.CreateNewTab(target, true);
                    }
                }
            }
            catch
            {
                try { e.Handled = true; } catch { }
            }
            finally
            {
                if (deferral != null)
                {
                    try { deferral.Complete(); } catch { }
                }
            }
        }

        private void OnPermissionRequested(object sender, CoreWebView2PermissionRequestedEventArgs e)
        {
            try
            {
                CoreWebView2PermissionKind kind = e.PermissionKind;
                bool weHandle =
                    kind == CoreWebView2PermissionKind.Camera ||
                    kind == CoreWebView2PermissionKind.Microphone ||
                    kind == CoreWebView2PermissionKind.Geolocation ||
                    kind == CoreWebView2PermissionKind.Notifications ||
                    kind == CoreWebView2PermissionKind.ClipboardRead;

                if (!weHandle)
                {
                    return;
                }

                // Our own settings remember decisions, so WebView2 must not store them separately
                try { e.SavesInProfile = false; } catch { }

                string host = HostOf(e.Uri);
                string key = SecurityManager.MapPermissionKindToKey(kind);
                string saved = (_settings != null) ? _settings.GetPermissionDecision(host, key) : null;

                if (string.Equals(saved, "allow", StringComparison.OrdinalIgnoreCase))
                {
                    e.State = CoreWebView2PermissionState.Allow;
                    return;
                }
                if (string.Equals(saved, "block", StringComparison.OrdinalIgnoreCase))
                {
                    e.State = CoreWebView2PermissionState.Deny;
                    return;
                }

                // Notifications are blocked by default unless the user clicked something that asked for them
                if (kind == CoreWebView2PermissionKind.Notifications && !e.IsUserInitiated)
                {
                    e.State = CoreWebView2PermissionState.Deny;
                    return;
                }

                if (_owner == null)
                {
                    e.State = CoreWebView2PermissionState.Deny;
                    return;
                }

                CoreWebView2Deferral deferral = e.GetDeferral();
                _owner.PromptSitePermission(
                    host,
                    key,
                    SecurityManager.MapPermissionKindToDisplayName(kind),
                    delegate (bool allow)
                    {
                        try
                        {
                            e.State = allow ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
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

        private void OnServerCertificateErrorDetected(object sender, CoreWebView2ServerCertificateErrorDetectedEventArgs e)
        {
            try
            {
                string reqUri = e.RequestUri ?? "";
                string host = HostOf(reqUri);

                // Certificate problem on an automatic HTTPS upgrade: treat as "site does not support HTTPS"
                if (_upgradeHttpsUrl != null && string.Equals(host, _upgradeHost, StringComparison.OrdinalIgnoreCase))
                {
                    _upgradeCertFailed = true;
                    e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
                    return;
                }

                // User already chose "Proceed anyway" for this site in this session
                if (_security != null && _security.IsCertificateErrorAllowedForHost(host))
                {
                    e.Action = CoreWebView2ServerCertificateErrorAction.AlwaysAllow;
                    return;
                }

                // Never allow invalid certificates automatically
                e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;

                if (SameUrl(reqUri, _lastNavigationUri))
                {
                    NavigateLater(BuildWarningUrl("cert", host, reqUri, e.ErrorStatus.ToString()));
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
                if (_settings != null && !_settings.WarnDangerousDownloads)
                {
                    return;
                }

                string path = e.ResultFilePath ?? "";
                if (!SecurityManager.IsDangerousDownloadFile(path))
                {
                    return;
                }

                if (_owner == null || !_owner.IsHandleCreated)
                {
                    return;
                }

                CoreWebView2Deferral deferral = e.GetDeferral();
                _owner.BeginInvoke(new Action(delegate
                {
                    try
                    {
                        DialogResult r = MessageBox.Show(
                            _owner,
                            "This file type can harm your computer:\n\n" + Path.GetFileName(path) + "\n\nDownload anyway?",
                            MainForm.BrowserName + " - Download warning",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Warning,
                            MessageBoxDefaultButton.Button2);

                        if (r != DialogResult.Yes)
                        {
                            e.Cancel = true;
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        try { deferral.Complete(); } catch { }
                    }
                }));
            }
            catch
            {
            }
        }

        // Keeps the normal right-click menu but removes "Inspect" (DevTools only with F12)
        private void OnContextMenuRequested(object sender, CoreWebView2ContextMenuRequestedEventArgs e)
        {
            try
            {
                IList<CoreWebView2ContextMenuItem> items = e.MenuItems;
                for (int i = items.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(items[i].Name, "inspectElement", StringComparison.OrdinalIgnoreCase))
                    {
                        items.RemoveAt(i);
                    }
                }
            }
            catch
            {
            }
        }

        // Only our own pages (https://app.browser/...) may send commands. Websites are ignored for safety.
        private void OnWebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                if (!IsInternalUrl(e.Source))
                {
                    return;
                }

                string msg = null;
                try
                {
                    msg = e.TryGetWebMessageAsString();
                }
                catch
                {
                    msg = null;
                }

                if (!string.IsNullOrEmpty(msg) && _owner != null)
                {
                    _owner.HandleInternalPageMessage(this, msg);
                }
            }
            catch
            {
            }
        }

        private void OnProcessFailed(object sender, CoreWebView2ProcessFailedEventArgs e)
        {
            try
            {
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
                {
                    if (_owner != null)
                    {
                        _owner.ShowStatusMessage("A page crashed and was reloaded.");
                    }
                    Reload();
                }
            }
            catch
            {
            }
        }

        // ===================== Helpers =====================

        private void Notify()
        {
            if (!_disposed && _owner != null)
            {
                _owner.OnTabStateChanged(this);
            }
        }

        private void ClearUpgrade()
        {
            _upgradeOriginalUrl = null;
            _upgradeHttpsUrl = null;
            _upgradeHost = null;
            _upgradeNavIdKnown = false;
            _upgradeCertFailed = false;
        }

        private static bool IsConnectionOrCertError(CoreWebView2WebErrorStatus status)
        {
            switch (status)
            {
                case CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect:
                case CoreWebView2WebErrorStatus.CertificateExpired:
                case CoreWebView2WebErrorStatus.ClientCertificateContainsErrors:
                case CoreWebView2WebErrorStatus.CertificateRevoked:
                case CoreWebView2WebErrorStatus.CertificateIsInvalid:
                case CoreWebView2WebErrorStatus.ServerUnreachable:
                case CoreWebView2WebErrorStatus.Timeout:
                case CoreWebView2WebErrorStatus.ErrorHttpInvalidServerResponse:
                case CoreWebView2WebErrorStatus.ConnectionAborted:
                case CoreWebView2WebErrorStatus.ConnectionReset:
                case CoreWebView2WebErrorStatus.Disconnected:
                case CoreWebView2WebErrorStatus.CannotConnect:
                    return true;
                default:
                    return false;
            }
        }

        private static string BuildWarningUrl(string kind, string host, string url, string error)
        {
            return InternalPrefix + "warning.html" +
                   "?kind=" + Uri.EscapeDataString(kind ?? "") +
                   "&host=" + Uri.EscapeDataString(host ?? "") +
                   "&url=" + Uri.EscapeDataString(url ?? "") +
                   "&error=" + Uri.EscapeDataString(error ?? "");
        }

        public static bool IsInternalUrl(string url)
        {
            return !string.IsNullOrEmpty(url) && url.StartsWith(InternalPrefix, StringComparison.OrdinalIgnoreCase);
        }

        public static string HostOf(string url)
        {
            Uri u;
            if (!string.IsNullOrEmpty(url) && Uri.TryCreate(url, UriKind.Absolute, out u))
            {
                return u.Host ?? "";
            }
            return "";
        }

        private static bool SameUrl(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            {
                return false;
            }
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            Uri ua;
            Uri ub;
            if (Uri.TryCreate(a, UriKind.Absolute, out ua) && Uri.TryCreate(b, UriKind.Absolute, out ub))
            {
                return Uri.Compare(ua, ub, UriComponents.HttpRequestUrl, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0;
            }
            return false;
        }

        // Turns whatever the user typed into a URL, or a search with the chosen engine (Google / Yandex / Brave)
        public static string ResolveInputToUrl(string input, Settings settings)
        {
            string text = (input ?? "").Trim();
            if (text.Length == 0)
            {
                return MainForm.NewTabUrl;
            }

            string lower = text.ToLowerInvariant();

            if (lower == "veloce://settings") return MainForm.SettingsUrl;
            if (lower == "veloce://newtab") return MainForm.NewTabUrl;

            if (lower.StartsWith("http://", StringComparison.Ordinal) ||
                lower.StartsWith("https://", StringComparison.Ordinal) ||
                lower.StartsWith("file://", StringComparison.Ordinal) ||
                lower.StartsWith("chrome-extension://", StringComparison.Ordinal) ||
                lower == "about:blank")
            {
                return text;
            }

            // Local file paths like C:\Users\me\file.pdf
            try
            {
                bool looksLikePath = (text.Length > 2 && text[1] == ':' && (text[2] == '\\' || text[2] == '/')) ||
                                     text.StartsWith("\\\\", StringComparison.Ordinal);
                if (looksLikePath && (File.Exists(text) || Directory.Exists(text)))
                {
                    return new Uri(text).AbsoluteUri;
                }
            }
            catch
            {
            }

            if (text.IndexOf(' ') >= 0)
            {
                return Search(text, settings);
            }

            string hostPart = text;
            int cut = hostPart.IndexOfAny(new char[] { '/', '?', '#' });
            if (cut >= 0)
            {
                hostPart = hostPart.Substring(0, cut);
            }

            string hostNoPort = hostPart;
            int colon = hostNoPort.LastIndexOf(':');
            if (colon > 0)
            {
                int port;
                if (int.TryParse(hostNoPort.Substring(colon + 1), out port))
                {
                    hostNoPort = hostNoPort.Substring(0, colon);
                }
            }

            string hostLower = hostNoPort.ToLowerInvariant();

            if (hostLower == "localhost")
            {
                return "http://" + text;
            }

            int dotCount = 0;
            for (int i = 0; i < hostLower.Length; i++)
            {
                if (hostLower[i] == '.') dotCount++;
            }

            IPAddress ip;
            if (dotCount == 3 && IPAddress.TryParse(hostLower, out ip))
            {
                return "http://" + text;
            }

            int lastDot = hostLower.LastIndexOf('.');
            if (lastDot > 0 && lastDot < hostLower.Length - 2)
            {
                string tld = hostLower.Substring(lastDot + 1);
                bool lettersOnly = true;
                for (int i = 0; i < tld.Length; i++)
                {
                    if (!char.IsLetter(tld[i]))
                    {
                        lettersOnly = false;
                        break;
                    }
                }
                if (lettersOnly)
                {
                    return "https://" + text;
                }
            }

            return Search(text, settings);
        }

        private static string Search(string text, Settings settings)
        {
            if (settings != null)
            {
                return settings.GetSearchUrl(text);
            }
            return "https://www.google.com/search?q=" + Uri.EscapeDataString(text);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            try
            {
                _webView.Dispose();
            }
            catch
            {
            }
        }
    }
}
