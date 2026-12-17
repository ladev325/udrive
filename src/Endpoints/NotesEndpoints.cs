using System.Security.Claims;
using static DriveEndpoints;

static class NotesEndpoints
{
    public static void MapNotesEndpoints(this IEndpointRouteBuilder app)
    {
        var n = app.MapGroup("/api/notes").RequireAuthorization().AddEndpointFilter(HandleDriveErrors);

        n.MapGet("/", async (ClaimsPrincipal user, NotesService notes) =>
            (await notes.List(UserId(user))).Select(ToDto));

        n.MapPost("/", async (NoteRequest? req, ClaimsPrincipal user, NotesService notes) =>
            ToDto(await notes.Create(UserId(user), req ?? new NoteRequest(null, null, null, null, null))));

        n.MapPatch("/{id}", async (string id, NoteRequest req, ClaimsPrincipal user, NotesService notes) =>
            ToDto(await notes.Update(UserId(user), id, req)));

        n.MapDelete("/{id}", async (string id, ClaimsPrincipal user, NotesService notes) =>
        {
            await notes.Delete(UserId(user), id);
            return Results.NoContent();
        });
    }

    private static object ToDto(Note note) => new
    {
        note.Id,
        note.Title,
        note.Body,
        note.Tags,
        note.Color,
        note.Pinned,
        note.CreatedAt,
        note.UpdatedAt,
    };
}
