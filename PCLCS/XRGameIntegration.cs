using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Web.Script.Serialization;
using Newtonsoft.Json.Linq;

namespace PCLCS.XR
{
    public sealed class XrServerStatus
    {
        public bool Online { get; set; }
        public int OnlinePlayers { get; set; }
        public int MaxPlayers { get; set; }
        public int LatencyMs { get; set; }
        public double? Tps { get; set; }
        public string Version { get; set; } = "";
        public string Error { get; set; } = "";
    }

    public static class XrServerStatusClient
    {
        public static XrServerStatus Query(string address, string fallbackHost, int fallbackPort,
                                           int timeoutMilliseconds = 5000)
        {
            try
            {
                Endpoint endpoint = ResolveMinecraftEndpoint(address, fallbackHost, fallbackPort);
                using (TcpClient client = new TcpClient())
                {
                    IAsyncResult connect = client.BeginConnect(endpoint.Host, endpoint.Port, null, null);
                    if (!connect.AsyncWaitHandle.WaitOne(timeoutMilliseconds))
                        throw new TimeoutException("连接服务器超时");
                    client.EndConnect(connect);
                    client.ReceiveTimeout = timeoutMilliseconds;
                    client.SendTimeout = timeoutMilliseconds;
                    using (NetworkStream stream = client.GetStream())
                    {
                        SendHandshake(stream, address, endpoint.Port);
                        SendPacket(stream, new byte[] { 0 });
                        int responseLength = ReadVarInt(stream);
                        if (responseLength <= 0 || responseLength > 1024 * 1024)
                            throw new InvalidDataException("服务器状态响应长度异常");
                        if (ReadVarInt(stream) != 0) throw new InvalidDataException("服务器状态响应类型异常");
                        int jsonLength = ReadVarInt(stream);
                        if (jsonLength <= 0 || jsonLength > responseLength)
                            throw new InvalidDataException("服务器状态 JSON 长度异常");
                        string json = Encoding.UTF8.GetString(ReadExact(stream, jsonLength));

                        long token = DateTime.UtcNow.Ticks;
                        byte[] pingPayload = new byte[9];
                        pingPayload[0] = 1;
                        WriteInt64BigEndian(pingPayload, 1, token);
                        Stopwatch latency = Stopwatch.StartNew();
                        SendPacket(stream, pingPayload);
                        int pongLength = ReadVarInt(stream);
                        if (pongLength < 9 || ReadVarInt(stream) != 1)
                            throw new InvalidDataException("服务器延迟响应异常");
                        ReadExact(stream, 8);
                        latency.Stop();

                        JObject root = JObject.Parse(json);
                        return new XrServerStatus
                        {
                            Online = true,
                            OnlinePlayers = root.SelectToken("players.online")?.Value<int>() ?? 0,
                            MaxPlayers = root.SelectToken("players.max")?.Value<int>() ?? 0,
                            LatencyMs = Math.Max(0, (int)latency.ElapsedMilliseconds),
                            Version = root.SelectToken("version.name")?.Value<string>() ?? "",
                            Tps = ReadOptionalTps(root)
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                return new XrServerStatus { Online = false, Error = ex.Message };
            }
        }

        private static double? ReadOptionalTps(JObject root)
        {
            JToken token = root["tps"] ?? root.SelectToken("performance.tps");
            if (token == null) return null;
            double value;
            if (Double.TryParse(token.Type == JTokenType.Array ? token.First?.ToString() : token.ToString(),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out value)) return value;
            return null;
        }

        private static Endpoint ResolveMinecraftEndpoint(string address, string fallbackHost, int fallbackPort)
        {
            string query = "_minecraft._tcp." + address.TrimEnd('.');
            foreach (string endpoint in new[]
            {
                "https://dns.alidns.com/resolve?name=" + Uri.EscapeDataString(query) + "&type=SRV",
                "https://cloudflare-dns.com/dns-query?name=" + Uri.EscapeDataString(query) + "&type=SRV"
            })
            {
                try
                {
                    HttpWebRequest request = (HttpWebRequest)WebRequest.Create(endpoint);
                    request.Timeout = 2500;
                    request.ReadWriteTimeout = 2500;
                    request.Accept = "application/dns-json";
                    request.UserAgent = "PCL2-XT-Bay-Transit/1.0";
                    using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                    using (StreamReader reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    {
                        Dictionary<string, object> root = new JavaScriptSerializer().DeserializeObject(reader.ReadToEnd())
                                as Dictionary<string, object>;
                        object answers;
                        if (root == null || !root.TryGetValue("Answer", out answers) || !(answers is object[])) continue;
                        Endpoint best = null;
                        int bestPriority = Int32.MaxValue;
                        foreach (object answer in (object[])answers)
                        {
                            Dictionary<string, object> row = answer as Dictionary<string, object>;
                            object dataValue;
                            if (row == null || !row.TryGetValue("data", out dataValue)) continue;
                            string[] parts = Convert.ToString(dataValue).Trim().Trim('"').Split(
                                    new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                            int priority, port;
                            if (parts.Length < 4 || !Int32.TryParse(parts[0], out priority)
                                    || !Int32.TryParse(parts[2], out port)) continue;
                            if (priority < bestPriority)
                            {
                                bestPriority = priority;
                                best = new Endpoint(parts[3].TrimEnd('.'), port);
                            }
                        }
                        if (best != null) return best;
                    }
                }
                catch { }
            }
            return new Endpoint(fallbackHost, fallbackPort);
        }

        private static void SendHandshake(Stream stream, string address, int port)
        {
            using (MemoryStream payload = new MemoryStream())
            {
                WriteVarInt(payload, 0);
                WriteVarInt(payload, 763); // Minecraft 1.20.1
                WriteString(payload, address);
                payload.WriteByte((byte)((port >> 8) & 0xff));
                payload.WriteByte((byte)(port & 0xff));
                WriteVarInt(payload, 1);
                SendPacket(stream, payload.ToArray());
            }
        }

        private static void SendPacket(Stream stream, byte[] payload)
        {
            WriteVarInt(stream, payload.Length);
            stream.Write(payload, 0, payload.Length);
            stream.Flush();
        }

        private static void WriteString(Stream stream, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            WriteVarInt(stream, bytes.Length);
            stream.Write(bytes, 0, bytes.Length);
        }

        private static void WriteVarInt(Stream stream, int value)
        {
            uint current = unchecked((uint)value);
            do
            {
                byte part = (byte)(current & 0x7f);
                current >>= 7;
                if (current != 0) part |= 0x80;
                stream.WriteByte(part);
            } while (current != 0);
        }

        private static int ReadVarInt(Stream stream)
        {
            int result = 0;
            for (int index = 0; index < 5; index++)
            {
                int value = stream.ReadByte();
                if (value < 0) throw new EndOfStreamException();
                result |= (value & 0x7f) << (7 * index);
                if ((value & 0x80) == 0) return result;
            }
            throw new InvalidDataException("VarInt 过长");
        }

        private static byte[] ReadExact(Stream stream, int length)
        {
            byte[] result = new byte[length];
            int offset = 0;
            while (offset < length)
            {
                int read = stream.Read(result, offset, length - offset);
                if (read <= 0) throw new EndOfStreamException();
                offset += read;
            }
            return result;
        }

        private static void WriteInt64BigEndian(byte[] buffer, int offset, long value)
        {
            for (int index = 7; index >= 0; index--)
            {
                buffer[offset + index] = (byte)(value & 0xff);
                value >>= 8;
            }
        }

        private sealed class Endpoint
        {
            internal readonly string Host;
            internal readonly int Port;
            internal Endpoint(string host, int port) { Host = host; Port = port; }
        }
    }

    public static class XrMinecraftServerList
    {
        public static bool EnsureServer(string gameDirectory, string name, string address)
        {
            Directory.CreateDirectory(gameDirectory);
            string file = Path.Combine(gameDirectory, "servers.dat");
            bool compressed = true;
            byte[] raw;
            if (File.Exists(file))
            {
                byte[] stored = File.ReadAllBytes(file);
                compressed = stored.Length >= 2 && stored[0] == 0x1f && stored[1] == 0x8b;
                try
                {
                    raw = compressed ? Decompress(stored) : stored;
                    NbtServersList list = NbtServersList.Find(raw, address);
                    if (list.ContainsAddress) return false;
                    raw = list.Append(CreateServerCompound(name, address));
                }
                catch (Exception)
                {
                    string invalidBackup = file + ".xr-invalid-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                    File.Copy(file, invalidBackup, false);
                    compressed = true;
                    raw = CreateServersDocument(name, address);
                }
            }
            else
            {
                raw = CreateServersDocument(name, address);
            }

            byte[] output = compressed ? Compress(raw) : raw;
            string temporary = file + ".xr-tmp";
            File.WriteAllBytes(temporary, output);
            if (File.Exists(file))
            {
                string backup = file + ".xr-backup";
                try { File.Replace(temporary, file, backup, true); }
                finally { try { if (File.Exists(backup)) File.Delete(backup); } catch { } }
            }
            else File.Move(temporary, file);
            return true;
        }

        private static byte[] CreateServersDocument(string name, string address)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                stream.WriteByte(10);
                WriteNbtString(stream, "");
                stream.WriteByte(9);
                WriteNbtString(stream, "servers");
                stream.WriteByte(10);
                WriteInt32(stream, 1);
                byte[] server = CreateServerCompound(name, address);
                stream.Write(server, 0, server.Length);
                stream.WriteByte(0);
                return stream.ToArray();
            }
        }

        private static byte[] CreateServerCompound(string name, string address)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                WriteNamedString(stream, "name", name);
                WriteNamedString(stream, "ip", address);
                WriteNamedByte(stream, "hidden", 0);
                WriteNamedByte(stream, "acceptTextures", 1);
                stream.WriteByte(0);
                return stream.ToArray();
            }
        }

        private static void WriteNamedString(Stream stream, string name, string value)
        {
            stream.WriteByte(8);
            WriteNbtString(stream, name);
            WriteNbtString(stream, value);
        }

        private static void WriteNamedByte(Stream stream, string name, byte value)
        {
            stream.WriteByte(1);
            WriteNbtString(stream, name);
            stream.WriteByte(value);
        }

        private static void WriteNbtString(Stream stream, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            if (bytes.Length > UInt16.MaxValue) throw new InvalidDataException("NBT 字符串过长");
            stream.WriteByte((byte)(bytes.Length >> 8));
            stream.WriteByte((byte)bytes.Length);
            stream.Write(bytes, 0, bytes.Length);
        }

        private static void WriteInt32(Stream stream, int value)
        {
            stream.WriteByte((byte)(value >> 24));
            stream.WriteByte((byte)(value >> 16));
            stream.WriteByte((byte)(value >> 8));
            stream.WriteByte((byte)value);
        }

        private static byte[] Decompress(byte[] input)
        {
            using (MemoryStream source = new MemoryStream(input))
            using (GZipStream gzip = new GZipStream(source, CompressionMode.Decompress))
            using (MemoryStream target = new MemoryStream())
            {
                gzip.CopyTo(target);
                return target.ToArray();
            }
        }

        private static byte[] Compress(byte[] input)
        {
            using (MemoryStream target = new MemoryStream())
            {
                using (GZipStream gzip = new GZipStream(target, CompressionMode.Compress, true))
                    gzip.Write(input, 0, input.Length);
                return target.ToArray();
            }
        }

        private sealed class NbtServersList
        {
            private readonly byte[] data;
            private readonly int countOffset;
            private readonly int endOffset;
            private readonly int count;
            internal readonly bool ContainsAddress;

            private NbtServersList(byte[] value, int countPosition, int endPosition,
                                   int itemCount, bool containsAddress)
            {
                data = value; countOffset = countPosition; endOffset = endPosition;
                count = itemCount; ContainsAddress = containsAddress;
            }

            internal static NbtServersList Find(byte[] data, string targetAddress)
            {
                NbtCursor cursor = new NbtCursor(data);
                if (cursor.ReadByte() != 10) throw new InvalidDataException("servers.dat 根标签无效");
                cursor.ReadString();
                while (true)
                {
                    byte type = cursor.ReadByte();
                    if (type == 0) break;
                    string name = cursor.ReadString();
                    if (type == 9 && name == "servers")
                    {
                        byte elementType = cursor.ReadByte();
                        if (elementType != 10) throw new InvalidDataException("servers.dat 列表类型无效");
                        int countOffset = cursor.Position;
                        int count = cursor.ReadInt32();
                        bool found = false;
                        for (int index = 0; index < count; index++)
                        {
                            string ip = cursor.ReadCompoundIp();
                            if (String.Equals(ip, targetAddress, StringComparison.OrdinalIgnoreCase)
                                    || ip.StartsWith(targetAddress + ":", StringComparison.OrdinalIgnoreCase)) found = true;
                        }
                        return new NbtServersList(data, countOffset, cursor.Position, count, found);
                    }
                    cursor.SkipPayload(type);
                }
                throw new InvalidDataException("servers.dat 缺少服务器列表");
            }

            internal byte[] Append(byte[] compound)
            {
                byte[] result = new byte[data.Length + compound.Length];
                Buffer.BlockCopy(data, 0, result, 0, endOffset);
                Buffer.BlockCopy(compound, 0, result, endOffset, compound.Length);
                Buffer.BlockCopy(data, endOffset, result, endOffset + compound.Length, data.Length - endOffset);
                int value = count + 1;
                result[countOffset] = (byte)(value >> 24);
                result[countOffset + 1] = (byte)(value >> 16);
                result[countOffset + 2] = (byte)(value >> 8);
                result[countOffset + 3] = (byte)value;
                return result;
            }
        }

        private sealed class NbtCursor
        {
            private readonly byte[] data;
            internal int Position { get; private set; }
            internal NbtCursor(byte[] value) { data = value; }

            internal byte ReadByte()
            {
                Require(1);
                return data[Position++];
            }

            internal int ReadInt32()
            {
                Require(4);
                int value = data[Position] << 24 | data[Position + 1] << 16
                        | data[Position + 2] << 8 | data[Position + 3];
                Position += 4;
                return value;
            }

            internal string ReadString()
            {
                Require(2);
                int length = data[Position] << 8 | data[Position + 1];
                Position += 2;
                Require(length);
                string value = Encoding.UTF8.GetString(data, Position, length);
                Position += length;
                return value;
            }

            internal string ReadCompoundIp()
            {
                string result = "";
                while (true)
                {
                    byte type = ReadByte();
                    if (type == 0) return result;
                    string name = ReadString();
                    if (type == 8 && name == "ip") result = ReadString();
                    else SkipPayload(type);
                }
            }

            internal void SkipPayload(byte type)
            {
                switch (type)
                {
                    case 1: Skip(1); break;
                    case 2: Skip(2); break;
                    case 3: case 5: Skip(4); break;
                    case 4: case 6: Skip(8); break;
                    case 7: Skip(CheckedLength(ReadInt32(), 1)); break;
                    case 8: ReadString(); break;
                    case 9:
                        byte childType = ReadByte();
                        int count = ReadInt32();
                        if (count < 0 || count > 1000000) throw new InvalidDataException("NBT 列表长度无效");
                        for (int index = 0; index < count; index++) SkipPayload(childType);
                        break;
                    case 10:
                        while (true)
                        {
                            byte child = ReadByte();
                            if (child == 0) break;
                            ReadString();
                            SkipPayload(child);
                        }
                        break;
                    case 11: Skip(CheckedLength(ReadInt32(), 4)); break;
                    case 12: Skip(CheckedLength(ReadInt32(), 8)); break;
                    default: throw new InvalidDataException("不支持的 NBT 标签：" + type);
                }
            }

            private static int CheckedLength(int count, int size)
            {
                if (count < 0 || count > Int32.MaxValue / size) throw new InvalidDataException("NBT 数组长度无效");
                return count * size;
            }

            private void Skip(int count) { Require(count); Position += count; }
            private void Require(int count)
            {
                if (count < 0 || Position > data.Length - count) throw new EndOfStreamException("NBT 数据不完整");
            }
        }
    }

