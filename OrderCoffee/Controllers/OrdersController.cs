using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OrderCoffee.Data;
using OrderCoffee.Models;
using OrderCoffee.Services;

namespace OrderCoffee.Controllers;

// Order online & theo dõi đơn hàng: bắt buộc đăng nhập tài khoản khách hàng để gắn đơn và theo dõi tiến độ.
[Authorize(Roles = Roles.Customer)]
public class OrdersController(AppDbContext db, OrderService orders, PromotionService promo, CartService carts, IConfiguration config, EventHub hub) : Controller
{
    private int CustomerId => User.GetUserId()!.Value;

    private async Task LoadCheckoutExtras(int subTotal, VoucherCheck? chk)
    {
        ViewBag.Cart = HttpContext.Session.GetCart();
        ViewBag.SubTotal = subTotal;
        ViewBag.Check = chk;
        var uid = CustomerId;
        ViewBag.Wallet = await db.UserVouchers.Include(x => x.Voucher)
            .Where(x => x.UserId == uid && !x.IsUsed && x.Voucher!.EndAt >= DateTime.Today).ToListAsync();
        ViewBag.Public = await db.Vouchers.Where(v => v.IsActive && v.PointCost == 0 && v.EndAt >= DateTime.Today).ToListAsync();
        ViewBag.Addresses = await db.UserAddresses.Where(a => a.UserId == uid).OrderByDescending(a => a.LastUsedAt).Take(6).ToListAsync();
    }

    [HttpGet]
    public async Task<IActionResult> Checkout()
    {
        var cart = await carts.GetAsync(HttpContext);
        if (cart.Count == 0) return RedirectToAction("Index", "Cart");
        var uid = CustomerId;
        var u = await db.Users.FindAsync(uid);
        var vm = new CheckoutVm { CustomerName = u!.FullName, Phone = u.Phone };
        var last = await db.UserAddresses.Where(a => a.UserId == uid).OrderByDescending(a => a.LastUsedAt).FirstOrDefaultAsync();
        if (last != null) { vm.Phone = last.Phone; vm.Address = last.Address; vm.CustomerName = last.ContactName ?? vm.CustomerName; }
        await LoadCheckoutExtras(cart.Sum(c => c.LineTotal), null);
        return View(vm);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Checkout(CheckoutVm vm, string? action)
    {
        var cart = await carts.GetAsync(HttpContext);
        if (cart.Count == 0) return RedirectToAction("Index", "Cart");
        var uid = CustomerId;

        vm.CustomerName = vm.CustomerName?.Trim() ?? "";
        vm.Phone = vm.Phone?.Trim() ?? "";
        vm.Address = vm.Address?.Trim() ?? "";
        vm.Note = string.IsNullOrWhiteSpace(vm.Note) ? null : vm.Note.Trim();
        vm.VoucherCode = string.IsNullOrWhiteSpace(vm.VoucherCode) ? null : vm.VoucherCode.Trim();

        if (action != "preview")
        {
            if (vm.CustomerName.Length is < 2 or > 100)
                ModelState.AddModelError(nameof(vm.CustomerName), "Tên người nhận từ 2 đến 100 ký tự.");
            if (vm.Address.Length is < 5 or > 200)
                ModelState.AddModelError(nameof(vm.Address), "Địa chỉ giao hàng từ 5 đến 200 ký tự.");
        }

        var (items, error) = await orders.BuildItemsAsync(cart);
        if (error != null) ModelState.AddModelError("", error);
        var subTotal = items.Sum(i => i.LineTotal);
        var chk = await promo.CheckAsync(vm.VoucherCode, uid, subTotal);
        if (chk.Error != null) ModelState.AddModelError(nameof(vm.VoucherCode), chk.Error);

        if (!ModelState.IsValid || action == "preview")
        {
            if (action == "preview")
            {
                ModelState.Remove(nameof(vm.CustomerName));
                ModelState.Remove(nameof(vm.Address));
                ModelState.Remove(nameof(vm.Phone));
            }
            await LoadCheckoutExtras(subTotal, chk);
            return View(vm);
        }

        var order = new Order
        {
            Type = OrderType.Online, Status = OrderStatus.Pending, UserId = uid,
            DeliveryType = DeliveryType.Delivery, CustomerName = vm.CustomerName, Phone = vm.Phone,
            Address = vm.Address, Note = vm.Note, PaymentMethod = vm.PaymentMethod
        };
        order.Items.AddRange(items);
        PromotionService.Recalc(order, null);
        promo.Apply(order, chk);
        db.Orders.Add(order);
        await SaveAddressAsync(uid, order);
        await orders.DeductStockAsync(order.Items);
        await db.SaveChangesAsync();

        await carts.ClearAsync(HttpContext);
        TempData["Success"] = "Đặt hàng thành công! Bạn có thể theo dõi trạng thái đơn trực tiếp tại đây hoặc trong mục Đơn của tôi.";
        return RedirectToAction(nameof(Details), new { code = order.Code });
    }

    // Lưu (hoặc cập nhật lần dùng) địa chỉ + SĐT vào sổ địa chỉ của khách đã đăng ký
    private async Task SaveAddressAsync(int uid, Order order)
    {
        var existing = await db.UserAddresses.FirstOrDefaultAsync(a => a.UserId == uid && a.Phone == order.Phone && a.Address == order.Address);
        if (existing == null)
            db.UserAddresses.Add(new UserAddress { UserId = uid, Phone = order.Phone!, Address = order.Address!, ContactName = order.CustomerName, UseCount = 1 });
        else
        {
            existing.UseCount++;
            existing.LastUsedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(order.CustomerName)) existing.ContactName = order.CustomerName;
        }
    }

