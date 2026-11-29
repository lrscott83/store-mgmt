using Application.Abstractions.Authentication;
using Application.Features.Authentication.Commands.Login;
using Application.Services.SiteTelemetry;
using Application.UnitOfWorks;
using Domain.Common.Results;
using Domain.Entities.Stores;
using Domain.Interfaces.Repositories;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Application.Tests.Authentication.Commands.Login;

/// <summary>
/// site-funnel-metrics T1: the login handler reports a SUCCESSFUL authentication to the anonymous
/// site telemetry, and only a successful one (D2 — after the commit, best effort).
/// </summary>
public class LoginCommandHandlerTelemetryTests
{
    private readonly Mock<IAuthenticationService> _authenticationService = new();
    private readonly Mock<IJwtProvider> _jwtProvider = new();
    private readonly Mock<IAuthTokenConfig> _authTokenConfig = new();
    private readonly Mock<IRefreshTokenRepository> _refreshTokenRepository = new();
    private readonly Mock<IApplicationUnitOfWork> _unitOfWork = new();
    private readonly Mock<IUserRepository> _userRepository = new();
    private readonly Mock<IOfflinePreHashProtector> _preHashProtector = new();
    private readonly Mock<IStoreDataKeyProvider> _storeDataKeyProvider = new();
    private readonly Mock<IStoreKeyWrapService> _storeKeyWrapService = new();
    private readonly Mock<IStoreRepository> _storeRepository = new();
    private readonly Mock<ISiteEventRecorder> _siteEventRecorder = new();

    public LoginCommandHandlerTelemetryTests()
    {
        _authTokenConfig.SetupGet(x => x.TokenLifetimeDays).Returns(35);
        _unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        _jwtProvider.Setup(x => x.GenerateRefreshToken()).Returns("refresh-token");
        _jwtProvider.Setup(x => x.GenerateToken(It.IsAny<Guid>(), It.IsAny<string>())).Returns("access-token");
        _userRepository
            .Setup(x => x.GetUserByIdIgnoreQueryFiltersAsync(It.IsAny<string>()))
            .ReturnsAsync((Domain.Entities.Users.User)null!);
    }

    private LoginCommandHandler Handler() => new(
        _authenticationService.Object,
        _jwtProvider.Object,
        _authTokenConfig.Object,
        _refreshTokenRepository.Object,
        Options.Create(new AuthenticationSettings { TokenLifetimeDays = 35, RefreshTokenExpirationDays = 7 }),
        new Mock<ILogger<LoginCommandHandler>>().Object,
        _unitOfWork.Object,
        _userRepository.Object,
        _preHashProtector.Object,
        _storeDataKeyProvider.Object,
        _storeKeyWrapService.Object,
        _storeRepository.Object,
        _siteEventRecorder.Object);

    [Fact]
    public async Task Handle_WithValidCredentials_RecordsLoginSuccessExactlyOnce()
    {
        _authenticationService
            .Setup(x => x.IsValidUserAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(Result.Success(Guid.NewGuid()));

        var result = await Handler().Handle(
            new LoginCommand("testuser", "CorrectPassword123!"), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        _siteEventRecorder.Verify(
            x => x.RecordLoginSuccessAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WithInvalidCredentials_RecordsNothing()
    {
        _authenticationService
            .Setup(x => x.IsValidUserAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(Result.Failure<Guid>(new Error("Auth.InvalidCredentials", "Invalid credentials")));

        var result = await Handler().Handle(
            new LoginCommand("testuser", "WrongPassword123!"), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        _siteEventRecorder.Verify(
            x => x.RecordLoginSuccessAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// D2: the recorder runs AFTER the commit that made the authentication real, so a failure in the
    /// refresh-token save never produces a "successful login" event.
    /// </summary>
    [Fact]
    public async Task Handle_WhenTheCommitFails_RecordsNothing()
    {
        _authenticationService
            .Setup(x => x.IsValidUserAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(Result.Success(Guid.NewGuid()));
        _unitOfWork
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("commit failed"));

        var result = await Handler().Handle(
            new LoginCommand("testuser", "CorrectPassword123!"), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        _siteEventRecorder.Verify(
            x => x.RecordLoginSuccessAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
