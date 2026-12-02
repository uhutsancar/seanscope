using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Terminal.Contracts.Identity;

namespace Terminal.Modules.Workspace;

internal static class WorkspaceEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var bodyLimit = new RequestSizeLimitAttribute(Limits.RequestBodyMaxBytes);
        var workspaces = endpoints.MapGroup("/api/workspaces").RequireAuthorization();
        workspaces.MapGet("/", ListAsync);
        workspaces.MapGet("/{id:guid}", GetAsync);
        workspaces.MapPost("/", CreateAsync).WithMetadata(bodyLimit);
        workspaces.MapPut("/{id:guid}", UpdateAsync).WithMetadata(bodyLimit);
        workspaces.MapDelete("/{id:guid}", DeleteAsync);
    }

    private static async Task<IResult> ListAsync(
        ClaimsPrincipal user,
        WorkspaceDb db,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        await DefaultResources.EnsureAsync(db, userId, time, cancellationToken);
        var workspaces = await db.Workspaces.AsNoTracking()
            .Where(w => w.UserId == userId)
            .OrderBy(w => w.Position).ThenBy(w => w.Id)
            .Take(Limits.WorkspacesPerUser)
            .Select(w => new WorkspaceSummary(w.Id, w.Name, w.Position, w.Version, w.UpdatedAt))
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(workspaces);
    }

    private static async Task<IResult> GetAsync(Guid id, ClaimsPrincipal user, WorkspaceDb db, CancellationToken cancellationToken)
    {
        var workspace = await FindAsync(db, id, user.GetUserId(), cancellationToken);
        return workspace is null ? Problems.NotFound() : TypedResults.Ok(workspace);
    }

    private static async Task<IResult> CreateAsync(
        NameRequest request,
        ClaimsPrincipal user,
        WorkspaceDb db,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (RequestRules.NormalizeName(request.Name) is not { } name)
        {
            return RequestRules.InvalidName();
        }

        var userId = user.GetUserId();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await AdvisoryLock.ForUserAsync(db, userId, cancellationToken);
        var owned = db.Workspaces.Where(w => w.UserId == userId);
        if (await owned.CountAsync(cancellationToken) >= Limits.WorkspacesPerUser)
        {
            return Problems.Invalid(RequestRules.NameField, $"En fazla {Limits.WorkspacesPerUser} çalışma alanı açılabilir.");
        }

        var position = (await owned.MaxAsync(w => (int?)w.Position, cancellationToken) ?? -1) + 1;
        var workspace = DefaultResources.NewWorkspace(userId, name, position, time.GetUtcNow());
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.Created($"/api/workspaces/{workspace.Id}", ToResponse(workspace));
    }

    private static async Task<IResult> UpdateAsync(
        Guid id,
        UpdateWorkspaceRequest request,
        HttpRequest httpRequest,
        ClaimsPrincipal user,
        WorkspaceDb db,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!RequestRules.TryReadIfMatch(httpRequest, out var expectedVersion, out var ifMatchPresent))
        {
            return ifMatchPresent
                ? Problems.Invalid("If-Match", "If-Match başlığı bir sürüm numarası olmalı.")
                : Problems.VersionRequired();
        }

        if (FindUpdateError(request, out var change) is { } error)
        {
            return error;
        }

        var userId = user.GetUserId();
        // The row stays locked by this transaction until the response is read, so it reports this write's version.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var updated = await ApplyAsync(db, id, userId, expectedVersion, change, time.GetUtcNow(), cancellationToken);
        var current = await FindAsync(db, id, userId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (current is null)
        {
            return Problems.NotFound();
        }

        return updated ? TypedResults.Ok(current) : Problems.VersionConflict(current);
    }

    private static async Task<IResult> DeleteAsync(Guid id, ClaimsPrincipal user, WorkspaceDb db, CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await AdvisoryLock.ForUserAsync(db, userId, cancellationToken);
        var owned = db.Workspaces.Where(w => w.UserId == userId);
        if (!await owned.AnyAsync(w => w.Id == id, cancellationToken))
        {
            return Problems.NotFound();
        }

        if (await owned.CountAsync(cancellationToken) == 1)
        {
            return Problems.Invalid("id", "Son çalışma alanı silinemez.");
        }

        await owned.Where(w => w.Id == id).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static IResult? FindUpdateError(UpdateWorkspaceRequest request, out WorkspaceChange change)
    {
        change = default;
        string? name = null;
        if (request.Name is not null && (name = RequestRules.NormalizeName(request.Name)) is null)
        {
            return RequestRules.InvalidName();
        }

        string? layout = null;
        if (request.Layout.ValueKind != JsonValueKind.Undefined)
        {
            var schemaVersion = request.LayoutSchemaVersion ?? 0;
            if (LayoutValidator.FindError(schemaVersion, request.Layout) is { } layoutError)
            {
                return Problems.Invalid("layout", layoutError);
            }

            layout = request.Layout.GetRawText();
        }

        if (name is null && layout is null)
        {
            return Problems.Invalid(RequestRules.NameField, "Değiştirilecek bir alan gönderilmedi.");
        }

        change = new WorkspaceChange(name, layout, request.LayoutSchemaVersion ?? 0);
        return null;
    }

    private static async Task<bool> ApplyAsync(
        WorkspaceDb db,
        Guid id,
        Guid userId,
        long expectedVersion,
        WorkspaceChange change,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var rows = await db.Workspaces
            .Where(w => w.Id == id && w.UserId == userId && w.Version == expectedVersion)
            .ExecuteUpdateAsync(
                set =>
                {
                    set.SetProperty(w => w.Version, w => w.Version + 1).SetProperty(w => w.UpdatedAt, now);
                    if (change.Name is not null)
                    {
                        set.SetProperty(w => w.Name, change.Name);
                    }

                    if (change.Layout is not null)
                    {
                        set.SetProperty(w => w.Layout, change.Layout)
                            .SetProperty(w => w.LayoutSchemaVersion, change.LayoutSchemaVersion);
                    }
                },
                cancellationToken);
        return rows == 1;
    }

    private static async Task<WorkspaceResponse?> FindAsync(WorkspaceDb db, Guid id, Guid userId, CancellationToken cancellationToken)
    {
        var workspace = await db.Workspaces.AsNoTracking()
            .FirstOrDefaultAsync(w => w.Id == id && w.UserId == userId, cancellationToken);
        return workspace is null ? null : ToResponse(workspace);
    }

    private static WorkspaceResponse ToResponse(UserWorkspace workspace) => new(
        workspace.Id,
        workspace.Name,
        workspace.Position,
        workspace.LayoutSchemaVersion,
        workspace.Layout is null ? null : JsonSerializer.Deserialize<JsonElement>(workspace.Layout),
        workspace.Version,
        workspace.UpdatedAt);

    private readonly record struct WorkspaceChange(string? Name, string? Layout, int LayoutSchemaVersion);
}
