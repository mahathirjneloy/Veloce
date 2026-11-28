using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace Veloce
{
    public class AdBlocker
    {
        private Task _initTask;
        private bool _extensionLoaded;
        private bool _useFallbackBlocker;
        private string _extensionId;
        private long _blockedCount;
        private readonly Settings _settings;
        private readonly Action<string> _statusLogger;

        // Common ad, analytics and tracking domains for the built-in fallback blocker
        // (only used if uBlock Origin Lite cannot be loaded)
        private static readonly HashSet<string> BlockedDomains = new HashSet<string>(new string[]
        {
            "doubleclick.net",
            "googlesyndication.com",
            "adservice.google.com",
            "googleadservices.com",
            "google-analytics.com",
            "googletagmanager.com",
            "googletagservices.com",
            "pagead2.googlesyndication.com",
            "adnxs.com",
            "adsrvr.org",
            "adform.net",
            "adroll.com",
            "advertising.com",
            "amazon-adsystem.com",
            "assoc-amazon.com",
            "criteo.com",
            "criteo.net",
            "outbrain.com",
            "taboola.com",
            "rubiconproject.com",
            "pubmatic.com",
            "openx.net",
            "casalemedia.com",
            "smartadserver.com",
            "yieldmo.com",
            "teads.tv",
            "sharethrough.com",
            "triplelift.com",
            "33across.com",
            "indexww.com",
            "media.net",
            "contextweb.com",
            "lijit.com",
            "sovrn.com",
            "bidswitch.net",
            "mathtag.com",
            "rlcdn.com",
            "bluekai.com",
            "krxd.net",
            "exelator.com",
            "demdex.net",
            "omtrdc.net",
            "2o7.net",
            "scorecardresearch.com",
            "quantserve.com",
            "quantcount.com",
            "moatads.com",
            "doubleverify.com",
            "adsafeprotected.com",
            "serving-sys.com",
            "flashtalking.com",
            "sizmek.com",
            "celtra.com",
            "innovid.com",
            "extreme-dm.com",
            "statcounter.com",
            "histats.com",
            "hotjar.com",
            "mouseflow.com",
            "fullstory.com",
            "luckyorange.com",
            "crazyegg.com",
            "inspectlet.com",
            "mixpanel.com",
            "amplitude.com",
            "segment.io",
            "segment.com",
            "heapanalytics.com",
            "kissmetrics.com",
            "chartbeat.com",
            "chartbeat.net",
            "parsely.com",
            "nr-data.net",
            "bugsnag.com",
            "appsflyer.com",
            "adjust.com",
            "kochava.com",
            "singular.net",
            "tapad.com",
            "agkn.com",
            "turn.com",
            "zemanta.com",
            "revcontent.com",
            "mgid.com",
            "adblade.com",
            "content.ad",
            "popads.net",
            "popcash.net",
            "propellerads.com",
            "adcash.com",
            "hilltopads.net",
            "exoclick.com",
            "juicyads.com",
            "trafficjunky.net",
            "adsterra.com",
            "clickadu.com"
        }, StringComparer.OrdinalIgnoreCase);

        public bool IsExtensionLoaded
        {
            get { return _extensionLoaded; }
        }

        public bool IsFallbackActive
        {
            get { return _useFallbackBlocker; }
        }

        public string ExtensionId
        {
            get { return _extensionId; }
        }

        public long BlockedCount
        {
            get { return _blockedCount; }
        }

        public AdBlocker(Settings settings, Action<string> statusLogger)
        {
            _settings = settings;
            _statusLogger = statusLogger;
        }

        public bool IsAdBlockEnabledForHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host) || _settings == null)
            {
                return true;
            }
            return !_settings.AdBlockDisabledHosts.Contains(host.Trim().ToLowerInvariant());
        }

        public bool ToggleAdBlockForHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host) || _settings == null)
            {
                return true;
            }
            string clean = host.Trim().ToLowerInvariant();
            bool nowEnabled;
            if (_settings.AdBlockDisabledHosts.Contains(clean))
            {
                _settings.AdBlockDisabledHosts.Remove(clean);
                nowEnabled = true;
            }
            else
            {
                _settings.AdBlockDisabledHosts.Add(clean);
                nowEnabled = false;
            }
            _settings.Save();
            return nowEnabled;
        }

        // Returns the chrome-extension:// dashboard URL if uBlock Origin Lite is loaded
        public string GetDashboardUrl()
        {
            if (_extensionLoaded && !string.IsNullOrEmpty(_extensionId))
            {
                return "chrome-extension://" + _extensionId + "/dashboard.html";
            }
            return null;
        }

        // Every tab waits for the SAME loading task, so no tab decides too early whether the fallback is needed
        public Task EnsureInitializedAsync(CoreWebView2 webView)
        {
            if (_initTask == null)
            {
                if (webView == null)
                {
                    return Task.FromResult(true);
                }
                _initTask = InitializeCoreAsync(webView);
            }
            return _initTask;
        }

        private async Task InitializeCoreAsync(CoreWebView2 webView)
        {
            try
            {
                CoreWebView2Profile profile = webView.Profile;
                if (profile == null)
                {
                    EnableFallback("WebView2 profile unavailable; built-in ad blocker activated.");
                    return;
                }

                // 1. Already installed in this profile?
                IReadOnlyList<CoreWebView2BrowserExtension> installed = await profile.GetBrowserExtensionsAsync();
                if (installed != null)
                {
                    for (int i = 0; i < installed.Count; i++)
                    {
                        CoreWebView2BrowserExtension ext = installed[i];
                        if (ext != null && !string.IsNullOrEmpty(ext.Name))
                        {
                            string lowerName = ext.Name.ToLowerInvariant();
                            if (lowerName.Contains("ublock") || lowerName.Contains("ubol"))
                            {
                                if (!ext.IsEnabled)
                                {
                                    await ext.EnableAsync(true);
                                }
                                _extensionId = ext.Id;
                                _extensionLoaded = true;
                                return;
                            }
                        }
                    }
                }

                // 2. Otherwise load it from the extensions\ublock folder next to Veloce.exe
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string extDir = Path.Combine(baseDir, "extensions", "ublock");
                string resolvedManifestDir = FindManifestDirectory(extDir);

                if (string.IsNullOrEmpty(resolvedManifestDir))
                {
                    EnableFallback("uBlock extension folder not found; built-in ad blocker active.");
                    return;
                }

                CoreWebView2BrowserExtension loadedExt = await profile.AddBrowserExtensionAsync(resolvedManifestDir);
                if (loadedExt != null && !string.IsNullOrEmpty(loadedExt.Id))
                {
                    _extensionId = loadedExt.Id;
                    _extensionLoaded = true;
                    LogStatus("uBlock Origin Lite loaded.");
                }
                else
                {
                    EnableFallback("uBlock did not load; built-in ad blocker active.");
                }
            }
            catch (Exception ex)
            {
                EnableFallback("uBlock load problem (" + ex.Message + "); built-in ad blocker active.");
            }
        }

        // The request filter is ONLY attached when the fallback blocker is needed.
        // When uBlock Origin Lite works, pages load without any extra per-request work (faster).
        public void AttachToWebView(CoreWebView2 webView)
        {
            if (webView == null)
            {
                return;
            }

            if (_extensionLoaded && !_useFallbackBlocker)
            {
                return;
            }

            try
            {
                webView.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                webView.WebResourceRequested += OnWebResourceRequested;
            }
            catch (Exception ex)
            {
                LogStatus("Ad filter warning: " + ex.Message);
            }
        }

        private void OnWebResourceRequested(object sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            try
            {
                if (e == null || e.Request == null || string.IsNullOrEmpty(e.Request.Uri))
                {
                    return;
                }

                CoreWebView2 webView = sender as CoreWebView2;

                // Respect "ad blocking off for this site"
                if (webView != null && !string.IsNullOrEmpty(webView.Source))
                {
                    Uri topUri;
                    if (Uri.TryCreate(webView.Source, UriKind.Absolute, out topUri) && !string.IsNullOrEmpty(topUri.Host))
                    {
                        if (!IsAdBlockEnabledForHost(topUri.Host))
                        {
                            return;
                        }
                    }
                }

                Uri uri;
                if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out uri) || string.IsNullOrEmpty(uri.Host))
                {
                    return;
                }

                if (IsHostBlocked(uri.Host) && webView != null && webView.Environment != null)
                {
                    e.Response = webView.Environment.CreateWebResourceResponse(
                        Stream.Null,
                        403,
                        "Blocked",
                        "Content-Type: text/plain");
                    _blockedCount++;
                }
            }
            catch
            {
                // Never crash on resource filtering
            }
        }

        // Checks the host and each parent domain (ads.example.com -> example.com) against the list
        private static bool IsHostBlocked(string host)
        {
            string h = host.ToLowerInvariant().TrimEnd('.');
            while (h.Length > 0)
            {
                if (BlockedDomains.Contains(h))
                {
                    return true;
                }
                int dot = h.IndexOf('.');
                if (dot < 0)
                {
                    return false;
                }
                h = h.Substring(dot + 1);
            }
            return false;
        }

        private static string FindManifestDirectory(string rootDir)
        {
            try
            {
                if (!Directory.Exists(rootDir))
                {
                    return null;
                }

                if (File.Exists(Path.Combine(rootDir, "manifest.json")))
                {
                    return rootDir;
                }

                string[] subDirs = Directory.GetDirectories(rootDir, "*", SearchOption.AllDirectories);
                for (int i = 0; i < subDirs.Length; i++)
                {
                    if (File.Exists(Path.Combine(subDirs[i], "manifest.json")))
                    {
                        return subDirs[i];
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private void EnableFallback(string reason)
        {
            _extensionLoaded = false;
            _useFallbackBlocker = true;
            LogStatus(reason);
        }

        private void LogStatus(string message)
        {
            try
            {
                if (_statusLogger != null && !string.IsNullOrEmpty(message))
                {
                    _statusLogger(message);
                }
            }
            catch
            {
            }
        }
    }
}