    public static class XrGameOptions
    {
        public static IReadOnlyList<string> EnableResourcePacks(string gameDirectory, IEnumerable<string> selectedPacks,
                                                                 string optionsFile = null)
        {
            Directory.CreateDirectory(gameDirectory);
            string packDirectory = Path.Combine(gameDirectory, "resourcepacks");
            Directory.CreateDirectory(packDirectory);
            List<string> installed = new List<string>();
            foreach (string file in Directory.GetFiles(packDirectory, "*.zip", SearchOption.TopDirectoryOnly))
                installed.Add(Path.GetFileName(file));
            installed.Sort(StringComparer.OrdinalIgnoreCase);
            HashSet<string> selected = new HashSet<string>(selectedPacks ?? installed, StringComparer.OrdinalIgnoreCase);

            if (String.IsNullOrWhiteSpace(optionsFile)) optionsFile = Path.Combine(gameDirectory, "options.txt");
            string optionsDirectory = Path.GetDirectoryName(optionsFile);
            if (!String.IsNullOrEmpty(optionsDirectory)) Directory.CreateDirectory(optionsDirectory);
            List<string> lines = File.Exists(optionsFile)
                    ? new List<string>(File.ReadAllLines(optionsFile, Encoding.UTF8))
                    : new List<string>();
            List<string> enabled = ReadJsonList(lines, "resourcePacks");
            List<string> incompatible = ReadJsonList(lines, "incompatibleResourcePacks");
            RemoveMissingFilePacks(enabled, packDirectory);
            RemoveMissingFilePacks(incompatible, packDirectory);
            AddUnique(enabled, "vanilla");
            foreach (string pack in installed)
            {
                if (!selected.Contains(pack)) continue;
                string entry = "file/" + pack.Replace('\\', '/');
                AddUnique(enabled, entry);
                AddUnique(incompatible, entry);
            }
            SetOption(lines, "resourcePacks", JArray.FromObject(enabled).ToString(Newtonsoft.Json.Formatting.None));
            SetOption(lines, "incompatibleResourcePacks", JArray.FromObject(incompatible).ToString(Newtonsoft.Json.Formatting.None));
            WriteAtomic(optionsFile, String.Join(Environment.NewLine, lines) + Environment.NewLine);
            return installed.Where(selected.Contains).ToList();
        }

