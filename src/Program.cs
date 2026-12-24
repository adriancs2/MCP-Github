using MCP_Github.Core;
using MCP_Github.Git;
using MCP_Github.UI;
using Newtonsoft.Json;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace MCP_Github
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args != null && args.Length > 0)
            {
                string cmd = args[0].ToLowerInvariant();
                if (cmd == "--help" || cmd == "-h" || cmd == "/?") { PrintCliUsage(); return 0; }
                if (cmd == "--version" || cmd == "-v")
                {
                    var v = Assembly.GetExecutingAssembly().GetName().Version;
                    Console.WriteLine($"mcp-github {v.Major}.{v.Minor}.{v.Build}");
                    return 0;
                }

                try
                {
                    string Opt(string name)
                    {
                        int i = Array.FindIndex(args, x => x.Equals(name, StringComparison.OrdinalIgnoreCase));
                        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
                    }
                    string positional = args.Length > 1 && !args[1].StartsWith("--") ? args[1] : null;

                    if (cmd == "--login") return CliLogin(Opt("--client-id"), positional);
                    if (cmd == "--logout") { GithubAuth.Logout(positional); Console.WriteLine("Signed out."); return 0; }
                    if (cmd == "--whoami") { Print(GithubAuth.WhoAmI(positional)); return 0; }
                    if (cmd == "--list-profiles") { Print(ProfileStore.ListPublicSummaries()); return 0; }
                    if (cmd == "--ui" || cmd == "--create-profile" || cmd == "--edit-profile")
                        return CliProfile(cmd, args, positional, Opt);

                    if (args.Length < 2)
                        throw new ArgumentException("Missing <profile|repo_path>. Run 'mcp-github.exe --help'.");

                    var ctx = ResolveTarget(args[1]);
                    var rest = args.Skip(2).ToList();
                    switch (cmd)
                    {
                        case "--init":
                            if (Opt("--remote") != null) ctx.Remote = Opt("--remote");
                            return Report(GitOperations.Init(ctx, Opt("--branch"), Opt("--remote-url")));
                        case "--status":
                            Print(GitOperations.Status(ctx));
                            return 0;
                        case "--commit":
                            if (rest.Count < 1) throw new ArgumentException("Usage: mcp-github.exe --commit <profile|repo_path> \"message\" [path ...]");
                            return Report(GitOperations.Commit(ctx, rest[0], rest.Skip(1).ToList(), false));
                        case "--push":
                            return Report(GitOperations.Push(ctx, rest.FirstOrDefault(a => !a.StartsWith("--")), true,
                                rest.Contains("--force-with-lease"), false));
                        case "--pull":
                            string mode = rest.Contains("--merge") ? "merge" : rest.Contains("--ff-only") ? "ff-only" : "rebase";
                            return Report(GitOperations.Pull(ctx, rest.FirstOrDefault(a => !a.StartsWith("--")), mode));
                        case "--sync":
                            return Report(GitOperations.Sync(ctx, rest.FirstOrDefault(), rest.Skip(1).ToList(), null));
                        case "--log":
                            Print(GitOperations.Log(ctx, rest.Count > 0 && int.TryParse(rest[0], out int n) ? n : 10));
                            return 0;
                    }
                    Console.Error.WriteLine($"Unknown CLI option '{args[0]}'. Run 'mcp-github.exe --help' for usage, or run with no arguments for MCP stdio mode.");
                    return 1;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("Error: " + ex.Message);
                    return 1;
                }
            }

            // Default: MCP JSON-RPC stdio server
            var utf8 = new UTF8Encoding(false);
            try
            {
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
                Console.SetIn(new StreamReader(Console.OpenStandardInput(), utf8));
            }
            catch { }

            new McpServer().Run();
            return 0;
        }

        /// <summary>A CLI target is a saved profile name, or else a folder path.</summary>
        private static RepoContext ResolveTarget(string target)
        {
            bool isProfile = false;
            try { isProfile = ProfileStore.Exists(target); } catch { }
            return isProfile ? ProfileStore.Resolve(target, null) : ProfileStore.Resolve(null, target);
        }

        private static int CliProfile(string cmd, string[] args, string positional, Func<string, string> opt)
        {
            var d = new ProfileDraft
            {
                ProfileName = opt("--profile") ?? positional,
                RepoPath = opt("--repo"),
                Remote = opt("--remote"),
                Branch = opt("--branch"),
                AuthorName = opt("--author-name"),
                AuthorEmail = opt("--author-email"),
                GithubUsername = opt("--github-username"),
                Token = opt("--token")
            };
            bool isEdit = cmd == "--edit-profile" || (cmd == "--ui" && d.ProfileName != null && ProfileStore.Exists(d.ProfileName));
            bool headless = args.Any(a => a.Equals("--headless", StringComparison.OrdinalIgnoreCase) || a.Equals("--no-ui", StringComparison.OrdinalIgnoreCase));
            bool showUi = cmd == "--ui" || (!headless && (isEdit ? !d.HasAnyEditField : (d.ProfileName == null || d.RepoPath == null)));
            bool test = !args.Any(a => a.Equals("--no-test", StringComparison.OrdinalIgnoreCase));

            if (showUi)
            {
                var (result, saved, info) = MCP_Github.Tools.UiRunner.ShowProfileDialog(isEdit ? d.ProfileName : null, d);
                Console.WriteLine(MCP_Github.Tools.ProfileManager.BuildUiResponse(result, saved, info, isEdit ? d.ProfileName : null));
                return result == System.Windows.Forms.DialogResult.OK ? 0 : 1;
            }
            object r = isEdit
                ? MCP_Github.Tools.ProfileManager.EditHeadless(d.ProfileName, d, test)
                : MCP_Github.Tools.ProfileManager.CreateHeadless(d, args.Any(a => a.Equals("--overwrite", StringComparison.OrdinalIgnoreCase)), test);
            Print(r);
            return 0;
        }

        private static int CliLogin(string clientId, string profile)
        {
            dynamic start = Newtonsoft.Json.Linq.JObject.FromObject(GithubAuth.StartLogin(clientId, true, profile));
            Console.WriteLine($"Open {start.verification_uri} and enter code:  {start.user_code}");
            Console.WriteLine("Waiting for authorization...");
            while (true)
            {
                System.Threading.Thread.Sleep(2000);
                var st = Newtonsoft.Json.Linq.JObject.FromObject(GithubAuth.Status(profile));
                string s = st.Value<string>("status");
                if (s == "waiting_for_user") continue;
                Print(st);
                return s == "signed_in" ? 0 : 1;
            }
        }

        private static void Print(object o) => Console.WriteLine(JsonConvert.SerializeObject(o, Formatting.Indented));

        private static int Report(OpReport r)
        {
            Print(r);
            return r.Success ? 0 : 1;
        }

        private static void PrintCliUsage()
        {
            Console.WriteLine("mcp-github - MCP Git/GitHub commit, push & pull server & CLI");
            Console.WriteLine("Usage (<target> = saved profile name or repo folder path):");
            Console.WriteLine("  (no arguments)                                      Start MCP JSON-RPC stdio server");
            Console.WriteLine("  mcp-github.exe --login [profile] [--client-id ID]   Sign in to GitHub (default account, or one profile)");
            Console.WriteLine("  mcp-github.exe --whoami [profile] | --logout [profile]");
            Console.WriteLine("  mcp-github.exe --list-profiles");
            Console.WriteLine("  mcp-github.exe --ui [profile]                       Open the profile editor dialog");
            Console.WriteLine("  mcp-github.exe --create-profile <name> --repo <path> [--remote R] [--branch B]");
            Console.WriteLine("                 [--author-name N] [--author-email E] [--token T] [--headless] [--no-test] [--overwrite]");
            Console.WriteLine("  mcp-github.exe --edit-profile <name> [same options]");
            Console.WriteLine("  mcp-github.exe --init <target> [--branch B] [--remote-url URL] [--remote R]   (default branch main)");
            Console.WriteLine("  mcp-github.exe --status <target>                 Branch, ahead/behind, changed files");
            Console.WriteLine("  mcp-github.exe --commit <target> \"msg\" [path ...]   Stage (all or paths) and commit");
            Console.WriteLine("  mcp-github.exe --push <target> [branch] [--force-with-lease]");
            Console.WriteLine("  mcp-github.exe --pull <target> [branch] [--merge|--ff-only]   (default --rebase)");
            Console.WriteLine("  mcp-github.exe --sync <target> [\"msg\"] [path ...]   Commit, pull --rebase, push");
            Console.WriteLine("  mcp-github.exe --log <target> [count]");
            Console.WriteLine("  mcp-github.exe --version | --help");
            Console.WriteLine("git.exe is found via MCP_GIT_PATH, PATH, Program Files\\Git, or GitHub Desktop.");
        }
    }
}
