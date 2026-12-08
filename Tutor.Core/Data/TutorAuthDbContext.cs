using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using MindAttic.Authentication.Data;
using MindAttic.Authentication.Entities;
using MindAttic.Vault.Databases;

namespace Tutor.Core.Data;

/// <summary>
/// Tutor's FIRST SQL database — auth only. Dedicated, EF-migration-managed context for the
/// MindAttic.Authentication identity tables (the isolated <c>auth</c> schema). Course content and
/// per-user progress stay in JSON; only identity moves to SQL Server. Mirrors the StreetSamurai/Ideas
/// adoption pattern.
/// </summary>
public sealed class TutorAuthDbContext(DbContextOptions<TutorAuthDbContext> options)
    : DbContext(options), IAuthDataContext
{
    public DbSet<AuthUser>               AuthUsers               => Set<AuthUser>();
    public DbSet<AuthUserMfa>            AuthUserMfa             => Set<AuthUserMfa>();
    public DbSet<AuthRecoveryCode>       AuthRecoveryCodes       => Set<AuthRecoveryCode>();
    public DbSet<AuthSession>            AuthSessions            => Set<AuthSession>();
    public DbSet<AuthLoginThrottle>      AuthLoginThrottles      => Set<AuthLoginThrottle>();
    public DbSet<AuthAuditLog>           AuthAuditLog            => Set<AuthAuditLog>();
    public DbSet<AuthPasswordHistory>    AuthPasswordHistory     => Set<AuthPasswordHistory>();
    public DbSet<AuthPasswordResetToken> AuthPasswordResetTokens => Set<AuthPasswordResetToken>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        b.ApplyMindAtticAuthConfiguration();   // all 8 tables in the 'auth' schema
    }
}

/// <summary>Design-time factory so <c>dotnet ef migrations add … --context TutorAuthDbContext</c> works.</summary>
public sealed class TutorAuthDbContextFactory : IDesignTimeDbContextFactory<TutorAuthDbContext>
{
    /// <summary>The MindAttic Vault Databases entry of the sign-in database (login <c>app_tutor</c> on mindattic-01).</summary>
    public const string VaultEntry = "TutorAuth";

    private const string ApplicationName = "Tutor";

    /// <summary>
    /// The sign-in database when nothing else is configured: the Vault Databases entry <see cref="VaultEntry"/>
    /// (<c>%APPDATA%\MindAttic\Databases\providers.json</c>, server mindattic-01, password sealed in the entry's
    /// <c>passwordFile</c>). There is no LocalDB fallback (TUT-T322): a missing entry throws, naming what to add.
    /// A host that runs elsewhere still gets its own connection string through <c>ConnectionStrings:TutorAuth</c>
    /// or the <c>ConnectionStrings__TutorAuth</c> environment variable, which win over this.
    /// </summary>
    public static string DefaultConnectionString
    {
        get
        {
            var resolved = DatabaseRegistry.Default.Resolve(VaultEntry, ApplicationName);
            if (string.IsNullOrWhiteSpace(resolved))
                throw new InvalidOperationException(
                    $"No connection string for Tutor's sign-in database: add the Databases entry '{VaultEntry}' to the MindAttic Vault " +
                    $"(%APPDATA%\\MindAttic\\Databases\\providers.json, server mindattic-01) or set ConnectionStrings__TutorAuth.");
            return resolved.TrimEnd(';') + ";MultipleActiveResultSets=True;Connect Timeout=60;";
        }
    }

    public TutorAuthDbContext CreateDbContext(string[] args)
    {
        var conn = Environment.GetEnvironmentVariable("ConnectionStrings__TutorAuth")
                   ?? DefaultConnectionString;
        var options = new DbContextOptionsBuilder<TutorAuthDbContext>().UseSqlServer(conn, sql => sql.EnableRetryOnFailure()).Options;
        return new TutorAuthDbContext(options);
    }
}
