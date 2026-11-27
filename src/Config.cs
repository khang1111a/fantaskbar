using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace FanTaskbar
{
    [DataContract]
    public class ShortcutConfigItem
    {
        [DataMember(Name = "name")]
        public string Name { get; set; }

        [DataMember(Name = "path")]
        public string Path { get; set; }

        [DataMember(Name = "arguments", IsRequired = false)]
        public string Arguments { get; set; }

        [DataMember(Name = "workingDirectory", IsRequired = false)]
        public string WorkingDirectory { get; set; }

        [DataMember(Name = "icon", IsRequired = false)]
        public string IconPath { get; set; }
    }

    [DataContract]
    public class AppearanceConfig
    {
        [DataMember(Name = "iconSize", IsRequired = false)]
        public double IconSize { get; set; }

        [DataMember(Name = "itemSpacing", IsRequired = false)]
        public double ItemSpacing { get; set; }

        [DataMember(Name = "arcRadius", IsRequired = false)]
        public double ArcRadius { get; set; }

        [DataMember(Name = "hoverScale", IsRequired = false)]
        public double HoverScale { get; set; }

        [DataMember(Name = "maxItems", IsRequired = false)]
        public int MaxItems { get; set; }

        [DataMember(Name = "showTrayIcon", IsRequired = false)]
        public bool ShowTrayIcon { get; set; }

        public AppearanceConfig()
        {
            IconSize = 52;
            ItemSpacing = 64;
            ArcRadius = 860;
            HoverScale = 1.22;
            MaxItems = 10;
            ShowTrayIcon = true;
        }
    }

    [DataContract]
    public class AppConfig
    {
        [DataMember(Name = "mode", IsRequired = false)]
        public string Mode { get; set; }

        [DataMember(Name = "shortcutsFolder", IsRequired = false)]
        public string ShortcutsFolder { get; set; }

        [DataMember(Name = "sortBy", IsRequired = false)]
        public string SortBy { get; set; }

        [DataMember(Name = "appearance", IsRequired = false)]
        public AppearanceConfig Appearance { get; set; }

        [DataMember(Name = "items", IsRequired = false)]
        public List<ShortcutConfigItem> Items { get; set; }

        public AppConfig()
        {
            Mode = "both";
            ShortcutsFolder = "shortcuts";
            SortBy = "name";
            Appearance = new AppearanceConfig();
            Items = new List<ShortcutConfigItem>();
        }

        public void Normalize()
        {
            if (string.IsNullOrWhiteSpace(Mode)) Mode = "both";
            if (string.IsNullOrWhiteSpace(ShortcutsFolder)) ShortcutsFolder = "shortcuts";
            if (string.IsNullOrWhiteSpace(SortBy)) SortBy = "name";
            if (Appearance == null) Appearance = new AppearanceConfig();
            if (Appearance.IconSize < 28 || Appearance.IconSize > 128) Appearance.IconSize = 52;
            if (Appearance.ItemSpacing < 40 || Appearance.ItemSpacing > 140) Appearance.ItemSpacing = 64;
            if (Appearance.ArcRadius < 250 || Appearance.ArcRadius > 3000) Appearance.ArcRadius = 860;
            if (Appearance.HoverScale < 1.0 || Appearance.HoverScale > 1.6) Appearance.HoverScale = 1.22;
            if (Appearance.MaxItems < 1 || Appearance.MaxItems > 24) Appearance.MaxItems = 10;
            if (Items == null) Items = new List<ShortcutConfigItem>();
        }

        public string ResolveShortcutsFolder(string baseDir)
        {
            string expanded = Environment.ExpandEnvironmentVariables(ShortcutsFolder ?? "shortcuts");
            if (Path.IsPathRooted(expanded))
                return expanded;
            return Path.GetFullPath(Path.Combine(baseDir, expanded));
        }
    }

    public static class ConfigManager
    {
        public static string GetBaseDirectory()
        {
            return AppDomain.CurrentDomain.BaseDirectory;
        }

        public static string GetConfigPath()
        {
            return Path.Combine(GetBaseDirectory(), "config.json");
        }

        public static AppConfig Load()
        {
            string path = GetConfigPath();
            if (!File.Exists(path))
            {
                var def = new AppConfig();
                def.Normalize();
                Save(def);
                return def;
            }

            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                using (var ms = new MemoryStream(bytes))
                {
                    var serializer = new DataContractJsonSerializer(typeof(AppConfig));
                    var cfg = (AppConfig)serializer.ReadObject(ms);
                    if (cfg == null) cfg = new AppConfig();
                    cfg.Normalize();
                    return cfg;
                }
            }
            catch
            {
                var fallback = new AppConfig();
                fallback.Normalize();
                return fallback;
            }
        }

        public static void Save(AppConfig config)
        {
            try
            {
                string path = GetConfigPath();
                var serializer = new DataContractJsonSerializer(typeof(AppConfig));
                using (var ms = new MemoryStream())
                {
                    serializer.WriteObject(ms, config);
                    string json = Encoding.UTF8.GetString(ms.ToArray());
                    File.WriteAllText(path, FormatJson(json), new UTF8Encoding(false));
                }
            }
            catch
            {
                // Ignore write errors if running from read-only folder
            }
        }

        private static string FormatJson(string json)
        {
            var sb = new StringBuilder();
            int indent = 0;
            bool inString = false;
            bool escaped = false;

            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (escaped)
                {
                    sb.Append(c);
                    escaped = false;
                    continue;
                }
                if (c == '\\' && inString)
                {
                    sb.Append(c);
                    escaped = true;
                    continue;
                }
                if (c == '"')
                {
                    inString = !inString;
                    sb.Append(c);
                    continue;
                }
                if (!inString)
                {
                    if (c == '{' || c == '[')
                    {
                        sb.Append(c);
                        sb.AppendLine();
                        indent++;
                        sb.Append(new string(' ', indent * 2));
                    }
                    else if (c == '}' || c == ']')
                    {
                        sb.AppendLine();
                        indent = Math.Max(0, indent - 1);
                        sb.Append(new string(' ', indent * 2));
                        sb.Append(c);
                    }
                    else if (c == ',')
                    {
                        sb.Append(c);
                        sb.AppendLine();
                        sb.Append(new string(' ', indent * 2));
                    }
                    else if (c == ':')
                    {
                        sb.Append(": ");
                    }
                    else if (!char.IsWhiteSpace(c))
                    {
                        sb.Append(c);
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }
    }
}
