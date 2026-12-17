using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

// A file or folder in a user's drive.
class DriveItem
{
    [BsonId]
    public string Id { get; set; } = "";

    [BsonRepresentation(BsonType.ObjectId)]
    public string UserId { get; set; } = "";

    // "files" = the normal drive (folders, files, photos), "vault" = files encrypted in the browser.
    public string Space { get; set; } = DriveSpaces.Files;

    // null = in the root folder.
    public string? ParentId { get; set; }

    public bool IsFolder { get; set; }

    // Empty for vault files: their real name is inside Secret.
    public string Name { get; set; } = "";

    public long Size { get; set; }

    public string Mime { get; set; } = "application/octet-stream";

    // Unix milliseconds (what the frontend uses).
    public long CreatedAt { get; set; }
    public long ModifiedAt { get; set; }

    // In the user's favorites ("Saved" tab). Files only.
    public bool IsSaved { get; set; }

    // Set on everything that is in the trash. IsTrashRoot marks the item the user actually deleted;
    // its descendants share the trash state and come back with it on restore.
    public long? TrashedAt { get; set; }
    public bool IsTrashRoot { get; set; }

    // Vault only: encrypted { name, mime, size } made by the browser.
    public string? Secret { get; set; }

    public string? BlobId { get; set; }
}

static class DriveSpaces
{
    public const string Files = "files";
    public const string Vault = "vault";
}
