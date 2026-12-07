using System.ComponentModel.DataAnnotations;

namespace OrderCoffee.Models;

public class LoginVm
{
    [Required(ErrorMessage = "Nhập email hoặc số điện thoại"), MaxLength(100, ErrorMessage = "Tối đa 100 ký tự")]
    [Display(Name = "Email hoặc số điện thoại")]
    public string Login { get; set; } = "";

    [Required(ErrorMessage = "Nhập mật khẩu"), DataType(DataType.Password)]
    [Display(Name = "Mật khẩu")]
    public string Password { get; set; } = "";

    [Display(Name = "Ghi nhớ đăng nhập")]
    public bool RememberMe { get; set; }
    public string? ReturnUrl { get; set; }
}

public class RegisterVm
{
    [Required(ErrorMessage = "Nhập họ tên"), StringLength(100, MinimumLength = 2, ErrorMessage = "Họ tên từ 2 đến 100 ký tự")]
    [Display(Name = "Họ tên")]
    public string FullName { get; set; } = "";

    [Required(ErrorMessage = "Nhập số điện thoại"), RegularExpression(@"^0\d{9}$", ErrorMessage = "Số điện thoại gồm 10 số, bắt đầu bằng 0")]
    [Display(Name = "Số điện thoại")]
    public string Phone { get; set; } = "";

    [EmailAddress(ErrorMessage = "Email không hợp lệ"), MaxLength(100, ErrorMessage = "Email tối đa 100 ký tự")]
    [Display(Name = "Email (không bắt buộc)")]
    public string? Email { get; set; }

    [Required(ErrorMessage = "Nhập mật khẩu"), StringLength(100, MinimumLength = 6, ErrorMessage = "Mật khẩu từ 6 đến 100 ký tự"), DataType(DataType.Password)]
    [Display(Name = "Mật khẩu")]
    public string Password { get; set; } = "";

    [Required(ErrorMessage = "Nhập lại mật khẩu"), Compare(nameof(Password), ErrorMessage = "Mật khẩu nhập lại không khớp"), DataType(DataType.Password)]
    [Display(Name = "Nhập lại mật khẩu")]
    public string ConfirmPassword { get; set; } = "";
    public string? ReturnUrl { get; set; }
}

public class CheckoutVm
{
    [Required(ErrorMessage = "Nhập tên người nhận"), StringLength(100, MinimumLength = 2, ErrorMessage = "Tên người nhận từ 2 đến 100 ký tự")]
    [Display(Name = "Tên người nhận")]
    public string CustomerName { get; set; } = "";

    [Required(ErrorMessage = "Nhập số điện thoại"), RegularExpression(@"^0\d{9}$", ErrorMessage = "Số điện thoại gồm 10 số, bắt đầu bằng 0")]
    [Display(Name = "Số điện thoại")]
    public string Phone { get; set; } = "";

    [Required(ErrorMessage = "Nhập địa chỉ giao hàng"), StringLength(200, MinimumLength = 5, ErrorMessage = "Địa chỉ giao hàng từ 5 đến 200 ký tự")]
    [Display(Name = "Địa chỉ giao hàng")]
    public string Address { get; set; } = "";

    [MaxLength(300, ErrorMessage = "Ghi chú tối đa 300 ký tự"), Display(Name = "Ghi chú cho quán")]
    public string? Note { get; set; }

    public PaymentMethod PaymentMethod { get; set; } = PaymentMethod.Cash;

    [MaxLength(30, ErrorMessage = "Mã voucher tối đa 30 ký tự")]
    public string? VoucherCode { get; set; }
}

public class ReviewStatVm
{
    public string Name { get; set; } = "";
    public int Count { get; set; }
    public double Avg { get; set; }
    public int Favorites { get; set; }
}
