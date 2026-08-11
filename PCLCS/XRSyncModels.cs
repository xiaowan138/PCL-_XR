using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace PCLCS.XR
{
    public sealed class UpdaterSettings
    {
        public string GameDirectory { get; set; }
        public string PclExecutable { get; set; }
        public bool IncludeResourcePacks { get; set; }
        public bool ResourcePackSelectionConfigured { get; set; }
        public bool ForceResourcePackSelection { get; set; }
        public List<string> SelectedResourcePacks { get; set; }
        public string SourceUrl { get; set; }

        public UpdaterSettings()
        {
            GameDirectory = "";
            PclExecutable = "";
            IncludeResourcePacks = true;
            ResourcePackSelectionConfigured = false;
            SelectedResourcePacks = new List<string>();
            SourceUrl = "https://xt586.scrbrbbs.com/api/v1/manifest.json";
        }
    }

    public sealed class SettingsStore
    {
        private readonly string file;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer();

        public SettingsStore()
        {
            string root = Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.ApplicationData), "PCL2-XR-Starhub-Transit");
            file = Path.Combine(root, "settings.json");
        }

        public string FilePath { get { return file; } }

        public UpdaterSettings Load()
        {
            if (!File.Exists(file)) return new UpdaterSettings();
            try
            {
                UpdaterSettings value = json.Deserialize<UpdaterSettings>(
                        File.ReadAllText(file, Encoding.UTF8));
                if (value == null) return new UpdaterSettings();
                if (value.GameDirectory == null) value.GameDirectory = "";
                if (value.PclExecutable == null) value.PclExecutable = "";
                if (value.SelectedResourcePacks == null) value.SelectedResourcePacks = new List<string>();
                if (String.IsNullOrWhiteSpace(value.SourceUrl))
                    value.SourceUrl = "https://xt586.scrbrbbs.com/api/v1/manifest.json";
                return value;
            }
            catch
            {
                return new UpdaterSettings();
            }
        }

        public void Save(UpdaterSettings settings)
        {
            string directory = Path.GetDirectoryName(file);
            Directory.CreateDirectory(directory);
            string temporary = file + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temporary, json.Serialize(settings), new UTF8Encoding(false));
            if (File.Exists(file))
            {
                string backup = file + ".bak";
                try { File.Replace(temporary, file, backup, true); }
                finally { try { if (File.Exists(backup)) File.Delete(backup); } catch { } }
            }
            else File.Move(temporary, file);
        }
    }

    internal sealed class PackageManifest
    {
        internal string Version;
        internal PackageInfo Mods;
        internal PackageInfo ResourcePacks;

        internal static PackageManifest Parse(string text)
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = 2 * 1024 * 1024;
            Dictionary<string, object> root = serializer.DeserializeObject(text)
                    as Dictionary<string, object>;
            if (root == null) throw new InvalidDataException("远程清单不是 JSON 对象");
            Dictionary<string, object> packages = ObjectMap(root, "packages", false) ?? root;
            PackageManifest result = new PackageManifest();
            result.Version = Text(root, "version", true);
            result.Mods = PackageInfo.Parse("mods", ObjectMap(packages, "mods", true));
            result.ResourcePacks = PackageInfo.Parse("resourcepacks",
                    ObjectMap(packages, "resourcepacks", true));
            return result;
        }

        internal static Dictionary<string, object> ObjectMap(
                Dictionary<string, object> map, string key, bool required)
        {
            object value;
            if (!map.TryGetValue(key, out value) || value == null)
            {
                if (required) throw new InvalidDataException("清单缺少字段：" + key);
                return null;
            }
            Dictionary<string, object> result = value as Dictionary<string, object>;
            if (result == null && required) throw new InvalidDataException("清单字段格式错误：" + key);
            return result;
        }

        internal static string Text(Dictionary<string, object> map, string key, bool required)
        {
            object value;
            string result = map.TryGetValue(key, out value) && value != null
                    ? Convert.ToString(value).Trim() : "";
            if (required && result.Length == 0) throw new InvalidDataException("清单缺少字段：" + key);
            return result;
        }
    }

    internal sealed class PackageInfo
    {
        internal string Category;
        internal string Version;
        internal string DownloadUrl;
        internal string Sha256;
        internal long Size;
        internal readonly List<string> Mirrors = new List<string>();

        internal static PackageInfo Parse(string category, Dictionary<string, object> map)
        {
            PackageInfo value = new PackageInfo();
            value.Category = category;
            value.Version = PackageManifest.Text(map, "version", true);
            value.DownloadUrl = PackageManifest.Text(map, "download_url", true);
            string hash = PackageManifest.Text(map, "hash", true).ToLowerInvariant();
            if (hash.StartsWith("sha256:")) hash = hash.Substring(7);
            if (hash.Length != 64 || !IsHex(hash)) throw new InvalidDataException(category + " SHA-256 无效");
            value.Sha256 = hash;
            object size;
            if (!map.TryGetValue("size", out size) || !Int64.TryParse(Convert.ToString(size), out value.Size)
                    || value.Size < 0) throw new InvalidDataException(category + " 文件大小无效");
            Uri uri;
            if (!Uri.TryCreate(value.DownloadUrl, UriKind.Absolute, out uri)
                    || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                throw new InvalidDataException(category + " 下载地址无效");
            object mirrors;
            if (map.TryGetValue("mirrors", out mirrors) && mirrors is object[])
            {
                foreach (object item in (object[])mirrors)
                {
                    string mirror = Convert.ToString(item);
                    if (!String.IsNullOrWhiteSpace(mirror)) value.Mirrors.Add(mirror.Trim());
                }
            }
            return value;
        }

        internal IEnumerable<string> DownloadUrls()
        {
            yield return DownloadUrl;
            foreach (string mirror in Mirrors) yield return mirror;
        }

        private static bool IsHex(string value)
        {
            foreach (char character in value)
            {
                bool valid = character >= '0' && character <= '9'
                        || character >= 'a' && character <= 'f';
                if (!valid) return false;
            }
            return true;
        }
    }

    internal sealed class LocalState
    {
        public string ManifestVersion { get; set; }
        public Dictionary<string, string> Hashes { get; set; }
        public Dictionary<string, string> Versions { get; set; }
        public Dictionary<string, List<LocalFileState>> Files { get; set; }

        public LocalState()
        {
            ManifestVersion = "";
            Hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Files = new Dictionary<string, List<LocalFileState>>(StringComparer.OrdinalIgnoreCase);
        }
    }

    internal sealed class LocalFileState
    {
        public string Name { get; set; }
        public long Size { get; set; }

        public LocalFileState() { Name = ""; }
        internal LocalFileState(string name, long size) { Name = name; Size = size; }
    }

    public sealed class SyncProgress
    {
        public string Phase;
        public string Detail;
        public long Completed;
        public long Total;
        public int Percent;
    }

    public sealed class SyncResult
    {
        public string Version;
        public int UpdatedPackages;
        public int InstalledFiles;
        public List<string> SelectedResourcePacks;
    }

    public sealed class ResourcePackOption
    {
        public string Name;
        public long Size;

        public override string ToString()
        {
            return Name + "  (" + FormatSize(Size) + ")";
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024L * 1024) return (bytes / 1024D).ToString("0.0") + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / (1024D * 1024)).ToString("0.0") + " MB";
            return (bytes / (1024D * 1024 * 1024)).ToString("0.00") + " GB";
        }
    }

    public delegate List<string> ResourcePackSelector(
            List<ResourcePackOption> available, List<string> previousSelection, bool firstSelection);
}
