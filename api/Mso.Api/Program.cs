using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Mso.Api.Data;
using Mso.Api.Endpoints;
using Mso.Api.Middleware;
using Mso.Api.Security;
using Mso.Api.Services;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

var jwtKey = cfg["Jwt:Key"];
if (string.IsNullOrWhiteSpace(jwtKey) || jwtKey.Length < 32)
    throw new InvalidOperationException("Defina Jwt:Key (32+ caracteres) via variável de ambiente ou user-secrets.");

var databaseProvider = cfg["Database:Provider"]
    ?? "Postgres";
var usePostgres = databaseProvider.Equals("Postgres", StringComparison.OrdinalIgnoreCase);
if (!usePostgres)
    throw new InvalidOperationException($"Provedor de banco de dados não suportado: {databaseProvider}.");

var databaseConnectionString = cfg.GetConnectionString("Default") ?? cfg["DATABASE_URL"];
if (string.IsNullOrWhiteSpace(databaseConnectionString))
{
    throw new InvalidOperationException("Configure ConnectionStrings:Default para usar PostgreSQL.");
}
databaseConnectionString = NormalizePostgresConnectionString(databaseConnectionString);

var configuredOrigins = (cfg.GetSection("Cors:Origins").Get<string[]>() ?? [])
    .Select(origin => NormalizePublicOrigin(origin, builder.Environment.IsDevelopment()))
    .ToArray();
if (configuredOrigins.Length == 0 && builder.Environment.IsDevelopment())
    configuredOrigins = ["http://localhost:5173"];
if (configuredOrigins.Length == 0)
    throw new InvalidOperationException("Configure Cors:Origins com a origem HTTPS pública do frontend.");

foreach (var origin in configuredOrigins)
{
    if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri) ||
        originUri.AbsolutePath != "/" ||
        !string.IsNullOrEmpty(originUri.Query) ||
        !string.IsNullOrEmpty(originUri.Fragment) ||
        (!builder.Environment.IsDevelopment() && originUri.Scheme != Uri.UriSchemeHttps))
        throw new InvalidOperationException("Cors:Origins deve conter origens válidas; em produção, use somente HTTPS.");
}

if (!builder.Environment.IsDevelopment())
{
    var configuredPublicUrl = cfg["App:PublicUrl"];
    if (string.IsNullOrWhiteSpace(configuredPublicUrl))
        throw new InvalidOperationException("Configure App:PublicUrl com a URL HTTPS pública do frontend.");
    var publicUrl = NormalizePublicOrigin(configuredPublicUrl, false);
    if (!Uri.TryCreate(publicUrl, UriKind.Absolute, out var publicUri) ||
        publicUri.Scheme != Uri.UriSchemeHttps ||
        !configuredOrigins.Contains(publicUri.GetLeftPart(UriPartial.Authority), StringComparer.OrdinalIgnoreCase))
        throw new InvalidOperationException(
            "Configure App:PublicUrl como uma origem HTTPS também permitida em Cors:Origins.");
}

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<TenantContext>();
builder.Services.AddScoped<TokenService>();
builder.Services.AddDbContext<MsoDbContext>(options => options.UseNpgsql(databaseConnectionString));
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    if (cfg.GetValue<bool>("Hosting:TrustProxyHeaders"))
    {
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    }
});
builder.Services.AddHttpClient<IEmailSender, ResendEmailSender>(client =>
{
    client.BaseAddress = new Uri("https://api.resend.com/");
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHttpClient("MercadoPago", client =>
{
    client.BaseAddress = new Uri("https://api.mercadopago.com/");
    client.Timeout = TimeSpan.FromSeconds(20);
});

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true, ValidIssuer = cfg["Jwt:Issuer"],
        ValidateAudience = true, ValidAudience = cfg["Jwt:Audience"],
        ValidateLifetime = true, ClockSkew = TimeSpan.FromSeconds(30),
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey))
    };
});
builder.Services.AddAuthorization();
builder.Services.AddExceptionHandler<BadHttpRequestExceptionHandler>();
builder.Services.AddProblemDetails();

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    p.WithOrigins(configuredOrigins).AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();
app.UseForwardedHeaders();
app.UseExceptionHandler();

if (app.Environment.IsDevelopment() || cfg.GetValue<bool>("Database:RunMigrationsOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<MsoDbContext>();
    await db.Database.MigrateAsync();
}

app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "DENY";
    h["Referrer-Policy"] = "no-referrer";
    h["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
    await next();
});

if (!app.Environment.IsDevelopment()) { app.UseHsts(); app.UseHttpsRedirection(); }
app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/ready", async (MsoDbContext db, CancellationToken cancellationToken) =>
    await db.Database.CanConnectAsync(cancellationToken)
        ? Results.Ok(new { status = "ready" })
        : Results.Json(new { status = "not_ready" }, statusCode: StatusCodes.Status503ServiceUnavailable));
app.MapAuth();
app.MapCrm();
app.MapAccount();
app.MapBilling();

app.Run();

static string NormalizePostgresConnectionString(string connectionString)
{
    if (!Uri.TryCreate(connectionString, UriKind.Absolute, out var uri) ||
        (uri.Scheme != "postgres" && uri.Scheme != "postgresql"))
        return connectionString;

    var userInfo = uri.UserInfo.Split(':', 2);
    if (userInfo.Length != 2 || string.IsNullOrWhiteSpace(uri.AbsolutePath.Trim('/')))
        throw new InvalidOperationException("A URL do PostgreSQL precisa incluir usuário, senha e nome do banco.");

    var builder = new NpgsqlConnectionStringBuilder
    {
        Host = uri.Host,
        Port = uri.IsDefaultPort ? 5432 : uri.Port,
        Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
        Username = Uri.UnescapeDataString(userInfo[0]),
        Password = Uri.UnescapeDataString(userInfo[1])
    };

    foreach (var parameter in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
    {
        var keyValue = parameter.Split('=', 2);
        if (keyValue.Length == 2 &&
            Uri.UnescapeDataString(keyValue[0]).Equals("sslmode", StringComparison.OrdinalIgnoreCase))
            builder["SSL Mode"] = Uri.UnescapeDataString(keyValue[1]);
    }

    return builder.ConnectionString;
}

static string NormalizePublicOrigin(string value, bool allowHttp)
{
    if (string.IsNullOrWhiteSpace(value))
        throw new InvalidOperationException("CORS origin values cannot be empty.");
    if (!value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
        !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        value = $"{(allowHttp ? "http" : "https")}://{value}";
    return value.TrimEnd('/');
}
