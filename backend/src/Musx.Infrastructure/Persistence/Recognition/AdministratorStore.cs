using Microsoft.EntityFrameworkCore;

namespace Musx.Infrastructure.Persistence.Recognition;

public sealed class AdministratorStore
{
    private readonly AppDbContext database;
    private readonly TimeProvider clock;

    public AdministratorStore(AppDbContext database, TimeProvider clock)
    {
        this.database = database;
        this.clock = clock;
    }

    public Task<Guid?> GrantIdAsync(Guid userId, CancellationToken cancellationToken) =>
        database.Database.SqlQuery<Guid?>($"""
            SELECT grant_id AS "Value" FROM recognition.administrators WHERE user_id = {userId}
            """).SingleOrDefaultAsync(cancellationToken);

    public Task GrantAsync(Guid userId, CancellationToken cancellationToken) =>
        database.Database.ExecuteSqlAsync($"""
            INSERT INTO recognition.administrators (user_id) VALUES ({userId}) ON CONFLICT DO NOTHING
            """, cancellationToken);

    public Task RevokeAsync(Guid userId, CancellationToken cancellationToken) =>
        database.Database.ExecuteSqlAsync($"""
            DELETE FROM recognition.administrators WHERE user_id = {userId}
            """, cancellationToken);

    public Task<bool> AccountExistsAsync(Guid userId, CancellationToken cancellationToken) =>
        database.Accounts.AnyAsync(account => account.UserId == userId, cancellationToken);

    public Task<Guid?> RevisionAsync(string trackId, CancellationToken cancellationToken) =>
        database.Database.SqlQuery<Guid?>($"""
            SELECT revision AS "Value" FROM recognition.contents JOIN catalog.visible USING (track_id)
            WHERE track_id = {trackId}
            """).SingleOrDefaultAsync(cancellationToken);

    public Task<bool> IsCurrentAsync(Guid userId, Guid grantId, string sessionHash, CancellationToken cancellationToken) =>
        database.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT FROM recognition.administrators a JOIN "DeviceSessions" s ON s."UserId" = a.user_id
                WHERE a.user_id = {userId} AND a.grant_id = {grantId}
                    AND s."TokenHash" = {sessionHash} AND s."ExpiresAt" > {clock.GetUtcNow()}
            ) AS "Value"
            """).SingleAsync(cancellationToken);
}