        private static List<string> ReadJsonList(List<string> lines, string key)
        {
            string prefix = key + ":";
            foreach (string line in lines)
            {
                if (!line.StartsWith(prefix, StringComparison.Ordinal)) continue;
                try { return JArray.Parse(line.Substring(prefix.Length)).Values<string>().OfType<string>().ToList(); }
                catch { return new List<string>(); }
            }
            return new List<string>();
        }

        private static void RemoveMissingFilePacks(List<string> values, string packDirectory)
        {
            values.RemoveAll(value => value.StartsWith("file/", StringComparison.OrdinalIgnoreCase)
                    && !File.Exists(Path.Combine(packDirectory, value.Substring(5).Replace('/', Path.DirectorySeparatorChar))));
        }

        private static void AddUnique(List<string> values, string value)
        {
            if (!values.Any(item => String.Equals(item, value, StringComparison.OrdinalIgnoreCase))) values.Add(value);
        }

        private static void SetOption(List<string> lines, string key, string value)
        {
            string prefix = key + ":";
            for (int index = lines.Count - 1; index >= 0; index--)
            {
                if (!lines[index].StartsWith(prefix, StringComparison.Ordinal)) continue;
                lines[index] = prefix + value;
                for (int duplicate = index - 1; duplicate >= 0; duplicate--)
                    if (lines[duplicate].StartsWith(prefix, StringComparison.Ordinal)) lines.RemoveAt(duplicate);
                return;
            }
            lines.Add(prefix + value);
        }

        private static void WriteAtomic(string file, string content)
        {
            string temporary = file + ".xr-tmp";
            File.WriteAllText(temporary, content, new UTF8Encoding(false));
            if (File.Exists(file))
            {
                string backup = file + ".xr-backup";
                try { File.Replace(temporary, file, backup, true); }
                finally { try { if (File.Exists(backup)) File.Delete(backup); } catch { } }
            }
            else File.Move(temporary, file);
        }
    }
}
