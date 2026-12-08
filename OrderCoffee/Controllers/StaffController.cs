using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OrderCoffee.Data;
using OrderCoffee.Models;
using OrderCoffee.Services;

namespace OrderCoffee.Controllers;

[Authorize(Roles = Roles.AdminOrStaff)]
public class StaffController(AppDbContext db, OrderService orders, EventHub hub) : Controller
{
    private static readonly OrderStatus[] ActiveOnline =
        [OrderStatus.Pending, OrderStatus.Confirmed, OrderStatus.Preparing, OrderStatus.Ready, OrderStatus.Delivering];

    public async Task<IActionResult> Index(bool mine = false)
    {
        var tables = await db.Tables.Include(t => t.AssignedStaff).OrderBy(t => t.Id).ToListAsync();
        var open = await db.Orders.Include(o => o.Items).Include(o => o.AssignedStaff)
            .Where(o => o.Type == OrderType.DineIn && (o.Status == OrderStatus.Open || o.Status == OrderStatus.WaitingPayment))
            .ToListAsync();
        ViewBag.Tables = tables;
        ViewBag.OpenOrders = open.Where(o => o.TableId != null).ToDictionary(o => o.TableId!.Value);
        ViewBag.Mine = mine;
        ViewBag.CurrentUserId = User.GetUserId();
        ViewBag.PendingOnline = await db.Orders.CountAsync(o => o.Type == OrderType.Online && o.Status == OrderStatus.Pending);
        ViewBag.ActiveOnline = await db.Orders.CountAsync(o => o.Type == OrderType.Online && ActiveOnline.Contains(o.Status));
        ViewBag.PendingRefunds = await db.Orders.CountAsync(o => o.Status == OrderStatus.Cancelled && o.PaymentStatus == PaymentStatus.RefundPending);
        return View();
    }

    // SSE: đẩy "changed" cho nhân viên mỗi khi đơn/món/bàn thay đổi
    [HttpGet]
    public async Task Stream() => await Sse.StreamAsync(HttpContext, hub, "staff");

    // Trạng thái cần chú ý, trình duyệt của nhân viên gọi định kỳ để báo đơn mới
    [HttpGet]
    public async Task<IActionResult> Alerts()
    {
        var online = await db.Orders.AsNoTracking()
            .Where(o => o.Type == OrderType.Online && o.Status == OrderStatus.Pending)
            .OrderBy(o => o.Id).Select(o => new { o.Id, o.Phone, o.Total }).ToListAsync();

        // Món chưa ra của các bàn đang phục vụ (maxItemId tăng = có món mới được gọi)
        var items = await db.OrderItems.AsNoTracking()
            .Where(i => !i.IsServed && i.Order!.Type == OrderType.DineIn
                && (i.Order.Status == OrderStatus.Open || i.Order.Status == OrderStatus.WaitingPayment))
            .GroupBy(i => new { i.Order!.TableId, TableName = i.Order.Table!.Name })
            .Select(g => new { tableId = g.Key.TableId, name = g.Key.TableName, maxItemId = g.Max(i => i.Id), count = g.Sum(i => i.Quantity) })
            .ToListAsync();

        var payments = await db.Orders.AsNoTracking()
            .Where(o => o.Type == OrderType.DineIn && o.Status == OrderStatus.WaitingPayment)
            .Select(o => new { orderId = o.Id, tableId = o.TableId, name = o.Table!.Name, o.Total }).ToListAsync();

        return Json(new { online, items, payments });
    }

    private Task<List<User>> ActiveStaffsAsync() =>
        db.Users.Where(u => !u.IsLocked && (u.Role == Roles.Staff || u.Role == Roles.Admin)).OrderBy(u => u.FullName).ToListAsync();

