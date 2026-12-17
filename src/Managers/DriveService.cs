using System.Collections.Concurrent;
using System.IO.Compression;
using MongoDB.Driver;

record DriveLimits(long QuotaBytes, long MaxFileBytes, TimeSpan TrashLifetime);

// Error codes are sent to the frontend as-is and translated there.
class DriveException : Exception
{
    public string Code { get; }
    public int Status { get; }
    public DriveException(string code, int status = 400) : base(code) { Code = code; Status = status; }
}

class DriveService
{
    private static readonly string[] ImageExtensions =
        [".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".avif", ".svg", ".ico", ".heic", ".heif"];

    // Per-user lock + bytes of uploads in progress, so parallel uploads can't overshoot the quota.
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> UserLocks = new();
    private static readonly ConcurrentDictionary<string, long> Reserved = new();

    private readonly MongoDb _db;
    private readonly GoogleDriveStore _store;
    private readonly DriveLimits _limits;

    public DriveService(MongoDb db, GoogleDriveStore store, DriveLimits limits)
    {
        _db = db;
        _store = store;
        _limits = limits;
    }

    public DriveLimits Limits => _limits;
    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    // ---- names --------------------------------------------------------------------------------

    public static bool IsValidName(string? name)
    {
        var trimmed = name?.Trim() ?? "";
        return trimmed.Length is > 0 and <= 255
            && trimmed is not ("." or "..")
            && !trimmed.Any(c => c is '/' or '\\' || char.IsControl(c));
    }

    private static string CleanName(string? name) =>
        IsValidName(name) ? name!.Trim() : throw new DriveException("INVALID_NAME");

    // "report.pdf" -> "report (1).pdf" while the name is taken (case-insensitive).
    public static string UniqueName(IEnumerable<string> siblings, string name)
    {
        var taken = new HashSet<string>(siblings, StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(name)) return name;
        var ext = Path.GetExtension(name);
        var stem = ext.Length > 0 && ext.Length < name.Length ? name[..^ext.Length] : name;
        if (stem == name) ext = "";
        for (int n = 1; ; n++)
        {
            var candidate = $"{stem} ({n}){ext}";
            if (candidate.Length > 255) candidate = $"{stem[..Math.Max(1, 240 - ext.Length)]} ({n}){ext}";
            if (!taken.Contains(candidate)) return candidate;
        }
    }

    private Task<List<string>> SiblingNames(string userId, string? parentId, string? exceptId = null) =>
        _db.DriveItems
            .Find(i => i.UserId == userId && i.Space == DriveSpaces.Files && i.ParentId == parentId
                       && i.TrashedAt == null && i.Id != exceptId)
            .Project(i => i.Name).ToListAsync();

    public static bool IsImage(DriveItem item) =>
        !item.IsFolder && item.Space == DriveSpaces.Files
        && (item.Mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
            || ImageExtensions.Contains(Path.GetExtension(item.Name).ToLowerInvariant()));

    // ---- lookups ------------------------------------------------------------------------------

    private Task<List<DriveItem>> AllItems(string userId, string space = DriveSpaces.Files) =>
        _db.DriveItems.Find(i => i.UserId == userId && i.Space == space).ToListAsync();

    private async Task<DriveItem> Find(string userId, string? id, string space = DriveSpaces.Files)
    {
        if (!GoogleDriveStore.IsValidId(id)) throw new DriveException("NOT_FOUND", 404);
        return await _db.DriveItems.Find(i => i.Id == id && i.UserId == userId && i.Space == space).FirstOrDefaultAsync()
               ?? throw new DriveException("NOT_FOUND", 404);
    }

    private Task Save(DriveItem item) => _db.DriveItems.ReplaceOneAsync(i => i.Id == item.Id, item);

    private async Task SaveAll(IEnumerable<DriveItem> items)
    {
        var writes = items.Select(item => new ReplaceOneModel<DriveItem>(
            Builders<DriveItem>.Filter.Eq(i => i.Id, item.Id), item)).ToList();
        if (writes.Count > 0) await _db.DriveItems.BulkWriteAsync(writes);
    }

    private async Task Delete(IEnumerable<DriveItem> items)
    {
        var ids = items.Select(i => i.Id).ToList();
        if (ids.Count > 0) await _db.DriveItems.DeleteManyAsync(i => ids.Contains(i.Id));
    }

    private async Task<DriveItem> FindActive(string userId, string? id)
    {
        var item = await Find(userId, id);
        return item.TrashedAt == null ? item : throw new DriveException("NOT_FOUND", 404);
    }

    // null/"" = root; otherwise an existing folder that is not in the trash.
    private async Task<string?> ResolveFolder(string userId, string? folderId)
    {
        if (string.IsNullOrEmpty(folderId)) return null;
        var folder = await FindActive(userId, folderId);
        return folder.IsFolder ? folder.Id : throw new DriveException("NOT_A_FOLDER");
    }

    // Children map for walking subtrees in memory (a personal drive has few enough items for this).
    private static ILookup<string?, DriveItem> ChildrenOf(List<DriveItem> all) => all.ToLookup(i => i.ParentId);

    private static IEnumerable<DriveItem> Subtree(DriveItem root, ILookup<string?, DriveItem> children,
        Func<DriveItem, bool>? skip = null)
    {
        var stack = new Stack<DriveItem>([root]);
        while (stack.Count > 0)
        {
            var item = stack.Pop();
            yield return item;
            if (!item.IsFolder) continue;
            foreach (var child in children[item.Id])
                if (skip == null || !skip(child)) stack.Push(child);
        }
    }

    // ---- storage ------------------------------------------------------------------------------

    public async Task<long> UsedBytes(string userId)
    {
        var total = await _db.DriveItems.Aggregate()
            .Match(i => i.UserId == userId)
            .Group(i => i.UserId, g => new { Bytes = g.Sum(i => i.Size) })
            .FirstOrDefaultAsync();
        return (total?.Bytes ?? 0) + Reserved.GetValueOrDefault(userId);
    }

    public async Task<object> StorageSummary(string userId)
    {
        long used = await UsedBytes(userId);
        long savedCount = await _db.DriveItems.CountDocumentsAsync(i =>
            i.UserId == userId && i.Space == DriveSpaces.Files && i.IsSaved && i.TrashedAt == null);
        long trashCount = await _db.DriveItems.CountDocumentsAsync(i =>
            i.UserId == userId && i.Space == DriveSpaces.Files && i.IsTrashRoot);
        return new { used, quota = _limits.QuotaBytes, maxFileSize = _limits.MaxFileBytes, savedCount, trashCount };
    }

    // The "check before upload" step: fails fast before any bytes are sent.
    public async Task CheckUpload(string userId, IEnumerable<long> sizes)
    {
        var list = sizes.ToList();
        if (list.Count == 0 || list.Any(s => s < 0)) throw new DriveException("INVALID_SIZE");
        if (list.Any(s => s > _limits.MaxFileBytes)) throw new DriveException("FILE_TOO_LARGE", 413);
        if (await UsedBytes(userId) + list.Sum() > _limits.QuotaBytes) throw new DriveException("QUOTA_EXCEEDED", 413);
    }

    // ---- browsing -----------------------------------------------------------------------------

    public async Task<(DriveItem? Folder, List<DriveItem> Path, List<DriveItem> Items)> ListFolder(string userId, string? folderId)
    {
        var all = await AllItems(userId);
        DriveItem? folder = null;
        if (!string.IsNullOrEmpty(folderId))
        {
            folder = all.FirstOrDefault(i => i.Id == folderId && i.IsFolder && i.TrashedAt == null)
                     ?? throw new DriveException("NOT_FOUND", 404);
        }

        var byId = all.ToDictionary(i => i.Id);
        var path = new List<DriveItem>();
        for (var cur = folder; cur != null; cur = cur.ParentId != null ? byId.GetValueOrDefault(cur.ParentId) : null)
            path.Insert(0, cur);

        var items = all.Where(i => i.ParentId == folder?.Id && i.TrashedAt == null)
            .OrderByDescending(i => i.IsFolder).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return (folder, path, items);
    }

    public async Task<List<DriveItem>> AllFolders(string userId) =>
        await _db.DriveItems.Find(i => i.UserId == userId && i.Space == DriveSpaces.Files && i.IsFolder && i.TrashedAt == null)
            .SortBy(i => i.Name).ToListAsync();

    public async Task<List<DriveItem>> Photos(string userId) =>
        (await _db.DriveItems.Find(i => i.UserId == userId && i.Space == DriveSpaces.Files && !i.IsFolder && i.TrashedAt == null)
            .ToListAsync())
        .Where(IsImage).OrderByDescending(i => i.CreatedAt).ToList();

    public async Task<List<DriveItem>> Saved(string userId) =>
        await _db.DriveItems.Find(i => i.UserId == userId && i.Space == DriveSpaces.Files && i.IsSaved && i.TrashedAt == null)
            .SortByDescending(i => i.CreatedAt).ToListAsync();

    // ---- changes ------------------------------------------------------------------------------

    public async Task<DriveItem> CreateFolder(string userId, string? parentId, string? name)
    {
        var parent = await ResolveFolder(userId, parentId);
        var clean = CleanName(name);
        if ((await SiblingNames(userId, parent)).Contains(clean, StringComparer.OrdinalIgnoreCase))
            throw new DriveException("NAME_TAKEN", 409);

        long now = Now();
        var folder = new DriveItem
        {
            Id = GoogleDriveStore.NewId(), UserId = userId, Space = DriveSpaces.Files, ParentId = parent, IsFolder = true,
            Name = clean, Mime = "inode/directory", CreatedAt = now, ModifiedAt = now,
        };
        await _db.DriveItems.InsertOneAsync(folder);
        return folder;
    }

    public async Task<DriveItem> Upload(string userId, string space, string? parentId, string? name,
        string? mime, long? contentLength, Stream body, string? secret, CancellationToken ct)
    {
        string? parent = null;
        string cleanName = "";
        if (space == DriveSpaces.Files)
        {
            parent = await ResolveFolder(userId, parentId);
            cleanName = CleanName(name);
        }
        else if (string.IsNullOrEmpty(secret) || secret.Length > 8192)
        {
            throw new DriveException("INVALID_SECRET");
        }

        // Vault blobs carry 28 extra bytes (IV + auth tag) on top of the original file.
        long maxBytes = _limits.MaxFileBytes + (space == DriveSpaces.Vault ? 1024 : 0);
        if (contentLength is not { } length) throw new DriveException("LENGTH_REQUIRED", 411);
        if (length > maxBytes) throw new DriveException("FILE_TOO_LARGE", 413);

        var userLock = UserLocks.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
        await userLock.WaitAsync(ct);
        try
        {
            if (await UsedBytes(userId) + length > _limits.QuotaBytes) throw new DriveException("QUOTA_EXCEEDED", 413);
            Reserved.AddOrUpdate(userId, length, (_, r) => r + length);
        }
        finally { userLock.Release(); }

        var id = GoogleDriveStore.NewId();
        string? blobId = null;
        try
        {
            blobId = await _store.UploadAsync(body, length, id, ct);

            await userLock.WaitAsync(CancellationToken.None);
            try
            {
                long now = Now();
                var item = new DriveItem
                {
                    Id = id, UserId = userId, Space = space, ParentId = parent, Size = length, BlobId = blobId,
                    Name = space == DriveSpaces.Files ? UniqueName(await SiblingNames(userId, parent), cleanName) : "",
                    Mime = space == DriveSpaces.Files && !string.IsNullOrWhiteSpace(mime) && mime.Length <= 255
                        ? mime : "application/octet-stream",
                    CreatedAt = now, ModifiedAt = now, Secret = space == DriveSpaces.Vault ? secret : null,
                };
                await _db.DriveItems.InsertOneAsync(item, cancellationToken: CancellationToken.None);
                return item;
            }
            finally { userLock.Release(); }
        }
        catch
        {
            await _store.DeleteAsync(blobId);
            throw;
        }
        finally
        {
            Reserved.AddOrUpdate(userId, 0, (_, r) => r - length);
        }
    }

    public async Task<DriveItem> Rename(string userId, string id, string? name)
    {
        var item = await FindActive(userId, id);
        var clean = CleanName(name);
        if ((await SiblingNames(userId, item.ParentId, item.Id)).Contains(clean, StringComparer.OrdinalIgnoreCase))
            throw new DriveException("NAME_TAKEN", 409);
        item.Name = clean;
        item.ModifiedAt = Now();
        await Save(item);
        return item;
    }

    public async Task<DriveItem> Move(string userId, string id, string? targetFolderId)
    {
        var item = await FindActive(userId, id);
        var target = await ResolveFolder(userId, targetFolderId);
        if (target == item.ParentId) return item;

        if (item.IsFolder && target != null)
        {
            // A folder can't go into itself or one of its own subfolders.
            var all = await AllItems(userId);
            var byId = all.ToDictionary(i => i.Id);
            for (var cur = target; cur != null; cur = byId.GetValueOrDefault(cur)?.ParentId)
                if (cur == item.Id) throw new DriveException("MOVE_INTO_ITSELF");
        }
        if ((await SiblingNames(userId, target)).Contains(item.Name, StringComparer.OrdinalIgnoreCase))
            throw new DriveException("NAME_TAKEN", 409);

        item.ParentId = target;
        item.ModifiedAt = Now();
        await Save(item);
        return item;
    }

    public async Task<DriveItem> SetSaved(string userId, string id, bool isSaved)
    {
        var item = await FindActive(userId, id);
        if (item.IsFolder) throw new DriveException("NOT_A_FILE");
        item.IsSaved = isSaved;
        await Save(item);
        return item;
    }

    // ---- trash --------------------------------------------------------------------------------

    public async Task MoveToTrash(string userId, string id)
    {
        var all = await AllItems(userId);
        var root = all.FirstOrDefault(i => i.Id == id && i.TrashedAt == null) ?? throw new DriveException("NOT_FOUND", 404);
        long now = Now();
        // Things already in the trash inside this folder keep their own trash entry and date.
        var changed = Subtree(root, ChildrenOf(all), skip: c => c.TrashedAt != null).ToList();
        foreach (var item in changed)
            item.TrashedAt = now;
        root.IsTrashRoot = true;
        await SaveAll(changed);
    }

    public async Task<List<(DriveItem Item, long TotalSize)>> Trash(string userId)
    {
        var all = await AllItems(userId);
        var children = ChildrenOf(all);
        return all.Where(i => i.IsTrashRoot)
            .OrderByDescending(i => i.TrashedAt)
            .Select(i => (i, Subtree(i, children, skip: c => c.IsTrashRoot).Sum(x => x.Size)))
            .ToList();
    }

    public long TrashExpiresAt(DriveItem item) => (item.TrashedAt ?? 0) + (long)_limits.TrashLifetime.TotalMilliseconds;

    public async Task<DriveItem> Restore(string userId, string id)
    {
        var all = await AllItems(userId);
        var root = all.FirstOrDefault(i => i.Id == id && i.IsTrashRoot) ?? throw new DriveException("NOT_FOUND", 404);
        var byId = all.ToDictionary(i => i.Id);

        var changed = Subtree(root, ChildrenOf(all), skip: c => c.IsTrashRoot).ToList();
        foreach (var item in changed)
            item.TrashedAt = null;
        root.IsTrashRoot = false;

        // If the original folder is gone or itself in the trash, restore into the root folder.
        if (root.ParentId != null && byId.GetValueOrDefault(root.ParentId) is not { TrashedAt: null, IsFolder: true })
            root.ParentId = null;
        var siblings = all.Where(i => i.ParentId == root.ParentId && i.TrashedAt == null && i.Id != root.Id).Select(i => i.Name);
        root.Name = UniqueName(siblings, root.Name);

        await SaveAll(changed);
        return root;
    }

    public async Task DeleteForever(string userId, string id)
    {
        var all = await AllItems(userId);
        var root = all.FirstOrDefault(i => i.Id == id && i.IsTrashRoot) ?? throw new DriveException("NOT_FOUND", 404);
        await DeleteSubtrees([root], ChildrenOf(all));
    }

    public async Task EmptyTrash(string userId)
    {
        var all = await AllItems(userId);
        await DeleteSubtrees(all.Where(i => i.IsTrashRoot).ToList(), ChildrenOf(all));
    }

    // Deletes trash entries older than the trash lifetime, for every user.
    public async Task<int> PurgeExpiredTrash()
    {
        long cutoff = Now() - (long)_limits.TrashLifetime.TotalMilliseconds;
        var expiredUsers = await (await _db.DriveItems.DistinctAsync(i => i.UserId, i => i.IsTrashRoot && i.TrashedAt < cutoff))
            .ToListAsync();
        int removed = 0;
        foreach (var userId in expiredUsers)
        {
            var all = await AllItems(userId);
            var roots = all.Where(i => i.IsTrashRoot && i.TrashedAt < cutoff).ToList();
            await DeleteSubtrees(roots, ChildrenOf(all));
            removed += roots.Count;
        }
        return removed;
    }

    private async Task DeleteSubtrees(List<DriveItem> roots, ILookup<string?, DriveItem> children)
    {
        var doomed = roots.SelectMany(r => Subtree(r, children)).DistinctBy(i => i.Id).ToList();
        await Delete(doomed);
        foreach (var item in doomed.Where(i => !i.IsFolder))
            await _store.DeleteAsync(item.BlobId);
    }

    // ---- downloads ----------------------------------------------------------------------------

    // Files can be downloaded from the drive and from the trash.
    public async Task<DriveItem> GetFile(string userId, string id)
    {
        var item = await Find(userId, id);
        return item.IsFolder ? throw new DriveException("NOT_A_FILE") : item;
    }

    public async Task<DriveItem> GetFolder(string userId, string id)
    {
        var item = await Find(userId, id);
        return item.IsFolder ? item : throw new DriveException("NOT_A_FOLDER");
    }

    // Writes the folder (with subfolders) as a ZIP. Items trashed separately inside it are left out.
    public async Task WriteZip(string userId, DriveItem folder, Stream output, CancellationToken ct)
    {
        var all = await AllItems(userId);
        var children = ChildrenOf(all);
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);

        async Task AddFolder(DriveItem dir, string prefix)
        {
            var kids = children[dir.Id].Where(c => !c.IsTrashRoot).ToList();
            if (kids.Count == 0 && prefix.Length > 0) zip.CreateEntry(prefix);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var child in kids.OrderByDescending(c => c.IsFolder))
            {
                var entryName = UniqueName(used, child.Name);
                used.Add(entryName);
                if (child.IsFolder)
                {
                    await AddFolder(child, prefix + entryName + "/");
                    continue;
                }
                var entry = zip.CreateEntry(prefix + entryName, CompressionLevel.Fastest);
                entry.LastWriteTime = DateTimeOffset.FromUnixTimeMilliseconds(child.ModifiedAt);
                await using var target = entry.Open();
                if (child.BlobId != null) await _store.DownloadAsync(child.BlobId, target, null, ct);
            }
        }

