using System.ComponentModel.DataAnnotations;

namespace OrderCoffee.Models;

public static class Roles
{
    public const string Admin = "Admin";
    public const string Staff = "Staff";
    public const string Customer = "Customer";
    public const string AdminOrStaff = "Admin,Staff";
}

public enum OrderType { Online, DineIn }

public enum OrderStatus
{
    // Online
    Pending, Confirmed, Preparing, Ready, Delivering,
    // Tại bàn
    Open, WaitingPayment,
    // Chung
    Completed, Cancelled
}

public enum TableStatus { Available, Occupied, WaitingPayment }
public enum DeliveryType { Pickup, Delivery }
public enum PaymentMethod { Cash, BankTransfer }
public enum PaymentStatus { Unpaid, Paid, RefundPending, Refunded }
public enum VoucherType { Percent, Fixed }

public class User
{
    public int Id { get; set; }
    [MaxLength(100)] public string FullName { get; set; } = "";
    [MaxLength(20)] public string Phone { get; set; } = "";
    [MaxLength(100)] public string? Email { get; set; }
    public string PasswordHash { get; set; } = "";
    [MaxLength(20)] public string Role { get; set; } = Roles.Customer;
    public int Points { get; set; }
    public bool IsLocked { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public class Category
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập tên danh mục"), StringLength(50, MinimumLength = 2, ErrorMessage = "Tên danh mục từ 2 đến 50 ký tự")]
    public string Name { get; set; } = "";
    [Required(ErrorMessage = "Nhập icon"), MaxLength(10, ErrorMessage = "Icon tối đa 10 ký tự")]
    public string Icon { get; set; } = "☕";
    [Range(0, 9999, ErrorMessage = "Thứ tự từ 0 đến 9999")]
    public int SortOrder { get; set; }
    public List<Product> Products { get; set; } = new();
}

public class Product
{
    public int Id { get; set; }
    [Range(1, int.MaxValue, ErrorMessage = "Chọn danh mục hợp lệ")]
    public int CategoryId { get; set; }
    public Category? Category { get; set; }
    [Required(ErrorMessage = "Nhập tên món"), StringLength(100, MinimumLength = 2, ErrorMessage = "Tên món từ 2 đến 100 ký tự")]
    public string Name { get; set; } = "";
    [MaxLength(300, ErrorMessage = "Mô tả tối đa 300 ký tự")]
    public string? Description { get; set; }
    [Range(1000, 10_000_000, ErrorMessage = "Giá từ 1.000đ đến 10.000.000đ")]
    public int Price { get; set; }
    [MaxLength(300)] public string? ImageUrl { get; set; }
    public bool IsAvailable { get; set; } = true;
    // null = không giới hạn; >= 0 = theo dõi tồn kho
    [Range(0, 1_000_000, ErrorMessage = "Tồn kho từ 0 trở lên")]
    public int? Stock { get; set; }
}

public class CafeTable
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập tên bàn"), StringLength(30, MinimumLength = 2, ErrorMessage = "Tên bàn từ 2 đến 30 ký tự")]
    public string Name { get; set; } = "";
    [MaxLength(20)] public string Code { get; set; } = "";
    public TableStatus Status { get; set; } = TableStatus.Available;
    public int? AssignedStaffId { get; set; }
    public User? AssignedStaff { get; set; }
}

public class Order
{
    public int Id { get; set; }
    // Mã tra cứu: khách vãng lai theo dõi đơn bằng link chứa mã này
    [MaxLength(20)] public string Code { get; set; } =
        Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
    public OrderType Type { get; set; }
    public OrderStatus Status { get; set; }
    public int? UserId { get; set; }
    public User? User { get; set; }
    public int? TableId { get; set; }
    public CafeTable? Table { get; set; }

    public DeliveryType? DeliveryType { get; set; }
    [MaxLength(200)] public string? Address { get; set; }
    [MaxLength(100)] public string? CustomerName { get; set; }
    [MaxLength(20)] public string? Phone { get; set; }
    [MaxLength(300)] public string? Note { get; set; }

    public int SubTotal { get; set; }
    public int Discount { get; set; }
    public int Total { get; set; }
    public int? VoucherId { get; set; }
    public Voucher? Voucher { get; set; }
    public int? UserVoucherId { get; set; }
    public int PointsEarned { get; set; }

