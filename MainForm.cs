using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace Veloce
{
    public class MainForm : Form
    {
        public const string BrowserName = "Veloce";
        public const string HomeUrl = "https://duckduckgo.com";

        // Dark theme colors
        private static readonly Color BgDark = Color.FromArgb(24, 24, 27);
        private static readonly Color ToolbarBg = Color.FromArgb(36, 36, 40);
        private static readonly Color TabActiveBg = Color.FromArgb(52, 52, 58);
        private static readonly Color TabInactiveBg = Color.FromArgb(30, 30, 34);
        private static readonly Color InputBg = Color.FromArgb(20, 20, 23);
        private static readonly Color TextLight = Color.FromArgb(240, 240, 245);
        private static readonly Color TextMuted = Color.FromArgb(170, 170, 180);
        private static readonly Color AccentShield = Color.FromArgb(74, 222, 128);

        // UI controls built in code
        private Panel _topContainer;
        private FlowLayoutPanel _tabStrip;
        private Button _newTabButton;
        private TableLayoutPanel _toolbar;
        private Button _backButton;
        private Button _forwardButton;
        private Button _reloadStopButton;
        private Button _homeButton;
        private TextBox _addressBar;
        private Button _shieldButton;
        private Button _menuButton;
        private ContextMenuStrip _appMenu;
        private Panel _contentPanel;
        private Panel _statusBar;
        private Label _statusLabel;
        private Timer _statusClearTimer;
        private Timer _suspendCheckTimer;

        // Browser state
        private CoreWebView2Environment _environment;
        private AdBlocker _adBlocker;
        private readonly List<BrowserTab> _tabs = new List<BrowserTab>();
        private readonly Stack<string> _closedTabUrls = new Stack<string>();
        private BrowserTab _activeTab;

        // Fullscreen restore state
        private bool _isFullScreen;
        private FormBorderStyle _savedBorderStyle;
        private FormWindowState _savedWindowState;

        public MainForm()
        {
            try
            {
                BuildUserInterface();
                _adBlocker = new AdBlocker(ShowStatusMessage);
            }
            catch (Exception ex)
            {
                MessageBox.Show("UI initialization error: " + ex.Message, BrowserName);
            }
        }

        private void BuildUserInterface()
        {
            Text = BrowserName;
            Size = new Size(1280, 820);
            MinimumSize = new Size(640, 420);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgDark;
            ForeColor = TextLight;
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
            KeyPreview = true;

            // Top container holds tab strip + navigation toolbar
            _topContainer = new Panel();
            _topContainer.Dock = DockStyle.Top;
            _topContainer.Height = 78;
            _topContainer.BackColor = ToolbarBg;

            // Tab strip at the very top
            _tabStrip = new FlowLayoutPanel();
            _tabStrip.Dock = DockStyle.Top;
            _tabStrip.Height = 36;
            _tabStrip.BackColor = BgDark;
            _tabStrip.Padding = new Padding(4, 4, 4, 0);
            _tabStrip.WrapContents = false;
            _tabStrip.AutoScroll = false;

            _newTabButton = CreateFlatButton("+", 32, 28);
            _newTabButton.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            _newTabButton.Click += delegate { CreateNewTab(HomeUrl, true); };
            _tabStrip.Controls.Add(_newTabButton);

            // Toolbar row below tab strip
            _toolbar = new TableLayoutPanel();
            _toolbar.Dock = DockStyle.Fill;
            _toolbar.Height = 42;
            _toolbar.BackColor = ToolbarBg;
            _toolbar.ColumnCount = 7;
            _toolbar.RowCount = 1;
            _toolbar.Padding = new Padding(6, 4, 6, 4);
            _toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36f));
            _toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36f));
            _toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36f));
            _toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36f));
            _toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            _toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42f));
            _toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 38f));

            _backButton = CreateFlatButton("←", 32, 30);
            _backButton.Enabled = false;
            _backButton.Click += delegate { if (_activeTab != null) _activeTab.GoBack(); };

            _forwardButton = CreateFlatButton("→", 32, 30);
            _forwardButton.Enabled = false;
            _forwardButton.Click += delegate { if (_activeTab != null) _activeTab.GoForward(); };

            _reloadStopButton = CreateFlatButton("⟳", 32, 30);
            _reloadStopButton.Click += OnReloadStopClicked;

            _homeButton = CreateFlatButton("⌂", 32, 30);
            _homeButton.Click += delegate { if (_activeTab != null) _activeTab.Navigate(HomeUrl); };

            // Address bar container for clean vertical alignment
            Panel addressContainer = new Panel();
            addressContainer.Dock = DockStyle.Fill;
            addressContainer.BackColor = InputBg;
            addressContainer.Padding = new Padding(8, 5, 8, 4);
            addressContainer.Margin = new Padding(4, 2, 4, 2);

            _addressBar = new TextBox();
            _addressBar.BorderStyle = BorderStyle.None;
            _addressBar.Dock = DockStyle.Fill;
            _addressBar.BackColor = InputBg;
            _addressBar.ForeColor = TextLight;
            _addressBar.Font = new Font("Segoe UI", 10f, FontStyle.Regular);
            _addressBar.KeyDown += OnAddressBarKeyDown;
            _addressBar.Click += delegate
            {
                if (_addressBar.SelectionLength == 0)
                {
                    _addressBar.SelectAll();
                }
            };
            addressContainer.Controls.Add(_addressBar);

            // Shield button (Ad blocker)
            _shieldButton = CreateFlatButton("🛡", 36, 30);
            _shieldButton.ForeColor = AccentShield;
            _shieldButton.Click += delegate { OpenAdBlockerDashboard(); };

            // Menu button
            _menuButton = CreateFlatButton("☰", 34, 30);
            _menuButton.Click += OnMenuButtonClicked;

            BuildAppMenu();

            _toolbar.Controls.Add(_backButton, 0, 0);
            _toolbar.Controls.Add(_forwardButton, 1, 0);
            _toolbar.Controls.Add(_reloadStopButton, 2, 0);
            _toolbar.Controls.Add(_homeButton, 3, 0);
            _toolbar.Controls.Add(addressContainer, 4, 0);
            _toolbar.Controls.Add(_shieldButton, 5, 0);
            _toolbar.Controls.Add(_menuButton, 6, 0);

            _topContainer.Controls.Add(_toolbar);
            _topContainer.Controls.Add(_tabStrip);

            // Status bar at the bottom for non-blocking messages and errors
            _statusBar = new Panel();
            _statusBar.Dock = DockStyle.Bottom;
            _statusBar.Height = 22;
            _statusBar.BackColor = BgDark;
            _statusBar.Padding = new Padding(8, 2, 8, 2);

            _statusLabel = new Label();
            _statusLabel.Dock = DockStyle.Fill;
            _statusLabel.ForeColor = TextMuted;
            _statusLabel.Font = new Font("Segoe UI", 8.5f, FontStyle.Regular);
            _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            _statusLabel.Text = "Ready";
            _statusBar.Controls.Add(_statusLabel);

            // Main content panel holding WebView2 controls
            _contentPanel = new Panel();
            _contentPanel.Dock = DockStyle.Fill;
            _contentPanel.BackColor = BgDark;

            Controls.Add(_contentPanel);
            Controls.Add(_statusBar);
            Controls.Add(_topContainer);

            // Timer to clear temporary status messages after 6 seconds
            _statusClearTimer = new Timer();
            _statusClearTimer.Interval = 6000;
            _statusClearTimer.Tick += delegate
            {
                _statusClearTimer.Stop();
                if (_statusLabel != null)
                {
                    _statusLabel.Text = GetDefaultStatusText();
                }
            };

            // Timer to suspend background tabs idle for 5+ minutes without audio
            _suspendCheckTimer = new Timer();
            _suspendCheckTimer.Interval = 30000;
            _suspendCheckTimer.Tick += OnSuspendCheckTimerTick;
            _suspendCheckTimer.Start();
        }

        private void BuildAppMenu()
        {
            _appMenu = new ContextMenuStrip();
            _appMenu.BackColor = ToolbarBg;
            _appMenu.ForeColor = TextLight;
            _appMenu.Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);

            ToolStripMenuItem newTabItem = new ToolStripMenuItem("New Tab (Ctrl+T)");
            newTabItem.ForeColor = TextLight;
            newTabItem.Click += delegate { CreateNewTab(HomeUrl, true); };

            ToolStripMenuItem clearDataItem = new ToolStripMenuItem("Clear browsing data");
            clearDataItem.ForeColor = TextLight;
            clearDataItem.Click += async delegate
            {
                try
                {
                    if (_activeTab != null)
                    {
                        await _activeTab.ClearBrowsingDataAsync();
                    }
                }
                catch (Exception ex)
                {
                    ShowStatusMessage("Clear data error: " + ex.Message);
                }
            };

            ToolStripMenuItem adBlockerItem = new ToolStripMenuItem("Ad blocker settings");
            adBlockerItem.ForeColor = TextLight;
            adBlockerItem.Click += delegate { OpenAdBlockerDashboard(); };

            ToolStripMenuItem aboutItem = new ToolStripMenuItem("About " + BrowserName);
            aboutItem.ForeColor = TextLight;
            aboutItem.Click += delegate
            {
                string blockerStatus = (_adBlocker != null && _adBlocker.IsExtensionLoaded)
                    ? "uBlock Origin Lite (MV3) active"
                    : "Built-in 100-domain ad/tracker blocker active";

                MessageBox.Show(
                    BrowserName + " Browser\n\n" +
                    "Engine: Microsoft Edge WebView2 (Chromium)\n" +
                    "Ad Blocker: " + blockerStatus + "\n" +
                    "Home & Search: DuckDuckGo",
                    "About " + BrowserName,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            };

            _appMenu.Items.Add(newTabItem);
            _appMenu.Items.Add(new ToolStripSeparator());
            _appMenu.Items.Add(clearDataItem);
            _appMenu.Items.Add(adBlockerItem);
            _appMenu.Items.Add(new ToolStripSeparator());
            _appMenu.Items.Add(aboutItem);
        }

        private Button CreateFlatButton(string text, int width, int height)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.Size = new Size(width, height);
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderSize = 0;
            btn.FlatAppearance.MouseOverBackColor = TabActiveBg;
            btn.BackColor = Color.Transparent;
            btn.ForeColor = TextLight;
            btn.Margin = new Padding(1);
            btn.TabStop = false;
            return btn;
        }

        protected override async void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            await InitializeBrowserEnvironmentAsync();
        }

        private async Task InitializeBrowserEnvironmentAsync()
        {
            try
            {
                // Verify that the WebView2 runtime is installed on Windows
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

                // Store persistent cookies and logins in %LOCALAPPDATA%\Veloce\UserData
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string userDataFolder = Path.Combine(localAppData, BrowserName, "UserData");
                Directory.CreateDirectory(userDataFolder);

                CoreWebView2EnvironmentOptions options = new CoreWebView2EnvironmentOptions();
                options.AreBrowserExtensionsEnabled = true;

                // Share ONE CoreWebView2Environment across all tabs
                _environment = await CoreWebView2Environment.CreateAsync(null, userDataFolder, options);

                // Open the initial home tab
                CreateNewTab(HomeUrl, true);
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

        // Creates a new browser tab, adds its header to the tab strip, and initializes WebView2
        public void CreateNewTab(string url, bool switchToTab)
        {
            try
            {
                if (_environment == null)
                {
                    ShowStatusMessage("Browser engine is still starting...");
                    return;
                }

                string targetUrl = string.IsNullOrWhiteSpace(url) ? HomeUrl : url;
                BrowserTab tab = new BrowserTab(this, _environment, _adBlocker, targetUrl);

                // Build the tab pill (title button + close X button)
                Panel tabPanel = new Panel();
                tabPanel.Size = new Size(185, 28);
                tabPanel.Margin = new Padding(0, 0, 4, 0);
                tabPanel.BackColor = TabInactiveBg;

                Button titleBtn = new Button();
                titleBtn.Text = "New Tab";
                titleBtn.Dock = DockStyle.Fill;
                titleBtn.FlatStyle = FlatStyle.Flat;
                titleBtn.FlatAppearance.BorderSize = 0;
                titleBtn.ForeColor = TextLight;
                titleBtn.BackColor = Color.Transparent;
                titleBtn.TextAlign = ContentAlignment.MiddleLeft;
                titleBtn.Padding = new Padding(6, 0, 0, 0);
                titleBtn.TabStop = false;

                Button closeBtn = new Button();
                closeBtn.Text = "×";
                closeBtn.Dock = DockStyle.Right;
                closeBtn.Width = 26;
                closeBtn.FlatStyle = FlatStyle.Flat;
                closeBtn.FlatAppearance.BorderSize = 0;
                closeBtn.ForeColor = TextMuted;
                closeBtn.BackColor = Color.Transparent;
                closeBtn.TabStop = false;

                // Left-click switches tab; middle-click closes tab
                titleBtn.Click += delegate { SwitchToTab(tab); };
                titleBtn.MouseUp += delegate(object s, MouseEventArgs me)
                {
                    if (me.Button == MouseButtons.Middle)
                    {
                        CloseTab(tab);
                    }
                };
                tabPanel.MouseUp += delegate(object s, MouseEventArgs me)
                {
                    if (me.Button == MouseButtons.Middle)
                    {
                        CloseTab(tab);
                    }
                };

                closeBtn.Click += delegate { CloseTab(tab); };

                tabPanel.Controls.Add(titleBtn);
                tabPanel.Controls.Add(closeBtn);

                tab.TabHeaderPanel = tabPanel;
                tab.TabButton = titleBtn;
                tab.CloseButton = closeBtn;

                _tabs.Add(tab);

                // Keep the '+' button at the end of the tab strip
                _tabStrip.SuspendLayout();
                _tabStrip.Controls.Remove(_newTabButton);
                _tabStrip.Controls.Add(tabPanel);
                _tabStrip.Controls.Add(_newTabButton);
                _tabStrip.ResumeLayout();

                _contentPanel.Controls.Add(tab.Control);

                if (switchToTab || _activeTab == null)
                {
                    SwitchToTab(tab);
                }
                else
                {
                    tab.Control.Visible = false;
                    tab.SetActiveState(false);
                }

                // Start async WebView2 initialization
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

                    if (t.TabHeaderPanel != null)
                    {
                        t.TabHeaderPanel.BackColor = isCurrent ? TabActiveBg : TabInactiveBg;
                    }
                }

                targetTab.Control.BringToFront();
                UpdateToolbarFromActiveTab();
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

                // Save URL for Ctrl+Shift+T reopen
                if (!string.IsNullOrWhiteSpace(tab.CurrentUrl))
                {
                    _closedTabUrls.Push(tab.CurrentUrl);
                }

                int index = _tabs.IndexOf(tab);
                _tabs.Remove(tab);

                if (tab.TabHeaderPanel != null)
                {
                    _tabStrip.Controls.Remove(tab.TabHeaderPanel);
                    tab.TabHeaderPanel.Dispose();
                }

                if (tab.Control != null)
                {
                    _contentPanel.Controls.Remove(tab.Control);
                }

                tab.Dispose();

                // Closing the last tab closes the browser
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
            }
            catch (Exception ex)
            {
                ShowStatusMessage("Close tab error: " + ex.Message);
            }
        }

        public void ReopenClosedTab()
        {
            try
            {
                if (_closedTabUrls.Count > 0)
                {
                    string lastUrl = _closedTabUrls.Pop();
                    CreateNewTab(lastUrl, true);
                    ShowStatusMessage("Reopened closed tab.");
                }
                else
                {
                    ShowStatusMessage("No recently closed tabs.");
                }
            }
            catch (Exception ex)
            {
                ShowStatusMessage("Reopen tab error: " + ex.Message);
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
            catch (Exception ex)
            {
                ShowStatusMessage("Cycle tab error: " + ex.Message);
            }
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

                if (tab == null)
                {
                    return;
                }

                // Shorten long page titles on the tab pill
                if (tab.TabButton != null)
                {
                    string rawTitle = tab.Title;
                    if (rawTitle.Length > 20)
                    {
                        rawTitle = rawTitle.Substring(0, 19) + "…";
                    }
                    tab.TabButton.Text = rawTitle;
                }

                if (tab == _activeTab)
                {
                    UpdateToolbarFromActiveTab();
                }
            }
            catch
            {
            }
        }

        private void UpdateToolbarFromActiveTab()
        {
            try
            {
                if (_activeTab == null)
                {
                    return;
                }

                _backButton.Enabled = _activeTab.CanGoBack;
                _forwardButton.Enabled = _activeTab.CanGoForward;
                _reloadStopButton.Text = _activeTab.IsLoading ? "✕" : "⟳";

                if (!_addressBar.Focused)
                {
                    _addressBar.Text = _activeTab.CurrentUrl ?? "";
                }

                Text = _activeTab.Title + " - " + BrowserName;
            }
            catch
            {
            }
        }

        private void OnReloadStopClicked(object sender, EventArgs e)
        {
            try
            {
                if (_activeTab == null)
                {
                    return;
                }

                if (_activeTab.IsLoading)
                {
                    _activeTab.Stop();
                }
                else
                {
                    _activeTab.Reload();
                }
            }
            catch (Exception ex)
            {
                ShowStatusMessage("Reload/Stop error: " + ex.Message);
            }
        }

        private void OnAddressBarKeyDown(object sender, KeyEventArgs e)
        {
            try
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    e.Handled = true;

                    if (_activeTab != null)
                    {
                        _activeTab.Navigate(_addressBar.Text);
                        _activeTab.Control.Focus();
                    }
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    e.SuppressKeyPress = true;
                    if (_activeTab != null)
                    {
                        _addressBar.Text = _activeTab.CurrentUrl ?? "";
                        _activeTab.Stop();
                        _activeTab.Control.Focus();
                    }
                }
            }
            catch (Exception ex)
            {
                ShowStatusMessage("Address bar error: " + ex.Message);
            }
        }

        private void OpenAdBlockerDashboard()
        {
            try
            {
                if (_adBlocker != null)
                {
                    string dashboardUrl = _adBlocker.GetDashboardUrl();
                    if (!string.IsNullOrEmpty(dashboardUrl))
                    {
                        CreateNewTab(dashboardUrl, true);
                        return;
                    }
                }

                long count = (_adBlocker != null) ? _adBlocker.BlockedCount : 0;
                ShowStatusMessage("Built-in ad blocker is active (" + count + " ad/tracker requests blocked).");
                MessageBox.Show(
                    "Built-in Ad & Tracker Blocker is active.\n\n" +
                    "Blocked requests this session: " + count + "\n" +
                    "(uBlock Origin Lite extension was not found in extensions\\ublock, so the built-in 100-domain blocker is protecting your browsing.)",
                    BrowserName + " Ad Blocker",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                ShowStatusMessage("Ad blocker dashboard error: " + ex.Message);
            }
        }

        private void OnMenuButtonClicked(object sender, EventArgs e)
        {
            try
            {
                if (_appMenu != null && _menuButton != null)
                {
                    _appMenu.Show(_menuButton, new Point(0, _menuButton.Height));
                }
            }
            catch (Exception ex)
            {
                ShowStatusMessage("Menu error: " + ex.Message);
            }
        }

        // Hides toolbar/tabs and goes borderless maximized for HTML5 fullscreen videos
        public void SetFullScreenMode(bool fullScreen)
        {
            try
            {
                if (InvokeRequired)
                {
                    BeginInvoke(new Action<bool>(SetFullScreenMode), fullScreen);
                    return;
                }

                if (_isFullScreen == fullScreen)
                {
                    return;
                }

                _isFullScreen = fullScreen;

                if (fullScreen)
                {
                    _savedBorderStyle = FormBorderStyle;
                    _savedWindowState = WindowState;

                    _topContainer.Visible = false;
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
                    FormBorderStyle = _savedBorderStyle;
                    WindowState = _savedWindowState;
                    _topContainer.Visible = true;
                    _statusBar.Visible = true;
                }
            }
            catch (Exception ex)
            {
                ShowStatusMessage("Fullscreen toggle error: " + ex.Message);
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
                if (IsDisposed)
                {
                    return;
                }

                if (InvokeRequired)
                {
                    BeginInvoke(new Action<string>(ShowStatusMessage), message);
                    return;
                }

                if (_statusLabel != null)
                {
                    _statusLabel.Text = message ?? "";
                    _statusClearTimer.Stop();
                    _statusClearTimer.Start();
                }
            }
            catch
            {
            }
        }

        private string GetDefaultStatusText()
        {
            if (_adBlocker != null && _adBlocker.IsExtensionLoaded)
            {
                return "Shield: uBlock Origin Lite active";
            }
            if (_adBlocker != null && _adBlocker.IsFallbackActive)
            {
                return "Shield: Built-in ad blocker active (" + _adBlocker.BlockedCount + " blocked)";
            }
            return "Ready";
        }

        // Handle all browser keyboard shortcuts even when focus is inside WebView2
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            try
            {
                // Ctrl + T: New Tab
                if (keyData == (Keys.Control | Keys.T))
                {
                    CreateNewTab(HomeUrl, true);
                    return true;
                }

                // Ctrl + W: Close Tab
                if (keyData == (Keys.Control | Keys.W))
                {
                    if (_activeTab != null)
                    {
                        CloseTab(_activeTab);
                    }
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

                // Ctrl + L or F6: Focus and select address bar
                if (keyData == (Keys.Control | Keys.L) || keyData == Keys.F6)
                {
                    if (_addressBar != null && _topContainer.Visible)
                    {
                        _addressBar.Focus();
                        _addressBar.SelectAll();
                    }
                    return true;
                }

                // F5: Reload
                if (keyData == Keys.F5)
                {
                    if (_activeTab != null)
                    {
                        _activeTab.Reload();
                    }
                    return true;
                }

                // Esc: Stop loading (or exit fullscreen if active)
                if (keyData == Keys.Escape)
                {
                    if (_isFullScreen)
                    {
                        SetFullScreenMode(false);
                        return true;
                    }
                    if (_activeTab != null)
                    {
                        _activeTab.Stop();
                    }
                    return true;
                }

                // Alt + Left: Back
                if (keyData == (Keys.Alt | Keys.Left))
                {
                    if (_activeTab != null)
                    {
                        _activeTab.GoBack();
                    }
                    return true;
                }

                // Alt + Right: Forward
                if (keyData == (Keys.Alt | Keys.Right))
                {
                    if (_activeTab != null)
                    {
                        _activeTab.GoForward();
                    }
                    return true;
                }

                // Ctrl + Plus: Zoom in
                if (keyData == (Keys.Control | Keys.Oemplus) || keyData == (Keys.Control | Keys.Add))
                {
                    if (_activeTab != null)
                    {
                        _activeTab.AdjustZoom(0.1);
                    }
                    return true;
                }

                // Ctrl + Minus: Zoom out
                if (keyData == (Keys.Control | Keys.OemMinus) || keyData == (Keys.Control | Keys.Subtract))
                {
                    if (_activeTab != null)
                    {
                        _activeTab.AdjustZoom(-0.1);
                    }
                    return true;
                }

                // Ctrl + 0: Reset zoom
                if (keyData == (Keys.Control | Keys.D0) || keyData == (Keys.Control | Keys.NumPad0))
                {
                    if (_activeTab != null)
                    {
                        _activeTab.ResetZoom();
                    }
                    return true;
                }
            }
            catch (Exception ex)
            {
                ShowStatusMessage("Shortcut error: " + ex.Message);
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
