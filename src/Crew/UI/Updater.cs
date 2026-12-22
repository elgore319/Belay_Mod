using System;
using System.Collections;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Networking;

namespace Crew.UI
{
    // Keeps the mod current
    public class Updater : MonoBehaviour
    {
        public enum UpdateState { Idle, Checking, UpToDate, Available, Downloading, Ready, Failed }

        public static Updater Instance { get; private set; }

        public UpdateState State { get; private set; } = UpdateState.Idle;
        public string LatestVersion { get; private set; } = "";
        public string Message { get; private set; } = "";

        public bool PopupDismissed { get; set; }

        private const float RecheckMinutes = 10f;

        private string downloadUrl;
        private float nextCheck;

        private static readonly Regex DllUrl = new Regex(
            "\"browser_download_url\"\\s*:\\s*\"(https://github\\.com/[^\"]*?/releases/download/([^/\"]+)/Crew\\.dll)\"",
            RegexOptions.IgnoreCase);

        private static string PluginPath => Migration.PluginFile;

        private static bool IsLoaded(string path) =>
            string.Equals(Path.GetFullPath(path), Path.GetFullPath(typeof(Plugin).Assembly.Location), StringComparison.OrdinalIgnoreCase);

        private void Awake()
        {
            Instance = this;
            CleanUpOldFile();
            InstallPatcher();
        }

        private void Start()
        {
            ReportLaunchUpdate();
            nextCheck = Time.unscaledTime + 5f;
        }

        private void Update()
        {
            if (!Plugin.AutoUpdate.Value || Time.unscaledTime < nextCheck) return;
            nextCheck = Time.unscaledTime + RecheckMinutes * 60f;
            StartCoroutine(Check(autoInstall: true));
        }

        public void CheckNow() => StartCoroutine(Check(autoInstall: false));

        public void UpdateNow()
        {
            if (State == UpdateState.Available) InstallNow();
            else StartCoroutine(Check(autoInstall: true));
        }

