using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Control.Core.DTOs.Auth;
using Control.Core.DTOs.MobileDevices;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.Interfaces;
using Control.Core.MobileDevices;
using Control.Infrastructure.Data;
using Control.Shared.Constants;
using Control.Shared.Settings;

namespace Control.Infrastructure.Auth;

public sealed class MobileAuthService : IMobileAuthService
{
    private const int SessionWriteAttempts = 3;
    private const string KeyHashIndex = "IX_MobileDevices_KeyHash";
    private static readonly TimeSpan LastSeenPrecision = TimeSpan.FromMinutes(1);

    private readonly ControlDbContext _context;
    private readonly UserManager<User> _userManager;
    private readonly IJwtTokenService _tokenService;
    private readonly JwtSettings _jwtSettings;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MobileAuthService> _logger;

    public MobileAuthService(
        ControlDbContext context,
        UserManager<User> userManager,
        IJwtTokenService tokenService,
        IOptions<JwtSettings> jwtSettings,
        TimeProvider timeProvider,
        ILogger<MobileAuthService> logger)
    {
        _context = context;
        _userManager = userManager;
        _tokenService = tokenService;
        _jwtSettings = jwtSettings.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    public async Task<MobileLoginResult> LoginAsync(MobileLoginRequestDto request, CancellationToken ct)
    {
        var user = await _userManager.FindByNameAsync(request.Login);
        if (user == null || !await _userManager.CheckPasswordAsync(user, request.Password))
            return new MobileLoginResult(MobileLoginStatus.InvalidCredentials);
        if (!user.IsActive)
            return new MobileLoginResult(MobileLoginStatus.Inactive);
        if (!IsAllowedRole(user.Role))
            return new MobileLoginResult(MobileLoginStatus.RoleNotAllowed);

        var keyHash = MobileDeviceKey.Hash(request.DeviceKey);
        var strategy = _context.Database.CreateExecutionStrategy();
        for (var attempt = 1; attempt <= SessionWriteAttempts; attempt++)
        {
            try
            {
                var write = await strategy.ExecuteAsync(() => WriteSessionAsync(user, keyHash, request, ct));
                if (write == null)
                    continue;
                if (write.UserChanged)
                    return new MobileLoginResult(MobileLoginStatus.InvalidCredentials);

                // Токен — только после commit и с той сессией, которую записал этот вход.
                return new MobileLoginResult(
                    MobileLoginStatus.Success,
                    BuildSession(write.Status, user, write.DeviceId, write.SessionId));
            }
            catch (DbUpdateException ex) when (attempt < SessionWriteAttempts && IsDuplicateKey(ex))
            {
                // Параллельный первый вход уже вставил устройство — повторяем как обновление.
                _context.ChangeTracker.Clear();
            }
        }

        throw new InvalidOperationException("Не удалось записать сессию мобильного устройства");
    }

    /// <summary>null — устройство изменилось между шагами, нужна ещё одна попытка.</summary>
    private async Task<SessionWrite?> WriteSessionAsync(
        User user, string keyHash, MobileLoginRequestDto request, CancellationToken ct)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(ct);

        // Порядок блокировок «сотрудник → устройство». FOR SHARE ждёт незавершённую правку
        // сотрудника: вход со старым паролем не должен записать сессию после её отзыва.
        var locked = (await _context.Users
                .FromSqlInterpolated($"""SELECT * FROM "Users" WHERE "Id" = {user.Id} FOR SHARE""")
                .AsNoTracking()
                .ToListAsync(ct))
            .SingleOrDefault();
        if (locked == null
            || !locked.IsActive
            || locked.Role != user.Role
            || locked.SecurityStamp != user.SecurityStamp
            || string.IsNullOrWhiteSpace(locked.UserName))
        {
            return SessionWrite.Rejected;
        }

        var sessionId = Guid.NewGuid();
        var now = UtcNow;
        var osVersion = MobileDeviceText.Normalize(request.OsVersion, MobileDevice.VersionMaxLength);
        var appVersion = MobileDeviceText.Normalize(request.AppVersion, MobileDevice.VersionMaxLength);

        var updated = await _context.MobileDevices
            .Where(d => d.KeyHash == keyHash && d.Status != MobileDeviceStatus.Blocked)
            .ExecuteUpdateAsync(s => s
                .SetProperty(d => d.SessionId, sessionId)
                .SetProperty(d => d.LastUserId, user.Id)
                .SetProperty(d => d.SignedInAt, now)
                .SetProperty(d => d.LastSeenAt, now)
                .SetProperty(d => d.OsVersion, osVersion)
                .SetProperty(d => d.AppVersion, appVersion), ct);

        var device = await _context.MobileDevices.AsNoTracking()
            .Where(d => d.KeyHash == keyHash)
            .Select(d => new { d.Id, d.Status })
            .SingleOrDefaultAsync(ct);

        if (updated == 1)
        {
            await transaction.CommitAsync(ct);
            return new SessionWrite(device!.Status, device.Id, sessionId);
        }

        if (device != null)
            return device.Status == MobileDeviceStatus.Blocked
                ? new SessionWrite(MobileDeviceStatus.Blocked, device.Id, sessionId)
                : null;

        var created = new MobileDevice
        {
            Id = Guid.NewGuid(),
            KeyHash = keyHash,
            Name = MobileDeviceText.Normalize(request.Name, MobileDevice.NameMaxLength),
            Model = MobileDeviceText.Normalize(request.Model, MobileDevice.NameMaxLength),
            OsVersion = osVersion,
            AppVersion = appVersion,
            Status = MobileDeviceStatus.Pending,
            RequestedById = user.Id,
            CreatedAt = now,
            LastUserId = user.Id,
            SignedInAt = now,
            SessionId = sessionId,
            LastSeenAt = now
        };
        _context.MobileDevices.Add(created);
        await _context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new SessionWrite(created.Status, created.Id, sessionId);
    }

