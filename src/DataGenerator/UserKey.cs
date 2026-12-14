namespace DataGenerator;

/// <summary>
/// GlobalUserId = TenantId x 10^10 + UserId (ADR-001). The ONLY code that builds or splits it.
/// Moves to the shared /Core project when that project is created (session 10).
/// </summary>
public static class UserKey
{
    public const long Multiplier = 10_000_000_000;
    public const long MaxUserId = Multiplier - 1;     // CK_User_UserIdRange: 1 .. 9,999,999,999
    public const int MaxTenantId = 922_336;           // system-wide limit (stakeholders.typeKey, ADR-004)

    public static long Build(int tenantId, long userId)
    {
        if (tenantId is < 1 or > MaxTenantId)
            throw new ArgumentOutOfRangeException(nameof(tenantId), tenantId, $"TenantId must be 1..{MaxTenantId}.");
        if (userId is < 1 or > MaxUserId)
            throw new ArgumentOutOfRangeException(nameof(userId), userId, $"UserId must be 1..{MaxUserId}.");
        return tenantId * Multiplier + userId;
    }

    public static int TenantIdOf(long globalUserId) => (int)(globalUserId / Multiplier);

    public static long UserIdOf(long globalUserId) => globalUserId % Multiplier;
}