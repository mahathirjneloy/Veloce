using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace Veloce
{
    public class SecurityManager
    {
        private readonly Settings _settings;

        // Session-only exceptions when the user clicks "Continue to unsafe site"
        private readonly HashSet<string> _allowedHttpHostsSession = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _allowedCertHostsSession = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _allowedPopupHostsSession = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static readonly string[] DangerousExtensions = new string[]
        {
            ".exe", ".msi", ".bat", ".cmd", ".ps1", ".vbs", ".scr"
        };

        public SecurityManager(Settings settings)
        {
            _settings = settings;
        }

        // Builds CoreWebView2EnvironmentOptions with Tracking Prevention and WebRTC IP Leak Protection
        public CoreWebView2EnvironmentOptions CreateEnvironmentOptions()
        {
            CoreWebView2EnvironmentOptions options = new CoreWebView2EnvironmentOptions();
            options.AreBrowserExtensionsEnabled = true;
            options.EnableTrackingPrevention = true;

            List<string> args = new List<string>();
            if (_settings != null && _settings.WebRtcLeakProtection)
            {
                args.Add("--force-webrtc-ip-handling-policy=default_public_interface_only");
            }

            if (args.Count > 0)
            {
                options.AdditionalBrowserArguments = string.Join(" ", args.ToArray());
            }

            return options;
        }

        // Applies profile-level and settings-level privacy, SmartScreen, and PDF rules to a tab's WebView2
        public async Task ApplyToWebViewAsync(CoreWebView2 core)
        {
            if (core == null)
            {
                return;
            }

            try
            {
                // 1. Tracking Prevention & Third-Party Cookie Protection:
                // Note: WebView2's Strict tracking prevention natively blocks third-party tracking cookies
                // and cross-site trackers while preserving federated logins for Gmail, YouTube, and Office Web.
                if (core.Profile != null)
                {
                    bool useStrict = (_settings == null) ||
                                     string.Equals(_settings.TrackingPrevention, "strict", StringComparison.OrdinalIgnoreCase) ||
                                     _settings.BlockThirdPartyCookies;

                    core.Profile.PreferredTrackingPreventionLevel = useStrict
                        ? CoreWebView2TrackingPreventionLevel.Strict
                        : CoreWebView2TrackingPreventionLevel.Balanced;
                }
            }
            catch
            {
            }

            try
            {
                // 2. Microsoft Defender SmartScreen, Passwords, Autofill, and full Edge PDF toolbar
                CoreWebView2Settings s = core.Settings;
                s.IsStatusBarEnabled = false;
                s.AreDefaultContextMenusEnabled = true;
                s.IsZoomControlEnabled = true;
                s.AreDevToolsEnabled = true;
                s.IsReputationCheckingRequired = (_settings == null) || _settings.SmartScreenEnabled;
                s.IsPasswordAutosaveEnabled = (_settings == null) || _settings.OfferSavePasswords;
                s.IsGeneralAutofillEnabled = (_settings == null) || _settings.AutofillForms;
                s.HiddenPdfToolbarItems = CoreWebView2PdfToolbarItems.None;
            }
            catch
            {
            }

            try
            {
                // 3. Global Privacy Control (GPC): define navigator.globalPrivacyControl = true on every document
                if (_settings == null || _settings.GlobalPrivacyControl)
                {
                    string gpcScript =
                        "(function(){try{Object.defineProperty(Navigator.prototype,'globalPrivacyControl',{get:function(){return true;},configurable:true,enumerable:true});}catch(e){}})();";
                    await core.AddScriptToExecuteOnDocumentCreatedAsync(gpcScript);
                }
            }
            catch
            {
            }
        }

        public void AllowHttpForHostInSession(string host)
        {
            if (!string.IsNullOrWhiteSpace(host))
            {
                _allowedHttpHostsSession.Add(host.Trim().ToLowerInvariant());
            }
        }

        public bool IsHttpAllowedForHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host))
            {
                return false;
            }
            return _allowedHttpHostsSession.Contains(host.Trim().ToLowerInvariant());
        }

        public void AllowCertificateErrorForHostInSession(string host)
        {
            if (!string.IsNullOrWhiteSpace(host))
            {
                _allowedCertHostsSession.Add(host.Trim().ToLowerInvariant());
            }
        }

        public bool IsCertificateErrorAllowedForHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host))
            {
                return false;
            }
            return _allowedCertHostsSession.Contains(host.Trim().ToLowerInvariant());
        }

        public void AllowPopupsForHost(string host)
        {
            if (!string.IsNullOrWhiteSpace(host))
            {
                _allowedPopupHostsSession.Add(host.Trim().ToLowerInvariant());
                if (_settings != null)
                {
                    _settings.SetPermissionDecision(host, "popups", "allow");
                }
            }
        }

        public bool ArePopupsAllowedForHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host))
            {
                return false;
            }
            if (_allowedPopupHostsSession.Contains(host.Trim().ToLowerInvariant()))
            {
                return true;
            }
            if (_settings != null)
            {
                string saved = _settings.GetPermissionDecision(host, "popups");
                return string.Equals(saved, "allow", StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }

        // Determines if an http:// URL should be upgraded to https:// under HTTPS-First mode
        public bool ShouldUpgradeToHttps(string rawUrl, out string httpsUrl, out string host)
        {
            httpsUrl = null;
            host = null;

            if (_settings != null && !_settings.HttpsFirstEnabled)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                return false;
            }

            Uri uri;
            if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out uri))
            {
                return false;
            }

            if (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            host = uri.Host;
            if (string.IsNullOrWhiteSpace(host))
            {
                return false;
            }

            // Skip localhost, loopback, and private network IPs
            if (IsLocalOrPrivateHost(host))
            {
                return false;
            }

            // Skip if user already clicked "Continue to unsafe site" for this host in this session
            if (IsHttpAllowedForHost(host))
            {
                return false;
            }

            UriBuilder builder = new UriBuilder(uri);
            builder.Scheme = "https";
            if (builder.Port == 80)
            {
                builder.Port = -1;
            }
            httpsUrl = builder.Uri.AbsoluteUri;
            return true;
        }

        public static bool IsLocalOrPrivateHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host))
            {
                return true;
            }

            string lower = host.Trim().ToLowerInvariant();
            if (lower == "localhost" || lower == "app.browser" || lower == "wallpaper.browser" || lower.EndsWith(".local", StringComparison.Ordinal))
            {
                return true;
            }

            IPAddress ip;
            if (IPAddress.TryParse(lower, out ip))
            {
                if (IPAddress.IsLoopback(ip))
                {
                    return true;
                }

                byte[] bytes = ip.GetAddressBytes();
                if (bytes.Length == 4)
                {
                    // 10.x.x.x, 127.x.x.x, 192.168.x.x, 172.16.x.x - 172.31.x.x, 169.254.x.x
                    if (bytes[0] == 10 || bytes[0] == 127)
                        return true;
                    if (bytes[0] == 192 && bytes[1] == 168)
                        return true;
                    if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                        return true;
                    if (bytes[0] == 169 && bytes[1] == 254)
                        return true;
                }
            }

            return false;
        }

        public static bool IsDangerousDownloadFile(string filePathOrName)
        {
            if (string.IsNullOrWhiteSpace(filePathOrName))
            {
                return false;
            }

            try
            {
                string ext = Path.GetExtension(filePathOrName);
                if (string.IsNullOrEmpty(ext))
                {
                    return false;
                }

                for (int i = 0; i < DangerousExtensions.Length; i++)
                {
                    if (string.Equals(ext, DangerousExtensions[i], StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        public static string MapPermissionKindToKey(CoreWebView2PermissionKind kind)
        {
            switch (kind)
            {
                case CoreWebView2PermissionKind.Camera:
                    return "camera";
                case CoreWebView2PermissionKind.Microphone:
                    return "microphone";
                case CoreWebView2PermissionKind.Geolocation:
                    return "geolocation";
                case CoreWebView2PermissionKind.Notifications:
                    return "notifications";
                default:
                    return kind.ToString().ToLowerInvariant();
            }
        }

        public static string MapPermissionKindToDisplayName(CoreWebView2PermissionKind kind)
        {
            switch (kind)
            {
                case CoreWebView2PermissionKind.Camera:
                    return "use your camera";
                case CoreWebView2PermissionKind.Microphone:
                    return "use your microphone";
                case CoreWebView2PermissionKind.Geolocation:
                    return "know your location";
                case CoreWebView2PermissionKind.Notifications:
                    return "show notifications";
                case CoreWebView2PermissionKind.ClipboardRead:
                    return "read your clipboard";
                default:
                    return "access " + kind.ToString();
            }
        }
    }
}
