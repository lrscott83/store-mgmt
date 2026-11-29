using Application.Features.SiteTelemetry.Queries.GetSiteFunnel;
using FluentAssertions;
using FluentValidation.Results;
using Microsoft.Extensions.Localization;
using Moq;
using Resources;
using Xunit;

namespace Application.Tests.Features.SiteTelemetry.Queries;

/// <summary>
/// Validator contract of the funnel endpoint (S4, D5):
///   - `days` is a CLOSED set (7 or 30): the frontend only offers those two windows, and any other
///     value would either misalign the buckets against the labels or read an unbounded table.
///   - `today` is REQUIRED and must be an ISO calendar day — the same `ClientDay` helper the usage
///     dashboard already uses, so both endpoints reject the same inputs.
///   - `timeZone` is OPTIONAL. Absent means UTC (a documented fallback); PRESENT but unresolvable
///     is a client bug and must fail as a 400 through this pipeline, never silently fall back.
/// </summary>
public class GetSiteFunnelQueryValidatorTests
{
    private readonly Mock<IStringLocalizer<I18n>> _localizer = new();

    public GetSiteFunnelQueryValidatorTests()
    {
        // FluentValidation calls WithMessage with the value of a single-string lookup, so a bare
        // `localizer["ApiRequestInvalid"]` must return a real LocalizedString here: the default of
        // an un-setup Moq indexer has a null Value, and WithMessage(null) throws instead of failing
        // validation.
        _localizer
            .Setup(x => x[It.IsAny<string>()])
            .Returns<string>(name => new LocalizedString(name, name));
        _localizer
            .Setup(x => x[It.IsAny<string>(), It.IsAny<object[]>()])
            .Returns<string, object[]>((name, args) =>
                new LocalizedString(name, args is { Length: > 0 } ? $"{name}:{string.Join(',', args)}" : name));
    }

    private GetSiteFunnelQueryValidator Validator() => new(_localizer.Object);

    private ValidationResult Validate(int days, string? today, string? timeZone)
        => Validator().Validate(new GetSiteFunnelQuery(days, today, timeZone));

    [Theory]
    [InlineData(7)]
    [InlineData(30)]
    public void Validate_WithASupportedWindow_IsValid(int days)
        => Validate(days, "2026-09-14", "America/Havana").IsValid.Should().BeTrue();

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(31)]
    [InlineData(-7)]
    public void Validate_WithAnUnsupportedWindow_IsInvalid(int days)
    {
        ValidationResult result = Validate(days, "2026-09-14", "America/Havana");

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(error => error.PropertyName == nameof(GetSiteFunnelQuery.Days));
    }

    [Theory]
    [InlineData("14/09/2026")]
    [InlineData("2026-9-4")]
    [InlineData("2026-09-14T00:00:00")]
    [InlineData("yesterday")]
    public void Validate_WithAMalformedToday_IsInvalid(string today)
    {
        ValidationResult result = Validate(7, today, null);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(error => error.PropertyName == nameof(GetSiteFunnelQuery.Today));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_WithoutToday_IsInvalid(string? today)
    {
        ValidationResult result = Validate(7, today, null);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(error => error.PropertyName == nameof(GetSiteFunnelQuery.Today));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("America/Havana")]
    [InlineData("Europe/Madrid")]
    [InlineData("UTC")]
    public void Validate_WithAMissingOrResolvableTimeZone_IsValid(string? timeZone)
        => Validate(7, "2026-09-14", timeZone).IsValid.Should().BeTrue();

    [Theory]
    [InlineData("Mars/Olympus")]
    [InlineData("Not/AZone")]
    [InlineData("America/NotACity")]
    public void Validate_WithAnUnresolvableTimeZone_IsInvalid(string timeZone)
    {
        ValidationResult result = Validate(7, "2026-09-14", timeZone);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(error => error.PropertyName == nameof(GetSiteFunnelQuery.TimeZone));
    }
}
