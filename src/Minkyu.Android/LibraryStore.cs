using Android.Content;
using CustomAlbums.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.IO.Compression;
using System.Security.Cryptography;
using Path = System.IO.Path;

namespace Minkyu.Manager;

public sealed class LibraryItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Author { get; set; } = "";
    public string Difficulty { get; set; } = "";
    public long Bytes { get; set; }
    public string MdmcId { get; set; } = "";
}

public sealed class LibraryStore
{
    public const string EmbeddedExpansionPath = "assets/main.637.com.prpr.musedash.obb";
    public const string GamePackage = "com.prpr.musedash";
    public const string Authority = "app.minkyu.manager.library";
    private static readonly object Gate = new();
    private static readonly object MutationGate = new();
    private readonly string root;
    private string Index => Path.Combine(root, "library.json");
    private string ExpansionVersionPath => Path.Combine(root, "expansion.version");
    public string ObjectDirectory => Path.Combine(root, "objects");
    public int ExpansionVersionCode
    {
        get
        {
            if (File.Exists(ExpansionVersionPath) && int.TryParse(File.ReadAllText(ExpansionVersionPath).Trim(), out var v) && v > 0)
                return v;
            return 637;
        }
    }
    public static string ExpansionFileNameFor(int versionCode) => $"main.{versionCode}.com.prpr.musedash.obb";
    public static string EmbeddedExpansionPathFor(int versionCode) => "assets/" + ExpansionFileNameFor(versionCode);
    public string ExpansionFileName => ExpansionFileNameFor(ExpansionVersionCode);
    public string ExpansionPath => Path.Combine(root, ExpansionFileName);
    public string ExpansionHashPath => Path.Combine(root, "expansion.sha256");
    public string CatalogPath => Path.Combine(root, "launch-catalog.json");
    public string PreparedApk => Path.Combine(Path.GetDirectoryName(root)!, "prepared", "MuseDash-Minkyu.apk");

    private void SaveExpansionVersion(int versionCode)
    {
        if (versionCode > 0)
            File.WriteAllText(ExpansionVersionPath, versionCode.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    public LibraryStore(Context context)
    {
        root = Path.Combine(context.FilesDir!.AbsolutePath, "library");
        Directory.CreateDirectory(ObjectDirectory);
    }

    public List<LibraryItem> Read()
    {
        lock (Gate)
            return File.Exists(Index) ? JsonConvert.DeserializeObject<List<LibraryItem>>(File.ReadAllText(Index)) ?? new() : new();
    }

    public void Save(List<LibraryItem> items)
    {
        lock (Gate)
        {
            var pending = Index + ".pending";
            using (var output = File.Create(pending))
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(items, Formatting.Indented));
                output.Write(bytes);
                output.Flush(true);
            }

            File.Move(pending, Index, true);
        }
    }

    public LibraryItem Import(Stream stream, string? mdmcId = null)
    {
        lock (MutationGate)
        {
            var items = Read();
            LibraryItem item = null!;
            var alreadyListed = false;
            var library = new AlbumLibrary(ObjectDirectory, new MdmReadOptions { KeepRawChartBytes = false });
            var path = library.Import(stream, archive =>
            {
                var existing = items.FirstOrDefault(i => i.Id == archive.Id);
                if (existing != null)
                {
                    item = existing;
                    alreadyListed = true;
                    return;
                }
                if (items.Count >= 256)
                    throw new InvalidDataException("Your library can have up to 256 songs.");
                item = new LibraryItem
                {
                    Id = archive.Id,
                    Name = archive.Metadata.Name,
                    Author = archive.Metadata.Author,
                    Difficulty = string.Join(" / ", archive.Metadata.Difficulties.Where(d => archive.Charts.ContainsKey(d.Key)).Select(d => d.Value)),
                    MdmcId = mdmcId ?? ""
                };
            });
            item.Bytes = new FileInfo(path).Length;
            var updatedMdmcId = !string.IsNullOrWhiteSpace(mdmcId) && string.IsNullOrWhiteSpace(item.MdmcId);
            if (updatedMdmcId)
                item.MdmcId = mdmcId!;
            if (!alreadyListed)
            {
                items.Add(item);
                Save(items);
            }
            else if (updatedMdmcId)
            {
                Save(items);
            }
            return item;
        }
    }

