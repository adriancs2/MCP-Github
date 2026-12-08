using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace MCP_Github.Git
{
    public class GitResult
    {
        public int ExitCode;
        public string StdOut;
        public string StdErr;
        public string Command;
        public bool Ok => ExitCode == 0;
        public string Combined => (StdOut + (string.IsNullOrWhiteSpace(StdErr) ? "" : "\n" + StdErr)).Trim();
    }

    /// <summary>Runs git.exe non-interactively and captures output.</summary>
    public static class GitRunner
    {
        private static string _gitPath;

        public static string GitPath
        {
            get
            {
                if (_gitPath == null) _gitPath = LocateGit();
                return _gitPath;
            }
        }

        private static string LocateGit()
        {
            var candidates = new List<string>();

            string env = Environment.GetEnvironmentVariable("MCP_GIT_PATH");
            if (!string.IsNullOrWhiteSpace(env)) candidates.Add(env.Trim('"'));

            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try { candidates.Add(Path.Combine(dir.Trim('"'), "git.exe")); } catch { }
            }

            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            candidates.Add(Path.Combine(pf, @"Git\cmd\git.exe"));
            candidates.Add(Path.Combine(pf86, @"Git\cmd\git.exe"));
            candidates.Add(Path.Combine(local, @"Programs\Git\cmd\git.exe"));

            // GitHub Desktop ships its own git: %LOCALAPPDATA%\GitHubDesktop\app-x.y.z\resources\app\git\cmd\git.exe
            try
            {
                string ghd = Path.Combine(local, "GitHubDesktop");
                if (Directory.Exists(ghd))
                    foreach (string app in Directory.GetDirectories(ghd, "app-*").OrderByDescending(d => d))
                        candidates.Add(Path.Combine(app, @"resources\app\git\cmd\git.exe"));
            }
            catch { }

            foreach (string c in candidates)
                if (File.Exists(c)) return c;

            throw new InvalidOperationException("git.exe not found. Install Git for Windows (https://git-scm.com/download/win) or set the MCP_GIT_PATH environment variable to the full path of git.exe.");
        }

        public static GitResult Run(RepoContext ctx, int timeoutSeconds, params string[] args)
        {
            return Run(ctx, timeoutSeconds, (IEnumerable<string>)args);
        }

        public static GitResult Run(RepoContext ctx, int timeoutSeconds, IEnumerable<string> args)
        {
            var argList = args.ToList();
            string argLine = string.Join(" ", argList.Select(Quote));

            var psi = new ProcessStartInfo(GitPath, argLine)
            {
                WorkingDirectory = ctx.RepoPath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false)
            };

            // Never block waiting on a credential prompt or editor.
            psi.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            psi.EnvironmentVariables["GCM_INTERACTIVE"] = "never";
            psi.EnvironmentVariables["GIT_EDITOR"] = "true";
            psi.EnvironmentVariables["GIT_MERGE_AUTOEDIT"] = "no";
            psi.EnvironmentVariables["LC_ALL"] = "C";

            var configs = new List<KeyValuePair<string, string>>();
            configs.Add(new KeyValuePair<string, string>("core.quotepath", "false"));
            if (!string.IsNullOrEmpty(ctx.AuthorName)) configs.Add(new KeyValuePair<string, string>("user.name", ctx.AuthorName));
            if (!string.IsNullOrEmpty(ctx.AuthorEmail)) configs.Add(new KeyValuePair<string, string>("user.email", ctx.AuthorEmail));
            if (!string.IsNullOrEmpty(ctx.Token))
            {
                // Passed via GIT_CONFIG_* env (git >= 2.31) so the token is never on the command line
                // nor persisted in .git/config. GitHub accepts Basic auth with a PAT as password.
                string user = string.IsNullOrWhiteSpace(ctx.GithubUsername) ? "x-access-token" : ctx.GithubUsername;
                string basic = Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + ctx.Token));
                configs.Add(new KeyValuePair<string, string>("http.https://github.com/.extraHeader", "Authorization: Basic " + basic));
            }
            psi.EnvironmentVariables["GIT_CONFIG_COUNT"] = configs.Count.ToString();
            for (int i = 0; i < configs.Count; i++)
            {
                psi.EnvironmentVariables["GIT_CONFIG_KEY_" + i] = configs[i].Key;
                psi.EnvironmentVariables["GIT_CONFIG_VALUE_" + i] = configs[i].Value;
            }

            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (stdout) stdout.AppendLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (stderr) stderr.AppendLine(e.Data); };
                p.Start();
                p.StandardInput.Close();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                if (!p.WaitForExit(Math.Max(5, timeoutSeconds) * 1000))
                {
                    try { p.Kill(); } catch { }
                    throw new TimeoutException($"git {argList.FirstOrDefault()} timed out after {timeoutSeconds}s.");
                }
                p.WaitForExit(); // flush async readers

                return new GitResult
                {
                    ExitCode = p.ExitCode,
                    StdOut = stdout.ToString().TrimEnd(),
                    StdErr = stderr.ToString().TrimEnd(),
                    Command = "git " + argLine
                };
            }
        }

        /// <summary>Runs and throws with git's message on non-zero exit.</summary>
        public static GitResult RunChecked(RepoContext ctx, int timeoutSeconds, params string[] args)
        {
            var r = Run(ctx, timeoutSeconds, args);
            if (!r.Ok)
                throw new InvalidOperationException($"{r.Command} failed (exit {r.ExitCode}): {r.Combined}");
            return r;
        }

        // Windows CommandLineToArgvW quoting rules.
        private static string Quote(string arg)
        {
            if (arg == null) return "\"\"";
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"', '\n' }) < 0) return arg;
            var sb = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\') { backslashes++; continue; }
                if (c == '"') { sb.Append('\\', backslashes * 2 + 1); sb.Append('"'); }
                else { sb.Append('\\', backslashes); sb.Append(c); }
                backslashes = 0;
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }
    }
}
