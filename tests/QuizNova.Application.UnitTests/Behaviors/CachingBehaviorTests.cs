using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using NSubstitute;

using QuizNova.Application.Common.Behaviours;
using QuizNova.Application.Common.Caching;
using QuizNova.Application.Common.Interfaces;
using QuizNova.Domain.Common.Results;

using Xunit;

namespace QuizNova.Application.UnitTests.Behaviors;

public class CachingBehaviorTests
{
    private readonly HybridCache _cache = Substitute.For<HybridCache>();

    private readonly IOptions<CacheSettings> _cacheSettings =
        Options.Create(new CacheSettings
        {
            OutputCacheDurationSeconds = 30,
            QueryCacheDurationMinutes = 5,
            DistributedCacheSchemaName = "public",
            DistributedCacheTableName = "cache",
        });

    private readonly ILogger<CachingBehavior<CachedQuery, Result<string>>> _logger =
        Substitute.For<ILogger<CachingBehavior<CachedQuery, Result<string>>>>();

    private readonly CachingBehavior<CachedQuery, Result<string>> _sut;

    public CachingBehaviorTests()
    {
        _sut = new CachingBehavior<CachedQuery, Result<string>>(_cache, _cacheSettings, _logger);
    }

    [Fact]
    public async Task Handle_WhenNotCachedQuery_ShouldSkipCacheAndReturnResult()
    {
        // Arrange
        var uncachedRequest = new NonCachedQuery();
        var behavior = new CachingBehavior<NonCachedQuery, string>(_cache, _cacheSettings,
            Substitute.For<ILogger<CachingBehavior<NonCachedQuery, string>>>());

        // Act
        var result = await behavior.Handle(uncachedRequest, _ => Task.FromResult("OK"), CancellationToken.None);

        // Assert
        Assert.Equal("OK", result);
        await _cache.DidNotReceive().SetAsync(
            Arg.Any<string>(),
            Arg.Any<string>(),
            Arg.Any<HybridCacheEntryOptions>(),
            Arg.Any<string[]>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenCachedQueryAndResultIsSuccess_ShouldCacheResult()
    {
        // Arrange
        var request = new CachedQuery();
        var response = (Result<string>)"test-value";

        string? actualKey = null;
        object? actualValue = null;
        HybridCacheEntryOptions? actualOptions = null;
        string[] actualTags = null!;

        _cache.SetAsync(
            Arg.Do<string>(k => actualKey = k),
            Arg.Do<object>(v => actualValue = v),
            Arg.Do<HybridCacheEntryOptions>(o => actualOptions = o),
            Arg.Do<string[]>(t => actualTags = t),
            Arg.Do<CancellationToken>(c => _ = c)).Returns(ValueTask.CompletedTask);

        // Act
        var result = await _sut.Handle(request, _ => Task.FromResult(response), CancellationToken.None);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(request.CacheKey, actualKey);

        var typed = Assert.IsType<Result<string>>(actualValue);
        Assert.True(typed.IsSuccess);
        Assert.Equal("test-value", typed.Value);

        Assert.Equal(TimeSpan.FromMinutes(_cacheSettings.Value.QueryCacheDurationMinutes), actualOptions!.Expiration);
        Assert.Equal(request.Tags, actualTags);
    }

    [Fact]
    public async Task Handle_WhenCachedQueryAndResultIsError_ShouldNotCacheResult()
    {
        // Arrange
        var request = new CachedQuery();
        var errorResult = (Result<string>)Error.Validation("code", "message");

        // Act
        var result = await _sut.Handle(request, _ => Task.FromResult(errorResult), CancellationToken.None);

        // Assert
        Assert.True(result.IsError);

        var calls = _cache.ReceivedCalls();
        var setCalls = calls.Where(call =>
            call.GetMethodInfo().Name == nameof(HybridCache.SetAsync) &&
            call.GetMethodInfo().IsGenericMethod &&
            call.GetMethodInfo().GetGenericArguments().FirstOrDefault() == typeof(Result<string>));

        Assert.Empty(setCalls); // no call to SetAsync<Result<string>>
    }

    public class NonCachedQuery;

    public class CachedQuery : ICachedQuery
    {
        public string CacheKey => "test-key";
        public string[] Tags => ["unit-test"];
    }
}
