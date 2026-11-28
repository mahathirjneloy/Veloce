using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Veloce
{
    public class MainForm : Form
    {
        public const string BrowserName = "Veloce";
        public const string NewTabUrl = "https://app.browser/newtab.html";
        public const string SettingsUrl = "https://app.browser/settings.html";
        public const string SidebarUrl = "https://app.browser/sidebar.html";

        private static readonly List<MainForm> OpenWindows = new List<MainForm>();

        private readonly bool _isPrivateWindow;
        private readonly string _startupArgumentUrl;
        private Settings _settings;
        private SecurityManager _securityManager;
        private AdBlocker _adBlocker;
        private CoreWebView2Environment _environment;

        // UI layout: Left sidebar WebView2 + 4px resize splitter + main content panel + subtle status bar
        private Panel _sidebarHost;
        private WebView2 _sidebarWebView;
        private bool _sidebarReady;
        private Panel _resizeGrip;
        private Panel _contentPanel;
        private Panel _statusBar;
        private Label _statusLabel;
        private Timer _statusClearTimer;
        private Timer _suspendCheckTimer;
        private Timer _hoverRevealTimer;

        // Sidebar collapse & hover-overlay state
        private bool _isSidebarOverlayActive;
        private bool _isSidebarPopupOpen;
        private DateTime _mouseLeftSidebarUtc = DateTime.MaxValue;
        private bool _isResizingSidebar;
        private int _resizeStartX;
        private int _resizeStartWidth;

        // Fullscreen state (separate tracking for F11 browser fullscreen and HTML5 video fullscreen)
        private bool _isVideoFullScreen;
        private bool _isBrowserFullScreen;
        private FormBorderStyle _savedBorderStyle;
        private FormWindowState _savedWindowState;

        // Tabs state
        private readonly List<BrowserTab> _tabs = new List<BrowserTab>();
        private readonly Stack<string> _closedTabUrls = new Stack<string>();
        private BrowserTab _activeTab;

        // Pending permission prompt callbacks by prompt ID
        private int _nextPermissionPromptId = 1;
        private readonly Dictionary<int, Action<bool>> _pendingPermissions = new Dictionary<int, Action<bool>>();
        private readonly Dictionary<int, string> _pendingPermissionHosts = new Dictionary<int, string>();
        private readonly Dictionary<int, string> _pendingPermissionKinds = new Dictionary<int, string>();

        public MainForm() : this(false, null, null)
        {
        }

        public MainForm(bool isPrivateWindow, string startupArgumentUrl, CoreWebView2Environment sharedEnvironment)
        {
            _isPrivateWindow = isPrivateWindow;
            _startupArgumentUrl = startupArgumentUrl;
            _environment = sharedEnvironment;

            try
            {
                _settings = Settings.Load();
                _securityManager = new SecurityManager(_settings);
                _adBlocker = new AdBlocker(_settings, ShowStatusMessage);

                BuildUserInterface();
                OpenWindows.Add(this);
            }
            catch (Exception ex)
            {
                MessageBox.Show("UI initialization error: " + ex.Message, BrowserName);
            }
        }

        private void BuildUserInterface()
        {
            Text = _isPrivateWindow ? (BrowserName + " (Private)") : BrowserName;
            Size = new Size(1340, 860);
            MinimumSize = new Size(720, 480);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(27, 28, 31);
            ForeColor = Color.FromArgb(232, 232, 234);
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
            KeyPreview = true;
            AllowDrop = true;

            DragEnter += OnFormDragEnter;
            DragDrop += OnFormDragDrop;

            // Main content panel holds all tab WebView2 controls
            _contentPanel = new Panel();
            _contentPanel.Dock = DockStyle.Fill;
            _contentPanel.BackColor = Color.FromArgb(27, 28, 31);

            // Sidebar container (can be docked left or shown as a slide-in overlay)
            _sidebarHost = new Panel();
            _sidebarHost.Width = _settings.SidebarWidth;
            _sidebarHost.Dock = DockStyle.Left;
            _sidebarHost.BackColor = Color.FromArgb(27, 28, 31);

            _sidebarWebView = new WebView2();
            _sidebarWebView.Dock = DockStyle.Fill;
            _sidebarWebView.DefaultBackgroundColor = Color.FromArgb(27, 28, 31);
            _sidebarWebView.AllowExternalDrop = false;
            _sidebarWebView.KeyDown += OnSidebarKeyDown;
            _sidebarHost.Controls.Add(_sidebarWebView);

            // Draggable 4px right-edge resize splitter for the sidebar (200px to 400px)
            _resizeGrip = new Panel();
            _resizeGrip.Width = 4;
            _resizeGrip.Dock = DockStyle.Left;
            _resizeGrip.BackColor = Color.FromArgb(37, 38, 43);
            _resizeGrip.Cursor = Cursors.SizeWE;
            _resizeGrip.MouseDown += OnResizeGripMouseDown;
            _resizeGrip.MouseMove += OnResizeGripMouseMove;
            _resizeGrip.MouseUp += OnResizeGripMouseUp;

            // Minimal bottom status bar (auto-hides when idle, shows messages when needed)
            _statusBar = new Panel();
            _statusBar.Dock = DockStyle.Bottom;
            _statusBar.Height = 20;
            _statusBar.BackColor = Color.FromArgb(27, 28, 31);
            _statusBar.Padding = new Padding(8, 1, 8, 1);
            _statusBar.Visible = false;

            _statusLabel = new Label();
            _statusLabel.Dock = DockStyle.Fill;
            _statusLabel.ForeColor = Color.FromArgb(154, 156, 163);
            _statusLabel.Font = new Font("Segoe UI", 8.25f, FontStyle.Regular);
            _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            _statusBar.Controls.Add(_statusLabel);

            Controls.Add(_contentPanel);
            Controls.Add(_resizeGrip);
            Controls.Add(_sidebarHost);
            Controls.Add(_statusBar);

            ApplySidebarDockState();

            // Status bar auto-hide timer
            _statusClearTimer = new Timer();
            _statusClearTimer.Interval = 4500;
            _statusClearTimer.Tick += delegate
            {
                _statusClearTimer.Stop();
                if (_statusBar != null)
                {
                    _statusBar.Visible = false;
                }
            };

            // 5-minute background tab suspender timer
            _suspendCheckTimer = new Timer();
            _suspendCheckTimer.Interval = 30000;
            _suspendCheckTimer.Tick += OnSuspendCheckTimerTick;
            _suspendCheckTimer.Start();

            // 100ms cursor position timer for hover-reveal when the sidebar is collapsed
            _hoverRevealTimer = new Timer();
            _hoverRevealTimer.Interval = 100;
            _hoverRevealTimer.Tick += OnHoverRevealTimerTick;
            _hoverRevealTimer.Start();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                bool useDark = (_settings == null) || _settings.IsEffectiveDarkMode();
                NativeMethods.ApplyWindowTheme(Handle, useDark);
            }
            catch
            {
            }
        }

        protected override async void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            await InitializeBrowserEnvironmentAsync();
        }

        protected override async void OnFormClosing(FormClosingEventArgs e)
        {
            try
            {
                OpenWindows.Remove(this);

                // Save open tabs and pinned tabs if this is the main normal window
                if (!_isPrivateWindow && _settings != null)
                {
                    _settings.PinnedUrls.Clear();
                    _settings.SessionUrls.Clear();

                    for (int i = 0; i < _tabs.Count; i++)
                    {
                        BrowserTab t = _tabs[i];
                        if (t == null || string.IsNullOrWhiteSpace(t.CurrentUrl))
                        {
                            continue;
                        }

                        if (t.IsPinned)
                        {
                            _settings.PinnedUrls.Add(t.CurrentUrl);
                        }
                        else if (_settings.ReopenPreviousTabs &&
                                 !t.CurrentUrl.StartsWith("https://app.browser/warning.html", StringComparison.OrdinalIgnoreCase))
                        {
                            _settings.SessionUrls.Add(t.CurrentUrl);
                        }
                    }

                    _settings.Save();

                    if (_settings.ClearOnExit && _activeTab != null)
                    {
                        await _activeTab.ClearBrowsingDataAsync("cookies_cache");
                    }
                }
            }
            catch
            {
            }

            base.OnFormClosing(e);
        }

        private async Task InitializeBrowserEnvironmentAsync()
        {
            try
            {
                string version = null;
                try
                {
                    version = CoreWebView2Environment.GetAvailableBrowserVersionString();
                }
                catch
                {
                    version = null;
                }

                if (string.IsNullOrEmpty(version))
                {
                    ShowMissingWebView2RuntimeMessage();
                    return;
                }

                if (_environment == null)
                {
                    string userDataFolder = Path.Combine(Settings.GetAppDataDirectory(), "UserData");
                    Directory.CreateDirectory(userDataFolder);

                    CoreWebView2EnvironmentOptions options = _securityManager.CreateEnvironmentOptions();
                    _environment = await CoreWebView2Environment.CreateAsync(null, userDataFolder, options);
                }

                await InitializeSidebarWebViewAsync();
                OpenStartupTabs();
            }
            catch (WebView2RuntimeNotFoundException)
            {
                ShowMissingWebView2RuntimeMessage();
            }
            catch (Exception ex)
            {
                ShowStatusMessage("Startup error: " + ex.Message);
            }
        }

        private async Task InitializeSidebarWebViewAsync()
        {
            try
            {
                await _sidebarWebView.EnsureCoreWebView2Async(_environment);
                CoreWebView2 core = _sidebarWebView.CoreWebView2;
                if (core == null)
                {
                    return;
                }

                BrowserTab.AttachControllerAcceleratorHandler(_sidebarWebView, OnSidebarAcceleratorKeyPressed);

                string uiFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ui");
                if (Directory.Exists(uiFolder))
                {
                    core.SetVirtualHostNameToFolderMapping(
                        "app.browser",
                        uiFolder,
                        CoreWebView2HostResourceAccessKind.Allow);
                }

                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.IsZoomControlEnabled = false;

                core.WebMessageReceived += OnSidebarWebMessageReceived;
                core.NavigationCompleted += delegate
                {
                    _sidebarReady = true;
                    PushFullStateToSidebar();
                };

                core.Navigate(SidebarUrl);
            }
            catch (Exception ex)
            {
                ShowStatusMessage("Sidebar initialization error: " + ex.Message);
            }
        }

        private void OpenStartupTabs()
        {
            try
            {
                bool openedAny = false;

                if (!_isPrivateWindow && _settings != null)
                {
                    // 1. Reopen pinned tabs
                    for (int i = 0; i < _settings.PinnedUrls.Count; i++)
                    {
                        string pinnedUrl = _settings.PinnedUrls[i];
                        if (!string.IsNullOrWhiteSpace(pinnedUrl))
                        {
                            CreateNewTab(pinnedUrl, !openedAny, true);
                            openedAny = true;
                        }
                    }

                    // 2. Restore previous session tabs if enabled
                    if (_settings.ReopenPreviousTabs)
                    {
                        for (int i = 0; i < _settings.SessionUrls.Count; i++)
                        {
                            string sessionUrl = _settings.SessionUrls[i];
                            if (!string.IsNullOrWhiteSpace(sessionUrl))
                            {
                                CreateNewTab(sessionUrl, !openedAny, false);
                                openedAny = true;
                            }
                        }
                    }
                }

                // 3. Open command-line argument file/URL if provided
                if (!string.IsNullOrWhiteSpace(_startupArgumentUrl))
                {
                    string resolved = BrowserTab.ResolveInputToUrl(_startupArgumentUrl, _settings);
                    CreateNewTab(resolved, true, false);
                    openedAny = true;
                }

                // 4. Otherwise open the local New Tab page
                if (!openedAny)
                {
                    CreateNewTab(NewTabUrl, true, false);
                }
            }
            catch (Exception ex)
            {
                ShowStatusMessage("Startup tab error: " + ex.Message);
            }
        }

        private void ShowMissingWebView2RuntimeMessage()
        {
            try
            {
                DialogResult result = MessageBox.Show(
                    "Microsoft Edge WebView2 Runtime is required to display web pages.\n\n" +
                    "You can download it from:\n" +
                    "https://developer.microsoft.com/microsoft-edge/webview2/\n\n" +
                    "Click OK to open the download page in your default browser.",
                    BrowserName + " - WebView2 Runtime Missing",
                    MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Warning);

                if (result == DialogResult.OK)
                {
                    Process.Start("https://developer.microsoft.com/microsoft-edge/webview2/");
                }
            }
            catch
            {
            }
        }

        // Creates a new tab and syncs the vertical tab list in the sidebar
        public void CreateNewTab(string url, bool switchToTab)
        {
            CreateNewTab(url, switchToTab, false);
        }

        public void CreateNewTab(string url, bool switchToTab, bool isPinned)
        {
            try
            {
                if (_environment == null)
                {
                    return;
                }

                string targetUrl = string.IsNullOrWhiteSpace(url) ? NewTabUrl : url;
                BrowserTab tab = new BrowserTab(
                    this,
                    _environment,
                    _adBlocker,
                    _securityManager,
                    _settings,
                    targetUrl,
                    _isPrivateWindow,
                    isPinned);

                if (isPinned)
                {
                    // Insert pinned tabs together at the front of the list
                    int insertIdx = 0;
                    while (insertIdx < _tabs.Count && _tabs[insertIdx].IsPinned)
                    {
                        insertIdx++;
                    }
                    _tabs.Insert(insertIdx, tab);
                }
                else
                {
                    _tabs.Add(tab);
                }

                _contentPanel.Controls.Add(tab.Control);

                if (switchToTab || _activeTab == null)
                {
                    SwitchToTab(tab);
                }
                else
                {
                    tab.Control.Visible = false;
                    tab.SetActiveState(false);
                    PushFullStateToSidebar();
                }

                Task initTask = tab.InitializeAsync();
            }
            catch (Exception ex)
            {
                ShowStatusMessage("Could not create tab: " + ex.Message);
            }
        }

        public void SwitchToTab(BrowserTab targetTab)
        {
            try
            {
                if (targetTab == null || !_tabs.Contains(targetTab))
                {
                    return;
                }

                _activeTab = targetTab;

                for (int i = 0; i < _tabs.Count; i++)
                {
                    BrowserTab t = _tabs[i];
                    bool isCurrent = (t == targetTab);
                    t.Control.Visible = isCurrent;
                    t.SetActiveState(isCurrent);
                }

                targetTab.Control.BringToFront();
                if (_isSidebarOverlayActive)
                {
                    _sidebarHost.BringToFront();
                }

                Text = _activeTab.Title + (_isPrivateWindow ? (" - " + BrowserName + " (Private)") : (" - " + BrowserName));
                PushFullStateToSidebar();
            }
            catch (Exception ex)
            {
                ShowStatusMessage("Tab switch error: " + ex.Message);
            }
        }

        public void CloseTab(BrowserTab tab)
        {
            try
            {
                if (tab == null || !_tabs.Contains(tab))
                {
                    return;
                }

                if (!_isPrivateWindow && !string.IsNullOrWhiteSpace(tab.CurrentUrl))
                {
                    _closedTabUrls.Push(tab.CurrentUrl);
                }

                int index = _tabs.IndexOf(tab);
                _tabs.Remove(tab);

                if (tab.Control != null)
                {
                    _contentPanel.Controls.Remove(tab.Control);
                }

                tab.Dispose();

                if (_tabs.Count == 0)
                {
                    Close();
                    return;
                }

                if (_activeTab == tab)
                {
                    int nextIndex = Math.Min(index, _tabs.Count - 1);
                    SwitchToTab(_tabs[nextIndex]);
                }
                else
                {
                    PushFullStateToSidebar();
                }
            }
            catch (Exception ex)
            {
                ShowStatusMessage("Close tab error: " + ex.Message);
            }
        }

        public void CloseOtherTabs(BrowserTab keepTab)
        {
            try
            {
                if (keepTab == null || !_tabs.Contains(keepTab))
                {
                    return;
                }

                for (int i = _tabs.Count - 1; i >= 0; i--)
                {
                    BrowserTab t = _tabs[i];
                    if (t != keepTab && !t.IsPinned)
                    {
                        if (!_isPrivateWindow && !string.IsNullOrWhiteSpace(t.CurrentUrl))
                        {
                            _closedTabUrls.Push(t.CurrentUrl);
                        }
                        _tabs.RemoveAt(i);
                        if (t.Control != null)
                        {
                            _contentPanel.Controls.Remove(t.Control);
                        }
                        t.Dispose();
                    }
                }

                SwitchToTab(keepTab);
            }
            catch
            {
            }
        }

        public void ReopenClosedTab()
        {
            try
            {
                if (_closedTabUrls.Count > 0)
                {
                    string lastUrl = _closedTabUrls.Pop();
                    CreateNewTab(lastUrl, true, false);
                }
            }
            catch
            {
            }
        }

        public void CycleTabs(int direction)
        {
            try
            {
                if (_tabs.Count <= 1 || _activeTab == null)
                {
                    return;
                }

                int currentIndex = _tabs.IndexOf(_activeTab);
                int nextIndex = (currentIndex + direction + _tabs.Count) % _tabs.Count;
                SwitchToTab(_tabs[nextIndex]);
            }
            catch
            {
            }
        }

        public void SwitchToTabIndex(int index)
        {
            try
            {
                if (index >= 0 && index < _tabs.Count)
                {
                    SwitchToTab(_tabs[index]);
                }
            }
            catch
            {
            }
        }

        private BrowserTab FindTabById(int id)
        {
            for (int i = 0; i < _tabs.Count; i++)
            {
                if (_tabs[i].Id == id)
                {
                    return _tabs[i];
                }
            }
            return null;
        }

        public void OnTabStateChanged(BrowserTab tab)
        {
            try
            {
                if (InvokeRequired)
                {
                    BeginInvoke(new Action<BrowserTab>(OnTabStateChanged), tab);
                    return;
                }

                if (tab == _activeTab && _activeTab != null)
                {
                    Text = _activeTab.Title + (_isPrivateWindow ? (" - " + BrowserName + " (Private)") : (" - " + BrowserName));
                }

                PushFullStateToSidebar();
            }
            catch
            {
            }
        }

        // Sends complete current tab, navigation, security, and theme state to ui/sidebar.html
        public void PushFullStateToSidebar()
        {
            try
            {
                if (!_sidebarReady || _sidebarWebView == null || _sidebarWebView.CoreWebView2 == null)
                {
                    return;
                }

                string activeUrl = (_activeTab != null) ? (_activeTab.CurrentUrl ?? "") : "";
                string activeHost = "";
                bool isSecure = true;

                if (activeUrl.StartsWith("https://app.browser/warning.html", StringComparison.OrdinalIgnoreCase))
                {
                    isSecure = false;
                    activeHost = "Security Warning";
                }
                else if (activeUrl.StartsWith("https://app.browser/", StringComparison.OrdinalIgnoreCase))
                {
                    isSecure = true;
                    activeHost = BrowserName;
                }
                else
                {
                    Uri uri;
                    if (Uri.TryCreate(activeUrl, UriKind.Absolute, out uri))
                    {
                        activeHost = uri.Host;
                        isSecure = string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(uri.Scheme, "chrome-extension", StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(uri.Scheme, "file", StringComparison.OrdinalIgnoreCase);
                        if (!string.IsNullOrEmpty(activeHost) &&
                            _securityManager != null &&
                            _securityManager.IsCertificateErrorAllowedForHost(activeHost))
                        {
                            isSecure = false;
                        }
                    }
                }

                bool adblockSiteOn = (_adBlocker == null) || _adBlocker.IsAdBlockEnabledForHost(activeHost);
                string sitePermsJson = (_settings != null) ? _settings.BuildSitePermissionsJson(activeHost) : "{}";

                StringBuilder sb = new StringBuilder();
                sb.Append("{");
                sb.Append("\"type\":\"state\",");
                sb.Append("\"isPrivate\":").Append(_isPrivateWindow ? "true" : "false").Append(",");
                sb.Append("\"searchEngine\":\"").Append(Settings.JsonEscape(Settings.NormalizeSearchEngine(_settings.SearchEngine))).Append("\",");
                sb.Append("\"theme\":\"").Append(Settings.JsonEscape(_settings.Theme)).Append("\",");
                sb.Append("\"effectiveDark\":").Append(_settings.IsEffectiveDarkMode() ? "true" : "false").Append(",");
                sb.Append("\"collapsed\":").Append(_settings.SidebarCollapsed ? "true" : "false").Append(",");
                sb.Append("\"activeTabId\":").Append(_activeTab != null ? _activeTab.Id : -1).Append(",");
                sb.Append("\"activeUrl\":\"").Append(Settings.JsonEscape(activeUrl)).Append("\",");
                sb.Append("\"activeHost\":\"").Append(Settings.JsonEscape(activeHost)).Append("\",");
                sb.Append("\"isSecure\":").Append(isSecure ? "true" : "false").Append(",");
                sb.Append("\"canGoBack\":").Append((_activeTab != null && _activeTab.CanGoBack) ? "true" : "false").Append(",");
                sb.Append("\"canGoForward\":").Append((_activeTab != null && _activeTab.CanGoForward) ? "true" : "false").Append(",");
                sb.Append("\"isLoading\":").Append((_activeTab != null && _activeTab.IsLoading) ? "true" : "false").Append(",");
                sb.Append("\"adblockEnabled\":").Append(adblockSiteOn ? "true" : "false").Append(",");
                sb.Append("\"permissions\":").Append(sitePermsJson).Append(",");

                sb.Append("\"tabs\":[");
                for (int i = 0; i < _tabs.Count; i++)
                {
                    BrowserTab t = _tabs[i];
                    if (i > 0) sb.Append(",");
                    sb.Append("{");
                    sb.Append("\"id\":").Append(t.Id).Append(",");
                    sb.Append("\"title\":\"").Append(Settings.JsonEscape(t.Title)).Append("\",");
                    sb.Append("\"url\":\"").Append(Settings.JsonEscape(t.CurrentUrl)).Append("\",");
                    sb.Append("\"favicon\":\"").Append(Settings.JsonEscape(t.FaviconUrl)).Append("\",");
                    sb.Append("\"pinned\":").Append(t.IsPinned ? "true" : "false").Append(",");
                    sb.Append("\"loading\":").Append(t.IsLoading ? "true" : "false").Append(",");
                    sb.Append("\"playingAudio\":").Append(t.IsPlayingAudio ? "true" : "false").Append(",");
                    sb.Append("\"muted\":").Append(t.IsMuted ? "true" : "false");
                    sb.Append("}");
                }
                sb.Append("]");
                sb.Append("}");

                _sidebarWebView.CoreWebView2.PostWebMessageAsJson(sb.ToString());
            }
            catch
            {
            }
        }

        // Sends settings JSON to a specific internal tab (newtab.html or settings.html)
        public void BroadcastSettingsToTab(BrowserTab tab)
        {
            try
            {
                if (tab == null || _settings == null)
                {
                    return;
                }

                string ver = "";
                try
                {
                    if (_environment != null) ver = _environment.BrowserVersionString;
                }
                catch
                {
                }

                string wpUrl = "";
                if (!string.IsNullOrWhiteSpace(_settings.WallpaperFile))
                {
                    string wpFull = Path.Combine(Settings.GetWallpaperDirectory(), _settings.WallpaperFile);
                    if (File.Exists(wpFull))
                    {
                        wpUrl = "https://wallpaper.browser/" + Uri.EscapeDataString(_settings.WallpaperFile) + "?t=" + DateTime.UtcNow.Ticks;
                    }
                }

                string json = _settings.ToJson(ver, wpUrl);
                tab.PostInternalJsonMessage(json);
            }
            catch
            {
            }
        }

        // Synchronizes settings and search engine across all open windows, sidebars, newtab pages, and settings tabs
        public static void BroadcastSettingsAllWindows(Settings updatedSettings)
        {
            try
            {
                for (int w = 0; w < OpenWindows.Count; w++)
                {
                    MainForm win = OpenWindows[w];
                    if (win == null || win.IsDisposed)
                    {
                        continue;
                    }

                    win._settings = updatedSettings;
                    NativeMethods.ApplyWindowTheme(win.Handle, updatedSettings.IsEffectiveDarkMode());
                    win.PushFullStateToSidebar();

                    for (int i = 0; i < win._tabs.Count; i++)
                    {
                        win._tabs[i].ApplyUpdatedSettings();
                        win.BroadcastSettingsToTab(win._tabs[i]);
                    }
                }
            }
            catch
            {
            }
        }

        // Displays a non-blocking "Pop-up blocked" banner inside the sidebar with an "Allow for this site" button
        public void NotifyPopupBlocked(string host, string blockedUrl)
        {
            try
            {
                if (InvokeRequired)
                {
                    BeginInvoke(new Action<string, string>(NotifyPopupBlocked), host, blockedUrl);
                    return;
                }

                if (!_sidebarReady || _sidebarWebView == null || _sidebarWebView.CoreWebView2 == null)
                {
                    return;
                }

                string json = "{\"type\":\"popupBlocked\",\"host\":\"" + Settings.JsonEscape(host ?? "") +
                              "\",\"url\":\"" + Settings.JsonEscape(blockedUrl ?? "") + "\"}";
                _sidebarWebView.CoreWebView2.PostWebMessageAsJson(json);
            }
            catch
            {
            }
        }

        // Displays a modern permission request card inside the sidebar ("example.com wants to use your camera — Allow / Block")
        public void PromptSitePermission(string host, string permissionKind, string displayLabel, Action<bool> callback)
        {
            try
            {
                if (InvokeRequired)
                {
                    BeginInvoke(new Action<string, string, string, Action<bool>>(PromptSitePermission), host, permissionKind, displayLabel, callback);
                    return;
                }

                int promptId = _nextPermissionPromptId++;
                _pendingPermissions[promptId] = callback;
                _pendingPermissionHosts[promptId] = host ?? "";
                _pendingPermissionKinds[promptId] = permissionKind ?? "";

                // Ensure sidebar is visible if collapsed so user sees the prompt
                if (_settings.SidebarCollapsed && !_isSidebarOverlayActive)
                {
                    ShowSidebarOverlay(false);
                }

                if (_sidebarReady && _sidebarWebView != null && _sidebarWebView.CoreWebView2 != null)
                {
                    string json = "{\"type\":\"permissionPrompt\",\"id\":" + promptId +
                                  ",\"host\":\"" + Settings.JsonEscape(host ?? "This site") +
                                  "\",\"permission\":\"" + Settings.JsonEscape(displayLabel ?? "access a feature") + "\"}";
                    _sidebarWebView.CoreWebView2.PostWebMessageAsJson(json);
                }
                else
                {
                    callback(false);
                }
            }
            catch
            {
                try { callback(false); } catch { }
            }
        }

        private void OnSidebarWebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                string msg = e.TryGetWebMessageAsString();
                if (!string.IsNullOrEmpty(msg))
                {
                    HandleCommandString(null, msg);
                }
            }
            catch
            {
            }
        }

        public void HandleInternalPageMessage(BrowserTab sourceTab, string message)
        {
            HandleCommandString(sourceTab, message);
        }

        // Handles all "command|arg1|arg2" messages sent from sidebar.html, newtab.html, settings.html, and warning.html
        private async void HandleCommandString(BrowserTab sourceTab, string rawMessage)
        {
            try
            {
                if (string.IsNullOrEmpty(rawMessage))
                {
                    return;
                }

                string[] parts = rawMessage.Split('|');
                string cmd = parts[0];
                string arg1 = parts.Length > 1 ? parts[1] : "";
                string arg2 = parts.Length > 2 ? parts[2] : "";
                string arg3 = parts.Length > 3 ? parts[3] : "";

                if (cmd == "nav")
                {
                    if (_activeTab != null)
                    {
                        _activeTab.Navigate(arg1);
                        _activeTab.Control.Focus();
                    }
                    if (_isSidebarOverlayActive)
                    {
                        HideSidebarOverlay();
                    }
                }
                else if (cmd == "back")
                {
                    if (_activeTab != null) _activeTab.GoBack();
                }
                else if (cmd == "forward")
                {
                    if (_activeTab != null) _activeTab.GoForward();
                }
                else if (cmd == "reload")
                {
                    if (_activeTab != null)
                    {
                        if (_activeTab.IsLoading) _activeTab.Stop();
                        else _activeTab.Reload();
                    }
                }
                else if (cmd == "toggleSidebar")
                {
                    ToggleSidebarCollapsed();
                }
                else if (cmd == "setSearchEngine")
                {
                    _settings.SearchEngine = Settings.NormalizeSearchEngine(arg1);
                    _settings.Save();
                    BroadcastSettingsAllWindows(_settings);
                }
                else if (cmd == "newTab")
                {
                    string target = string.IsNullOrWhiteSpace(arg1) ? NewTabUrl : arg1;
                    CreateNewTab(target, true, false);
                }
                else if (cmd == "selectTab")
                {
                    int id;
                    if (int.TryParse(arg1, out id))
                    {
                        BrowserTab t = FindTabById(id);
                        if (t != null) SwitchToTab(t);
                    }
                }
                else if (cmd == "closeTab")
                {
                    int id;
                    if (int.TryParse(arg1, out id))
                    {
                        BrowserTab t = FindTabById(id);
                        if (t != null) CloseTab(t);
                    }
                }
                else if (cmd == "pinTab")
                {
                    int id;
                    if (int.TryParse(arg1, out id))
                    {
                        BrowserTab t = FindTabById(id);
                        if (t != null)
                        {
                            t.IsPinned = !t.IsPinned;
                            ReorderPinnedTabsFirst();
                            PushFullStateToSidebar();
                        }
                    }
                }
                else if (cmd == "muteTab")
                {
                    int id;
                    if (int.TryParse(arg1, out id))
                    {
                        BrowserTab t = FindTabById(id);
                        if (t != null) t.ToggleMute();
                    }
                }
                else if (cmd == "duplicateTab")
                {
                    int id;
                    if (int.TryParse(arg1, out id))
                    {
                        BrowserTab t = FindTabById(id);
                        if (t != null) CreateNewTab(t.CurrentUrl, true, t.IsPinned);
                    }
                }
                else if (cmd == "reloadTab")
                {
                    int id;
                    if (int.TryParse(arg1, out id))
                    {
                        BrowserTab t = FindTabById(id);
                        if (t != null) t.Reload();
                    }
                }
                else if (cmd == "closeOtherTabs")
                {
                    int id;
                    if (int.TryParse(arg1, out id))
                    {
                        BrowserTab t = FindTabById(id);
                        if (t != null) CloseOtherTabs(t);
                    }
                }
                else if (cmd == "reorderTab")
                {
                    int fromId, toId;
                    if (int.TryParse(arg1, out fromId) && int.TryParse(arg2, out toId) && fromId != toId)
                    {
                        BrowserTab fromTab = FindTabById(fromId);
                        BrowserTab toTab = FindTabById(toId);
                        if (fromTab != null && toTab != null && fromTab.IsPinned == toTab.IsPinned)
                        {
                            _tabs.Remove(fromTab);
                            int targetIdx = _tabs.IndexOf(toTab);
                            _tabs.Insert(targetIdx, fromTab);
                            PushFullStateToSidebar();
                        }
                    }
                }
                else if (cmd == "openShieldDashboard")
                {
                    OpenAdBlockerDashboard();
                }
                else if (cmd == "toggleSiteAdblock")
                {
                    if (!string.IsNullOrWhiteSpace(arg1) && _adBlocker != null)
                    {
                        _adBlocker.ToggleAdBlockForHost(arg1);
                        PushFullStateToSidebar();
                        if (_activeTab != null) _activeTab.Reload();
                    }
                }
                else if (cmd == "resetSitePermissions")
                {
                    if (!string.IsNullOrWhiteSpace(arg1))
                    {
                        _settings.ResetPermissionsForHost(arg1);
                        PushFullStateToSidebar();
                        if (_activeTab != null) _activeTab.Reload();
                    }
                }
                else if (cmd == "permissionDecision")
                {
                    int promptId;
                    if (int.TryParse(arg1, out promptId))
                    {
                        bool allow = string.Equals(arg2, "allow", StringComparison.OrdinalIgnoreCase);
                        Action<bool> cb;
                        if (_pendingPermissions.TryGetValue(promptId, out cb))
                        {
                            _pendingPermissions.Remove(promptId);
                            string host = _pendingPermissionHosts.ContainsKey(promptId) ? _pendingPermissionHosts[promptId] : "";
                            string kind = _pendingPermissionKinds.ContainsKey(promptId) ? _pendingPermissionKinds[promptId] : "";
                            _pendingPermissionHosts.Remove(promptId);
                            _pendingPermissionKinds.Remove(promptId);

                            if (!string.IsNullOrEmpty(host) && !string.IsNullOrEmpty(kind))
                            {
                                _settings.SetPermissionDecision(host, kind, allow ? "allow" : "block");
                            }

                            cb(allow);
                            PushFullStateToSidebar();
                        }
                    }
                }
                else if (cmd == "allowPopupHost")
                {
                    if (!string.IsNullOrWhiteSpace(arg1))
                    {
                        _securityManager.AllowPopupsForHost(arg1);
                        if (!string.IsNullOrWhiteSpace(arg2))
                        {
                            CreateNewTab(arg2, true, false);
                        }
                    }
                }
                else if (cmd == "openDownloads")
                {
                    if (_activeTab != null) _activeTab.OpenDefaultDownloadDialog();
                }
                else if (cmd == "openPrivateWindow")
                {
                    OpenNewPrivateWindow();
                }
                else if (cmd == "openSettings")
                {
                    OpenOrSwitchToSettingsTab();
                }
                else if (cmd == "clearData")
                {
                    string scope = string.IsNullOrWhiteSpace(arg1) ? "all" : arg1;
                    if (_activeTab != null)
                    {
                        await _activeTab.ClearBrowsingDataAsync(scope);
                    }
                }
                else if (cmd == "popupState")
                {
                    _isSidebarPopupOpen = string.Equals(arg1, "open", StringComparison.OrdinalIgnoreCase);
                }
                else if (cmd == "requestSettings")
                {
                    if (sourceTab != null) BroadcastSettingsToTab(sourceTab);
                    PushFullStateToSidebar();
                }
                else if (cmd == "saveSetting")
                {
                    ApplySettingChange(arg1, arg2);
                }
                else if (cmd == "pickWallpaper")
                {
                    PickCustomWallpaper();
                }
                else if (cmd == "clearWallpaper")
                {
                    _settings.WallpaperFile = "";
                    _settings.Save();
                    BroadcastSettingsAllWindows(_settings);
                }
                else if (cmd == "addShortcut")
                {
                    if (!string.IsNullOrWhiteSpace(arg2) && _settings.Shortcuts.Count < 8)
                    {
                        string title = string.IsNullOrWhiteSpace(arg1) ? arg2 : arg1;
                        string url = BrowserTab.ResolveInputToUrl(arg2, _settings);
                        _settings.Shortcuts.Add(new ShortcutTile(title, url));
                        _settings.Save();
                        BroadcastSettingsAllWindows(_settings);
                    }
                }
                else if (cmd == "removeShortcut")
                {
                    int idx;
                    if (int.TryParse(arg1, out idx) && idx >= 0 && idx < _settings.Shortcuts.Count)
                    {
                        _settings.Shortcuts.RemoveAt(idx);
                        _settings.Save();
                        BroadcastSettingsAllWindows(_settings);
                    }
                }
                else if (cmd == "warningGoBack")
                {
                    BrowserTab targetTab = sourceTab ?? _activeTab;
                    if (targetTab != null)
                    {
                        if (targetTab.CanGoBack) targetTab.GoBack();
                        else targetTab.Navigate(NewTabUrl);
                    }
                }
                else if (cmd == "warningProceed")
                {
                    // arg1 = kind (http or cert), arg2 = host, arg3 = targetUrl
                    BrowserTab targetTab = sourceTab ?? _activeTab;
                    if (targetTab != null && !string.IsNullOrWhiteSpace(arg3))
                    {
                        if (string.Equals(arg1, "cert", StringComparison.OrdinalIgnoreCase))
                        {
                            _securityManager.AllowCertificateErrorForHostInSession(arg2);
                        }
                        else
                        {
                            _securityManager.AllowHttpForHostInSession(arg2);
                        }
                        targetTab.Navigate(arg3);
                    }
                }
            }
            catch (Exception ex)
            {
                ShowStatusMessage("Command error: " + ex.Message);
            }
        }

        private void ApplySettingChange(string key, string val)
        {
            if (_settings == null || string.IsNullOrWhiteSpace(key))
            {
                return;
            }

            bool bVal = string.Equals(val, "true", StringComparison.OrdinalIgnoreCase) || val == "1";

            if (string.Equals(key, "searchEngine", StringComparison.OrdinalIgnoreCase))
                _settings.SearchEngine = Settings.NormalizeSearchEngine(val);
            else if (string.Equals(key, "theme", StringComparison.OrdinalIgnoreCase))
                _settings.Theme = val;
            else if (string.Equals(key, "reopenPreviousTabs", StringComparison.OrdinalIgnoreCase))
                _settings.ReopenPreviousTabs = bVal;
            else if (string.Equals(key, "trackingPrevention", StringComparison.OrdinalIgnoreCase))
                _settings.TrackingPrevention = string.Equals(val, "balanced", StringComparison.OrdinalIgnoreCase) ? "balanced" : "strict";
            else if (string.Equals(key, "smartScreenEnabled", StringComparison.OrdinalIgnoreCase))
                _settings.SmartScreenEnabled = bVal;
            else if (string.Equals(key, "httpsFirstEnabled", StringComparison.OrdinalIgnoreCase))
                _settings.HttpsFirstEnabled = bVal;
            else if (string.Equals(key, "blockPopups", StringComparison.OrdinalIgnoreCase))
                _settings.BlockPopups = bVal;
            else if (string.Equals(key, "webRtcLeakProtection", StringComparison.OrdinalIgnoreCase))
                _settings.WebRtcLeakProtection = bVal;
            else if (string.Equals(key, "blockThirdPartyCookies", StringComparison.OrdinalIgnoreCase))
                _settings.BlockThirdPartyCookies = bVal;
            else if (string.Equals(key, "globalPrivacyControl", StringComparison.OrdinalIgnoreCase))
                _settings.GlobalPrivacyControl = bVal;
            else if (string.Equals(key, "warnDangerousDownloads", StringComparison.OrdinalIgnoreCase))
                _settings.WarnDangerousDownloads = bVal;
            else if (string.Equals(key, "offerSavePasswords", StringComparison.OrdinalIgnoreCase))
                _settings.OfferSavePasswords = bVal;
            else if (string.Equals(key, "autofillForms", StringComparison.OrdinalIgnoreCase))
                _settings.AutofillForms = bVal;
            else if (string.Equals(key, "clearOnExit", StringComparison.OrdinalIgnoreCase))
                _settings.ClearOnExit = bVal;

            _settings.Save();
            BroadcastSettingsAllWindows(_settings);
        }

        private void PickCustomWallpaper()
        {
            try
            {
                using (OpenFileDialog ofd = new OpenFileDialog())
                {
                    ofd.Title = "Choose New Tab Wallpaper Image";
                    ofd.Filter = "Image Files (*.jpg;*.jpeg;*.png;*.webp)|*.jpg;*.jpeg;*.png;*.webp";
                    if (ofd.ShowDialog(this) == DialogResult.OK && File.Exists(ofd.FileName))
                    {
                        string ext = Path.GetExtension(ofd.FileName);
                        string targetName = "custom_wallpaper" + ext;
                        string destPath = Path.Combine(Settings.GetWallpaperDirectory(), targetName);
                        File.Copy(ofd.FileName, destPath, true);
                        _settings.WallpaperFile = targetName;
                        _settings.Save();
                        BroadcastSettingsAllWindows(_settings);
                    }
                }
            }
            catch (Exception ex)
            {
                ShowStatusMessage("Wallpaper error: " + ex.Message);
            }
        }

        private void ReorderPinnedTabsFirst()
        {
            List<BrowserTab> pinned = new List<BrowserTab>();
            List<BrowserTab> normal = new List<BrowserTab>();
            for (int i = 0; i < _tabs.Count; i++)
            {
                if (_tabs[i].IsPinned) pinned.Add(_tabs[i]);
                else normal.Add(_tabs[i]);
            }
            _tabs.Clear();
            _tabs.AddRange(pinned);
            _tabs.AddRange(normal);
        }

        public void OpenAdBlockerDashboard()
        {
            try
            {
                if (_adBlocker != null)
                {
                    string dashboardUrl = _adBlocker.GetDashboardUrl();
                    if (!string.IsNullOrEmpty(dashboardUrl))
                    {
                        CreateNewTab(dashboardUrl, true, false);
                        return;
                    }
                }

                long count = (_adBlocker != null) ? _adBlocker.BlockedCount : 0;
                MessageBox.Show(
                    "Built-in 100-Domain Ad & Tracker Blocker is active.\n\n" +
                    "Blocked ad/tracker requests this session: " + count,
                    BrowserName + " Shield",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch
            {
            }
        }

        public void OpenNewPrivateWindow()
        {
            try
            {
                MainForm privateWin = new MainForm(true, null, _environment);
                privateWin.Show();
            }
            catch (Exception ex)
            {
                ShowStatusMessage("Private window error: " + ex.Message);
            }
        }

        public void OpenOrSwitchToSettingsTab()
        {
            try
            {
                for (int i = 0; i < _tabs.Count; i++)
                {
                    if (_tabs[i].CurrentUrl != null &&
                        _tabs[i].CurrentUrl.StartsWith(SettingsUrl, StringComparison.OrdinalIgnoreCase))
                    {
                        SwitchToTab(_tabs[i]);
                        return;
                    }
                }
                CreateNewTab(SettingsUrl, true, false);
            }
            catch
            {
            }
        }

        public void OpenFileWithDialog()
        {
            try
            {
                using (OpenFileDialog ofd = new OpenFileDialog())
                {
                    ofd.Title = "Open File in " + BrowserName;
                    ofd.Filter = "PDF & Web Files (*.pdf;*.html;*.htm;*.svg;*.png;*.jpg)|*.pdf;*.html;*.htm;*.svg;*.png;*.jpg|PDF Documents (*.pdf)|*.pdf|All Files (*.*)|*.*";
                    if (ofd.ShowDialog(this) == DialogResult.OK && File.Exists(ofd.FileName))
                    {
                        string fileUri = new Uri(ofd.FileName).AbsoluteUri;
                        CreateNewTab(fileUri, true, false);
                    }
                }
            }
            catch (Exception ex)
            {
                ShowStatusMessage("Open file error: " + ex.Message);
            }
        }

        // Drag-and-drop PDF or local file support
        private void OnFormDragEnter(object sender, DragEventArgs e)
        {
            try
            {
                if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    e.Effect = DragDropEffects.Copy;
                }
                else
                {
                    e.Effect = DragDropEffects.None;
                }
            }
            catch
            {
            }
        }

        private void OnFormDragDrop(object sender, DragEventArgs e)
        {
            try
            {
                if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (files != null)
                    {
                        for (int i = 0; i < files.Length; i++)
                        {
                            if (File.Exists(files[i]))
                            {
                                string uri = new Uri(files[i]).AbsoluteUri;
                                CreateNewTab(uri, true, false);
                            }
                        }
                    }
                }
            }
            catch
            {
            }
        }

        // Sidebar resize splitter mouse handlers (200px to 400px)
        private void OnResizeGripMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _isResizingSidebar = true;
                _resizeStartX = Cursor.Position.X;
                _resizeStartWidth = _sidebarHost.Width;
            }
        }

        private void OnResizeGripMouseMove(object sender, MouseEventArgs e)
        {
            if (_isResizingSidebar)
            {
                int delta = Cursor.Position.X - _resizeStartX;
                int newWidth = _resizeStartWidth + delta;
                if (newWidth < 200) newWidth = 200;
                if (newWidth > 400) newWidth = 400;
                _sidebarHost.Width = newWidth;
            }
        }

        private void OnResizeGripMouseUp(object sender, MouseEventArgs e)
        {
            if (_isResizingSidebar)
            {
                _isResizingSidebar = false;
                _settings.SidebarWidth = _sidebarHost.Width;
                _settings.Save();
            }
        }

        // Sidebar collapse & hover-reveal overlay behavior
        public void ToggleSidebarCollapsed()
        {
            try
            {
                _settings.SidebarCollapsed = !_settings.SidebarCollapsed;
                _settings.Save();
                _isSidebarOverlayActive = false;
                ApplySidebarDockState();
                PushFullStateToSidebar();
            }
            catch
            {
            }
        }

        private void ApplySidebarDockState()
        {
            if (_isVideoFullScreen)
            {
                _sidebarHost.Visible = false;
                _resizeGrip.Visible = false;
                return;
            }

            if (_settings.SidebarCollapsed)
            {
                _sidebarHost.Visible = false;
                _resizeGrip.Visible = false;
                _sidebarHost.Dock = DockStyle.None;
            }
            else
            {
                _sidebarHost.Dock = DockStyle.Left;
                _sidebarHost.Width = _settings.SidebarWidth;
                _sidebarHost.Visible = true;
                _resizeGrip.Visible = true;
            }
        }

        private void ShowSidebarOverlay(bool focusAddressBar)
        {
            try
            {
                if (!_settings.SidebarCollapsed || _isVideoFullScreen)
                {
                    if (focusAddressBar) FocusSidebarAddressBar();
                    return;
                }

                _isSidebarOverlayActive = true;
                _mouseLeftSidebarUtc = DateTime.MaxValue;
                _sidebarHost.Dock = DockStyle.None;
                _sidebarHost.Bounds = new Rectangle(0, 0, _settings.SidebarWidth, ClientSize.Height);
                _sidebarHost.Visible = true;
                _sidebarHost.BringToFront();

                if (focusAddressBar)
                {
                    FocusSidebarAddressBar();
                }
            }
            catch
            {
            }
        }

        private void HideSidebarOverlay()
        {
            try
            {
                if (!_isSidebarOverlayActive)
                {
                    return;
                }

                _isSidebarOverlayActive = false;
                _mouseLeftSidebarUtc = DateTime.MaxValue;
                if (_settings.SidebarCollapsed)
                {
                    _sidebarHost.Visible = false;
                }
            }
            catch
            {
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_isSidebarOverlayActive && _sidebarHost != null)
            {
                _sidebarHost.Height = ClientSize.Height;
            }
        }

        private void OnHoverRevealTimerTick(object sender, EventArgs e)
        {
            try
            {
                if (_isVideoFullScreen || !_settings.SidebarCollapsed)
                {
                    return;
                }

                if (Form.ActiveForm != this || WindowState == FormWindowState.Minimized)
                {
                    return;
                }

                Point clientPt = PointToClient(Cursor.Position);
                bool insideWindow = clientPt.X >= 0 && clientPt.X <= ClientSize.Width &&
                                    clientPt.Y >= 0 && clientPt.Y <= ClientSize.Height;

                if (!_isSidebarOverlayActive)
                {
                    // Reveal overlay when cursor touches the far left 6 pixels of the window
                    if (insideWindow && clientPt.X <= 6)
                    {
                        ShowSidebarOverlay(false);
                    }
                }
                else
                {
                    // Keep overlay open if mouse is inside sidebar, or a popup/menu/address bar is active
                    bool insideSidebar = clientPt.X >= 0 && clientPt.X <= (_sidebarHost.Width + 8) &&
                                         clientPt.Y >= 0 && clientPt.Y <= ClientSize.Height;

                    if (insideSidebar || _isSidebarPopupOpen)
                    {
                        _mouseLeftSidebarUtc = DateTime.MaxValue;
                    }
                    else
                    {
                        if (_mouseLeftSidebarUtc == DateTime.MaxValue)
                        {
                            _mouseLeftSidebarUtc = DateTime.UtcNow;
                        }
                        else if ((DateTime.UtcNow - _mouseLeftSidebarUtc).TotalMilliseconds >= 500)
                        {
                            HideSidebarOverlay();
                        }
                    }
                }
            }
            catch
            {
            }
        }

        public void FocusSidebarAddressBar()
        {
            try
            {
                if (_settings.SidebarCollapsed && !_isSidebarOverlayActive)
                {
                    ShowSidebarOverlay(false);
                }

                _sidebarWebView.Focus();
                if (_sidebarReady && _sidebarWebView.CoreWebView2 != null)
                {
                    _sidebarWebView.CoreWebView2.PostWebMessageAsJson("{\"type\":\"focusAddressBar\"}");
                }
            }
            catch
            {
            }
        }

        // Video fullscreen (completely hides sidebar and disables hover-reveal)
        public void SetVideoFullScreenMode(bool fullScreen)
        {
            try
            {
                if (InvokeRequired)
                {
                    BeginInvoke(new Action<bool>(SetVideoFullScreenMode), fullScreen);
                    return;
                }

                if (_isVideoFullScreen == fullScreen)
                {
                    return;
                }

                _isVideoFullScreen = fullScreen;
                _isSidebarOverlayActive = false;

                if (fullScreen)
                {
                    if (!_isBrowserFullScreen)
                    {
                        _savedBorderStyle = FormBorderStyle;
                        _savedWindowState = WindowState;
                    }

                    _sidebarHost.Visible = false;
                    _resizeGrip.Visible = false;
                    _statusBar.Visible = false;

                    if (WindowState == FormWindowState.Maximized)
                    {
                        WindowState = FormWindowState.Normal;
                    }
                    FormBorderStyle = FormBorderStyle.None;
                    WindowState = FormWindowState.Maximized;
                }
                else
                {
                    if (!_isBrowserFullScreen)
                    {
                        FormBorderStyle = _savedBorderStyle;
                        WindowState = _savedWindowState;
                    }
                    ApplySidebarDockState();
                }
            }
            catch
            {
            }
        }

        // F11 Browser Fullscreen
        public void ToggleBrowserFullScreen()
        {
            try
            {
                _isBrowserFullScreen = !_isBrowserFullScreen;
                if (_isBrowserFullScreen)
                {
                    _savedBorderStyle = FormBorderStyle;
                    _savedWindowState = WindowState;
                    if (WindowState == FormWindowState.Maximized)
                    {
                        WindowState = FormWindowState.Normal;
                    }
                    FormBorderStyle = FormBorderStyle.None;
                    WindowState = FormWindowState.Maximized;
                }
                else
                {
                    FormBorderStyle = _savedBorderStyle;
                    WindowState = _savedWindowState;
                }
            }
            catch
            {
            }
        }

        private async void OnSuspendCheckTimerTick(object sender, EventArgs e)
        {
            try
            {
                for (int i = 0; i < _tabs.Count; i++)
                {
                    BrowserTab tab = _tabs[i];
                    if (tab != null && tab != _activeTab)
                    {
                        await tab.CheckAndSuspendIfIdleAsync();
                    }
                }
            }
            catch
            {
            }
        }

        public void ShowStatusMessage(string message)
        {
            try
            {
                if (IsDisposed || string.IsNullOrWhiteSpace(message))
                {
                    return;
                }

                if (InvokeRequired)
                {
                    BeginInvoke(new Action<string>(ShowStatusMessage), message);
                    return;
                }

                if (_statusLabel != null && _statusBar != null)
                {
                    _statusLabel.Text = message;
                    _statusBar.Visible = true;
                    _statusClearTimer.Stop();
                    _statusClearTimer.Start();
                }
            }
            catch
            {
            }
        }

        private void OnSidebarKeyDown(object sender, KeyEventArgs e)
        {
            try
            {
                if (e != null && HandleBrowserShortcut(e.KeyData))
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            }
            catch
            {
            }
        }

        private void OnSidebarAcceleratorKeyPressed(object sender, CoreWebView2AcceleratorKeyPressedEventArgs e)
        {
            try
            {
                if (e != null &&
                    (e.KeyEventKind == CoreWebView2KeyEventKind.KeyDown ||
                     e.KeyEventKind == CoreWebView2KeyEventKind.SystemKeyDown))
                {
                    Keys keyData = (Keys)e.VirtualKey;
                    Keys mods = System.Windows.Forms.Control.ModifierKeys;
                    if ((mods & Keys.Control) == Keys.Control) keyData |= Keys.Control;
                    if ((mods & Keys.Shift) == Keys.Shift) keyData |= Keys.Shift;
                    if ((mods & Keys.Alt) == Keys.Alt) keyData |= Keys.Alt;

                    if (HandleBrowserShortcut(keyData))
                    {
                        e.Handled = true;
                    }
                }
            }
            catch
            {
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (HandleBrowserShortcut(keyData))
            {
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // Handles ONLY the exact listed Veloce 2.0 shortcuts so Gmail/Docs shortcuts (Ctrl+B/I/U/K/Enter) never get stolen
        public bool HandleBrowserShortcut(Keys keyData)
        {
            try
            {
                // Ctrl + T: New Tab
                if (keyData == (Keys.Control | Keys.T))
                {
                    CreateNewTab(NewTabUrl, true, false);
                    return true;
                }

                // Ctrl + W: Close Tab
                if (keyData == (Keys.Control | Keys.W))
                {
                    if (_activeTab != null) CloseTab(_activeTab);
                    return true;
                }

                // Ctrl + Shift + T: Reopen Closed Tab
                if (keyData == (Keys.Control | Keys.Shift | Keys.T))
                {
                    ReopenClosedTab();
                    return true;
                }

                // Ctrl + Tab: Next Tab
                if (keyData == (Keys.Control | Keys.Tab))
                {
                    CycleTabs(1);
                    return true;
                }

                // Ctrl + Shift + Tab: Previous Tab
                if (keyData == (Keys.Control | Keys.Shift | Keys.Tab))
                {
                    CycleTabs(-1);
                    return true;
                }

                // Ctrl + 1..8: Go to Tab 1..8
                if (keyData >= (Keys.Control | Keys.D1) && keyData <= (Keys.Control | Keys.D8))
                {
                    int idx = (int)(keyData & Keys.KeyCode) - (int)Keys.D1;
                    SwitchToTabIndex(idx);
                    return true;
                }

                // Ctrl + 9: Go to Last Tab
                if (keyData == (Keys.Control | Keys.D9))
                {
                    if (_tabs.Count > 0) SwitchToTabIndex(_tabs.Count - 1);
                    return true;
                }

                // Ctrl + L: Focus Address Bar (reveals sidebar overlay if hidden)
                if (keyData == (Keys.Control | Keys.L))
                {
                    FocusSidebarAddressBar();
                    return true;
                }

                // Ctrl + Shift + B: Toggle Sidebar
                if (keyData == (Keys.Control | Keys.Shift | Keys.B))
                {
                    ToggleSidebarCollapsed();
                    return true;
                }

                // Ctrl + Shift + N: New Private Window
                if (keyData == (Keys.Control | Keys.Shift | Keys.N))
                {
                    OpenNewPrivateWindow();
                    return true;
                }

                // Ctrl + O: Open File (PDFs, HTML, etc.)
                if (keyData == (Keys.Control | Keys.O))
                {
                    OpenFileWithDialog();
                    return true;
                }

                // Ctrl + Shift + Delete: Clear Browsing Data
                if (keyData == (Keys.Control | Keys.Shift | Keys.Delete))
                {
                    if (_activeTab != null)
                    {
                        Task t = _activeTab.ClearBrowsingDataAsync("all");
                    }
                    return true;
                }

                // F5 or Ctrl + R: Reload
                if (keyData == Keys.F5 || keyData == (Keys.Control | Keys.R))
                {
                    if (_activeTab != null) _activeTab.Reload();
                    return true;
                }

                // Esc: Stop loading (or exit fullscreen / hide overlay)
                if (keyData == Keys.Escape)
                {
                    if (_isVideoFullScreen)
                    {
                        SetVideoFullScreenMode(false);
                        return true;
                    }
                    if (_isSidebarOverlayActive)
                    {
                        HideSidebarOverlay();
                        return true;
                    }
                    if (_activeTab != null && _activeTab.IsLoading)
                    {
                        _activeTab.Stop();
                        return true;
                    }
                    return false;
                }

                // Alt + Left: Back
                if (keyData == (Keys.Alt | Keys.Left))
                {
                    if (_activeTab != null) _activeTab.GoBack();
                    return true;
                }

                // Alt + Right: Forward
                if (keyData == (Keys.Alt | Keys.Right))
                {
                    if (_activeTab != null) _activeTab.GoForward();
                    return true;
                }

                // Ctrl + Plus: Zoom In
                if (keyData == (Keys.Control | Keys.Oemplus) || keyData == (Keys.Control | Keys.Add))
                {
                    if (_activeTab != null) _activeTab.AdjustZoom(0.1);
                    return true;
                }

                // Ctrl + Minus: Zoom Out
                if (keyData == (Keys.Control | Keys.OemMinus) || keyData == (Keys.Control | Keys.Subtract))
                {
                    if (_activeTab != null) _activeTab.AdjustZoom(-0.1);
                    return true;
                }

                // Ctrl + 0: Reset Zoom
                if (keyData == (Keys.Control | Keys.D0) || keyData == (Keys.Control | Keys.NumPad0))
                {
                    if (_activeTab != null) _activeTab.ResetZoom();
                    return true;
                }

                // F11: Browser Fullscreen
                if (keyData == Keys.F11)
                {
                    ToggleBrowserFullScreen();
                    return true;
                }

                // F12: DevTools
                if (keyData == Keys.F12)
                {
                    if (_activeTab != null) _activeTab.OpenDevTools();
                    return true;
                }
            }
            catch
            {
            }

            return false;
        }
    }
}
