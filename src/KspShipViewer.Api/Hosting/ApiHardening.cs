using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace KspShipViewer.Api.Hosting
{
    /// <summary>
    /// Centralizes optional, config-driven production hardening so <c>Program.cs</c> stays declarative.
    /// Everything here is off (or permissive) by default so local dev and tests are unaffected; each
    /// concern is enabled purely through configuration.
    /// </summary>
    public sealed class ApiHardening
    {
        public const string RenderPolicy = "render";

        private readonly string[] _corsOrigins;
        private readonly bool _rateLimitEnabled;
        private readonly int _permitLimit;
        private readonly TimeSpan _window;
        private readonly int _queueLimit;
        private readonly long? _maxBodyBytes;
        private readonly string? _apiKey;
        private readonly byte[]? _apiKeyBytes;

        private ApiHardening(
            string[] corsOrigins,
            bool rateLimitEnabled,
            int permitLimit,
            TimeSpan window,
            int queueLimit,
            long? maxBodyBytes,
            string? apiKey)
        {
            _corsOrigins = corsOrigins;
            _rateLimitEnabled = rateLimitEnabled;
            _permitLimit = permitLimit;
            _window = window;
            _queueLimit = queueLimit;
            _maxBodyBytes = maxBodyBytes;
            _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey;
            _apiKeyBytes = _apiKey is null ? null : Encoding.UTF8.GetBytes(_apiKey);
        }

        /// <summary>The rate-limiter policy to attach to render endpoints, or null when disabled.</summary>
        public string? RateLimiterPolicyName => _rateLimitEnabled ? RenderPolicy : null;

        public static ApiHardening FromConfiguration(IConfiguration configuration)
        {
            var corsOrigins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>();

            var rateLimit = configuration.GetSection("RateLimit");
            var rateLimitEnabled = rateLimit.GetValue("Enabled", false);
            var permitLimit = Math.Max(1, rateLimit.GetValue("PermitLimit", 60));
            var windowSeconds = Math.Max(1, rateLimit.GetValue("WindowSeconds", 60));
            var queueLimit = Math.Max(0, rateLimit.GetValue("QueueLimit", 0));

            // 0 / negative disables the cap. Default ~5 MB, generous for ConfigNode vessel files.
            var configuredBody = configuration.GetValue("Limits:MaxRequestBodyBytes", 5_000_000L);
            long? maxBodyBytes = configuredBody > 0 ? configuredBody : null;

            var apiKey = configuration.GetValue<string?>("Auth:ApiKey");

            return new ApiHardening(
                corsOrigins, rateLimitEnabled, permitLimit, TimeSpan.FromSeconds(windowSeconds), queueLimit, maxBodyBytes, apiKey);
        }

        public void AddServices(IServiceCollection services)
        {
            if (_corsOrigins.Length > 0)
            {
                services.AddCors(options => options.AddDefaultPolicy(policy =>
                {
                    if (_corsOrigins.Contains("*"))
                        policy.AllowAnyOrigin();
                    else
                        policy.WithOrigins(_corsOrigins);

                    policy.AllowAnyHeader().AllowAnyMethod();
                }));
            }

            if (_rateLimitEnabled)
            {
                services.AddRateLimiter(options =>
                {
                    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                    options.AddFixedWindowLimiter(RenderPolicy, limiter =>
                    {
                        limiter.PermitLimit = _permitLimit;
                        limiter.Window = _window;
                        limiter.QueueLimit = _queueLimit;
                    });
                });
            }

            if (_maxBodyBytes is { } cap)
                services.Configure<KestrelServerOptions>(o => o.Limits.MaxRequestBodySize = cap);
        }

        public void UseMiddleware(WebApplication app)
        {
            if (_corsOrigins.Length > 0)
                app.UseCors();

            if (_rateLimitEnabled)
                app.UseRateLimiter();

            if (_apiKeyBytes is not null)
                app.Use(EnforceApiKeyAsync);
        }

        private async Task EnforceApiKeyAsync(HttpContext context, RequestDelegate next)
        {
            // CORS preflight (OPTIONS) carries no custom headers by design, so it must reach the CORS
            // middleware unauthenticated; only the public API surface is otherwise protected, while
            // health probes and Swagger stay open.
            if (!HttpMethods.IsOptions(context.Request.Method)
                && context.Request.Path.StartsWithSegments("/v1")
                && !IsAuthorized(context))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized" });
                return;
            }

            await next(context);
        }

        private bool IsAuthorized(HttpContext context)
        {
            if (_apiKeyBytes is null)
                return true;

            var provided = context.Request.Headers["X-Api-Key"].ToString();
            if (string.IsNullOrEmpty(provided))
                return false;

            var providedBytes = Encoding.UTF8.GetBytes(provided);
            return CryptographicOperations.FixedTimeEquals(providedBytes, _apiKeyBytes);
        }
    }
}