    public (LibraryItem Item, bool Moved) ImportAndMove(Func<Stream> openSource, Func<bool> deleteSource)
    {
        lock (MutationGate)
        {
            LibraryItem item;
            using (var source = openSource())
                item = Import(source);
            try
            {
                using (var check = openSource())
                    if (!MatchesSource(check, item)) return (item, false);
                return (item, deleteSource());
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return (item, false);
            }
        }
    }

    private static bool MatchesSource(Stream source, LibraryItem item)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        long remaining = item.Bytes;
        while (remaining > 0)
        {
            var count = source.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
            if (count == 0) return false;
            hash.AppendData(buffer, 0, count);
            remaining -= count;
        }
        return source.ReadByte() == -1
            && Convert.ToHexString(hash.GetHashAndReset()).Equals(item.Id, StringComparison.OrdinalIgnoreCase);
    }

    public void Remove(string id)
    {
        lock (MutationGate)
        {
            var previous = Read();
            var file = ChartPath(id);
            var items = previous.Where(i => i.Id != id).ToList();
            Save(items);
            try
            {
                // Preserve the song if publishing the updated index fails.
                if (File.Exists(file)) File.Delete(file);
            }
            catch
            {
                // Keep a refused deletion visible in the library.
                Save(previous);
                throw;
            }
        }
    }

    public string ChartPath(string id)
    {
        if (id.Length != 64 || id.Any(c => !char.IsAsciiHexDigit(c)) || id != id.ToLowerInvariant())
            throw new InvalidDataException("Invalid chart identity");
        return Path.Combine(ObjectDirectory, id + ".mdm");
    }

    public byte[]? Cover(LibraryItem item, CancellationToken cancellation = default)
        => MdmArchive.ReadCover(ChartPath(item.Id), 32 * 1024 * 1024, cancellation);

    public string CreateCatalog() => CreateCatalog(out _);

    public readonly record struct SyncDiff(int AddedCount, int RemovedCount, bool NeverSynced)
    {
        public bool HasChanges => AddedCount > 0 || RemovedCount > 0;
    }

    public SyncDiff GetPendingSyncDiff(IReadOnlyList<LibraryItem>? currentItems = null)
    {
        var items = currentItems ?? Read();
        if (!File.Exists(CatalogPath))
            return new SyncDiff(items.Count, 0, NeverSynced: true);

        try
        {
            var json = JObject.Parse(File.ReadAllText(CatalogPath));
            if (json["albums"] is not JArray albums)
                return new SyncDiff(items.Count, 0, NeverSynced: true);

            var syncedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var token in albums)
            {
                var id = token is JObject entry ? entry.Value<string>("id") : null;
                if (!string.IsNullOrWhiteSpace(id))
                    syncedIds.Add(id);
            }

            var currentIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                if (!string.IsNullOrWhiteSpace(item.Id))
                    currentIds.Add(item.Id);
            }

            var added = 0;
            foreach (var id in currentIds)
                if (!syncedIds.Contains(id))
                    added++;

            var removed = 0;
            foreach (var id in syncedIds)
                if (!currentIds.Contains(id))
                    removed++;

            return new SyncDiff(added, removed, NeverSynced: false);
        }
        catch
        {
            return new SyncDiff(items.Count, 0, NeverSynced: true);
        }
    }

    public string CreateCatalog(out List<LibraryItem> items)
    {
        var session = Guid.NewGuid().ToString("N");
        items = Read();
        if (items.Count > 256)
            throw new InvalidDataException("Your library can have up to 256 songs.");
        var catalog = new
        {
            version = 1,
            session,
            albums = items.Select(i => new { id = i.Id, name = i.Name, uri = $"content://{Authority}/chart/{i.Id}" })
        };
        var pending = CatalogPath + ".pending";
        File.WriteAllText(pending, JsonConvert.SerializeObject(catalog));
        File.Move(pending, CatalogPath, true);
        return session;
    }

    public static bool IsUnpackedExpansionEntry(string path)
        => path.StartsWith("assets/aa/Android/", StringComparison.Ordinal) && path.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase);

    public bool ImportBundledExpansion(ZipArchive apk, int versionCode, Action<string> progress, CancellationToken cancellation = default, Action<int>? percent = null)
    {
        var entry = apk.GetEntry(EmbeddedExpansionPathFor(versionCode))
            ?? apk.Entries.FirstOrDefault(e => e.FullName.StartsWith("assets/main.", StringComparison.Ordinal) && e.FullName.EndsWith(".com.prpr.musedash.obb", StringComparison.OrdinalIgnoreCase));
        if (entry == null)
            return false;
        if (entry.Length <= 0 || entry.Length > 4L * 1024 * 1024 * 1024)
            throw new InvalidDataException("Bundled game data has an invalid size.");
        SaveExpansionVersion(versionCode);
        using var source = entry.Open();
        ImportExpansion(source, progress, cancellation, total => percent?.Invoke((int)Math.Min(100, total * 100 / entry.Length)));
        return true;
    }

    public bool ImportUnpackedExpansion(ZipArchive apk, int versionCode, Action<string> progress, CancellationToken cancellation = default, Action<int>? percent = null)
    {
        if (!apk.Entries.Any(e => IsUnpackedExpansionEntry(e.FullName)))
            return false;

        SaveExpansionVersion(versionCode);
        // This APK already embeds its unpacked Unity Addressables bundles directly under assets/aa/Android/.
        // Keep those bundles inside the prepared APK (where Unity reads jar:file://base.apk!/assets/aa/Android/*.bundle)
        // and create a minimal valid expansion archive so BootstrapActivity/LoadingActivity/FirstRunBootstrap proceed cleanly.
        var targetPath = Path.Combine(root, ExpansionFileNameFor(versionCode));
        var pending = targetPath + ".pending";
        var pendingHash = ExpansionHashPath + ".pending";
        try
        {
            using (var output = new FileStream(pending, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    using var entry = archive.CreateEntry("assets/minkyu_obb_placeholder.bundle", CompressionLevel.NoCompression).Open();
                    entry.Write(System.Text.Encoding.ASCII.GetBytes("MINKYU_INLINE_ASSETS"));
                }

                output.Flush(true);
                output.Position = 0;
                File.WriteAllText(pendingHash, Convert.ToHexString(SHA256.HashData(output)).ToLowerInvariant());
            }

            cancellation.ThrowIfCancellationRequested();
            File.Move(pending, targetPath, true);
            File.Move(pendingHash, ExpansionHashPath, true);
            percent?.Invoke(100);
            progress($"Inline game assets detected (build {versionCode}); keeping bundles inside APK.");
            return true;
        }
        finally
        {
            if (File.Exists(pending))
                File.Delete(pending);
            if (File.Exists(pendingHash))
                File.Delete(pendingHash);
        }
    }

    public void ImportExpansion(Stream source, Action<string> progress, CancellationToken cancellation = default, Action<long>? copied = null)
    {
        var pending = ExpansionPath + ".pending";
        var pendingHash = ExpansionHashPath + ".pending";
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            using (var output = File.Create(pending))
            {
                var buffer = new byte[128 * 1024];
                long total = 0;
                int count;
                long report = 0;
                while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    total += count;
                    if (total > 4L * 1024 * 1024 * 1024)
                        throw new InvalidDataException("Game data exceeds 4 GB.");
                    output.Write(buffer, 0, count);
                    hash.AppendData(buffer, 0, count);
                    copied?.Invoke(total);
                    if (total - report > 64 * 1024 * 1024)
                    {
                        report = total;
                        progress($"Copying game data · {total / 1024 / 1024:N0} MB");
                    }
                }

                if (total == 0)
                    throw new InvalidDataException("Game data is empty.");
                output.Flush(true);
            }

            cancellation.ThrowIfCancellationRequested();
            using (var archive = ZipFile.OpenRead(pending))
                if (!archive.Entries.Any(e => e.FullName.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Select the Muse Dash main.637 OBB archive.");
            File.WriteAllText(pendingHash, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
            File.Move(pending, ExpansionPath, true);
            File.Move(pendingHash, ExpansionHashPath, true);
        }
        finally
        {
            if (File.Exists(pending))
                File.Delete(pending);
            if (File.Exists(pendingHash))
                File.Delete(pendingHash);
        }
    }
}
