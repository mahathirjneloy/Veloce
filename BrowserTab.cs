using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Veloce
{
    public class BrowserTab : IDisposable
    {
        private readonly MainForm _mainForm;
        private readonly CoreWebView2Environment _environment;
        private readonly AdBlocker _adBlocker;
        private readonly WebView2 _webView;
        private readonly string _initialUrl;

        private string _title = "New Tab";
        private string _currentUrl = "";
        private bool _isLoading;
        private bool _isInitialized;
        private bool _isDisposed;
        private DateTime _backgroundSinceUtc = DateTime.MaxValue;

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

        public bool IsLoading
        {
            get { return _isLoading; }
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

        public Button TabButton { get; set; }
        public Button CloseButton { get; set; }
        public Panel TabHeaderPanel { get; set; }

        public BrowserTab(MainForm mainForm, CoreWebView2Environment environment, AdBlocker adBlocker, string initialUrl)
        {
            _mainForm = mainForm;
            _environment = environment;
            _adBlocker = adBlocker;
            _initialUrl = string.IsNullOrWhiteSpace(initialUrl) ? MainForm.HomeUrl : initialUrl;
            _currentUrl = _initialUrl;

            _webView = new WebView2();
            _webView.Dock = DockStyle.Fill;
            _webView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(24, 24, 27);
        }

        // Initializes the WebView2 instance using the shared environment
        public async Task InitializeAsync()
        {
            try
            {
                await _webView.EnsureCoreWebView2Async(_environment);
                if (_isDisposed || _webView.CoreWebView2 == null)
                {
                    return;
                }

                _isInitialized = true;
                CoreWebView2 core = _webView.CoreWebView2;

                // Configure settings
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = true;
                core.Settings.IsZoomControlEnabled = true;

                // Load uBlock Origin Lite once per profile and attach fallback filter
                await _adBlocker.EnsureInitializedAsync(core);
                _adBlocker.AttachToWebView(core);

                // Wire up browser events
                core.NavigationStarting += OnNavigationStarting;
                core.NavigationCompleted += OnNavigationCompleted;
                core.SourceChanged += OnSourceChanged;
                core.HistoryChanged += OnHistoryChanged;
                core.DocumentTitleChanged += OnDocumentTitleChanged;
                core.NewWindowRequested += OnNewWindowRequested;
                core.ContainsFullScreenElementChanged += OnContainsFullScreenElementChanged;
                core.DownloadStarting += OnDownloadStarting;

                // Navigate to initial URL
                Navigate(_initialUrl);
            }
            catch (Exception ex)
            {
                _mainForm.ShowStatusMessage("Tab initialization error: " + ex.Message);
            }
        }

        // Navigates to a URL or performs a DuckDuckGo search
        public void Navigate(string rawInput)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(rawInput))
                {
                    return;
                }

                string targetUrl = ResolveInputToUrl(rawInput.Trim());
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

        public static string ResolveInputToUrl(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return MainForm.HomeUrl;
            }

            // Allow internal schemes such as chrome-extension://, edge://, about:, file://
            if (input.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                input.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                input.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) ||
                input.StartsWith("edge://", StringComparison.OrdinalIgnoreCase) ||
                input.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
                input.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                return input;
            }

            // Check if input looks like a domain or localhost URL (no spaces, has a dot or starts with localhost)
            bool hasSpace = input.IndexOf(' ') >= 0;
            bool hasDot = input.IndexOf('.') > 0 && !input.EndsWith(".", StringComparison.Ordinal);
            bool isLocalhost = input.StartsWith("localhost", StringComparison.OrdinalIgnoreCase);

            if (!hasSpace && (hasDot || isLocalhost))
            {
                return "https://" + input;
            }

            // Otherwise search with DuckDuckGo
            return "https://duckduckgo.com/?q=" + Uri.EscapeDataString(input);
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
            catch (Exception ex)
            {
                _mainForm.ShowStatusMessage("Back error: " + ex.Message);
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
            catch (Exception ex)
            {
                _mainForm.ShowStatusMessage("Forward error: " + ex.Message);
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
            catch (Exception ex)
            {
                _mainForm.ShowStatusMessage("Reload error: " + ex.Message);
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
            catch (Exception ex)
            {
                _mainForm.ShowStatusMessage("Stop error: " + ex.Message);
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
                if (next < 0.25)
                {
                    next = 0.25;
                }
                else if (next > 5.0)
                {
                    next = 5.0;
                }

                _webView.ZoomFactor = next;
                _mainForm.ShowStatusMessage("Zoom: " + (int)Math.Round(next * 100) + "%");
            }
            catch (Exception ex)
            {
                _mainForm.ShowStatusMessage("Zoom error: " + ex.Message);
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
            catch (Exception ex)
            {
                _mainForm.ShowStatusMessage("Zoom reset error: " + ex.Message);
            }
        }

        public async Task ClearBrowsingDataAsync()
        {
            try
            {
                if (_isInitialized && _webView.CoreWebView2 != null && _webView.CoreWebView2.Profile != null)
                {
                    await _webView.CoreWebView2.Profile.ClearBrowsingDataAsync();
                    _mainForm.ShowStatusMessage("Browsing data cleared.");
                }
            }
            catch (Exception ex)
            {
                _mainForm.ShowStatusMessage("Could not clear browsing data: " + ex.Message);
            }
        }

        // Marks when a tab becomes active or moves to the background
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
                // Ignore resume errors
            }
        }

        // Suspends the tab if it has been in the background for 5+ minutes and is not playing audio
        public async Task CheckAndSuspendIfIdleAsync()
        {
            try
            {
                if (!_isInitialized || _webView == null || _webView.CoreWebView2 == null)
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
                // Never crash on background tab suspension
            }
        }

        private void OnNavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            try
            {
                _isLoading = true;
                if (e != null && !string.IsNullOrEmpty(e.Uri))
                {
                    _currentUrl = e.Uri;
                }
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
                _mainForm.OnTabStateChanged(this);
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

        // Open links requesting a new window inside a new tab in Veloce
        private void OnNewWindowRequested(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            try
            {
                if (e != null)
                {
                    e.Handled = true;
                    if (!string.IsNullOrEmpty(e.Uri))
                    {
                        _mainForm.CreateNewTab(e.Uri, true);
                    }
                }
            }
            catch (Exception ex)
            {
                _mainForm.ShowStatusMessage("Popup redirect error: " + ex.Message);
            }
        }

        // Toggle borderless fullscreen when an HTML5 video enters or leaves fullscreen
        private void OnContainsFullScreenElementChanged(object sender, object e)
        {
            try
            {
                if (_webView.CoreWebView2 != null)
                {
                    _mainForm.SetFullScreenMode(_webView.CoreWebView2.ContainsFullScreenElement);
                }
            }
            catch (Exception ex)
            {
                _mainForm.ShowStatusMessage("Fullscreen error: " + ex.Message);
            }
        }

        // Ensure downloads go to the user's Downloads folder using WebView2's built-in download handling
        private void OnDownloadStarting(object sender, CoreWebView2DownloadStartingEventArgs e)
        {
            try
            {
                if (e == null || e.DownloadOperation == null)
                {
                    return;
                }

                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string downloadsFolder = Path.Combine(userProfile, "Downloads");
                string fileName = Path.GetFileName(e.ResultFilePath);

                if (!string.IsNullOrEmpty(downloadsFolder) && Directory.Exists(downloadsFolder) && !string.IsNullOrEmpty(fileName))
                {
                    e.ResultFilePath = GetUniqueFilePath(downloadsFolder, fileName);
                }

                _mainForm.ShowStatusMessage("Downloading: " + fileName);

                e.DownloadOperation.StateChanged += delegate(object s, object args)
                {
                    try
                    {
                        CoreWebView2DownloadOperation op = s as CoreWebView2DownloadOperation;
                        if (op != null)
                        {
                            if (op.State == CoreWebView2DownloadState.Completed)
                            {
                                _mainForm.ShowStatusMessage("Download complete: " + Path.GetFileName(op.ResultFilePath));
                            }
                            else if (op.State == CoreWebView2DownloadState.Interrupted)
                            {
                                _mainForm.ShowStatusMessage("Download interrupted: " + Path.GetFileName(op.ResultFilePath));
                            }
                        }
                    }
                    catch
                    {
                    }
                };
            }
            catch (Exception ex)
            {
                _mainForm.ShowStatusMessage("Download error: " + ex.Message);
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
