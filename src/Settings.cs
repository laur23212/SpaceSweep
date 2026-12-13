using System;
using System.Globalization;
using System.IO;
using Microsoft.Win32;

namespace SpaceSweep
{
    /// <summary>Small settings store in HKEY_CURRENT_USER\Software\SpaceSweep.</summary>
    public static class Settings
    {
        const string KeyPath = @"Software\SpaceSweep";

        public static string Get(string name, string def)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(KeyPath))
                {
                    var v = k == null ? null : k.GetValue(name);
                    return v == null ? def : v.ToString();
                }
            }
            catch { return def; }
        }

        public static void Set(string name, string value)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(KeyPath))
                {
                    if (value == null) k.DeleteValue(name, false);
                    else k.SetValue(name, value);
                }
            }
            catch { }
        }

        public static bool GetBool(string name, bool def)
        {
            string v = Get(name, null);
            return v == null ? def : v == "1";
        }

        public static void SetBool(string name, bool value) { Set(name, value ? "1" : "0"); }

        public static int GetInt(string name, int def)
        {
            int r;
            return int.TryParse(Get(name, null), out r) ? r : def;
        }

        public static DateTime? GetTime(string name)
        {
            DateTime t;
            return DateTime.TryParse(Get(name, null), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out t) ? t : (DateTime?)null;
        }

        public static void SetTime(string name, DateTime t) { Set(name, t.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture)); }

        public static void DeleteAll()
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(KeyPath, false); } catch { }
        }

        /// <summary>%LOCALAPPDATA%\SpaceSweep — update downloads and helper files.</summary>
        public static string DataDir
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpaceSweep");
                try { Directory.CreateDirectory(d); } catch { }
                return d;
            }
        }
    }
}