        await AddFolder(folder, "");
    }

    // ---- vault --------------------------------------------------------------------------------

    public async Task<List<DriveItem>> VaultFiles(string userId) =>
        await _db.DriveItems.Find(i => i.UserId == userId && i.Space == DriveSpaces.Vault)
            .SortByDescending(i => i.CreatedAt).ToListAsync();

    public Task<DriveItem> GetVaultFile(string userId, string id) => Find(userId, id, DriveSpaces.Vault);

    public async Task<string?> GetVaultConfig(string userId) =>
        await _db.Users.Find(u => u.Id == userId).Project(u => u.VaultConfig).FirstOrDefaultAsync();

    public async Task<bool> CreateVaultConfig(string userId, string json)
    {
        var result = await _db.Users.UpdateOneAsync(u => u.Id == userId && u.VaultConfig == null,
            Builders<User>.Update.Set(u => u.VaultConfig, json));
        return result.ModifiedCount == 1;
    }

    public async Task DeleteVaultFile(string userId, string id)
    {
        var item = await Find(userId, id, DriveSpaces.Vault);
        await Delete([item]);
        await _store.DeleteAsync(item.BlobId);
    }

    public async Task ResetVault(string userId)
    {
        var items = await VaultFiles(userId);
        await Delete(items);
        foreach (var item in items) await _store.DeleteAsync(item.BlobId);
        await _db.Users.UpdateOneAsync(u => u.Id == userId, Builders<User>.Update.Set(u => u.VaultConfig, null));
    }

    public async Task DeleteAccount(string userId)
    {
        await _db.Users.DeleteOneAsync(u => u.Id == userId);
        var blobIds = await _db.DriveItems.Find(i => i.UserId == userId && i.BlobId != null)
            .Project(i => i.BlobId).ToListAsync();
        await _db.DriveItems.DeleteManyAsync(i => i.UserId == userId);
        await _db.Notes.DeleteManyAsync(n => n.UserId == userId);
        foreach (var blobId in blobIds) await _store.DeleteAsync(blobId);
    }
}

class TrashCleanup : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<TrashCleanup> _logger;

    public TrashCleanup(IServiceScopeFactory scopes, ILogger<TrashCleanup> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            do
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    int removed = await scope.ServiceProvider.GetRequiredService<DriveService>().PurgeExpiredTrash();
                    if (removed > 0) _logger.LogInformation("Deleted {Count} expired trash entries", removed);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Trash cleanup failed");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // server is shutting down
        }
    }
}