    public async Task<IActionResult> Index()
    {
        var uid = CustomerId;
        var list = await db.Orders.Include(o => o.Items).Where(o => o.UserId == uid)
            .OrderByDescending(o => o.Id).ToListAsync();
        return View(list);
    }

    [HttpGet("Orders/Details/{code}")]
    public async Task<IActionResult> Details(string code)
    {
        var uid = CustomerId;
        var o = await db.Orders.Include(x => x.Items).Include(x => x.Voucher)
            .FirstOrDefaultAsync(x => x.Code == code && x.UserId == uid);
        if (o == null) return NotFound();
        ViewBag.Bank = config.GetSection("Shop");
        ViewBag.IsOwner = true;
        ViewBag.Reviewed = (await db.Reviews.Where(r => r.OrderId == o.Id).ToListAsync()).ToDictionary(r => r.ProductId);
        ViewBag.CanReview = o.Status == OrderStatus.Completed;
        return View(o);
    }

    // SSE: trang theo dõi đơn tự cập nhật khi quán đổi trạng thái
    [HttpGet("Orders/Stream/{code}")]
    public async Task Stream(string code)
    {
        var uid = CustomerId;
        if (!await db.Orders.AnyAsync(x => x.Code == code && x.UserId == uid)) { Response.StatusCode = 404; return; }
        await Sse.StreamAsync(HttpContext, hub, "order:" + code);
    }

    // Polling dự phòng cho trang theo dõi đơn
    [HttpGet("Orders/Status/{code}")]
    public async Task<IActionResult> Status(string code)
    {
        var uid = CustomerId;
        var o = await db.Orders.AsNoTracking().FirstOrDefaultAsync(x => x.Code == code && x.UserId == uid);
        if (o == null) return NotFound();
        return Json(new
        {
            status = o.Status.ToString(),
            text = Fmt.Status(o.Status),
            color = Fmt.StatusColor(o.Status),
            paid = o.PaymentStatus == PaymentStatus.Paid,
            paymentStatus = o.PaymentStatus.ToString()
        });
    }

    [HttpPost("Orders/Cancel/{code}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(string code)
    {
        var uid = CustomerId;
        var o = await db.Orders.Include(x => x.Items).FirstOrDefaultAsync(x => x.Code == code && x.UserId == uid);
        if (o == null) return NotFound();
        if (o.Status != OrderStatus.Pending)
        {
            TempData["Error"] = "Đơn đã được quán xác nhận, không thể hủy. Vui lòng liên hệ quán.";
            return RedirectToAction(nameof(Details), new { code });
        }
        await orders.CancelAsync(o, "Khách hủy đơn");
        TempData["Success"] = o.PaymentStatus == PaymentStatus.RefundPending
            ? $"Đã hủy đơn. Yêu cầu hoàn tiền {Fmt.Money(o.RefundAmount)} đã được ghi nhận, quán sẽ hoàn tiền cho bạn."
            : "Đã hủy đơn. Voucher (nếu có) đã được hoàn lại.";
        return RedirectToAction(nameof(Details), new { code });
    }

    // Khách chấm sao + nhận xét từng món sau khi đơn hoàn thành
    [HttpPost("Orders/Review/{code}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Review(string code, int productId, int rating, string? comment)
    {
        var uid = CustomerId;
        var o = await db.Orders.Include(x => x.Items).FirstOrDefaultAsync(x => x.Code == code && x.UserId == uid);
        if (o == null) return NotFound();
        if (o.Status != OrderStatus.Completed || !o.Items.Any(i => i.ProductId == productId))
        {
            TempData["Error"] = "Chỉ đánh giá được món của đơn đã hoàn thành.";
            return RedirectToAction(nameof(Details), new { code });
        }
        if (rating is < 1 or > 5)
        {
            TempData["Error"] = "Vui lòng chọn số sao từ 1 đến 5.";
            return RedirectToAction(nameof(Details), new { code });
        }
        comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        if (comment?.Length > 500)
        {
            TempData["Error"] = "Nhận xét tối đa 500 ký tự.";
            return RedirectToAction(nameof(Details), new { code });
        }
        if (await db.Reviews.AnyAsync(r => r.OrderId == o.Id && r.ProductId == productId))
        {
            TempData["Error"] = "Bạn đã đánh giá món này rồi.";
            return RedirectToAction(nameof(Details), new { code });
        }
        db.Reviews.Add(new Review
        {
            OrderId = o.Id, ProductId = productId, UserId = o.UserId, Rating = rating,
            Comment = comment,
            ReviewerName = string.IsNullOrWhiteSpace(o.CustomerName) ? (User.Identity?.Name ?? "Khách") : o.CustomerName!
        });
        await db.SaveChangesAsync();
        TempData["Success"] = "Cảm ơn bạn đã đánh giá!";
        return RedirectToAction(nameof(Details), new { code });
    }

    [HttpPost("Orders/Reorder/{code}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Reorder(string code)
    {
        var uid = CustomerId;
        var o = await db.Orders.Include(x => x.Items).FirstOrDefaultAsync(x => x.Code == code && x.UserId == uid);
        if (o == null) return NotFound();
        var cart = new List<CartItem>();
        foreach (var i in o.Items)
        {
            var p = await db.Products.FindAsync(i.ProductId);
            if (p is { IsAvailable: true })
                cart.Add(new CartItem { ProductId = p.Id, Name = p.Name, Price = p.Price, Quantity = i.Quantity, Note = i.Note });
        }
        await carts.ReplaceAsync(HttpContext, cart);
        return RedirectToAction("Index", "Cart");
    }
}
