using System.Security.Cryptography;
using System.Text;
using CustomAlbums.Core;
using Microsoft.Win32.SafeHandles;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace CustomAlbums.Android;

internal static class MinkyuLibraryBridge
{
    internal const string Authority = "app.minkyu.manager.library";
    internal const string CatalogUri = "content://" + Authority + "/catalog";
    internal const string ExpansionUri = "content://" + Authority + "/expansion";
    internal const int MaxCatalogBytes = 1024 * 1024;
    internal const int MaxAlbums = 256;
    internal const long MaxExpansionBytes = 4L * 1024 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private sealed class ChartReceipt
    {
        public long Length { get; set; }
        public long Mtime { get; set; }
        public string EdgeHash { get; set; } = "";
    }

    private static string InternalReceiptPath;

    private static int GetVersionCode(AndroidJavaObject activity)
    {
        // Fast path: reuse the verified OBB filename already checked by FirstRunBootstrap in this process.
        if (AppContext.GetData(Minkyu.Shared.LaunchFileVerification.ReceiptKey) is object[] receipt
            && receipt.Length >= 1 && receipt[0] is string obbPath)
        {
            var fileName = Path.GetFileName(obbPath);
            if (fileName.StartsWith("main.", StringComparison.Ordinal) && fileName.EndsWith(".com.prpr.musedash.obb", StringComparison.Ordinal))
            {
                var codeText = fileName.Substring(5, fileName.Length - 5 - ".com.prpr.musedash.obb".Length);
                if (int.TryParse(codeText, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
                    return parsed;
            }
        }
        try
        {
            using var objects = new JavaScope();
            var pm = objects.Own(activity.Call<AndroidJavaObject>("getPackageManager"));
            var pkgName = activity.Call<string>("getPackageName");
            var flags = new Il2CppSystem.Int32 { m_value = 0 }.BoxIl2CppObject();
            var info = objects.Own(pm.Call<AndroidJavaObject>("getPackageInfo", (Il2CppSystem.String)pkgName, flags));
            var fieldId = AndroidJNI.GetFieldID(info.GetRawClass(), "versionCode", "I");
            if (fieldId != IntPtr.Zero)
            {
                var code = AndroidJNI.GetIntField(info.GetRawObject(), fieldId);
                if (code > 0) return code;
            }
        }
        catch { }
        return 637;
    }

    private static string ResolveReceiptPath(AndroidJavaObject activity, string fallbackRoot)
    {
        try
        {
            if (activity != null)
            {
                using var scope = new JavaScope();
                var filesDir = scope.Own(activity.Call<AndroidJavaObject>("getFilesDir"));
                var dir = filesDir?.Call<string>("getAbsolutePath");
                if (!string.IsNullOrEmpty(dir))
                    return Path.Combine(dir, "minkyu-chart-receipts.json");
            }
        }
        catch { }
        return Path.Combine(fallbackRoot, "verified-receipts.json");
    }

    internal sealed record Catalog(string Session, IReadOnlyList<Entry> Albums);
    internal sealed record Entry(string Id, string Name, string Uri);
    internal static IReadOnlyList<string> Load(string customAlbumsRoot) => Load(customAlbumsRoot, out _);

    internal static IReadOnlyList<string> Load(string customAlbumsRoot, out Dictionary<string, string> verifiedIds)
    {
        verifiedIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var root = Path.Combine(customAlbumsRoot, "MinkyuLibrary");
        try
        {
            using var objects = new JavaScope();
            var player = objects.Own(new AndroidJavaClass("com.unity3d.player.UnityPlayer"));
            var activity = objects.Own(player.GetStatic<AndroidJavaObject>("currentActivity"));
            if (activity == null)
                throw new InvalidOperationException("Unity activity is unavailable.");
            InternalReceiptPath = ResolveReceiptPath(activity, root);
            var intent = objects.Own(activity.Call<AndroidJavaObject>("getIntent"));
            if (intent == null)
                return ReadPersistedPaths(root, verifiedIds);
            var diagFlag = intent.Call<string>("getStringExtra", (Il2CppSystem.String)"minkyu.diag_log");
            Mod.DiagnosticLogging = string.Equals(diagFlag, "1", StringComparison.Ordinal);
            if (Mod.DiagnosticLogging)
                Mod.Log.Msg("MK_DIAGNOSTIC_LOGGING_ENABLED source=manager");
            var expansion = intent.Call<string>("getStringExtra", (Il2CppSystem.String)"minkyu.expansion");
            var catalog = intent.Call<string>("getStringExtra", (Il2CppSystem.String)"minkyu.catalog");
            if (string.IsNullOrEmpty(expansion) && string.IsNullOrEmpty(catalog))
                return ReadPersistedPaths(root, verifiedIds);
            var resolver = objects.Own(activity.Call<AndroidJavaObject>("getContentResolver"));
            if (resolver == null)
                throw new InvalidOperationException("Android content resolver is unavailable.");
            if (!string.IsNullOrEmpty(expansion))
            {
                try
                {
                    if (!string.Equals(expansion, ExpansionUri, StringComparison.Ordinal))
                        throw new InvalidDataException("Unsupported expansion content URI.");
                    var sha = intent.Call<string>("getStringExtra", (Il2CppSystem.String)"minkyu.expansion.sha256");
                    var obbDir = objects.Own(activity.Call<AndroidJavaObject>("getObbDir"));
                    if (obbDir == null)
                        throw new IOException("Android expansion directory is unavailable.");
                    var directory = obbDir.Call<string>("getAbsolutePath");
                    ImportExpansion(directory, sha, () => OpenUri(resolver, ExpansionUri), GetVersionCode(activity));
                }
                catch (Exception ex)
                {
                    Mod.Log.Error("CA_MINKYU_EXPANSION_FAILED " + ex.Message);
                }
            }

            if (!string.IsNullOrEmpty(catalog))
            {
                if (!string.Equals(catalog, CatalogUri, StringComparison.Ordinal))
                    throw new InvalidDataException("Unsupported manager catalog content URI.");
                var session = intent.Call<string>("getStringExtra", (Il2CppSystem.String)"minkyu.session");
                using var stream = OpenUri(resolver, CatalogUri);
                return Synchronize(root, stream, session, uri => OpenUri(resolver, uri), verifiedIds);
            }
        }
        catch (Exception ex)
        {
            Mod.Log.Error("CA_MINKYU_SYNC_FAILED preserving previous library: " + ex.Message);
        }

        return ReadPersistedPaths(root, verifiedIds);
    }

    internal static IReadOnlyList<string> Synchronize(string root, Stream catalogStream, string expectedSession, Func<string, Stream> openChart, Dictionary<string, string> verifiedIds = null)
    {
        ValidateSession(expectedSession);
        root = Path.GetFullPath(root);
        var receiptPath = InternalReceiptPath ?? Path.Combine(root, "verified-receipts.json");
        var receipts = ReadReceipts(receiptPath);
        var receiptsDirty = false;
        var catalog = ReadCatalog(catalogStream);
        if (!string.Equals(catalog.Session, expectedSession, StringComparison.Ordinal))
            throw new InvalidDataException("Manager catalog session does not match launch session.");
        var options = new MdmReadOptions { KeepRawChartBytes = false };
        var library = new AlbumLibrary(Path.Combine(root, "Library"), options);
        var committed = new HashSet<string>(ReadPersistedPaths(root), StringComparer.Ordinal);
        Mod.Log.Msg("CA_MINKYU_SYNC_BEGIN albums=" + catalog.Albums.Count);
        var paths = new List<string>(catalog.Albums.Count);
        var reusedCount = 0;
        foreach (var entry in catalog.Albums)
        {
            var cached = Path.Combine(library.RootDirectory, entry.Id + ".mdm");
            if (committed.Contains(cached))
            {
                if (MatchesReceipt(cached, entry.Id, options.MaxArchiveBytes, receipts))
                {
                    paths.Add(cached);
                    if (verifiedIds != null) verifiedIds[cached] = entry.Id;
                    reusedCount++;
                    continue;
                }
                if (MatchesCachedChart(cached, entry.Id, options.MaxArchiveBytes))
                {
                    paths.Add(cached);
                    if (verifiedIds != null) verifiedIds[cached] = entry.Id;
                    if (TryBuildReceipt(cached, out var built))
                    {
                        receipts[entry.Id] = built;
                        receiptsDirty = true;
                    }
                    continue;
                }
            }
            using var source = openChart(entry.Uri);
            var importedPath = library.Import(source, archive =>
            {
                if (!string.Equals(archive.Id, entry.Id, StringComparison.Ordinal))
                    throw new InvalidDataException("Manager chart bytes do not match the declared SHA-256.");
            });
            paths.Add(importedPath);
            if (verifiedIds != null) verifiedIds[importedPath] = entry.Id;
            if (TryBuildReceipt(importedPath, out var newReceipt))
            {
                receipts[entry.Id] = newReceipt;
                receiptsDirty = true;
            }
        }

        var manifest = new JObject
        {
            ["version"] = 1,
            ["session"] = catalog.Session,
            ["albums"] = new JArray(catalog.Albums.Select(e => new JObject { ["id"] = e.Id, ["name"] = e.Name, ["uri"] = e.Uri }))
        };
        AtomicWrite(Path.Combine(root, "catalog.json"), StrictUtf8.GetBytes(manifest.ToString(Formatting.None)));
        var active = new HashSet<string>(paths, StringComparer.Ordinal);
        var activeIds = new HashSet<string>(catalog.Albums.Select(a => a.Id), StringComparer.Ordinal);
        foreach (var staleId in receipts.Keys.Where(k => !activeIds.Contains(k)).ToArray())
        {
            receipts.Remove(staleId);
            receiptsDirty = true;
        }
        if (receiptsDirty)
            SaveReceipts(receiptPath, receipts);

        var removed = 0;
        foreach (var cached in library.EnumeratePaths())
        {
            if (active.Contains(cached))
                continue;
            try
            {
                File.Delete(cached);
                removed++;
            }
            catch (Exception ex)
            {
                Mod.Log.Error("CA_MINKYU_CACHE_DELETE_FAILED " + Path.GetFileName(cached) + ": " + ex.Message);
            }
        }

        if (removed > 0)
            Mod.Log.Msg("CA_MINKYU_CACHE_REMOVED files=" + removed);
        Mod.Log.Msg($"CA_MINKYU_SYNC_READY albums={paths.Count} receiptReused={reusedCount} freshLaunchRequired=true");
        return paths;
    }

    private static Dictionary<string, ChartReceipt> ReadReceipts(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0 || info.Length > 512 * 1024)
                return new Dictionary<string, ChartReceipt>(StringComparer.Ordinal);
            return JsonConvert.DeserializeObject<Dictionary<string, ChartReceipt>>(File.ReadAllText(path))
                ?? new Dictionary<string, ChartReceipt>(StringComparer.Ordinal);
        }
        catch { return new Dictionary<string, ChartReceipt>(StringComparer.Ordinal); }
    }

