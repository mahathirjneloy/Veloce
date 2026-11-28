using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Veloce
{
    public class ShortcutTile
    {
        public string Title;
        public string Url;

        public ShortcutTile(string title, string url)
        {
            Title = title ?? "";
            Url = url ?? "";
        }
    }

    public class Settings
    {
        // Only 3 search engines exist in Veloce: google (default), yandex, brave
        public string SearchEngine = "google";
        public string Theme = "dark"; // dark, light, system
        public int SidebarWidth = 260;
        public bool SidebarCollapsed = false;
        public bool ReopenPreviousTabs = true;

        // Privacy & Security settings
        public string TrackingPrevention = "strict"; // strict, balanced
        public bool SmartScreenEnabled = true;
        public bool HttpsFirstEnabled = true;
        public bool BlockPopups = true;
        public bool WebRtcLeakProtection = true;
        public bool BlockThirdPartyCookies = true;
        public bool GlobalPrivacyControl = true;
        public bool WarnDangerousDownloads = true;

        // Passwords & Autofill
        public bool OfferSavePasswords = true;
        public bool AutofillForms = true;

        // Clear on exit
        public bool ClearOnExit = false;

        // Custom wallpaper filename stored inside %LOCALAPPDATA%\Veloce\wallpaper\
        public string WallpaperFile = "";

        // Persisted tabs & shortcuts
        public List<string> PinnedUrls = new List<string>();
        public List<string> SessionUrls = new List<string>();
        public List<ShortcutTile> Shortcuts = new List<ShortcutTile>();

        // Site permissions: key is "host|permissionKind", value is "allow" or "block"
        public Dictionary<string, string> SitePermissions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Per-site adblock disabled hosts
        public HashSet<string> AdBlockDisabledHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                public static string GetAppDataDirectory()
        {
            // Portable mode: all data lives in a "Data" folder next to Veloce.exe
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data");
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            return dir;
        }

        public static string GetSettingsFilePath()
        {
            return Path.Combine(GetAppDataDirectory(), "settings.txt");
        }

        public static string GetWallpaperDirectory()
        {
            string dir = Path.Combine(GetAppDataDirectory(), "wallpaper");
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            return dir;
        }

        public static string NormalizeSearchEngine(string engine)
        {
            if (string.IsNullOrWhiteSpace(engine))
            {
                return "google";
            }
            string lower = engine.Trim().ToLowerInvariant();
            if (lower == "yandex" || lower == "brave" || lower == "google")
            {
                return lower;
            }
            return "google";
        }

        public string GetSearchUrl(string query)
        {
            string encoded = Uri.EscapeDataString(query ?? "");
            string engine = NormalizeSearchEngine(SearchEngine);
            if (engine == "yandex")
            {
                return "https://yandex.com/search/?text=" + encoded;
            }
            if (engine == "brave")
            {
                return "https://search.brave.com/search?q=" + encoded;
            }
            return "https://www.google.com/search?q=" + encoded;
        }

        // Resolves whether Dark mode should currently be displayed
        public bool IsEffectiveDarkMode()
        {
            if (string.Equals(Theme, "light", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (string.Equals(Theme, "system", StringComparison.OrdinalIgnoreCase))
            {
                return NativeMethods.IsSystemInDarkMode();
            }
            return true;
        }

        public static Settings Load()
        {
            Settings s = new Settings();
            try
            {
                string path = GetSettingsFilePath();
                if (!File.Exists(path))
                {
                    s.InitDefaultShortcuts();
                    s.Save();
                    return s;
                }

                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                bool hasShortcutsKey = false;

                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    int eq = line.IndexOf('=');
                    if (eq <= 0)
                    {
                        continue;
                    }

                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();

                    if (string.Equals(key, "searchEngine", StringComparison.OrdinalIgnoreCase))
                        s.SearchEngine = NormalizeSearchEngine(val);
                    else if (string.Equals(key, "theme", StringComparison.OrdinalIgnoreCase))
                        s.Theme = NormalizeTheme(val);
                    else if (string.Equals(key, "sidebarWidth", StringComparison.OrdinalIgnoreCase))
                        s.SidebarWidth = ClampInt(val, 200, 400, 260);
                    else if (string.Equals(key, "sidebarCollapsed", StringComparison.OrdinalIgnoreCase))
                        s.SidebarCollapsed = ParseBool(val, false);
                    else if (string.Equals(key, "reopenPreviousTabs", StringComparison.OrdinalIgnoreCase))
                        s.ReopenPreviousTabs = ParseBool(val, true);
                    else if (string.Equals(key, "trackingPrevention", StringComparison.OrdinalIgnoreCase))
                        s.TrackingPrevention = string.Equals(val, "balanced", StringComparison.OrdinalIgnoreCase) ? "balanced" : "strict";
                    else if (string.Equals(key, "smartScreenEnabled", StringComparison.OrdinalIgnoreCase))
                        s.SmartScreenEnabled = ParseBool(val, true);
                    else if (string.Equals(key, "httpsFirstEnabled", StringComparison.OrdinalIgnoreCase))
                        s.HttpsFirstEnabled = ParseBool(val, true);
                    else if (string.Equals(key, "blockPopups", StringComparison.OrdinalIgnoreCase))
                        s.BlockPopups = ParseBool(val, true);
                    else if (string.Equals(key, "webRtcLeakProtection", StringComparison.OrdinalIgnoreCase))
                        s.WebRtcLeakProtection = ParseBool(val, true);
                    else if (string.Equals(key, "blockThirdPartyCookies", StringComparison.OrdinalIgnoreCase))
                        s.BlockThirdPartyCookies = ParseBool(val, true);
                    else if (string.Equals(key, "globalPrivacyControl", StringComparison.OrdinalIgnoreCase))
                        s.GlobalPrivacyControl = ParseBool(val, true);
                    else if (string.Equals(key, "warnDangerousDownloads", StringComparison.OrdinalIgnoreCase))
                        s.WarnDangerousDownloads = ParseBool(val, true);
                    else if (string.Equals(key, "offerSavePasswords", StringComparison.OrdinalIgnoreCase))
                        s.OfferSavePasswords = ParseBool(val, true);
                    else if (string.Equals(key, "autofillForms", StringComparison.OrdinalIgnoreCase))
                        s.AutofillForms = ParseBool(val, true);
                    else if (string.Equals(key, "clearOnExit", StringComparison.OrdinalIgnoreCase))
                        s.ClearOnExit = ParseBool(val, false);
                    else if (string.Equals(key, "wallpaperFile", StringComparison.OrdinalIgnoreCase))
                        s.WallpaperFile = val;
                    else if (string.Equals(key, "pinnedTab", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrWhiteSpace(val))
                            s.PinnedUrls.Add(val);
                    }
                    else if (string.Equals(key, "sessionTab", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrWhiteSpace(val))
                            s.SessionUrls.Add(val);
                    }
                    else if (string.Equals(key, "shortcutsInitialized", StringComparison.OrdinalIgnoreCase))
                    {
                        hasShortcutsKey = true;
                    }
                    else if (string.Equals(key, "shortcut", StringComparison.OrdinalIgnoreCase))
                    {
                        hasShortcutsKey = true;
                        int sep = val.IndexOf('\t');
                        if (sep > 0 && s.Shortcuts.Count < 8)
                        {
                            string stTitle = val.Substring(0, sep);
                            string stUrl = val.Substring(sep + 1);
                            if (!string.IsNullOrWhiteSpace(stUrl))
                            {
                                s.Shortcuts.Add(new ShortcutTile(stTitle, stUrl));
                            }
                        }
                    }
                    else if (string.Equals(key, "permission", StringComparison.OrdinalIgnoreCase))
                    {
                        string[] parts = val.Split('|');
                        if (parts.Length == 3 && !string.IsNullOrWhiteSpace(parts[0]))
                        {
                            string permKey = parts[0].ToLowerInvariant() + "|" + parts[1].ToLowerInvariant();
                            s.SitePermissions[permKey] = parts[2].ToLowerInvariant();
                        }
                    }
                    else if (string.Equals(key, "adblockOff", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrWhiteSpace(val))
                            s.AdBlockDisabledHosts.Add(val.ToLowerInvariant());
                    }
                }

                if (!hasShortcutsKey)
                {
                    s.InitDefaultShortcuts();
                }
            }
            catch
            {
            }
            return s;
        }

        private void InitDefaultShortcuts()
        {
            Shortcuts.Clear();
            Shortcuts.Add(new ShortcutTile("Google", "https://www.google.com"));
            Shortcuts.Add(new ShortcutTile("YouTube", "https://www.youtube.com"));
            Shortcuts.Add(new ShortcutTile("Gmail", "https://mail.google.com"));
            Shortcuts.Add(new ShortcutTile("GitHub", "https://github.com"));
        }

        public void Save()
        {
            try
            {
                SearchEngine = NormalizeSearchEngine(SearchEngine);
                Theme = NormalizeTheme(Theme);
                if (SidebarWidth < 200) SidebarWidth = 200;
                if (SidebarWidth > 400) SidebarWidth = 400;

                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# Veloce 2.0 Settings");
                sb.AppendLine("searchEngine=" + SearchEngine);
                sb.AppendLine("theme=" + Theme);
                sb.AppendLine("sidebarWidth=" + SidebarWidth);
                sb.AppendLine("sidebarCollapsed=" + (SidebarCollapsed ? "true" : "false"));
                sb.AppendLine("reopenPreviousTabs=" + (ReopenPreviousTabs ? "true" : "false"));
                sb.AppendLine("trackingPrevention=" + TrackingPrevention);
                sb.AppendLine("smartScreenEnabled=" + (SmartScreenEnabled ? "true" : "false"));
                sb.AppendLine("httpsFirstEnabled=" + (HttpsFirstEnabled ? "true" : "false"));
                sb.AppendLine("blockPopups=" + (BlockPopups ? "true" : "false"));
                sb.AppendLine("webRtcLeakProtection=" + (WebRtcLeakProtection ? "true" : "false"));
                sb.AppendLine("blockThirdPartyCookies=" + (BlockThirdPartyCookies ? "true" : "false"));
                sb.AppendLine("globalPrivacyControl=" + (GlobalPrivacyControl ? "true" : "false"));
                sb.AppendLine("warnDangerousDownloads=" + (WarnDangerousDownloads ? "true" : "false"));
                sb.AppendLine("offerSavePasswords=" + (OfferSavePasswords ? "true" : "false"));
                sb.AppendLine("autofillForms=" + (AutofillForms ? "true" : "false"));
                sb.AppendLine("clearOnExit=" + (ClearOnExit ? "true" : "false"));
                sb.AppendLine("wallpaperFile=" + (WallpaperFile ?? ""));
                sb.AppendLine("shortcutsInitialized=true");

                for (int i = 0; i < PinnedUrls.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(PinnedUrls[i]))
                        sb.AppendLine("pinnedTab=" + PinnedUrls[i].Replace("\r", "").Replace("\n", ""));
                }

                for (int i = 0; i < SessionUrls.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(SessionUrls[i]))
                        sb.AppendLine("sessionTab=" + SessionUrls[i].Replace("\r", "").Replace("\n", ""));
                }

                for (int i = 0; i < Shortcuts.Count && i < 8; i++)
                {
                    ShortcutTile st = Shortcuts[i];
                    if (st != null && !string.IsNullOrWhiteSpace(st.Url))
                    {
                        string cleanTitle = (st.Title ?? "").Replace("\t", " ").Replace("\r", "").Replace("\n", "");
                        string cleanUrl = st.Url.Replace("\t", "").Replace("\r", "").Replace("\n", "");
                        sb.AppendLine("shortcut=" + cleanTitle + "\t" + cleanUrl);
                    }
                }

                foreach (KeyValuePair<string, string> kvp in SitePermissions)
                {
                    sb.AppendLine("permission=" + kvp.Key + "|" + kvp.Value);
                }

                foreach (string host in AdBlockDisabledHosts)
                {
                    sb.AppendLine("adblockOff=" + host);
                }

                File.WriteAllText(GetSettingsFilePath(), sb.ToString(), Encoding.UTF8);
            }
            catch
            {
            }
        }

        public string GetPermissionDecision(string host, string permissionKind)
        {
            if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(permissionKind))
            {
                return null;
            }
            string key = host.ToLowerInvariant() + "|" + permissionKind.ToLowerInvariant();
            string decision;
            if (SitePermissions.TryGetValue(key, out decision))
            {
                return decision;
            }
            return null;
        }

        public void SetPermissionDecision(string host, string permissionKind, string decision)
        {
            if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(permissionKind))
            {
                return;
            }
            string key = host.ToLowerInvariant() + "|" + permissionKind.ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(decision))
            {
                SitePermissions.Remove(key);
            }
            else
            {
                SitePermissions[key] = decision.ToLowerInvariant();
            }
            Save();
        }

        public void ResetPermissionsForHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host))
            {
                return;
            }
            string prefix = host.ToLowerInvariant() + "|";
            List<string> toRemove = new List<string>();
            foreach (string key in SitePermissions.Keys)
            {
                if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    toRemove.Add(key);
                }
            }
            for (int i = 0; i < toRemove.Count; i++)
            {
                SitePermissions.Remove(toRemove[i]);
            }
            Save();
        }

        public string BuildSitePermissionsJson(string host)
        {
            string h = (host ?? "").ToLowerInvariant();
            string cam = GetPermissionDecision(h, "camera") ?? "ask";
            string mic = GetPermissionDecision(h, "microphone") ?? "ask";
            string loc = GetPermissionDecision(h, "geolocation") ?? "ask";
            string notif = GetPermissionDecision(h, "notifications") ?? "block";

            StringBuilder sb = new StringBuilder();
            sb.Append("{");
            sb.Append("\"camera\":\"").Append(JsonEscape(cam)).Append("\",");
            sb.Append("\"microphone\":\"").Append(JsonEscape(mic)).Append("\",");
            sb.Append("\"geolocation\":\"").Append(JsonEscape(loc)).Append("\",");
            sb.Append("\"notifications\":\"").Append(JsonEscape(notif)).Append("\"");
            sb.Append("}");
            return sb.ToString();
        }

        // Builds full settings JSON payload for sidebar, newtab, and settings pages
        public string ToJson(string browserVersion, string wallpaperUrl)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{");
            sb.Append("\"type\":\"settings\",");
            sb.Append("\"searchEngine\":\"").Append(JsonEscape(NormalizeSearchEngine(SearchEngine))).Append("\",");
            sb.Append("\"theme\":\"").Append(JsonEscape(Theme)).Append("\",");
            sb.Append("\"effectiveDark\":").Append(IsEffectiveDarkMode() ? "true" : "false").Append(",");
            sb.Append("\"sidebarWidth\":").Append(SidebarWidth).Append(",");
            sb.Append("\"sidebarCollapsed\":").Append(SidebarCollapsed ? "true" : "false").Append(",");
            sb.Append("\"reopenPreviousTabs\":").Append(ReopenPreviousTabs ? "true" : "false").Append(",");
            sb.Append("\"trackingPrevention\":\"").Append(JsonEscape(TrackingPrevention)).Append("\",");
            sb.Append("\"smartScreenEnabled\":").Append(SmartScreenEnabled ? "true" : "false").Append(",");
            sb.Append("\"httpsFirstEnabled\":").Append(HttpsFirstEnabled ? "true" : "false").Append(",");
            sb.Append("\"blockPopups\":").Append(BlockPopups ? "true" : "false").Append(",");
            sb.Append("\"webRtcLeakProtection\":").Append(WebRtcLeakProtection ? "true" : "false").Append(",");
            sb.Append("\"blockThirdPartyCookies\":").Append(BlockThirdPartyCookies ? "true" : "false").Append(",");
            sb.Append("\"globalPrivacyControl\":").Append(GlobalPrivacyControl ? "true" : "false").Append(",");
            sb.Append("\"warnDangerousDownloads\":").Append(WarnDangerousDownloads ? "true" : "false").Append(",");
            sb.Append("\"offerSavePasswords\":").Append(OfferSavePasswords ? "true" : "false").Append(",");
            sb.Append("\"autofillForms\":").Append(AutofillForms ? "true" : "false").Append(",");
            sb.Append("\"clearOnExit\":").Append(ClearOnExit ? "true" : "false").Append(",");
            sb.Append("\"wallpaperUrl\":\"").Append(JsonEscape(wallpaperUrl ?? "")).Append("\",");
            sb.Append("\"engineVersion\":\"").Append(JsonEscape(browserVersion ?? "")).Append("\",");

            sb.Append("\"shortcuts\":[");
            for (int i = 0; i < Shortcuts.Count; i++)
            {
                if (i > 0) sb.Append(",");
                sb.Append("{\"title\":\"").Append(JsonEscape(Shortcuts[i].Title))
                  .Append("\",\"url\":\"").Append(JsonEscape(Shortcuts[i].Url)).Append("\"}");
            }
            sb.Append("]");

            sb.Append("}");
            return sb.ToString();
        }

        private static string NormalizeTheme(string val)
        {
            if (string.Equals(val, "light", StringComparison.OrdinalIgnoreCase)) return "light";
            if (string.Equals(val, "system", StringComparison.OrdinalIgnoreCase)) return "system";
            return "dark";
        }

        private static bool ParseBool(string val, bool defaultValue)
        {
            if (string.IsNullOrWhiteSpace(val)) return defaultValue;
            if (string.Equals(val, "true", StringComparison.OrdinalIgnoreCase) || val == "1") return true;
            if (string.Equals(val, "false", StringComparison.OrdinalIgnoreCase) || val == "0") return false;
            return defaultValue;
        }

        private static int ClampInt(string val, int min, int max, int defaultValue)
        {
            int parsed;
            if (!int.TryParse(val, out parsed)) return defaultValue;
            if (parsed < min) return min;
            if (parsed > max) return max;
            return parsed;
        }

        // Escapes quotes, backslashes, and control characters safely for manual JSON construction
        public static string JsonEscape(string input)
        {
            if (string.IsNullOrEmpty(input))
            {
                return "";
            }

            StringBuilder sb = new StringBuilder(input.Length + 8);
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '\"': sb.Append("\\\""); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 32)
                        {
                            sb.AppendFormat("\\u{0:X4}", (int)c);
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            return sb.ToString();
        }
    }
}
