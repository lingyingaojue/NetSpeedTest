using System.Globalization;
using System.Windows.Controls;
using NetSpeedTest.Services;

namespace NetSpeedTest.Views;

public partial class WebServerPage : UserControl
{
    public WebServerPage()
    {
        InitializeComponent();
    }
}

// 在字符串转换之前验证，防止输入无效时把上一个有效端口提交给服务。
public sealed class CustomPortRule : ValidationRule
{
    public override ValidationResult Validate(object value, CultureInfo cultureInfo) =>
        int.TryParse(value as string, NumberStyles.Integer, cultureInfo, out var port) && PortHelper.IsValidPort(port)
            ? ValidationResult.ValidResult
            : new ValidationResult(false, LocalizationService.Get("Util_PortRange"));
}
