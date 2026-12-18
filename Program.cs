using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using InclusiveCity;
using InclusiveCity.Components;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthorization();
builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "InclusiveCity.Session";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromDays(14);
        options.SlidingExpiration = true;
        options.LoginPath = "/auth";
    });
builder.Services.AddSingleton<IPasswordHasher<AppUser>, PasswordHasher<AppUser>>();
builder.Services.AddSingleton<Store>();
builder.Services.AddScoped<AppState>();

var app = builder.Build();
await app.Services.GetRequiredService<Store>().InitializeAsync();

app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapPost("/account/register", async (HttpContext context, AccountRequest request, Store store) =>
{
    if (!HasSameOrigin(context.Request))
        return Results.BadRequest(new { code = "invalidRequest" });
    if (!ValidAccount(request.Name, request.Email, request.Password))
        return Results.BadRequest(new { code = "invalidAccount" });

    var user = await store.RegisterUserAsync(request.Name, request.Email, request.Password);
    if (user == null)
        return Results.Conflict(new { code = "taken" });

    await SignInAsync(context, user);
    return Results.Ok();
});

app.MapPost("/account/setup-admin", async (HttpContext context, AccountRequest request, Store store) =>
{
    if (!HasSameOrigin(context.Request))
        return Results.BadRequest(new { code = "invalidRequest" });
    if (!ValidAccount(request.Name, request.Email, request.Password))
        return Results.BadRequest(new { code = "invalidAccount" });

    var user = await store.CreateInitialAdminAsync(request.Name, request.Email, request.Password);
    if (user == null)
        return Results.Conflict(new { code = "setupDone" });

    await SignInAsync(context, user);
    return Results.Ok();
});

app.MapPost("/account/login", async (HttpContext context, LoginRequest request, Store store) =>
{
    if (!HasSameOrigin(context.Request))
        return Results.BadRequest(new { code = "invalidRequest" });
    if (string.IsNullOrWhiteSpace(request.Email) || request.Email.Length > 254 ||
        string.IsNullOrEmpty(request.Password) || request.Password.Length > 128)
        return Results.BadRequest(new { code = "invalidAccount" });

    var user = store.ValidateCredentials(request.Email, request.Password);
    if (user == null)
        return Results.Unauthorized();

    await SignInAsync(context, user);
    return Results.Ok();
});

app.MapPost("/account/logout", async (HttpContext context) =>
{
    if (!HasSameOrigin(context.Request))
        return Results.BadRequest(new { code = "invalidRequest" });

    await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Ok();
});

app.MapPost("/account/change-password", async (HttpContext context, PasswordChangeRequest request, Store store) =>
{
    if (!HasSameOrigin(context.Request))
        return Results.BadRequest(new { code = "invalidRequest" });
    if (!int.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        return Results.Unauthorized();
    if (string.IsNullOrEmpty(request.CurrentPassword) || request.CurrentPassword.Length > 128)
        return Results.BadRequest(new { code = "bad" });
    if (string.IsNullOrEmpty(request.NewPassword) || request.NewPassword.Length is < 12 or > 128)
        return Results.BadRequest(new { code = "passwordMin" });

    var changed = await store.ChangePasswordAsync(userId, request.CurrentPassword, request.NewPassword);
    return changed ? Results.Ok() : Results.BadRequest(new { code = "bad" });
}).RequireAuthorization();

app.MapGet("/reports/{id:int}/photo", (int id, HttpContext context, Store store) =>
{
    if (!int.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        return Results.Unauthorized();

    var isAdmin = context.User.IsInRole("admin");
    var photo = store.GetReportPhoto(id, userId, isAdmin);
    return photo == null
        ? Results.NotFound()
        : Results.File(photo.Value.Data, photo.Value.ContentType);
}).RequireAuthorization();

app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();

static bool HasSameOrigin(HttpRequest request)
{
    var originHeader = request.Headers["Origin"].ToString();
    if (!Uri.TryCreate(originHeader, UriKind.Absolute, out var origin))
        return false;

    return origin.Scheme.Equals(request.Scheme, StringComparison.OrdinalIgnoreCase) &&
           origin.Authority.Equals(request.Host.Value, StringComparison.OrdinalIgnoreCase);
}

static bool ValidAccount(string name, string email, string password) =>
    !string.IsNullOrWhiteSpace(name) &&
    name.Trim().Length <= 100 &&
    !string.IsNullOrWhiteSpace(email) &&
    email.Length <= 254 &&
    new EmailAddressAttribute().IsValid(email) &&
    !string.IsNullOrEmpty(password) &&
    password.Length is >= 12 and <= 128;

static async Task SignInAsync(HttpContext context, AppUser user)
{
    var claims = new[]
    {
        new Claim(ClaimTypes.NameIdentifier, user.Id.ToString(CultureInfo.InvariantCulture)),
        new Claim(ClaimTypes.Name, user.Name),
        new Claim(ClaimTypes.Email, user.Email),
        new Claim(ClaimTypes.Role, user.Role)
    };
    var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
    var principal = new ClaimsPrincipal(identity);
    var properties = new AuthenticationProperties { IsPersistent = true, AllowRefresh = true };
    await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, properties);
}

sealed record AccountRequest(string Name, string Email, string Password);
sealed record LoginRequest(string Email, string Password);
sealed record PasswordChangeRequest(string? CurrentPassword, string? NewPassword);
