using System.Text.RegularExpressions;
using FluentAssertions;
using Pharmacy.BuildingBlocks.Web.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Pharmacy.BuildingBlocks.Tests;

public class LoggingTests
{
    private const string Jwt = "eyJhbGciOiJFUzI1NiJ9.eyJzdWIiOiIxMjMifQ.c2lnbmF0dXJlLXZhbHVl";

    [Theory] // NFR-G-10 / SEC-D-01: no tokens, passwords or secrets in logs
    [InlineData("token=" + Jwt)]
    [InlineData("Authorization: Bearer abc123.def456")]
    [InlineData("{\"password\":\"P@ssw0rd!\"}")]
    [InlineData("password=P@ssw0rd!&user=x")]
    [InlineData("refreshToken: 9f8e7d6c5b4a")]
    [InlineData("client_secret=topsecretvalue")]
    public void Redactor_removes_secrets(string input)
    {
        var result = LogRedactor.Redact(input);

        result.Should().NotContain("P@ssw0rd!").And.NotContain("abc123.def456").And.NotContain("c2lnbmF0dXJlLXZhbHVl")
            .And.NotContain("9f8e7d6c5b4a").And.NotContain("topsecretvalue");
        result.Should().Contain("***");
    }

    [Theory] // SECURITY-ARCHITECTURE §9: the log of the web server has no searched names, telephone numbers or links of e-mails
    [InlineData("/api/v1/patients?q=Hidden%20Zaghloul", "/api/v1/patients")]
    [InlineData("/api/v1/patients?phone=01099887766&page=2", "/api/v1/patients")]
    [InlineData("/reset-password?token=9f8e7d6c5b4a", "/reset-password")]
    [InlineData("/api/v1/me/branches", "/api/v1/me/branches")]
    public void The_web_server_logs_addresses_without_their_parameters(string address, string path)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "scripts", "server", "Caddyfile")))
        {
            folder = folder.Parent;
        }

        var filter = Regex.Match(File.ReadAllText(Path.Combine(folder.FullName, "scripts", "server", "Caddyfile")), @"^\s*format filter \{\s*request>uri regexp (\S+) (\S+)\s*\}", RegexOptions.Multiline);

        filter.Success.Should().BeTrue("the access log needs the filter");
        var logged = Regex.Replace(address, filter.Groups[1].Value, filter.Groups[2].Value);
        logged.Should().Be(address == path ? path : path + filter.Groups[2].Value).And.NotContain("Zaghloul").And.NotContain("0109").And.NotContain("9f8e");
    }

    [Fact]
    public void Redactor_leaves_ordinary_text_unchanged()
        => LogRedactor.Redact("Sale 42 completed for branch CAI01").Should().Be("Sale 42 completed for branch CAI01");

    private sealed class Collector : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    [Fact]
    public void Enricher_redacts_values_rendered_in_the_message()
    {
        var collector = new Collector();
        using var logger = new LoggerConfiguration().Enrich.With<RedactingEnricher>().WriteTo.Sink(collector).CreateLogger();

        logger.Information("Login attempt with {Token} for {User}", Jwt, "cashier1");

        var rendered = collector.Events.Single().RenderMessage(System.Globalization.CultureInfo.InvariantCulture);
        rendered.Should().NotContain("c2lnbmF0dXJlLXZhbHVl").And.Contain("cashier1");
    }

    [Fact]
    public void Enricher_masks_properties_named_like_secrets()
    {
        var collector = new Collector();
        using var logger = new LoggerConfiguration().Enrich.With<RedactingEnricher>().WriteTo.Sink(collector).CreateLogger();

        logger.Information("Created user {Name} with {Password}", "ali", "hunter2");

        collector.Events.Single().RenderMessage(System.Globalization.CultureInfo.InvariantCulture).Should().NotContain("hunter2").And.Contain("ali");
    }
}
