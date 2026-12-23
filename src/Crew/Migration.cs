using System;
using System.IO;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;

namespace Crew
{
    /// <summary>
    /// Moves installs of the mod's earlier builds over to Crew's own files. This is the only place that knows the
    /// old file names, and it can be deleted once nobody is left on a build from before the move.
    ///
    /// The old updater can only fetch the old DLL name into the old folder, so the first Crew launch on such a PC
    /// runs from there. It then copies itself to plugins\Crew\Crew.dll, carries the settings over, and moves the
    /// old DLL, launch updater and settings aside (Windows allows renaming a loaded file). The leftovers are deleted
    /// on the next launch, when nothing has them loaded.
    /// </summary>
    internal static class Migration
    {
        private const string OldName = "Belay";
        private const string OldRepoSuffix = "/Belay_Mod";
        private const string Aside = ".old";

        /// <summary>Where Crew lives from now on.</summary>
        public static string PluginFile => Path.Combine(Path.Combine(Paths.PluginPath, Plugin.Name), Plugin.Name + ".dll");

        /// <summary>Runs first thing in Plugin.Awake, before any setting is bound.</summary>
        public static void Run(ConfigFile config)
        {
#if !MOD_SITE
            // Mod managers install into their own folder and profile, so mod-site builds have nothing to move.
            Step("plugin", MovePlugin);
            Step("settings", () => MoveSettings(config));
            Step("launch updater", () => SetAside(Path.Combine(Paths.PatcherPluginPath, OldName)));
            Step("cache", MoveCache);
#endif
        }

        private static void Step(string what, Action action)
        {
            try { action(); }
            catch (Exception e) { Plugin.Log.LogWarning("Moving the old " + what + " over failed: " + e.Message); }
        }

        private static void MovePlugin()
        {
            string running = typeof(Plugin).Assembly.Location;
            string oldDir = Path.Combine(Paths.PluginPath, OldName);
            if (!string.IsNullOrEmpty(running) && !SamePath(running, PluginFile))
            {
                // Started from the old folder: install this exact build in the new one.
                Directory.CreateDirectory(Path.GetDirectoryName(PluginFile));
                File.Copy(running, PluginFile, true);
                Plugin.Log.LogInfo("Installed Crew at " + PluginFile);
            }
            SetAside(oldDir);
        }

        /// <summary>Renames every .dll in the folder aside, or deletes the folder once nothing in it is loaded.</summary>
        private static void SetAside(string dir)
        {
            if (!Directory.Exists(dir)) return;
            try
            {
                Directory.Delete(dir, true);
                Plugin.Log.LogInfo("Removed the old folder " + dir);
                return;
            }
            catch
            {
                // Something in it is loaded right now.
            }
            foreach (string dll in Directory.GetFiles(dir, "*.dll"))
            {
                string aside = dll + Aside;
                if (File.Exists(aside)) File.Delete(aside);
                File.Move(dll, aside);
            }
        }

        private static void MoveSettings(ConfigFile config)
        {
            string dir = Paths.ConfigPath;
            if (!Directory.Exists(dir)) return;
            string[] old = Directory.GetFiles(dir, "*." + OldName.ToLowerInvariant() + ".cfg");
            if (old.Length == 0) return;
            if (!File.Exists(config.ConfigFilePath))
            {
                string text = File.ReadAllText(old[0]);
                // Installs that still update from the old repo follow the move.
                text = Regex.Replace(text, @"(?m)^(\s*UpdateRepo\s*=\s*)\S*" + Regex.Escape(OldRepoSuffix) + @"\s*$",
                    "${1}" + Plugin.DefaultUpdateRepo);
                text = text.Replace(OldName, Plugin.Name);
                File.WriteAllText(config.ConfigFilePath, text);
                config.Reload();
                Plugin.Log.LogInfo("Carried settings over from " + Path.GetFileName(old[0]));
            }
            foreach (string f in old) File.Delete(f);
        }

        private static void MoveCache()
        {
            string oldDir = Path.Combine(Paths.CachePath, OldName);
            if (!Directory.Exists(oldDir)) return;
            // The old updater leaves its "updated" note here on the launch that brought Crew in.
            string note = Path.Combine(oldDir, "updated.txt");
            if (File.Exists(note))
            {
                string target = Path.Combine(Path.Combine(Paths.CachePath, Plugin.Name), "updated.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(note, target, true);
            }
            Directory.Delete(oldDir, true);
        }

        private static bool SamePath(string a, string b) =>
            string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    }
}
