using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Arsenal
{
    static class Detect
    {
        const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

        // Installed version: "" when the program is present without a version, null when it is not installed.
        public static string Version(App app)
        {
            if (app == null) return null;
            if (!string.IsNullOrEmpty(app.DetectFile))
            {
                var path = Environment.ExpandEnvironmentVariables(app.DetectFile);
                if (!File.Exists(path)) return null;
                try
                {
                    var v = FileVersionInfo.GetVersionInfo(path).ProductVersion ?? "";
                    var plus = v.IndexOf('+');
                    return plus >= 0 ? v.Substring(0, plus) : v;
                }
                catch (Exception) { return ""; }
            }
            if (string.IsNullOrEmpty(app.DetectName)) return null;
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    var v = Find(hive, view, app.DetectName);
                    if (v != null) return v;
                }
            return null;
        }

        static string Find(RegistryHive hive, RegistryView view, string displayName)
        {
            try
            {
                using (var root = RegistryKey.OpenBaseKey(hive, view))
                using (var list = root.OpenSubKey(Uninstall))
                {
                    if (list == null) return null;
                    foreach (var name in list.GetSubKeyNames())
                        using (var k = list.OpenSubKey(name))
                        {
                            if (k == null) continue;
                            if (string.Equals(k.GetValue("DisplayName") as string, displayName, StringComparison.OrdinalIgnoreCase))
                                return (k.GetValue("DisplayVersion") as string) ?? "";
                        }
                }
            }
            catch (Exception) { }
            return null;
        }

        // True when a path pattern with * in any segment matches something, e.g. %LOCALAPPDATA%\Discord\app-*\modules.
        public static bool PathExists(string pattern)
        {
            var parts = Environment.ExpandEnvironmentVariables(pattern).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return false;
            var level = new List<string> { parts[0] + "\\" };
            for (var i = 1; i < parts.Length && level.Count > 0; i++)
            {
                var next = new List<string>();
                var last = i == parts.Length - 1;
                foreach (var dir in level)
                {
                    try
                    {
                        if (parts[i].IndexOfAny(new[] { '*', '?' }) >= 0)
                            next.AddRange(last ? Directory.GetFileSystemEntries(dir, parts[i]) : Directory.GetDirectories(dir, parts[i]));
                        else
                        {
                            var p = Path.Combine(dir, parts[i]);
                            if (Directory.Exists(p) || (last && File.Exists(p))) next.Add(p);
                        }
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                level = next;
            }
            return level.Count > 0;
        }
    }
}
