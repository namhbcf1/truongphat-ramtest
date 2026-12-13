using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace RamTestPro
{
    public class GitHubReleaseInfo
    {
        public string TagName;
        public string Version;
        public string DownloadUrl;
        public string HtmlUrl;
    }

    /// <summary>
    /// Automatic self-updater via GitHub Releases (namhbcf1/truongphat-ramtest).
    /// Downloads new RamTestPro.exe and swaps it safely via a self-deleting CMD helper after exit.
    /// Disable with RAMTESTPRO_NO_AUTOUPDATE=1.
    /// </summary>
    public static class Updater
    {
        public const string Repo = "namhbcf1/truongphat-ramtest";
        public const string CurrentVersion = DiagnosticsReporter.AppVersion;

        static Updater()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
        }

        public static void CleanupOldBackup()
        {
            try
            {
                string bak = Process.GetCurrentProcess().MainModule.FileName + ".bak";
                if (File.Exists(bak)) File.Delete(bak);
            }
            catch { }
        }

        public static async Task<GitHubReleaseInfo> CheckForUpdateAsync()
        {
            if (Environment.GetEnvironmentVariable("RAMTESTPRO_NO_AUTOUPDATE") == "1")
                return null;

            return await Task.Run(() =>
            {
                try
                {
                    string apiUrl = "https://api.github.com/repos/" + Repo + "/releases/latest";
                    var req = (HttpWebRequest)WebRequest.Create(apiUrl);
                    req.Method = "GET";
                    req.UserAgent = "RamTestPro/" + CurrentVersion;
                    req.Accept = "application/vnd.github+json";
                    req.Timeout = 10000;

                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var sr = new StreamReader(resp.GetResponseStream()))
                    {
                        string json = sr.ReadToEnd();
                        var tagM = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\"");
                        if (!tagM.Success) return null;

                        string tag = tagM.Groups[1].Value.Trim();
                        string cleanVer = tag.TrimStart('v', 'V');
                        if (!IsNewer(cleanVer, CurrentVersion)) return null;

                        var dlM = Regex.Match(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+\\.exe)\"", RegexOptions.IgnoreCase);
                        var htmlM = Regex.Match(json, "\"html_url\"\\s*:\\s*\"(https://github\\.com/[^\"]+/releases/tag/[^\"]+)\"");
                        if (!dlM.Success) return null;

                        return new GitHubReleaseInfo
                        {
                            TagName = tag,
                            Version = cleanVer,
                            DownloadUrl = dlM.Groups[1].Value,
                            HtmlUrl = htmlM.Success ? htmlM.Groups[1].Value : ("https://github.com/" + Repo + "/releases/latest")
                        };
                    }
                }
                catch (WebException wex)
                {
                    var r = wex.Response as HttpWebResponse;
                    // 404 is normal before first release is published; only report unexpected errors
                    if (r == null || (int)r.StatusCode != 404)
                        DiagnosticsReporter.ReportAsync("update_check", "Check failed: " + wex.Message);
                    return null;
                }
                catch (Exception ex)
                {
                    DiagnosticsReporter.ReportAsync("update_check", "Check error: " + ex.Message);
                    return null;
                }
            });
        }

        public static bool IsNewer(string remoteVer, string localVer)
        {
            try
            {
                Version r = new Version(remoteVer);
                Version l = new Version(localVer);
                return r > l;
            }
            catch { return false; }
        }

        public static async Task<string> DownloadAndApplyUpdateAsync(GitHubReleaseInfo release)
        {
            return await Task.Run(() =>
            {
                try
                {
                    string updDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RamTestPro", "update");
                    Directory.CreateDirectory(updDir);
                    string newExe = Path.Combine(updDir, "RamTestPro_new.exe");

                    using (var wc = new WebClient())
                    {
                        wc.Headers.Add("User-Agent", "RamTestPro/" + CurrentVersion);
                        wc.DownloadFile(release.DownloadUrl, newExe);
                    }

                    if (!File.Exists(newExe) || new FileInfo(newExe).Length < 30000)
                    {
                        DiagnosticsReporter.ReportAsync("update_download", "Downloaded exe too small or missing");
                        return "File tải về không hợp lệ.";
                    }

                    string currentExe = Process.GetCurrentProcess().MainModule.FileName;
                    string bakExe = currentExe + ".bak";
                    string scriptPath = Path.Combine(updDir, "apply_update.cmd");
                    int pid = Process.GetCurrentProcess().Id;

                    string cmd = string.Format(
                        "@echo off\r\n" +
                        ":wait\r\n" +
                        "tasklist /FI \"PID eq {0}\" 2>NUL | find /I \"{0}\" >NUL\r\n" +
                        "if not errorlevel 1 (timeout /t 1 /nobreak >NUL & goto wait)\r\n" +
                        "if exist \"{2}\" del /f /q \"{2}\"\r\n" +
                        "move /y \"{1}\" \"{2}\" >NUL\r\n" +
                        "move /y \"{3}\" \"{1}\" >NUL\r\n" +
                        "start \"\" \"{1}\"\r\n" +
                        "del /f /q \"%~f0\"\r\n",
                        pid, currentExe, bakExe, newExe);

                    File.WriteAllText(scriptPath, cmd);
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = "/c \"" + scriptPath + "\"",
                        WindowStyle = ProcessWindowStyle.Hidden,
                        CreateNoWindow = true
                    });
                    return null; // success -> caller exits app
                }
                catch (Exception ex)
                {
                    DiagnosticsReporter.ReportAsync("update_apply", "Apply error: " + ex.Message);
                    return ex.Message;
                }
            });
        }
    }
}
