using System.Net;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using Google;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Download;
using Google.Apis.Services;
using Google.Apis.Upload;
using GDrive = Google.Apis.Drive.v3;

partial class GoogleDriveStore
{
    public static readonly string[] Scopes = [GDrive.DriveService.Scope.DriveFile];
    private const string FolderMime = "application/vnd.google-apps.folder";
    private const string FolderName = "UDrive storage";

    [GeneratedRegex(@"^[a-f0-9]{32}$")]
    private static partial Regex IdRegex();

    private readonly GDrive.DriveService _drive;
    private readonly ILogger<GoogleDriveStore> _logger;
    private string? _folderId;

    public GoogleDriveStore(string clientId, string clientSecret, string refreshToken, ILogger<GoogleDriveStore> logger)
    {
        var flow = new GoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
        {
            ClientSecrets = new ClientSecrets { ClientId = clientId, ClientSecret = clientSecret },
            Scopes = Scopes,
        });
        var credential = new UserCredential(flow, "udrive", new TokenResponse { RefreshToken = refreshToken });
        _drive = new GDrive.DriveService(new BaseClientService.Initializer
        {
            HttpClientInitializer = credential,
            ApplicationName = "UDrive",
        });
        _logger = logger;
    }

    public static bool IsValidId(string? id) => id != null && IdRegex().IsMatch(id);
    public static string NewId() => Guid.NewGuid().ToString("N");

    private string FolderId => _folderId ?? throw new InvalidOperationException("GoogleDriveStore is not initialized");

    public async Task InitAsync(CancellationToken ct = default)
    {
        var list = _drive.Files.List();
        list.Q = $"appProperties has {{ key='udrive' and value='root' }} and mimeType='{FolderMime}' and trashed=false";
        list.Spaces = "drive";
        list.Fields = "files(id)";
        var found = await list.ExecuteAsync(ct);
        if (found.Files is { Count: > 0 })
        {
            _folderId = found.Files[0].Id;
            _logger.LogInformation("Using Google Drive folder \"{Name}\" ({Id})", FolderName, _folderId);
            return;
        }

        var create = _drive.Files.Create(new GDrive.Data.File
        {
            Name = FolderName,
            MimeType = FolderMime,
            AppProperties = new Dictionary<string, string> { ["udrive"] = "root" },
        });
        create.Fields = "id";
        _folderId = (await create.ExecuteAsync(ct)).Id;
        _logger.LogInformation("Created Google Drive folder \"{Name}\" ({Id})", FolderName, _folderId);
    }

    public async Task<string> UploadAsync(Stream body, long length, string name, CancellationToken ct)
    {
        var content = new LengthLimitedStream(body, length);
        var request = _drive.Files.Create(new GDrive.Data.File { Name = name, Parents = [FolderId] }, content,
            "application/octet-stream");
        request.Fields = "id,size";

        var progress = await request.UploadAsync(ct);
        if (progress.Status != UploadStatus.Completed)
        {
            ct.ThrowIfCancellationRequested();
            if (progress.Exception != null) ExceptionDispatchInfo.Throw(progress.Exception);
            throw new IOException("Upload to Google Drive failed");
        }

        var file = request.ResponseBody;
        if (content.BytesRead != length || file.Size != length)
        {
            await DeleteAsync(file.Id);
            throw new DriveException("LENGTH_MISMATCH");
        }
        return file.Id;
    }

    public async Task DownloadAsync(string blobId, Stream output, (long From, long To)? range, CancellationToken ct)
    {
        var request = _drive.Files.Get(blobId);
        var progress = range is { } r
            ? await request.DownloadRangeAsync(output, new System.Net.Http.Headers.RangeHeaderValue(r.From, r.To), ct)
            : await request.DownloadAsync(output, ct);
        if (progress.Status != DownloadStatus.Completed)
        {
            ct.ThrowIfCancellationRequested();
            if (progress.Exception != null) ExceptionDispatchInfo.Throw(progress.Exception);
            throw new IOException("Download from Google Drive failed");
        }
    }

    public async Task DeleteAsync(string? blobId)
    {
        if (string.IsNullOrEmpty(blobId)) return;
        try
        {
            await _drive.Files.Delete(blobId).ExecuteAsync();
        }
        catch (GoogleApiException ex) when (ex.HttpStatusCode == HttpStatusCode.NotFound)
        {
        }
        catch (Exception ex) when (ex is GoogleApiException or HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Could not delete {BlobId} from Google Drive", blobId);
        }
    }

    [System.Diagnostics.DebuggerNonUserCode]
    private sealed class LengthLimitedStream(Stream inner, long limit) : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }

        private int Count(int read)
        {
            BytesRead += read;
            if (BytesRead > limit) throw new DriveException("LENGTH_MISMATCH");
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            Count(await inner.ReadAsync(buffer, ct));

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