    public PaymentMethod PaymentMethod { get; set; } = PaymentMethod.Cash;
    public PaymentStatus PaymentStatus { get; set; } = PaymentStatus.Unpaid;
    public DateTime? PaidAt { get; set; }
    public int RefundAmount { get; set; }
    public DateTime? RefundedAt { get; set; }
    [MaxLength(200)] public string? RefundNote { get; set; }
    public int? HandledByStaffId { get; set; }
    public int? AssignedStaffId { get; set; }
    public User? AssignedStaff { get; set; }
    [MaxLength(200)] public string? CancelReason { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public List<OrderItem> Items { get; set; } = new();
}

public class OrderItem
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public Order? Order { get; set; }
    public int ProductId { get; set; }
    // Lưu lại tên + giá lúc đặt để đổi menu không làm sai bill cũ
    [MaxLength(100)] public string ProductName { get; set; } = "";
    public int UnitPrice { get; set; }
    public int Quantity { get; set; }
    [MaxLength(200)] public string? Note { get; set; }
    public int Batch { get; set; } = 1;
    public bool IsServed { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public int LineTotal => UnitPrice * Quantity;
}

public class Voucher
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã voucher"), StringLength(30, MinimumLength = 3, ErrorMessage = "Mã từ 3 đến 30 ký tự")]
    [RegularExpression(@"^[A-Za-z0-9_-]+$", ErrorMessage = "Mã chỉ gồm chữ, số, '-' hoặc '_'")]
    public string Code { get; set; } = "";
    [Required(ErrorMessage = "Nhập tên hiển thị"), StringLength(100, MinimumLength = 2, ErrorMessage = "Tên từ 2 đến 100 ký tự")]
    public string Name { get; set; } = "";
    public VoucherType Type { get; set; }
    [Range(1, 10_000_000, ErrorMessage = "Giá trị giảm phải lớn hơn 0")]
    public int Value { get; set; }
    [Range(1000, 10_000_000, ErrorMessage = "Giảm tối đa từ 1.000đ trở lên")]
    public int? MaxDiscount { get; set; }
    [Range(0, 10_000_000, ErrorMessage = "Đơn tối thiểu không được âm")]
    public int MinOrder { get; set; }
    public DateTime StartAt { get; set; } = DateTime.Today;
    public DateTime EndAt { get; set; } = DateTime.Today.AddMonths(1);
    [Range(1, 1_000_000, ErrorMessage = "Tổng lượt dùng phải từ 1 trở lên")]
    public int? UsageLimit { get; set; }
    public int UsedCount { get; set; }
    [Range(1, 100_000, ErrorMessage = "Lượt/người phải từ 1 trở lên")]
    public int? PerUserLimit { get; set; }
    // 0 = mã công khai; > 0 = phải đổi điểm để nhận vào ví
    [Range(0, 1_000_000, ErrorMessage = "Điểm đổi không được âm")]
    public int PointCost { get; set; }
    public bool IsActive { get; set; } = true;

    public string DisplayValue => Type == VoucherType.Percent
        ? $"Giảm {Value}%" + (MaxDiscount.HasValue ? $" (tối đa {Fmt.Money(MaxDiscount.Value)})" : "")
        : $"Giảm {Fmt.Money(Value)}";
}

public class UserVoucher
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int VoucherId { get; set; }
    public Voucher? Voucher { get; set; }
    public bool IsUsed { get; set; }
    public int? UsedOrderId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

// Sổ địa chỉ giao hàng của khách đã đăng ký: tự lưu mỗi khi đặt đơn, dùng lại ở lần sau
public class UserAddress
{
    public int Id { get; set; }
    public int UserId { get; set; }
    [MaxLength(100)] public string? ContactName { get; set; }
    [MaxLength(20)] public string Phone { get; set; } = "";
    [MaxLength(200)] public string Address { get; set; } = "";
    public int UseCount { get; set; }
    public DateTime LastUsedAt { get; set; } = DateTime.Now;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public class PointTransaction
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int Amount { get; set; }
    [MaxLength(200)] public string Reason { get; set; } = "";
    public int? OrderId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public static class Fmt
{
    public static string Money(int v) => v.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("vi-VN")) + "đ";

    public static string Status(OrderStatus s) => s switch
    {
        OrderStatus.Pending => "Chờ xác nhận",
        OrderStatus.Confirmed => "Đã xác nhận",
        OrderStatus.Preparing => "Đang pha chế",
        OrderStatus.Ready => "Sẵn sàng lấy",
        OrderStatus.Delivering => "Đang giao",
        OrderStatus.Open => "Đang phục vụ",
        OrderStatus.WaitingPayment => "Chờ thanh toán",
        OrderStatus.Completed => "Hoàn thành",
        OrderStatus.Cancelled => "Đã hủy",
        _ => s.ToString()
    };

    public static string StatusColor(OrderStatus s) => s switch
    {
        OrderStatus.Pending or OrderStatus.WaitingPayment => "warning",
        OrderStatus.Confirmed or OrderStatus.Open => "info",
        OrderStatus.Preparing => "primary",
        OrderStatus.Ready or OrderStatus.Delivering => "success",
        OrderStatus.Completed => "secondary",
        OrderStatus.Cancelled => "danger",
        _ => "light"
    };

    public static string Table(TableStatus s) => s switch
    {
        TableStatus.Available => "Trống",
        TableStatus.Occupied => "Có khách",
        TableStatus.WaitingPayment => "Chờ thanh toán",
        _ => s.ToString()
    };

    public static string TableColor(TableStatus s) => s switch
    {
        TableStatus.Available => "success",
        TableStatus.Occupied => "primary",
        TableStatus.WaitingPayment => "warning",
        _ => "light"
    };

    public static string Payment(PaymentMethod m) => m == PaymentMethod.Cash ? "Tiền mặt" : "Chuyển khoản";

    public static string PaymentStatusText(PaymentStatus s) => s switch
    {
        PaymentStatus.Unpaid => "Chưa thanh toán",
        PaymentStatus.Paid => "Đã thanh toán",
        PaymentStatus.RefundPending => "Chờ hoàn tiền",
        PaymentStatus.Refunded => "Đã hoàn tiền",
        _ => s.ToString()
    };

    public static string PaymentStatusColor(PaymentStatus s) => s switch
    {
        PaymentStatus.Unpaid => "secondary",
        PaymentStatus.Paid => "success",
        PaymentStatus.RefundPending => "warning",
        PaymentStatus.Refunded => "info",
        _ => "light"
    };
}

// Đánh giá món sau khi đơn hoàn thành (mỗi đơn chấm mỗi món một lần)
public class Review
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public Order? Order { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public int? UserId { get; set; }
    [MaxLength(100)] public string ReviewerName { get; set; } = "";
    [Range(1, 5)] public int Rating { get; set; }
    [MaxLength(500)] public string? Comment { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

// Món yêu thích của khách đã đăng nhập
public class FavoriteProduct
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

// Giỏ hàng lưu theo tài khoản khách hàng
public class UserCartItem
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public int Quantity { get; set; }
    [MaxLength(200)] public string? Note { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}
