using MongoDB.Driver;

record NoteRequest(string? Title, string? Body, string[]? Tags, string? Color, bool? Pinned);

class NotesService
{
    private const int MaxTitleLength = 200;
    private const int MaxBodyLength = 100_000;
    private const int MaxTags = 20;
    private const int MaxTagLength = 24;
    private const int MaxNotesPerUser = 2000;
    private static readonly string[] Colors = ["cyan", "violet", "amber", "green", "rose"];

    private readonly MongoDb _db;

    public NotesService(MongoDb db)
    {
        _db = db;
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public Task<List<Note>> List(string userId) =>
        _db.Notes.Find(n => n.UserId == userId).SortByDescending(n => n.UpdatedAt).ToListAsync();

    public async Task<Note> Create(string userId, NoteRequest req)
    {
        if (await _db.Notes.CountDocumentsAsync(n => n.UserId == userId) >= MaxNotesPerUser)
            throw new DriveException("TOO_MANY_NOTES", 409);

        long now = Now();
        var note = new Note { Id = GoogleDriveStore.NewId(), UserId = userId, CreatedAt = now, UpdatedAt = now };
        Apply(note, req);
        await _db.Notes.InsertOneAsync(note);
        return note;
    }

    public async Task<Note> Update(string userId, string id, NoteRequest req)
    {
        var note = await Find(userId, id);
        Apply(note, req);
        note.UpdatedAt = Now();
        await _db.Notes.ReplaceOneAsync(n => n.Id == note.Id && n.UserId == userId, note);
        return note;
    }

    public async Task Delete(string userId, string id)
    {
        if (!GoogleDriveStore.IsValidId(id)) throw new DriveException("NOT_FOUND", 404);
        var result = await _db.Notes.DeleteOneAsync(n => n.Id == id && n.UserId == userId);
        if (result.DeletedCount == 0) throw new DriveException("NOT_FOUND", 404);
    }

    private async Task<Note> Find(string userId, string id)
    {
        if (!GoogleDriveStore.IsValidId(id)) throw new DriveException("NOT_FOUND", 404);
        return await _db.Notes.Find(n => n.Id == id && n.UserId == userId).FirstOrDefaultAsync()
               ?? throw new DriveException("NOT_FOUND", 404);
    }

    private static void Apply(Note note, NoteRequest req)
    {
        if (req.Title != null)
        {
            if (req.Title.Length > MaxTitleLength) throw new DriveException("INVALID_NOTE");
            note.Title = req.Title;
        }
        if (req.Body != null)
        {
            if (req.Body.Length > MaxBodyLength) throw new DriveException("INVALID_NOTE");
            note.Body = req.Body;
        }
        if (req.Tags != null)
        {
            var tags = req.Tags.Select(t => t?.Trim() ?? "").ToList();
            if (tags.Count > MaxTags || tags.Any(t => t.Length is 0 or > MaxTagLength))
                throw new DriveException("INVALID_NOTE");
            note.Tags = tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        if (req.Color != null)
        {
            if (!Colors.Contains(req.Color)) throw new DriveException("INVALID_NOTE");
            note.Color = req.Color;
        }
        if (req.Pinned is { } pinned) note.Pinned = pinned;
    }
}
