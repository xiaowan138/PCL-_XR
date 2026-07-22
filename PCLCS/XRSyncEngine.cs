using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace PCLCS.XR
{
    public sealed class SyncEngine
    {
        private const int BufferSize = 256 * 1024;
        private const long MaximumArchiveBytes = 4L * 1024 * 1024 * 1024;
        private const long MaximumEntryBytes = 2L * 1024 * 1024 * 1024;
        private const long MaximumExtractedBytes = 8L * 1024 * 1024 * 1024;
        private readonly Action<SyncProgress> report;
        private readonly ResourcePackSelector selectResourcePacks;
        private readonly string cacheRoot;
        private long lastReportTicks;
        private string lastReportPhase = "";
        private int lastReportPercent = -1;

        public SyncEngine(Action<SyncProgress> reportProgress)
            : this(reportProgress, null, Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                    "XR-Starhub-Transit-Updater", "cache"))
        {
        }

        public SyncEngine(Action<SyncProgress> reportProgress, string cacheDirectory)
            : this(reportProgress, null, cacheDirectory)
        {
        }

        public SyncEngine(Action<SyncProgress> reportProgress,
                            ResourcePackSelector resourcePackSelector)
            : this(reportProgress, resourcePackSelector, Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                    "XR-Starhub-Transit-Updater", "cache"))
        {
        }

        public SyncEngine(Action<SyncProgress> reportProgress,
                            ResourcePackSelector resourcePackSelector, string cacheDirectory)
        {
            report = reportProgress ?? delegate { };
            selectResourcePacks = resourcePackSelector;
            cacheRoot = Path.GetFullPath(cacheDirectory);
        }

        public SyncResult Run(UpdaterSettings settings)
        {
            string game = Path.GetFullPath(settings.GameDirectory);
            Directory.CreateDirectory(game);
            Directory.CreateDirectory(cacheRoot);
            Report("正在读取远程清单", settings.SourceUrl, 0, 0);
            PackageManifest manifest = FetchManifest(settings.SourceUrl);
            LocalState state = LoadState(game);
            List<PackageInfo> selected = new List<PackageInfo>();
            selected.Add(manifest.Mods);
            if (settings.IncludeResourcePacks) selected.Add(manifest.ResourcePacks);

            string transaction = Path.Combine(game, ".xr-updater-transaction-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(transaction);
            List<PreparedPackage> prepared = new List<PreparedPackage>();
            int updated = 0;
            bool commitStarted = false;
            bool completedSuccessfully = false;
            try
            {
                foreach (PackageInfo package in selected)
                {
                    string targetDirectory = Path.Combine(game, package.Category);
                    if (IsCurrent(package, targetDirectory, state, settings))
                    {
                        Report(Display(package.Category) + "已是最新", package.Version, 1, 1);
                        List<LocalFileState> currentFiles;
                        state.Files.TryGetValue(package.Category, out currentFiles);
                        prepared.Add(PreparedPackage.Current(package, currentFiles));
                        continue;
                    }
                    string archive = Download(package);
                    string stage = Path.Combine(transaction, package.Category + "-new");
                    List<LocalFileState> files = Extract(package, archive, stage, settings);
                    prepared.Add(new PreparedPackage(package, stage, files, false));
                    updated++;
                }

                commitStarted = true;
                int installed = Commit(game, transaction, prepared, manifest, state);
                completedSuccessfully = true;
                Report("同步完成", manifest.Version, 1, 1);
                return new SyncResult { Version = manifest.Version,
                    UpdatedPackages = updated, InstalledFiles = installed,
                    SelectedResourcePacks = new List<string>(settings.SelectedResourcePacks) };
            }
            finally
            {
                if (!commitStarted || completedSuccessfully) TryDeleteTree(transaction);
                else Report("已保留恢复数据", transaction, 0, 0);
            }
        }

        private PackageManifest FetchManifest(string source)
        {
            List<string> candidates = new List<string>();
            candidates.Add(source);
            if (source.EndsWith("manifest.json", StringComparison.OrdinalIgnoreCase))
                candidates.Add(source.Substring(0, source.Length - "manifest.json".Length) + "manifest.php");
            Exception last = null;
            foreach (string candidate in candidates)
            {
                try
                {
                    HttpWebRequest request = CreateRequest(candidate);
                    request.Timeout = 20000;
                    using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                    using (Stream input = response.GetResponseStream())
                    {
                        if ((int)response.StatusCode < 200 || (int)response.StatusCode >= 300)
                            throw new WebException("HTTP " + (int)response.StatusCode);
                        return PackageManifest.Parse(ReadLimitedText(input, 2 * 1024 * 1024));
                    }
                }
                catch (Exception exception) { last = exception; }
            }
            throw new IOException("无法获取更新清单：" + (last == null ? "未知错误" : last.Message), last);
        }

        private string Download(PackageInfo package)
        {
            if (package.Size > MaximumArchiveBytes) throw new IOException(Display(package.Category) + "压缩包超过 4 GB");
            string directory = Path.Combine(cacheRoot, "packages");
            Directory.CreateDirectory(directory);
            string finalFile = Path.Combine(directory, package.Category + "-" + package.Sha256 + ".zip");
            string partial = finalFile + ".part";
            if (File.Exists(finalFile) && VerifyFile(finalFile, package)) return finalFile;
            TryDeleteFile(finalFile);
            if (File.Exists(partial) && package.Size > 0 && new FileInfo(partial).Length > package.Size)
                TryDeleteFile(partial);
            if (File.Exists(partial) && VerifyFile(partial, package))
            {
                File.Move(partial, finalFile);
                return finalFile;
            }

            Exception last = null;
            foreach (string url in package.DownloadUrls())
            {
                for (int attempt = 1; attempt <= 3; attempt++)
                {
                    try
                    {
                        DownloadAttempt(package, url, partial);
                        if (!VerifyFile(partial, package))
                        {
                            TryDeleteFile(partial);
                            throw new InvalidDataException("SHA-256 或文件大小校验失败");
                        }
                        if (File.Exists(finalFile)) File.Delete(finalFile);
                        File.Move(partial, finalFile);
                        return finalFile;
                    }
                    catch (Exception exception)
                    {
                        last = exception;
                        Report("下载重试", Display(package.Category) + "：" + exception.Message,
                                File.Exists(partial) ? new FileInfo(partial).Length : 0, package.Size);
                        if (attempt < 3) Thread.Sleep(attempt * 700);
                    }
                }
            }
            throw new IOException("下载" + Display(package.Category) + "失败："
                    + (last == null ? "没有可用地址" : last.Message), last);
        }

        private void DownloadAttempt(PackageInfo package, string url, string partial)
        {
            long offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            HttpWebRequest request = CreateRequest(url);
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;
            request.AutomaticDecompression = DecompressionMethods.None;
            request.Headers[HttpRequestHeader.AcceptEncoding] = "identity";
            if (offset > 0) request.AddRange(offset);
            using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
            {
                bool append = response.StatusCode == HttpStatusCode.PartialContent && offset > 0;
                if (response.StatusCode != HttpStatusCode.OK && response.StatusCode != HttpStatusCode.PartialContent)
                    throw new WebException("HTTP " + (int)response.StatusCode);
                if (!append) offset = 0;
                FileMode mode = append ? FileMode.Append : FileMode.Create;
                using (Stream input = response.GetResponseStream())
                using (FileStream output = new FileStream(partial, mode, FileAccess.Write, FileShare.Read,
                        BufferSize, FileOptions.SequentialScan))
                {
                    byte[] buffer = new byte[BufferSize];
                    long completed = offset;
                    int count;
                    while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, count);
                        completed += count;
                        if (completed > MaximumArchiveBytes || package.Size > 0 && completed > package.Size)
                            throw new IOException("下载数据超过清单声明大小");
                        Report("正在下载" + Display(package.Category), Path.GetFileName(new Uri(url).AbsolutePath),
                                completed, package.Size > 0 ? package.Size : completed);
                    }
                    output.Flush(true);
                }
            }
        }

        private List<LocalFileState> Extract(PackageInfo package, string archive, string destination,
                                             UpdaterSettings settings)
        {
            TryDeleteTree(destination);
            Directory.CreateDirectory(destination);
            int files = 0;
            List<LocalFileState> inventory = new List<LocalFileState>();
            long extracted = 0;
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (ZipArchive zip = ZipFile.OpenRead(archive))
            {
                List<ArchiveCandidate> candidates = new List<ArchiveCandidate>();
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    if (String.IsNullOrEmpty(entry.Name)) continue;
                    string extension = Path.GetExtension(entry.Name);
                    bool accepted = package.Category == "mods"
                            ? extension.Equals(".jar", StringComparison.OrdinalIgnoreCase)
                            : extension.Equals(".zip", StringComparison.OrdinalIgnoreCase);
                    if (!accepted) continue;
                    if (entry.Length < 0 || entry.Length > MaximumEntryBytes)
                        throw new InvalidDataException("压缩包条目过大：" + entry.Name);
                    extracted += entry.Length;
                    if (extracted > MaximumExtractedBytes) throw new InvalidDataException("解压后文件总量超过 8 GB");
                    string name = SafeFileName(entry.Name);
                    if (!names.Add(name)) throw new InvalidDataException("压缩包存在重名文件：" + name);
                    candidates.Add(new ArchiveCandidate(entry, name));
                }

                HashSet<string> selectedNames = null;
                if (package.Category == "resourcepacks")
                {
                    List<ResourcePackOption> options = new List<ResourcePackOption>();
                    foreach (ArchiveCandidate candidate in candidates)
                        options.Add(new ResourcePackOption { Name = candidate.Name, Size = candidate.Entry.Length });
                    List<string> previous = settings.SelectedResourcePacks == null
                            ? new List<string>() : new List<string>(settings.SelectedResourcePacks);
                    List<string> chosen;
                    if (selectResourcePacks != null)
                        chosen = selectResourcePacks(options, previous,
                                !settings.ResourcePackSelectionConfigured);
                    else if (settings.ResourcePackSelectionConfigured) chosen = previous;
                    else
                    {
                        chosen = new List<string>();
                        foreach (ResourcePackOption option in options) chosen.Add(option.Name);
                    }
                    selectedNames = new HashSet<string>(chosen ?? new List<string>(),
                            StringComparer.OrdinalIgnoreCase);
                    foreach (string selected in selectedNames)
                        if (!names.Contains(selected)) throw new InvalidDataException("选择了不存在的资源包：" + selected);
                    settings.SelectedResourcePacks = new List<string>(selectedNames);
                    settings.SelectedResourcePacks.Sort(StringComparer.OrdinalIgnoreCase);
                    settings.ResourcePackSelectionConfigured = true;
                    settings.ForceResourcePackSelection = false;
                    Report("资源包选择完成", "已选择 " + selectedNames.Count + " / " + options.Count, 1, 1);
                }

                foreach (ArchiveCandidate candidate in candidates)
                {
                    ZipArchiveEntry entry = candidate.Entry;
                    string name = candidate.Name;
                    if (selectedNames != null && !selectedNames.Contains(name)) continue;
                    string output = Path.Combine(destination, name);
                    using (Stream input = entry.Open())
                    using (FileStream target = new FileStream(output, FileMode.CreateNew, FileAccess.Write,
                            FileShare.None, BufferSize, FileOptions.SequentialScan))
                    {
                        CopyLimited(input, target, entry.Length, name);
                        target.Flush(true);
                    }
                    files++;
                    inventory.Add(new LocalFileState(name, entry.Length));
                    Report("正在解压" + Display(package.Category), name, files, zip.Entries.Count);
                }
            }
            if (files == 0 && package.Category == "mods")
                throw new InvalidDataException(Display(package.Category) + "压缩包中没有可安装文件");
            inventory.Sort(delegate(LocalFileState left, LocalFileState right)
            {
                return StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
            });
            return inventory;
        }

        private int Commit(string game, string transaction, List<PreparedPackage> prepared,
                           PackageManifest manifest, LocalState state)
        {
            Dictionary<string, string> backups = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            List<string> installed = new List<string>();
            int installedFiles = 0;
            try
            {
                foreach (PreparedPackage item in prepared)
                {
                    if (item.IsCurrent) continue;
                    string target = Path.Combine(game, item.Package.Category);
                    string backup = Path.Combine(transaction, item.Package.Category + "-backup");
                    PreserveLocalFiles(item.Package.Category, target, item.StageDirectory, state);
                    if (Directory.Exists(target))
                    {
                        Directory.Move(target, backup);
                        backups[target] = backup;
                    }
                    Directory.Move(item.StageDirectory, target);
                    installed.Add(target);
                    installedFiles += item.Files.Count;
                }
                foreach (PreparedPackage item in prepared)
                {
                    state.Hashes[item.Package.Category] = item.Package.Sha256;
                    state.Versions[item.Package.Category] = item.Package.Version;
                    state.Files[item.Package.Category] = new List<LocalFileState>(item.Files);
                }
                state.ManifestVersion = manifest.Version;
                SaveState(game, state);
                foreach (string backup in backups.Values) TryDeleteTree(backup);
                return installedFiles;
            }
            catch
            {
                foreach (string target in installed) TryDeleteTree(target);
                foreach (KeyValuePair<string, string> backup in backups)
                {
                    if (Directory.Exists(backup.Value) && !Directory.Exists(backup.Key))
                        Directory.Move(backup.Value, backup.Key);
                }
                throw;
            }
        }

        private bool IsCurrent(PackageInfo package, string target, LocalState state,
                               UpdaterSettings settings)
        {
            string hash;
            if (!state.Hashes.TryGetValue(package.Category, out hash)
                    || !String.Equals(hash, package.Sha256, StringComparison.OrdinalIgnoreCase)
                    || !Directory.Exists(target)) return false;
            List<LocalFileState> expected;
            if (!state.Files.TryGetValue(package.Category, out expected) || expected == null)
                return false;
            if (package.Category == "resourcepacks")
            {
                if (settings.ForceResourcePackSelection) return false;
                if (!settings.ResourcePackSelectionConfigured) return false;
                HashSet<string> desired = new HashSet<string>(settings.SelectedResourcePacks
                        ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
                if (desired.Count != expected.Count) return false;
                foreach (LocalFileState file in expected) if (!desired.Contains(file.Name)) return false;
            }
            try
            {
                Dictionary<string, long> sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                foreach (string file in Directory.GetFiles(target, "*", SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileName(file);
                    string managedName = ManagedName(package.Category, name);
                    if (managedName != null) sizes[managedName] = new FileInfo(file).Length;
                }
                foreach (LocalFileState file in expected)
                {
                    long size;
                    if (!sizes.TryGetValue(file.Name, out size) || size != file.Size) return false;
                }
                return true;
            }
            catch { return false; }
        }

        private static void PreserveLocalFiles(string category, string currentDirectory,
                                               string stagedDirectory, LocalState state)
        {
            if (!Directory.Exists(currentDirectory) || !Directory.Exists(stagedDirectory)) return;
            List<LocalFileState> managed;
            if (!state.Files.TryGetValue(category, out managed) || managed == null)
                managed = new List<LocalFileState>();
            HashSet<string> managedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (LocalFileState file in managed) managedNames.Add(file.Name);

            HashSet<string> disabledKeys = category == "mods"
                    ? CaptureDisabledModKeys(currentDirectory) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string localFile in Directory.GetFiles(currentDirectory, "*", SearchOption.TopDirectoryOnly))
            {
                string fileName = Path.GetFileName(localFile);
                string normalized = ManagedName(category, fileName);
                if (normalized == null || managedNames.Contains(normalized)) continue;
                string destination = Path.Combine(stagedDirectory, fileName);
                if (!File.Exists(destination)) File.Copy(localFile, destination, false);
            }

            if (category != "mods" || disabledKeys.Count == 0) return;
            foreach (string stagedFile in Directory.GetFiles(stagedDirectory, "*.jar", SearchOption.TopDirectoryOnly))
            {
                bool disabled = disabledKeys.Contains("file:" + Path.GetFileName(stagedFile));
                if (!disabled)
                    foreach (string modId in ReadFabricModIds(stagedFile))
                        if (disabledKeys.Contains("id:" + modId)) { disabled = true; break; }
                if (disabled) File.Move(stagedFile, stagedFile + ".disabled");
            }
        }

        private static HashSet<string> CaptureDisabledModKeys(string directory)
        {
            HashSet<string> keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.GetFiles(directory, "*", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileName(file);
                if (!name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                        && !name.EndsWith(".old", StringComparison.OrdinalIgnoreCase)) continue;
                string enabledName = name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                        ? name.Substring(0, name.Length - ".disabled".Length)
                        : name.Substring(0, name.Length - ".old".Length);
                if (!enabledName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue;
                keys.Add("file:" + enabledName);
                foreach (string modId in ReadFabricModIds(file)) keys.Add("id:" + modId);
            }
            return keys;
        }

        private static IEnumerable<string> ReadFabricModIds(string jarFile)
        {
            List<string> result = new List<string>();
            try
            {
                using (ZipArchive archive = ZipFile.OpenRead(jarFile))
                {
                    ZipArchiveEntry metadata = archive.GetEntry("fabric.mod.json");
                    if (metadata == null) return result;
                    using (StreamReader reader = new StreamReader(metadata.Open(), Encoding.UTF8, true, 4096, false))
                    {
                        object root = new JavaScriptSerializer().DeserializeObject(reader.ReadToEnd());
                        Dictionary<string, object> map = root as Dictionary<string, object>;
                        object id;
                        if (map != null && map.TryGetValue("id", out id) && id != null
                                && !String.IsNullOrWhiteSpace(Convert.ToString(id)))
                            result.Add(Convert.ToString(id).Trim());
                    }
                }
            }
            catch { }
            return result;
        }

        private static string ManagedName(string category, string fileName)
        {
            if (category == "mods")
            {
                string name = fileName;
                if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                    name = name.Substring(0, name.Length - ".disabled".Length);
                else if (name.EndsWith(".old", StringComparison.OrdinalIgnoreCase))
                    name = name.Substring(0, name.Length - ".old".Length);
                return name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ? name : null;
            }
            return fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? fileName : null;
        }

        private static HttpWebRequest CreateRequest(string url)
        {
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.AllowAutoRedirect = true;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            request.UserAgent = "XR-Starhub-Transit-Updater/1.0";
            request.Accept = "application/json, application/zip, */*";
            request.KeepAlive = true;
            return request;
        }

        private static string ReadLimitedText(Stream input, int limit)
        {
            using (MemoryStream buffer = new MemoryStream())
            {
                byte[] bytes = new byte[8192];
                int total = 0;
                int count;
                while ((count = input.Read(bytes, 0, bytes.Length)) > 0)
                {
                    total += count;
                    if (total > limit) throw new InvalidDataException("远程清单超过大小限制");
                    buffer.Write(bytes, 0, count);
                }
                return Encoding.UTF8.GetString(buffer.ToArray());
            }
        }

        private static void CopyLimited(Stream input, Stream output, long expected, string name)
        {
            byte[] buffer = new byte[BufferSize];
            long total = 0;
            int count;
            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += count;
                if (total > MaximumEntryBytes) throw new InvalidDataException("文件过大：" + name);
                output.Write(buffer, 0, count);
            }
            if (expected >= 0 && total != expected) throw new InvalidDataException("文件解压不完整：" + name);
        }

        private static bool VerifyFile(string file, PackageInfo package)
        {
            try
            {
                if (!File.Exists(file)) return false;
                if (package.Size > 0 && new FileInfo(file).Length != package.Size) return false;
                using (SHA256 digest = SHA256.Create())
                using (FileStream input = File.OpenRead(file))
                {
                    string actual = BitConverter.ToString(digest.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
                    return actual == package.Sha256;
                }
            }
            catch { return false; }
        }

        private static string SafeFileName(string entry)
        {
            string normalized = entry.Replace('\\', '/');
            if (normalized.StartsWith("/") || normalized.Contains("../") || normalized.Contains(":"))
                throw new InvalidDataException("压缩包路径不安全：" + entry);
            string name = Path.GetFileName(normalized);
            if (String.IsNullOrWhiteSpace(name) || name == "." || name == "..")
                throw new InvalidDataException("压缩包文件名无效：" + entry);
            foreach (char invalid in Path.GetInvalidFileNameChars())
                if (name.IndexOf(invalid) >= 0) throw new InvalidDataException("压缩包文件名无效：" + entry);
            return name;
        }

        private static LocalState LoadState(string game)
        {
            string file = Path.Combine(game, ".xr-updater-state.json");
            if (!File.Exists(file)) return new LocalState();
            try
            {
                LocalState value = new JavaScriptSerializer().Deserialize<LocalState>(
                        File.ReadAllText(file, Encoding.UTF8));
                if (value == null) return new LocalState();
                if (value.Hashes == null) value.Hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (value.Versions == null) value.Versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (value.Files == null) value.Files = new Dictionary<string, List<LocalFileState>>(StringComparer.OrdinalIgnoreCase);
                return value;
            }
            catch { return new LocalState(); }
        }

        private static void SaveState(string game, LocalState state)
        {
            string file = Path.Combine(game, ".xr-updater-state.json");
            string temporary = file + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(state), new UTF8Encoding(false));
            if (File.Exists(file))
            {
                string backup = file + ".bak";
                try { File.Replace(temporary, file, backup, true); }
                finally { TryDeleteFile(backup); }
            }
            else File.Move(temporary, file);
        }

        private void Report(string phase, string detail, long completed, long total)
        {
            int percent = total > 0 ? (int)Math.Max(0, Math.Min(100, completed * 100 / total)) : 0;
            long now = DateTime.UtcNow.Ticks;
            if (completed < total && phase == lastReportPhase && percent == lastReportPercent
                    && now - lastReportTicks < TimeSpan.FromMilliseconds(100).Ticks) return;
            lastReportTicks = now;
            lastReportPhase = phase;
            lastReportPercent = percent;
            report(new SyncProgress { Phase = phase, Detail = detail,
                Completed = completed, Total = total, Percent = percent });
        }

        private static string Display(string category)
        {
            return category == "mods" ? "模组" : "资源包";
        }

        private static void TryDeleteFile(string file)
        {
            try { if (File.Exists(file)) File.Delete(file); } catch { }
        }

        private static void TryDeleteTree(string directory)
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory, true); } catch { }
        }

        private sealed class PreparedPackage
        {
            internal readonly PackageInfo Package;
            internal readonly string StageDirectory;
            internal readonly List<LocalFileState> Files;
            internal readonly bool IsCurrent;

            internal PreparedPackage(PackageInfo package, string stage, List<LocalFileState> files, bool current)
            {
                Package = package; StageDirectory = stage;
                Files = files ?? new List<LocalFileState>(); IsCurrent = current;
            }

            internal static PreparedPackage Current(PackageInfo package, List<LocalFileState> files)
            {
                return new PreparedPackage(package, "", files, true);
            }
        }

        private sealed class ArchiveCandidate
        {
            internal readonly ZipArchiveEntry Entry;
            internal readonly string Name;
            internal ArchiveCandidate(ZipArchiveEntry entry, string name)
            {
                Entry = entry; Name = name;
            }
        }
    }
}
