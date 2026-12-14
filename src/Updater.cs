using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace RamTestPro
{
    public class GitHubReleaseInfo
    {
        public string TagName;
        public string Version;
        public string DownloadUrl;
        public string Sha256Url;
        public string HtmlUrl;
    }

    /// <summary>
    /// SHA-256 verified self-updater via GitHub Releases (namhbcf1/truongphat-ramtest).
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
                        var shaM = Regex.Match(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+SHA256SUMS\\.txt)\"", RegexOptions.IgnoreCase);
                        var htmlM = Regex.Match(json, "\"html_url\"\\s*:\\s*\"(https://github\\.com/[^\"]+/releases/tag/[^\"]+)\"");
                        if (!dlM.Success) return null;

                        return new GitHubReleaseInfo
                        {
                            TagName = tag,
                            Version = cleanVer,
                            DownloadUrl = dlM.Groups[1].Value,
                            Sha256Url = shaM.Success ? shaM.Groups[1].Value : null,
                            HtmlUrl = htmlM.Success ? htmlM.Groups[1].Value : ("https://github.com/" + Repo + "/releases/latest")
                        };
                    }
                }
                catch (WebException wex)
                {
                    var r = wex.Response as HttpWebResponse;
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
            try { return new Version(remoteVer) > new Version(localVer); }
            catch { return false; }
        }

        private static string ComputeSha256(string filePath)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(filePath))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new StringBuilder(64);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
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

                        if (!File.Exists(newExe) || new FileInfo(newExe).Length < 30000)
                        {
                            DiagnosticsReporter.ReportAsync("update_download", "Downloaded exe too small");
                            return "File tải về không hợp lệ.";
                        }

                        // Verify SHA-256 against SHA256SUMS.txt if published in release
                        if (!string.IsNullOrEmpty(release.Sha256Url))
                        {
                            wc.Headers.Clear();
                            wc.Headers.Add("User-Agent", "RamTestPro/" + CurrentVersion);
                            string sumsTxt = wc.DownloadString(release.Sha256Url);
                            var m = Regex.Match(sumsTxt ?? "", @"([a-fA-F0-9]{64})");
                            if (m.Success)
                            {
                                string expected = m.Groups[1].Value.ToLowerInvariant();
                                string actual = ComputeSha256(newExe);
                                if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                                {
                                    File.Delete(newExe);
                                    DiagnosticsReporter.ReportAsync("update_download", "SHA256 mismatch on update");
                                    return "Lỗi xác minh toàn vẹn SHA-256! Đã hủy cập nhật để đảm bảo an toàn.";
                                }
                            }
                        }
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
                    return null;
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
