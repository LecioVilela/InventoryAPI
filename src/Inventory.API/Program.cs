using System.Threading.RateLimiting;
using Inventory.API.Authentication;
using Inventory.API.Hosting;
using Inventory.API.Integrations;
using Inventory.Application.Categories;
using Inventory.Application.Users;
using Inventory.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.OpenApi;
using Scalar.AspNetCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSerilog((_, logging) => logging
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console());
builder.Services.AddControllers();
builder.Services.AddHttpClient<PublicProductCatalog>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(6);
    client.MaxResponseContentBufferSize = 512 * 1024;
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    client.DefaultRequestHeaders.UserAgent.ParseAdd("InventoryAPI/1.0");
    if (builder.Configuration["ProductCatalog:ContactEmail"] is { Length: > 0 } email)
    {
        client.DefaultRequestHeaders.UserAgent.TryParseAdd($"({email})");
    }
})
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddDataProtection();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddInventoryPersistence();
builder.Services.AddScoped<UserAccounts>();
builder.Services.AddScoped<CategoryService>();
builder.Services.Configure<PasswordHasherOptions>(options =>
{
    options.CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3;
    options.IterationCount = 210_000;
});
builder.Services.AddSingleton<IPasswordHasher<object>, PasswordHasher<object>>();
builder.Services.AddSingleton<IUserPasswords, IdentityPasswords>();
builder.Services.AddSingleton(services => InventoryJwt.Load(services.GetRequiredService<IConfiguration>()));
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<InventoryJwt>((options, jwt) => jwt.ConfigureBearer(options));
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("credentials", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 20,
            AutoReplenishment = true,
            Window = TimeSpan.FromMinutes(1)
        }));
});
builder.Services.AddHealthChecks().AddCheck<PostgresReadinessCheck>(
    "postgresql", tags: [PostgresReadinessCheck.ReadinessTag], timeout: TimeSpan.FromSeconds(7));

builder.Services.AddOpenApi("v1", options =>
{
    options.AddDocumentTransformer<InventoryDocumentTransformer>();
    options.AddOperationTransformer<CategoryOpenApiTransformer>();
    options.AddOperationTransformer((operation, context, _) =>
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAuthorizeData>().Any() && !metadata.OfType<IAllowAnonymous>().Any())
        {
            operation.Security ??= [];
            operation.Security.Add(new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("Bearer", context.Document)] = []
            });
        }
        return Task.CompletedTask;
    });
});

builder.Services.AddHttpsRedirection(options =>
{
    var httpsAddress = new Uri(builder.Configuration["Kestrel:Endpoints:Https:Url"]
        ?? throw new InvalidOperationException("The HTTPS endpoint must be configured."));
    options.HttpsPort = httpsAddress.Port;
});

var app = builder.Build();
_ = app.Services.GetRequiredService<InventoryJwt>();

if (app.Environment.IsDevelopment() && app.Configuration.GetValue<bool>("Inventory:ApplyLocalMigrations"))
{
    if (app.Configuration["Inventory:RequiredRuntimeDatabase"] != "inventory_dev")
    {
        throw new InvalidOperationException("Local API migrations require the inventory_dev development profile.");
    }

    await LocalMigrations.ApplyAsync("inventory_dev", app.Configuration.GetConnectionString("Inventory"),
        app.Configuration.GetConnectionString("InventoryMigrations"), app.Lifetime.ApplicationStopping);
    app.Logger.LogInformation("Local migrations verified for inventory_dev.");
}

app.UseSerilogRequestLogging();
app.UseExceptionHandler();
app.UseStatusCodePages();
if (app.Configuration.GetValue<bool>("LocalHttpsRedirection"))
{
    app.UseHttpsRedirection();
}

if (app.Environment.IsDevelopment())
{
    const string openApiRoute = "/openapi/{documentName}.json";
    app.MapOpenApi(openApiRoute).AllowAnonymous();
    app.UseSwaggerUI(options => options.SwaggerEndpoint(
        openApiRoute.Replace("{documentName}", "v1"), "InventoryAPI v1"));
    app.MapScalarApiReference(options => options.WithOpenApiRoutePattern(openApiRoute)
        .AddPreferredSecuritySchemes(["Bearer"])).AllowAnonymous();
    app.MapGet("/", () => Results.Redirect("/swagger")).AllowAnonymous().ExcludeFromDescription();
}

app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<WorkspaceAccess>();
app.MapControllers().RequireAuthorization();
app.Run();

public partial class Program
{
}
