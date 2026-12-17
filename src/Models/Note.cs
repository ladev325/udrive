using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

class Note
{
    [BsonId]
    public string Id { get; set; } = "";

    [BsonRepresentation(BsonType.ObjectId)]
    public string UserId { get; set; } = "";

    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public List<string> Tags { get; set; } = [];
    public string Color { get; set; } = "cyan";
    public bool Pinned { get; set; }
    public long CreatedAt { get; set; }
    public long UpdatedAt { get; set; }
}
