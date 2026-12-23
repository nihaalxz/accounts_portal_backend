using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.Staff;
using TexasAccountsPortal.Infrastructure.Options;

namespace TexasAccountsPortal.Infrastructure.Services
{
    public class HrPortalClient : IHrPortalClient
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private readonly HttpClient _httpClient;
        private readonly HrPortalOptions _options;
        private readonly ILogger<HrPortalClient> _logger;

        public HrPortalClient(
            HttpClient httpClient,
            IOptions<HrPortalOptions> options,
            ILogger<HrPortalClient> logger)
        {
            _httpClient = httpClient;
            _options = options.Value;
            _logger = logger;

            var baseUrl = string.IsNullOrWhiteSpace(_options.BaseUrl) ? "http://localhost:5030" : _options.BaseUrl;
            _httpClient.BaseAddress = new Uri(baseUrl.EndsWith("/") ? baseUrl : baseUrl + "/");
            if (!_httpClient.DefaultRequestHeaders.Contains("X-SYNC-KEY"))
            {
                _httpClient.DefaultRequestHeaders.Add("X-SYNC-KEY", _options.SyncKey);
            }
            if (!_httpClient.DefaultRequestHeaders.Accept.Any(h => h.MediaType == "application/json"))
            {
                _httpClient.DefaultRequestHeaders.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));
            }
        }

        public async Task<IEnumerable<HrUserResponse>> GetHrUsersAsync(CancellationToken ct = default)
        {
            try
            {
                var users = await _httpClient.GetFromJsonAsync<List<HrUserResponse>>("api/internal/staff-list", JsonOptions, ct);
                return users ?? new List<HrUserResponse>();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to fetch HR users from HR Portal at {BaseAddress}", _httpClient.BaseAddress);
                return new List<HrUserResponse>();
            }
        }

        public async Task SyncHrStaffAsync(
            string name,
            string email,
            string? password,
            string role,
            bool isActive,
            CancellationToken ct = default)
        {
            var payload = new
            {
                name,
                email,
                password,
                role,
                isActive
            };

            var response = await _httpClient.PostAsJsonAsync("api/internal/staff-sync", payload, ct);
            await EnsureSuccessAsync(response, "HR staff sync", ct);
        }

        public async Task UpdateHrUserStatusAsync(long id, bool isActive, CancellationToken ct = default)
        {
            var response = await _httpClient.PutAsJsonAsync($"api/internal/staff/{id}/status", new { isActive }, ct);
            await EnsureSuccessAsync(response, "HR status update", ct);
        }

        public async Task UpdateHrUserRoleAsync(long id, string role, CancellationToken ct = default)
        {
            var response = await _httpClient.PutAsJsonAsync($"api/internal/staff/{id}/role", new { role }, ct);
            await EnsureSuccessAsync(response, "HR role update", ct);
        }

        public async Task UpdateHrUserEmailAsync(long id, string newEmail, CancellationToken ct = default)
        {
            var response = await _httpClient.PutAsJsonAsync($"api/internal/staff/{id}/email", new { newEmail }, ct);
            await EnsureSuccessAsync(response, "HR email update", ct);
        }

        public async Task UpdateHrUserPasswordAsync(long id, string newPassword, CancellationToken ct = default)
        {
            var response = await _httpClient.PutAsJsonAsync($"api/internal/staff/{id}/password", new { newPassword }, ct);
            await EnsureSuccessAsync(response, "HR password reset", ct);
        }

        public async Task<List<StaffLeaveRequestResponse>> GetStaffLeaveRequestsAsync(
            string portalType,
            long portalUserId,
            string? staffEmail,
            CancellationToken ct = default)
        {
            var qs = $"portalType={Uri.EscapeDataString(portalType)}&portalUserId={portalUserId}" +
                     (string.IsNullOrWhiteSpace(staffEmail) ? string.Empty : $"&staffEmail={Uri.EscapeDataString(staffEmail)}");
            var response = await _httpClient.GetAsync($"api/internal/leave-requests?{qs}", ct);
            await EnsureSuccessAsync(response, "Fetch leave requests", ct);
            return await response.Content.ReadFromJsonAsync<List<StaffLeaveRequestResponse>>(JsonOptions, ct) ?? new();
        }

        public async Task<StaffLeaveRequestResponse> SubmitStaffLeaveRequestAsync(
            MultipartFormDataContent formData,
            CancellationToken ct = default)
        {
            var response = await _httpClient.PostAsync("api/internal/leave-requests", formData, ct);
            await EnsureSuccessAsync(response, "Submit leave request", ct);
            var created = await response.Content.ReadFromJsonAsync<StaffLeaveRequestResponse>(JsonOptions, ct);
            return created ?? throw new InvalidOperationException("HR Portal returned an empty leave request response.");
        }

        public async Task<StaffLeaveRequestResponse> CancelStaffLeaveRequestAsync(
            long id,
            string portalType,
            long portalUserId,
            string? staffEmail,
            CancellationToken ct = default)
        {
            var response = await _httpClient.PutAsJsonAsync(
                $"api/internal/leave-requests/{id}/cancel",
                new { portalType, portalUserId, staffEmail },
                ct);
            await EnsureSuccessAsync(response, "Cancel leave request", ct);
            var updated = await response.Content.ReadFromJsonAsync<StaffLeaveRequestResponse>(JsonOptions, ct);
            return updated ?? throw new InvalidOperationException("HR Portal returned an empty response.");
        }

        public async Task<(byte[] Bytes, string ContentType, string FileName)?> OpenLeaveProofAsync(
            long leaveId,
            long proofId,
            CancellationToken ct = default)
        {
            var response = await _httpClient.GetAsync($"api/internal/leave-requests/{leaveId}/proofs/{proofId}", ct);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            await EnsureSuccessAsync(response, "Download leave proof", ct);
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
            var fileName = response.Content.Headers.ContentDisposition?.FileNameStar
                ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"')
                ?? $"proof-{proofId}";
            return (bytes, contentType, fileName);
        }

        private async Task EnsureSuccessAsync(HttpResponseMessage response, string operation, CancellationToken ct)
        {
            if (response.IsSuccessStatusCode) return;

            var errBody = await response.Content.ReadAsStringAsync(ct);
            var message = ExtractMessage(errBody) ?? $"{operation} failed ({(int)response.StatusCode}).";
            _logger.LogError("HR Portal {Operation} failed ({StatusCode}): {Body}", operation, (int)response.StatusCode, errBody);
            throw new InvalidOperationException(message);
        }

        private static string? ExtractMessage(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            try
            {
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;
                if (root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
                    return m.GetString();
                if (root.TryGetProperty("Message", out var pm) && pm.ValueKind == JsonValueKind.String)
                    return pm.GetString();
                if (root.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String)
                    return d.GetString();
            }
            catch
            {
                // Ignore non-JSON bodies
            }
            return raw.Length > 250 ? raw[..250] : raw;
        }
    }
}