    // ---------- Bàn ----------
    public async Task<IActionResult> Table(int id)
    {
        var t = await db.Tables.Include(x => x.AssignedStaff).FirstOrDefaultAsync(x => x.Id == id);
        if (t == null) return NotFound();
        ViewBag.Products = await db.Products.Where(p => p.IsAvailable).OrderBy(p => p.Name).ToListAsync();
        ViewBag.Table = t;
        ViewBag.Order = await orders.GetOpenTableOrderAsync(id);
        ViewBag.Staffs = await ActiveStaffsAsync();
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ServeItem(int itemId, bool served = true)
    {
        var item = await db.OrderItems.Include(i => i.Order).FirstOrDefaultAsync(i => i.Id == itemId);
        if (item == null) return NotFound();
        item.IsServed = served;
        await db.SaveChangesAsync();
        return RedirectToAction(nameof(Table), new { id = item.Order!.TableId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ServeAll(int orderId)
    {
        var o = await db.Orders.Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == orderId);
        if (o == null) return NotFound();
        foreach (var i in o.Items) i.IsServed = true;
        await db.SaveChangesAsync();
        return RedirectToAction(nameof(Table), new { id = o.TableId });
    }

    // Nhân viên gọi món hộ khách (khách không dùng điện thoại)
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AddItem(int tableId, int productId, int quantity = 1, string? note = null)
    {
        var t = await db.Tables.FindAsync(tableId);
        if (t == null) return NotFound();
        if (quantity is < 1 or > 50)
        {
            TempData["Error"] = "Số lượng mỗi món phải từ 1 đến 50.";
            return RedirectToAction(nameof(Table), new { id = tableId });
        }
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (note?.Length > 200)
        {
            TempData["Error"] = "Ghi chú món tối đa 200 ký tự.";
            return RedirectToAction(nameof(Table), new { id = tableId });
        }
        var cart = new List<CartItem> { new() { ProductId = productId, Quantity = quantity, Note = note } };
        var (_, err) = await orders.AddToTableAsync(t, cart, null);
        if (err != null) TempData["Error"] = err; else TempData["Success"] = "Đã thêm món vào bàn.";
        return RedirectToAction(nameof(Table), new { id = tableId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmPayment(int orderId, PaymentMethod method)
    {
        var o = await db.Orders.Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == orderId);
        if (o == null) return NotFound();
        if (o.Status is OrderStatus.Completed or OrderStatus.Cancelled) return RedirectToAction(nameof(Index));
        if (o.Items.Any(i => !i.IsServed))
        {
            TempData["Error"] = "Còn món chưa ra, hãy ra đủ món rồi mới xác nhận thanh toán.";
            return RedirectToAction(nameof(Table), new { id = o.TableId });
        }
        await orders.CompleteAsync(o, User.GetUserId(), method);
        TempData["Success"] = $"Đã xác nhận thanh toán đơn #{o.Id}. Bàn đã chuyển về trạng thái trống.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelTableOrder(int orderId)
    {
        var o = await db.Orders.Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == orderId);
        if (o == null) return NotFound();
        if (o.Status is OrderStatus.Completed or OrderStatus.Cancelled) return RedirectToAction(nameof(Index));
        await orders.CancelAsync(o, "Nhân viên hủy");
        TempData["Success"] = o.PaymentStatus == PaymentStatus.RefundPending
            ? $"Đã hủy đơn #{o.Id}. Cần hoàn tiền {Fmt.Money(o.RefundAmount)} cho khách (xem ở Lịch sử)."
            : "Đã hủy đơn, bàn đã trống.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetTable(int id)
    {
        var t = await db.Tables.FindAsync(id);
        if (t == null) return NotFound();
        var hasOpen = await orders.GetOpenTableOrderAsync(id) != null;
        if (hasOpen) TempData["Error"] = "Bàn còn đơn chưa thanh toán.";
        else { t.Status = TableStatus.Available; await db.SaveChangesAsync(); }
        return RedirectToAction(nameof(Index));
    }

    // ---------- Tạo đơn (nhân viên) ----------
    [HttpGet]
    public async Task<IActionResult> Create(int? tableId)
    {
        await LoadCreateLists();
        ViewBag.TableId = tableId;
        return View();
    }

    private async Task LoadCreateLists()
    {
        ViewBag.Tables = await db.Tables.OrderBy(t => t.Id).ToListAsync();
        ViewBag.Categories = await db.Categories.Include(c => c.Products).OrderBy(c => c.SortOrder).ToListAsync();
        ViewBag.Staffs = await ActiveStaffsAsync();
    }

    // kind: table | counter (mang đi / uống tại quầy) | delivery (khách gọi điện, giao tận nơi)
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(string kind, int? tableId, int? assignedStaffId, string? customerName, string? phone, string? address, string? note, PaymentMethod paymentMethod = PaymentMethod.Cash)
    {
        IActionResult Back(string msg) { TempData["Error"] = msg; return RedirectToAction(nameof(Create), new { tableId }); }

        if (kind is not ("table" or "counter" or "delivery"))
            return Back("Loại đơn không hợp lệ.");

        var cart = new List<CartItem>();
        foreach (var key in Request.Form.Keys.Where(k => k.StartsWith("qty_")))
        {
            if (!int.TryParse(key[4..], out var pid)) continue;
            var rawQty = Request.Form[key].ToString();
            if (string.IsNullOrWhiteSpace(rawQty)) continue;
            if (!int.TryParse(rawQty, out var qty) || qty is < 0 or > 50)
                return Back("Số lượng mỗi món phải từ 0 đến 50.");
            if (qty > 0)
            {
                var itemNote = Request.Form["note_" + pid].ToString().Trim();
                if (itemNote.Length > 200) return Back("Ghi chú từng món tối đa 200 ký tự.");
                cart.Add(new CartItem { ProductId = pid, Quantity = qty, Note = itemNote.Length > 0 ? itemNote : null });
            }
        }

        if (cart.Count == 0) return Back("Chưa chọn món nào.");

        customerName = string.IsNullOrWhiteSpace(customerName) ? null : customerName.Trim();
        phone = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();
        address = string.IsNullOrWhiteSpace(address) ? null : address.Trim();
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();

        if (customerName?.Length > 100) return Back("Tên khách tối đa 100 ký tự.");
        if (note?.Length > 300) return Back("Ghi chú đơn tối đa 300 ký tự.");
        if (phone != null && !Regex.IsMatch(phone, @"^0\d{9}$"))
            return Back("Số điện thoại phải gồm 10 số, bắt đầu bằng 0.");

        // SĐT thành viên (nếu có) -> gắn tài khoản để tích điểm
        var member = phone == null ? null : await db.Users.FirstOrDefaultAsync(u => u.Phone == phone && u.Role == Roles.Customer);

        var staffId = assignedStaffId ?? User.GetUserId();
        if (kind == "table")
        {
            var table = tableId == null ? null : await db.Tables.FindAsync(tableId);
            if (table == null) return Back("Hãy chọn bàn.");
            var (_, err) = await orders.AddToTableAsync(table, cart, member?.Id, staffId);
            if (err != null) return Back(err);
            TempData["Success"] = $"Đã thêm món cho {table.Name}.";
            return RedirectToAction(nameof(Table), new { id = table.Id });
        }

        var isDelivery = kind == "delivery";
        if (isDelivery)
        {
            if (string.IsNullOrWhiteSpace(customerName) || customerName.Length < 2)
                return Back("Đơn giao hàng cần nhập tên người nhận (tối thiểu 2 ký tự).");
            if (phone == null)
                return Back("Đơn giao hàng cần nhập số điện thoại hợp lệ (10 số, bắt đầu bằng 0).");
            if (string.IsNullOrWhiteSpace(address) || address.Length is < 5 or > 200)
                return Back("Địa chỉ giao hàng từ 5 đến 200 ký tự.");
        }

        var (items, error) = await orders.BuildItemsAsync(cart);
        if (error != null) return Back(error);

        var order = new Order
        {
            Type = OrderType.Online, Status = OrderStatus.Confirmed, UserId = member?.Id,
            DeliveryType = isDelivery ? DeliveryType.Delivery : DeliveryType.Pickup,
            CustomerName = customerName ?? (member?.FullName ?? "Khách tại quầy"),
            Phone = phone, Address = isDelivery ? address : null, Note = note,
            PaymentMethod = paymentMethod, HandledByStaffId = User.GetUserId(), AssignedStaffId = staffId
        };
        order.Items.AddRange(items);
        PromotionService.Recalc(order, null);
        db.Orders.Add(order);
        await orders.DeductStockAsync(order.Items);
        await db.SaveChangesAsync();
        TempData["Success"] = $"Đã tạo đơn #{order.Id} ({(isDelivery ? "giao hàng" : "mang đi/tại quầy")}). Theo dõi ở mục Đơn online." + (member != null ? $" Đã gắn thành viên {member.FullName}." : "");
        return RedirectToAction(nameof(Online));
    }

    // ---------- Online ----------
    public async Task<IActionResult> Online(string? tab)
    {
        var q = db.Orders.Include(o => o.Items).Include(o => o.User).Include(o => o.AssignedStaff).Where(o => o.Type == OrderType.Online);
        ViewBag.Tab = tab ?? "active";
        ViewBag.Staffs = await ActiveStaffsAsync();
        ViewBag.PendingRefundCount = await db.Orders.CountAsync(o => o.Type == OrderType.Online
            && o.Status == OrderStatus.Cancelled && o.PaymentStatus == PaymentStatus.RefundPending);
        q = tab == "done"
            ? q.Where(o => o.Status == OrderStatus.Completed || o.Status == OrderStatus.Cancelled)
            : q.Where(o => ActiveOnline.Contains(o.Status));
        var list = await q.OrderByDescending(o => o.Id).Take(100).ToListAsync();
        return View(list);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Advance(int id)
    {
        var o = await db.Orders.Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == id);
        if (o == null) return NotFound();
        var next = OrderService.NextOnlineStatus(o);
        if (next == null) return RedirectToAction(nameof(Online));
        if (next == OrderStatus.Completed) await orders.CompleteAsync(o, User.GetUserId());
        else
        {
            o.Status = next.Value;
            o.HandledByStaffId = User.GetUserId();
            o.AssignedStaffId ??= User.GetUserId();
            o.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
        }
        return RedirectToAction(nameof(Online), new { tab = Request.Form["tab"].ToString() });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RejectOnline(int id, string? reason)
    {
        var o = await db.Orders.Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == id);
        if (o == null) return NotFound();
        if (o.Status is OrderStatus.Completed or OrderStatus.Cancelled) return RedirectToAction(nameof(Online));
        reason = reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length is < 2 or > 200)
        {
            TempData["Error"] = "Vui lòng nhập lý do từ chối từ 2 đến 200 ký tự.";
            return RedirectToAction(nameof(Online));
        }
        await orders.CancelAsync(o, reason);
        TempData["Success"] = o.PaymentStatus == PaymentStatus.RefundPending
            ? $"Đã từ chối đơn #{o.Id}. Đơn đã thu tiền {Fmt.Money(o.RefundAmount)} — vui lòng hoàn tiền cho khách ở tab Đã xong."
            : $"Đã từ chối đơn #{o.Id}.";
        return RedirectToAction(nameof(Online), new { tab = o.PaymentStatus == PaymentStatus.RefundPending ? "done" : "active" });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmRefund(int id, string? note, string? returnTo)
    {
        var o = await db.Orders.FirstOrDefaultAsync(x => x.Id == id);
        if (o == null) return NotFound();
        if (o.Status != OrderStatus.Cancelled || o.PaymentStatus != PaymentStatus.RefundPending)
        {
            TempData["Error"] = "Đơn này không ở trạng thái chờ hoàn tiền.";
            return returnTo == "detail" ? RedirectToAction(nameof(OrderDetail), new { id }) : RedirectToAction(nameof(Online), new { tab = "done" });
        }
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (note?.Length > 200)
        {
            TempData["Error"] = "Ghi chú hoàn tiền tối đa 200 ký tự.";
            return returnTo == "detail" ? RedirectToAction(nameof(OrderDetail), new { id }) : RedirectToAction(nameof(Online), new { tab = "done" });
        }
        await orders.ConfirmRefundAsync(o, User.GetUserId(), note);
        TempData["Success"] = $"Đã xác nhận hoàn tiền {Fmt.Money(o.RefundAmount)} cho đơn #{o.Id}.";
        if (returnTo == "detail") return RedirectToAction(nameof(OrderDetail), new { id });
        if (returnTo == "history") return RedirectToAction(nameof(History));
        return RedirectToAction(nameof(Online), new { tab = "done" });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AssignOrder(int id, int? staffId, string? returnTo)
    {
        var o = await db.Orders.FindAsync(id);
        if (o == null) return NotFound();
        o.AssignedStaffId = staffId;
        o.UpdatedAt = DateTime.Now;
        await db.SaveChangesAsync();
        TempData["Success"] = $"Đã cập nhật nhân viên phụ trách đơn #{o.Id}.";
        if (returnTo == "detail") return RedirectToAction(nameof(OrderDetail), new { id });
        if (returnTo == "table" && o.TableId != null) return RedirectToAction(nameof(Table), new { id = o.TableId });
        return RedirectToAction(nameof(Online));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AssignTable(int id, int? staffId)
    {
        var t = await db.Tables.FindAsync(id);
        if (t == null) return NotFound();
        t.AssignedStaffId = staffId;
        var open = await orders.GetOpenTableOrderAsync(id);
        if (open != null) open.AssignedStaffId = staffId;
        await db.SaveChangesAsync();
        TempData["Success"] = $"Đã cập nhật nhân viên phụ trách {t.Name}.";
        return RedirectToAction(nameof(Table), new { id });
    }

    public async Task<IActionResult> OrderDetail(int id)
    {
        var o = await db.Orders.Include(x => x.Items).Include(x => x.User).Include(x => x.Table).Include(x => x.Voucher).Include(x => x.AssignedStaff)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (o == null) return NotFound();
        ViewBag.Staffs = await ActiveStaffsAsync();
        return View(o);
    }

    public async Task<IActionResult> History()
    {
        var list = await db.Orders.Include(o => o.Table).Include(o => o.User).Include(o => o.AssignedStaff)
            .Where(o => o.Status == OrderStatus.Completed || o.Status == OrderStatus.Cancelled)
            .OrderByDescending(o => o.UpdatedAt).Take(100).ToListAsync();
        return View(list);
    }

    // ---------- Kho hàng (Staff & Admin) ----------
    public async Task<IActionResult> Inventory(string? filter)
    {
        var all = await db.Products.Include(p => p.Category)
            .OrderBy(p => p.Stock == null).ThenBy(p => p.Stock).ThenBy(p => p.Name)
            .ToListAsync();
        ViewBag.Filter = filter ?? "all";
        ViewBag.LowCount = all.Count(p => p.Stock is > 0 and <= 5);
        ViewBag.OutCount = all.Count(p => p.Stock == 0 || !p.IsAvailable);
        var list = filter switch
        {
            "low" => all.Where(p => p.Stock is > 0 and <= 5).ToList(),
            "out" => all.Where(p => p.Stock == 0 || !p.IsAvailable).ToList(),
            _ => all
        };
        return View(list);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateStock(int id, int? stock, string? filter)
    {
        var p = await db.Products.FindAsync(id);
        if (p == null) return NotFound();
        if (stock is < 0)
        {
            TempData["Error"] = "Tồn kho phải từ 0 trở lên.";
            return RedirectToAction(nameof(Inventory), new { filter });
        }
        p.Stock = stock;
        if (stock == 0) p.IsAvailable = false;
        else if (stock > 0) p.IsAvailable = true;
        await db.SaveChangesAsync();
        TempData["Success"] = $"Đã cập nhật tồn kho \"{p.Name}\": {(stock.HasValue ? stock.Value.ToString() : "Không giới hạn")}.";
        return RedirectToAction(nameof(Inventory), new { filter });
    }
}
