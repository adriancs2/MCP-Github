using MCP_Github.Git;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace MCP_Github.UI
{
    /// <summary>Values supplied by the caller (tool args / CLI) to create or pre-fill a profile.</summary>
    public class ProfileDraft
    {
        public string ProfileName, RepoPath, Remote, Branch, AuthorName, AuthorEmail, GithubUsername, Token;

        public bool HasAnyEditField =>
            RepoPath != null || Remote != null || Branch != null || AuthorName != null ||
            AuthorEmail != null || GithubUsername != null || Token != null;
    }

    public class ProfileEditorForm : Form
    {
        private readonly string _existing;
        private readonly GitProfileConfig _original;

        private TextBox txtName, txtRepo, txtRemote, txtBranch, txtAuthor, txtEmail, txtToken;
        private Label lblAccount, lblCode, lblStatus;
        private Button btnSignIn, btnSignOut, btnTest, btnSave, btnCancel;

        // GitHub sign-in state (not persisted until Save).
        private string _newToken;          // from device flow or pasted
        private string _newLogin;
        private bool _clearToken;
        private CancellationTokenSource _signInCts;

        // Reported back to the caller.
        public string SavedProfileName { get; private set; }
        public string ClosedBy { get; private set; } = "unknown";
        public string CloseReasonRaw { get; private set; }
        public int TestAttempts { get; private set; }
        public string LastTestResult { get; private set; }
        public string LastTestMessage { get; private set; }
        public bool LastTestMatchesFinalSettings { get; private set; }
        public int SaveAttempts { get; private set; }
        public string LastSaveError { get; private set; }
        public string SignInResult { get; private set; } // null | signed_in | failed | cancelled
        public string SignedInAs => _newLogin;
        private string _testedFingerprint;
        private bool _saveClicked, _cancelClicked, _escPressed;

        public ProfileEditorForm(string existingProfile, ProfileDraft prefill)
        {
            _existing = !string.IsNullOrWhiteSpace(existingProfile) && ProfileStore.Exists(existingProfile) ? existingProfile : null;
            _original = _existing != null ? ProfileStore.Load(_existing) : new GitProfileConfig { Remote = "origin" };
            BuildUi();
            LoadValues(prefill);
        }

        // ---------------- layout ----------------

        private void BuildUi()
        {
            Text = _existing != null ? $"mcp-github - Edit profile '{_existing}'" : "mcp-github - New profile";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(560, 500);
            KeyPreview = true;

            var grid = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 3, Padding = new Padding(12), AutoSize = true };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));

            txtName = AddRow(grid, "Profile name");
            txtName.ReadOnly = _existing != null;
            txtRepo = AddRow(grid, "Repository folder", MakeButton("Browse...", BrowseRepo));
            txtRemote = AddRow(grid, "Remote");
            txtBranch = AddRow(grid, "Branch (empty = current)");
            txtAuthor = AddRow(grid, "Author name");
            txtEmail = AddRow(grid, "Author email");

            // GitHub account section
            grid.Controls.Add(new Label { Text = "GitHub account", AutoSize = true, Anchor = AnchorStyles.Left, Font = new Font(Font, FontStyle.Bold) }, 0, grid.RowCount);
            lblAccount = new Label { AutoSize = true, Anchor = AnchorStyles.Left };
            grid.Controls.Add(lblAccount, 1, grid.RowCount);
            grid.SetColumnSpan(lblAccount, 2);
            grid.RowCount++;

            var signRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
            btnSignIn = MakeButton("Sign in with GitHub", SignIn); btnSignIn.Width = 150;
            btnSignOut = MakeButton("Remove login", SignOut); btnSignOut.Width = 110;
            signRow.Controls.Add(btnSignIn);
            signRow.Controls.Add(btnSignOut);
            grid.Controls.Add(signRow, 1, grid.RowCount);
            grid.SetColumnSpan(signRow, 2);
            grid.RowCount++;

            lblCode = new Label { AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Color.DarkBlue, Font = new Font("Consolas", 14f, FontStyle.Bold), Visible = false };
            grid.Controls.Add(lblCode, 1, grid.RowCount);
            grid.SetColumnSpan(lblCode, 2);
            grid.RowCount++;

            txtToken = AddRow(grid, "...or paste a token");
            txtToken.UseSystemPasswordChar = true;
            txtToken.TextChanged += (s, e) => { if (txtToken.Text.Length > 0) { _clearToken = false; } UpdateAccountLabel(); };

            Controls.Add(grid);

            lblStatus = new Label { Dock = DockStyle.Bottom, Height = 60, Padding = new Padding(12, 4, 12, 4), ForeColor = Color.DimGray };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 44, Padding = new Padding(8) };
            btnCancel = MakeButton("Cancel", (s, e) => { _cancelClicked = true; DialogResult = DialogResult.Cancel; Close(); });
            btnSave = MakeButton("Save Profile", Save);
            btnTest = MakeButton("Test", Test);
            buttons.Controls.Add(btnCancel);
            buttons.Controls.Add(btnSave);
            buttons.Controls.Add(btnTest);
            Controls.Add(lblStatus);
            Controls.Add(buttons);

            AcceptButton = btnSave;
            CancelButton = btnCancel;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) _escPressed = true; };
            FormClosing += OnClosingTrack;
        }

        private static TextBox AddRow(TableLayoutPanel grid, string label, Control extra = null)
        {
            int r = grid.RowCount;
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, r);
            var tb = new TextBox { Dock = DockStyle.Fill };
            grid.Controls.Add(tb, 1, r);
            if (extra != null) grid.Controls.Add(extra, 2, r);
            else grid.SetColumnSpan(tb, 2);
            grid.RowCount++;
            return tb;
        }

        private static Button MakeButton(string text, EventHandler click)
        {
            var b = new Button { Text = text, Width = 95, Height = 26 };
            b.Click += click;
            return b;
        }

        private void LoadValues(ProfileDraft d)
        {
            d = d ?? new ProfileDraft();
            txtName.Text = d.ProfileName ?? _original.ProfileName ?? "";
            txtRepo.Text = d.RepoPath ?? _original.RepoPath ?? "";
            txtRemote.Text = d.Remote ?? _original.Remote ?? "origin";
            txtBranch.Text = d.Branch ?? _original.Branch ?? "";
            txtAuthor.Text = d.AuthorName ?? _original.AuthorName ?? "";
            txtEmail.Text = d.AuthorEmail ?? _original.AuthorEmail ?? "";
            if (!string.IsNullOrEmpty(d.Token)) txtToken.Text = d.Token;
            UpdateAccountLabel();
        }

        private void UpdateAccountLabel()
        {
            bool hasOwn = !_clearToken && (!string.IsNullOrEmpty(_newToken) || txtToken.Text.Length > 0 || !string.IsNullOrEmpty(_original.TokenEncrypted));
            string who;
            if (!string.IsNullOrEmpty(_newToken)) who = $"Signed in as {_newLogin} (saved when you click Save)";
            else if (txtToken.Text.Length > 0) who = "Pasted token (saved when you click Save)";
            else if (hasOwn) who = "Own login: " + (_original.GithubLogin ?? _original.GithubUsername ?? "token");
            else
            {
                var acct = GithubAuth.LoadAccount();
                who = acct != null ? $"Uses default account ({acct.Login})" : "Not signed in (uses Git Credential Manager)";
            }
            lblAccount.Text = who;
            btnSignOut.Enabled = hasOwn;
        }

        // ---------------- actions ----------------

        private void BrowseRepo(object sender, EventArgs e)
        {
            using (var dlg = new FolderBrowserDialog { Description = "Select the local Git repository folder", SelectedPath = Directory.Exists(txtRepo.Text) ? txtRepo.Text : "" })
                if (dlg.ShowDialog(this) == DialogResult.OK) txtRepo.Text = dlg.SelectedPath;
        }

        private void SignIn(object sender, EventArgs e)
        {
            string clientId;
            try { clientId = GithubAuth.GetClientId(null); }
            catch
            {
                clientId = Prompt("GitHub OAuth App Client ID",
                    "Create an OAuth App at github.com/settings/applications/new\r\n(homepage and callback: http://localhost) and tick 'Enable Device Flow'.\r\nPaste its Client ID:");
                if (string.IsNullOrWhiteSpace(clientId)) return;
                GithubAuth.GetClientId(clientId); // remember
            }

            DeviceCode dc;
            try { dc = GithubAuth.RequestDeviceCode(clientId); }
            catch (Exception ex) { SetStatus("Sign-in failed: " + ex.Message, true); SignInResult = "failed"; return; }

            try { Clipboard.SetText(dc.UserCode); } catch { }
            lblCode.Text = $"Code: {dc.UserCode}   (copied - paste it in the browser)";
            lblCode.Visible = true;
            btnSignIn.Enabled = false;
            SetStatus($"Waiting for you to authorize at {dc.VerificationUri} ...", false);
            GithubAuth.OpenBrowser(dc.VerificationUri);

            _signInCts = new CancellationTokenSource();
            var cts = _signInCts;
            var t = new Thread(() =>
            {
                try
                {
                    string token = GithubAuth.PollForToken(clientId, dc, () => cts.IsCancellationRequested);
                    var user = GithubAuth.GetUser(token);
                    BeginInvoke((Action)(() =>
                    {
                        _newToken = token; _newLogin = user.Login; _clearToken = false;
                        txtToken.Text = "";
                        if (string.IsNullOrWhiteSpace(txtAuthor.Text)) txtAuthor.Text = user.Name;
                        if (string.IsNullOrWhiteSpace(txtEmail.Text)) txtEmail.Text = user.Email;
                        SignInResult = "signed_in";
                        lblCode.Visible = false; btnSignIn.Enabled = true;
                        SetStatus($"Signed in as {user.Login}. Click Save Profile to keep it.", false);
                        UpdateAccountLabel();
                    }));
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (IsHandleCreated && !IsDisposed)
                        BeginInvoke((Action)(() =>
                        {
                            SignInResult = "failed";
                            lblCode.Visible = false; btnSignIn.Enabled = true;
                            SetStatus("Sign-in failed: " + ex.Message, true);
                        }));
                }
            }) { IsBackground = true };
            t.Start();
        }

        private void SignOut(object sender, EventArgs e)
        {
            _signInCts?.Cancel();
            _newToken = null; _newLogin = null; _clearToken = true;
            txtToken.Text = "";
            SetStatus("This profile's own login will be removed when you click Save Profile.", false);
            UpdateAccountLabel();
        }

        private RepoContext BuildContext()
        {
            var ctx = new RepoContext
            {
                RepoPath = txtRepo.Text.Trim(),
                Remote = string.IsNullOrWhiteSpace(txtRemote.Text) ? "origin" : txtRemote.Text.Trim(),
                Branch = txtBranch.Text.Trim(),
                AuthorName = txtAuthor.Text.Trim(),
                AuthorEmail = txtEmail.Text.Trim(),
                Token = EffectiveToken()
            };
            if (ctx.Token == null) ctx.Token = GithubAuth.AccountToken();
            return ctx;
        }

        private string EffectiveToken()
        {
            if (_clearToken) return null;
            if (!string.IsNullOrEmpty(_newToken)) return _newToken;
            if (txtToken.Text.Length > 0) return txtToken.Text.Trim();
            return ProfileStore.TryUnprotect(_original.TokenEncrypted);
        }

        private string Fingerprint() => string.Join("|", txtRepo.Text.Trim(), txtRemote.Text.Trim(), EffectiveToken()?.GetHashCode().ToString() ?? "-");

        private void Test(object sender, EventArgs e)
        {
            TestAttempts++;
            Cursor = Cursors.WaitCursor;
            try
            {
                var ctx = BuildContext();
                if (!Directory.Exists(ctx.RepoPath)) throw new InvalidOperationException("Repository folder does not exist.");
                GitOperations.EnsureRepo(ctx);
                var r = GitRunner.Run(ctx, 60, "ls-remote", "--heads", ctx.Remote);
                if (!r.Ok) throw new InvalidOperationException(r.Combined);
                string branch = GitOperations.CurrentBranchOrNull(ctx);
                LastTestResult = "success";
                LastTestMessage = $"Repository OK (branch {branch ?? "detached"}); remote '{ctx.Remote}' reachable and authorized.";
                _testedFingerprint = Fingerprint();
                SetStatus(LastTestMessage, false);
            }
            catch (Exception ex)
            {
                LastTestResult = "failed";
                LastTestMessage = ex.Message;
                _testedFingerprint = null;
                SetStatus("Test failed: " + ex.Message, true);
            }
            finally { Cursor = Cursors.Default; }
        }

        private void Save(object sender, EventArgs e)
        {
            SaveAttempts++;
            try
            {
                string name = ProfileStore.SanitizeProfileName(txtName.Text);
                if (_existing == null && ProfileStore.Exists(name))
                    throw new InvalidOperationException($"A profile named '{name}' already exists.");
                if (string.IsNullOrWhiteSpace(txtRepo.Text) || !Directory.Exists(txtRepo.Text.Trim()))
                    throw new InvalidOperationException("Repository folder does not exist.");

                var cfg = _existing != null ? ProfileStore.Load(_existing) : new GitProfileConfig();
                cfg.ProfileName = name;
                cfg.RepoPath = Path.GetFullPath(txtRepo.Text.Trim());
                cfg.Remote = string.IsNullOrWhiteSpace(txtRemote.Text) ? "origin" : txtRemote.Text.Trim();
                cfg.Branch = NullIfEmpty(txtBranch.Text);
                cfg.AuthorName = NullIfEmpty(txtAuthor.Text);
                cfg.AuthorEmail = NullIfEmpty(txtEmail.Text);

                if (_clearToken) { cfg.TokenEncrypted = null; cfg.GithubLogin = null; }
                if (!string.IsNullOrEmpty(_newToken))
                {
                    cfg.TokenEncrypted = ProfileStore.Protect(_newToken);
                    cfg.GithubLogin = _newLogin;
                    cfg.GithubUsername = _newLogin;
                }
                else if (txtToken.Text.Length > 0)
                {
                    cfg.TokenEncrypted = ProfileStore.Protect(txtToken.Text.Trim());
                    cfg.GithubLogin = null;
                }

                ProfileStore.Save(cfg);
                SavedProfileName = cfg.ProfileName;
                LastTestMatchesFinalSettings = _testedFingerprint != null && _testedFingerprint == Fingerprint();
                _saveClicked = true;
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                LastSaveError = ex.Message;
                SetStatus("Not saved: " + ex.Message, true);
            }
        }

        private void OnClosingTrack(object sender, FormClosingEventArgs e)
        {
            _signInCts?.Cancel();
            CloseReasonRaw = e.CloseReason.ToString();
            if (_saveClicked) ClosedBy = "save";
            else if (_escPressed) ClosedBy = "escape_key";
            else if (_cancelClicked) ClosedBy = "cancel";
            else if (e.CloseReason == CloseReason.UserClosing) ClosedBy = "window_x";
            else ClosedBy = e.CloseReason.ToString().ToLowerInvariant();
        }

        // ---------------- reporting helpers ----------------

        public List<string> GetChangedFields()
        {
            var list = new List<string>();
            void Cmp(string field, string before, string after)
            {
                if (!string.Equals((before ?? "").Trim(), (after ?? "").Trim(), StringComparison.Ordinal)) list.Add(field);
            }
            if (_existing == null) list.Add("profile_name");
            Cmp("repo_path", _original.RepoPath, txtRepo.Text);
            Cmp("remote", _original.Remote ?? "origin", txtRemote.Text);
            Cmp("branch", _original.Branch, txtBranch.Text);
            Cmp("author_name", _original.AuthorName, txtAuthor.Text);
            Cmp("author_email", _original.AuthorEmail, txtEmail.Text);
            return list;
        }

        /// <summary>"unchanged" | "signed_in" | "token_pasted" | "removed"</summary>
        public string GetLoginState()
        {
            if (!string.IsNullOrEmpty(_newToken)) return "signed_in";
            if (txtToken.Text.Length > 0) return "token_pasted";
            if (_clearToken && !string.IsNullOrEmpty(_original.TokenEncrypted)) return "removed";
            return "unchanged";
        }

        private void SetStatus(string text, bool error)
        {
            lblStatus.Text = text;
            lblStatus.ForeColor = error ? Color.Firebrick : Color.DarkGreen;
        }

        private static string NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        private string Prompt(string title, string message)
        {
            using (var f = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(440, 150), Font = Font, TopMost = true })
            {
                var lbl = new Label { Text = message, Left = 12, Top = 10, Width = 416, Height = 60 };
                var tb = new TextBox { Left = 12, Top = 75, Width = 416 };
                var ok = new Button { Text = "OK", Left = 272, Top = 110, Width = 75, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "Cancel", Left = 353, Top = 110, Width = 75, DialogResult = DialogResult.Cancel };
                f.Controls.AddRange(new Control[] { lbl, tb, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                return f.ShowDialog(this) == DialogResult.OK ? tb.Text.Trim() : null;
            }
        }
    }
}
