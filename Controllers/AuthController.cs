using ConnectBackend.Dtos;
using ConnectBackend.Models;
using ConnectBackend.Repositories.Interfaces;
using ConnectBackend.Services;
using Microsoft.AspNetCore.Mvc;

namespace ConnectBackend.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuthController : ControllerBase
{
    private readonly IUserRepository _userRepository;
    private readonly IVehicleRepository _vehicleRepository;
    private readonly IJwtTokenService _jwtTokenService;
    private readonly IBigQueryService _bqService;
    private readonly ILogger<AuthController> _logger;

    public AuthController(
        IUserRepository userRepository,
        IVehicleRepository vehicleRepository,
        IJwtTokenService jwtTokenService,
        IBigQueryService bqService,
        ILogger<AuthController> logger)
    {
        _userRepository = userRepository;
        _vehicleRepository = vehicleRepository;
        _jwtTokenService = jwtTokenService;
        _bqService = bqService;
        _logger = logger;
    }

    [HttpPost("google-login")]
    public async Task<IActionResult> GoogleLogin([FromBody] GoogleLoginRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Email))
        {
            return BadRequest(new { error = "Email is required." });
        }

        string uid = !string.IsNullOrWhiteSpace(request.FirebaseUid)
            ? request.FirebaseUid
            : "firebase-" + Guid.NewGuid().ToString("N")[..12];

        string email = request.Email.Trim().ToLowerInvariant();
        string fullName = request.DisplayName ?? "EV Driver";

        // Parse first & last name
        var nameParts = fullName.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        string firstName = nameParts.Length > 0 ? nameParts[0] : (string.IsNullOrWhiteSpace(fullName) ? "EV Driver" : fullName);
        string lastName = nameParts.Length > 1 ? nameParts[1] : "";

        var userToSave = new User
        {
            FirebaseUid = uid,
            Email = email,
            FirstName = firstName,
            LastName = lastName,
            ProfileImageUrl = request.PhotoUrl,
            MobileNumber = "+91 98765 43210",
            Status = "ACTIVE",
            IsEmailVerified = true
        };

        var savedUser = await _userRepository.UpsertUserAsync(userToSave);

        // Fetch or create default vehicle for user
        var vehicle = await _vehicleRepository.GetByUserIdAsync(savedUser.UserId);
        if (vehicle == null)
        {
            vehicle = new Vehicle
            {
                UserId = savedUser.UserId,
                RegistrationNumber = savedUser.UserId == 1 ? "TN 38 EV 8899" : $"TN 38 EV {8899 + savedUser.UserId}",
                VIN = "MAT" + Guid.NewGuid().ToString("N")[..14].ToUpper(),
                Color = "Teal Blue",
                IsElectric = true,
                Status = "ACTIVE"
            };
            vehicle = await _vehicleRepository.UpsertVehicleAsync(vehicle);
        }

        // Persist user profile & vehicle directly to BigQuery connectdb synchronously
        try
        {
            await _bqService.InsertOrUpdateUserAsync(savedUser);
            if (vehicle != null)
            {
                await _bqService.InsertOrUpdateVehicleAsync(vehicle);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "BigQuery sync error for user {UserId}", savedUser.UserId);
        }

        string jwtToken = _jwtTokenService.GenerateToken(savedUser);

        string displayModel = !string.IsNullOrEmpty(vehicle.ModelName) 
            ? $"{vehicle.ManufacturerName} {vehicle.ModelName}" 
            : "Tata Nexon.ev";

        var response = new AuthResponseDto(
            Success: true,
            Token: jwtToken,
            User: new UserDto(
                savedUser.UserId.ToString(),
                savedUser.FirebaseUid,
                savedUser.Email ?? "",
                $"{savedUser.FirstName} {savedUser.LastName}".Trim(),
                savedUser.MobileNumber,
                "EV_OWNER",
                savedUser.ProfileImageUrl,
                savedUser.UserId
            ),
            Vehicle: new VehicleDto(
                vehicle.RegistrationNumber,
                displayModel,
                (double)(vehicle.BatteryCapacityKwh ?? 45.0m),
                "CCS2 (DC Fast)",
                (int)(vehicle.RangeKm ?? 465.0m),
                true
            )
        );

        _logger.LogInformation("User {Email} logged in successfully with UserId: {UserId}", email, savedUser.UserId);
        return Ok(response);
    }

    [HttpPost("update-profile")]
    public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfileRequest request)
    {
        if (request.UserId <= 0) return BadRequest(new { error = "Valid UserId is required." });

        var nameParts = (request.DisplayName ?? "EV Driver").Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        string fName = nameParts.Length > 0 ? nameParts[0] : "EV Driver";
        string lName = nameParts.Length > 1 ? nameParts[1] : "";
        string statusDesc = request.StatusDescription?.Replace("'", "''") ?? "⚡ Live EV Enthusiast & Highway Pioneer";

        try
        {
            var avatarClause = !string.IsNullOrWhiteSpace(request.ProfileImageUrl)
                ? $", profile_image_url = '{request.ProfileImageUrl.Replace("'", "''")}'"
                : "";

            var sql = $@"
                UPDATE `{_bqService.ProjectId}.{_bqService.DatasetId}.identity_users`
                SET first_name = '{fName.Replace("'", "''")}',
                    last_name = '{lName.Replace("'", "''")}',
                    mobile_number = '{request.Phone?.Replace("'", "''") ?? ""}',
                    status_description = '{statusDesc}',
                    last_login_at = CURRENT_DATETIME()
                    {avatarClause}
                WHERE user_id = {request.UserId};
            ";
            await _bqService.ExecuteQueryAsync(sql);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to update profile in BigQuery");
        }

        return Ok(new { success = true, message = "Profile updated successfully in BigQuery." });
    }

    [HttpDelete("account/{userId:long}")]
    public async Task<IActionResult> DeleteAccount(long userId)
    {
        if (userId <= 0) return BadRequest(new { success = false, error = "Valid UserId is required." });

        try
        {
            var anonymizeSql = $@"
                UPDATE `{_bqService.ProjectId}.{_bqService.DatasetId}.identity_users`
                SET first_name = 'Deleted',
                    last_name = 'User',
                    email = 'deleted_{userId}@deleted.local',
                    mobile_number = '',
                    profile_image_url = '',
                    status_description = '',
                    is_discoverable = FALSE,
                    status = 'DELETED',
                    last_login_at = CURRENT_DATETIME()
                WHERE user_id = {userId};
            ";
            await _bqService.ExecuteQueryAsync(anonymizeSql);

            var clearDevicesSql = $@"
                DELETE FROM `{_bqService.ProjectId}.{_bqService.DatasetId}.user_devices`
                WHERE user_id = {userId};
            ";
            await _bqService.ExecuteQueryAsync(clearDevicesSql);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "BigQuery account cleanup warning for user {UserId}", userId);
        }

        _logger.LogInformation("Account & personal data deleted/anonymized for UserId: {UserId}", userId);
        return Ok(new { success = true, message = "Account and personal data deleted." });
    }
}

public record UpdateProfileRequest(
    long UserId,
    string? DisplayName,
    string? Phone,
    string? ProfileImageUrl,
    string? StatusDescription
);