    private static void SaveReceipts(string path, Dictionary<string, ChartReceipt> receipts)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            AtomicWrite(path, StrictUtf8.GetBytes(JsonConvert.SerializeObject(receipts)));
        }
        catch { }
    }

    private static string ComputeEdgeHash(FileStream stream, long length)
    {
        const int edgeBytes = 4096;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[edgeBytes];
        stream.Position = 0;
        var headLen = (int)Math.Min(edgeBytes, length);
        var offset = 0;
        while (offset < headLen)
        {
            var r = stream.Read(buffer, offset, headLen - offset);
            if (r == 0) break;
            offset += r;
        }
        hash.AppendData(buffer, 0, offset);
        if (length > edgeBytes)
        {
            var tailStart = Math.Max(headLen, length - edgeBytes);
            var tailLen = (int)(length - tailStart);
            stream.Position = tailStart;
            offset = 0;
            while (offset < tailLen)
            {
                var r = stream.Read(buffer, offset, tailLen - offset);
                if (r == 0) break;
                offset += r;
            }
            hash.AppendData(buffer, 0, offset);
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static bool TryBuildReceipt(string path, out ChartReceipt receipt)
    {
        receipt = null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0) return false;
            using var stream = File.OpenRead(path);
            var edge = ComputeEdgeHash(stream, info.Length);
            receipt = new ChartReceipt { Length = info.Length, Mtime = info.LastWriteTimeUtc.Ticks, EdgeHash = edge };
            return true;
        }
        catch { return false; }
    }

    private static bool MatchesReceipt(string path, string id, long maximumBytes, Dictionary<string, ChartReceipt> receipts)
    {
        if (!receipts.TryGetValue(id, out var receipt) || string.IsNullOrEmpty(receipt.EdgeHash))
            return false;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0 || info.Length > maximumBytes)
                return false;
            if (info.Length != receipt.Length || info.LastWriteTimeUtc.Ticks != receipt.Mtime)
                return false;
            using var stream = File.OpenRead(path);
            return string.Equals(ComputeEdgeHash(stream, info.Length), receipt.EdgeHash, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    private static bool MatchesCachedChart(string path, string id, long maximumBytes)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return stream.Length > 0 && stream.Length <= maximumBytes && Hash(stream) == id;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static IReadOnlyList<string> ReadPersistedPaths(string root, Dictionary<string, string> verifiedIds = null)
    {
        try
        {
            var manifest = Path.Combine(root, "catalog.json");
            if (!File.Exists(manifest))
                return Array.Empty<string>();
            using var stream = File.OpenRead(manifest);
            var catalog = ReadCatalog(stream);
            var receipts = verifiedIds != null ? ReadReceipts(InternalReceiptPath ?? Path.Combine(root, "verified-receipts.json")) : null;
            var result = new List<string>(catalog.Albums.Count);
            foreach (var entry in catalog.Albums)
            {
                var path = Path.Combine(root, "Library", entry.Id + ".mdm");
                if (!File.Exists(path)) continue;
                result.Add(path);
                if (verifiedIds != null && receipts != null && MatchesReceipt(path, entry.Id, new MdmReadOptions().MaxArchiveBytes, receipts))
                    verifiedIds[path] = entry.Id;
            }
            return result;
        }
        catch (Exception ex)
        {
            Mod.Log.Error("CA_MINKYU_PERSISTED_CATALOG_REJECTED " + ex.Message);
            return Array.Empty<string>();
        }
    }

    internal static Catalog ReadCatalog(Stream stream)
    {
        using var bytes = new MemoryStream();
        CopyBounded(stream, bytes, MaxCatalogBytes);
        using var text = new StringReader(StrictUtf8.GetString(bytes.ToArray()));
        using var reader = new JsonTextReader(text)
        {
            MaxDepth = 12,
            DateParseHandling = DateParseHandling.None
        };
        var json = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        if (reader.Read())
            throw new InvalidDataException("Unexpected data after manager catalog.");
        if (json["version"]?.Type != JTokenType.Integer || (long)json["version"] != 1)
            throw new InvalidDataException("Unsupported manager catalog version.");
        var session = RequireString(json["session"], "session");
        ValidateSession(session);
        if (json["albums"] is not JArray albums || albums.Count > MaxAlbums)
            throw new InvalidDataException("Manager catalog must contain at most 256 albums.");
        var entries = new List<Entry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var token in albums)
        {
            if (token is not JObject album)
                throw new InvalidDataException("Invalid manager album record.");
            var id = ValidateId(RequireString(album["id"], "id"));
            if (!seen.Add(id))
                throw new InvalidDataException("Duplicate manager chart SHA-256.");
            var name = RequireString(album["name"], "name");
            if (name.Length > 4096)
                throw new InvalidDataException("Manager chart name is too long.");
            var uri = RequireString(album["uri"], "uri");
            if (!string.Equals(uri, "content://" + Authority + "/chart/" + id, StringComparison.Ordinal))
                throw new InvalidDataException("Unsupported manager chart content URI.");
            entries.Add(new Entry(id, name, uri));
        }

        return new Catalog(session, entries);
    }

    internal static void ImportExpansion(string directory, string expectedSha, Func<Stream> openExpansion, int versionCode = 637)
    {
        var sha = ValidateId(expectedSha);
        if (string.IsNullOrEmpty(directory) || !Path.IsPathFullyQualified(directory))
            throw new InvalidDataException("Android expansion directory must be absolute.");
        Directory.CreateDirectory(directory);
        var destination = Path.Combine(directory, $"main.{versionCode}.com.prpr.musedash.obb");
        Mod.Log.Msg("CA_MINKYU_EXPANSION_BEGIN build=" + versionCode);
        var verification = System.Diagnostics.Stopwatch.StartNew();
        if (Minkyu.Shared.LaunchFileVerification.Verify(destination, sha, MaxExpansionBytes, out var receiptReused))
        {
            Mod.Log.Msg($"CA_MINKYU_EXPANSION_READY reused=true bytes={new FileInfo(destination).Length} verificationMs={verification.ElapsedMilliseconds} receiptReused={receiptReused}");
            return;
        }

        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".pending";
        try
        {
            long length;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var source = openExpansion())
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                length = CopyBounded(source, output, MaxExpansionBytes, hash);
                if (length == 0)
                    throw new InvalidDataException("Manager expansion is empty.");
                output.Flush(true);
            }

            if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(sha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Manager expansion SHA-256 mismatch.");
            File.Move(temporary, destination, true);
            Mod.Log.Msg("CA_MINKYU_EXPANSION_READY reused=false bytes=" + length);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static FileStream OpenUri(AndroidJavaObject resolver, string uri)
    {
        using var objects = new JavaScope();
        var uriClass = objects.Own(new AndroidJavaClass("android.net.Uri"));
        var parsed = objects.Own(uriClass.CallStatic<AndroidJavaObject>("parse", (Il2CppSystem.String)uri));
        var parcel = objects.Own(resolver.Call<AndroidJavaObject>("openFileDescriptor", parsed, (Il2CppSystem.String)"r"));
        if (parcel == null)
            throw new IOException("Manager content provider returned no descriptor.");
        SafeFileHandle handle = null;
        try
        {
            var fd = parcel.Call<int>("detachFd");
            if (fd < 0)
                throw new IOException("Manager descriptor could not be detached.");
            handle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
            return new FileStream(handle, FileAccess.Read);
        }
        catch
        {
            handle?.Dispose();
            throw;
        }
        finally
        {
            try
            {
                parcel.Call("close");
            }
            catch (Exception ex)
            {
                Mod.Log.Error("CA_MINKYU_DESCRIPTOR_CLOSE_FAILED " + ex.Message);
            }
        }
    }

    private static string RequireString(JToken token, string name) => token?.Type == JTokenType.String ? (string)token : throw new InvalidDataException("Manager catalog field must be a string: " + name);
    private static void ValidateSession(string session)
    {
        if (string.IsNullOrWhiteSpace(session) || session.Length > 256)
            throw new InvalidDataException("Missing or invalid manager session.");
    }

    private static string ValidateId(string id)
    {
        if (id == null || id.Length != 64 || id.Any(c => !((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))))
            throw new InvalidDataException("Expected a 64-character SHA-256 identifier.");
        return id.ToLowerInvariant();
    }

    private static string Hash(Stream stream) => Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    private static long CopyBounded(Stream source, Stream destination, long maximum, IncrementalHash hash = null)
    {
        var buffer = new byte[128 * 1024];
        long total = 0;
        int count;
        while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
        {
            if (count > maximum - total)
                throw new InvalidDataException("Manager content exceeds size limit.");
            destination.Write(buffer, 0, count);
            hash?.AppendData(buffer, 0, count);
            total += count;
        }

        return total;
    }

    private static void AtomicWrite(string destination, byte[] bytes)
    {
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".pending";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(bytes);
                output.Flush(true);
            }

            File.Move(temporary, destination, true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private sealed class JavaScope : IDisposable
    {
        private readonly List<AndroidJavaObject> objects = new();
        internal T Own<T>(T value)
            where T : AndroidJavaObject
        {
            if (value != null)
                objects.Add(value);
            return value;
        }

        public void Dispose()
        {
            for (var i = objects.Count - 1; i >= 0; i--)
                try
                {
                    objects[i].Dispose();
                }
                catch (Exception ex)
                {
                    Mod.Log.Error("CA_MINKYU_JAVA_DISPOSE_FAILED " + ex.Message);
                }
        }
    }
}
