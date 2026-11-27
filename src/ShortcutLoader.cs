using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Media;

namespace FanTaskbar
{
    public class FanItem
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public string ResolvedTargetPath { get; set; }
        public string Arguments { get; set; }
        public string WorkingDirectory { get; set; }
        public ImageSource Icon { get; set; }
        public bool IsMoreFolderItem { get; set; }
        public List<RunningWindowInfo> RunningWindows { get; set; }

        public FanItem()
        {
            RunningWindows = new List<RunningWindowInfo>();
        }

        public void Launch(bool asAdmin = false)
        {
            if (string.IsNullOrWhiteSpace(Path))
                return;

            try
            {
                string target = Environment.ExpandEnvironmentVariables(Path);
                var psi = new ProcessStartInfo
                {
                    FileName = target,
                    UseShellExecute = true
                };

                if (asAdmin)
                    psi.Verb = "runas";

                if (!string.IsNullOrWhiteSpace(Arguments))
                    psi.Arguments = Environment.ExpandEnvironmentVariables(Arguments);

                if (!string.IsNullOrWhiteSpace(WorkingDirectory))
                {
                    string wd = Environment.ExpandEnvironmentVariables(WorkingDirectory);
                    if (Directory.Exists(wd))
                        psi.WorkingDirectory = wd;
                }
                else if (File.Exists(target))
                {
                    string dir = System.IO.Path.GetDirectoryName(target);
                    if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                        psi.WorkingDirectory = dir;
                }

                Process.Start(psi);
            }
            catch
            {
                // Silently ignore launch failure or UAC cancel
            }
        }

        public void OpenFileLocation()
        {
            try
            {
                string target = !string.IsNullOrWhiteSpace(ResolvedTargetPath) && File.Exists(ResolvedTargetPath)
                    ? ResolvedTargetPath
                    : Environment.ExpandEnvironmentVariables(Path ?? string.Empty);

                if (File.Exists(target))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", string.Format("/select,\"{0}\"", target))
                    {
                        UseShellExecute = true
                    });
                }
                else if (Directory.Exists(target))
                {
                    Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                }
            }
            catch { }
        }
    }

    public static class ShortcutLoader
    {
        private static readonly HashSet<string> SupportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".lnk", ".url", ".exe", ".bat", ".cmd", ".msc"
        };

        public static string GetGroupsRoot(string baseDir)
        {
            return Path.Combine(baseDir, "groups");
        }

        public static string ResolveGroupFolder(string groupNameOrPath, AppConfig config, string baseDir)
        {
            if (string.IsNullOrWhiteSpace(groupNameOrPath))
                return config.ResolveShortcutsFolder(baseDir);

            string expanded = Environment.ExpandEnvironmentVariables(groupNameOrPath.Trim());
            if (Path.IsPathRooted(expanded) && Directory.Exists(expanded))
                return expanded;

            string groupDir = Path.Combine(GetGroupsRoot(baseDir), expanded);
            if (Directory.Exists(groupDir))
                return groupDir;

            return config.ResolveShortcutsFolder(baseDir);
        }

        public static List<FanItem> LoadItems(AppConfig config, string baseDir, string groupNameOrPath = null)
        {
            var results = new List<FanItem>();
            bool isSpecificGroup = !string.IsNullOrWhiteSpace(groupNameOrPath);
            string mode = isSpecificGroup ? "folder" : (config.Mode ?? "both").Trim().ToLowerInvariant();
            string folderPath = ResolveGroupFolder(groupNameOrPath, config, baseDir);

            bool loadFolder = mode == "folder" || mode == "both";
            bool loadJson = !isSpecificGroup && (mode == "json" || mode == "both");

            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Load from JSON config first if configured (default group only)
            if (loadJson && config.Items != null)
            {
                foreach (var item in config.Items)
                {
                    if (item == null || string.IsNullOrWhiteSpace(item.Path))
                        continue;

                    string resolvedPath = Environment.ExpandEnvironmentVariables(item.Path);
                    string iconSource = !string.IsNullOrWhiteSpace(item.IconPath) ? item.IconPath : resolvedPath;
                    string displayName = !string.IsNullOrWhiteSpace(item.Name)
                        ? item.Name
                        : Path.GetFileNameWithoutExtension(resolvedPath);

                    results.Add(new FanItem
                    {
                        Name = displayName,
                        Path = resolvedPath,
                        ResolvedTargetPath = ShortcutResolver.ResolveTargetPath(resolvedPath),
                        Arguments = item.Arguments,
                        WorkingDirectory = item.WorkingDirectory,
                        Icon = IconExtractor.ExtractHighResIcon(iconSource, 128)
                    });
                    seenPaths.Add(resolvedPath);
                }
            }

            // 2. Load from folder (.lnk, .url, .exe, etc.)
            int overflowCount = 0;
            if (loadFolder)
            {
                if (!Directory.Exists(folderPath))
                {
                    try { Directory.CreateDirectory(folderPath); } catch { }
                }

                if (Directory.Exists(folderPath))
                {
                    IEnumerable<FileInfo> files = new DirectoryInfo(folderPath)
                        .GetFiles()
                        .Where(f => (f.Attributes & FileAttributes.Hidden) == 0 && SupportedExtensions.Contains(f.Extension));

                    string sortBy = (config.SortBy ?? "name").Trim().ToLowerInvariant();
                    if (sortBy == "modified")
                        files = files.OrderByDescending(f => f.LastWriteTimeUtc);
                    else
                        files = files.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase);

                    foreach (var file in files)
                    {
                        if (seenPaths.Contains(file.FullName))
                            continue;

                        results.Add(new FanItem
                        {
                            Name = Path.GetFileNameWithoutExtension(file.Name),
                            Path = file.FullName,
                            ResolvedTargetPath = ShortcutResolver.ResolveTargetPath(file.FullName),
                            Icon = IconExtractor.ExtractHighResIcon(file.FullName, 128)
                        });
                        seenPaths.Add(file.FullName);
                    }
                }
            }

            int maxItems = config.Appearance != null ? config.Appearance.MaxItems : 10;
            if (results.Count > maxItems)
            {
                overflowCount = results.Count - (maxItems - 1);
                results = results.Take(maxItems - 1).ToList();
                results.Add(new FanItem
                {
                    Name = string.Format("在文件夹中查看 (+{0})", overflowCount),
                    Path = folderPath,
                    ResolvedTargetPath = folderPath,
                    Icon = IconExtractor.CreateMoreFolderIcon(128),
                    IsMoreFolderItem = true
                });
            }

            if (results.Count == 0)
            {
                results.Add(new FanItem
                {
                    Name = "打开文件夹（放入 .lnk 快捷方式）",
                    Path = folderPath,
                    ResolvedTargetPath = folderPath,
                    Icon = IconExtractor.CreateMoreFolderIcon(128),
                    IsMoreFolderItem = true
                });
            }

            return results;
        }
    }
}