        private static void InstallPatcher()
        {
            try
            {
                byte[] bytes;
                using (Stream s = typeof(Updater).Assembly.GetManifestResourceStream("Crew.CrewUpdater.dll"))
                {
                    if (s == null) return;
                    bytes = new byte[s.Length];
                    int read = 0;
                    while (read < bytes.Length)
                    {
                        int n = s.Read(bytes, read, bytes.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                }
                string dir = Path.Combine(BepInEx.Paths.PatcherPluginPath, "Crew");
                string path = Path.Combine(dir, "CrewUpdater.dll");
                if (File.Exists(path) && SameBytes(File.ReadAllBytes(path), bytes)) return;
                Directory.CreateDirectory(dir);
                if (File.Exists(path))
                {
                    string old = path + ".old";
                    try { if (File.Exists(old)) File.Delete(old); } catch { }
                    File.Move(path, old);
                }
                File.WriteAllBytes(path, bytes);
                Plugin.Log.LogInfo("Installed the launch updater at " + path);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Couldn't install the launch updater: " + e.Message);
            }
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static void ReportLaunchUpdate()
        {
            try
            {
                string marker = Path.Combine(Path.Combine(BepInEx.Paths.CachePath, "Crew"), "updated.txt");
                if (!File.Exists(marker)) return;
                File.Delete(marker);
                Plugin.Log.LogInfo("Updated to Crew " + Plugin.Version + " at launch");
                Run.RunFlow.Instance?.ShowNotice("Updated to Crew " + Plugin.Version + ".", 8f);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Couldn't read the update note: " + e.Message);
            }
        }

        // Compares two Crew versions; 0 when either can't be read
        public static int Compare(string a, string b)
        {
            if (!TryParse(a, out var va) || !TryParse(b, out var vb)) return 0;
            return va.CompareTo(vb);
        }

        // Restarts the game through Steam so the downloaded update loads
        public static void RestartGame()
        {
            try
            {
                uint appId = Steamworks.SteamClient.IsValid ? Steamworks.SteamClient.AppId.Value : 0;
                if (appId != 0)
                {
                    // Steam ignores a launch while the game is still running, so wait for this copy to exit
                    var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe",
                        "/c timeout /t 5 /nobreak >nul & start \"\" \"steam://rungameid/" + appId + "\"")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    };
                    System.Diagnostics.Process.Start(psi);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Couldn't schedule the relaunch: " + e.Message);
            }
            Application.Quit();
        }

        public void InstallNow()
        {
            if (State == UpdateState.Available && downloadUrl != null)
            {
                StartCoroutine(Download());
            }
        }

        private static void CleanUpOldFile()
        {
            try
            {
                string old = PluginPath + ".old";
                if (File.Exists(old)) File.Delete(old);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Couldn't remove the previous Crew.dll.old: " + e.Message);
            }
        }

        private IEnumerator Check(bool autoInstall)
        {
            if (State == UpdateState.Checking || State == UpdateState.Downloading) yield break;
            UpdateState before = State;
            string installed = State == UpdateState.Ready ? LatestVersion : Plugin.Version;
            State = UpdateState.Checking;
            if (before != UpdateState.Ready) Message = "Checking for updates...";

            string url = "https://api.github.com/repos/" + Plugin.UpdateRepo.Value.Trim() + "/releases?per_page=20&t=" + DateTime.UtcNow.Ticks;
            using (var req = UnityWebRequest.Get(url))
            {
                req.SetRequestHeader("User-Agent", "Crew-Updater");
                req.SetRequestHeader("Accept", "application/vnd.github+json");
                req.SetRequestHeader("Cache-Control", "no-cache");
                req.timeout = 15;
                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    if (before == UpdateState.Ready) { State = UpdateState.Ready; yield break; }
                    Fail(req.responseCode == 404
                        ? "Update check failed: releases not found (is the repo public?)"
                        : "Update check failed: " + req.error);
                    yield break;
                }

                string body = req.downloadHandler.text ?? "";
                Version bestVer = null;
                string bestUrl = null;
                int seen = 0;
                // Release asset URLs contain the tag
                foreach (Match m in DllUrl.Matches(body))
                {
                    seen++;
                    string assetUrl = m.Groups[1].Value.Replace("\\/", "/");
                    if (!TryParse(Uri.UnescapeDataString(m.Groups[2].Value), out var v)) continue;
                    if (bestVer == null || v > bestVer) { bestVer = v; bestUrl = assetUrl; }
                }
                Plugin.Log.LogInfo($"Update check: {seen} release DLLs listed, newest {(bestVer != null ? bestVer.ToString() : "none")}, you have {installed}");
                if (seen == 0 && body.IndexOf("tag_name", StringComparison.Ordinal) < 0)
                {
                    if (before == UpdateState.Ready) { State = UpdateState.Ready; yield break; }
                    Fail("Update check failed: GitHub sent an unexpected reply");
                    yield break;
                }

                TryParse(installed, out var current);
                if (bestVer == null || current == null || bestVer <= current)
                {
                    if (before == UpdateState.Ready) { State = UpdateState.Ready; yield break; }
                    State = UpdateState.UpToDate;
                    Message = "Crew " + Plugin.Version + " is up to date.";
                    yield break;
                }

                LatestVersion = bestVer.ToString();
                downloadUrl = bestUrl;
                State = UpdateState.Available;
                Message = "Crew " + LatestVersion + " is available (you have " + Plugin.Version + ").";
                Plugin.Log.LogInfo(Message);
            }

            if (autoInstall)
            {
                yield return Download();
            }
        }

        private IEnumerator Download()
        {
            State = UpdateState.Downloading;
            Message = "Downloading Crew " + LatestVersion + "...";

            using (var req = UnityWebRequest.Get(downloadUrl))
            {
                req.SetRequestHeader("User-Agent", "Crew-Updater");
                req.timeout = 60;
                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    Fail("Update download failed: " + req.error);
                    yield break;
                }

                byte[] data = req.downloadHandler.data;
                if (data == null || data.Length < 1024 || data[0] != 'M' || data[1] != 'Z')
                {
                    Fail("Update download failed: the file isn't a valid DLL.");
                    yield break;
                }

                try
                {
                    Install(data);
                }
                catch (Exception e)
                {
                    Fail("Couldn't install the update: " + e.Message);
                    yield break;
                }
            }

            State = UpdateState.Ready;
            PopupDismissed = false;
            Message = "Crew " + LatestVersion + " is installed. Restart the game to use it.";
            Plugin.Log.LogInfo(Message);
            if (CL_GameManager.IsInGame()) Run.RunFlow.Instance?.ShowNotice(Message, 10f);
        }

        private static void Install(byte[] data)
        {
            string path = PluginPath;
            string fresh = path + ".new";
            string old = path + ".old";

            if (!File.Exists(path) || !IsLoaded(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, data);
                return;
            }

            File.WriteAllBytes(fresh, data);
            if (File.Exists(old))
            {
                try
                {
                    File.Delete(old);
                }
                catch
                {
                    File.Copy(fresh, path, true);
                    File.Delete(fresh);
                    return;
                }
            }
            File.Move(path, old);
            try
            {
                File.Move(fresh, path);
            }
            catch
            {
                File.Move(old, path);
                throw;
            }
        }

        private void Fail(string message)
        {
            State = UpdateState.Failed;
            Message = message;
            Plugin.Log.LogWarning(message);
        }

        private static bool TryParse(string tag, out Version v)
        {
            v = null;
            if (string.IsNullOrEmpty(tag)) return false;
            string s = tag.Trim().TrimStart('v', 'V');
            int dash = s.IndexOfAny(new[] { '-', '+' });
            if (dash >= 0) s = s.Substring(0, dash);
            if (!Version.TryParse(s, out var parsed)) return false;
            v = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0));
            return true;
        }
    }
}
