using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OrderCoffee.Data;
using OrderCoffee.Models;

namespace OrderCoffee.Services;

public class CartItem
{
    public int ProductId { get; set; }
    public string Name { get; set; } = "";
    public int Price { get; set; }
    public int Quantity { get; set; }
    public string? Note { get; set; }
    public int LineTotal => Price * Quantity;
}

public static class SessionExtensions
{
    private const string CartKey = "Cart";
    private const string TableKey = "TableCode";

    public static List<CartItem> GetCart(this ISession s)
    {
        var json = s.GetString(CartKey);
        return json == null ? new() : JsonSerializer.Deserialize<List<CartItem>>(json) ?? new();
    }

    public static void SaveCart(this ISession s, List<CartItem> cart) =>
        s.SetString(CartKey, JsonSerializer.Serialize(cart));

    public static void ClearCart(this ISession s) => s.Remove(CartKey);

    public static string? GetTableCode(this ISession s) => s.GetString(TableKey);
    public static void SetTableCode(this ISession s, string code) => s.SetString(TableKey, code);
    public static void ClearTableCode(this ISession s) => s.Remove(TableKey);

    // Hộp thoại "đăng nhập để được giảm giá": hỏi một lần cho mỗi lần quét QR
    private const string LoginAskedKey = "TableLoginAsked";
    public static bool WasAskedToLogin(this ISession s) => s.GetString(LoginAskedKey) != null;
    public static void SetAskedToLogin(this ISession s) => s.SetString(LoginAskedKey, "1");
    public static void ResetAskedToLogin(this ISession s) => s.Remove(LoginAskedKey);
}

public static class UserExtensions
{
    public static int? GetUserId(this ClaimsPrincipal user) =>
        int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}

public class CartService(AppDbContext db)
{
    private static int? CustomerId(HttpContext ctx) =>
        ctx.User.IsInRole(Roles.Customer) ? ctx.User.GetUserId() : null;

    public async Task<List<CartItem>> GetAsync(HttpContext ctx)
    {
        if (CustomerId(ctx) is not int uid) return ctx.Session.GetCart();
        return await SyncSessionAsync(ctx, uid);
    }

    public async Task<List<CartItem>> SyncSessionAsync(HttpContext ctx, int uid)
    {
        var rows = await db.UserCartItems.Include(c => c.Product)
            .Where(c => c.UserId == uid && c.Product != null)
            .OrderBy(c => c.Id).ToListAsync();
        var list = rows.Select(c => new CartItem
        {
            ProductId = c.ProductId,
            Name = c.Product!.Name,
            Price = c.Product.Price,
            Quantity = c.Quantity,
            Note = c.Note
        }).ToList();
        ctx.Session.SaveCart(list);
        return list;
    }

    public async Task<List<CartItem>> AddAsync(HttpContext ctx, Product p, int quantity, string? note)
    {
        if (CustomerId(ctx) is int uid)
        {
            var line = await db.UserCartItems.FirstOrDefaultAsync(c => c.UserId == uid && c.ProductId == p.Id && c.Note == note);
            if (line == null)
                db.UserCartItems.Add(new UserCartItem { UserId = uid, ProductId = p.Id, Quantity = quantity, Note = note });
            else
            {
                line.Quantity = Math.Min(50, line.Quantity + quantity);
                line.UpdatedAt = DateTime.Now;
            }
            await db.SaveChangesAsync();
            return await SyncSessionAsync(ctx, uid);
        }

        var cart = ctx.Session.GetCart();
        var item = cart.FirstOrDefault(c => c.ProductId == p.Id && c.Note == note);
        if (item == null) cart.Add(new CartItem { ProductId = p.Id, Name = p.Name, Price = p.Price, Quantity = quantity, Note = note });
        else item.Quantity = Math.Min(50, item.Quantity + quantity);
        ctx.Session.SaveCart(cart);
        return cart;
    }

    public async Task ChangeAsync(HttpContext ctx, int index, int delta)
    {
        if (CustomerId(ctx) is int uid)
        {
            var rows = await db.UserCartItems.Where(c => c.UserId == uid).OrderBy(c => c.Id).ToListAsync();
            if (index >= 0 && index < rows.Count)
            {
                var row = rows[index];
                row.Quantity += delta;
                if (row.Quantity <= 0) db.UserCartItems.Remove(row);
                else { row.Quantity = Math.Min(50, row.Quantity); row.UpdatedAt = DateTime.Now; }
                await db.SaveChangesAsync();
                await SyncSessionAsync(ctx, uid);
            }
            return;
        }

        var cart = ctx.Session.GetCart();
        if (index >= 0 && index < cart.Count)
        {
            cart[index].Quantity += delta;
            if (cart[index].Quantity <= 0) cart.RemoveAt(index);
            else cart[index].Quantity = Math.Min(50, cart[index].Quantity);
            ctx.Session.SaveCart(cart);
        }
    }

    public async Task ClearAsync(HttpContext ctx)
    {
        if (CustomerId(ctx) is int uid)
            await db.UserCartItems.Where(c => c.UserId == uid).ExecuteDeleteAsync();
        ctx.Session.ClearCart();
    }

    public async Task ReplaceAsync(HttpContext ctx, List<CartItem> items)
    {
        if (CustomerId(ctx) is int uid)
        {
            await db.UserCartItems.Where(c => c.UserId == uid).ExecuteDeleteAsync();
            foreach (var i in items)
                db.UserCartItems.Add(new UserCartItem { UserId = uid, ProductId = i.ProductId, Quantity = Math.Clamp(i.Quantity, 1, 50), Note = i.Note });
            await db.SaveChangesAsync();
            await SyncSessionAsync(ctx, uid);
            return;
        }
        ctx.Session.SaveCart(items);
    }

    public async Task MergeSessionToUserAsync(HttpContext ctx, int userId)
    {
        var sessionCart = ctx.Session.GetCart();
        if (sessionCart.Count > 0)
        {
            var existing = await db.UserCartItems.Where(c => c.UserId == userId).ToListAsync();
            foreach (var item in sessionCart)
            {
                var match = existing.FirstOrDefault(e => e.ProductId == item.ProductId && e.Note == item.Note);
                if (match == null)
                {
                    var row = new UserCartItem { UserId = userId, ProductId = item.ProductId, Quantity = Math.Clamp(item.Quantity, 1, 50), Note = item.Note };
                    db.UserCartItems.Add(row);
                    existing.Add(row);
                }
                else
                {
                    match.Quantity = Math.Min(50, match.Quantity + item.Quantity);
                    match.UpdatedAt = DateTime.Now;
                }
            }
            await db.SaveChangesAsync();
        }
        await SyncSessionAsync(ctx, userId);
    }
}
