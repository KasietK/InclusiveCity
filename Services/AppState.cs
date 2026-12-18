using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using System.Security.Claims;

namespace InclusiveCity;

public class AppState
{
    public string Lang = "kk";
    public AppUser? Me;
    public List<int> Fav = new();
    public event Action? Changed;
    public void Notify() => Changed?.Invoke();
    public void SetLang(string l) { Lang = l; Notify(); }
    public bool IsAdmin => Me?.Role == "admin";
    public string T(string k) => Tr.D.TryGetValue(k, out var v) ? v[Lang == "kk" ? 0 : Lang == "ru" ? 1 : 2] : k;
}

// Base class for all pages: injects services and re-renders when language / login changes
public abstract class PageBase : ComponentBase, IDisposable
{
    [Inject] protected AppState S { get; set; } = default!;
    [Inject] protected Store D { get; set; } = default!;
    [Inject] protected NavigationManager Nav { get; set; } = default!;
    [Inject] protected AuthenticationStateProvider AuthState { get; set; } = default!;
    protected string T(string k) => S.T(k);
    protected override async Task OnInitializedAsync()
    {
        S.Changed += Refresh;
        var principal = (await AuthState.GetAuthenticationStateAsync()).User;
        if (principal.Identity?.IsAuthenticated == true &&
            int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            S.Me = new AppUser
            {
                Id = userId,
                Name = principal.Identity.Name ?? "",
                Email = principal.FindFirstValue(ClaimTypes.Email) ?? "",
                Role = principal.FindFirstValue(ClaimTypes.Role) ?? "user"
            };
            S.Fav = D.GetFavoritePlaceIds(userId);
            S.Notify();
        }
    }
    void Refresh() => InvokeAsync(StateHasChanged);
    public virtual void Dispose() => S.Changed -= Refresh;
}