    public async Task<MobileSessionDto?> GetTokenAsync(string? deviceKey, string? appVersion, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(deviceKey))
            return null;

        var keyHash = MobileDeviceKey.Hash(deviceKey);
        var device = await _context.MobileDevices.AsNoTracking()
            .Include(d => d.LastUser)
            .SingleOrDefaultAsync(d => d.KeyHash == keyHash, ct);
        if (device == null)
            return null;
        if (device.Status == MobileDeviceStatus.Blocked)
            return new MobileSessionDto { Status = MobileDeviceStatus.Blocked };
        if (device.SessionId is not { } sessionId)
            return null;

        var user = device.LastUser;
        if (!user.IsActive || string.IsNullOrWhiteSpace(user.UserName) || !IsAllowedRole(user.Role))
        {
            // Условие по SessionId: не задеть сессию нового входа.
            await _context.MobileDevices
                .Where(d => d.Id == device.Id && d.SessionId == sessionId)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.SessionId, (Guid?)null), ct);
            return null;
        }

        await TouchAsync(device, appVersion, ct);
        return BuildSession(device.Status, user, device.Id, sessionId);
    }

    public async Task LogoutAsync(string? deviceKey, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(deviceKey))
            return;

        var keyHash = MobileDeviceKey.Hash(deviceKey);
        await _context.MobileDevices
            .Where(d => d.KeyHash == keyHash)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.SessionId, (Guid?)null), ct);
    }

    public async Task<bool> ValidateSessionAsync(Guid deviceId, Guid sessionId, CancellationToken ct)
    {
        var device = await _context.MobileDevices.AsNoTracking()
            .Where(d => d.Id == deviceId)
            .Select(d => new { d.Status, d.SessionId, d.LastSeenAt })
            .SingleOrDefaultAsync(ct);
        if (device == null || device.Status != MobileDeviceStatus.Approved || device.SessionId != sessionId)
            return false;

        var now = UtcNow;
        var stale = now - LastSeenPrecision;
        if (device.LastSeenAt <= stale)
        {
            // Отметка активности вспомогательная: сбой записи не должен отклонять запрос.
            try
            {
                await _context.MobileDevices
                    .Where(d => d.Id == deviceId
                        && d.Status != MobileDeviceStatus.Blocked
                        && d.LastSeenAt <= stale)
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.LastSeenAt, now), ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Не удалось обновить LastSeenAt мобильного устройства {DeviceId}", deviceId);
            }
        }

        return true;
    }

    private async Task TouchAsync(MobileDevice device, string? appVersion, CancellationToken ct)
    {
        var devices = _context.MobileDevices
            .Where(d => d.Id == device.Id && d.Status != MobileDeviceStatus.Blocked);

        var version = MobileDeviceText.Normalize(appVersion, MobileDevice.VersionMaxLength);
        if (version.Length > 0 && version != device.AppVersion)
            await devices.ExecuteUpdateAsync(s => s.SetProperty(d => d.AppVersion, version), ct);

        var now = UtcNow;
        var stale = now - LastSeenPrecision;
        if (device.LastSeenAt <= stale)
        {
            await devices
                .Where(d => d.LastSeenAt <= stale)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.LastSeenAt, now), ct);
        }
    }

    /// <summary>Токен — только одобренному устройству; профиль — также ожидающему.</summary>
    private MobileSessionDto BuildSession(MobileDeviceStatus status, User user, Guid deviceId, Guid sessionId)
    {
        var session = new MobileSessionDto { Status = status };
        if (status == MobileDeviceStatus.Blocked)
            return session;

        session.User = UserProfileDto.From(user);
        if (status == MobileDeviceStatus.Approved)
        {
            session.AccessToken = _tokenService.GenerateAccessToken(user, new[]
            {
                new Claim(MobileDeviceClaims.DeviceId, deviceId.ToString()),
                new Claim(MobileDeviceClaims.SessionId, sessionId.ToString())
            });
            session.ExpiresAt = UtcNow.AddMinutes(_jwtSettings.ExpirationMinutes);
        }

        return session;
    }

    private static bool IsAllowedRole(UserRole role) => role is UserRole.Adjuster or UserRole.ShiftLead;

    private static bool IsDuplicateKey(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: KeyHashIndex
        };

    private sealed record SessionWrite(
        MobileDeviceStatus Status, Guid DeviceId, Guid SessionId, bool UserChanged = false)
    {
        public static readonly SessionWrite Rejected = new(default, default, default, UserChanged: true);
    }
}
