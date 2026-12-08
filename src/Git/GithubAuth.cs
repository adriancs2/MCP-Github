using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace MCP_Github.Git
{
    /// <summary>Default account, stored at profiles/github_account.json. Token is DPAPI-encrypted.</summary>
    public class GithubAccount
    {
        [JsonProperty("login")] public string Login { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("email")] public string Email { get; set; }
        [JsonProperty("scopes")] public string Scopes { get; set; }
        [JsonProperty("token_encrypted")] public string TokenEncrypted { get; set; }
        [JsonProperty("signed_in_utc")] public DateTime SignedInUtc { get; set; }
    }

    public class GithubUser
    {
        public string Login, Name, Email;
    }

    public class DeviceCode
    {
        public string Code, UserCode, VerificationUri;
        public int Interval;
        public DateTime ExpiresUtc;
    }

    /// <summary>
    /// GitHub OAuth device flow. Needs the Client ID of an OAuth App with "Enable Device Flow" ticked.
    /// A login targets either the default account (profile = null) or one repo profile, so several
    /// GitHub accounts can be used side by side.
    /// </summary>
    public static class GithubAuth
    {
        private const string Scopes = "repo read:user user:email";
        private static readonly object _lock = new object();
        private static readonly Dictionary<string, PendingLogin> _pending = new Dictionary<string, PendingLogin>(StringComparer.OrdinalIgnoreCase);

        private class PendingLogin
        {
            public DeviceCode Device;
            public string State = "waiting", Error;
        }

        static GithubAuth()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }

        private static string AccountPath => Path.Combine(ProfileStore.ProfilesRoot, "github_account.json");
        private static string OAuthConfigPath => Path.Combine(ProfileStore.ProfilesRoot, "github_oauth.json");
        private static string Key(string profile) => string.IsNullOrWhiteSpace(profile) ? "" : ProfileStore.SanitizeProfileName(profile);

        // ---- default account ----

        public static GithubAccount LoadAccount()
        {
            if (!File.Exists(AccountPath)) return null;
            try { return JsonConvert.DeserializeObject<GithubAccount>(File.ReadAllText(AccountPath, Encoding.UTF8)); }
            catch { return null; }
        }

        public static string AccountToken()
        {
            var a = LoadAccount();
            try { return a == null ? null : ProfileStore.Unprotect(a.TokenEncrypted); } catch { return null; }
        }

        public static void Logout(string profile)
        {
            lock (_lock) _pending.Remove(Key(profile));
            if (string.IsNullOrWhiteSpace(profile))
            {
                if (File.Exists(AccountPath)) File.Delete(AccountPath);
                return;
            }
            var cfg = ProfileStore.Load(profile);
            cfg.TokenEncrypted = null;
            cfg.GithubLogin = null;
            ProfileStore.Save(cfg);
        }

        // ---- client id ----

        public static bool HasClientId()
        {
            try { GetClientId(null); return true; } catch { return false; }
        }

        public static string GetClientId(string overrideId)
        {
            if (!string.IsNullOrWhiteSpace(overrideId))
            {
                File.WriteAllText(OAuthConfigPath, JsonConvert.SerializeObject(new { client_id = overrideId.Trim() }, Formatting.Indented), new UTF8Encoding(false));
                return overrideId.Trim();
            }
            string env = Environment.GetEnvironmentVariable("MCP_GITHUB_CLIENT_ID");
            if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
            if (File.Exists(OAuthConfigPath))
            {
                string id = JObject.Parse(File.ReadAllText(OAuthConfigPath)).Value<string>("client_id");
                if (!string.IsNullOrWhiteSpace(id)) return id;
            }
            throw new ArgumentException("No GitHub OAuth Client ID configured. Create one at https://github.com/settings/applications/new (any name, homepage http://localhost, callback http://localhost), tick 'Enable Device Flow', then call github_login with client_id=<the Client ID>. It is remembered afterwards.");
        }

        // ---- device flow building blocks (also used by the WinForms editor) ----

        public static DeviceCode RequestDeviceCode(string clientId)
        {
            var resp = PostForm("https://github.com/login/device/code", $"client_id={Uri.EscapeDataString(clientId)}&scope={Uri.EscapeDataString(Scopes)}");
            if (resp["error"] != null)
                throw new InvalidOperationException($"GitHub refused the device code request: {resp.Value<string>("error")} - {resp.Value<string>("error_description")}. Check that the OAuth App has 'Enable Device Flow' ticked.");
            return new DeviceCode
            {
                Code = resp.Value<string>("device_code"),
                UserCode = resp.Value<string>("user_code"),
                VerificationUri = resp.Value<string>("verification_uri") ?? "https://github.com/login/device",
                Interval = Math.Max(5, resp.Value<int?>("interval") ?? 5),
                ExpiresUtc = DateTime.UtcNow.AddSeconds(resp.Value<int?>("expires_in") ?? 900)
            };
        }

        /// <summary>Blocks until the user authorizes; returns the access token. Throws on deny/expiry/cancel.</summary>
        public static string PollForToken(string clientId, DeviceCode dc, Func<bool> cancelled)
        {
            int interval = dc.Interval;
            while (DateTime.UtcNow < dc.ExpiresUtc)
            {
                for (int i = 0; i < interval * 4; i++)
                {
                    Thread.Sleep(250);
                    if (cancelled != null && cancelled()) throw new OperationCanceledException("Sign-in cancelled.");
                }
                JObject r;
                try
                {
                    r = PostForm("https://github.com/login/oauth/access_token",
                        $"client_id={Uri.EscapeDataString(clientId)}&device_code={Uri.EscapeDataString(dc.Code)}&grant_type=urn:ietf:params:oauth:grant-type:device_code");
                }
                catch { continue; }

                string err = r.Value<string>("error");
                if (err == "authorization_pending") continue;
                if (err == "slow_down") { interval += 5; continue; }
                if (err != null) throw new InvalidOperationException(err + ": " + r.Value<string>("error_description"));
                return r.Value<string>("access_token");
            }
            throw new TimeoutException("The sign-in code expired. Start again.");
        }

        public static void OpenBrowser(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        public static GithubUser GetUser(string token)
        {
            var user = JObject.Parse(GetRaw("https://api.github.com/user", token));
            string email = user.Value<string>("email");
            if (string.IsNullOrEmpty(email))
            {
                try
                {
                    foreach (var e in (JArray)JToken.Parse(GetRaw("https://api.github.com/user/emails", token)))
                        if (e.Value<bool>("primary")) { email = e.Value<string>("email"); break; }
                }
                catch { }
            }
            if (string.IsNullOrEmpty(email))
                email = $"{user.Value<long>("id")}+{user.Value<string>("login")}@users.noreply.github.com";
            return new GithubUser
            {
                Login = user.Value<string>("login"),
                Name = user.Value<string>("name") ?? user.Value<string>("login"),
                Email = email
            };
        }

        /// <summary>Stores a token for the default account (profile null) or a specific profile.</summary>
        public static GithubUser ApplyToken(string profile, string token)
        {
            var u = GetUser(token);
            if (string.IsNullOrWhiteSpace(profile))
            {
                var acct = new GithubAccount
                {
                    Login = u.Login, Name = u.Name, Email = u.Email, Scopes = Scopes,
                    TokenEncrypted = ProfileStore.Protect(token), SignedInUtc = DateTime.UtcNow
                };
                File.WriteAllText(AccountPath, JsonConvert.SerializeObject(acct, Formatting.Indented), new UTF8Encoding(false));
            }
            else
            {
                var cfg = ProfileStore.Load(profile);
                cfg.TokenEncrypted = ProfileStore.Protect(token);
                cfg.GithubLogin = u.Login;
                cfg.GithubUsername = u.Login;
                if (string.IsNullOrWhiteSpace(cfg.AuthorName)) cfg.AuthorName = u.Name;
                if (string.IsNullOrWhiteSpace(cfg.AuthorEmail)) cfg.AuthorEmail = u.Email;
                ProfileStore.Save(cfg);
            }
            return u;
        }

        // ---- MCP tool flow: start, poll in background, check status ----

        public static object StartLogin(string clientId, bool openBrowser, string profile)
        {
            if (!string.IsNullOrWhiteSpace(profile) && !ProfileStore.Exists(profile))
                throw new ArgumentException($"Profile '{profile}' not found. Create it first with git_create_profile.");

            clientId = GetClientId(clientId);
            var dc = RequestDeviceCode(clientId);
            var p = new PendingLogin { Device = dc };
            string key = Key(profile);
            lock (_lock) _pending[key] = p;

            var t = new Thread(() =>
            {
                try
                {
                    string token = PollForToken(clientId, dc, () => { lock (_lock) return !_pending.TryGetValue(key, out var cur) || cur != p; });
                    ApplyToken(profile, token);
                    p.State = "signed_in";
                }
                catch (OperationCanceledException) { }
                catch (TimeoutException) { p.State = "expired"; }
                catch (Exception ex) { p.State = "failed"; p.Error = ex.Message; }
            }) { IsBackground = true };
            t.Start();

            if (openBrowser) OpenBrowser(dc.VerificationUri);

            return new
            {
                status = "waiting_for_user",
                target = string.IsNullOrEmpty(key) ? "default account" : "profile " + key,
                user_code = dc.UserCode,
                verification_uri = dc.VerificationUri,
                expires_in_seconds = (int)(dc.ExpiresUtc - DateTime.UtcNow).TotalSeconds,
                next = "Enter the code at the URL and authorize, then call github_login_status" + (string.IsNullOrEmpty(key) ? "." : $" with profile='{key}'.")
            };
        }

        public static object Status(string profile)
        {
            string key = Key(profile);
            PendingLogin p;
            lock (_lock) _pending.TryGetValue(key, out p);
            if (p != null && p.State == "waiting")
                return new { status = "waiting_for_user", user_code = p.Device.UserCode, verification_uri = p.Device.VerificationUri };
            if (p != null && p.State != "signed_in")
                return new { status = p.State, error = p.Error };

            if (string.IsNullOrEmpty(key))
            {
                var a = LoadAccount();
                if (a == null) return new { status = "signed_out", next = "Call github_login." };
                return new { status = "signed_in", target = "default account", login = a.Login, name = a.Name, email = a.Email, signed_in_utc = a.SignedInUtc };
            }

            var cfg = ProfileStore.Load(key);
            if (string.IsNullOrEmpty(cfg.TokenEncrypted))
            {
                var a = LoadAccount();
                return new { status = "no_profile_login", target = "profile " + key, uses_default_account = a?.Login, next = $"Call github_login with profile='{key}' to give this profile its own account." };
            }
            return new { status = "signed_in", target = "profile " + key, login = cfg.GithubLogin ?? cfg.GithubUsername, author_name = cfg.AuthorName, author_email = cfg.AuthorEmail };
        }

        /// <summary>Calls /user with the token a profile (or the default account) would use.</summary>
        public static object WhoAmI(string profile)
        {
            string token;
            string source;
            if (!string.IsNullOrWhiteSpace(profile))
            {
                var cfg = ProfileStore.Load(profile);
                token = ProfileStore.TryUnprotect(cfg.TokenEncrypted);
                source = "profile " + cfg.ProfileName;
                if (token == null) { token = AccountToken(); source = "default account (profile has no own login)"; }
            }
            else { token = AccountToken(); source = "default account"; }

            if (token == null) return new { signed_in = false, source };
            var u = GetUser(token);
            return new { signed_in = true, source, login = u.Login, name = u.Name, email = u.Email };
        }

        // ---- HTTP helpers ----

        private static JObject PostForm(string url, string body)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.Accept = "application/json";
            req.UserAgent = "mcp-github";
            req.ContentType = "application/x-www-form-urlencoded";
            byte[] data = Encoding.ASCII.GetBytes(body);
            using (var s = req.GetRequestStream()) s.Write(data, 0, data.Length);
            return JObject.Parse(Read(req));
        }

        private static string GetRaw(string url, string token)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Accept = "application/vnd.github+json";
            req.UserAgent = "mcp-github";
            req.Headers["Authorization"] = "Bearer " + token;
            return Read(req);
        }

        private static string Read(HttpWebRequest req)
        {
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (WebException ex) when (ex.Response != null)
            {
                using (var sr = new StreamReader(ex.Response.GetResponseStream(), Encoding.UTF8))
                {
                    string body = sr.ReadToEnd();
                    var code = (int)((HttpWebResponse)ex.Response).StatusCode;
                    if (code == 401) throw new InvalidOperationException("GitHub token is invalid or revoked. Sign in again with github_login.");
                    if (body.TrimStart().StartsWith("{")) return body;
                    throw new InvalidOperationException($"GitHub HTTP {code}: {body}");
                }
            }
        }
    }
}
