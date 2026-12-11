using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using SafeZoneVision.Application.Contracts.Auth;
using SafeZoneVision.Application.Contracts.Users;
using SafeZoneVision.IntegrationTests.Infrastructure;
using Xunit;

namespace SafeZoneVision.IntegrationTests;

[Collection(SafeZoneTestCollection.Name)]
public sealed class AuthIntegrationTests
{
    private readonly SafeZoneApiFactory _factory;

    public AuthIntegrationTests(SafeZoneApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Login_RefreshRotation_ReplayProtection_And_LogoutRevocation_WorkEndToEnd()
    {
        using HttpClient client = _factory.CreateClient();

        // 1. Login with valid credentials -> 200 + accessToken + refreshToken
        HttpResponseMessage loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(SafeZoneApiFactory.SafetyOfficerEmail, SafeZoneApiFactory.SafetyOfficerPassword));

        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
        AuthResponse? loginAuth = await loginResponse.Content.ReadFromJsonAsync<AuthResponse>(TestMediaHelper.ApiJsonOptions);
        Assert.NotNull(loginAuth);
        Assert.False(string.IsNullOrWhiteSpace(loginAuth.AccessToken));
        Assert.False(string.IsNullOrWhiteSpace(loginAuth.RefreshToken));
        Assert.Equal(SafeZoneApiFactory.SafetyOfficerEmail, loginAuth.User.Email);

        // 2. Refresh with valid refreshToken -> 200 + rotated new tokens
        HttpResponseMessage refreshResponse = await client.PostAsJsonAsync(
            "/api/auth/refresh",
            new RefreshRequest(loginAuth.RefreshToken));

        Assert.Equal(HttpStatusCode.OK, refreshResponse.StatusCode);
        AuthResponse? rotatedAuth = await refreshResponse.Content.ReadFromJsonAsync<AuthResponse>(TestMediaHelper.ApiJsonOptions);
        Assert.NotNull(rotatedAuth);
        Assert.False(string.IsNullOrWhiteSpace(rotatedAuth.AccessToken));
        Assert.False(string.IsNullOrWhiteSpace(rotatedAuth.RefreshToken));
        Assert.NotEqual(loginAuth.RefreshToken, rotatedAuth.RefreshToken);

        // 3. Re-use OLD refreshToken -> 401 Unauthorized
        HttpResponseMessage replayResponse = await client.PostAsJsonAsync(
            "/api/auth/refresh",
            new RefreshRequest(loginAuth.RefreshToken));

        Assert.Equal(HttpStatusCode.Unauthorized, replayResponse.StatusCode);

        // 4. Logout with active refreshToken -> 204 No Content
        using var logoutClient = _factory.CreateClient();
        logoutClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", rotatedAuth.AccessToken);

        HttpResponseMessage logoutResponse = await logoutClient.PostAsJsonAsync(
            "/api/auth/logout",
            new LogoutRequest(rotatedAuth.RefreshToken));

        Assert.Equal(HttpStatusCode.NoContent, logoutResponse.StatusCode);

        // 5. Attempting refresh with logged-out token -> 401 Unauthorized
        HttpResponseMessage afterLogoutRefresh = await client.PostAsJsonAsync(
            "/api/auth/refresh",
            new RefreshRequest(rotatedAuth.RefreshToken));

        Assert.Equal(HttpStatusCode.Unauthorized, afterLogoutRefresh.StatusCode);
    }

    [Fact]
    public async Task InactiveAndSoftDeletedUsers_CannotLogin_AndCannotRefreshExistingTokens()
    {
        (HttpClient adminClient, _) = await _factory.CreateAuthenticatedClientAsync(
            SafeZoneApiFactory.AdminEmail,
            SafeZoneApiFactory.AdminPassword);
        using var _admin = adminClient;
        using HttpClient anonClient = _factory.CreateClient();

        // Create user A (will be deactivated)
        string inactiveEmail = $"inactive.{Guid.NewGuid():N}@safezone.local";
        const string userPassword = "TempUser!Pass2026";
        HttpResponseMessage createInactiveResp = await adminClient.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(inactiveEmail, "Inactive Test User", userPassword, ["Viewer"], IsActive: true));
        Assert.Equal(HttpStatusCode.Created, createInactiveResp.StatusCode);
        UserDto inactiveUser = (await createInactiveResp.Content.ReadFromJsonAsync<UserDto>(TestMediaHelper.ApiJsonOptions))!;

        // Login while active to obtain an active refresh token
        AuthResponse inactiveUserTokens = await _factory.LoginAsync(inactiveEmail, userPassword);

        // Deactivate user via Admin API
        HttpResponseMessage deactivateResp = await adminClient.PutAsJsonAsync(
            $"/api/users/{inactiveUser.Id}",
            new UpdateUserRequest(inactiveUser.FullName, IsActive: false, ["Viewer"]));
        Assert.Equal(HttpStatusCode.OK, deactivateResp.StatusCode);

        // Inactive user cannot login -> 401
        HttpResponseMessage inactiveLoginResp = await anonClient.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(inactiveEmail, userPassword));
        Assert.Equal(HttpStatusCode.Unauthorized, inactiveLoginResp.StatusCode);

        // Inactive user cannot refresh existing token -> 401
        HttpResponseMessage inactiveRefreshResp = await anonClient.PostAsJsonAsync(
            "/api/auth/refresh",
            new RefreshRequest(inactiveUserTokens.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, inactiveRefreshResp.StatusCode);

        // Create user B (will be soft-deleted)
        string deletedEmail = $"deleted.{Guid.NewGuid():N}@safezone.local";
        HttpResponseMessage createDeletedResp = await adminClient.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(deletedEmail, "Deleted Test User", userPassword, ["Viewer"], IsActive: true));
        Assert.Equal(HttpStatusCode.Created, createDeletedResp.StatusCode);
        UserDto deletedUser = (await createDeletedResp.Content.ReadFromJsonAsync<UserDto>(TestMediaHelper.ApiJsonOptions))!;

        // Login while active to obtain an active refresh token
        AuthResponse deletedUserTokens = await _factory.LoginAsync(deletedEmail, userPassword);

        // Soft-delete user via Admin API
        HttpResponseMessage deleteResp = await adminClient.DeleteAsync($"/api/users/{deletedUser.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResp.StatusCode);

        // Soft-deleted user cannot login -> 401
        HttpResponseMessage deletedLoginResp = await anonClient.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(deletedEmail, userPassword));
        Assert.Equal(HttpStatusCode.Unauthorized, deletedLoginResp.StatusCode);

        // Soft-deleted user cannot refresh existing token -> 401
        HttpResponseMessage deletedRefreshResp = await anonClient.PostAsJsonAsync(
            "/api/auth/refresh",
            new RefreshRequest(deletedUserTokens.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, deletedRefreshResp.StatusCode);
    }
}
