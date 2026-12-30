using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class CertificateLookupTests
{
    [Theory]
    [InlineData("")]
    [InlineData("http://127.0.0.1")]
    [InlineData("https://")]
    [InlineData("name with spaces")]
    public async Task Invalid_target_is_rejected_before_connecting(string host)
    {
        using var client = new HttpClient();
        var vm = new MoreViewModel(client) { SslHost = host };
        await vm.CheckSslCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(12));
        Assert.Contains("请输入有效", vm.SslResult);
        Assert.False(vm.IsSslChecking);
    }

    [Theory]
    [InlineData(1, 60, "尚未生效")]
    [InlineData(-30, -1, "已过期")]
    [InlineData(-1, 0, "已过期")]
    [InlineData(-1, 1, "即将到期")]
    [InlineData(-1, 90, "剩余: 90 天")]
    public void Validity_distinguishes_expired_upcoming_and_active_certificates(int start, int end, string expected)
    {
        var now = DateTime.UtcNow;
        Assert.Contains(expected, MoreViewModel.DescribeValidity(now.AddDays(start), now.AddDays(end), now));
    }

    [Theory]
    [InlineData(SslPolicyErrors.None, "证书验证通过")]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, "验证未通过")]
    [InlineData(SslPolicyErrors.RemoteCertificateNameMismatch, "验证未通过")]
    public void Certificate_report_includes_identity_validity_and_platform_verdict(SslPolicyErrors errors, string verdict)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var temporary = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(60));
        var text = MoreViewModel.FormatCertificate("localhost", temporary, errors);
        Assert.Contains(temporary.SerialNumber, text);
        Assert.Contains(temporary.Issuer, text);
        Assert.Contains(temporary.NotAfter.ToString("yyyy-MM-dd HH:mm"), text);
        Assert.Contains(verdict, text);
        if (errors != SslPolicyErrors.None) Assert.Contains(errors.ToString(), text);
    }

    [Fact]
    public async Task Timeout_releases_command_and_retry_uses_normalized_target()
    {
        var calls = new List<Uri>();
        using var client = new HttpClient();
        var vm = new MoreViewModel(client)
        {
            SslHost = " example.test:1234 ",
            CertificateLookup = (uri, token) =>
            {
                calls.Add(uri);
                Assert.True(token.CanBeCanceled);
                if (calls.Count == 1) throw new OperationCanceledException();
                return Task.FromResult("ok");
            }
        };
        await vm.CheckSslCommand.ExecuteAsync(null);
        Assert.Contains("超时", vm.SslResult);
        Assert.False(vm.IsSslChecking);
        vm.SslHost = "HTTPS://example.test:1234/";
        await vm.CheckSslCommand.ExecuteAsync(null);
        Assert.Equal("ok", vm.SslResult);
        Assert.Equal(2, calls.Count);
        Assert.Equal(calls[0], calls[1]);
        Assert.Equal(1234, calls[0].Port);
        Assert.False(vm.IsSslChecking);
    }
}
