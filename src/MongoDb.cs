using MongoDB.Bson.Serialization.Conventions;
using MongoDB.Driver;

class MongoDb
{
    public static readonly Collation CaseInsensitive = new("en", strength: CollationStrength.Secondary);

    static MongoDb()
    {
        ConventionRegistry.Register("udrive", new ConventionPack
        {
            new CamelCaseElementNameConvention(),
            new IgnoreExtraElementsConvention(true),
        }, _ => true);
    }

    public IMongoCollection<User> Users { get; }
    public IMongoCollection<DriveItem> DriveItems { get; }
    public IMongoCollection<Note> Notes { get; }

    public MongoDb(IMongoDatabase database)
    {
        Users = database.GetCollection<User>("users");
        DriveItems = database.GetCollection<DriveItem>("driveItems");
        Notes = database.GetCollection<Note>("notes");
    }

    public async Task CreateIndexes()
    {
        await Users.Indexes.CreateManyAsync([
            new CreateIndexModel<User>(Builders<User>.IndexKeys.Ascending(u => u.Email),
                new CreateIndexOptions { Unique = true, Name = "email_unique" }),
            new CreateIndexModel<User>(Builders<User>.IndexKeys.Ascending(u => u.Username),
                new CreateIndexOptions { Unique = true, Name = "username_unique", Collation = CaseInsensitive }),
        ]);

        var keys = Builders<DriveItem>.IndexKeys;
        await DriveItems.Indexes.CreateManyAsync([
            new CreateIndexModel<DriveItem>(keys.Ascending(i => i.UserId).Ascending(i => i.Space).Ascending(i => i.ParentId)),
            new CreateIndexModel<DriveItem>(keys.Ascending(i => i.UserId).Ascending(i => i.TrashedAt)),
            new CreateIndexModel<DriveItem>(keys.Ascending(i => i.IsTrashRoot).Ascending(i => i.TrashedAt)),
        ]);

        await Notes.Indexes.CreateOneAsync(
            new CreateIndexModel<Note>(Builders<Note>.IndexKeys.Ascending(n => n.UserId).Descending(n => n.UpdatedAt)));
    }
}
