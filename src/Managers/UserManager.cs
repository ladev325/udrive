using Microsoft.AspNetCore.Identity;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Text.RegularExpressions;

// Error codes are sent to the frontend as-is and translated there.
class AuthException : Exception
{
    public string Code { get; }
    public AuthException(string code) : base(code) { Code = code; }
}

partial class UserManager
{
    public const int MinPasswordLength = 8;
    public const int MaxPasswordLength = 256;

    [GeneratedRegex(@"^[a-zA-Z0-9_-]{3,32}$")]
    private static partial Regex UsernameRegex();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]{2,}$")]
    private static partial Regex EmailRegex();

    private readonly MongoDb _db;
    private readonly IPasswordHasher<User> _hasher;
    public UserManager(MongoDb db, IPasswordHasher<User> hasher)
    {
        _db = db;
        _hasher = hasher;
    }

    public static string NormalizeEmail(string? email) => (email ?? "").Trim().ToLowerInvariant();

    public static bool IsValidUsername(string? username) => username != null && UsernameRegex().IsMatch(username);

    public async Task<User> CreateUser(string? username, string? email, string? password)
    {
        string cleanUsername = (username ?? "").Trim();
        string cleanEmail = NormalizeEmail(email);
        password ??= "";

        if (!IsValidUsername(cleanUsername)) throw new AuthException("INVALID_USERNAME");
        if (cleanEmail.Length > 256 || !EmailRegex().IsMatch(cleanEmail)) throw new AuthException("INVALID_EMAIL");
        if (password.Length < MinPasswordLength) throw new AuthException("PASSWORD_SHORT");
        if (password.Length > MaxPasswordLength) throw new AuthException("PASSWORD_LONG");

        if (await _db.Users.Find(u => u.Username == cleanUsername, new FindOptions { Collation = MongoDb.CaseInsensitive }).AnyAsync())
            throw new AuthException("USERNAME_TAKEN");
        if (await _db.Users.Find(u => u.Email == cleanEmail).AnyAsync())
            throw new AuthException("EMAIL_TAKEN");

        var user = new User
        {
            Id = ObjectId.GenerateNewId().ToString(), Username = cleanUsername, Email = cleanEmail, CreatedAt = DateTime.UtcNow,
        };
        user.PasswordHash = _hasher.HashPassword(user, password);

        try
        {
            await _db.Users.InsertOneAsync(user);
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            // Lost a race against a concurrent signup with the same email/username.
            throw new AuthException(ex.WriteError.Message.Contains("username_unique") ? "USERNAME_TAKEN" : "EMAIL_TAKEN");
        }
        return user;
    }

    public async Task<User?> ValidateUser(string? email, string? password)
    {
        string cleanEmail = NormalizeEmail(email);
        password ??= "";
        var user = await _db.Users.Find(u => u.Email == cleanEmail).FirstOrDefaultAsync();
        if (user == null || password.Length > MaxPasswordLength)
            return null;

        var result = _hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (result == PasswordVerificationResult.Failed) return null;
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = _hasher.HashPassword(user, password);
            await _db.Users.UpdateOneAsync(u => u.Id == user.Id, Builders<User>.Update.Set(u => u.PasswordHash, user.PasswordHash));
        }
        return user;
    }

    public async Task<User?> FindById(string? id) =>
        ObjectId.TryParse(id, out _) ? await _db.Users.Find(u => u.Id == id).FirstOrDefaultAsync() : null;
}
